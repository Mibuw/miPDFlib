using System.Globalization;
using System.Text;
using MiPdf.Fonts.Programs;
using MiPdf.Graphics;
using MiPdf.PostScript.Fonts;
using MiPdf.PostScript.Graphics;

namespace MiPdf.Tests.Rendering;

/// <summary>
/// The Type 1 font parser of the renderer (Adobe Type 1 Font Format) with font programs built here: the PFA, PFB and
/// hexadecimal layouts, the clear-text encoding and font matrix, the private part with lenIV, Subrs and CharStrings,
/// and every charstring command with its exact outline. The same charstrings are run by the Type 1 interpreter of
/// miPDFlib.PostScript, which must give the same outlines.
/// </summary>
public class Type1FontTests
{
    private static readonly Dictionary<string, int> Operators = new()
    {
        ["hstem"] = 1, ["vstem"] = 3, ["vmoveto"] = 4, ["rlineto"] = 5, ["hlineto"] = 6, ["vlineto"] = 7, ["rrcurveto"] = 8,
        ["closepath"] = 9, ["callsubr"] = 10, ["return"] = 11, ["hsbw"] = 13, ["endchar"] = 14, ["rmoveto"] = 21,
        ["hmoveto"] = 22, ["vhcurveto"] = 30, ["hvcurveto"] = 31,
    };

    private static readonly Dictionary<string, int> Escapes = new()
    {
        ["dotsection"] = 0, ["vstem3"] = 1, ["hstem3"] = 2, ["seac"] = 6, ["sbw"] = 7, ["div"] = 12, ["callothersubr"] = 16,
        ["pop"] = 17, ["setcurrentpoint"] = 33,
    };

