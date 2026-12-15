using System.Globalization;
using System.Text;
using MiPdf.Fonts;
using MiPdf.Fonts.Programs;
using MiPdf.Graphics;
using MiPdf.Objects;
using MiPdf.Text;

namespace MiPdf.Tests.Rendering;

/// <summary>
/// The CFF parser and the Type 2 charstring interpreter (Adobe Technical Notes 5176 and 5177) with font programs built
/// here: every charstring operator with the exact outline it gives, subroutines and their bias, accented characters,
/// the charsets, encodings and top dictionary values, CID-keyed fonts with FDArray and FDSelect, damaged structures,
/// and the glyph selection of PDF fonts with CFF programs.
/// </summary>
public class CffFontTests
{
    // ------------------------------------------------------------------ Type 2 charstrings

    private static readonly Dictionary<string, int> Operators = new()
    {
        ["hstem"] = 1, ["vstem"] = 3, ["vmoveto"] = 4, ["rlineto"] = 5, ["hlineto"] = 6, ["vlineto"] = 7, ["rrcurveto"] = 8,
        ["callsubr"] = 10, ["return"] = 11, ["endchar"] = 14, ["hstemhm"] = 18, ["hintmask"] = 19, ["cntrmask"] = 20,
        ["rmoveto"] = 21, ["hmoveto"] = 22, ["vstemhm"] = 23, ["rcurveline"] = 24, ["rlinecurve"] = 25, ["vvcurveto"] = 26,
        ["hhcurveto"] = 27, ["callgsubr"] = 29, ["vhcurveto"] = 30, ["hvcurveto"] = 31,
    };

    private static readonly Dictionary<string, int> Escapes = new()
    {
        ["dotsection"] = 0, ["and"] = 3, ["or"] = 4, ["not"] = 5, ["abs"] = 9, ["add"] = 10, ["sub"] = 11, ["div"] = 12,
        ["neg"] = 14, ["eq"] = 15, ["drop"] = 18, ["put"] = 20, ["get"] = 21, ["ifelse"] = 22, ["random"] = 23, ["mul"] = 24,
        ["sqrt"] = 26, ["dup"] = 27, ["exch"] = 28, ["index"] = 29, ["roll"] = 30, ["hflex"] = 34, ["flex"] = 35,
        ["hflex1"] = 36, ["flex1"] = 37,
    };

    /// <summary>A Type 2 charstring of integers, reals (16.16 fixed), operator names and raw bytes (hint masks).</summary>
    internal static byte[] T2(params object[] items)
    {
        var bytes = new List<byte>();
        foreach (var item in items)
        {
            switch (item)
            {
                case int v when v is >= -107 and <= 107:
                    bytes.Add((byte)(v + 139));
                    break;
                case int v when v is >= 108 and <= 1131:
                    bytes.Add((byte)((v - 108) / 256 + 247));
                    bytes.Add((byte)((v - 108) % 256));
                    break;
                case int v when v is >= -1131 and <= -108:
                    bytes.Add((byte)((-v - 108) / 256 + 251));
                    bytes.Add((byte)((-v - 108) % 256));
                    break;
                case int v:
                    bytes.AddRange(new byte[] { 28, (byte)(v >> 8), (byte)v });
                    break;
                case double d:
                {
                    int f = (int)Math.Round(d * 65536);
                    bytes.AddRange(new byte[] { 255, (byte)(f >> 24), (byte)(f >> 16), (byte)(f >> 8), (byte)f });
                    break;
                }
                case byte[] raw:
                    bytes.AddRange(raw);
                    break;
                case string op when Escapes.TryGetValue(op, out int e):
                    bytes.AddRange(new byte[] { 12, (byte)e });
                    break;
                case string op:
                    bytes.Add((byte)Operators[op]);
                    break;
            }
        }
        return bytes.ToArray();
    }

    // ------------------------------------------------------------------ CFF font programs

    private static byte[] U16(int v) => new[] { (byte)(v >> 8), (byte)v };

    /// <summary>An INDEX with offsets of the smallest size that fits (or the given size).</summary>
    internal static byte[] Index(IReadOnlyList<byte[]> items, int offSize = 0)
    {
        if (items.Count == 0) return new byte[] { 0, 0 };
        int total = items.Sum(i => i.Length) + 1;
        if (offSize == 0) offSize = total < 0x100 ? 1 : total < 0x10000 ? 2 : total < 0x1000000 ? 3 : 4;
        var result = new List<byte>(U16(items.Count)) { (byte)offSize };
        void Offset(int value)
        {
            for (int k = offSize - 1; k >= 0; k--) result.Add((byte)(value >> (8 * k)));
        }
        int offset = 1;
        Offset(offset);
        foreach (var item in items) Offset(offset += item.Length);
        foreach (var item in items) result.AddRange(item);
        return result.ToArray();
    }

    /// <summary>A DICT integer of five bytes (offsets: the size does not depend on the value).</summary>
    private static byte[] DictInt(int v) => new[] { (byte)29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    /// <summary>A DICT integer of the smallest encoding.</summary>
    private static byte[] DictNum(int v) => v switch
    {
        >= -107 and <= 107 => new[] { (byte)(v + 139) },
        >= 108 and <= 1131 => new[] { (byte)((v - 108) / 256 + 247), (byte)((v - 108) % 256) },
        >= -1131 and <= -108 => new[] { (byte)((-v - 108) / 256 + 251), (byte)((-v - 108) % 256) },
        >= -32768 and <= 32767 => new[] { (byte)28, (byte)(v >> 8), (byte)v },
        _ => DictInt(v),
    };

    /// <summary>A DICT real number from its text ("-2.5E-4"): nibbles 0-9, . E E- and -, ended with F.</summary>
    private static byte[] DictReal(string text)
    {
        var nibbles = new List<int>();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9') nibbles.Add(c - '0');
            else if (c == '.') nibbles.Add(0xA);
            else if (c == 'E' && i + 1 < text.Length && text[i + 1] == '-') { nibbles.Add(0xC); i++; }
            else if (c == 'E') nibbles.Add(0xB);
            else if (c == '-') nibbles.Add(0xE);
        }
        nibbles.Add(0xF);
        if (nibbles.Count % 2 == 1) nibbles.Add(0xF);
        var bytes = new List<byte> { 30 };
        for (int i = 0; i < nibbles.Count; i += 2) bytes.Add((byte)(nibbles[i] << 4 | nibbles[i + 1]));
        return bytes.ToArray();
    }

