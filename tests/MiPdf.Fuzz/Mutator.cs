using System.Text;
using MiPdf.Objects;

namespace MiPdf.Fuzz;

/// <summary>
/// Makes the mutant with a number: the number seeds the random generator, which picks the seed document and the
/// mutations – bytes of the file, the content of a stream, or entries of dictionaries.
/// </summary>
internal static class Mutator
{
    private static readonly Dictionary<string, byte[]> Cache = new();

    public static string Extension(IReadOnlyList<string> seeds, long id) =>
        Pick(seeds, id, out _).EndsWith(".ps", StringComparison.Ordinal) ? "ps" : "pdf";

    private static string Pick(IReadOnlyList<string> seeds, long id, out Random random)
    {
        random = new Random(unchecked((int)(id * 7919 + 13)));
        return seeds[random.Next(seeds.Count)];
    }

    public static byte[] ForId(IReadOnlyList<string> seeds, long id, out string seed, out string how)
    {
        seed = Pick(seeds, id, out var random);
        if (!Cache.TryGetValue(seed, out var bytes)) Cache[seed] = bytes = File.ReadAllBytes(seed);
        bool postScript = seed.EndsWith(".ps", StringComparison.Ordinal);
        int kind = random.Next(100);
        byte[]? result = null;
        how = "";
        if (!postScript)
        {
            try
            {
                if (kind < 40) result = Streams(bytes, random, out how);
                else if (kind < 75) result = Dictionaries(bytes, random, out how);
            }
            catch (Exception)
            {
                // a mutation the object model does not allow: mutate the bytes instead
                result = null;
            }
        }
        return result ?? Raw(bytes, random, postScript ? PostScriptTokens : PdfTokens, out how);
    }

    private static readonly string[] PdfTokens =
    {
        "q", "Q", "cm", "BT", "ET", "Tf", "Tj", "TJ", "Td", "Tm", "T*", "'", "\"", "re", "m", "l", "c", "v", "y", "h", "S", "f",
        "f*", "B", "b", "n", "W", "W*", "Do", "BI", "ID", "EI", "BDC", "BMC", "EMC", "gs", "cs", "CS", "sc", "scn", "SC", "SCN",
        "g", "G", "rg", "RG", "k", "K", "sh", "d", "w", "J", "j", "M", "i", "ri", "d0", "d1", "Tr", "Ts", "Tz", "Tc", "Tw", "TL",
        "TD", "[", "]", "<<", ">>", "(", ")", "<", ">", "/F1", "/Im1", "/Fm0", "/OC", "/P", "/Span", "/MCID", "0", "-1", "1",
        "65536", "2147483647", "-2147483648", "99999999999999999999", "1e308", "0.0000000001", "-0", "1 0 0 1 0 0",
        "0 0 0 0 0 0", "1e9 0 0 1e9 0 0", "beginbfchar", "endbfchar", "beginbfrange", "endbfrange", "begincodespacerange",
        "endcodespacerange", "begincmap", "endcmap", "usecmap", "obj", "endobj", "stream", "endstream", "xref", "trailer",
        "startxref", "R", "null", "true", "false", "%", "\n", "\r", " ",
    };

    private static readonly string[] PostScriptTokens =
    {
        "def", "exec", "loop", "repeat", "for", "forall", "exit", "stop", "stopped", "if", "ifelse", "dict", "begin", "end",
        "load", "where", "bind", "show", "ashow", "kshow", "stringwidth", "findfont", "scalefont", "makefont", "setfont",
        "definefont", "moveto", "rmoveto", "lineto", "rlineto", "curveto", "arc", "arcn", "closepath", "stroke", "fill", "eofill",
        "clip", "newpath", "pathforall", "flattenpath", "showpage", "gsave", "grestore", "save", "restore", "image",
        "imagemask", "colorimage", "setpagedevice", "setcolorspace", "setrgbcolor", "setgray", "concat", "translate",
        "rotate", "scale", "copy", "roll", "index", "dup", "pop", "exch", "clear", "string", "array", "put", "get",
        "getinterval", "putinterval", "cvx", "cvn", "cvs", "token", "filter", "currentfile", "readstring", "pdfmark",
        "{", "}", "[", "]", "<<", ">>", "(", ")", "<", ">", "<~", "~>", "/", "//", "0", "-1", "1", "65536", "2147483647",
        "-2147483648", "1e38", "16#FFFFFFFF", "%", "\n", " ",
    };

