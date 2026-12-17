using System.Security.Cryptography.X509Certificates;
using MiPdf.Fonts;
using MiPdf.Images;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// Signing keeps a PDF/A document conforming. veraPDF found two ways it did not: invisible signatures and document
/// time-stamps in PDF/A-1 (whose fields had no appearance, rule 6.9-2), and visible signatures whose text was in the
/// default standard font, which is not embedded (rule 6.2.11.4.1 and its counterparts) – signing refuses those now.
/// </summary>
public class PdfASigningTests : IClassFixture<TestPki>
{
    private readonly TestPki _pki;

    public PdfASigningTests(TestPki pki) => _pki = pki;

    private static byte[] CreatePdf(PdfAConformance? pdfA = null, PdfUAConformance? pdfUA = null)
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Signed";
        doc.Language = "en";
        doc.Conformance = pdfA;
        doc.UAConformance = pdfUA;
        doc.AddPage();
        return doc.ToArray();
    }

    private IExternalSigner Ecdsa => new CertificateSigner(_pki.EcPublic.CopyWithPrivateKey(_pki.EcKey));

    private static PdfDictionary[] Widgets(byte[] pdf) =>
        PdfDocument.Open(pdf).GetPage(1).Annotations.Where(a => a.Subtype == "Widget").Select(a => a.Dictionary).ToArray();

    [NotOnMonoTheory("Mono has no ECDSA for the seal")]
    [InlineData(PdfAConformance.PdfA1B)]
    [InlineData(PdfAConformance.PdfA2B)]
    [InlineData(PdfAConformance.PdfA4)]
    public void InvisibleSignaturesAndDocumentTimeStampsKeepTheDocumentConforming(PdfAConformance conformance)
    {
        // an ECDSA seal, a second signature and a document time-stamp, as for B-LTA: all three fields are invisible
        var signed = PdfSigner.Sign(CreatePdf(conformance), Ecdsa, new PdfSignatureOptions { SignerName = "Seal" });
        signed = PdfSigner.Sign(signed, _pki.Rsa, new PdfSignatureOptions());
        signed = PdfSigner.AddDocumentTimestamp(signed, new FakeTsa(_pki));

        Assert.All(PdfSignatureValidator.Validate(signed), r => Assert.True(r.IsIntegrityValid, string.Join("; ", r.Errors)));
        var widgets = Widgets(signed);
        Assert.Equal(3, widgets.Length);
        foreach (var widget in widgets)
        {
            // an empty appearance of size 0×0, as Acrobat gives an invisible signature
            var appearance = widget.GetDictionary(PdfName.AP)!.GetStream(PdfName.N)!;
            Assert.Equal(new[] { 0.0, 0, 0, 0 }, appearance.GetArray(PdfName.BBox)!.Select(n => ((PdfNumber)n.Resolve()!).Value));
            Assert.Empty(appearance.GetBytes());
        }
        Assert.Empty(PdfDocument.Open(signed).CheckPdfA(conformance));
    }

    [Fact]
    public void ThePdfACheckerReportsAFormFieldWithoutAppearanceInPdfA1()
    {
        // PDF/A-1 requires an appearance for every form field, one without a size too; the later parts do not
        var doc = PdfDocument.Open(PdfSigner.Sign(CreatePdf(PdfAConformance.PdfA1B), _pki.Rsa, new PdfSignatureOptions()));
        doc.GetPage(1).Annotations.Single(a => a.Subtype == "Widget").Dictionary.Remove(PdfName.AP);
        Assert.Contains(doc.CheckPdfA(PdfAConformance.PdfA1B), issue => issue.Contains("Widget annotation without appearance"));
        Assert.Empty(doc.CheckPdfA(PdfAConformance.PdfA2B));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1B, null, "PDF/A-1b")]
    [InlineData(PdfAConformance.PdfA2B, null, "PDF/A-2b")]
    [InlineData(PdfAConformance.PdfA4, null, "PDF/A-4")]
    [InlineData(null, PdfUAConformance.PdfUA1, "PDF/UA-1")]
    [InlineData(null, PdfUAConformance.PdfUA2, "PDF/UA-2")]
    public void AVisibleSignatureInAStandardFontIsRefusedWhereFontsMustBeEmbedded(PdfAConformance? pdfA, PdfUAConformance? pdfUA, string standard)
    {
        var pdf = CreatePdf(pdfA, pdfUA);
        var options = new PdfSignatureOptions { Rectangle = new PdfRectangle(300, 50, 500, 120), Reason = "Approved" };
        var e = Assert.Throws<PdfException>(() => PdfSigner.Sign(pdf, _pki.Rsa, options));
        Assert.Contains(standard, e.Message);
        Assert.Contains("PdfSignatureAppearance.Font", e.Message);
        // two-step signing is refused before anything is signed, too
        Assert.Throws<PdfException>(() => PdfSigner.PrepareExternalSignature(pdf, options, _pki.Rsa, 16384));
    }

    [Fact]
    public void ADocumentThatClaimsPdfXIsTreatedAlike()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.Info.Set(PdfName.Get("GTS_PDFXVersion"), "PDF/X-4");
        var e = Assert.Throws<PdfException>(() => PdfSigner.Sign(doc.ToArray(), _pki.Rsa, new PdfSignatureOptions { Rectangle = new PdfRectangle(300, 50, 500, 120) }));
        Assert.Contains("PDF/X-4", e.Message);
    }

    [Fact]
    public void AStandardFontIsAcceptedWhereItIsNotDrawnOrNotRestricted()
    {
        var rect = new PdfRectangle(300, 50, 500, 120);
        // a document without a standard to conform to
        Assert.Single(PdfSignatureValidator.Validate(PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { Rectangle = rect })));
        // an appearance without text uses no font
        var imageOnly = new PdfSignatureOptions
        {
            Rectangle = rect,
            Appearance = new PdfSignatureAppearance
            {
                Image = PdfImage.FromBytes(TestHelpers.CreatePng(2, 2, new byte[16], alpha: true)),
                ImagePosition = SignatureImagePosition.ImageOnly,
            },
        };
        var signed = PdfSigner.Sign(CreatePdf(PdfAConformance.PdfA2B), _pki.Rsa, imageOnly);
        Assert.Single(PdfSignatureValidator.Validate(signed));
    }

    [NotOnMonoFact("Mono has no ECDSA")]
    public void AVisibleSignatureInAnEmbeddedFontKeepsTheDocumentConforming()
    {
        var path = TestHelpers.FindSystemFont();
        if (path == null) return;
        var signed = PdfSigner.Sign(CreatePdf(PdfAConformance.PdfA1B), Ecdsa, new PdfSignatureOptions
        {
            Rectangle = new PdfRectangle(300, 50, 500, 120),
            Appearance = new PdfSignatureAppearance { Font = PdfTrueTypeFont.FromFile(path) },
        });
        Assert.True(Assert.Single(PdfSignatureValidator.Validate(signed)).IsIntegrityValid);
        Assert.Empty(PdfDocument.Open(signed).CheckPdfA(PdfAConformance.PdfA1B));
    }
}