    /// <summary>A CFF font program; the offsets of its top dictionary are filled in by <see cref="Build"/>.</summary>
    internal sealed class Cff
    {
        public List<byte[]> Glyphs { get; init; } = new();
        public List<string> Strings { get; init; } = new();
        public List<byte[]> GlobalSubrs { get; init; } = new();
        public List<byte[]>? LocalSubrs { get; init; }   // name-keyed: the Subrs of the Private DICT
        public byte[]? Charset { get; init; }            // charset data, or null for the predefined CharsetId
        public int CharsetId { get; init; }              // 0 ISOAdobe
        public byte[]? Encoding { get; init; }           // encoding data, or null for the predefined EncodingId
        public int EncodingId { get; init; }             // 0 standard, 1 expert
        public byte[] TopExtra { get; init; } = Array.Empty<byte>(); // FontMatrix, Weight, ItalicAngle, ...
        public List<List<byte[]>>? FdSubrs { get; init; }   // CID-keyed: the Subrs of each font DICT of FDArray
        public byte[]? FdSelect { get; init; }
        public int OffSize { get; init; }                // of all INDEXes; 0 for the smallest that fits
        public int PrivateShift { get; init; }           // moves the Private DICT offset (damaged fonts)

        private bool Cid => FdSubrs != null;

        private byte[] Index(IReadOnlyList<byte[]> items) => CffFontTests.Index(items, OffSize);

        private byte[] Private(List<byte[]> subrs) => DictInt(6).Append((byte)19).Concat(Index(subrs)).ToArray();

        private byte[] Top(int charset, int encoding, int charStrings, int privateSize, int privateAt, int fdArray, int fdSelect)
        {
            var d = new List<byte>(TopExtra);
            if (Cid) d.AddRange(DictNum(0).Concat(DictNum(0)).Concat(DictNum(0)).Concat(new byte[] { 12, 30 })); // ROS
            if (Charset != null) d.AddRange(DictInt(charset).Append((byte)15));
            else if (CharsetId != 0) d.AddRange(DictNum(CharsetId).Append((byte)15));
            if (!Cid && Encoding != null) d.AddRange(DictInt(encoding).Append((byte)16));
            else if (!Cid && EncodingId != 0) d.AddRange(DictNum(EncodingId).Append((byte)16));
            d.AddRange(DictInt(charStrings).Append((byte)17));
            if (!Cid && LocalSubrs != null) d.AddRange(DictInt(privateSize).Concat(DictInt(privateAt)).Append((byte)18));
            if (Cid)
            {
                d.AddRange(DictInt(fdArray).Concat(new byte[] { 12, 36 }));
                if (FdSelect != null) d.AddRange(DictInt(fdSelect).Concat(new byte[] { 12, 37 }));
            }
            return d.ToArray();
        }

        public byte[] Build()
        {
            var header = new byte[] { 1, 0, 4, 1 };
            var names = Index(new[] { System.Text.Encoding.ASCII.GetBytes("MiTest") });
            var strings = Index(Strings.Select(System.Text.Encoding.ASCII.GetBytes).ToArray());
            var globalSubrs = Index(GlobalSubrs);
            var charStrings = Index(Glyphs);
            var privateDict = !Cid && LocalSubrs != null ? Private(LocalSubrs) : Array.Empty<byte>();
            var fdPrivates = FdSubrs?.Select(Private).ToList() ?? new List<byte[]>();
            byte[] FdArray(IReadOnlyList<int> privateAt) => Index(privateAt.Select(at => DictInt(6).Concat(DictInt(at)).Append((byte)18).ToArray()).ToArray());

            int pos = header.Length + names.Length + Index(new[] { Top(0, 0, 0, 0, 0, 0, 0) }).Length + strings.Length + globalSubrs.Length;
            int charsetAt = pos;
            pos += Charset?.Length ?? 0;
            int encodingAt = pos;
            pos += Encoding?.Length ?? 0;
            int charStringsAt = pos;
            pos += charStrings.Length;
            int privateAt = pos;
            pos += privateDict.Length;
            int fdArrayAt = pos;
            pos += Cid ? FdArray(fdPrivates.Select(_ => 0).ToArray()).Length : 0;
            var fdPrivateAt = new List<int>();
            foreach (var p in fdPrivates)
            {
                fdPrivateAt.Add(pos);
                pos += p.Length;
            }
            int fdSelectAt = pos;

            var top = Index(new[] { Top(charsetAt, encodingAt, charStringsAt, 6, privateAt + PrivateShift, fdArrayAt, fdSelectAt) });
            var file = header.Concat(names).Concat(top).Concat(strings).Concat(globalSubrs).Concat(Charset ?? Array.Empty<byte>())
                .Concat(Encoding ?? Array.Empty<byte>()).Concat(charStrings).Concat(privateDict);
            if (Cid) file = file.Concat(FdArray(fdPrivateAt)).Concat(fdPrivates.SelectMany(p => p)).Concat(FdSelect ?? Array.Empty<byte>());
            return file.ToArray();
        }
    }

    // ------------------------------------------------------------------ outlines as text

