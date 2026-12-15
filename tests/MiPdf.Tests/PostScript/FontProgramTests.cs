using System.Globalization;
using System.Text;
using MiPdf.Fonts.TrueType;
using MiPdf.Objects;
using MiPdf.PostScript;
using MiPdf.PostScript.Fonts;
using MiPdf.PostScript.Graphics;
using MiPdf.PostScript.Interpreter;
using MiPdf.Rendering;
using MiPdf.Tests.Rendering;

namespace MiPdf.Tests.PostScript;

/// <summary>
/// The font programs of the PostScript interpreter in detail: TrueType outlines of Type 42 and CIDFontType 2 fonts
/// (on- and off-curve points, composite glyphs, CID maps), CIDFontType 0 fonts with their glyph data after StartData,
/// CMaps with all their blocks, the mappings of composite fonts, metrics and the widths of the standard fonts. Glyph
/// widths and outlines are measured with stringwidth, charpath and pathbbox; the fonts are built here.
/// </summary>
public class FontProgramTests
{
    private static string Run(string program)
    {
        using var doc = FontTests.Convert(FontTests.Page + program, out var result);
        Assert.Null(result.ErrorName);
        return result.Output;
    }

    /// <summary>Runs a program and renders its page: the output of the program, the PDF read again and the page.</summary>
    private static (string Output, PdfDocument Doc, RenderedPage Page) Render(string program)
    {
        using var doc = FontTests.Convert(FontTests.Page + program, out var result);
        Assert.Null(result.ErrorName);
        var reopened = PdfDocument.Open(doc.ToArray());
        return (result.Output, reopened, PdfRenderer.Render(reopened.GetPage(1), new PdfRenderOptions { Dpi = 72 }));
    }

    private static string Lines(params object[] values) => string.Concat(values.Select(v => string.Format(CultureInfo.InvariantCulture, "{0}\n", v)));

    private static string HexString(byte[] bytes) => "<" + Convert.ToHexString(bytes) + ">";

    /// <summary>The bounding box of the outline of each string (charpath at the origin), as integers.</summary>
    private static string Boxes(params string[] strings) =>
        "[ " + string.Join(" ", strings) + " ] { newpath 0 0 moveto false charpath [ pathbbox ] { round cvi = } forall } forall ";