    private static void Bytes(ref byte[] data, Random random, int rounds, string[] tokens)
    {
        for (int round = 0; round < rounds && data.Length > 0; round++)
        {
            switch (random.Next(8))
            {
                case 0: // random bytes
                    for (int i = random.Next(1, 8); i > 0; i--) data[random.Next(data.Length)] = (byte)random.Next(256);
                    break;
                case 1: // insert a token
                {
                    var token = Encoding.ASCII.GetBytes(" " + tokens[random.Next(tokens.Length)] + " ");
                    int at = random.Next(data.Length + 1);
                    data = Splice(data, at, 0, token);
                    break;
                }
                case 2: // delete a range
                {
                    int at = random.Next(data.Length), length = Math.Min(data.Length - at, random.Next(1, 200));
                    data = Splice(data, at, length, []);
                    break;
                }
                case 3: // repeat a range
                {
                    int at = random.Next(data.Length), length = Math.Min(data.Length - at, random.Next(1, 400));
                    int times = random.Next(2, random.Next(2) == 0 ? 6 : 400);
                    var piece = data.AsSpan(at, length).ToArray();
                    var repeated = new byte[length * times];
                    for (int i = 0; i < times; i++) piece.CopyTo(repeated, i * length);
                    data = Splice(data, at, 0, repeated);
                    break;
                }
                case 4: // truncate
                    data = data.AsSpan(0, random.Next(data.Length)).ToArray();
                    break;
                case 5: // replace a number
                {
                    int start = random.Next(data.Length), at = -1;
                    for (int i = 0; i < data.Length; i++)
                    {
                        int p = (start + i) % data.Length;
                        if (data[p] is >= (byte)'0' and <= (byte)'9') { at = p; break; }
                    }
                    if (at < 0) break;
                    int end = at;
                    while (end < data.Length && (data[end] is >= (byte)'0' and <= (byte)'9' || data[end] == '.')) end++;
                    string[] values =
                    {
                        "0", "-1", "1", "2", "255", "256", "65535", "65536", "2147483647", "2147483648", "-2147483648",
                        "4294967296", "99999999999999999999", "1e308", "0.00000001", "-0.5", "16777216",
                    };
                    data = Splice(data, at, end - at, Encoding.ASCII.GetBytes(values[random.Next(values.Length)]));
                    break;
                }
                case 6: // swap two ranges
                {
                    int length = Math.Min(data.Length / 2, random.Next(1, 300));
                    if (length == 0) break;
                    int a = random.Next(data.Length - length), b = random.Next(data.Length - length);
                    var copy = (byte[])data.Clone();
                    Array.Copy(data, a, copy, b, length);
                    Array.Copy(data, b, copy, a, length);
                    data = copy;
                    break;
                }
                case 7: // a run of one byte
                {
                    int at = random.Next(data.Length), length = Math.Min(data.Length - at, random.Next(1, 64));
                    byte value = (byte)(random.Next(3) switch { 0 => 0, 1 => 255, _ => random.Next(256) });
                    for (int i = 0; i < length; i++) data[at + i] = value;
                    break;
                }
            }
        }
    }

    /// <summary>The data with <paramref name="remove"/> bytes at <paramref name="at"/> replaced by <paramref name="insert"/>.</summary>
    private static byte[] Splice(byte[] data, int at, int remove, byte[] insert)
    {
        var result = new byte[data.Length - remove + insert.Length];
        Array.Copy(data, 0, result, 0, at);
        insert.CopyTo(result, at);
        Array.Copy(data, at + remove, result, at + insert.Length, data.Length - at - remove);
        return result;
    }

