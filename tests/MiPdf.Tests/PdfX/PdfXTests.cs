using System.Text;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.IO;
using MiPdf.Layout;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.PdfX;

namespace MiPdf.Tests.PdfX;

/// <summary>PDF/X-1a:2003, PDF/X-3:2003 and PDF/X-4 (ISO 15930), alone and combined with PDF/A.</summary>
public class PdfXTests
{
    private static readonly PdfOutputIntent Cmyk = new(TestProfiles.Cmyk, "Test CMYK") { OutputCondition = "Synthetic CMYK printer" };

    private static string Xmp(PdfDocument doc) => Encoding.UTF8.GetString(doc.GetXmpMetadata()!);

    /// <summary>A page with an embedded font (if one is installed), CMYK colors and optionally RGB colors and an RGB image.</summary>
    private static PdfDocument Document(PdfXConformance conformance, bool rgb = false, PdfOutputIntent? intent = null)
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Print";
        doc.XConformance = conformance;
        doc.OutputIntent = intent ?? Cmyk;
        using var canvas = doc.AddPage().GetCanvas();
        if (TestHelpers.FindSystemFont() is { } path)
            canvas.DrawText("Print", PdfTrueTypeFont.FromFile(path), 12, 72, 700, PdfColor.Cmyk(0, 0, 0, 1));
        canvas.DrawRectangle(72, 600, 100, 50, fill: PdfColor.Cmyk(0, 1, 1, 0));
        if (rgb)
        {
            canvas.DrawRectangle(72, 500, 100, 50, fill: PdfColor.Rgb(0.2, 0.4, 0.8));
            canvas.DrawImage(PdfImage.FromPixels(2, 2, new byte[12], 3), 200, 500, 20, 20);
        }
        return doc;
    }

    [Theory]
    [InlineData(PdfXConformance.PdfX1A, "PDF/X-1a:2003", "%PDF-1.4")]
    [InlineData(PdfXConformance.PdfX3, "PDF/X-3:2003", "%PDF-1.4")]
    [InlineData(PdfXConformance.PdfX4, "PDF/X-4", "%PDF-1.6")]
    public void WritesIdentificationOutputIntentAndTrimBox(PdfXConformance conformance, string version, string header)
    {
        var doc = Document(conformance);
        if (TestHelpers.FindSystemFont() != null) Assert.Empty(doc.CheckPdfX(conformance));
        var bytes = doc.ToArray();
        Assert.StartsWith(header, Encoding.ASCII.GetString(bytes, 0, 8));

        var reopened = PdfDocument.Open(bytes);
        Assert.Equal(version, reopened.GetPdfXVersion());
        Assert.Equal(version, reopened.Info.Get(PdfName.Get("GTS_PDFXVersion")));
        Assert.False(reopened.Info.Trapped);
        Assert.Equal(PdfName.Get("False"), reopened.Info.Dictionary!.Get(PdfName.Trapped));
        var intent = reopened.Catalog.GetArray("OutputIntents")!.GetDictionary(0)!;
        Assert.Equal("GTS_PDFX", intent.GetName(PdfName.S)!.Value);
        Assert.Equal("Test CMYK", intent.GetText("OutputConditionIdentifier"));
        Assert.Equal("Synthetic CMYK printer", intent.GetText("OutputCondition"));
        Assert.Equal(TestProfiles.Cmyk, intent.GetStream("DestOutputProfile")!.GetBytes());
        Assert.Equal(4, intent.GetStream("DestOutputProfile")!.GetInt(PdfName.N));
        Assert.Equal(reopened.GetPage(1).CropBox, reopened.GetPage(1).TrimBox);
        Assert.True(reopened.GetPage(1).Dictionary.ContainsKey(PdfName.TrimBox));
        var xmp = Xmp(reopened);
        Assert.Contains("<pdf:Trapped>False</pdf:Trapped>", xmp);
        Assert.Contains("<xmpMM:DocumentID>uuid:", xmp);
        Assert.Equal(conformance == PdfXConformance.PdfX4, xmp.Contains("<pdfxid:GTS_PDFXVersion>PDF/X-4</pdfxid:GTS_PDFXVersion>"));
        if (TestHelpers.FindSystemFont() != null) Assert.Empty(reopened.CheckPdfX(conformance));
    }

    [Fact]
    public void KeepsTheTrappingStateAndDocumentId()
    {
        var doc = Document(PdfXConformance.PdfX4);
        doc.Info.Trapped = true;
        var first = PdfDocument.Open(doc.ToArray());
        Assert.True(first.Info.Trapped);
        Assert.Contains("<pdf:Trapped>True</pdf:Trapped>", Xmp(first));
        string id = Xmp(first).Split("<xmpMM:DocumentID>")[1].Split('<')[0];

        first.XConformance = PdfXConformance.PdfX4;
        first.Info.Title = "Changed";
        var second = PdfDocument.Open(first.ToArray());
        Assert.Contains($"<xmpMM:DocumentID>{id}</xmpMM:DocumentID>", Xmp(second));
        Assert.Single(second.Catalog.GetArray("OutputIntents")!); // the output intent of the file is kept
    }

    [Fact]
    public void RgbColorsAreMappedToSrgbForACmykPrintingCondition()
    {
        foreach (var conformance in new[] { PdfXConformance.PdfX3, PdfXConformance.PdfX4 })
        {
            var reopened = PdfDocument.Open(Document(conformance, rgb: true).ToArray());
            var defaultRgb = reopened.GetPage(1).Resources.GetDictionary(PdfName.ColorSpace)!.GetArray("DefaultRGB")!;
            Assert.Equal("ICCBased", ((PdfName)defaultRgb[0]).Value);
            Assert.Equal(3, defaultRgb.GetStream(1)!.GetInt(PdfName.N));
            Assert.DoesNotContain(reopened.CheckPdfX(conformance), i => i.Contains("RGB"));
        }
        // PDF/X-1a allows no ICC-based colors: RGB content is reported, not mapped
        var x1a = Document(PdfXConformance.PdfX1A, rgb: true);
        Assert.Contains(x1a.CheckPdfX(PdfXConformance.PdfX1A), i => i.Contains("RGB colors are not allowed in PDF/X-1a"));
        Assert.Null(PdfDocument.Open(x1a.ToArray()).GetPage(1).Resources.GetDictionary(PdfName.ColorSpace)?.Get("DefaultRGB"));
    }

    [Fact]
    public void GrayIsMappedForAnRgbPrintingConditionAndCmykIsReported()
    {
        var rgbIntent = new PdfOutputIntent(TestProfiles.Rgb, "Test RGB");
        var doc = PdfDocument.Create();
        doc.Info.Title = "RGB printing";
        doc.XConformance = PdfXConformance.PdfX4;
        doc.OutputIntent = rgbIntent;
        using (var canvas = doc.AddPage().GetCanvas())
        {
            canvas.DrawRectangle(72, 600, 100, 50, fill: PdfColor.Gray(0.5));
            canvas.DrawRectangle(72, 500, 100, 50, fill: PdfColor.Cmyk(0, 1, 0, 0));
        }
        var issues = doc.CheckPdfX(PdfXConformance.PdfX4);
        Assert.DoesNotContain(issues, i => i.Contains("gray"));
        Assert.Contains(issues, i => i.Contains("CMYK colors need a CMYK printing condition"));
        var defaultGray = PdfDocument.Open(doc.ToArray()).GetPage(1).Resources.GetDictionary(PdfName.ColorSpace)!.GetArray("DefaultGray")!;
        Assert.Equal(1, defaultGray.GetStream(1)!.GetInt(PdfName.N));
    }

    [Fact]
    public void CheckerReportsWhatThePartDoesNotAllow()
    {
        var doc = Document(PdfXConformance.PdfX3);
        using (var canvas = doc.GetPage(1).GetCanvas())
        {
            canvas.SetOpacity(0.5).SetFillColor(PdfColor.Cmyk(1, 0, 0, 0)).Rectangle(300, 300, 50, 50).Fill();
            canvas.DrawText("Helvetica", PdfStandardFont.Helvetica, 10, 300, 200);
        }
        doc.GetPage(1).AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = PdfName.Get("Link"),
            [PdfName.Rect] = PdfArray.FromNumbers(100, 100, 200, 120),
        });
        var issues = doc.CheckPdfX(PdfXConformance.PdfX3);
        Assert.Contains(issues, i => i.Contains("transparency is not allowed in PDF/X-3:2003"));
        Assert.Contains(issues, i => i.Contains("Helvetica is not embedded"));
        Assert.Contains(issues, i => i.Contains("Link annotation inside"));
        // transparency is allowed in PDF/X-4
        doc.XConformance = PdfXConformance.PdfX4;
        Assert.DoesNotContain(doc.CheckPdfX(PdfXConformance.PdfX4), i => i.Contains("transparency"));

        var plain = PdfDocument.Create();
        plain.AddPage();
        var missing = PdfXChecker.Check(plain, PdfXConformance.PdfX4);
        Assert.Contains(missing, i => i.Contains("GTS_PDFX"));
        Assert.Contains(missing, i => i.Contains("Trapped"));
        Assert.Contains(missing, i => i.Contains("neither TrimBox nor ArtBox"));
    }

    [Fact]
    public void RejectsSettingsThePartDoesNotAllow()
    {
        var noIntent = PdfDocument.Create();
        noIntent.AddPage();
        noIntent.XConformance = PdfXConformance.PdfX4;
        Assert.Contains("output intent", Assert.Throws<PdfException>(() => noIntent.ToArray()).Message);
        Assert.Contains(noIntent.CheckPdfX(PdfXConformance.PdfX4), i => i.Contains("requires an output intent"));

        var registered = PdfOutputIntent.Registered("FOGRA39", "Coated FOGRA39");
        Assert.False(registered.HasProfile);
        Assert.Throws<PdfException>(() => Document(PdfXConformance.PdfX4, intent: registered).ToArray());
        var x1a = PdfDocument.Open(Document(PdfXConformance.PdfX1A, intent: registered).ToArray());
        var intent = x1a.Catalog.GetArray("OutputIntents")!.GetDictionary(0)!;
        Assert.Equal("http://www.color.org", intent.GetText("RegistryName"));
        Assert.Null(intent.Get("DestOutputProfile"));

        // a display profile is no printing condition; PDF/X-1a needs CMYK
        Assert.Throws<PdfException>(() => Document(PdfXConformance.PdfX4, intent: new PdfOutputIntent(SrgbBytes(), "sRGB")).ToArray());
        Assert.Throws<PdfException>(() => Document(PdfXConformance.PdfX1A, intent: new PdfOutputIntent(TestProfiles.Rgb, "RGB")).ToArray());
        Assert.Throws<PdfException>(() => Document(PdfXConformance.PdfX1A).ToArray(new PdfSaveOptions { UseObjectStreams = true }));
        var withA4 = Document(PdfXConformance.PdfX4);
        withA4.Conformance = PdfAConformance.PdfA4;
        Assert.Throws<PdfException>(() => withA4.ToArray());

        Assert.Throws<ArgumentException>(() => new PdfOutputIntent(new byte[200], "none"));
    }

    [Theory]
    [InlineData(PdfXConformance.PdfX1A, PdfAConformance.PdfA1B)]
    [InlineData(PdfXConformance.PdfX3, PdfAConformance.PdfA3U)]
    [InlineData(PdfXConformance.PdfX4, PdfAConformance.PdfA2B)]
    public void CombinesWithPdfAOnOneProfile(PdfXConformance pdfx, PdfAConformance pdfa)
    {
        var doc = Document(pdfx, rgb: pdfx != PdfXConformance.PdfX1A);
        doc.Conformance = pdfa;
        var reopened = PdfDocument.Open(doc.ToArray());
        var intents = reopened.Catalog.GetArray("OutputIntents")!;
        Assert.Equal(2, intents.Count);
        Assert.Equal("GTS_PDFX", intents.GetDictionary(0)!.GetName(PdfName.S)!.Value);
        Assert.Equal("GTS_PDFA1", intents.GetDictionary(1)!.GetName(PdfName.S)!.Value);
        // PDF/A requires all output intents to use the same profile object
        Assert.Same(intents.GetDictionary(0)!.Get("DestOutputProfile")!.Resolve(), intents.GetDictionary(1)!.Get("DestOutputProfile")!.Resolve());
        var xmp = Xmp(reopened);
        Assert.Contains("<pdf:Trapped>False</pdf:Trapped>", xmp);
        Assert.Contains("<pdfaProperty:name>Trapped</pdfaProperty:name>", xmp); // declared for PDF/A-1 to -3
        if (TestHelpers.FindSystemFont() == null) return;
        Assert.Empty(reopened.CheckPdfA(pdfa));
        Assert.Empty(reopened.CheckPdfX(pdfx));
    }

    [Fact]
    public void PdfAAloneCanUseAPrintingCondition()
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Archive for print";
        doc.Conformance = PdfAConformance.PdfA2B;
        doc.OutputIntent = Cmyk;
        using (var canvas = doc.AddPage().GetCanvas()) canvas.DrawRectangle(72, 600, 100, 50, fill: PdfColor.Rgb(1, 0, 0));
        var reopened = PdfDocument.Open(doc.ToArray());
        var intent = reopened.Catalog.GetArray("OutputIntents")!.GetDictionary(0)!;
        Assert.Equal("GTS_PDFA1", intent.GetName(PdfName.S)!.Value);
        Assert.Equal("Test CMYK", intent.GetText("OutputConditionIdentifier"));
        Assert.NotNull(reopened.GetPage(1).Resources.GetDictionary(PdfName.ColorSpace)!.Get("DefaultRGB"));
        Assert.Empty(reopened.CheckPdfA(PdfAConformance.PdfA2B));
    }

    [Fact]
    public void TrappedIsReadAndWritten()
    {
        var doc = PdfDocument.Create();
        Assert.Null(doc.Info.Trapped);
        doc.Info.Trapped = true;
        Assert.Equal(PdfName.Get("True"), doc.Info.Dictionary!.Get(PdfName.Trapped));
        doc.Info.Dictionary![PdfName.Trapped] = PdfBoolean.False; // as some applications write it
        Assert.False(doc.Info.Trapped);
        doc.Info.Dictionary![PdfName.Trapped] = PdfName.Get("Unknown");
        Assert.Null(doc.Info.Trapped);
        doc.Info.Trapped = null;
        Assert.False(doc.Info.Dictionary!.ContainsKey(PdfName.Trapped));
    }

    private static byte[] SrgbBytes()
    {
        // the sRGB display profile of an ordinary PDF/A document
        var doc = PdfDocument.Create();
        doc.Conformance = PdfAConformance.PdfA2B;
        doc.AddPage();
        return PdfDocument.Open(doc.ToArray()).Catalog.GetArray("OutputIntents")!.GetDictionary(0)!.GetStream("DestOutputProfile")!.GetBytes();
    }
}
