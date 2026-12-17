using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Security;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// The inventory of quantum-vulnerable cryptography (<see cref="PdfDocument.CheckQuantumSafety"/>) and the post-quantum
/// signature algorithms in validation results, on every platform. ML-DSA signing and verification: <see cref="MLDsaTests"/>.
/// </summary>
public sealed class QuantumSafetyTests : IDisposable
{
    private readonly TestPki _pki = new();

    public void Dispose() => _pki.Dispose();

    internal static byte[] SimplePdf(string text = "Quantum safety")
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText(text, PdfStandardFont.Helvetica, 12, 72, 700);
        return doc.ToArray();
    }

    [Fact]
    public void ClassicalSignaturesAreReportedAsQuantumVulnerable()
    {
        var signed = PdfSigner.Sign(SimplePdf(), _pki.Rsa);
        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.True(result.IsIntegrityValid);
        Assert.Equal("RSA", result.SignatureAlgorithm);
        Assert.True(result.HasQuantumVulnerableAlgorithm);
        Assert.False(result.IsProtectedByQuantumSafeTimestamp);
        Assert.False(result.HasWeakAlgorithm); // weak today is something else

        using var doc = PdfDocument.Open(signed);
        var finding = Assert.Single(doc.CheckQuantumSafety());
        Assert.Contains("Signature 'Signature1' uses RSA", finding);

        // a document time-stamp with RSA does not protect it, and is reported itself
        var stamped = PdfSigner.AddDocumentTimestamp(signed, new FakeTsa(_pki));
        using var stampedDoc = PdfDocument.Open(stamped);
        var findings = stampedDoc.CheckQuantumSafety();
        Assert.Equal(2, findings.Count);
        Assert.Contains(findings, f => f.StartsWith("Document time-stamp", StringComparison.Ordinal) && f.Contains("uses RSA"));
    }

    [NotOnMonoFact("Mono has no ECDSA")]
    public void AnEcdsaSignatureWithAnRsaTimestampIsReported()
    {
        var signer = new CertificateSigner(_pki.EcPublic.CopyWithPrivateKey(_pki.EcKey));
        var signed = PdfSigner.Sign(SimplePdf(), signer, new PdfSignatureOptions { TimestampClient = new FakeTsa(_pki) });
        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.Equal("ECDSA", result.SignatureAlgorithm);
        Assert.True(result.HasTimestamp);
        Assert.True(result.HasQuantumVulnerableAlgorithm);
        using var doc = PdfDocument.Open(signed);
        Assert.Contains("uses ECDSA", Assert.Single(doc.CheckQuantumSafety()));
    }

    [Fact]
    public void UnsignedAndUnencryptedDocumentsHaveNothingToReport()
    {
        using var doc = PdfDocument.Open(SimplePdf());
        Assert.Empty(doc.CheckQuantumSafety());
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, null)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "AES-128")]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, "RC4")]
    public void PasswordEncryptionIsReportedBelowAes256(PdfEncryptionAlgorithm algorithm, string? expected)
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Secret", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm });
        using var opened = PdfDocument.Open(doc.ToArray(), "user");
        var findings = opened.CheckQuantumSafety();
        if (expected == null) Assert.Empty(findings);
        else Assert.Contains(expected, Assert.Single(findings));
    }

    [Fact]
    public void CertificateEncryptionIsReported()
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Secret", PdfStandardFont.Helvetica, 12, 72, 700);
        var options = new PdfEncryptionOptions();
        options.Recipients.Add(X509CertificateLoader.LoadCertificate(_pki.Rsa.RawData));
        doc.Encrypt(options);
        using var opened = PdfDocument.Open(doc.ToArray(), new PdfOpenOptions { Certificate = _pki.Rsa });
        var finding = Assert.Single(opened.CheckQuantumSafety());
        Assert.Contains("encrypted for certificates with RSA", finding);
        Assert.Contains("harvest now, decrypt later", finding);
    }

    /// <summary>
    /// Documents signed with ML-DSA-65 by .NET and by OpenSSL (Resources/pqc-fixtures.txt): recognized everywhere,
    /// verified with .NET 10 where the platform supports ML-DSA, otherwise reported as not verifiable.
    /// </summary>
    [Theory]
    [InlineData("mldsa65-signed")]
    [InlineData("mldsa65-openssl")]
    public void AnMLDsaSignatureIsRecognizedOnEveryPlatform(string fixture)
    {
        var signed = Fixture(fixture);
        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.Equal("ML-DSA-65", result.SignatureAlgorithm);
        Assert.Equal("SHA-512", result.DigestAlgorithm);
        Assert.Null(result.KeySize);
        Assert.False(result.HasQuantumVulnerableAlgorithm);
        Assert.False(result.HasWeakAlgorithm);
        if (MLDsaTests.Supported)
        {
            Assert.True(result.IsIntegrityValid, string.Join("; ", result.Errors));
            Assert.Empty(result.Errors);
            Assert.Equal(SignatureVerdictReason.ChainNotChecked, result.VerdictReason);
        }
        else
        {
            Assert.False(result.IsIntegrityValid);
            // "can only be verified with the .NET 10 build" or "cannot be verified on this platform"
            Assert.Contains(result.Errors, e => e.Contains("ML-DSA-65 signatures can", StringComparison.Ordinal));
            // not verifiable here is not invalid
            Assert.Equal(SignatureVerdictReason.AlgorithmNotSupported, result.VerdictReason);
        }
        Assert.Equal(SignatureVerdict.Indeterminate, result.Verdict);
        using var doc = PdfDocument.Open(signed);
        Assert.Empty(doc.CheckQuantumSafety());
    }

    /// <summary>
    /// An external signer (e.g. an HSM) signs with ML-DSA on every platform: it gets the DER signed attributes, and the
    /// CMS names ML-DSA-65 and SHA-512 (RFC 9882). The signature value here is a dummy of the right size.
    /// </summary>
    [Fact]
    public void ExternalSignersSignWithMLDsaOnEveryPlatform()
    {
        var certificate = Assert.Single(PdfSignatureValidator.Validate(Fixture("mldsa65-signed"))).SignerCertificate!;
        var signer = new DummyMLDsaSigner(certificate, 3309);
        var options = new PdfSignatureOptions();
        var result = PdfSigner.SignDetailed(SimplePdf(), signer, options);
        Assert.Equal(HashAlgorithmName.SHA256, options.DigestAlgorithm); // the options of the caller stay as they are

        Assert.Equal(0x31, signer.SignedData![0]); // SET OF Attribute
        var cms = new SignedCms();
        cms.Decode(result.Cms);
        Assert.Equal("2.16.840.1.101.3.4.3.18", CmsVerifier.ReadFirstSignerInfo(result.Cms).SignatureAlgorithmOid);
        Assert.Equal(CmsBuilder.DigestOid(HashAlgorithmName.SHA512), cms.SignerInfos[0].DigestAlgorithm.Value);
        Assert.Equal(new byte[3309], cms.SignerInfos[0].GetSignature());

        var validation = Assert.Single(PdfSignatureValidator.Validate(result.Pdf));
        Assert.Equal("ML-DSA-65", validation.SignatureAlgorithm);
        Assert.Equal("SHA-512", validation.DigestAlgorithm);
        Assert.False(validation.IsIntegrityValid); // the dummy is no signature

        // a signature of the wrong size, and a signer that only signs hashes
        Assert.Contains("3309 bytes, not 10", Assert.Throws<PdfException>(() => PdfSigner.Sign(SimplePdf(), new DummyMLDsaSigner(certificate, 10))).Message);
        Assert.Contains("implement SignData", Assert.Throws<NotSupportedException>(() => PdfSigner.Sign(SimplePdf(), new HashOnlySigner(certificate))).Message);
    }

    private sealed class DummyMLDsaSigner(X509Certificate2 certificate, int size) : ExternalSigner
    {
        public byte[]? SignedData { get; private set; }
        public override X509Certificate2 Certificate => certificate;
        public override IReadOnlyList<X509Certificate2> CertificateChain => [];
        public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm) => throw new InvalidOperationException("ML-DSA signs data, not a hash.");
        public override byte[] SignData(byte[] data)
        {
            SignedData = data;
            return new byte[size];
        }
    }

    private sealed class HashOnlySigner(X509Certificate2 certificate) : ExternalSigner
    {
        public override X509Certificate2 Certificate => certificate;
        public override IReadOnlyList<X509Certificate2> CertificateChain => [];
        public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm) => new byte[64];
    }

    internal static byte[] Fixture(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Resources", "pqc-fixtures.txt"))
            .Where(l => !l.StartsWith('#') && l.Contains('\t')).Select(l => l.Split('\t'))
            .Where(p => p[0] == name).Select(p => Convert.FromBase64String(p[1])).Single();
}