    private static byte[] Raw(byte[] seed, Random random, string[] tokens, out string how)
    {
        var data = (byte[])seed.Clone();
        Bytes(ref data, random, random.Next(1, 4), tokens);
        how = "raw";
        return data;
    }

    private static byte[]? Streams(byte[] seed, Random random, out string how)
    {
        how = "stream";
        using var doc = PdfDocument.Open(seed);
        var numbers = doc.GetObjectNumbers().ToList();
        if (numbers.Count == 0) return null;
        int changed = 0, wanted = random.Next(1, 3);
        for (int attempt = 0; attempt < 40 && changed < wanted; attempt++)
        {
            if (doc.GetObject(numbers[random.Next(numbers.Count)]) is not PdfStream stream) continue;
            var filters = stream.GetFilters().Select(f => f.Value).ToList();
            bool encoded = filters.Any(f => f is not ("FlateDecode" or "Fl"));
            if (encoded || random.Next(6) == 0)
            {
                // image codecs and other filters: their encoded bytes
                var raw = stream.RawBytes;
                if (raw.Length == 0) continue;
                Bytes(ref raw, random, random.Next(1, 4), PdfTokens);
                stream.SetRawBytes(raw);
                how += " raw:" + string.Join("+", filters);
            }
            else
            {
                var decoded = stream.GetBytes();
                if (decoded.Length == 0) continue;
                Bytes(ref decoded, random, random.Next(1, 4), PdfTokens);
                stream.SetBytes(decoded, random.Next(2) == 0);
                how += $" decoded:{stream.GetName(PdfName.Type)?.Value}/{stream.GetName(PdfName.Subtype)?.Value}";
            }
            changed++;
        }
        return changed == 0 ? null : doc.ToArray();
    }

    private static readonly string[] Keys =
    {
        "Kids", "Parent", "Next", "Prev", "First", "Last", "Count", "Length", "Resources", "Contents", "MediaBox", "CropBox",
        "Rotate", "UserUnit", "Annots", "AP", "N", "K", "P", "Pg", "D", "Dest", "A", "S", "V", "T", "FT", "DA", "W", "Index",
        "Size", "Filter", "DecodeParms", "Predictor", "Columns", "Rows", "Colors", "BitsPerComponent", "Width", "Height",
        "ColorSpace", "Decode", "SMask", "Mask", "Matrix", "BBox", "Subtype", "Type", "FirstChar", "LastChar", "Widths",
        "FontDescriptor", "DescendantFonts", "ToUnicode", "Encoding", "Differences", "CIDToGIDMap", "DW", "FontFile",
        "FontFile2", "FontFile3", "Length1", "Functions", "FunctionType", "Domain", "Range", "Shading", "ShadingType",
        "Coords", "PatternType", "TilingType", "XStep", "YStep", "OC", "OCGs", "StructTreeRoot", "ParentTree", "Nums",
        "Names", "Limits", "QuadPoints", "Rect", "F", "Font", "XObject", "ExtGState", "CharProcs", "FontMatrix", "FontBBox",
        "Group", "CS", "BM", "CA", "ca", "LW", "Opt", "Ff", "MaxLen", "Fields", "AcroForm", "Outlines", "Pages", "Root",
        "Info", "ID", "Extends", "JBIG2Globals", "BlackIs1", "EncodedByteAlign", "SMaskInData", "ByteRange", "Contents",
        "AF", "EmbeddedFiles", "JavaScript", "OpenAction", "AA", "URI",
    };