    /// <summary>A Type 1 charstring (not encrypted) of integers and command names.</summary>
    internal static byte[] T1(params object[] items)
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
                    bytes.AddRange(new byte[] { 255, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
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

    /// <summary>A Type 1 font program: clear text, then the eexec-encrypted private part.</summary>
    internal sealed class Type1
    {
        public string Clear { get; init; } = "/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n/Encoding StandardEncoding def\n";
        public int? LenIV { get; init; }   // null: no entry (4 is the default)
        public List<byte[]> Subrs { get; init; } = new();
        public List<(string Name, byte[] Code)> Glyphs { get; init; } = new();

        private byte[] Encrypted(byte[] charString) => LenIV == -1 ? charString
            : Type1Charstrings.Encrypt(charString, Type1Charstrings.CharstringKey, new byte[LenIV ?? 4]);

        /// <summary>The private part before eexec encryption.</summary>
        public byte[] Private()
        {
            var priv = new MemoryStream();
            void Text(string s) => priv.Write(Encoding.ASCII.GetBytes(s));
            void Binary(string prefix, byte[] code, string suffix)
            {
                var encrypted = Encrypted(code);
                Text($"{prefix} {encrypted.Length} RD ");
                priv.Write(encrypted);
                Text($" {suffix}\n");
            }
            Text("dup /Private 8 dict dup begin\n/RD{string currentfile exch readstring pop}executeonly def\n" +
                 "/ND{noaccess def}executeonly def\n/NP{noaccess put}executeonly def\n");
            if (LenIV != null) Text($"/lenIV {LenIV} def\n");
            Text($"/Subrs {Subrs.Count} array\n");
            for (int i = 0; i < Subrs.Count; i++) Binary($"dup {i}", Subrs[i], "NP");
            Text($"ND\n2 index /CharStrings {Glyphs.Count} dict dup begin\n");
            foreach (var (name, code) in Glyphs) Binary("/" + name, code, "ND");
            Text("end\nend\nreadonly put\nput\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
            return priv.ToArray();
        }

        public byte[] Build(out int clearLength, string layout = "binary") => Program(Clear, Private(), out clearLength, layout);
    }

    /// <summary>
    /// A font program from its clear text (without the eexec line) and private part, as PFA with a binary or
    /// hexadecimal private part or as PFB. The clear text length is given as the PDF would (0 if not known).
    /// </summary>
    internal static byte[] Program(string clearText, byte[] privatePart, out int clearLength, string layout)
    {
        var clear = Encoding.ASCII.GetBytes("%!PS-AdobeFont-1.0: MiTest 001\n/FontName /MiTest def\n" + clearText + "currentfile eexec\n");
        var encrypted = Type1Charstrings.Encrypt(privatePart, Type1Charstrings.EexecKey, new byte[4]);
        var trailer = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(new string('0', 64) + "\n", 8)) + "cleartomark\n");
        clearLength = clear.Length;
        switch (layout)
        {
            case "hex":
            {
                string hex = Convert.ToHexString(encrypted);
                var lines = Enumerable.Range(0, (hex.Length + 63) / 64).Select(i => hex.Substring(i * 64, Math.Min(64, hex.Length - i * 64)));
                return clear.Concat(Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n")).Concat(trailer).ToArray();
            }
            case "pfb":
            {
                static byte[] Segment(int type, byte[] data) => new byte[] { 0x80, (byte)type }.Concat(BitConverter.GetBytes(data.Length)).Concat(data).ToArray();
                clearLength = 0;
                return Segment(1, clear).Concat(Segment(2, encrypted)).Concat(Segment(1, trailer)).Concat(new byte[] { 0x80, 3 }).ToArray();
            }
            case "unknown length":
                clearLength = 0;
                return clear.Concat(encrypted).ToArray();
            case "wrong length":
                clearLength = 1_000_000;
                return clear.Concat(encrypted).ToArray();
            default:
                return clear.Concat(encrypted).ToArray();
        }
    }

    // ------------------------------------------------------------------ the glyphs

    /// <summary>
    /// The standard Subrs 0 to 3 for flex and hint replacement (Adobe Type 1 Font Format, chapter 8) and subroutine 4
    /// with hints, 5 that draws.
    /// </summary>
    private static readonly List<byte[]> StandardSubrs = new()
    {
        T1(3, 0, "callothersubr", "pop", "pop", "setcurrentpoint", "return"),
        T1(0, 1, "callothersubr", "return"),
        T1(0, 2, "callothersubr", "return"),
        T1("return"),
        T1(0, 20, "hstem", 0, 30, "vstem", "return"),
        T1(0, 100, "rlineto", "return"),
    };

    /// <summary>Glyphs with every charstring command, and the outlines the renderer gives them.</summary>
    private static readonly (string Name, byte[] Code, string Outline)[] Glyphs =
    {
        (".notdef", T1(0, 500, "hsbw", "endchar"), ""),
        ("square", T1(50, 600, "hsbw", 0, 0, "rmoveto", 500, "hlineto", 500, "vlineto", -500, "hlineto", "closepath", "endchar"),
            "M 50 0 L 550 0 L 550 500 L 50 500 Z"),
        // closepath keeps the current point: the next move is relative to the point before it
        ("moves", T1(0, 500, "hsbw", 100, "hmoveto", 50, "vmoveto", 10, 20, "rlineto", 30, 0, "rlineto", "closepath", 200, 0, "rmoveto", 0, 40, "rlineto", "closepath", "endchar"),
            "M 100 50 L 110 70 L 140 70 Z M 340 70 L 340 110 Z"),
        ("curves", T1(0, 500, "hsbw", 0, 0, "rmoveto", 10, 0, 20, 10, 0, 20, "rrcurveto", 10, 10, 10, 10, "vhcurveto", 10, 10, -10, -10, "hvcurveto", "closepath", "endchar"),
            "M 0 0 C 10 0 30 10 30 30 C 30 40 40 50 50 50 C 60 50 70 40 70 30 Z"),
        ("sbw", T1(20, 30, 700, 50, "sbw", 0, 0, "rmoveto", 100, 0, "rlineto", "endchar"), "M 20 30 L 120 30 Z"),
        ("subr", T1(0, 500, "hsbw", 0, 0, "rmoveto", 5, "callsubr", 100, 0, "rlineto", "closepath", "endchar"), "M 0 0 L 0 100 L 100 100 Z"),
        // flex: seven points (the reference point first), each relative to the one before, then Subrs 0 ends it
        ("flex", T1(0, 500, "hsbw", 0, 0, "rmoveto", 1, "callsubr", 30, 10, "rmoveto", 2, "callsubr", -20, 0, "rmoveto", 2, "callsubr",
                10, 10, "rmoveto", 2, "callsubr", 10, 0, "rmoveto", 2, "callsubr", 10, 0, "rmoveto", 2, "callsubr", 10, -10, "rmoveto", 2, "callsubr",
                10, -10, "rmoveto", 2, "callsubr", 50, 60, 0, 0, "callsubr", 0, -10, "rlineto", "closepath", "endchar"),
            "M 0 0 C 10 10 20 20 30 20 C 40 20 50 10 60 0 L 60 -10 Z"),
        // flex as the first curve after the move, and in the middle of a contour
        ("flexmiddle", T1(0, 500, "hsbw", 0, 0, "rmoveto", 0, 50, "rlineto", 1, "callsubr", 30, 0, "rmoveto", 2, "callsubr", -20, 10, "rmoveto", 2, "callsubr",
                10, 0, "rmoveto", 2, "callsubr", 10, 0, "rmoveto", 2, "callsubr", 10, 0, "rmoveto", 2, "callsubr", 10, -10, "rmoveto", 2, "callsubr",
                10, 0, "rmoveto", 2, "callsubr", 50, 60, 50, 0, "callsubr", "closepath", "endchar"),
            "M 0 0 L 0 50 C 10 60 20 60 30 60 C 40 60 50 50 60 50 Z"),
        // hint replacement (othersubr 3), hints and dotsection draw nothing
        ("hints", T1(0, 500, "hsbw", 0, 50, "hstem", 0, 50, "vstem", 0, 0, "rmoveto", 4, 1, 3, "callothersubr", "pop", "callsubr", 50, 0, "rlineto",
                "dotsection", 0, 10, 20, 10, 40, 10, "vstem3", 0, 10, 20, 10, 40, 10, "hstem3", 0, 50, "rlineto", "closepath", "endchar"),
            "M 0 0 L 50 0 L 50 50 Z"),
        // an unknown othersubr returns its arguments, the first one first
        ("othersubr", T1(0, 500, "hsbw", 7, 8, 2, 9, "callothersubr", "pop", "pop", "rmoveto", 10, 0, "rlineto", "endchar"), "M 7 8 L 17 8 Z"),
        ("div", T1(0, 500, "hsbw", 0, 0, "rmoveto", 100, 4, "div", 0, "rlineto", 0, 1000, 8, "div", "rlineto", 3000, 2, "div", -2000, "rlineto", "closepath", "endchar"),
            "M 0 0 L 25 0 L 25 125 L 1525 -1875 Z"),
        // seac: the accent's origin at adx ady from the base's, shifted by the side bearings of the character and the accent
        ("A", T1(30, 600, "hsbw", 0, 0, "rmoveto", 500, "hlineto", 500, "vlineto", "closepath", "endchar"), "M 30 0 L 530 0 L 530 500 Z"),
        ("acute", T1(20, 300, "hsbw", 0, 0, "rmoveto", 50, "hlineto", 50, "vlineto", "closepath", "endchar"), "M 20 0 L 70 0 L 70 50 Z"),
        ("Aacute", T1(30, 600, "hsbw", 20, 100, 200, 65, 194, "seac"), "M 30 0 L 530 0 L 530 500 Z M 130 200 L 180 200 L 180 250 Z"),
        // lines after hsbw or closepath start at the current point
        ("nomove", T1(50, 500, "hsbw", 100, 0, "rlineto", 0, 100, "rlineto", "closepath", "endchar"), "M 50 0 L 150 0 L 150 100 Z"),
        ("afterclose", T1(0, 500, "hsbw", 0, 0, "rmoveto", 100, "hlineto", 0, 100, "rlineto", "closepath", 0, 50, "rlineto", 50, 0, "rlineto", "closepath", "endchar"),
            "M 0 0 L 100 0 L 100 100 Z M 100 100 L 100 150 L 150 150 Z"),
    };

    private static Type1Font Font(string layout = "binary", int? lenIV = null)
    {
        var data = new Type1 { Subrs = StandardSubrs, Glyphs = Glyphs.Select(g => (g.Name, g.Code)).ToList(), LenIV = lenIV }.Build(out int clearLength, layout);
        return new Type1Font(data, clearLength);
    }

    public static TheoryData<string> GlyphNames => new(Glyphs.Select(g => g.Name));

    [Theory]
    [MemberData(nameof(GlyphNames))]
    public void CharstringCommandsDrawTheirOutlines(string name)
    {
        var font = Font();
        Assert.True(font.HasGlyph(name));
        Assert.Equal(Glyphs.Single(g => g.Name == name).Outline, CffFontTests.Draw(font.GetOutline(name)));
    }

    // ------------------------------------------------------------------ the PostScript interpreter

    /// <summary>The subpaths of an outline with their points; closing marks are left out (both close the same way).</summary>
    private static string Subpaths(IEnumerable<(char Kind, double[] Points)> segments)
    {
        var subpaths = new List<List<string>>();
        foreach (var (kind, points) in segments)
        {
            if (kind == 'Z') continue;
            if (kind == 'M') subpaths.Add(new List<string>());
            subpaths[^1].Add(kind + " " + string.Join(" ", points.Select(v => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture))));
        }
        return string.Join(" | ", subpaths.Where(s => s.Count > 1).Select(s => string.Join(" ", s)));
    }

    private static IEnumerable<(char, double[])> Segments(PathGeometry path) => path.Segments.Select(s => s.Kind switch
    {
        PathGeometry.Kind.Move => ('M', new[] { s.X1, s.Y1 }),
        PathGeometry.Kind.Line => ('L', new[] { s.X1, s.Y1 }),
        PathGeometry.Kind.Curve => ('C', new[] { s.X1, s.Y1, s.X2, s.Y2, s.X3, s.Y3 }),
        _ => ('Z', Array.Empty<double>()),
    });

    private static IEnumerable<(char, double[])> Segments(GlyphOutline outline) => outline.Segments.Select(s => s.Kind switch
    {
        PsSegmentKind.MoveTo => ('M', new[] { s.X3, s.Y3 }),
        PsSegmentKind.LineTo => ('L', new[] { s.X3, s.Y3 }),
        PsSegmentKind.CurveTo => ('C', new[] { s.X1, s.Y1, s.X2, s.Y2, s.X3, s.Y3 }),
        _ => ('Z', Array.Empty<double>()),
    });

    private static GlyphOutline? PostScriptOutline(string name) => Type1Charstrings.Run(Glyphs.Single(g => g.Name == name).Code,
        i => i >= 0 && i < StandardSubrs.Count ? StandardSubrs[i] : null,
        n => Glyphs.FirstOrDefault(g => g.Name == n).Code);

    [Theory]
    [MemberData(nameof(GlyphNames))]
    public void ThePostScriptInterpreterGivesTheSameOutlines(string name)
    {
        var rendered = Font().GetOutline(name)!;
        var postScript = PostScriptOutline(name)!;
        Assert.Equal(Subpaths(Segments(rendered)), Subpaths(Segments(postScript)));
    }

    [Fact]
    public void ThePostScriptInterpreterGivesTheAdvances()
    {
        Assert.Equal((600.0, 0.0), (PostScriptOutline("square")!.AdvanceX, PostScriptOutline("square")!.AdvanceY));
        Assert.Equal((700.0, 50.0), (PostScriptOutline("sbw")!.AdvanceX, PostScriptOutline("sbw")!.AdvanceY));
        // an accented character keeps its own advance; the parts are named for embedding
        var accented = PostScriptOutline("Aacute")!;
        Assert.Equal(600, accented.AdvanceX);
        Assert.Equal(("A", "acute"), (accented.SeacBase, accented.SeacAccent));
    }

    // ------------------------------------------------------------------ the font program

    [Theory]
    [InlineData("binary")]
    [InlineData("hex")]
    [InlineData("pfb")]
    [InlineData("unknown length")]
    [InlineData("wrong length")]
    public void FontProgramsOfAllLayoutsAreRead(string layout)
    {
        var font = Font(layout);
        Assert.Equal("M 50 0 L 550 0 L 550 500 L 50 500 Z", CffFontTests.Draw(font.GetOutline("square")));
        Assert.Equal("M 30 0 L 530 0 L 530 500 Z M 130 200 L 180 200 L 180 250 Z", CffFontTests.Draw(font.GetOutline("Aacute")));
        Assert.Equal("A", font.NameForCode(65));
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(4)]
    [InlineData(0)]
    [InlineData(-1)] // not encrypted
    public void LenIVGivesTheCharstringEncryption(int? lenIV)
    {
        var font = Font(lenIV: lenIV);
        Assert.Equal("M 0 0 L 0 100 L 100 100 Z", CffFontTests.Draw(font.GetOutline("subr")));
    }

    [Fact]
    public void TheClearTextGivesTheEncodingAndTheFontMatrix()
    {
        var glyphs = new List<(string, byte[])> { ("alpha", Glyphs[1].Code) };
        Type1Font Read(string clear) => new(new Type1 { Clear = clear, Glyphs = glyphs }.Build(out int length), length);

        var font = Read("/FontMatrix [0.0005 0 0.0001 0.0005 10 -20] readonly def\n/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n" +
                        "dup 65 /alpha put\ndup 300 /toolarge put\ndup x /notanumber put\ndup 66 /beta put\nreadonly def\n");
        Assert.Equal(new Matrix(0.0005, 0, 0.0001, 0.0005, 10, -20), font.FontMatrix);
        Assert.Equal("alpha", font.NameForCode(65));
        Assert.Equal("beta", font.NameForCode(66));
        Assert.Null(font.NameForCode(67));
        Assert.Null(font.NameForCode(300));
        Assert.Null(font.NameForCode(-1));

        font = Read("/FontMatrix [0.001 0 0 0.001 0] readonly def\n/Encoding 256 array\ndup 97 /alpha put def\n");
        Assert.Equal("alpha", font.NameForCode(97));
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix); // five numbers: the default

        font = Read("/FontMatrix [a b c d e f] readonly def\n/Encoding StandardEncoding def\n");
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix);
        Assert.Equal("acute", font.NameForCode(0xC2));