/// <summary>Runs a test only where ML-DSA can be used: .NET 10 on Windows with post-quantum CNG or Linux with OpenSSL 3.5.</summary>
public sealed class MLDsaFactAttribute : FactAttribute
{
    public MLDsaFactAttribute()
    {
        if (!MLDsaTests.Supported) Skip = "ML-DSA is not supported on this platform.";
    }
}

/// <summary>ML-DSA signatures, time-stamps and certificate chains (RFC 9881, RFC 9882).</summary>
public sealed partial class MLDsaTests
{
#if NET10_0_OR_GREATER
    public static bool Supported => MLDsa.IsSupported;
#else
    public static bool Supported => false;
#endif
}

#if NET10_0_OR_GREATER
#pragma warning disable SYSLIB5006 // ML-DSA certificates and CMS signers are experimental in .NET 10
#pragma warning disable MIPDF001 // signing with ML-DSA is experimental in miPDFlib

/// <summary>A root CA, a signer and a time-stamping authority, all with ML-DSA keys.</summary>
internal sealed class MLDsaPki : IDisposable
{
    public MLDsaPki()
    {
        var now = DateTimeOffset.UtcNow;
        RootKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);
        var rootRequest = new CertificateRequest("CN=Test ML-DSA Root CA", RootKey);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        Root = rootRequest.CreateSelfSigned(now.AddDays(-2), now.AddYears(2));

        SignerKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        var signerRequest = new CertificateRequest("CN=Quinn Quantum, O=Test", SignerKey);
        signerRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        Signer = signerRequest.Create(Root.SubjectName, X509SignatureGenerator.CreateForMLDsa(RootKey), now.AddDays(-1), now.AddYears(1),
            TestPki.NewSerialNumber());

        TsaKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        var tsaRequest = new CertificateRequest("CN=Test ML-DSA TSA", TsaKey);
        tsaRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.8") }, true));
        Tsa = tsaRequest.Create(Root.SubjectName, X509SignatureGenerator.CreateForMLDsa(RootKey), now.AddDays(-1), now.AddYears(1),
            TestPki.NewSerialNumber());
    }

    public MLDsa RootKey { get; }
    public X509Certificate2 Root { get; }
    public MLDsa SignerKey { get; }
    public X509Certificate2 Signer { get; }
    public MLDsa TsaKey { get; }
    public X509Certificate2 Tsa { get; }

    public void Dispose()
    {
        RootKey.Dispose();
        SignerKey.Dispose();
        TsaKey.Dispose();
    }
}

/// <summary>A time-stamping authority that signs its tokens with ML-DSA.</summary>
internal sealed class MLDsaTsa(X509Certificate2 certificate, MLDsa key) : ITimestampClient
{
    public byte[] GetTimestampToken(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        var info = new Rfc3161TimestampTokenInfo(new Oid("1.2.3.4.5"), new Oid(CmsBuilder.DigestOid(hashAlgorithm)), hash,
            TestPki.NewSerialNumber(), DateTimeOffset.UtcNow);
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()), detached: false);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate, key)
        {
            IncludeOption = X509IncludeOption.EndCertOnly,
            DigestAlgorithm = new Oid(CmsBuilder.DigestOid(HashAlgorithmName.SHA512)),
        };
        signer.SignedAttributes.Add(new AsnEncodedData(CmsBuilder.OidSigningCertificateV2, CmsBuilder.SigningCertificateV2(certificate)));
        cms.ComputeSignature(signer, silent: true);
        return cms.Encode();
    }
}