    private static string N(double v)
    {
        double r = Math.Round(v, 3);
        return (r == 0 ? 0 : r).ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>The segments of an outline: "M x y", "L x y", "C x1 y1 x2 y2 x3 y3" and "Z".</summary>
    internal static string Draw(PathGeometry? path) => path == null ? "null" : string.Join(" ", path.Segments.Select(s => s.Kind switch
    {
        PathGeometry.Kind.Move => $"M {N(s.X1)} {N(s.Y1)}",
        PathGeometry.Kind.Line => $"L {N(s.X1)} {N(s.Y1)}",
        PathGeometry.Kind.Curve => $"C {N(s.X1)} {N(s.Y1)} {N(s.X2)} {N(s.Y2)} {N(s.X3)} {N(s.Y3)}",
        _ => "Z",
    }));

    /// <summary>The outline of a charstring as glyph 1 of a font (with global and local subroutines).</summary>
    private static string Outline(byte[] charString, List<byte[]>? localSubrs = null, List<byte[]>? globalSubrs = null) =>
        Draw(new CffFont(new Cff
        {
            Glyphs = { T2("endchar"), charString }, LocalSubrs = localSubrs ?? new List<byte[]>(), GlobalSubrs = globalSubrs ?? new List<byte[]>(),
        }.Build()).GetOutline(1));

    private static string Outline(params object[] items) => Outline(T2(items));

    // ------------------------------------------------------------------ path operators

    [Fact]
    public void MovesAndLinesTakeTheWidthOnlyWhereTheyHaveOneArgumentMore()
    {
        Assert.Equal("M 10 20 L 40 20 L 40 60 Z", Outline(600, 10, 20, "rmoveto", 30, 0, 0, 40, "rlineto", "endchar"));
        Assert.Equal("M 10 20 L 40 20 Z", Outline(10, 20, "rmoveto", 30, 0, "rlineto", "endchar"));
        // hlineto and vlineto alternate
        Assert.Equal("M 100 0 L 150 0 L 150 60 L 100 60 Z", Outline(500, 100, "hmoveto", 50, 60, -50, "hlineto", "endchar"));
        Assert.Equal("M 0 70 L 0 80 L 20 80 L 20 110 Z", Outline(600, 70, "vmoveto", 10, 20, 30, "vlineto", "endchar"));
        Assert.Equal("M 0 70 L 0 80 Z", Outline(70, "vmoveto", 10, "vlineto", "endchar"));
        // a line without a move starts at the origin; a move closes the open subpath
        Assert.Equal("M 0 0 L 10 0 Z", Outline(10, 0, "rlineto", "endchar"));
        Assert.Equal("M 0 0 L 10 0 Z M 30 20 L 30 25 Z", Outline(0, 0, "rmoveto", 10, "hlineto", 20, 20, "rmoveto", 5, "vlineto", "endchar"));
        // endchar with the width only
        Assert.Equal("M 5 5 L 15 5 Z", Outline(5, 5, "rmoveto", 10, "hlineto", 700, "endchar"));
    }

    [Fact]
    public void CurveOperatorsGiveTheirControlPoints()
    {
        Assert.Equal("M 0 0 C 10 0 30 10 30 30 C 30 40 20 40 0 30 Z",
            Outline(0, 0, "rmoveto", 10, 0, 20, 10, 0, 20, 0, 10, -10, 0, -20, -10, "rrcurveto", "endchar"));
        Assert.Equal("M 0 0 C 10 0 20 10 20 20 L 25 25 Z", Outline(0, 0, "rmoveto", 10, 0, 10, 10, 0, 10, 5, 5, "rcurveline", "endchar"));
        Assert.Equal("M 0 0 C 10 0 20 10 20 20 C 30 20 40 30 40 40 L 45 45 Z",
            Outline(0, 0, "rmoveto", 10, 0, 10, 10, 0, 10, 10, 0, 10, 10, 0, 10, 5, 5, "rcurveline", "endchar"));
        Assert.Equal("M 0 0 L 10 0 L 10 10 C 20 10 30 20 30 30 Z", Outline(0, 0, "rmoveto", 10, 0, 0, 10, 10, 0, 10, 10, 0, 10, "rlinecurve", "endchar"));
        // vvcurveto and hhcurveto with the leading odd argument
        Assert.Equal("M 0 0 C 5 10 25 20 25 50 C 25 60 25 60 25 70 Z", Outline(0, 0, "rmoveto", 5, 10, 20, 10, 30, 10, 0, 0, 10, "vvcurveto", "endchar"));
        Assert.Equal("M 0 0 C 0 10 20 20 20 50 Z", Outline(0, 0, "rmoveto", 10, 20, 10, 30, "vvcurveto", "endchar"));
        Assert.Equal("M 0 0 C 10 5 30 15 60 15 Z", Outline(0, 0, "rmoveto", 5, 10, 20, 10, 30, "hhcurveto", "endchar"));
        Assert.Equal("M 0 0 C 10 0 30 10 60 10 C 70 10 80 20 90 20 Z", Outline(0, 0, "rmoveto", 10, 20, 10, 30, 10, 10, 10, 10, "hhcurveto", "endchar"));
        // hvcurveto and vhcurveto alternate, the last curve may end off the axis
        Assert.Equal("M 0 0 C 10 0 15 5 15 15 C 15 25 20 20 10 23 Z", Outline(0, 0, "rmoveto", 10, 5, 5, 10, 10, 5, -5, -10, 3, "hvcurveto", "endchar"));
        Assert.Equal("M 0 0 C 10 0 15 5 15 15 C 15 25 20 20 10 20 Z", Outline(0, 0, "rmoveto", 10, 5, 5, 10, 10, 5, -5, -10, "hvcurveto", "endchar"));
        Assert.Equal("M 0 0 C 0 10 5 15 15 17 Z", Outline(0, 0, "rmoveto", 10, 5, 5, 10, 2, "vhcurveto", "endchar"));
        Assert.Equal("M 0 0 C 0 10 5 15 15 15 C 25 15 30 10 30 0 Z", Outline(0, 0, "rmoveto", 10, 5, 5, 10, 10, 5, -5, -10, "vhcurveto", "endchar"));
        // a curve without a move starts at the origin
        Assert.Equal("M 0 0 C 0 10 5 15 15 15 Z", Outline(10, 5, 5, 10, "vhcurveto", "endchar"));
    }

    [Fact]
    public void FlexOperatorsDrawTwoCurves()
    {
        Assert.Equal("M 0 0 C 10 0 20 10 30 10 C 40 10 50 0 60 0 Z",
            Outline(0, 0, "rmoveto", 10, 0, 10, 10, 10, 0, 10, 0, 10, -10, 10, 0, 50, "flex", "endchar"));
        Assert.Equal("M 0 0 C 10 0 20 20 30 20 C 40 20 50 0 60 0 Z", Outline(0, 0, "rmoveto", 10, 10, 20, 10, 10, 10, 10, "hflex", "endchar"));
        Assert.Equal("M 0 0 C 10 5 20 20 30 20 C 40 20 50 15 60 0 Z", Outline(0, 0, "rmoveto", 10, 5, 10, 15, 10, 10, 10, -5, 10, "hflex1", "endchar"));
        // flex1: the last coordinate is horizontal or vertical, whichever way the curves go further
        Assert.Equal("M 0 0 C 10 5 20 15 30 20 C 40 15 50 5 60 0 Z", Outline(0, 0, "rmoveto", 10, 5, 10, 10, 10, 5, 10, -5, 10, -10, 10, "flex1", "endchar"));
        Assert.Equal("M 0 0 C 5 10 15 20 20 30 C 15 40 5 50 0 60 Z", Outline(0, 0, "rmoveto", 5, 10, 10, 10, 5, 10, -5, 10, -10, 10, 10, "flex1", "endchar"));
        // too few arguments: nothing is drawn
        Assert.Equal("M 0 0 Z", Outline(0, 0, "rmoveto", 10, 0, "flex", 1, 2, "hflex", 3, "hflex1", 4, "flex1", "endchar"));
    }

    [Fact]
    public void HintsAreSkippedWithTheBytesOfTheirMasks()
    {
        // hstemhm with the width, hintmask with an implicit vstem: three stems, one mask byte (224 would be a number)
        Assert.Equal("M 5 5 L 15 5 Z", Outline(400, 0, 10, 20, 10, "hstemhm", 30, 10, "hintmask", new byte[] { 0xE0 }, 5, 5, "rmoveto", 10, "hlineto", "endchar"));
        // nine stems: two mask bytes (255 would start a fixed number)
        Assert.Equal("M 0 0 L 0 5 Z", Outline(0, 10, 20, 10, 40, 10, 60, 10, 80, 10, "hstem", 0, 10, 20, 10, 40, 10, 60, 10, "vstem",
            "hintmask", new byte[] { 0xFF, 0x80 }, 0, 0, "rmoveto", 5, "vlineto", "cntrmask", new byte[] { 0xFF, 0x80 }, "endchar"));
        Assert.Equal("M 1 2 Z", Outline(300, 0, 10, "vstemhm", 1, 2, "rmoveto", "endchar"));
    }

    [Fact]
    public void ArithmeticOperatorsComputeTheArgumentsOfTheNextOperator()
    {
        string Move(params object[] computation) => Outline(computation.Append("rmoveto").Append("endchar").ToArray());
        Assert.Equal("M 1 0 Z", Move(1, 2, "and", 0, 5, "and"));
        Assert.Equal("M 0 1 Z", Move(0, 0, "or", 0, 3, "or"));
        Assert.Equal("M 1 0 Z", Move(0, "not", 4, "not"));
        Assert.Equal("M 5 -6 Z", Move(-5, "abs", 6, "neg"));
        Assert.Equal("M 5 6 Z", Move(2, 3, "add", 10, 4, "sub"));
        Assert.Equal("M 2.5 0 Z", Move(10, 4, "div", 3, 0, "div"));
        Assert.Equal("M 12 4 Z", Move(3, 4, "mul", -16, "sqrt"));
        Assert.Equal("M 1 0 Z", Move(3, 3, "eq", 3, 4, "eq"));
        Assert.Equal("M 9 9 Z", Move(9, 8, "drop", "dup"));
        Assert.Equal("M 2 1 Z", Move(1, 2, "exch"));
        Assert.Equal("M 5 11 Z", Move(5, 6, 1, "index", "add"));
        Assert.Equal("M 5 12 Z", Move(5, 6, -1, "index", "add")); // a negative index copies the top element
        Assert.Equal("M 3 1 Z", Move(1, 2, 3, 3, 1, "roll", "drop"));
        Assert.Equal("M 2 3 Z", Move(1, 2, 3, 3, -1, "roll", "drop"));
        Assert.Equal("M 11 22 Z", Move(11, 4, "put", 4, "get", 22, 5, "put", 5, "get"));
        Assert.Equal("M 0 0 Z", Move(11, 40, "put", 40, "get", 0)); // outside the transient array
        Assert.Equal("M 1 2 Z", Move(1, 2, 3, 4, "ifelse", 1, 2, 4, 3, "ifelse"));
        Assert.Equal("M 0 3 Z", Move("random", 0, "mul", 3));
        Assert.Equal("M 1 2 Z", Move(9, 9, "dotsection", 1, 2)); // other escapes clear the stack
        Assert.Equal("M 1 2 Z", Move(9, 9, new byte[] { 2 }, 1, 2)); // so do reserved operators
    }

    [Fact]
    public void NumbersOfAllEncodingsAreRead()
    {
        Assert.Equal("M 107 -107 Z", Outline(107, -107, "rmoveto", "endchar"));
        Assert.Equal("M 1131 -1131 Z", Outline(1131, -1131, "rmoveto", "endchar"));
        Assert.Equal("M 2000 -30000 Z", Outline(2000, -30000, "rmoveto", "endchar"));
        Assert.Equal("M 1.5 -2.25 Z", Outline(1.5, -2.25, "rmoveto", "endchar"));
    }

    // ------------------------------------------------------------------ subroutines

    [Theory]
    [InlineData(1, -107)]       // fewer than 1240 subroutines: bias 107
    [InlineData(1240, -1131)]   // fewer than 33900: bias 1131
    [InlineData(33900, -32768)] // more: bias 32768
    public void SubroutineNumbersAreBiasedByTheirCount(int count, int first)
    {
        var subrs = Enumerable.Range(0, count).Select(i => i == 0 ? T2(10, 0, "rlineto", "return") : T2("return")).ToList();
        Assert.Equal("M 0 0 L 10 0 Z", Outline(T2(0, 0, "rmoveto", first, "callsubr", "endchar"), localSubrs: subrs));
        Assert.Equal("M 0 0 L 10 0 Z", Outline(T2(0, 0, "rmoveto", first, "callgsubr", "endchar"), globalSubrs: subrs));
        // a number outside the subroutines is ignored
        Assert.Equal("M 0 0 L 0 5 Z", Outline(T2(0, 0, "rmoveto", first - 1, "callsubr", count, "callgsubr", 5, "vlineto", "endchar"), localSubrs: subrs, globalSubrs: subrs));
    }

    [Fact]
    public void SubroutinesCallEachOtherUpToALimit()
    {
        var local = new List<byte[]> { T2(10, 0, "rlineto", "return") };
        var global = new List<byte[]> { T2(0, 10, "rlineto", -107, "callsubr", "return") };
        Assert.Equal("M 0 0 L 0 10 L 10 10 Z", Outline(T2(0, 0, "rmoveto", -107, "callgsubr", "endchar"), local, global));
        // a subroutine ending the glyph
        Assert.Equal("M 0 0 L 10 0 Z", Outline(T2(0, 0, "rmoveto", -107, "callsubr", 50, "vlineto", "endchar"), new List<byte[]> { T2(10, 0, "rlineto", "endchar") }));
        // a subroutine calling itself: ten levels are run
        var recursive = new List<byte[]> { T2(1, 0, "rlineto", -107, "callsubr", "return") };
        Assert.Equal("M 0 0 " + string.Join(" ", Enumerable.Range(1, 10).Select(i => $"L {i} 0")) + " Z",
            Outline(T2(0, 0, "rmoveto", -107, "callsubr", "endchar"), recursive));
        // callsubr without a number ends the charstring
        Assert.Equal("M 0 0 Z", Outline(T2(0, 0, "rmoveto", "callsubr", 10, 0, "rlineto", "endchar"), local));
    }

    // ------------------------------------------------------------------ accented characters and damage

    private static int Sid(string name) => Enumerable.Range(0, CffStandardStrings.Count).First(i => CffStandardStrings.Get(i) == name);

    private static byte[] Sids(params string[] names) => new byte[] { 0 }.Concat(names.SelectMany(n => U16(Sid(n)))).ToArray();

    [Fact]
    public void EndcharWithFourArgumentsComposesAnAccentedCharacter()
    {
        var font = new CffFont(new Cff
        {
            Glyphs =
            {
                T2("endchar"),
                T2(0, 0, "rmoveto", 500, "hlineto", 500, "vlineto", "endchar"), // A
                T2(10, 20, "rmoveto", 30, "hlineto", "endchar"),                // acute
                T2(100, 200, 65, 194, "endchar"),                               // Aacute: A and acute (standard codes)
                T2(600, 100, 200, 65, 194, "endchar"),                          // with the width
                T2(0, 0, "rmoveto", 0, 0, 1, 194, "endchar"),                    // code 1 has no standard glyph name
            },
            Charset = Sids("A", "acute", "Aacute", "Aring", "Atilde"),
        }.Build());
        Assert.Equal("M 0 0 L 500 0 L 500 500 Z M 110 220 L 140 220 Z", Draw(font.GetOutline(3)));
        Assert.Equal(Draw(font.GetOutline(3)), Draw(font.GetOutline(4)));
        Assert.Equal("M 0 0 Z", Draw(font.GetOutline(5)));
    }

    [Fact]
    public void ATooDeepStackKeepsTheOutlineDrawnBefore()
    {
        var items = new List<object> { 0, 0, "rmoveto", 10, 0, "rlineto" };
        items.AddRange(Enumerable.Repeat((object)1, 97));
        items.Add("rlineto");
        Assert.Equal("M 0 0 L 10 0 Z", Outline(items.ToArray()));
        // 96 numbers are allowed: 48 lines
        Assert.EndsWith("L 57 47 L 58 48 Z", Outline(items.Take(6).Concat(Enumerable.Repeat((object)1, 96)).Append("rlineto").Append("endchar").ToArray()));
    }

    [Fact]
    public void GlyphsOutsideTheFontHaveNoOutline()
    {
        var font = new CffFont(new Cff { Glyphs = { T2("endchar"), T2(0, 0, "rmoveto", "endchar") } }.Build());
        Assert.Null(font.GetOutline(-1));
        Assert.Null(font.GetOutline(2));
        Assert.Equal("", Draw(font.GetOutline(0)));
    }

    // ------------------------------------------------------------------ structures

    [Fact]
    public void TopDictionaryValuesAreRead()
    {
        var top = DictReal("1E-3").Concat(DictNum(0)).Concat(DictReal("-2.5E-4")).Concat(DictReal("0.0005")).Concat(DictReal("1.5")).Concat(DictNum(-2))
            .Concat(new byte[] { 12, 7 })                          // FontMatrix
            .Concat(DictNum(391)).Append((byte)4)                  // Weight: the first custom string
            .Concat(DictReal("-1.25E1")).Concat(new byte[] { 12, 2 }) // ItalicAngle
            .ToArray();
        var font = new CffFont(new Cff { Glyphs = { T2("endchar") }, Strings = { "Heavy" }, TopExtra = top }.Build());
        Assert.Equal(new Matrix(0.001, 0, -0.00025, 0.0005, 1.5, -2), font.FontMatrix);
        Assert.Equal("Heavy", font.Weight);
        Assert.Equal(-12.5, font.ItalicAngle);
        Assert.False(font.IsCidKeyed);
        Assert.Equal(1, font.GlyphCount);

        // a standard string as weight, an integer angle, a matrix of five numbers (ignored)
        var other = DictNum(1).Concat(DictNum(0)).Concat(DictNum(0)).Concat(DictNum(1)).Concat(DictNum(0)).Concat(new byte[] { 12, 7 })
            .Concat(DictNum(Sid("Bold"))).Append((byte)4).Concat(DictNum(-12)).Concat(new byte[] { 12, 2 }).ToArray();
        font = new CffFont(new Cff { Glyphs = { T2("endchar") }, TopExtra = other }.Build());
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix);
        Assert.Equal("Bold", font.Weight);
        Assert.Equal(-12, font.ItalicAngle);
    }

