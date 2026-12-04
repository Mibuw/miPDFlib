using System.Text;
using MiPdf.Graphics;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.Rendering;
using MiPdf.Text;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for the findings of the security audit of December 2026 (docs/SECURITY-AUDIT.md). The documents
/// are built as an attacker would: small, and with structures much deeper than any real document has. A test that
/// fails here may end the test process with a stack overflow instead of failing on its own.
/// </summary>
public class AuditFindingsTests
{
    private static PdfName N(string name) => PdfName.Get(name);

    /// <summary>
    /// A page that draws the first of <paramref name="depth"/> forms, each of which draws the next one; the last form
    /// shows text in a font that is not embedded.
    /// </summary>
    private static PdfDocument FormsDrawingEachOther(int depth)
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 200, 200));
        var font = doc.AddObject(new PdfDictionary
        {
            [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = N("Type1"), [PdfName.BaseFont] = N("Helvetica"),
        });
        PdfObject next = doc.AddObject(Form("BT /F1 12 Tf 10 10 Td (bottom) Tj ET",
            new PdfDictionary { [PdfName.Font] = new PdfDictionary { [N("F1")] = font } }));
        for (int i = 1; i < depth; i++)
            next = doc.AddObject(Form("/Fm Do", new PdfDictionary { [PdfName.XObject] = new PdfDictionary { [N("Fm")] = next } }));
        page.Resources[PdfName.XObject] = new PdfDictionary { [N("Fm")] = next };
        page.SetContent("/Fm Do"u8.ToArray());
        return PdfDocument.Open(doc.ToArray());

        static PdfStream Form(string content, PdfDictionary resources)
        {
            var form = new PdfStream(Encoding.ASCII.GetBytes(content), compress: false);
            form[PdfName.Type] = PdfName.XObject;
            form[PdfName.Subtype] = PdfName.Form;
            form[PdfName.BBox] = PdfArray.FromRectangle(new PdfRectangle(0, 0, 200, 200));
            form[PdfName.Resources] = resources;
            return form;
        }
    }

    /// <summary>The number of forms drawn through each other, from the page down (walked without recursion).</summary>
    private static int FormDepth(PdfPage page)
    {
        int depth = 0;
        var resources = page.Resources;
        while (resources.GetDictionary(PdfName.XObject)?.GetStream(N("Fm")) is { } form)
        {
            depth++;
            resources = form.GetDictionary(PdfName.Resources) ?? new PdfDictionary();
        }
        return depth;
    }

    [Fact]
    public void PagesWithLongChainsOfReferencesAreCopied()
    {
        // F-01: the importer followed references by recursion; a chain of forms ended the process
        const int depth = 50_000;
        using var source = FormsDrawingEachOther(depth);

        using var copy = PdfDocument.Create();
        copy.ImportPage(source.GetPage(1));
        Assert.Equal(depth, FormDepth(copy.GetPage(1)));
        using var extracted = source.ExtractPages(new[] { 1 });
        using var merged = PdfDocument.Merge(new[] { source, extracted });
        Assert.Equal(2, merged.PageCount);

        // the copies are complete documents
        using var reopened = PdfDocument.Open(merged.ToArray());
        Assert.False(reopened.WasRepaired);
        Assert.Equal(depth, FormDepth(reopened.GetPage(2)));
    }

    [Fact]
    public void ObjectsThatReferToEachOtherAreCopiedOnce()
    {
        // the queue of the importer keeps what the recursion did: shared objects once, cycles closed
        var doc = PdfDocument.Create();
        var a = new PdfDictionary { [N("Name")] = new PdfString("a") };
        var b = new PdfDictionary { [N("Name")] = new PdfString("b") };
        var refA = doc.AddObject(a);
        var refB = doc.AddObject(b);
        a[N("Other")] = refB;
        b[N("Other")] = refA;
        var holder = new PdfArray(refA, refB, refA);
        using var source = PdfDocument.Open(Rewrap(doc, holder));
        var sourceHolder = source.Catalog.GetArray(N("Holder"))!;

        using var target = PdfDocument.Create();
        var copied = (PdfArray)target.ImportObject(sourceHolder);
        var copyA = (PdfReference)copied[0];
        Assert.Equal(copyA, copied[2]);
        var dictA = (PdfDictionary)copyA.Resolve();
        var dictB = (PdfDictionary)dictA.Get(N("Other"))!.Resolve();
        Assert.Equal("a", dictA.GetText(N("Name")));
        Assert.Equal("b", dictB.GetText(N("Name")));
        Assert.Same(dictA, dictB.Get(N("Other"))!.Resolve());

        static byte[] Rewrap(PdfDocument doc, PdfArray holder)
        {
            doc.AddPage();
            doc.Catalog[N("Holder")] = holder;
            return doc.ToArray();
        }
    }

    [Fact]
    public void ThePdfUAAndPdfAChecksFollowFormsOfAnyDepth()
    {
        // F-02: both checks descended into form resources by recursion
        const int depth = 50_000;
        using var doc = FormsDrawingEachOther(depth);
        // the font of the innermost form is found: the walk reaches the bottom
        Assert.Contains(doc.CheckPdfUA(), issue => issue.Contains("Helvetica is not embedded"));
        Assert.Contains(doc.CheckPdfA(PdfAConformance.PdfA2B), issue => issue.Contains("Helvetica is not embedded"));
    }

    /// <summary>A page filled in a Separation color space whose tint transform has <paramref name="inputs"/> inputs.</summary>
    private static PdfDocument TintTransformWithInputs(int inputs)
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 100, 100));
        var function = new PdfStream("{ pop 0 0 }"u8.ToArray(), compress: true);
        function[N("FunctionType")] = new PdfNumber(4);
        function[N("Domain")] = new PdfArray(Enumerable.Range(0, 2 * inputs).Select(i => (PdfObject)new PdfNumber(i % 2)));
        function[N("Range")] = new PdfArray(new PdfNumber(0), new PdfNumber(1), new PdfNumber(0), new PdfNumber(1), new PdfNumber(0), new PdfNumber(1));
        page.Resources[PdfName.ColorSpace] = new PdfDictionary
        {
            [N("Sep")] = new PdfArray(N("Separation"), N("Spot"), N("DeviceRGB"), doc.AddObject(function)),
        };
        page.Resources[PdfName.Font] = new PdfDictionary
        {
            [N("F1")] = new PdfDictionary { [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = N("Type1"), [PdfName.BaseFont] = N("Helvetica") },
        };
        page.SetContent("/Sep cs 0.5 sc 0 0 100 100 re f BT /F1 12 Tf 10 50 Td (colored) Tj ET"u8.ToArray());
        return PdfDocument.Open(doc.ToArray());
    }

    [Fact]
    public void FunctionsWithMoreThan32InputsAreInvalid()
    {
        // F-03: the inputs of a function were allocated on the stack, as many as its /Domain asked for
        using var huge = TintTransformWithInputs(200_000);
        Assert.Equal("colored", huge.GetPage(1).ExtractText().Trim());
        Assert.NotEmpty(PdfTextExtractor.ExtractLetters(huge.GetPage(1)));
        Assert.Equal(100, PdfRenderer.Render(huge.GetPage(1), new PdfRenderOptions { Dpi = 72 }).Width);

        // 32 inputs are still a function, 33 are not
        using var at32 = TintTransformWithInputs(32);
        using var at33 = TintTransformWithInputs(33);
        PdfFunction? Load(PdfDocument d) =>
            PdfFunction.Load(d.GetPage(1).Resources.GetDictionary(PdfName.ColorSpace)!.GetArray(N("Sep"))![3]);
        Assert.Equal(32, Load(at32)!.Inputs);
        Assert.Null(Load(at33));
    }
}