public sealed partial class MLDsaTests : IDisposable
{
    private readonly MLDsaPki _pki = Supported ? new() : null!;
    private readonly TestPki _classic = new();

    public void Dispose()
    {
        _pki?.Dispose();
        _classic.Dispose();
    }

    /// <summary>
    /// Signs with ML-DSA as an external signing service would: a detached CMS with SHA-512 and the signing certificate
    /// (RFC 9882), made with <see cref="SignedCms"/>, embedded with the deferred signing API.
    /// </summary>
    internal static byte[] SignWithMLDsa(byte[] pdf, X509Certificate2 certificate, MLDsa key, ITimestampClient? tsa = null,
        Func<byte[], byte[]>? tamper = null)
    {
        var prepared = PdfSigner.PrepareExternalSignature(pdf, new PdfSignatureOptions { Reason = "Post-quantum test" }, certificate, 32768);
        var cms = new SignedCms(new ContentInfo(prepared.GetSignedData()), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate, key)
        {
            IncludeOption = X509IncludeOption.EndCertOnly,
            DigestAlgorithm = new Oid(CmsBuilder.DigestOid(HashAlgorithmName.SHA512)),
        };
        signer.SignedAttributes.Add(new AsnEncodedData(CmsBuilder.OidSigningCertificateV2, CmsBuilder.SigningCertificateV2(certificate)));
        cms.ComputeSignature(signer, silent: true);
        var encoded = cms.Encode();
        if (tamper != null) encoded = tamper(encoded);
        if (tsa != null) encoded = CmsUtil.AddSignatureTimestamp(encoded, tsa, HashAlgorithmName.SHA512);
        return PdfSigner.CompleteExternalSignature(prepared, encoded);
    }

    private SignatureValidationOptions Trusting(params X509Certificate2[] roots)
    {
        var options = new SignatureValidationOptions { CheckCertificateChain = true };
        foreach (var root in roots) options.TrustedRoots.Add(root);
        return options;
    }

    [MLDsaFact]
    public void AnMLDsaSignatureIsVerifiedWithItsChain()
    {
        var signed = SignWithMLDsa(QuantumSafetyTests.SimplePdf(), _pki.Signer, _pki.SignerKey);
        var result = Assert.Single(PdfSignatureValidator.Validate(signed, Trusting(_pki.Root)));
        Assert.True(result.IsIntegrityValid, string.Join("; ", result.Errors));
        Assert.Equal("ML-DSA-65", result.SignatureAlgorithm);
        Assert.Equal("SHA-512", result.DigestAlgorithm);
        Assert.Null(result.KeySize);
        Assert.False(result.HasWeakAlgorithm);
        Assert.False(result.HasQuantumVulnerableAlgorithm);
        Assert.True(result.IsCertificateTrusted, string.Join("; ", result.Errors));
        Assert.Empty(result.Errors);
        using var doc = PdfDocument.Open(signed);
        Assert.Empty(doc.CheckQuantumSafety());
    }

    [MLDsaFact]
    public void AChangedMLDsaSignatureIsInvalid()
    {
        var signed = SignWithMLDsa(QuantumSafetyTests.SimplePdf(), _pki.Signer, _pki.SignerKey, tamper: cms =>
        {
            // flip a bit in the middle of the signature value
            var decoded = new SignedCms();
            decoded.Decode(cms);
            var value = decoded.SignerInfos[0].GetSignature();
            int at = cms.AsSpan().IndexOf(value) + value.Length / 2;
            var copy = (byte[])cms.Clone();
            copy[at] ^= 0x01;
            return copy;
        });
        var result = Assert.Single(PdfSignatureValidator.Validate(signed));
        Assert.False(result.IsIntegrityValid);
        Assert.Contains(result.Errors, e => e.Contains("The signature value is invalid.", StringComparison.Ordinal));
    }

