using System.Text;

namespace MiPdf.Tests.Rendering;

/// <summary>
/// Minimal synthetic font programs for the font parser and text rendering tests (no font files needed). Both fonts
/// have a square (code 65, 500x500 units) and a triangle drawn partly by a subroutine (code 66); the Type 1 font also
/// has an accented composite made with seac (code 67).
/// </summary>
internal static class TestFonts
{
    // charstring numbers (the same encoding in Type 1 and Type 2 for -1131..1131)
    private static IEnumerable<byte> Num(int v) => v switch
    {
        >= -107 and <= 107 => new[] { (byte)(v + 139) },
        >= 108 and <= 1131 => new[] { (byte)((v - 108) / 256 + 247), (byte)((v - 108) % 256) },
        >= -1131 and <= -108 => new[] { (byte)((-v - 108) / 256 + 251), (byte)((-v - 108) % 256) },
        _ => throw new ArgumentOutOfRangeException(nameof(v)),
    };

    /// <summary>A charstring from numbers and operators ("op:N" for operator N, "esc:N" for 12 N).</summary>
    private static byte[] CharString(params object[] items)
    {
        var bytes = new List<byte>();
        foreach (var item in items)
        {
            switch (item)
            {
                case int n:
                    bytes.AddRange(Num(n));
                    break;
                case string s when s.StartsWith("esc:", StringComparison.Ordinal):
                    bytes.Add(12);
                    bytes.Add(byte.Parse(s[4..]));
                    break;
                case string s:
                    bytes.Add(byte.Parse(s[3..]));
                    break;
            }
        }
        return bytes.ToArray();
    }

    private const string Hsbw = "op:13", RMoveTo = "op:21", RLineTo = "op:5", ClosePath = "op:9", EndChar = "op:14",
        CallSubr = "op:10", Return = "op:11", Seac = "esc:6", HLineTo = "op:6", VLineTo = "op:7", CallGSubr = "op:29";

    private static byte[] Encrypt(byte[] plain, int key)
    {
        var result = new byte[plain.Length + 4];
        int r = key;
        for (int i = 0; i < result.Length; i++)
        {
            int p = i < 4 ? 0 : plain[i - 4];
            int c = p ^ (r >> 8);
            r = ((c + r) * 52845 + 22719) & 0xFFFF;
            result[i] = (byte)c;
        }
        return result;
    }

