using MiPdf.Fonts;
using MiPdf.Objects;

namespace MiPdf.Text;

/// <summary>A decoded character code of a shown string.</summary>
internal readonly record struct DecodedGlyph(int Code, string Text, double Width, bool IsSingleByteSpace, int Length = 1, int Cid = -1);

/// <summary>
/// Decodes strings shown with a font dictionary into Unicode text and glyph widths
/// (ISO 32000-2, 9.10 "Extraction of text content").
/// </summary>
internal sealed class FontDecoder
{
    private readonly bool _composite;
    private readonly CMap? _toUnicode;
    private readonly CMap _encodingCMap;
    private readonly string?[] _simpleUnicode = new string?[256];
    private readonly double[] _simpleWidths = new double[256];
    private readonly Dictionary<int, double> _cidWidths = new();
    private readonly double _defaultWidth;
    private readonly double _widthScale = 0.001;
    private readonly bool _identityUnicodeFallback;
    private readonly PdfStream? _embeddedTrueType;
    private Dictionary<int, string>? _glyphToUnicode;

    public FontDecoder(PdfDictionary font)
    {
        var subtype = font.GetName(PdfName.Subtype)?.Value;
        _composite = subtype == "Type0";
        if (font.GetStream(PdfName.ToUnicode) is { } tu)
        {
            try { _toUnicode = CMap.Parse(tu.GetBytes()); }
            catch (PdfException ex)
            {
                DiagnosticContext.Warning(PdfDiagnosticCode.ToUnicodeDamaged,
                    $"The ToUnicode map of font {font.GetName(PdfName.BaseFont)?.Value ?? "(unnamed)"} cannot be read ({ex.Message}).", font);
            }
        }

        if (_composite)
        {
            _encodingCMap = font.Get(PdfName.Encoding) is PdfStream encStream ? SafeParse(encStream) : CMap.Identity2Byte();
            if (!_encodingCMap.HasCodeSpaces) _encodingCMap = CMap.Identity2Byte();
            var descendant = font.GetArray(PdfName.DescendantFonts)?.GetDictionary(0);
            _defaultWidth = descendant?.GetDouble(PdfName.Get("DW"), 1000) ?? 1000;
            if (descendant?.GetArray(PdfName.W) is { } w) ReadCidWidths(w);
            var ordering = descendant?.GetDictionary(PdfName.CIDSystemInfo)?.GetText(PdfName.Get("Ordering"));
            _identityUnicodeFallback = ordering is null or "Identity" or "UCS";
            _embeddedTrueType = descendant?.GetDictionary(PdfName.FontDescriptor)?.GetStream(PdfName.FontFile2);
            return;
        }

        _encodingCMap = new CMap();
        if (subtype == "Type3" && font.GetArray(PdfName.Get("FontMatrix")) is { Count: 6 } fm)
        {
            _widthScale = fm.GetDouble(0);
            // the glyphs of a Type 3 font may be of any size: their height by the font's bounding box, at most 1000 units
            double height = font.GetArray(PdfName.Get("FontBBox")) is { Count: 4 } bbox ? Math.Abs(bbox.GetDouble(3) - bbox.GetDouble(1)) : 0;
            double scale = Math.Abs(fm.GetDouble(3)) * (height > 0 && double.IsFinite(height) ? Math.Min(height, 1000) : 1000);
            if (scale > 0 && double.IsFinite(scale)) EmScale = scale;
        }
        string baseFont = font.GetName(PdfName.BaseFont)?.Value ?? "";
        string plainName = baseFont.Contains('+') ? baseFont[(baseFont.IndexOf('+') + 1)..] : baseFont;
        var descriptor = font.GetDictionary(PdfName.FontDescriptor);
        bool symbolic = (descriptor?.GetInt(PdfName.Get("Flags")) & 4) != 0;

        // encoding: base encoding + differences
        string? baseEncoding = null;
        PdfArray? differences = null;
        switch (font.Get(PdfName.Encoding))
        {
            case PdfName n:
                baseEncoding = n.Value;
                break;
            case PdfDictionary d:
                baseEncoding = d.GetName(PdfName.BaseEncoding)?.Value;
                differences = d.GetArray(PdfName.Differences);
                break;
        }
        bool builtInSymbol = baseEncoding == null && (plainName.StartsWith("Symbol", StringComparison.Ordinal) || plainName.StartsWith("ZapfDingbats", StringComparison.Ordinal));
        if (baseEncoding == null && subtype == "TrueType" && !symbolic) baseEncoding = "WinAnsiEncoding";
        for (int code = 0; code < 256; code++)
        {
            char c = builtInSymbol ? '\0' : GlyphNames.Decode(baseEncoding, code);
            if (c == '\0' && symbolic && baseEncoding == null && code >= 32) c = (char)code; // symbolic font without encoding
            if (c != '\0') _simpleUnicode[code] = c.ToString();
        }
        if (builtInSymbol && plainName.StartsWith("ZapfDingbats", StringComparison.Ordinal))
            for (int code = 0; code < 256; code++)
                if (ZapfDingbatsUnicode(code) is > 0 and var u) _simpleUnicode[code] = ((char)u).ToString();
        if (builtInSymbol && plainName.StartsWith("Symbol", StringComparison.Ordinal))
            for (int code = 0; code < 256; code++)
                if (SymbolUnicode(code) is > 0 and var u) _simpleUnicode[code] = ((char)u).ToString();
        if (differences != null)
        {
            int code = 0;
            foreach (var item in differences)
            {
                switch (item.Resolve())
                {
                    case PdfNumber num:
                        code = num.IntValue;
                        break;
                    case PdfName glyph:
                        if (code is >= 0 and < 256) _simpleUnicode[code] = GlyphNames.ToUnicode(glyph.Value) ?? _simpleUnicode[code];
                        code++;
                        break;
                }
            }
        }

        // widths
        double missing = descriptor?.GetDouble(PdfName.Get("MissingWidth")) ?? 0;
        if (font.GetArray(PdfName.Widths) is { } widths)
        {
            int first = font.GetInt(PdfName.FirstChar);
            for (int code = 0; code < 256; code++)
            {
                int index = code - first;
                _simpleWidths[code] = index >= 0 && index < widths.Count ? widths.GetDouble(index) : missing;
            }
        }
        else if (StandardFontMetrics.IsStandardFont(StandardName(plainName)))
        {
            var info = StandardFontMetrics.Get(StandardName(plainName));
            for (int code = 0; code < 256; code++)
            {
                // the metrics are indexed by WinAnsi code; map via Unicode for other encodings
                int winAnsi = _simpleUnicode[code] is { Length: 1 } u ? WinAnsiEncoding.ToCode(u[0]) : -1;
                if (info.Symbolic) winAnsi = code;
                _simpleWidths[code] = winAnsi >= 32 ? StandardFontMetrics.GetWidth(info, winAnsi) : 500;
            }
        }
        else
        {
            Array.Fill(_simpleWidths, missing > 0 ? missing : 500);
            HasKnownWidths = false;
        }
    }