    [MLDsaFact]
    public void MLDsaTimestampsAreVerifiedAndProtectClassicalSignatures()
    {
        var tsa = new MLDsaTsa(_pki.Tsa, _pki.TsaKey);
        var options = Trusting(_classic.Ca, _pki.Root);

        // an RSA signature with an ML-DSA signature time-stamp: the signature itself stays quantum-vulnerable
        var signed = PdfSigner.Sign(QuantumSafetyTests.SimplePdf(), _classic.Rsa, new PdfSignatureOptions { TimestampClient = tsa });
        var signature = Assert.Single(PdfSignatureValidator.Validate(signed, options));
        Assert.True(signature.IsIntegrityValid, string.Join("; ", signature.Errors));
        Assert.True(signature.HasTimestamp);
        Assert.True(signature.IsTimestampTrusted);
        Assert.True(signature.HasQuantumVulnerableAlgorithm);
        Assert.False(signature.IsProtectedByQuantumSafeTimestamp);
        using (var doc = PdfDocument.Open(signed)) Assert.Single(doc.CheckQuantumSafety(options));

        // an ML-DSA document time-stamp protects it
        var stamped = PdfSigner.AddDocumentTimestamp(signed, tsa);
        var results = PdfSignatureValidator.Validate(stamped, options);
        var timestamp = Assert.Single(results, r => r.IsDocumentTimestamp);
        Assert.True(timestamp.IsIntegrityValid, string.Join("; ", timestamp.Errors));
        Assert.Equal("ML-DSA-65", timestamp.SignatureAlgorithm);
        Assert.True(timestamp.IsCertificateTrusted);
        Assert.False(timestamp.HasQuantumVulnerableAlgorithm);
        Assert.True(Assert.Single(results, r => !r.IsDocumentTimestamp).IsProtectedByQuantumSafeTimestamp);
        using (var doc = PdfDocument.Open(stamped)) Assert.Empty(doc.CheckQuantumSafety(options));

        // with the chain check, only a trusted authority protects
        var untrusted = Trusting(_classic.Ca);
        Assert.False(Assert.Single(PdfSignatureValidator.Validate(stamped, untrusted), r => !r.IsDocumentTimestamp).IsProtectedByQuantumSafeTimestamp);
    }

    [MLDsaFact]
    public void CertificatesAndRevocationDataSignedWithMLDsaAreVerified()
    {
        Assert.True(CertificateSignature.Verify(_pki.Signer, _pki.Root));
        Assert.True(CertificateSignature.Verify(_pki.Root, _pki.Root));
        // the key of another parameter set or another kind does not verify it
        Assert.False(CertificateSignature.Verify(_pki.Signer, _pki.Tsa));
        Assert.False(CertificateSignature.Verify(_pki.Signer, _classic.Ca));

        // a CRL of the root has the same structure as OCSP responses: tbs, algorithm, signature
        var builder = new CertificateRevocationListBuilder();
        builder.AddEntry(_pki.Tsa, DateTimeOffset.UtcNow.AddHours(-1), X509RevocationReason.KeyCompromise);
        var crl = builder.Build(_pki.Root.SubjectName, X509SignatureGenerator.CreateForMLDsa(_pki.RootKey), 1, DateTimeOffset.UtcNow.AddDays(7),
            HashAlgorithmName.SHA512, X509AuthorityKeyIdentifierExtension.CreateFromCertificate(_pki.Root, false, true));
        Assert.True(CertificateSignature.VerifySigned(crl, _pki.Root));
        Assert.False(CertificateSignature.VerifySigned(crl, _pki.Tsa));
        Assert.NotNull(EmbeddedRevocation.ParseCrl(crl));
    }