    public static TheoryData<string, byte[]> Charsets => new()
    {
        { "format 0", new byte[] { 0 }.Concat(new[] { 391, 392, 393, 394 }.SelectMany(U16)).ToArray() },
        { "format 1", new byte[] { 1 }.Concat(U16(391)).Append((byte)3).ToArray() },
        { "format 2", new byte[] { 2 }.Concat(U16(391)).Concat(U16(3)).ToArray() },
        { "format 1, two ranges", new byte[] { 1 }.Concat(U16(391)).Append((byte)1).Concat(U16(393)).Append((byte)1).ToArray() },
    };

    [Theory]
    [MemberData(nameof(Charsets))]
    public void CharsetsNameTheGlyphs(string format, byte[] charset)
    {
        _ = format;
        var font = new CffFont(new Cff { Glyphs = Enumerable.Repeat(T2("endchar"), 5).ToList(), Strings = { "one", "two", "three", "four" }, Charset = charset }.Build());
        Assert.Equal(1, font.GlyphByName("one"));
        Assert.Equal(3, font.GlyphByName("three"));
        Assert.Equal(4, font.GlyphByName("four"));
        Assert.Equal(0, font.GlyphByName(".notdef"));
        Assert.Equal(-1, font.GlyphByName("five"));
        // name-keyed fonts: CIDs are glyph numbers
        Assert.Equal(4, font.GlyphByCid(4));
        Assert.Equal(-1, font.GlyphByCid(5));
    }