    /// <summary>
    /// Unicode of a code in ZapfDingbats' built-in encoding (Adobe's zapfdingbats glyph list); 0 if unused. The Unicode
    /// Dingbats block was derived from this font, so most codes map to U+2700 + (code - 0x20); the gaps of that block
    /// hold glyphs Unicode already had elsewhere.
    /// </summary>
    internal static int ZapfDingbatsUnicode(int code) => code switch
    {
        0x20 => 0x20,
        0x25 => 0x260E,
        0x2A => 0x261B,
        0x2B => 0x261E,
        0x48 => 0x2605,
        0x6C => 0x25CF,
        0x6E => 0x25A0,
        0x73 => 0x25B2,
        0x74 => 0x25BC,
        0x75 => 0x25C6,
        0x77 => 0x25D7,
        >= 0x21 and <= 0x7E => 0x2700 + code - 0x20,
        >= 0x80 and <= 0x8D => 0x2768 + code - 0x80,
        >= 0xA1 and <= 0xA7 => 0x2761 + code - 0xA1,
        0xA8 => 0x2663,
        0xA9 => 0x2666,
        0xAA => 0x2665,
        0xAB => 0x2660,
        >= 0xAC and <= 0xB5 => 0x2460 + code - 0xAC,
        >= 0xB6 and <= 0xD4 => 0x2776 + code - 0xB6,
        0xD5 => 0x2192,
        0xD6 => 0x2194,
        0xD7 => 0x2195,
        >= 0xD8 and <= 0xEF => 0x2798 + code - 0xD8,
        >= 0xF1 and <= 0xFE => 0x27B1 + code - 0xF1,
        _ => 0,
    };