    [MLDsaFact]
    public void MiPdfSignsWithMLDsa()
    {
        var options = new PdfSignatureOptions { Reason = "Post-quantum" }; // SHA-256 by default: ML-DSA uses SHA-512
        var result = PdfSigner.SignDetailed(QuantumSafetyTests.SimplePdf(), new CertificateSigner(_pki.Signer, _pki.SignerKey, [_pki.Root]), options);
        Assert.Equal(PadesLevel.BB, result.Level);
        Assert.Equal(HashAlgorithmName.SHA256, options.DigestAlgorithm);

        var validation = Assert.Single(PdfSignatureValidator.Validate(result.Pdf, Trusting(_pki.Root)));
        Assert.True(validation.IsIntegrityValid, string.Join("; ", validation.Errors));
        Assert.True(validation.IsCertificateTrusted, string.Join("; ", validation.Errors));
        Assert.Equal("ML-DSA-65", validation.SignatureAlgorithm);
        Assert.Equal("SHA-512", validation.DigestAlgorithm);
        Assert.False(validation.HasQuantumVulnerableAlgorithm);
        Assert.Empty(validation.Errors);

        // .NET verifies the CMS too; the algorithm identifier has no parameters (RFC 9881)
        var cms = new SignedCms(new ContentInfo(SignedBytes(result.Pdf)), detached: true);
        cms.Decode(result.Cms);
        cms.CheckSignature(verifySignatureOnly: true);
        Assert.True(result.Cms.AsSpan().IndexOf(new byte[] { 0x30, 0x0B, 0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x03, 0x12 }) > 0);
        Assert.Equal(2, cms.Certificates.Count); // signer and the given chain
    }

    /// <summary>The bytes a signature covers: the document without the /Contents value.</summary>
    private static byte[] SignedBytes(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var range = doc.GetForm()!.Fields.OfType<MiPdf.Forms.PdfSignatureField>().Single().SignatureDictionary!.GetArray(MiPdf.Objects.PdfName.ByteRange)!
            .Select(o => (int)((MiPdf.Objects.PdfNumber)o.Resolve()).LongValue).ToArray();
        return [.. pdf.AsSpan(range[0], range[1]), .. pdf.AsSpan(range[2], range[3])];
    }

    /// <summary>A signing service that returns the raw ML-DSA signature over the signed attributes.</summary>
    [MLDsaFact]
    public void DeferredSigningWithARawMLDsaSignature()
    {
        var options = new PdfSignatureOptions { DigestAlgorithm = HashAlgorithmName.SHA512 };
        var prepared = PdfSigner.PrepareExternalSignature(QuantumSafetyTests.SimplePdf(), options, _pki.Signer, containerSize: 32768);
        var attributes = CmsUtil.CreateSignedAttributes(prepared.GetDocumentDigest(), _pki.Signer);
        var cms = CmsUtil.AssembleSignedData(attributes, _pki.SignerKey.SignData(attributes), _pki.Signer, [_pki.Root]);
        var signed = PdfSigner.CompleteExternalSignature(prepared, cms);
        var validation = Assert.Single(PdfSignatureValidator.Validate(signed, Trusting(_pki.Root)));
        Assert.True(validation.IsIntegrityValid, string.Join("; ", validation.Errors));
        Assert.True(validation.IsCertificateTrusted, string.Join("; ", validation.Errors));
        Assert.Equal("SHA-512", validation.DigestAlgorithm);
    }

    [MLDsaFact]
    public void EveryMLDsaParameterSetSigns()
    {
        foreach (var algorithm in new[] { MLDsaAlgorithm.MLDsa44, MLDsaAlgorithm.MLDsa65, MLDsaAlgorithm.MLDsa87 })
        {
            using var key = MLDsa.GenerateKey(algorithm);
            var request = new CertificateRequest("CN=" + algorithm.Name, key);
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.Create(_pki.Root.SubjectName, X509SignatureGenerator.CreateForMLDsa(_pki.RootKey), now.AddDays(-1),
                now.AddYears(1), TestPki.NewSerialNumber());
            var signed = PdfSigner.Sign(QuantumSafetyTests.SimplePdf(), new CertificateSigner(certificate, key));
            var validation = Assert.Single(PdfSignatureValidator.Validate(signed, Trusting(_pki.Root)));
            Assert.True(validation.IsIntegrityValid, algorithm.Name + ": " + string.Join("; ", validation.Errors));
            Assert.True(validation.IsCertificateTrusted, algorithm.Name + ": " + string.Join("; ", validation.Errors));
            Assert.Equal(algorithm.Name, validation.SignatureAlgorithm);
        }
    }