        font = Read("/FontMatrix [0.001 0 0 0.001 0 0 readonly def\n");
        Assert.Null(font.NameForCode(65)); // no encoding
        Assert.True(font.HasGlyph("alpha"));
    }

    [Fact]
    public void DamagedEntriesOfThePrivatePartAreSkipped()
    {
        var square = Glyphs[1].Code;
        var priv = new MemoryStream();
        void Text(string s) => priv.Write(Encoding.ASCII.GetBytes(s));
        void Binary(string prefix, byte[] code, string suffix)
        {
            var encrypted = Type1Charstrings.Encrypt(code, Type1Charstrings.CharstringKey, new byte[4]);
            Text($"{prefix} {encrypted.Length} RD ");
            priv.Write(encrypted);
            Text($" {suffix}\n");
        }
        Text("dup /Private 8 dict dup begin\n/lenIV 4 def\n/Subrs 4 array\n");
        Text("dup x 5 RD xxxxx NP\n");                  // not a subroutine number
        Text("dup 1 99999 RD xx NP\n");                  // longer than the data
        Binary("dup 3", T1(0, 100, "rlineto", "return"), "NP"); // 0 to 2 are left empty
        Text("ND\n2 index /CharStrings 4 dict dup begin\n");
        Text("/broken notanumber RD xx ND\n");
        Binary("/square", square, "ND");
        Binary("/calls", T1(0, 500, "hsbw", 0, 0, "rmoveto", 1, "callsubr", 3, "callsubr", 9, "callsubr", "callsubr", 10, 0, "rlineto", "endchar"), "ND");
        Text("/long 99999 RD xx ND\n");
        Text("end\nend\nreadonly put\nput\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
        var font = new Type1Font(Program("/Encoding StandardEncoding def\n", priv.ToArray(), out int clearLength, "binary"), clearLength);
        Assert.False(font.HasGlyph("broken"));
        Assert.False(font.HasGlyph("long"));
        Assert.Equal("M 50 0 L 550 0 L 550 500 L 50 500 Z", CffFontTests.Draw(font.GetOutline("square")));
        // subroutine 1 is empty, 3 draws, 9 does not exist, a call without a number does nothing
        Assert.Equal("M 0 0 L 0 100 L 10 100 Z", CffFontTests.Draw(font.GetOutline("calls")));
        Assert.Null(font.GetOutline("missing"));
    }

    [Fact]
    public void AFontWithoutPrivatePartHasNoGlyphs()
    {
        var data = Encoding.ASCII.GetBytes("%!PS-AdobeFont-1.0: MiTest\n/Encoding StandardEncoding def\n");
        var font = new Type1Font(data, 0);
        Assert.Equal("A", font.NameForCode(65));
        Assert.False(font.HasGlyph("A"));
        // a PFB whose segment is longer than the file
        var pfb = new byte[] { 0x80, 1, 0xFF, 0xFF, 0, 0, 1, 2, 3 };
        Assert.False(new Type1Font(pfb, 0).HasGlyph(".notdef"));
    }

    [Fact]
    public void DamagedCharstringsKeepTheOutlineDrawnBefore()
    {
        var overflow = new List<object> { 0, 500, "hsbw", 0, 0, "rmoveto", 10, 0, "rlineto" };
        overflow.AddRange(Enumerable.Repeat((object)1, 65));
        var glyphs = new List<(string, byte[])>
        {
            ("overflow", T1(overflow.ToArray())),
            ("truncated", T1(0, 500, "hsbw", 0, 0, "rmoveto", 10, 0, "rlineto").Append((byte)255).Append((byte)1).ToArray()),
            ("self", T1(0, 500, "hsbw", 0, 0, 0, 65, 65, "seac")), // an accented character of itself
        };
        // A as code 65 of the standard encoding is the glyph "self" here
        glyphs.Add(("A", glyphs[2].Item2));
        var font = new Type1Font(new Type1 { Glyphs = glyphs }.Build(out int clearLength), clearLength);
        Assert.Equal("M 0 0 L 10 0", CffFontTests.Draw(font.GetOutline("overflow")));
        Assert.Equal("M 0 0 L 10 0", CffFontTests.Draw(font.GetOutline("truncated")));
        Assert.Equal("", CffFontTests.Draw(font.GetOutline("A")));
    }
}
