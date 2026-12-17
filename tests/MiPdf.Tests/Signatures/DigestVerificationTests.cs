using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Fonts;
using MiPdf.Objects;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// Signatures are created and verified from the digest of the signed byte ranges. Cross-checked with SignedCms in both
/// directions, and tampering must be detected.
/// </summary>
public class DigestVerificationTests : IClassFixture<TestPki>
{
    private readonly TestPki _pki;

    public DigestVerificationTests(TestPki pki) => _pki = pki;

    private static byte[] CreatePdf()
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas())
            c.DrawText("Digest verification", PdfStandardFont.Helvetica, 12, 72, 700);
        return doc.ToArray();
    }

    private X509Certificate2 CreateEcCertificate(out ECDsa key)
    {
        key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var request = new CertificateRequest("CN=EC signer", key, HashAlgorithmName.SHA384);
        var now = DateTimeOffset.UtcNow;
        return request.Create(_pki.Ca.SubjectName, X509SignatureGenerator.CreateForRSA(_pki.CaKey, RSASignaturePadding.Pkcs1),
            now.AddDays(-1), now.AddYears(1), new byte[] { 9, 9 }).CopyWithPrivateKey(key);
    }

    /// <summary>The CMS of the signature of a signed PDF and the bytes of its byte ranges.</summary>
    private static (byte[] Cms, byte[] Data) CmsAndSignedBytes(byte[] signed)
    {
        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.True(result.IsIntegrityValid, string.Join("; ", result.Errors));
        var range = result.SignatureDictionary!.GetArray(PdfName.ByteRange)!.Select(o => (int)((PdfNumber)o).LongValue).ToArray();
        return (result.Cms!, signed.AsSpan(0, range[1]).ToArray().Concat(signed.AsSpan(range[2], range[3]).ToArray()).ToArray());
    }

    /// <summary>Verifies the signature of a signed PDF with SignedCms over the copied byte ranges.</summary>
    private static void CheckWithSignedCms(byte[] signed)
    {
        var (encoded, data) = CmsAndSignedBytes(signed);
        var cms = new SignedCms(new ContentInfo(data), detached: true);
        cms.Decode(encoded);
        cms.CheckSignature(verifySignatureOnly: true);
    }

#if NETFRAMEWORK
    /// <summary>
    /// SignedCms of .NET Framework is the CryptoAPI of Windows. Windows Server 2022 and 2025 reject every CMS signature
    /// with RSASSA-PSS (STATUS_INVALID_SIGNATURE), also those of SignedCms of .NET, which CNG and .NET verify; Windows
    /// 11 accepts them. Its verdict on such a signature of SignedCms of .NET 10 (Resources/rsa-pss-fixtures.txt):
    /// null if it accepts it, otherwise the HRESULT.
    /// </summary>
    private static readonly Lazy<string?> CryptoApiOnRsaPssOfDotNet = new(() =>
    {
        var fixtures = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Resources", "rsa-pss-fixtures.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)).Select(l => l.Split('\t'))
            .ToDictionary(p => p[0], p => Convert.FromBase64String(p[1]));
        return CryptoApiVerdict(fixtures["signedcms"], fixtures["content"]);
    });

    private static string? CryptoApiVerdict(byte[] encoded, byte[] data)
    {
        try
        {
            var cms = new SignedCms(new ContentInfo(data), detached: true);
            cms.Decode(encoded);
            cms.CheckSignature(verifySignatureOnly: true);
            return null;
        }
        catch (CryptographicException ex)
        {
            return $"0x{ex.HResult:X8} {ex.Message}";
        }
    }

    [NotOnMonoFact("Mono has no RSASSA-PSS")]
    public void TheCryptoApiDecidesOnRsaPssSignaturesAsOnThoseOfDotNet()
    {
        foreach (var hash in new[] { HashAlgorithmName.SHA256, HashAlgorithmName.SHA384, HashAlgorithmName.SHA512 })
        {
            var (encoded, data) = CmsAndSignedBytes(PdfSigner.Sign(CreatePdf(), _pki.Rsa,
                new PdfSignatureOptions { RsaPadding = RSASignaturePadding.Pss, DigestAlgorithm = hash }));
            Assert.Equal(CryptoApiOnRsaPssOfDotNet.Value, CryptoApiVerdict(encoded, data));
        }
    }
