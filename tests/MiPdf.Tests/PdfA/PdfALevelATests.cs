using System.Text;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Invoicing;
using MiPdf.Layout;
using MiPdf.Objects;
using MiPdf.PdfA;

namespace MiPdf.Tests.PdfA;

/// <summary>PDF/A level A (complete logical structure) and PDF/A-4e.</summary>
public class PdfALevelATests
{
    private static string Xmp(PdfDocument doc) => Encoding.UTF8.GetString(doc.GetXmpMetadata()!);

    [Theory]
    [InlineData(PdfAConformance.PdfA1A, "1", "%PDF-1.4")]
    [InlineData(PdfAConformance.PdfA2A, "2", "%PDF-1.7")]
    [InlineData(PdfAConformance.PdfA3A, "3", "%PDF-1.7")]
    public void LevelAIsTaggedAndIdentified(PdfAConformance conformance, string part, string header)
    {
        var path = TestHelpers.FindSystemFont();
        if (path == null) return;
        var font = PdfTrueTypeFont.FromFile(path);
        var doc = PdfDocument.Create();
        doc.Info.Title = "Archive";
        doc.Language = "en-US";
        doc.Conformance = conformance;
        Assert.NotNull(doc.StructureTree); // level A enables tagging
        using (var layout = new LayoutDocument(doc))
        {
            layout.Footer = ctx => ctx.Canvas.DrawText($"Page {ctx.PageNumber}", font, 8, ctx.ContentArea.Right, 30, alignment: TextAlignment.Right);
            layout.Add(new Paragraph("Heading", font, 16).AsHeading(1));
            layout.Add(new Paragraph("Text with ", font, 10).AddLink("a link", "https://example.org").Add("."));
            var table = new Table(1, 2) { Font = font, HeaderFont = font };
            table.AddHeaderCell("No.");
            table.AddHeaderCell("Name");
            table.AddCell("1");
            table.AddCell("One");
            layout.Add(table);
        }
        Assert.Empty(doc.CheckPdfA(conformance));
        var bytes = doc.ToArray();
        Assert.StartsWith(header, Encoding.ASCII.GetString(bytes, 0, 8));

        var reopened = PdfDocument.Open(bytes);
        Assert.True(reopened.IsTagged);
        Assert.Contains($"<pdfaid:part>{part}</pdfaid:part>", Xmp(reopened));
        Assert.Contains("<pdfaid:conformance>A</pdfaid:conformance>", Xmp(reopened));
        Assert.Equal(conformance, reopened.GetPdfAIdentification()!.ToConformance());
        // the link annotation is part of the structure
        Assert.All(reopened.GetPage(1).Annotations, a => Assert.True(a.Dictionary.ContainsKey(PdfName.Get("StructParent"))));
        Assert.Empty(reopened.CheckPdfA(conformance));
    }

    [Fact]
    public void LevelAReportsUntaggedContent()
    {
        var doc = PdfDocument.Create();
        doc.Conformance = PdfAConformance.PdfA2A;
        using (var canvas = doc.AddPage().GetCanvas())
            canvas.SetFillColor(PdfColor.Gray(0.5)).Rectangle(72, 600, 100, 100).Fill();
        var issues = doc.CheckPdfA(PdfAConformance.PdfA2A);
        Assert.Contains(issues, i => i.Contains("neither tagged nor marked as artifact"));
        // level B does not need the structure
        var levelB = PdfDocument.Create();
        levelB.Conformance = PdfAConformance.PdfA2B;
        using (var canvas = levelB.AddPage().GetCanvas())
            canvas.SetFillColor(PdfColor.Gray(0.5)).Rectangle(72, 600, 100, 100).Fill();
        Assert.DoesNotContain(levelB.CheckPdfA(PdfAConformance.PdfA2B), i => i.Contains("tagged"));
    }

    [Fact]
    public void LevelA1EmbeddedFontHasCidSet()
    {
        var path = TestHelpers.FindSystemFont();
        if (path == null) return;
        var doc = PdfDocument.Create();
        doc.Conformance = PdfAConformance.PdfA1A;
        using (var layout = new LayoutDocument(doc)) layout.Add(new Paragraph("CIDSet", PdfTrueTypeFont.FromFile(path), 12));
        var reopened = PdfDocument.Open(doc.ToArray());
        var font = reopened.GetPage(1).Resources.GetDictionary(PdfName.Font)!.Select(kv => kv.Value.Resolve()).OfType<PdfDictionary>().First();
        var descriptor = font.GetArray(PdfName.DescendantFonts)!.GetDictionary(0)!.GetDictionary(PdfName.FontDescriptor)!;
        Assert.NotNull(descriptor.GetStream("CIDSet"));
    }

    [Fact]
    public void FacturXKeepsLevelA()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.Conformance = PdfAConformance.PdfA3A;
        FacturX.Attach(doc, Invoicing.FacturXConsistencyTests.Xml(), FacturXProfile.EN16931);
        Assert.Equal(PdfAConformance.PdfA3A, doc.Conformance);
    }

    [Fact]
    public void PdfA4EAllowsAttachmentsWithoutRequiringThem()
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Engineering";
        doc.Conformance = PdfAConformance.PdfA4E;
        doc.AddPage();
        Assert.Empty(doc.CheckPdfA(PdfAConformance.PdfA4E));
        var bytes = doc.ToArray();
        Assert.StartsWith("%PDF-2.0", Encoding.ASCII.GetString(bytes, 0, 8));
        var reopened = PdfDocument.Open(bytes);
        Assert.Contains("<pdfaid:conformance>E</pdfaid:conformance>", Xmp(reopened));
        Assert.Equal(PdfAConformance.PdfA4E, reopened.GetPdfAIdentification()!.ToConformance());

        doc.AddAttachment("data.csv", Encoding.UTF8.GetBytes("a;b"), "text/csv");
        Assert.DoesNotContain(doc.CheckPdfA(PdfAConformance.PdfA4E), i => i.Contains("embedded"));
        Assert.Contains(doc.CheckPdfA(PdfAConformance.PdfA4), i => i.Contains("embedded"));
    }

    [Fact]
    public void ThreeDAnnotationsRequirePdfA4E()
    {
        var doc = PdfDocument.Create();
        doc.AddPage().AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = PdfName.Get("3D"),
            [PdfName.Rect] = PdfArray.FromNumbers(100, 100, 300, 300),
            [PdfName.F] = new PdfNumber(4),
        });
        Assert.Contains(PdfAChecker.Check(doc, PdfAConformance.PdfA4F), i => i.Contains("3D annotations require PDF/A-4e"));
        Assert.DoesNotContain(PdfAChecker.Check(doc, PdfAConformance.PdfA4E), i => i.Contains("3D annotations"));
    }
}