    private static string N(double v)
    {
        double r = Math.Round(v, 3);
        return (r == 0 ? 0 : r).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string Draw(GlyphOutline? outline) => outline == null ? "none" : string.Join(" ", outline.Segments.Select(s => s.Kind switch
    {
        PsSegmentKind.MoveTo => $"M {N(s.X3)} {N(s.Y3)}",
        PsSegmentKind.LineTo => $"L {N(s.X3)} {N(s.Y3)}",
        PsSegmentKind.CurveTo => $"C {N(s.X1)} {N(s.Y1)} {N(s.X2)} {N(s.Y2)} {N(s.X3)} {N(s.Y3)}",
        _ => "Z",
    }));

    // ------------------------------------------------------------------ TrueType outlines

    private const string Square500 = "M 0 0 L 0.5 0 L 0.5 0.5 L 0 0.5 L 0 0 Z";

    /// <summary>TrueType glyphs and their outlines in glyph space (1 em = 1000 units = 1).</summary>
    private static readonly (byte[] Glyph, string Outline)[] TrueTypeGlyphs =
    {
        (TestFonts.SquareGlyph(), Square500),
        // an off-curve point between two on-curve points: one quadratic spline as a cubic curve
        (TestFonts.SimpleGlyph(new[] { (0, 0, true), (300, 0, false), (300, 300, true) }),
            "M 0 0 C 0.2 0 0.3 0.1 0.3 0.3 L 0 0 Z"),
        // only off-curve points: the curves start and end at the midpoints between them
        (TestFonts.SimpleGlyph(new[] { (0, 0, false), (600, 0, false), (600, 600, false), (0, 600, false) }),
            "M 0.3 0 C 0.5 0 0.6 0.1 0.6 0.3 C 0.6 0.5 0.5 0.6 0.3 0.6 C 0.1 0.6 0 0.5 0 0.3 C 0 0.1 0.1 0 0.3 0 Z"),
        // a contour of a single point draws nothing
        (TestFonts.SimpleGlyph(new[] { (50, 50, true) }, new[] { (0, 0, true), (100, 0, true) }), "M 0 0 L 0.1 0 L 0 0 Z"),
        // components with byte offsets, then with word offsets and a scale
        (TestFonts.CompositeOf(TestFonts.Component(0x22, 0, 10, 20), TestFonts.Component(0x0B, 0, 1000, -100, 0.5)),
            "M 0.01 0.02 L 0.51 0.02 L 0.51 0.52 L 0.01 0.52 L 0.01 0.02 Z M 1 -0.1 L 1.25 -0.1 L 1.25 0.15 L 1 0.15 L 1 -0.1 Z"),
        // scales of x and y, then a 2x2 transformation (a quarter turn)
        (TestFonts.CompositeOf(TestFonts.Component(0x62, 0, 0, 0, 1.5, 0.5), TestFonts.Component(0x82, 0, 0, 0, 0, 1, -1, 0)),
            "M 0 0 L 0.75 0 L 0.75 0.25 L 0 0.25 L 0 0 Z M 0 0 L 0 0.5 L -0.5 0.5 L -0.5 0 L 0 0 Z"),
        // offsets given as point numbers: the component is placed at the origin
        (TestFonts.CompositeOf(TestFonts.Component(0x00, 0, 5, 5)), Square500),
        // a composite of a composite
        (TestFonts.CompositeOf(TestFonts.Component(0x02, 6, 0, 100)), "M 0 0.1 L 0.5 0.1 L 0.5 0.6 L 0 0.6 L 0 0.1 Z"),
        // a composite of itself ends at the nesting limit
        (TestFonts.CompositeOf(TestFonts.Component(0x02, 8, 0, 0)), ""),
        // an empty glyph
        (Array.Empty<byte>(), ""),
        // a component outside the font is left out
        (TestFonts.CompositeOf(TestFonts.Component(0x22, 99, 0, 0), TestFonts.Component(0x02, 0, 0, 0)), Square500),
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrueTypeGlyphsGiveTheirOutlinesInGlyphSpace(bool shortLoca)
    {
        var sfnt = new TrueTypeFont(TestFonts.TrueType(shortLoca, Array.Empty<(string, byte[])>(), TrueTypeGlyphs.Select(g => g.Glyph).ToArray()));
        var font = new PsFont { Kind = PsFontKind.Type42, Sfnt = sfnt };
        for (int gid = 0; gid < TrueTypeGlyphs.Length; gid++)
            Assert.Equal((gid, TrueTypeGlyphs[gid].Outline), (gid, Draw(font.TrueTypeOutline(gid))));
        // a glyph outside the font has an empty outline, a font without TrueType data none
        Assert.Equal("", Draw(font.TrueTypeOutline(TrueTypeGlyphs.Length + 5)));
        Assert.Null(new PsFont { Kind = PsFontKind.Type42 }.TrueTypeOutline(1));
    }

    /// <summary>A TrueType font: glyph 0 a square of 100 units, then the given glyphs.</summary>
    private static string Sfnts(bool shortLoca, params byte[][] glyphs) =>
        "[" + HexString(TestFonts.TrueType(shortLoca, Array.Empty<(string, byte[])>(), glyphs.Prepend(TestFonts.SquareGlyph(100)).ToArray())) + "]";

    [Fact]
    public void Type42GlyphsAreFoundThroughCharStringsAndGlyphDirectory()
    {
        var curve = TestFonts.SimpleGlyph(new[] { (0, 0, true), (600, 0, false), (600, 600, true) });
        string output = Run(
            "/TT 12 dict begin /FontType 42 def /FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def /Encoding StandardEncoding def " +
            $"/sfnts {Sfnts(true, TestFonts.SquareGlyph(), curve, TestFonts.SquareGlyph(700))} def " +
            // GlyphDirectory has another glyph 3; its empty strings leave the glyphs of the glyf table
            $"/GlyphDirectory [() () () {HexString(TestFonts.SquareGlyph(300))}] def " +
            "/CharStrings 8 dict dup begin /.notdef 0 def /A 1 def /B 2 def /C 3 def /D 99 def /E (x) def end def " +
            "currentdict end /TT exch definefont pop /TT findfont 100 scalefont setfont " +
            Boxes("(A)", "(B)", "(C)", "(D)", "(E)") + "(AB) stringwidth pop round cvi =");
        // a glyph index outside the font or no index at all gives glyph 0; without hmtx the advance is half an em
        Assert.Equal(Lines(0, 0, 50, 50, 0, 0, 60, 60, 0, 0, 30, 30, 0, 0, 10, 10, 0, 0, 10, 10, 100), output);
    }

    [Theory]
    [InlineData("", 50)]
    [InlineData("/CIDMap 1 def", 30)]
    [InlineData("/CIDMap << 1 2 >> def", 30)]
    [InlineData("/CIDMap <0000 0002 0001> def", 30)]
    [InlineData("/CIDMap [<0000> <00020001>] def", 30)]
    [InlineData("/CIDMap <000201> def /GDBytes 1 def", 30)]
    public void CidFontType2MapsCidsToGlyphs(string cidMap, int size)
    {
        string output = Run(
            "/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /TT2 def /CIDFontType 2 def /FontType 11 def " +
            "/FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def /CIDCount 10 def /GDBytes 2 def " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def " +
            $"/sfnts {Sfnts(false, TestFonts.SquareGlyph(), TestFonts.SquareGlyph(300))} def {cidMap} " +
            "CIDFontName currentdict /CIDFont defineresource pop end end " +
            "/C2 /Identity-H [/TT2] composefont 100 scalefont setfont " + Boxes("<0001>", "<0005>"));
        // CID 5 has no glyph in any of the maps: glyph 0
        Assert.Equal(Lines(0, 0, size, size, 0, 0, 10, 10), output);
    }

    // ------------------------------------------------------------------ CIDFontType 0

    private static byte[] U16(int v) => new[] { (byte)(v >> 8), (byte)v };

    private static readonly byte[] SquareSubr =
        FontTests.Charstring(0, 0, "rmoveto", 500, 0, "rlineto", 0, 500, "rlineto", -500, 0, "rlineto", "closepath", "return");

    /// <summary>
    /// The glyph data of a CIDFontType 0 font: the CID map (font dictionary and offset of each CID), the subroutine map,
    /// one subroutine and the charstrings (with lenIV 4). CID 1 is a square drawn by the subroutine, CID 2 a triangle,
    /// CID 3 has no charstring and CID 4 names a font dictionary that does not exist.
    /// </summary>
    private static byte[] GlyphData()
    {
        var square = FontTests.Charstring(50, 600, "hsbw", 0, "callsubr", "endchar");
        var glyphs = new (int Fd, byte[] Charstring)[]
        {
            (0, FontTests.Notdef), (0, square), (0, FontTests.Triangle), (0, Array.Empty<byte>()), (5, FontTests.Notdef),
        };
        var data = new List<byte>();
        int offset = (glyphs.Length + 1) * 3 + 2 * 2 + SquareSubr.Length;
        foreach (var (fd, charstring) in glyphs)
        {
            data.Add((byte)fd);
            data.AddRange(U16(offset));
            offset += charstring.Length;
        }
        data.Add(0);
        data.AddRange(U16(offset));
        int subr = data.Count + 4;
        data.AddRange(U16(subr));
        data.AddRange(U16(subr + SquareSubr.Length));
        data.AddRange(SquareSubr);
        foreach (var (_, charstring) in glyphs) data.AddRange(charstring);
        return data.ToArray();
    }

    [Theory]
    [InlineData("Binary")]
    [InlineData("Hex")]
    [InlineData("GlyphData")]
    public void CidFontType0ReadsItsGlyphsFromTheGlyphData(string layout)
    {
        var data = GlyphData();
        string hex = Convert.ToHexString(data);
        // the private dictionary has no lenIV: the charstrings are encrypted with 4 bytes as in Type 1 fonts
        string head =
            "/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /SD def /CIDFontType 0 def /FontType 9 def " +
            "/FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1000 1000] def /CIDCount 5 def /CIDMapOffset 0 def /FDBytes 1 def /GDBytes 2 def " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def " +
            "/FDArray [ << /FontType 1 /FontMatrix [0.001 0 0 0.001 0 0] /Private << /SubrMapOffset 18 /SDBytes 2 /SubrCount 1 " +
            "/ForceBold false /StemSnapH [/x] /BlueValues [-10 0 500 510] >> >> ] def ";
        string font = layout switch
        {
            // StartData reads the data after the space that ends it, defines the CIDFont and ends both dictionaries
            "Binary" => head + $"(Binary) {data.Length} StartData " + Encoding.Latin1.GetString(data) + "\n",
            "Hex" => head + $"(Hex) {data.Length} StartData " +
                     string.Join("\n", Enumerable.Range(0, (hex.Length + 39) / 40).Select(i => hex.Substring(i * 40, Math.Min(40, hex.Length - i * 40)))) + "\n",
            _ => head + $"/GlyphData [<{hex[..20]}> <{hex[20..]}>] def CIDFontName currentdict /CIDFont defineresource pop end end\n",
        };
        var (output, doc, page) = Render(font +
            "/F /Identity-H [/SD] composefont 100 scalefont setfont [ <0001> <0002> <0003> <0004> <0009> ] { stringwidth pop round cvi = } forall " +
            "10 50 moveto <00010002> show showpage");
        using (doc)
        {
            // CIDs without a glyph show .notdef (width 500)
            Assert.Equal(Lines(60, 70, 50, 50, 50), output);
            Assert.Equal((0, 0, 0), FontTests.At(page, 40, 75));         // CID 1: the square of the subroutine
            Assert.Equal((255, 255, 255), FontTests.At(page, 68, 75));
            Assert.Equal((0, 0, 0), FontTests.At(page, 105, 60));        // CID 2: the triangle after the advance of 60
        }
    }

    [Fact]
    public void CidFontType0TakesSubroutinesFromItsPrivateDictionaryAndGlyphsFromItsGlyphDirectory()
    {
        // charstrings without encryption (lenIV -1); the Subrs and the GlyphDirectory have entries that are not strings
        var subr = FontTests.PlainCharstring(0, 0, "rmoveto", 500, 0, "rlineto", 0, 500, "rlineto", -500, 0, "rlineto", "closepath", "return");
        var square = FontTests.PlainCharstring(50, 600, "hsbw", 0, "callsubr", "endchar");
        var notdef = FontTests.PlainCharstring(0, 500, "hsbw", "endchar");
        string font =
            "/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /GD def /CIDFontType 0 def /FontType 9 def " +
            "/FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1000 1000] def /CIDCount 10 def /FDBytes 1 def " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def " +
            $"/FDArray [ << /FontType 1 /FontMatrix [0.001 0 0 0.001 0 0] /Private << /lenIV -1 /Subrs [{HexString(subr)} 5] >> >> ] def " +
            $"/GlyphDirectory [<00{Convert.ToHexString(notdef)}> <00{Convert.ToHexString(square)}> () 5] def " +
            "CIDFontName currentdict /CIDFont defineresource pop end end\n" +
            "/F /Identity-H [/GD] composefont 100 scalefont setfont ";
        var (output, doc, page) = Render(font + "[ <0001> <0002> <0003> <0009> ] { stringwidth pop round cvi = } forall 10 50 moveto <0001> show showpage");
        using (doc)
        {
            Assert.Equal(Lines(60, 50, 50, 50), output);
            // the PDF font keeps lenIV -1: its charstrings are not encrypted either
            Assert.Equal((0, 0, 0), FontTests.At(page, 40, 75));
            Assert.Equal((255, 255, 255), FontTests.At(page, 68, 75));
        }
    }

    // ------------------------------------------------------------------ CMaps and composite fonts

    /// <summary>A CIDFontType 1 font whose glyphs are as wide as their CID plus <paramref name="add"/> (and empty).</summary>
    private static string WidthCidFont(string name, int add) =>
        $"/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /{name} def /CIDFontType 1 def /FontType 10 def " +
        "/FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def /CIDCount 65536 def " +
        "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def " +
        $"/BuildGlyph {{ exch pop {add} add 0 setcharwidth }} def CIDFontName currentdict /CIDFont defineresource pop end end\n";

    [Fact]
    public void CMapsMapCodesToCidsAndFonts()
    {
        const string cmaps =
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Base def /CMapType 1 def " +
            "1 begincodespacerange <00> <7F> endcodespacerange 1 begincidrange <41> <5A> 1 endcidrange endcmap " +
            "CMapName currentdict /CMap defineresource pop end end\n" +
            // usecmap takes over the code space and the mappings of Base; codes of two bytes from 80 on
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Test def /CMapType 1 def /WMode 0 def /Base usecmap " +
            "1 begincodespacerange <8000> <FFFF> endcodespacerange 2 begincidchar <42> 500 <8001> 600 endcidchar " +
            "1 beginnotdefchar <60> 8 endnotdefchar 1 beginnotdefrange <A000> <A0FF> 9 endnotdefrange " +
            "1 usefont 1 begincidrange <9000> <90FF> 700 endcidrange endcmap CMapName currentdict /CMap defineresource pop end end\n";
        string output = Run(WidthCidFont("V0", 0) + WidthCidFont("V1", 1000) + cmaps +
                            "/T /Test [/V0 /V1] composefont 1 scalefont setfont " +
                            "[ <41> <42> <8001> <9005> <A005> <60> <7F> <B000> <41FF> ] { stringwidth pop round cvi = } forall");
        // A from the range of Base, B from cidchar, 9005 in the second font (usefont), A005 and 60 the CIDs of their
        // notdef mappings, unmapped codes CID 0; FF alone is no code of the code space: one byte, CID 0
        Assert.Equal(Lines(1, 500, 600, 1705, 9, 8, 0, 0, 1), output);
    }

    [Fact]
    public void UnicodeCMapsGiveTheTextOfTheGlyphs()
    {
        var (_, doc, _) = Render(
            "/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /Boxes def /CIDFontType 1 def /FontType 10 def " +
            "/FontMatrix [0.001 0 0 0.001 0 0] def /FontBBox [0 0 1000 1000] def /CIDCount 65536 def " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def " +
            "/BuildGlyph { pop pop 600 0 0 0 600 600 setcachedevice 50 50 500 500 rectfill } def " +
            "CIDFontName currentdict /CIDFont defineresource pop end end\n" +
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Test-UCS2-H def /CMapType 1 def " +
            "1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <FFFF> 0 endcidrange endcmap " +
            "CMapName currentdict /CMap defineresource pop end end\n" +
            // a lone surrogate gives no text
            "/U /Test-UCS2-H [/Boxes] composefont 20 scalefont setfont 10 50 moveto <00480069D800> show showpage");
        using (doc)
            Assert.StartsWith("Hi", doc.GetPage(1).ExtractText().Trim());
    }

    /// <summary>A Type 3 font whose glyphs are as wide as their code plus <paramref name="add"/> (and empty).</summary>
    private static string WidthFont(string name, int add) =>
        $"/{name} 8 dict begin /FontType 3 def /FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def /Encoding 256 array def " +
        $"/BuildChar {{ exch pop {add} add 0 setcharwidth }} def currentdict end definefont pop\n";

    [Theory]
    [InlineData(2, "[0 1]", "<004101>", 65)]              // a font number and a code byte; a byte left over is ignored
    [InlineData(3, "[0 1]", "<41FF0142FF0043>", 1198)]    // escape bytes select the font
    [InlineData(3, "[0 1]", "<41FF>", 65)]
    [InlineData(4, "[0 1]", "<41C1>", 1130)]              // the high bit selects the font
    [InlineData(4, "[0 5]", "<41C1>", 65)]                // a font number of no font is left out
    [InlineData(5, "[0 1]", "<004100C1>", 1130)]          // 9 bits font number, 7 bits code
    [InlineData(5, "[0 1]", "<004100>", 65)]
    [InlineData(8, "[0 1]", "<410E410F41>", 1195)]        // shift out and shift in
    public void CompositeFontMappingsSelectTheDescendants(int fmapType, string encoding, string text, int width)
    {
        string output = Run(WidthFont("W0", 0) + WidthFont("W1", 1000) +
                            $"/C << /FontType 0 /FMapType {fmapType} /FontMatrix [1 0 0 1 0 0] /Encoding {encoding} " +
                            $"/FDepVector [/W0 findfont /W1 findfont] >> definefont 1 scalefont setfont {text} stringwidth pop round cvi =");
        Assert.Equal(Lines(width), output);
    }

    // ------------------------------------------------------------------ errors

    [Theory]
    [InlineData("/X << /FontType 2 /FontMatrix [1 0 0 1 0 0] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 1 >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 1 /FontMatrix [1 0 0 1 0 0] /Encoding StandardEncoding >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 3 /FontMatrix [1 0 0 1 0 0] /Encoding [] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 3 /FontMatrix [1 0 0 1 0 0] /BuildChar {} >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 42 /FontMatrix [1 0 0 1 0 0] /CharStrings << >> >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 42 /FontMatrix [1 0 0 1 0 0] /CharStrings << >> /sfnts [<00010000>] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 42 /FontMatrix [1 0 0 1 0 0] /CharStrings << >> /sfnts [1] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 0 /FMapType 6 /FontMatrix [1 0 0 1 0 0] /FDepVector [/Helvetica findfont] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 0 /FMapType 2 /FontMatrix [1 0 0 1 0 0] /FDepVector [] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 0 /FMapType 2 /FontMatrix [1 0 0 1 0 0] /FDepVector [1] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 0 /FMapType 9 /FontMatrix [1 0 0 1 0 0] /FDepVector [/Helvetica findfont] >> definefont", "invalidfont")]
    [InlineData("/C0 << /FontType 0 /FMapType 2 /FontMatrix [1 0 0 1 0 0] /FDepVector [/Helvetica findfont] >> definefont pop " +
                "/X << /FontType 0 /FMapType 2 /FontMatrix [1 0 0 1 0 0] /FDepVector [/C0 findfont] >> definefont", "invalidfont")]
    [InlineData("/X << /CIDFontType 3 >> definefont", "invalidfont")]
    [InlineData("/X << /CIDFontType 1 >> definefont", "invalidfont")]
    [InlineData("/X << /CIDFontType 0 >> definefont", "invalidfont")]
    [InlineData("/X << /CIDFontType 0 /FDArray [1] >> definefont", "invalidfont")]
    [InlineData("/X << /CIDFontType 2 >> definefont", "invalidfont")]
    [InlineData("<< >> setfont", "invalidfont")]
    [InlineData("/Helvetica findfont setfont (A) glyphshow", "typecheck")]
    [InlineData("/C0 << /FontType 0 /FMapType 2 /FontMatrix [1 0 0 1 0 0] /FDepVector [/Helvetica findfont] >> definefont setfont 0 0 moveto /A glyphshow", "invalidfont")]
    public void DamagedFontsGiveErrors(string program, string error)
    {
        Assert.Equal(Lines(error), Run("{ " + program + " } stopped { $error /errorname get = } { (no error) = } ifelse"));
    }

    // ------------------------------------------------------------------ metrics and standard fonts

    [Fact]
    public void MetricsReplaceTheWidthsOfTheCharstrings()
    {
        string Font(string metrics) =>
            "/TestFont findfont dup length 1 add dict begin { 1 index /FID ne { def } { pop pop } ifelse } forall " +
            $"/Metrics << {metrics} >> def currentdict end /M exch definefont 10 scalefont setfont " +
            "[ (A) (B) ] { stringwidth exch = = } forall ";
        string output = Run(FontTests.TestFont() + Font("/A 300 /B [5 400]") + Font("/A (x) /B [5 6 400 100]"));
        // a width, [sbx wx] and [sbx sby wx wy]; an entry of another kind leaves the width of the charstring
        Assert.Equal(Lines("3.0", "0.0", "4.0", "0.0", "6.0", "0.0", "4.0", "1.0"), output);
    }

    [Fact]
    public void StandardFontsHaveTheWidthsOfTheirMetrics()
    {
        var (output, doc, _) = Render(
            // no font set: Courier
            "(A) stringwidth pop = " +
            // glyphs outside the metrics are as wide as n (or the width of a monospaced font); .notdef has no width
            "/Helvetica findfont 10 scalefont setfont 0 0 moveto /fi glyphshow currentpoint pop = /A glyphshow currentpoint pop = " +
            "/.notdef glyphshow currentpoint pop = /Courier findfont 10 scalefont setfont 0 0 moveto /fi glyphshow currentpoint pop = " +
            // the symbolic fonts have the widths of their own encodings
            "/Symbol findfont 10 scalefont setfont 10 50 moveto (a) show (a) stringwidth pop = " +
            "/ZapfDingbats findfont 10 scalefont setfont (!) stringwidth pop = " +
            "/Symbol findfont dup length dict begin { 1 index /FID ne { def } { pop pop } ifelse } forall /Encoding StandardEncoding def " +
            "currentdict end /Symbol-Std exch definefont 10 scalefont setfont 10 100 moveto (a) show (a) stringwidth pop = showpage");
        using (doc)
        {
            // Courier 600, fi as n 556, A 667, Courier fi 600, alpha 631, a1 974; /a is not in Symbol: 500
            Assert.Equal(Lines("0.6", "5.56", "12.23", "12.23", "6.0", "6.31", "9.74", "5.0"), output);
            var fonts = doc.GetPage(1).Resources.GetDictionary(PdfName.Font)!.Select(kv => kv.Value.Resolve()).OfType<PdfDictionary>()
                .Where(f => f.GetName(PdfName.Get("BaseFont"))?.Value == "Symbol").ToList();
            // the built-in encoding of Symbol is used unless the font was re-encoded
            Assert.Equal(2, fonts.Count);
            Assert.Single(fonts, f => f.Get(PdfName.Get("Encoding")) == null);
        }
    }

    [Theory]
    [InlineData("Courier-BoldOblique", "Courier-BoldOblique")]
    [InlineData("ZapfDingbatsITC", "ZapfDingbats")]
    [InlineData("SymbolMT", "Symbol")]
    [InlineData("Arial-BoldItalicMT", "Helvetica-BoldOblique")]
    [InlineData("TimesNewRomanPS-BoldMT", "Times-Bold")]
    [InlineData("Palatino-Italic", "Times-Italic")]
    [InlineData("Georgia-BoldItalic", "Times-BoldItalic")]
    [InlineData("SourceSerifPro-Regular", "Times-Roman")]
    [InlineData("MS-SansSerif", "Helvetica")]
    [InlineData("CourierNewPS-ItalicMT", "Courier-Oblique")]
    [InlineData("Consolas-Bold", "Courier-Bold")]
    [InlineData("OpenSans-Semibold", "Helvetica-Bold")]
    [InlineData("Futura-Heavy", "Helvetica-Bold")]
    [InlineData("Minion-Kursiv", "Times-Italic")]
    [InlineData("Frutiger-It", "Helvetica-Oblique")]
    [InlineData("Frutiger-Light", "Helvetica")]
    public void MissingFontsAreReplacedByTheClosestStandardFont(string name, string standard)
    {
        Assert.Equal(standard, PsInterpreter.StandardFontFor(name));
    }

    // ------------------------------------------------------------------ diagnostics

    [Fact]
    public void FontsTheProgramDoesNotDefineAreReportedWithTheirSubstitutes()
    {
        using var doc = PostScriptConverter.ToPdf(Encoding.Latin1.GetBytes(FontTests.Page +
            "/Helvetica findfont 10 scalefont setfont 10 10 moveto (a) show showpage " +
            "/Palatino-Bold findfont 10 scalefont setfont 10 10 moveto (b) show showpage " +
            "/Palatino-Bold findfont 12 scalefont setfont 10 10 moveto (c) show showpage"));
        // a standard font is no substitute; a substituted font is reported once, on the page that first uses it
        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Equal(PdfDiagnosticSeverity.Information, diagnostic.Severity);
        Assert.Equal(PdfDiagnosticCode.FontSubstituted, diagnostic.Code);
        Assert.Equal(2, diagnostic.PageNumber);
        Assert.Equal("Font Palatino-Bold is not defined by the PostScript program; the standard font Times-Bold is used instead.",
            diagnostic.Message);
    }

    [Fact]
    public void CharpathReportsStandardFontsWithoutOutlines()
    {
        using var doc = FontTests.Convert(FontTests.Page + FontTests.TestFont() +
            // a glyph the defined font does not have is no missing outline
            "/TestFont findfont 10 scalefont setfont newpath 0 0 moveto (AC) true charpath " +
            "/Helvetica findfont 10 scalefont setfont newpath 0 0 moveto (AB) true charpath fill showpage", out var result);
        Assert.Null(result.ErrorName);
        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Equal(PdfDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(PdfDiagnosticCode.FontMissing, diagnostic.Code);
        Assert.Equal(1, diagnostic.PageNumber);
        Assert.Equal("charpath found no outlines of font Helvetica (standard fonts the PostScript program does not define have none); " +
            "its glyphs are left out of the path.", diagnostic.Message);
    }

    [Fact]
    public void FontsThatCannotBeWrittenAreReplacedByHelvetica()
    {
        using var doc = PdfDocument.Create();
        var fonts = new PsPdfFonts(doc, new PsInterpreter());
        // fonts without their data (a Type 42 font without its sfnts, a standard font without its name): writing them fails
        var composite = fonts.Composite(new PsFont { Kind = PsFontKind.Type42, Name = "NoData" });
        composite.Used.Add(3);
        var simple = fonts.ForCode(new PsFont { Kind = PsFontKind.Standard, Name = "NoName" }, PsObject.Null, 65, "A");
        Assert.Same(simple, fonts.ForCode(simple.Font, PsObject.Null, 70, "F"));
        fonts.Finish();

        double[] Widths(PdfDictionary font) => font.GetArray(PdfName.Get("Widths"))!.Select(w => ((PdfNumber)w).Value).ToArray();
        foreach (var entry in new[] { composite, simple })
        {
            Assert.Equal("Type1", entry.Dictionary.GetName(PdfName.Subtype)?.Value);
            Assert.Equal("Helvetica", entry.Dictionary.GetName(PdfName.Get("BaseFont"))?.Value);
        }
        // two-byte codes cannot be shown with Helvetica: an empty font
        Assert.Equal(0, composite.Dictionary.GetInt(PdfName.Get("FirstChar"), -1));
        Assert.Equal(0, composite.Dictionary.GetInt(PdfName.Get("LastChar"), -1));
        Assert.Equal(new double[] { 0 }, Widths(composite.Dictionary));
        Assert.Equal(65, simple.Dictionary.GetInt(PdfName.Get("FirstChar")));
        Assert.Equal(70, simple.Dictionary.GetInt(PdfName.Get("LastChar")));
        Assert.Equal(Enumerable.Repeat(500.0, 6), Widths(simple.Dictionary));

        Assert.Equal(new[]
        {
            "Font NoData of the PostScript program could not be written to the PDF; its text is not shown.",
            "Font NoName of the PostScript program could not be written to the PDF; its text is shown with Helvetica.",
        }, doc.Diagnostics.Select(d => d.Message));
        Assert.All(doc.Diagnostics, d =>
        {
            Assert.Equal(PdfDiagnosticSeverity.Warning, d.Severity);
            Assert.Equal(PdfDiagnosticCode.FontDamaged, d.Code);
            Assert.Null(d.PageNumber);
        });
    }

    // ------------------------------------------------------------------ Type 3 and CIDFontType 1 outlines

    [Fact]
    public void GlyphProceduresGiveOutlinesToCharpath()
    {
        string output = Run(
            "/Shapes 8 dict begin /FontType 3 def /FontMatrix [0.001 0 0 0.001 0 0] def /FontBBox [0 0 1000 1000] def " +
            "/Encoding 256 array def 0 1 255 { Encoding exch /.notdef put } for Encoding 65 /square put " +
            "/BuildGlyph { 1000 0 0 0 1000 1000 setcachedevice pop pop 100 100 800 800 rectfill } def currentdict end /Shapes exch definefont pop " +
            // an error in a glyph procedure is an error of show and charpath (as in Ghostscript)
            "/Broken 8 dict begin /FontType 3 def /FontMatrix [0.001 0 0 0.001 0 0] def /FontBBox [0 0 1000 1000] def " +
            "/Encoding 256 array def 0 1 255 { Encoding exch /x put } for /BuildGlyph { pop pop nosuchoperator } def " +
            "currentdict end /Broken exch definefont pop " +
            "/CIDInit /ProcSet findresource begin 20 dict begin /CIDFontName /Procs def /CIDFontType 1 def /FontType 10 def " +
            "/FontMatrix [0.001 0 0 0.001 0 0] def /FontBBox [0 0 1000 1000] def /CIDCount 10 def " +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def " +
            "/BuildGlyph { exch pop 800 0 0 0 800 800 setcachedevice 100 mul 100 add 0 0 700 4 -1 roll rectfill } def " +
            "CIDFontName currentdict /CIDFont defineresource pop end end " +
            "/Shapes findfont 100 scalefont setfont " + Boxes("(A)") +
            "/Broken findfont 100 scalefont setfont { 0 0 moveto (x) show } stopped = $error /errorname get = { newpath 0 0 moveto (x) false charpath } stopped = " +
            "/P /Identity-H [/Procs] composefont 100 scalefont setfont " + Boxes("<0001>"));
        Assert.Equal(Lines(10, 10, 90, 90, "true", "undefined", "true", 0, 0, 70, 20), output);
    }
}