#endif

    // Mono has no RSASSA-PSS and no ECDSA
    public static TheoryData<string> Variants => TestPlatform.IsMono
        ? new() { "rsa", "rsa-sha512", "pkcs7" }
        : new() { "rsa", "rsa-pss", "rsa-sha512", "pkcs7", "ec" };

    public static TheoryData<bool> EcOrNot => TestPlatform.IsMono ? new() { false } : new() { false, true };

    [Theory]
    [MemberData(nameof(Variants))]
    public void CreatedSignaturesVerifyWithSignedCms(string variant)
    {
        var options = new PdfSignatureOptions();
        X509Certificate2 certificate = _pki.Rsa;
        ECDsa? key = null;
        switch (variant)
        {
            case "rsa-pss": options.RsaPadding = RSASignaturePadding.Pss; break;
            case "rsa-sha512": options.DigestAlgorithm = HashAlgorithmName.SHA512; break;
            case "pkcs7": options.Format = PdfSignatureFormat.Pkcs7Detached; break;
            case "ec":
                certificate = CreateEcCertificate(out key);
                options.DigestAlgorithm = HashAlgorithmName.SHA384;
                break;
        }
        using (key)
        {
            var signed = PdfSigner.Sign(CreatePdf(), certificate, options);
#if NETFRAMEWORK
            // the CryptoAPI of Windows Server rejects RSASSA-PSS signatures, also those of .NET (CryptoApiOnRsaPssOfDotNet)
            if (variant == "rsa-pss" && CryptoApiOnRsaPssOfDotNet.Value != null)
            {
                Assert.True(Assert.Single(PdfSignatureValidator.Validate(signed)).IsIntegrityValid);
                return;
            }
#endif
            CheckWithSignedCms(signed);
        }
    }

    [Theory]
    [MemberData(nameof(EcOrNot))]
    public void SignaturesCreatedWithSignedCmsAreAccepted(bool ec)
    {
        ECDsa? key = null;
        var certificate = ec ? CreateEcCertificate(out key) : _pki.Rsa;
        using (key)
        {
            var prepared = PdfSigner.PrepareExternalSignature(CreatePdf(), new PdfSignatureOptions(), certificate);
            var cms = new SignedCms(new ContentInfo(prepared.GetSignedData()), detached: true);
            // only the signer certificate: SignedCms of .NET Framework builds the chain to a trusted root for the other options
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate)
            {
                DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"),
                IncludeOption = X509IncludeOption.EndCertOnly,
            };
#if !NETFRAMEWORK
            if (!ec) signer.SignaturePadding = RSASignaturePadding.Pss; // SignedCms of .NET Framework signs with PKCS#1 v1.5 only
#endif
            cms.ComputeSignature(signer, silent: true);
            var signed = PdfSigner.CompleteExternalSignature(prepared, cms.Encode());

            var result = Assert.Single(PdfSignatureValidator.Validate(signed));
            Assert.True(result.IsIntegrityValid, string.Join("; ", result.Errors));
        }
    }

    [Fact]
    public void ChangedSignatureValueIsDetected()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa);
        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        // without unsigned attributes the signature value is the end of the CMS; change its last byte in the hex string
        int end = (int)result.SignatureDictionary!.GetArray(PdfName.ByteRange)!.Select(o => ((PdfNumber)o).LongValue).ElementAt(1) + 1 + result.Cms!.Length * 2;
        signed[end - 1] = signed[end - 1] == (byte)'0' ? (byte)'1' : (byte)'0';

        var tampered = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.False(tampered.IsIntegrityValid);
        Assert.Contains(tampered.Errors, e => e.Contains("signature value", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SignatureOfAnotherDocumentIsDetected()
    {
        // a valid CMS, but over the digest of a different document
        var other = PdfSigner.PrepareExternalSignature(CreatePdf(), new PdfSignatureOptions { SigningTime = DateTimeOffset.UtcNow.AddMinutes(-5) });
        var attributes = CmsUtil.CreateSignedAttributes(other.GetDocumentDigest(), _pki.Rsa);
        var signature = _pki.RsaKey.SignHash(SHA256.HashData(attributes), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var cms = CmsUtil.AssembleSignedData(attributes, signature, _pki.Rsa);

        var prepared = PdfSigner.PrepareExternalSignature(CreatePdf(), new PdfSignatureOptions());
        Assert.NotEqual(other.GetDocumentDigest(), prepared.GetDocumentDigest());
        var result = Assert.Single(PdfSignatureValidator.Validate(PdfSigner.CompleteExternalSignature(prepared, cms)));
        Assert.False(result.IsIntegrityValid);
        Assert.Contains(result.Errors, e => e.Contains("message digest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SignatureByAnotherKeyIsDetected()
    {
        var prepared = PdfSigner.PrepareExternalSignature(CreatePdf(), new PdfSignatureOptions());
        var attributes = CmsUtil.CreateSignedAttributes(prepared.GetDocumentDigest(), _pki.Rsa);
        using var otherKey = TestRsa.Create(2048);
        var signature = otherKey.SignHash(SHA256.HashData(attributes), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var signed = PdfSigner.CompleteExternalSignature(prepared, CmsUtil.AssembleSignedData(attributes, signature, _pki.Rsa));

        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.False(result.IsIntegrityValid);
    }

    [Fact]
    public void DocumentDigestMatchesTheSignedData()
    {
        var prepared = PdfSigner.PrepareExternalSignature(CreatePdf(), new PdfSignatureOptions { DigestAlgorithm = HashAlgorithmName.SHA384 });
        Assert.Equal(SHA384.HashData(prepared.GetSignedData()), prepared.GetDocumentDigest());
    }
}
