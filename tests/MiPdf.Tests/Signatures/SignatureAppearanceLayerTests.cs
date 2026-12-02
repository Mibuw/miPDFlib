using System.Text;
using System.Text.RegularExpressions;
using MiPdf.Fonts;
using MiPdf.Images;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// What Adobe Acrobat needs of a signed document beyond a valid signature: an appearance in its layers, and an update
/// that is written as Acrobat writes one. Found with documents an application had signed with an image as appearance:
/// Acrobat reported "Error during signature verification. Expected a dict object." for a signature that was valid.
/// </summary>
public class SignatureAppearanceLayerTests : IClassFixture<TestPki>
{
    private readonly TestPki _pki;

    public SignatureAppearanceLayerTests(TestPki pki) => _pki = pki;

    private static byte[] CreatePdf(bool objectStreams = false)
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        return doc.ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams });
    }

    private static PdfSignatureOptions WithImage(SignatureImagePosition position) => new()
    {
        Rectangle = new PdfRectangle(300, 50, 500, 120),
        SignerName = "Max Mustermann",
        Appearance = new PdfSignatureAppearance
        {
            Image = PdfImage.FromBytes(TestHelpers.CreatePng(2, 2, new byte[16], alpha: true)),
            ImagePosition = position,
        },
    };

    private static string Content(PdfStream stream) => Encoding.Latin1.GetString(stream.GetBytes());

    [Theory]
    [InlineData(SignatureImagePosition.ImageOnly)]
    [InlineData(SignatureImagePosition.Left)]
    [InlineData(SignatureImagePosition.Top)]
    [InlineData(SignatureImagePosition.Background)]
    public void TheAppearanceIsBuiltOfTheLayersOfAcrobat(SignatureImagePosition position)
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa, WithImage(position));
        Assert.True(Assert.Single(PdfSignatureValidator.Validate(signed)).IsIntegrityValid);
        var widget = PdfDocument.Open(signed).GetPage(1).Annotations.Single(a => a.Subtype == "Widget").Dictionary;
        var normal = widget.GetDictionary(PdfName.AP)!.GetStream(PdfName.N)!;

        // the appearance stream paints /FRM and nothing else, /FRM paints the empty layer /n0 and the content /n2
        Assert.Equal("q 1 0 0 1 0 0 cm /FRM Do Q\n", Content(normal));
        var painted = normal.GetDictionary(PdfName.Resources)!.GetDictionary(PdfName.XObject)!;
        Assert.Equal(new[] { "FRM" }, painted.Keys.Select(k => k.Value));
        var layers = painted.GetStream(PdfName.Get("FRM"))!;
        Assert.Equal("q 1 0 0 1 0 0 cm /n0 Do Q\nq 1 0 0 1 0 0 cm /n2 Do Q\n", Content(layers));
        var inner = layers.GetDictionary(PdfName.Resources)!.GetDictionary(PdfName.XObject)!;
        Assert.Equal(new[] { "n0", "n2" }, inner.Keys.Select(k => k.Value).Order());
        var blank = inner.GetStream(PdfName.Get("n0"))!;
        var content = inner.GetStream(PdfName.Get("n2"))!;
        Assert.Equal("% DSBlank\n", Content(blank));

        // what the appearance stream and /FRM paint are forms with /Resources: that is what Acrobat expects there
        foreach (var form in new[] { normal, layers, blank, content })
        {
            Assert.Equal("Form", form.GetName(PdfName.Subtype)?.Value);
            Assert.NotNull(form.GetDictionary(PdfName.Resources));
        }

        // the image is painted by the layer of the content, together with the text
        var image = Assert.Single(content.GetDictionary(PdfName.Resources)!.GetDictionary(PdfName.XObject)!).Value.Resolve();
        Assert.Equal("Image", Assert.IsType<PdfStream>(image).GetName(PdfName.Subtype)?.Value);
        Assert.Contains(" Do", Content(content));
        Assert.Equal(position != SignatureImagePosition.ImageOnly, Content(content).Contains("Tj"));
        Assert.Same(content, TestHelpers.SignatureContentLayer(widget));
    }

    [Fact]
    public void AnAppearanceOfTextHasTheSameLayers()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { Rectangle = new PdfRectangle(300, 50, 500, 120), Reason = "Approved" });
        var doc = PdfDocument.Open(signed);
        var widget = doc.GetPage(1).Annotations.Single(a => a.Subtype == "Widget").Dictionary;
        Assert.Equal("q 1 0 0 1 0 0 cm /FRM Do Q\n", Content(widget.GetDictionary(PdfName.AP)!.GetStream(PdfName.N)!));
        var content = TestHelpers.SignatureContentLayer(widget);
        Assert.Contains("Tj", Content(content));
        Assert.NotNull(content.GetDictionary(PdfName.Resources)!.GetDictionary(PdfName.Font));
        // the text of the appearance is found where it was before
        Assert.Contains("Approved", doc.GetPage(1).ExtractText(new MiPdf.Text.TextExtractionOptions { IncludeAnnotations = true }));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B, true)]
    [InlineData(PdfAConformance.PdfA2B, false)]
    public void TheFontOfAnAppearanceInADocumentOfPdfA1HasItsCidSet(PdfAConformance conformance, bool expected)
    {
        // PDF/A-1 requires the entry for the subset of a font; a signature adds such a subset to a document it has
        // read from a file (veraPDF reported rule 6.3.5-3 for signed documents of PDF/A-1b)
        var path = TestHelpers.FindSystemFont();
        if (path == null) return;
        var doc = PdfDocument.Create();
        doc.Conformance = conformance;
        using (var canvas = doc.AddPage().GetCanvas()) canvas.DrawText("PDF/A", PdfTrueTypeFont.FromFile(path), 12, 72, 700);
        var signed = PdfSigner.Sign(doc.ToArray(), _pki.Rsa, new PdfSignatureOptions
        {
            Rectangle = new PdfRectangle(300, 50, 500, 120),
            Appearance = new PdfSignatureAppearance { Font = PdfTrueTypeFont.FromFile(path) },
        });
        var reopened = PdfDocument.Open(signed);
        var content = TestHelpers.SignatureContentLayer(reopened.GetPage(1).Annotations.Single(a => a.Subtype == "Widget").Dictionary);
        var font = Assert.IsAssignableFrom<PdfDictionary>(Assert.Single(content.GetDictionary(PdfName.Resources)!.GetDictionary(PdfName.Font)!).Value.Resolve());
        var descriptor = font.GetArray(PdfName.DescendantFonts)!.GetDictionary(0)!.GetDictionary(PdfName.FontDescriptor)!;
        Assert.Equal(expected, descriptor.GetStream("CIDSet") != null);
        Assert.Empty(reopened.CheckPdfA(conformance));
    }

    [Fact]
    public void NothingIsLeftInASignedDocumentThatNoObjectRefersTo()
    {
        // a visible signature once left the empty appearance of its new field behind
        var variants = new[]
        {
            WithImage(SignatureImagePosition.ImageOnly),
            new PdfSignatureOptions { Rectangle = new PdfRectangle(300, 50, 500, 120) },
            new PdfSignatureOptions(),
        };
        foreach (var options in variants)
        {
            var doc = PdfDocument.Open(PdfSigner.Sign(CreatePdf(), _pki.Rsa, options));
            var reached = new HashSet<int>();
            void Visit(PdfObject? value)
            {
                switch (value)
                {
                    case PdfReference reference:
                        if (reached.Add(reference.ObjectNumber)) Visit(doc.Store.GetObject(reference.ObjectNumber));
                        break;
                    case PdfDictionary dictionary:
                        foreach (var (_, entry) in dictionary) Visit(entry);
                        break;
                    case PdfArray array:
                        foreach (var item in array) Visit(item);
                        break;
                }
            }
            Visit(doc.Trailer);
            Assert.Empty(doc.Store.FileEntries().Select(e => e.Number).Where(n => !reached.Contains(n)));
        }
    }

    [Fact]
    public void TheCrossReferenceStreamOfAnUpdateCoversObject0()
    {
        // as the cross-reference table of an update does, and as Acrobat writes its own updates
        var original = CreatePdf(objectStreams: true);
        var signed = PdfSigner.Sign(original, _pki.Rsa, WithImage(SignatureImagePosition.ImageOnly));
        string update = Encoding.Latin1.GetString(signed, original.Length, signed.Length - original.Length);
        Assert.Contains("/XRef", update);
        Assert.Matches(@"/Index\s*\[\s*0 \d", update);
        Assert.Contains("/Prev", update);
        Assert.True(Assert.Single(PdfSignatureValidator.Validate(signed)).IsIntegrityValid);
        var reopened = PdfDocument.Open(signed);
        Assert.False(reopened.WasRepaired);
        Assert.Equal(1, reopened.PageCount);

        // a second signature leaves the first one as it is
        var twice = PdfSigner.Sign(signed, _pki.Rsa, new PdfSignatureOptions { Rectangle = new PdfRectangle(50, 50, 250, 120) });
        var results = PdfSignatureValidator.Validate(twice);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.IsIntegrityValid, string.Join("; ", r.Errors)));
        Assert.False(results[0].HasDisallowedChanges);
    }
}
