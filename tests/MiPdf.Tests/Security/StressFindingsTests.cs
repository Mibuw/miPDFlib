using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using MiPdf.Fonts;
using MiPdf.Fonts.Programs;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.Objects;
using MiPdf.Rendering;
using MiPdf.Rendering.Raster;
using MiPdf.Signatures;
using MiPdf.Tests.Rendering;
using MiPdf.Text;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for what a stress test with 170,000 mutated documents found (November 2026): bytes, stream
/// contents and dictionary entries of sample documents were changed, and about 35 operations run on each result –
/// opening, text and layout with all exports, paths, images, rendering, signature validation, saving, importing and
/// redacting. Anything other than a <see cref="PdfException"/> counts as a finding, and so do a crash, a hang and an
/// operation that takes seconds or gigabytes for a small document.
/// </summary>
public class StressFindingsTests
{
    private static PdfDocument Reopen(PdfDocument doc) => PdfDocument.Open(doc.ToArray());

    /// <summary>A page whose text has a control character (code 3 of a font whose ToUnicode map says so).</summary>
    private static PdfDocument WithControlCharacter()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 400, 200));
        const string cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def\n" +
                            "1 begincodespacerange <00> <FF> endcodespacerange\n3 beginbfchar <41> <0041> <42> <0003> <43> <0043> endbfchar\nendcmap end end";
        page.Resources[PdfName.Font] = new PdfDictionary
        {
            [PdfName.Get("F1")] = new PdfDictionary
            {
                [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = PdfName.Get("Type1"), [PdfName.BaseFont] = PdfName.Get("Helvetica"),
                [PdfName.ToUnicode] = doc.AddObject(new PdfStream(Encoding.ASCII.GetBytes(cmap), compress: false)),
            },
        };
        using (var canvas = page.GetCanvas()) canvas.WriteRaw("BT /F1 12 Tf 72 100 Td (ABC) Tj ET");
        return Reopen(doc);
    }

    [Fact]
    public void ControlCharactersInTextDoNotBreakTheXmlExports()
    {
        using var doc = WithControlCharacter();
        Assert.Equal("A\u0003C", doc.GetPage(1).ExtractText().Trim());
        var layout = PdfLayoutAnalyzer.Analyze(doc);
        // XML 1.0 has no U+0003: it is written as U+FFFD, and the results are well-formed
        foreach (string xml in new[] { PdfLayoutExport.ToAlto(layout), PdfLayoutExport.ToPageXml(layout[0]) })
        {
            var parsed = new XmlDocument();
            parsed.LoadXml(xml);
            Assert.Contains("A�C", xml);
        }
        string hocr = PdfLayoutExport.ToHocr(layout);
        Assert.Contains("A�C", hocr);
        Assert.DoesNotContain('\u0003', hocr);
        // Markdown is plain text and keeps what the page has
        Assert.Contains("A\u0003C", PdfLayoutExport.ToMarkdown(layout));
    }

    [Fact]
    public void ControlCharactersInMetadataAndFieldValuesDoNotBreakSavingAndExport()
    {
        // a document of another program: XMP metadata, and a producer with a control character in the information dictionary
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes(
            "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" +
            "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\">" +
            "<pdf:Producer>Word Processor</pdf:Producer></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>"));
        doc.Info.Producer = "Word Processor";
        doc.GetOrCreateForm().AddTextField(page, "remark", new PdfRectangle(72, 700, 300, 720), "ab");
        var foreign = doc.ToArray(new IO.PdfSaveOptions { UpdateModificationDate = false, UpdateProducer = false });

        // saving it again writes the producer into the XMP packet: the character XML does not allow is replaced
        using var again = PdfDocument.Open(PdfDocument.Open(foreign).ToArray());
        string xmp = Encoding.UTF8.GetString(again.GetXmpMetadata()!);
        Assert.Contains("Word� Processor; modified with miPDFlib", xmp);
        new XmlDocument().LoadXml(xmp[xmp.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..(xmp.IndexOf("</x:xmpmeta>", StringComparison.Ordinal) + 12)]);

        string xfdf = again.GetForm()!.ExportXfdf();
        Assert.Contains("a�b", xfdf);
        new XmlDocument().LoadXml(xfdf);
    }

    [Theory]
    [InlineData("/Domain [1 0]", false)]
    [InlineData("/Domain [0 1] /Range [1 0]", false)]
    [InlineData("/Domain [0 1]", true)]
    public void FunctionsWithBoundsTheWrongWayRoundAreInvalid(string entries, bool valid)
    {
        // evaluating such a function threw an ArgumentException (Math.Clamp with a minimum above the maximum)
        var dict = new PdfDictionary { [PdfName.Get("FunctionType")] = new PdfNumber(2), [PdfName.Get("N")] = new PdfNumber(1) };
        if (entries.Contains("/Domain [1 0]")) dict[PdfName.Get("Domain")] = PdfArray.FromNumbers(1, 0); else dict[PdfName.Get("Domain")] = PdfArray.FromNumbers(0, 1);
        if (entries.Contains("/Range")) dict[PdfName.Get("Range")] = PdfArray.FromNumbers(1, 0);
        var function = PdfFunction.Load(dict);
        Assert.Equal(valid, function != null);
        if (function != null)
        {
            Span<double> output = stackalloc double[function.Outputs];
            function.Evaluate(new[] { 0.5 }, output);
            Assert.Equal(0.5, output[0], 6);
        }
    }

    [Fact]
    public void ASignatureWithoutContentsIsInvalidAndDoesNotStopTheValidation()
    {
        using var rsa = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Stress Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Signed", PdfStandardFont.Helvetica, 12, 72, 700);
        byte[] signed = PdfSigner.Sign(doc.ToArray(), certificate);
        Assert.True(Assert.Single(PdfSignatureValidator.Validate(signed, new SignatureValidationOptions { CheckCertificateChain = false })).IsIntegrityValid);

        // the signature dictionary loses its /Contents, its byte range still lies within the file
        using var damaged = PdfDocument.Open(signed);
        var signature = damaged.GetForm()!.Fields.OfType<PdfSignatureField>().Single().SignatureDictionary!;
        signature.Remove(PdfName.Contents);
        signature[PdfName.ByteRange] = PdfArray.FromNumbers(0, 10, 20, 10);
        var result = Assert.Single(PdfSignatureValidator.Validate(damaged.ToArray(), new SignatureValidationOptions { CheckCertificateChain = false }));
        Assert.False(result.IsIntegrityValid);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void FlateDataTheNativeLibraryRefusesIsDamagedData()
    {
        // a zlib header asking for a preset dictionary: the native library answers with an error of its own, which
        // surfaced as a ZLibException (an IOException) instead of a PdfException or a diagnostic
        var raw = new byte[] { 0x78, 0x20, 0, 0, 0, 1, 0x4B, 0x4C, 0x04, 0x00 };
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var damaged = new PdfStream();
        damaged[PdfName.Filter] = PdfName.Get("FlateDecode");
        damaged.SetRawBytes(raw);
        page.Dictionary[PdfName.Contents] = doc.AddObject(damaged);
        using var reopened = Reopen(doc);
        Assert.Equal("", reopened.GetPage(1).ExtractText());
        Assert.Contains(reopened.Diagnostics, d => d.Code == PdfDiagnosticCode.StreamDamaged);
    }

    // ------------------------------------------------------------------ font programs

    [Fact]
    public void AnAccentedCharacterMadeOfItselfEnds()
    {
        // the glyph "A" of a CFF font ends as an accented character (endchar with four arguments) whose base and
        // accent are "A" again: the outline was drawn within itself without end, until the stack of the process was used up
        Assert.Equal("A", CffStandardStrings.Get(34));
        var font = new CffFont(TestFonts.CffAccentedCharacterOfItself());
        var outline = font.GetOutline(font.GlyphByName("A"))!;
        Assert.InRange(outline.Segments.Count, 4, 100);
        var bounds = outline.Bounds()!.Value;
        Assert.Equal((0, 0, 500, 500), (bounds.Left, bounds.Bottom, bounds.Right, bounds.Top));
    }

    [Fact]
    public void ACompositeGlyphThatContainsItselfIsDrawnWithoutThatPart()
    {
        // glyph 1 is put together from itself and from the square (glyph 2)
        var font = new SfntFont(TestFonts.TrueType(TestFonts.SquareGlyph(), TestFonts.CompositeGlyph(1, 2), TestFonts.SquareGlyph()));
        var square = font.GetOutline(2)!;
        Assert.False(square.IsEmpty);
        Assert.Equal(square.Segments, font.GetOutline(1)!.Segments);
    }

    [Fact]
    public void CompositeGlyphsOfManyLevelsDoNotMultiply()
    {
        // eight levels of composite glyphs, each of four glyphs of the next level: 65,536 squares if all were drawn.
        // A damaged font had outlines of 22,000 segments that way, and a page of text took half a minute to draw
        var glyphs = new List<byte[]> { TestFonts.SquareGlyph() };
        for (int level = 1; level <= 8; level++) glyphs.Add(TestFonts.CompositeGlyph(level + 1, level + 1, level + 1, level + 1));
        glyphs.Add(TestFonts.SquareGlyph());
        var font = new SfntFont(TestFonts.TrueType(glyphs.ToArray()));
        int square = font.GetOutline(9)!.Segments.Count;
        Assert.InRange(font.GetOutline(1)!.Segments.Count, square, 128 * square);
    }

    [Fact]
    public void AGlyphThatClaimsMorePointsThanItHasBytesIsNotDrawn()
    {
        var glyph = TestFonts.SquareGlyph();
        (glyph[10], glyph[11]) = (0xEA, 0x5F); // the last point of its contour: number 59,999
        var font = new SfntFont(TestFonts.TrueType(TestFonts.SquareGlyph(), glyph));
        Assert.True(font.GetOutline(1)!.IsEmpty);
        Assert.False(font.GetOutline(0)!.IsEmpty);
    }

    [Fact]
    public void WidthArraysThatRepeatTheirRangesAreNotReadToTheEnd()
    {
        // a range of three numbers gives up to 65,536 widths; an array of thousands of them kept the reader busy for
        // seconds, for every page the font is used on. Four times the widths a font can have are read, the rest is not
        var w = new PdfArray();
        for (int i = 0; i < 6; i++) w.AddRange(new PdfObject[] { new PdfNumber(0), new PdfNumber(65535), new PdfNumber(500 + i) });
        w.AddRange(new PdfObject[] { new PdfNumber(70000), new PdfArray(new PdfNumber(900)) }); // not a CID
        var font = new PdfDictionary
        {
            [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = PdfName.Get("Type0"), [PdfName.BaseFont] = PdfName.Get("Test"),
            [PdfName.Encoding] = PdfName.Get("Identity-H"),
            [PdfName.DescendantFonts] = new PdfArray(new PdfDictionary
            {
                [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = PdfName.Get("CIDFontType2"), [PdfName.BaseFont] = PdfName.Get("Test"), [PdfName.W] = w,
            }),
        };
        var glyph = Assert.Single(new FontDecoder(font).Decode(new byte[] { 0, 7 }));
        Assert.Equal(0.503, glyph.Width, 6);
    }

    // ------------------------------------------------------------------ curves and the rasterizer

    [Fact]
    public void CurvesBesideWhatIsVisibleAreStraightLines()
    {
        var path = new PathGeometry();
        path.MoveTo(0, 0);
        path.CurveTo(0, 60, 100, 60, 100, 0);
        var whole = path.Flatten(Matrix.Identity, 0.25)[0].Points;
        Assert.True(whole.Count > 10);
        // a region to the right of the curve, above it, to the left of it and below it: only its end is needed
        foreach (var region in new[] { (200.0, 0.0, 300.0, 100.0), (0.0, 100.0, 100.0, 200.0), (-300.0, 0.0, -200.0, 100.0), (0.0, -200.0, 100.0, -100.0) })
            Assert.Equal(new[] { (0.0, 0.0), (100.0, 0.0) }, path.Flatten(Matrix.Identity, 0.25, region)[0].Points);
        // a region the curve runs through: the curve as without a region
        Assert.Equal(whole, path.Flatten(Matrix.Identity, 0.25, (40, 0, 60, 100))[0].Points);
    }

    [Fact]
    public void AHugeCurveCostsWhatCanBeSeenOfIt()
    {
        // a curve millions of units long (the outline of a damaged font) that runs through a region of 100 by 100
        (double X, double Y) p0 = (-4e6, -3e6), p1 = (-1e6, 5e6), p2 = (1e6, -5e6), p3 = (4e6, 3e6);
        var path = new PathGeometry();
        path.MoveTo(p0.X, p0.Y);
        path.CurveTo(p1.X, p1.Y, p2.X, p2.Y, p3.X, p3.Y);
        Assert.Equal(1001, path.Flatten(Matrix.Identity, 0.25)[0].Points.Count); // the most a curve gets, far from exact
        var points = path.Flatten(Matrix.Identity, 0.25, (-50, -50, 50, 50))[0].Points;
        Assert.InRange(points.Count, 3, 400);
        Assert.Equal(p3, points[^1]);
        // what lies within the region is exact: two points of the curve near its middle (which is at 0, 0)
        foreach (double t in new[] { 0.5, 0.500004 })
        {
            var on = PathGeometry.CurvePoint(p0, p1, p2, p3, t);
            Assert.InRange(Math.Abs(on.X), 0, 50);
            double nearest = double.MaxValue;
            for (int i = 1; i < points.Count; i++) nearest = Math.Min(nearest, Distance(on, points[i - 1], points[i]));
            Assert.True(nearest <= 0.25, $"{nearest} from the curve at {t}");
        }

        static double Distance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double u = length <= 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
            return Math.Sqrt(Math.Pow(p.X - (a.X + u * dx), 2) + Math.Pow(p.Y - (a.Y + u * dy), 2));
        }
    }

    [Fact]
    public void TheRectangleShortcutOfTheRasterizerGivesTheCoverageOfTheGeneralCase()
    {
        static Dictionary<int, float[]> Rows(bool general, int left = 0, int top = 0, int right = 255, int bottom = 63)
        {
            var rasterizer = new Rasterizer();
            rasterizer.AddPolygon(new[] { (10.3, 5.25), (60.7, 5.25), (60.7, 20.6), (10.3, 20.6) });
            // a second shape on the same rows: the rows are no longer those of a lone rectangle
            if (general) rasterizer.AddPolygon(new[] { (200.0, 0.0), (210.0, 0.0), (205.0, 30.0) });
            var rows = new Dictionary<int, float[]>();
            rasterizer.Rasterize(left, top, right, bottom, evenOdd: false, (y, x0, x1, coverage) =>
            {
                Assert.InRange(x0, left, right);
                Assert.InRange(x1, x0, right);
                rows[y] = coverage.Concat(new float[100]).Take(100).ToArray(); // the buffer is as long as the window needs
            });
            return rows;
        }

        var shortcut = Rows(general: false);
        var general = Rows(general: true);
        Assert.Equal(Enumerable.Range(5, 16), shortcut.Keys.Order());
        foreach (var (y, row) in shortcut) Assert.Equal(general[y], row); // to the last bit
        Assert.Equal(1f, shortcut[10][30]);
        Assert.Equal(0.7f, shortcut[10][10], 5);   // the left edge at 10.3
        Assert.Equal(0.7f, shortcut[10][60], 5);   // the right edge at 60.7
        Assert.Equal(0f, shortcut[10][61]);
        Assert.Equal(0.75f, shortcut[5][30]);      // the top edge at 5.25: 12 of 16 sub-rows

        // a window: nothing outside of it is computed or reported
        var window = Rows(general: false, left: 20, top: 8, right: 40, bottom: 12);
        Assert.Equal(Enumerable.Range(8, 5), window.Keys.Order());
        Assert.All(window.Values, row => Assert.Equal(Enumerable.Repeat(1f, 21), row.AsSpan()[20..41].ToArray()));
        Assert.All(window.Values, row => Assert.Equal(0f, row[19] + row[42]));
    }

    // ------------------------------------------------------------------ clipping

    private static RenderedPage Render(string content)
    {
        var doc = PdfDocument.Create();
        doc.AddPage(new PdfRectangle(0, 0, 100, 50)).SetContent(Encoding.ASCII.GetBytes(content));
        using var reopened = Reopen(doc);
        return PdfRenderer.Render(reopened.GetPage(1), new PdfRenderOptions { Dpi = 72 });
    }

    private static (byte R, byte G, byte B) Pixel(RenderedPage page, int x, int y)
    {
        int i = (y * page.Width + x) * 4;
        return (page.Rgba[i], page.Rgba[i + 1], page.Rgba[i + 2]);
    }

    [Fact]
    public void AClipFarBeyondThePageClipsAsAnyOther()
    {
        // coordinates beyond the range of pixel numbers: whether such a clip left anything of the page depended on
        // the runtime (on .NET 8 nothing was drawn after it)
        var page = Render("-1000000000000 -1000000000000 2000000000000 2000000000000 re W n 1 0 0 rg 10 10 30 20 re f");
        Assert.Equal((255, 0, 0), Pixel(page, 20, 30));
        Assert.Equal((255, 255, 255), Pixel(page, 5, 5));
        // the same for a path that is filled
        var filled = Render("0 0 1 rg -1000000000000 -1000000000000 2000000000000 2000000000000 re f");
        Assert.Equal((0, 0, 255), Pixel(filled, 50, 25));
    }

    [Fact]
    public void ClipsWithinClipsKeepToTheirRegions()
    {
        var page = Render(
            // a clip with an edge within a pixel (x 10.5 to 40.5), in it one from x 20 on: red where both are
            "q 10.5 10 30 20 re W n q 20 0 100 100 re W n 1 0 0 rg 0 0 100 50 re f Q " +
            // blue through the outer clip alone
            "0 0 1 rg 0 0 15 50 re f Q " +
            // a clip beside the page: nothing is painted through it
            "q 200 200 10 10 re W n 0 g 0 0 100 50 re f Q");
        Assert.Equal((255, 0, 0), Pixel(page, 30, 30));
        Assert.Equal((255, 0, 0), Pixel(page, 20, 21));
        Assert.Equal((0, 0, 255), Pixel(page, 12, 30));
        Assert.Equal((255, 255, 255), Pixel(page, 16, 30));     // between the blue and the red
        Assert.Equal((255, 255, 255), Pixel(page, 30, 15));     // above the clip
        Assert.Equal((255, 255, 255), Pixel(page, 60, 30));     // to the right of it
        Assert.InRange(Pixel(page, 10, 30).R, 120, 135);        // half a pixel of blue
        Assert.InRange(Pixel(page, 40, 30).G, 120, 135);        // half a pixel of red
        Assert.Equal((255, 255, 255), Pixel(page, 41, 30));
    }
}