    [Fact]
    public void TheIsoAdobeCharsetIsTheDefault()
    {
        var font = new CffFont(new Cff { Glyphs = Enumerable.Repeat(T2("endchar"), 4).ToList() }.Build());
        Assert.Equal(1, font.GlyphByName("space"));
        Assert.Equal(3, font.GlyphByName("quotedbl"));
        Assert.Equal(-1, font.GlyphByName("numbersign")); // SID 4: beyond the glyphs
    }

    public static TheoryData<string, byte[], int[]> Encodings => new()
    {
        // codes 0x41 0x42 0x43 0x44 0x5A 0x61
        { "format 0", new byte[] { 0, 3, 0x41, 0x42, 0x43 }, new[] { 1, 2, 3, -1, -1, -1 } },
        { "format 1", new byte[] { 1, 2, 0x41, 1, 0x61, 0 }, new[] { 1, 2, -1, -1, -1, 3 } },
        { "supplements", new byte[] { 0x80, 1, 0x41, 2, 0x5A, 0x01, 0x89, 0x44, 0x01, 0x87 }, new[] { 1, -1, -1, 1, 3, -1 } },
        { "format 1 with supplements", new byte[] { 0x81, 1, 0x42, 0, 1, 0x5A, 0x01, 0x88 }, new[] { -1, 1, -1, -1, 2, -1 } },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public void EncodingsGiveTheGlyphsOfCodes(string format, byte[] encoding, int[] glyphs)
    {
        _ = format;
        var font = new CffFont(new Cff
        {
            Glyphs = Enumerable.Repeat(T2("endchar"), 4).ToList(), Strings = { "alpha", "beta", "gamma" },
            Charset = new byte[] { 0 }.Concat(new[] { 391, 392, 393 }.SelectMany(U16)).ToArray(), Encoding = encoding,
        }.Build());
        Assert.Equal(glyphs, new[] { 0x41, 0x42, 0x43, 0x44, 0x5A, 0x61 }.Select(font.GlyphForCode).ToArray());
        Assert.Equal(-1, font.GlyphForCode(256));
        Assert.Equal(-1, font.GlyphForCode(-1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // the expert encoding is read as the standard encoding
    public void PredefinedEncodingsMapCodesThroughGlyphNames(int id)
    {
        var font = new CffFont(new Cff { Glyphs = Enumerable.Repeat(T2("endchar"), 3).ToList(), Charset = Sids("A", "a"), EncodingId = id }.Build());
        Assert.Equal(1, font.GlyphForCode(65));
        Assert.Equal(2, font.GlyphForCode(97));
        Assert.Equal(-1, font.GlyphForCode(66));
    }

    [Theory]
    [InlineData("format 0")]
    [InlineData("format 3")]
    [InlineData("none")]
    public void CidKeyedFontsUseTheSubroutinesOfTheFontDictionaryOfEachGlyph(string fdSelect)
    {
        // glyphs 1 2 3 are the CIDs 100 200 300; FDSelect: glyphs 0 1 in font DICT 0, 2 3 in font DICT 1
        var select = fdSelect switch
        {
            "format 0" => new byte[] { 0, 0, 0, 1, 1 },
            "format 3" => new byte[] { 3 }.Concat(U16(2)).Concat(U16(0)).Append((byte)0).Concat(U16(2)).Append((byte)1).Concat(U16(4)).ToArray(),
            _ => null,
        };
        var draw = T2(0, 0, "rmoveto", -107, "callsubr", "endchar");
        var font = new CffFont(new Cff
        {
            Glyphs = { T2("endchar"), draw, draw, draw },
            Charset = new byte[] { 0 }.Concat(new[] { 100, 200, 300 }.SelectMany(U16)).ToArray(),
            FdSubrs = new List<List<byte[]>> { new() { T2(10, 0, "rlineto", "return") }, new() { T2(0, 10, "rlineto", "return") } },
            FdSelect = select,
        }.Build());
        Assert.True(font.IsCidKeyed);
        Assert.Equal(2, font.GlyphByCid(200));
        Assert.Equal(0, font.GlyphByCid(0));
        Assert.Equal(-1, font.GlyphByCid(150));
        Assert.Equal(-1, font.GlyphForCode(65)); // CID-keyed fonts have no encoding
        Assert.Equal("M 0 0 L 10 0 Z", Draw(font.GetOutline(1)));
        Assert.Equal(select == null ? "M 0 0 L 10 0 Z" : "M 0 0 L 0 10 Z", Draw(font.GetOutline(3)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void IndexesWithOffsetsOfAllSizesAreRead(int offSize)
    {
        var font = new CffFont(new Cff
        {
            Glyphs = { T2("endchar"), T2(0, 0, "rmoveto", -107, "callsubr", -107, "callgsubr", "endchar") }, OffSize = offSize,
            Strings = { "one" }, Charset = new byte[] { 0 }.Concat(U16(391)).ToArray(),
            LocalSubrs = new() { T2(5, "hlineto", "return") }, GlobalSubrs = { T2(5, "vlineto", "return") },
        }.Build());
        Assert.Equal(1, font.GlyphByName("one"));
        Assert.Equal("M 0 0 L 5 0 L 5 5 Z", Draw(font.GetOutline(1)));
    }

    [Fact]
    public void DamagedStructuresAreRejected()
    {
        var header = new byte[] { 1, 0, 4, 1 };
        var name = Index(new[] { Encoding.ASCII.GetBytes("X") });
        static void Rejected(byte[] data, string message) => Assert.Contains(message, Assert.Throws<PdfException>(() => new CffFont(data)).Message);
        Rejected(new byte[] { 1, 0, 4 }, "Invalid CFF font");
        Rejected(header.Concat(new byte[] { 0, 1, 5, 0, 0, 0, 0, 1 }).ToArray(), "Invalid CFF index");          // offSize 5
        Rejected(header.Concat(new byte[] { 0, 1, 0 }).ToArray(), "Invalid CFF index");                         // offSize 0
        Rejected(header.Concat(new byte[] { 0, 9, 2, 0, 1 }).ToArray(), "Invalid CFF index");                   // offsets beyond the data
        Rejected(header.Concat(name).Concat(new byte[] { 0, 0, 0, 0, 0, 0 }).ToArray(), "without top dictionary");
        Rejected(header.Concat(name).Concat(Index(new[] { DictNum(391).Append((byte)4).ToArray() })).Concat(new byte[] { 0, 0, 0, 0 }).ToArray(), "without CharStrings");
    }

    [Fact]
    public void DamagedOffsetsGiveEmptyStructures()
    {
        // a Private DICT beyond the data: no subroutines
        var font = new CffFont(new Cff
        {
            Glyphs = { T2("endchar"), T2(0, 0, "rmoveto", -107, "callsubr", 5, "hlineto", "endchar") },
            LocalSubrs = new() { T2(1, 1, "rlineto", "return") }, PrivateShift = 1_000_000,
        }.Build());
        Assert.Equal("M 0 0 L 5 0 Z", Draw(font.GetOutline(1)));

        // an FDSelect of an unknown format: all glyphs in font DICT 0
        font = new CffFont(new Cff
        {
            Glyphs = { T2("endchar"), T2(0, 0, "rmoveto", -107, "callsubr", "endchar") }, Charset = new byte[] { 0, 0, 7 },
            FdSubrs = new() { new() { T2(1, 0, "rlineto", "return") }, new() { T2(0, 1, "rlineto", "return") } }, FdSelect = new byte[] { 9, 1, 1 },
        }.Build());
        Assert.Equal(1, font.GlyphByCid(7));
        Assert.Equal("M 0 0 L 1 0 Z", Draw(font.GetOutline(1)));
    }

    // ------------------------------------------------------------------ PDF fonts with CFF programs

    private static PdfStream Program(byte[] data, string? subtype)
    {
        var stream = new PdfStream(data, compress: false);
        if (subtype != null) stream[PdfName.Subtype] = PdfName.Get(subtype);
        return stream;
    }

    private static PdfDictionary Descriptor(string key, PdfStream program, int flags = 4) => new(PdfName.Get("FontDescriptor"))
    {
        [PdfName.Get("FontName")] = PdfName.Get("MiTest"),
        [PdfName.Get("Flags")] = new PdfNumber(flags),
        [PdfName.Get(key)] = program,
    };

    /// <summary>A Type 0 font with Identity-H and a CIDFontType0 or CIDFontType2 descendant.</summary>
    private static PdfDictionary CompositeFont(string descendantType, PdfDictionary descriptor, PdfStream? cidToGid = null)
    {
        var descendant = new PdfDictionary(PdfName.Get("Font"))
        {
            [PdfName.Subtype] = PdfName.Get(descendantType),
            [PdfName.BaseFont] = PdfName.Get("MiTest"),
            [PdfName.Get("CIDSystemInfo")] = new PdfDictionary
            {
                [PdfName.Get("Registry")] = new PdfString("Adobe"), [PdfName.Get("Ordering")] = new PdfString("Identity"), [PdfName.Get("Supplement")] = new PdfNumber(0),
            },
            [PdfName.FontDescriptor] = descriptor,
        };
        if (cidToGid != null) descendant[PdfName.Get("CIDToGIDMap")] = cidToGid;
        return new PdfDictionary(PdfName.Get("Font"))
        {
            [PdfName.Subtype] = PdfName.Get("Type0"),
            [PdfName.BaseFont] = PdfName.Get("MiTest"),
            [PdfName.Encoding] = PdfName.Get("Identity-H"),
            [PdfName.DescendantFonts] = new PdfArray(descendant),
        };
    }

    private static PdfDictionary SimpleFont(string subtype, PdfDictionary descriptor, PdfObject? encoding = null)
    {
        var font = new PdfDictionary(PdfName.Get("Font"))
        {
            [PdfName.Subtype] = PdfName.Get(subtype),
            [PdfName.BaseFont] = PdfName.Get("MiTest"),
            [PdfName.FontDescriptor] = descriptor,
        };
        if (encoding != null) font[PdfName.Encoding] = encoding;
        return font;
    }

    private static DecodedGlyph Code(int code) => new(code, "", 0, false);

    private static DecodedGlyph Cid(int cid) => new(cid, "", 0, false, 2, cid);

    /// <summary>A CID-keyed CFF font: CIDs 100 (a line to the right) and 200 (a line up).</summary>
    private static byte[] CidCff() => new Cff
    {
        Glyphs = { T2("endchar"), T2(0, 0, "rmoveto", 10, "hlineto", "endchar"), T2(0, 0, "rmoveto", 10, "vlineto", "endchar") },
        Charset = new byte[] { 0 }.Concat(new[] { 100, 200 }.SelectMany(U16)).ToArray(),
        FdSubrs = new() { new() },
    }.Build();

    [Fact]
    public void CidKeyedCffProgramsAreDrawnByCid()
    {
        var outlines = FontOutlines.Load(CompositeFont("CIDFontType0", Descriptor("FontFile3", Program(CidCff(), "CIDFontType0C"))));
        Assert.Equal("M 0 0 L 10 0 Z", Draw(outlines.GetGlyph(Cid(100))));
        Assert.Equal("M 0 0 L 0 10 Z", Draw(outlines.GetGlyph(Cid(200))));
        Assert.Null(outlines.GetGlyph(Cid(150)));
        Assert.Null(outlines.GetGlyph(Cid(0)));
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), outlines.FontMatrix);
    }

    [Fact]
    public void OpenTypeProgramsWithCffOutlinesAreDrawn()
    {
        // OpenType ("OTTO") with a CFF table, as FontFile3 /OpenType: simple and CID-keyed
        var cff = new Cff
        {
            Glyphs = { T2("endchar"), T2(0, 0, "rmoveto", 10, "hlineto", "endchar"), T2(0, 0, "rmoveto", 20, "hlineto", "endchar"), T2(0, 0, "rmoveto", 30, "hlineto", "endchar") },
            Strings = { "alpha", "beta", "gamma" }, Charset = new byte[] { 0 }.Concat(new[] { 391, 392, 393 }.SelectMany(U16)).ToArray(),
            Encoding = new byte[] { 0, 2, 0x61, 0x62 },
        }.Build();
        var openType = TestFonts.Sfnt(0x4F54544F, ("CFF ", cff));
        var differences = new PdfDictionary { [PdfName.Differences] = new PdfArray(new PdfNumber(65), PdfName.Get("gamma"), PdfName.Get("delta")) };
        var simple = FontOutlines.Load(SimpleFont("Type1", Descriptor("FontFile3", Program(openType, "OpenType")), differences));
        Assert.Equal("M 0 0 L 30 0 Z", Draw(simple.GetGlyph(Code(65))));  // by its name in Differences
        Assert.Equal("M 0 0 L 20 0 Z", Draw(simple.GetGlyph(Code(0x62)))); // by the encoding of the CFF program
        Assert.Equal("M 0 0 L 10 0 Z", Draw(simple.GetGlyph(Code(1))));    // without cmap: the code is the glyph
        Assert.Null(simple.GetGlyph(Code(66)));                           // delta: no such glyph; code 66 is beyond the glyphs

        // the program recognized by its first bytes, without /Subtype
        var composite = FontOutlines.Load(CompositeFont("CIDFontType0", Descriptor("FontFile3", Program(TestFonts.Sfnt(0x4F54544F, ("CFF ", CidCff())), null))));
        Assert.Equal("M 0 0 L 0 10 Z", Draw(composite.GetGlyph(Cid(200))));
        Assert.Null(composite.GetGlyph(Cid(300)));
    }

    [Fact]
    public void ACidToGidMapStreamSelectsTheGlyphs()
    {
        var trueType = TestFonts.TrueType(TestFonts.SquareGlyph(), TestFonts.SquareGlyph(100), TestFonts.SquareGlyph(200));
        var map = new PdfStream(new byte[] { 0, 0, 0, 2, 0, 1 }, compress: false);
        var outlines = FontOutlines.Load(CompositeFont("CIDFontType2", Descriptor("FontFile2", Program(trueType, null)), map));
        Assert.Equal("M 0 0 L 200 0 L 200 200 L 0 200 L 0 0 Z", Draw(outlines.GetGlyph(Cid(1))));
        Assert.Equal("M 0 0 L 100 0 L 100 100 L 0 100 L 0 0 Z", Draw(outlines.GetGlyph(Cid(2))));
        Assert.Null(outlines.GetGlyph(Cid(0)));
        Assert.Null(outlines.GetGlyph(Cid(3))); // beyond the map
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), outlines.FontMatrix);
    }

    [Theory]
    [InlineData("windows unicode", false, "A", 2)]          // nonsymbolic: the name's Unicode in the (3,1) cmap
    [InlineData("windows symbol", true, null, 3)]          // symbolic: the code in the (3,0) cmap, also from F000
    [InlineData("mac", true, null, 1)]                     // the (1,0) cmap
    [InlineData("post", false, "alpha", 3)]                // the glyph name in the post table
    [InlineData("none", true, null, 65)]                   // no cmap: the code is the glyph
    public void SimpleTrueTypeFontsFindTheirGlyphs(string cmap, bool symbolic, string? name, int glyph)
    {
        var tables = cmap switch
        {
            "windows unicode" => new[] { ("cmap", TestFonts.Cmap((3, 1, TestFonts.CmapFormat6(65, 2)))) },
            "windows symbol" => new[] { ("cmap", TestFonts.Cmap((3, 0, TestFonts.CmapFormat6(0xF041, 3)))) },
            "mac" => new[] { ("cmap", TestFonts.Cmap((1, 0, TestFonts.CmapFormat0((65, 1))))) },
            "post" => new[] { ("post", TestFonts.Post("a", "b", "c", "alpha")) },
            _ => Array.Empty<(string, byte[])>(),
        };
        var glyphs = new List<byte[]> { Array.Empty<byte>() };
        for (int size = 1; glyphs.Count < 70; size++) glyphs.Add(TestFonts.SquareGlyph(size * 10));
        var program = TestFonts.TrueType(false, tables, glyphs.ToArray());
        PdfObject? encoding = name == null ? null : new PdfDictionary { [PdfName.Differences] = new PdfArray(new PdfNumber(65), PdfName.Get(name)) };
        var outlines = FontOutlines.Load(SimpleFont("TrueType", Descriptor("FontFile2", Program(program, null), symbolic ? 4 : 32), encoding));
        int size10 = glyph * 10;
        Assert.Equal($"M 0 0 L {size10} 0 L {size10} {size10} L 0 {size10} L 0 0 Z", Draw(outlines.GetGlyph(Code(65))));
    }

    [Fact]
    public void ADamagedProgramIsReplacedByTheSubstituteWithAWarning()
    {
        var doc = PdfDocument.Create();
        var substitute = new SfntFont(TestFonts.TrueType(TestFonts.SquareGlyph())) { FileName = "substitute.ttf" };
        using (DiagnosticContext.Enter(doc))
        {
            var damaged = FontOutlines.Load(SimpleFont("Type1", Descriptor("FontFile3", Program(new byte[] { 1, 0, 4 }, "Type1C"))), (_, _) => substitute);
            Assert.Null(damaged.GetGlyph(Code(65))); // the substitute has no cmap for the text
            var missing = FontOutlines.Load(CompositeFont("CIDFontType0", new PdfDictionary(PdfName.Get("FontDescriptor"))), (_, _) => null);
            Assert.Null(missing.GetGlyph(Cid(1)));
        }
        Assert.Contains(doc.Diagnostics, d => d.Code == PdfDiagnosticCode.FontDamaged && d.Message.Contains("substitute.ttf", StringComparison.Ordinal));
        Assert.Contains(doc.Diagnostics, d => d.Code == PdfDiagnosticCode.FontMissing);
    }
}