    /// <summary>A Type 1 font (PFA layout: clear text, then binary eexec section); the clear text length is returned.</summary>
    public static byte[] Type1(out int clearLength)
    {
        var clear = Encoding.ASCII.GetBytes(
            "%!PS-AdobeFont-1.0: MiTest 001\n/FontName /MiTest def\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n" +
            "/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\ndup 65 /A put\ndup 66 /B put\ndup 67 /C put\n" +
            "readonly def\ncurrentfile eexec\n");
        clearLength = clear.Length;

        var priv = new MemoryStream();
        void Text(string s) => priv.Write(Encoding.ASCII.GetBytes(s));
        void Binary(string prefix, byte[] charString, string suffix)
        {
            var encrypted = Encrypt(charString, 4330);
            Text($"{prefix} {encrypted.Length} RD ");
            priv.Write(encrypted);
            Text($" {suffix}\n");
        }
        Text("dup /Private 8 dict dup begin\n/RD {string currentfile exch readstring pop} executeonly def\n" +
             "/ND {noaccess def} executeonly def\n/NP {noaccess put} executeonly def\n/lenIV 4 def\n/Subrs 1 array\n");
        Binary("dup 0", CharString(500, 0, RLineTo, Return), "NP");
        Text("ND\n2 index /CharStrings 4 dict dup begin\n");
        Binary("/.notdef", CharString(0, 600, Hsbw, EndChar), "ND");
        Binary("/A", CharString(50, 600, Hsbw, 0, 0, RMoveTo, 500, 0, RLineTo, 0, 500, RLineTo, -500, 0, RLineTo, ClosePath, EndChar), "ND");
        Binary("/B", CharString(0, 600, Hsbw, 100, 0, RMoveTo, 0, CallSubr, -250, 400, RLineTo, ClosePath, EndChar), "ND");
        Binary("/C", CharString(0, 600, Hsbw, 0, 0, 600, 65, 66, Seac), "ND");
        Text("end\nend\nreadonly put\nput\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
        var encryptedPrivate = Encrypt(priv.ToArray(), 55665);
        return clear.Concat(encryptedPrivate).ToArray();
    }

    // ------------------------------------------------------------------ CFF

    private static byte[] Index(params byte[][] items)
    {
        if (items.Length == 0) return new byte[] { 0, 0 };
        var result = new List<byte> { (byte)(items.Length >> 8), (byte)items.Length, 2 };
        int offset = 1;
        result.AddRange(new[] { (byte)(offset >> 8), (byte)offset });
        foreach (var item in items)
        {
            offset += item.Length;
            result.AddRange(new[] { (byte)(offset >> 8), (byte)offset });
        }
        foreach (var item in items) result.AddRange(item);
        return result.ToArray();
    }

    private static IEnumerable<byte> DictInt(int v) => new[] { (byte)29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    /// <summary>A bare CFF font: square "square" (code 65) and triangle "tri" (code 66, drawn partly by a global subroutine).</summary>
    public static byte[] Cff() => Cff(
        new[] { "square", "tri" },
        new byte[] { 0, 391 >> 8, 391 & 0xFF, 392 >> 8, 392 & 0xFF }, // format 0: SIDs of glyphs 1..
        new byte[] { 0, 2, 65, 66 },                                  // format 0: codes of glyphs 1..
        CharString(EndChar),
        CharString(0, 0, RMoveTo, 500, HLineTo, 500, VLineTo, -500, HLineTo, EndChar),
        CharString(100, 0, RMoveTo, 0 - 107, CallGSubr, -250, 400, RLineTo, EndChar)); // bias 107 for < 1240 subrs

    /// <summary>
    /// A damaged CFF font: its glyph "A" (code 65) is a square and ends as an accented character (endchar with four
    /// arguments) whose base and accent are the glyph "A" itself.
    /// </summary>
    public static byte[] CffAccentedCharacterOfItself() => Cff(
        Array.Empty<string>(),
        new byte[] { 0, 0, 34 }, // the standard string 34: "A"
        new byte[] { 0, 1, 65 },
        CharString(EndChar),
        CharString(0, 0, RMoveTo, 500, HLineTo, 500, VLineTo, -500, HLineTo, 0, 0, 65, 65, EndChar));

    private static byte[] Cff(string[] names, byte[] charset, byte[] encoding, params byte[][] glyphs)
    {
        var header = new byte[] { 1, 0, 4, 1 };
        var fontNames = Index(Encoding.ASCII.GetBytes("MiTest"));
        var strings = Index(names.Select(Encoding.ASCII.GetBytes).ToArray());
        var globalSubrs = Index(CharString(500, 0, RLineTo, Return));
        var charStrings = Index(glyphs);
        var privateDict = Array.Empty<byte>();

        byte[] TopDict(int charsetAt, int encodingAt, int charStringsAt, int privateAt) =>
            DictInt(charsetAt).Append((byte)15).Concat(DictInt(encodingAt)).Append((byte)16)
                .Concat(DictInt(charStringsAt)).Append((byte)17).Concat(DictInt(privateDict.Length)).Concat(DictInt(privateAt)).Append((byte)18).ToArray();

        int prefix = header.Length + fontNames.Length + Index(TopDict(0, 0, 0, 0)).Length + strings.Length + globalSubrs.Length;
        int charsetAt = prefix, encodingAt = charsetAt + charset.Length, charStringsAt = encodingAt + encoding.Length;
        int privateAt = charStringsAt + charStrings.Length;
        var top = Index(TopDict(charsetAt, encodingAt, charStringsAt, privateAt));
        return header.Concat(fontNames).Concat(top).Concat(strings).Concat(globalSubrs).Concat(charset).Concat(encoding)
            .Concat(charStrings).Concat(privateDict).ToArray();
    }

    // ------------------------------------------------------------------ TrueType

    private static byte[] U16(int v) => new[] { (byte)(v >> 8), (byte)v };

    private static byte[] U32(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    /// <summary>A TrueType glyph: a square of 500 units or the given size (four points on the curve).</summary>
    public static byte[] SquareGlyph(int size = 500)
    {
        var bytes = new List<byte>();
        foreach (int v in new[] { 1, 0, 0, size, size }) bytes.AddRange(U16(v)); // one contour, bounds
        bytes.AddRange(U16(3));                                                // its last point
        bytes.AddRange(U16(0));                                                // no instructions
        bytes.AddRange(new byte[] { 1, 1, 1, 1 });                             // flags: on the curve, 16-bit coordinates
        foreach (int dx in new[] { 0, size, 0, -size }) bytes.AddRange(U16(dx));
        foreach (int dy in new[] { 0, 0, size, 0 }) bytes.AddRange(U16(dy));
        return bytes.ToArray();
    }

    /// <summary>
    /// A simple TrueType glyph from contours of points (on or off the curve), with the compact encodings of the format:
    /// one-byte coordinates with their sign in the flags, unchanged coordinates without bytes and repeated flags.
    /// </summary>
    public static byte[] SimpleGlyph(params (int X, int Y, bool On)[][] contours)
    {
        var points = contours.SelectMany(c => c).ToList();
        var bytes = new List<byte>();
        bytes.AddRange(U16(contours.Length));
        foreach (int v in new[] { points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y) }) bytes.AddRange(U16(v));
        int last = -1;
        foreach (var contour in contours) bytes.AddRange(U16(last += contour.Length));
        bytes.AddRange(U16(2));
        bytes.AddRange(new byte[] { 0xB0, 0x01 }); // two instruction bytes (skipped by the parsers)
        var flags = new List<byte>();
        var xs = new List<byte>();
        var ys = new List<byte>();
        int px = 0, py = 0;
        foreach (var (x, y, on) in points)
        {
            byte flag = (byte)(on ? 1 : 0);
            Coordinate(x - px, 2, 16, ref flag, xs);
            Coordinate(y - py, 4, 32, ref flag, ys);
            flags.Add(flag);
            (px, py) = (x, y);
        }
        // runs of the same flag: the flag with the repeat bit and the number of repetitions
        for (int i = 0; i < flags.Count;)
        {
            int run = 1;
            while (i + run < flags.Count && flags[i + run] == flags[i] && run < 256) run++;
            if (run > 1)
            {
                bytes.Add((byte)(flags[i] | 8));
                bytes.Add((byte)(run - 1));
            }
            else bytes.Add(flags[i]);
            i += run;
        }
        bytes.AddRange(xs);
        bytes.AddRange(ys);
        return bytes.ToArray();
    }

    private static void Coordinate(int delta, byte shortBit, byte sameOrPositiveBit, ref byte flag, List<byte> data)
    {
        if (delta == 0) flag |= sameOrPositiveBit;
        else if (Math.Abs(delta) <= 255)
        {
            flag |= shortBit;
            if (delta > 0) flag |= sameOrPositiveBit;
            data.Add((byte)Math.Abs(delta));
        }
        else data.AddRange(U16(delta));
    }

    /// <summary>A component of a composite TrueType glyph: its flags, glyph, arguments and transformation (F2Dot14 values).</summary>
    public static byte[] Component(int flags, int glyph, int arg1, int arg2, params double[] transform)
    {
        var bytes = new List<byte>();
        bytes.AddRange(U16(flags));
        bytes.AddRange(U16(glyph));
        if ((flags & 1) != 0)
        {
            bytes.AddRange(U16(arg1));
            bytes.AddRange(U16(arg2));
        }
        else bytes.AddRange(new[] { (byte)(sbyte)arg1, (byte)(sbyte)arg2 });
        foreach (double v in transform) bytes.AddRange(U16((int)Math.Round(v * 16384)));
        return bytes.ToArray();
    }

    /// <summary>A composite TrueType glyph of components (see <see cref="Component"/>).</summary>
    public static byte[] CompositeOf(params byte[][] components) =>
        new[] { -1, 0, 0, 500, 500 }.SelectMany(U16).Concat(components.SelectMany(c => c)).ToArray();

    /// <summary>A cmap table with subtables for (platform, encoding).</summary>
    public static byte[] Cmap(params (int Platform, int Encoding, byte[] Subtable)[] subtables)
    {
        var bytes = new List<byte>();
        bytes.AddRange(U16(0));
        bytes.AddRange(U16(subtables.Length));
        int offset = 4 + 8 * subtables.Length;
        foreach (var (platform, encoding, subtable) in subtables)
        {
            bytes.AddRange(U16(platform));
            bytes.AddRange(U16(encoding));
            bytes.AddRange(U32(offset));
            offset += subtable.Length;
        }
        foreach (var (_, _, subtable) in subtables) bytes.AddRange(subtable);
        return bytes.ToArray();
    }

    /// <summary>A cmap subtable of format 6: the glyphs of the codes from <paramref name="first"/> on.</summary>
    public static byte[] CmapFormat6(int first, params int[] glyphs) =>
        new[] { 6, 10 + 2 * glyphs.Length, 0, first, glyphs.Length }.Concat(glyphs).SelectMany(U16).ToArray();

    /// <summary>A cmap subtable of format 0 (one byte per code) with the given glyphs.</summary>
    public static byte[] CmapFormat0(params (int Code, int Glyph)[] glyphs)
    {
        var bytes = new byte[262];
        U16(0).CopyTo(bytes, 0);
        U16(262).CopyTo(bytes, 2);
        foreach (var (code, glyph) in glyphs) bytes[6 + code] = (byte)glyph;
        return bytes;
    }

    /// <summary>A post table of format 2 that names the glyphs (all names are custom names).</summary>
    public static byte[] Post(params string[] names)
    {
        var bytes = new List<byte>();
        bytes.AddRange(U32(0x00020000));
        bytes.AddRange(new byte[28]);
        bytes.AddRange(U16(names.Length));
        for (int i = 0; i < names.Length; i++) bytes.AddRange(U16(258 + i));
        foreach (string name in names)
        {
            bytes.Add((byte)name.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(name));
        }
        return bytes.ToArray();
    }

    /// <summary>A TrueType composite glyph of the given glyphs (each at the origin).</summary>
    public static byte[] CompositeGlyph(params int[] parts)
    {
        var bytes = new List<byte>();
        foreach (int v in new[] { -1, 0, 0, 500, 500 }) bytes.AddRange(U16(v));
        for (int i = 0; i < parts.Length; i++)
        {
            bytes.AddRange(U16(0x0003 | (i + 1 < parts.Length ? 0x0020 : 0))); // 16-bit offsets, more parts follow
            bytes.AddRange(U16(parts[i]));
            bytes.AddRange(U16(0));
            bytes.AddRange(U16(0));
        }
        return bytes.ToArray();
    }

    /// <summary>A bare TrueType font (head, maxp, loca, glyf) with the given glyphs; glyph 0 is the first of them.</summary>
    public static byte[] TrueType(params byte[][] glyphs) => TrueType(false, Array.Empty<(string, byte[])>(), glyphs);

    /// <summary>A TrueType font with 16-bit or 32-bit loca offsets and more tables (cmap, post, ...).</summary>
    public static byte[] TrueType(bool shortLoca, (string Tag, byte[] Data)[] tables, params byte[][] glyphs)
    {
        var head = new byte[54];
        U16(1000).CopyTo(head, 18);           // units per em
        U16(shortLoca ? 0 : 1).CopyTo(head, 50); // loca with 16-bit (offset / 2) or 32-bit offsets
        var maxp = U32(0x00010000).Concat(U16(glyphs.Length)).ToArray();
        var loca = new List<byte>();
        var glyf = new List<byte>();
        foreach (var glyph in glyphs)
        {
            loca.AddRange(shortLoca ? U16(glyf.Count / 2) : U32(glyf.Count));
            glyf.AddRange(glyph);
            while (glyf.Count % 4 != 0) glyf.Add(0);
        }
        loca.AddRange(shortLoca ? U16(glyf.Count / 2) : U32(glyf.Count));
        return Sfnt(0x00010000, tables.Concat(new[] { ("glyf", glyf.ToArray()), ("head", head), ("loca", loca.ToArray()), ("maxp", maxp) }).ToArray());
    }

    /// <summary>An sfnt font file (TrueType 0x00010000, OpenType "OTTO") with the given tables.</summary>
    public static byte[] Sfnt(uint version, params (string Tag, byte[] Data)[] tables)
    {
        tables = tables.OrderBy(t => t.Tag, StringComparer.Ordinal).ToArray();
        var file = new List<byte>();
        file.AddRange(U32((int)version));
        file.AddRange(U16(tables.Length));
        file.AddRange(new byte[6]);
        int offset = 12 + 16 * tables.Length;
        foreach (var (tag, data) in tables)
        {
            file.AddRange(Encoding.ASCII.GetBytes(tag));
            file.AddRange(U32(0));
            file.AddRange(U32(offset));
            file.AddRange(U32(data.Length));
            offset += data.Length;
        }
        foreach (var (_, data) in tables) file.AddRange(data);
        return file.ToArray();
    }
}