    private static readonly string[] Names =
    {
        "Page", "Pages", "Catalog", "Font", "XObject", "Form", "Image", "Type0", "Type1", "Type3", "TrueType", "MMType1",
        "CIDFontType0", "CIDFontType2", "DCTDecode", "FlateDecode", "JPXDecode", "JBIG2Decode", "CCITTFaxDecode", "LZWDecode",
        "ASCII85Decode", "ASCIIHexDecode", "RunLengthDecode", "Crypt", "DeviceRGB", "DeviceCMYK", "DeviceGray", "ICCBased",
        "Indexed", "Separation", "DeviceN", "Pattern", "Lab", "CalRGB", "Identity-H", "Identity-V", "WinAnsiEncoding",
        "MacRomanEncoding", "Link", "Widget", "Highlight", "StrikeOut", "Underline", "Ink", "Stamp", "FreeText", "Sig", "Tx",
        "Btn", "Ch", "URI", "GoTo", "OCG", "OCMD", "Identity", "All", "None",
    };

    private static readonly double[] Numbers =
    {
        0, -1, 1, 2, 3, 7, 8, 16, 32, 255, 256, 65535, 65536, 16777216, int.MaxValue, 2147483648d, -2147483648d, 4294967296d,
        1e12, 1e-12, 1e300, -1e300, 0.5, -0.5, 90, 45, 720,
    };

    private static byte[]? Dictionaries(byte[] seed, Random random, out string how)
    {
        how = "dictionary";
        using var doc = PdfDocument.Open(seed);
        var numbers = doc.GetObjectNumbers().ToList();
        if (numbers.Count == 0) return null;

        PdfObject Value(PdfDictionary owner)
        {
            switch (random.Next(9))
            {
                case 0: case 1:
                    return new PdfNumber(Numbers[random.Next(Numbers.Length)]);
                case 2: case 3:
                    // a reference to another object, or to the owner itself (a cycle)
                    if (doc.GetObject(numbers[random.Next(numbers.Count)]) is { } other
                        && doc.GetReference(random.Next(3) == 0 ? owner : other) is { } reference) return reference;
                    return new PdfNumber(0);
                case 4:
                    return PdfName.Get(Names[random.Next(Names.Length)]);
                case 5:
                    return new PdfArray(Enumerable.Range(0, random.Next(3) == 0 ? 60000 : random.Next(0, 9))
                        .Select(_ => (PdfObject)new PdfNumber(Numbers[random.Next(Numbers.Length)])).ToArray());
                case 6:
                    return new PdfString(Encoding.ASCII.GetBytes(new string('A', random.Next(3) == 0 ? 200000 : random.Next(0, 40))));
                case 7:
                    return new PdfDictionary();
                default:
                    return new PdfArray();
            }
        }

        int changed = 0, wanted = random.Next(1, 4);
        for (int attempt = 0; attempt < 60 && changed < wanted; attempt++)
        {
            if (doc.GetObject(numbers[random.Next(numbers.Count)]) is not PdfDictionary dict) continue;
            // sometimes a dictionary nested in it
            var nested = dict.Select(e => e.Value.Resolve()).OfType<PdfDictionary>().ToList();
            if (nested.Count > 0 && random.Next(3) == 0) dict = nested[random.Next(nested.Count)];
            var keys = dict.Select(e => e.Key).ToList();
            switch (random.Next(6))
            {
                case 0 when keys.Count > 0: // remove an entry
                    dict.Remove(keys[random.Next(keys.Count)]);
                    break;
                case 1 when keys.Count > 1: // swap two values
                {
                    var a = keys[random.Next(keys.Count)];
                    var b = keys[random.Next(keys.Count)];
                    (dict[a], dict[b]) = (dict[b]!, dict[a]!);
                    break;
                }
                case 2: // add or replace a structural key
                    dict[PdfName.Get(Keys[random.Next(Keys.Length)])] = Value(dict);
                    break;
                case 3 when keys.Count > 0 && dict[keys[random.Next(keys.Count)]]?.Resolve() is PdfArray { Count: > 0 } array: // change an array
                    if (random.Next(2) == 0) array[random.Next(array.Count)] = Value(dict);
                    else array.Add(Value(dict));
                    break;
                default: // replace a value
                    if (keys.Count == 0) continue;
                    dict[keys[random.Next(keys.Count)]] = Value(dict);
                    break;
            }
            changed++;
        }
        how += " x" + changed;
        return changed == 0 ? null : doc.ToArray();
    }
}