    /// <summary>
    /// Unicode of a code in Symbol's built-in encoding (Adobe's table of the Symbol encoding to Unicode); 0 if unused.
    /// Where the table has two characters for a glyph, the one of <see cref="Fonts.GlyphNames"/> is taken (Delta U+0394,
    /// not the increment U+2206; Omega U+03A9, not the ohm sign; mu the micro sign U+00B5). The serif and sans serif
    /// variants of ®, © and ™ are those characters (the table has them in Adobe's private use area); the parts of
    /// large brackets and integrals and the arrow and radical extenders have no character of their own and are in the
    /// private use area, as in the table.
    /// </summary>
    internal static int SymbolUnicode(int code) => code is >= 0x20 and < 0x100 ? SymbolCodes[code - 0x20] : 0;

    private static readonly ushort[] SymbolCodes =
    {
        0x0020, 0x0021, 0x2200, 0x0023, 0x2203, 0x0025, 0x0026, 0x220B, 0x0028, 0x0029, 0x2217, 0x002B, 0x002C, 0x2212, 0x002E, 0x002F, // 20
        0x0030, 0x0031, 0x0032, 0x0033, 0x0034, 0x0035, 0x0036, 0x0037, 0x0038, 0x0039, 0x003A, 0x003B, 0x003C, 0x003D, 0x003E, 0x003F, // 30
        0x2245, 0x0391, 0x0392, 0x03A7, 0x0394, 0x0395, 0x03A6, 0x0393, 0x0397, 0x0399, 0x03D1, 0x039A, 0x039B, 0x039C, 0x039D, 0x039F, // 40
        0x03A0, 0x0398, 0x03A1, 0x03A3, 0x03A4, 0x03A5, 0x03C2, 0x03A9, 0x039E, 0x03A8, 0x0396, 0x005B, 0x2234, 0x005D, 0x22A5, 0x005F, // 50
        0xF8E5, 0x03B1, 0x03B2, 0x03C7, 0x03B4, 0x03B5, 0x03C6, 0x03B3, 0x03B7, 0x03B9, 0x03D5, 0x03BA, 0x03BB, 0x00B5, 0x03BD, 0x03BF, // 60
        0x03C0, 0x03B8, 0x03C1, 0x03C3, 0x03C4, 0x03C5, 0x03D6, 0x03C9, 0x03BE, 0x03C8, 0x03B6, 0x007B, 0x007C, 0x007D, 0x223C, 0x0000, // 70
        0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, // 80
        0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, 0x0000, // 90
        0x20AC, 0x03D2, 0x2032, 0x2264, 0x2044, 0x221E, 0x0192, 0x2663, 0x2666, 0x2665, 0x2660, 0x2194, 0x2190, 0x2191, 0x2192, 0x2193, // A0
        0x00B0, 0x00B1, 0x2033, 0x2265, 0x00D7, 0x221D, 0x2202, 0x2022, 0x00F7, 0x2260, 0x2261, 0x2248, 0x2026, 0xF8E6, 0xF8E7, 0x21B5, // B0
        0x2135, 0x2111, 0x211C, 0x2118, 0x2297, 0x2295, 0x2205, 0x2229, 0x222A, 0x2283, 0x2287, 0x2284, 0x2282, 0x2286, 0x2208, 0x2209, // C0
        0x2220, 0x2207, 0x00AE, 0x00A9, 0x2122, 0x220F, 0x221A, 0x22C5, 0x00AC, 0x2227, 0x2228, 0x21D4, 0x21D0, 0x21D1, 0x21D2, 0x21D3, // D0
        0x25CA, 0x2329, 0x00AE, 0x00A9, 0x2122, 0x2211, 0xF8EB, 0xF8EC, 0xF8ED, 0xF8EE, 0xF8EF, 0xF8F0, 0xF8F1, 0xF8F2, 0xF8F3, 0xF8F4, // E0
        0x0000, 0x232A, 0x222B, 0x2320, 0xF8F5, 0x2321, 0xF8F6, 0xF8F7, 0xF8F8, 0xF8F9, 0xF8FA, 0xF8FB, 0xF8FC, 0xF8FD, 0xF8FE, 0x0000, // F0
    };

    private static CMap SafeParse(PdfStream s)
    {
        try { return CMap.Parse(s.GetBytes()); }
        catch (PdfException) { return CMap.Identity2Byte(); }
    }