    [MLDsaFact]
    public void FilesAreSignedWithMLDsa()
    {
        var input = Path.GetTempFileName();
        var output = input + ".signed.pdf";
        try
        {
            File.WriteAllBytes(input, QuantumSafetyTests.SimplePdf());
            PdfSigner.SignFile(input, output, new CertificateSigner(_pki.Signer, _pki.SignerKey));
            var validation = Assert.Single(PdfSignatureValidator.Validate(File.ReadAllBytes(output)));
            Assert.True(validation.IsIntegrityValid, string.Join("; ", validation.Errors));
            Assert.Equal("SHA-512", validation.DigestAlgorithm);
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
        }
    }

    /// <summary>PAdES B-LTA with post-quantum algorithms only: signature, time-stamps, certificates and CRL.</summary>
    [MLDsaFact]
    public void ADocumentSignedAndArchivedWithMLDsaIsQuantumSafe()
    {
        var tsa = new MLDsaTsa(_pki.Tsa, _pki.TsaKey);
        var signed = PdfSigner.SignDetailed(QuantumSafetyTests.SimplePdf(), new CertificateSigner(_pki.Signer, _pki.SignerKey),
            new PdfSignatureOptions { TimestampClient = tsa });
        Assert.Equal(PadesLevel.BT, signed.Level);

        var lta = PdfLtv.MakeLta(signed.Pdf, tsa, new LtvOptions { RevocationSource = new MLDsaRevocationSource(_pki) });
        Assert.Equal(PadesLevel.BLTA, lta.Level);
        Assert.True(lta.IsComplete, string.Join("; ", lta.Warnings));

        var results = PdfSignatureValidator.Validate(lta.Pdf, Trusting(_pki.Root));
        Assert.Equal(2, results.Count);
        Assert.All(results, r =>
        {
            Assert.True(r.IsIntegrityValid, string.Join("; ", r.Errors));
            Assert.True(r.IsCertificateTrusted, string.Join("; ", r.Errors));
            Assert.StartsWith("ML-DSA-", r.SignatureAlgorithm, StringComparison.Ordinal);
            Assert.False(r.HasQuantumVulnerableAlgorithm);
        });
        var signature = results.Single(r => !r.IsDocumentTimestamp);
        Assert.Equal(PadesLevel.BLTA, signature.Level);
        Assert.True(signature.IsTimestampTrusted);
        using var doc = PdfDocument.Open(lta.Pdf);
        Assert.Empty(doc.CheckQuantumSafety(Trusting(_pki.Root)));
    }

    /// <summary>The root as issuer of every certificate and an empty CRL of the root, signed with ML-DSA-87.</summary>
    private sealed class MLDsaRevocationSource(MLDsaPki pki) : IRevocationSource
    {
        public IReadOnlyList<X509Certificate2> GetIssuers(X509Certificate2 certificate) =>
            certificate.Thumbprint == pki.Root.Thumbprint ? [] : [pki.Root];

        public byte[]? GetOcspResponse(X509Certificate2 certificate, X509Certificate2 issuer) => null;

        public IReadOnlyList<byte[]> GetCrls(X509Certificate2 certificate) =>
        [
            new CertificateRevocationListBuilder().Build(pki.Root.SubjectName, X509SignatureGenerator.CreateForMLDsa(pki.RootKey), 1,
                DateTimeOffset.UtcNow.AddDays(7), HashAlgorithmName.SHA512, X509AuthorityKeyIdentifierExtension.CreateFromCertificate(pki.Root, false, true)),
        ];
    }

    [MLDsaFact]
    public void TheMLDsaKeyMustBeTheOneOfTheCertificate()
    {
        Assert.Throws<ArgumentException>(() => new CertificateSigner(_pki.Signer, _pki.TsaKey));  // same parameter set, other key
        Assert.Throws<ArgumentException>(() => new CertificateSigner(_pki.Signer, _pki.RootKey)); // other parameter set
        Assert.Throws<ArgumentException>(() => new CertificateSigner(_classic.Rsa, _pki.SignerKey));

        // a certificate with its ML-DSA key needs the key as MLDsa object
        using var withKey = _pki.Signer.CopyWithPrivateKey(_pki.SignerKey);
        var error = Assert.Throws<PdfException>(() => PdfSigner.Sign(QuantumSafetyTests.SimplePdf(), withKey));
        Assert.Contains("Pass the ML-DSA private key", error.Message);
    }
}
#endif
