using System.Security.Cryptography;
using MiPdf.Fonts;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// Time-stamp tokens encoded as PKCS #7 did, without the OCTET STRING of RFC 5652 (SignedCms of .NET Framework writes
/// them so): the validator uses them, as .NET reads them, and warns that other validators may leave them out.
/// </summary>
public class TimestampEncodingTests : IClassFixture<TestPki>
{
    private readonly TestPki _pki;

    public TimestampEncodingTests(TestPki pki) => _pki = pki;

    private static byte[] CreatePdf()
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Contract", PdfStandardFont.Helvetica, 12, 72, 700);
        return doc.ToArray();
    }

    [Fact]
    public void ContentIsRecognizedWithAndWithoutOctetString()
    {
        // the tokens of the tests are encoded as RFC 5652 requires, on .NET Framework too
        Assert.True(CmsVerifier.HasOctetStringContent(new FakeTsa(_pki).GetTimestampToken(new byte[32], HashAlgorithmName.SHA256)));
        Assert.False(CmsVerifier.HasOctetStringContent(new FakeTsa(_pki) { Pkcs7Encoding = true }.GetTimestampToken(new byte[32], HashAlgorithmName.SHA256)));
        // a signature has no content (detached); what cannot be read is left to the other checks
        var signature = PdfSignatureValidator.Validate(PdfSigner.Sign(CreatePdf(), _pki.Rsa)).Single().Cms!;
        Assert.True(CmsVerifier.HasOctetStringContent(signature));
        Assert.True(CmsVerifier.HasOctetStringContent(new byte[] { 0x30, 0x03, 0x02, 0x01 }));
        Assert.True(CmsVerifier.HasOctetStringContent(Array.Empty<byte>()));
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("content")]
    [InlineData("document")]
    public void TimestampEncodedAsPkcs7IsUsedWithAWarning(string kind)
    {
        var conformant = Validate(kind, new FakeTsa(_pki));
        var pkcs7 = Validate(kind, new FakeTsa(_pki) { Pkcs7Encoding = true });

        Assert.All(conformant, r => Assert.Empty(r.Warnings));
        Assert.All(conformant, r => Assert.DoesNotContain("warnings", r.ToString()));
        var warned = Assert.Single(pkcs7, r => r.Warnings.Count > 0);
        Assert.Equal(kind == "document", warned.IsDocumentTimestamp);
        string warning = Assert.Single(warned.Warnings);
        Assert.StartsWith($"The {kind} time-stamp token is encoded as PKCS #7 did, not as RFC 5652 requires", warning);
        Assert.EndsWith(" – warnings: " + warning, warned.ToString());

        // otherwise the same results: the time-stamp is used
        Assert.Equal(conformant.Count, pkcs7.Count);
        foreach (var (a, b) in conformant.Zip(pkcs7, (a, b) => (a, b)))
        {
            Assert.Empty(b.Errors);
            Assert.True(b.IsIntegrityValid);
            Assert.Equal(a.Verdict, b.Verdict);
            Assert.Equal(a.VerdictReason, b.VerdictReason);
            Assert.Equal(a.Level, b.Level);
            Assert.Equal(a.HasTimestamp, b.HasTimestamp);
            Assert.Equal(a.IsTimestampTrusted, b.IsTimestampTrusted);
            Assert.Equal(a.ContentTimestampTime.HasValue, b.ContentTimestampTime.HasValue);
            Assert.Equal(a.IsContentTimestampTrusted, b.IsContentTimestampTrusted);
        }
        var signature = pkcs7.Single(r => !r.IsDocumentTimestamp);
        Assert.Equal(kind switch { "signature" => PadesLevel.BT, "content" => PadesLevel.BB, _ => PadesLevel.BLTA }, signature.Level);
        Assert.Equal(kind == "content", signature.ContentTimestampTime.HasValue);
        Assert.Equal(kind != "content", signature.HasTimestamp);
    }

    /// <summary>Signs with a time-stamp of <paramref name="tsa"/> of the kind given and validates with the test CA as trust anchor.</summary>
    private IReadOnlyList<SignatureValidationResult> Validate(string kind, FakeTsa tsa)
    {
        byte[] pdf = kind switch
        {
            "signature" => PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { TimestampClient = tsa }),
            "content" => PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { ContentTimestampClient = tsa }),
            _ => PdfLtv.MakeLta(PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { TimestampClient = new FakeTsa(_pki) }), tsa,
                new LtvOptions { RevocationSource = new FakeRevocationSource(_pki, ocsp: false) }).Pdf,
        };
        var options = new SignatureValidationOptions { CheckCertificateChain = true };
        options.TrustedRoots.Add(_pki.Ca);
        return PdfSignatureValidator.Validate(pdf, options);
    }
}