    private static string StandardName(string name) => StandardFontMetrics.CanonicalName(name);

    private void ReadCidWidths(PdfArray w)
    {
        // A CID has two bytes, so an array gives 65,536 widths at most. One that gives many times more (ranges
        // repeated over and over, each a few bytes long) is damaged or made to keep the reader busy: reading stops,
        // and the CIDs it has not reached keep the default width.
        int budget = 4 * (MaxCid + 1);
        int i = 0;
        while (i < w.Count && budget > 0)
        {
            int first = w.GetInt(i);
            if (i + 1 < w.Count && w.Get(i + 1) is PdfArray list)
            {
                for (int k = 0; k < list.Count && budget > 0; k++, budget--)
                    if (first + (long)k is >= 0 and <= MaxCid) _cidWidths[first + k] = list.GetDouble(k);
                i += 2;
            }
            else if (i + 2 < w.Count)
            {
                int last = Math.Min(w.GetInt(i + 1), MaxCid);
                double width = w.GetDouble(i + 2);
                for (int cid = Math.Max(first, 0); cid <= last && budget > 0; cid++, budget--) _cidWidths[cid] = width;
                i += 3;
            }
            else break;
        }
    }

    private const int MaxCid = 65535;

    /// <summary>
    /// Without ToUnicode map: for Identity-encoded embedded TrueType fonts the CID is the glyph id, which can
    /// be mapped back to Unicode through the font's own cmap table.
    /// </summary>
    private string FallbackUnicode(int cid)
    {
        if (!_identityUnicodeFallback || _embeddedTrueType == null) return "";
        if (_glyphToUnicode == null)
        {
            _glyphToUnicode = new Dictionary<int, string>();
            try
            {
                var ttf = new Fonts.TrueType.TrueTypeFont(_embeddedTrueType.GetBytes());
                foreach (var (codePoint, gid) in ttf.CharacterMap)
                    if (codePoint is >= 0x20 and <= 0x10FFFF and (< 0xD800 or > 0xDFFF))
                        _glyphToUnicode.TryAdd(gid, char.ConvertFromUtf32(codePoint));
            }
            catch (Exception ex) when (ex is PdfException or ArgumentException or IndexOutOfRangeException) { }
        }
        return _glyphToUnicode.TryGetValue(cid, out var s) ? s : "";
    }

    /// <summary>
    /// The height of the font's glyphs in text space units at size 1: 1 em, except for a Type 3 font, whose glyphs are
    /// as large as its font matrix and bounding box make them.
    /// </summary>
    public double EmScale { get; } = 1;

    /// <summary>False for a simple font without /Widths that is not a standard 14 font (its widths are guessed).</summary>
    public bool HasKnownWidths { get; } = true;

    /// <summary>Width of the space character in text space units (1/1000 em scaled by FontMatrix for Type3).</summary>
    public double SpaceWidth
    {
        get
        {
            if (!_composite && _simpleWidths[32] > 0 && (_toUnicode?.GetUnicode(32) ?? _simpleUnicode[32]) == " ")
                return _simpleWidths[32] * _widthScale;
            if (_composite && _cidWidths.TryGetValue(3, out var w3) && _toUnicode?.GetUnicode(3) == " ") return w3 * 0.001;
            return 0.25; // fallback: quarter em
        }
    }

    public IEnumerable<DecodedGlyph> Decode(byte[] bytes)
    {
        int pos = 0;
        while (pos < bytes.Length)
        {
            if (_composite)
            {
                int code = _encodingCMap.ReadCode(bytes, ref pos, out int length);
                int cid = _encodingCMap.GetCid(code);
                string text = _toUnicode?.GetUnicode(code) ?? FallbackUnicode(cid);
                double width = (_cidWidths.TryGetValue(cid, out var w) ? w : _defaultWidth) * 0.001;
                // a one-byte code 32 counts as space for the word spacing (Tw) also in composite fonts
                yield return new DecodedGlyph(code, text, width, length == 1 && code == 32, Math.Max(1, length), cid);
            }
            else
            {
                int code = bytes[pos++];
                string text = _toUnicode?.GetUnicode(code) ?? _simpleUnicode[code] ?? "";
                yield return new DecodedGlyph(code, text, _simpleWidths[code] * _widthScale, code == 32);
            }
        }
    }
}
