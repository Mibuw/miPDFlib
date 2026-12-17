using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Fonts;
using MiPdf.Objects;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// Content time-stamps (signed attribute content-time-stamp, ETSI EN 319 122-1): taken before signing, they prove that
/// the signature is younger than their time, so a signature made after its certificate was revoked or had expired
/// fails (ETSI EN 319 102-1, 5.2.6.4).
/// </summary>
public class ContentTimestampTests : IClassFixture<TestPki>
{
    private const string OidContentTimestamp = "1.2.840.113549.1.9.16.2.20";

    private readonly TestPki _pki;

    public ContentTimestampTests(TestPki pki) => _pki = pki;

    private static byte[] CreatePdf()
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Contract", PdfStandardFont.Helvetica, 12, 72, 700);
        return doc.ToArray();
    }

    /// <summary>Checks the chain up to the test CA.</summary>
    private SignatureValidationOptions Trusting(X509RevocationMode mode = X509RevocationMode.NoCheck, IRevocationSource? source = null)
    {
        var options = new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = mode, RevocationSource = source };
        options.TrustedRoots.Add(_pki.Ca);
        return options;
    }

    private SignedRevocationSource Good => new(_pki) { OcspRevokedAt = DateTimeOffset.MaxValue };

    private SignedRevocationSource RevokedAnHourAgo => new(_pki) { OcspRevokedAt = DateTimeOffset.UtcNow.AddHours(-1) };

    /// <summary>
    /// Signed with a content time-stamp (unless <paramref name="content"/> is a <see cref="NoTsa"/>) and a signature
    /// time-stamp, then the validation data of <paramref name="source"/> are added (B-LT).
    /// </summary>
    private byte[] Sign(X509Certificate2? certificate = null, IRevocationSource? source = null, ITimestampClient? content = null,
        ITimestampClient? signature = null)
    {
        var options = new PdfSignatureOptions
        {
            ContentTimestampClient = content is NoTsa ? null : content ?? new FakeTsa(_pki),
            TimestampClient = signature ?? new FakeTsa(_pki),
        };
        var signed = PdfSigner.Sign(CreatePdf(), certificate ?? _pki.Rsa, options);
        return PdfLtv.AddValidationData(signed, new LtvOptions { RevocationSource = source ?? Good }).Pdf;
    }

    /// <summary>Stands for "no content time-stamp".</summary>
    private sealed class NoTsa : ITimestampClient
    {
        public byte[] GetTimestampToken(byte[] hash, HashAlgorithmName hashAlgorithm) => throw new NotSupportedException();
    }

    private static SignatureValidationResult Signature(byte[] pdf, SignatureValidationOptions? options = null) =>
        PdfSignatureValidator.Validate(pdf, options).Single(r => !r.IsDocumentTimestamp);

    private static void AssertVerdict(SignatureVerdict verdict, SignatureVerdictReason reason, SignatureValidationResult result) =>
        Assert.True(result.Verdict == verdict && result.VerdictReason == reason, $"expected {verdict} ({reason}): {result}");

    /// <summary>A certificate of the test CA with the given validity.</summary>
    private X509Certificate2 Certificate(string name, DateTimeOffset from, DateTimeOffset to)
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.Create(_pki.Ca, from, to, TestPki.NewSerialNumber());
        return certificate.CopyWithPrivateKey(key);
    }

    [Fact]
    public void TheContentTimeStampIsVerifiedAndItsAuthorityChecked()
    {
        var tsa = new FakeTsa(_pki);
        var signed = Sign(content: tsa);
        var result = Signature(signed, Trusting());
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, result);
        Assert.True(result.IsIntegrityValid, string.Join("; ", result.Errors));
        Assert.Equal(1, tsa.Calls);
        Assert.NotNull(result.GetSignedAttribute(OidContentTimestamp));
        Assert.NotNull(result.ContentTimestampTime);
        Assert.True(result.ContentTimestampTime <= result.TimestampTime);
        Assert.True(result.IsContentTimestampTrusted);
        Assert.Equal(PadesLevel.BLT, result.Level);

        // the validation data cover the authority of the content time-stamp too
        using var doc = PdfDocument.Open(signed);
        var certificates = doc.Catalog.GetDictionary(PdfName.Get("DSS"))!.GetArray(PdfName.Get("Certs"))!
            .Select(o => ((PdfStream)o.Resolve()).GetBytes()).ToList();
        Assert.Contains(certificates, c => c.AsSpan().SequenceEqual(tsa.Certificate.RawData));

        // without the chain check it is verified, but its authority is not known to be trusted
        var unchecked_ = Signature(signed);
        Assert.Equal(result.ContentTimestampTime, unchecked_.ContentTimestampTime);
        Assert.Null(unchecked_.IsContentTimestampTrusted);
    }

    [Fact]
    public void ASignatureMadeAfterItsCertificateWasRevokedFails()
    {
        var signed = Sign(source: RevokedAnHourAgo);
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.CertificateRevoked, Signature(signed, Trusting()));
        // without the chain check the authority of the content time-stamp is not known to be trusted
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked, Signature(signed));
        // without a content time-stamp nothing proves that the signature is younger than the revocation
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked,
            Signature(Sign(source: RevokedAnHourAgo, content: new NoTsa()), Trusting()));

        // revoked after the time-stamps: the signature is older
        var later = DateTimeOffset.UtcNow.AddHours(1);
        var revokedLater = new SignedRevocationSource(_pki) { OcspRevokedAt = later, IssuedAt = later.AddHours(1) };
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(Sign(source: revokedLater), Trusting()));
    }

    [Fact]
    public void OnlineARevocationBeforeTheContentTimeStampFailsTheSignature()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { ContentTimestampClient = new FakeTsa(_pki) });
        // the CRL lists the signer certificate only: the time-stamping authority stays trusted
        var crl = new SignedRevocationSource(_pki) { Crl = true, CrlRevokedAt = DateTimeOffset.UtcNow.AddHours(-1) };
        var result = Signature(signed, Trusting(X509RevocationMode.Online, crl));
        Assert.True(result.IsContentTimestampTrusted, string.Join("; ", result.Errors));
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.CertificateRevoked, result);
    }

    [Fact]
    public void AContentTimeStampOfAnUntrustedAuthorityProvesNothing()
    {
        using var other = new TestPki();
        var result = Signature(Sign(source: RevokedAnHourAgo, content: new FakeTsa(other)), Trusting());
        Assert.NotNull(result.ContentTimestampTime);
        Assert.False(result.IsContentTimestampTrusted);
        Assert.Contains("The content time-stamp is not from a trusted time-stamping authority, so it does not prove when the content existed.", result.Errors);
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked, result);
    }

    [Fact]
    public void ASignatureMadeAfterItsCertificateHadExpiredFails()
    {
        var now = DateTimeOffset.UtcNow;
        using var expired = Certificate("Expired Signer", now.AddDays(-1), now.AddHours(-1));
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.CertificateExpired, Signature(Sign(expired), Trusting()));

        // a content time-stamp from before the expiry does not prove when the signature was made ...
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateExpired,
            Signature(Sign(expired, content: new FakeTsa(_pki) { Time = now.AddHours(-3) }), Trusting()));
        // ... a signature time-stamp from before it does
        var before = Sign(expired, content: new FakeTsa(_pki) { Time = now.AddHours(-3) }, signature: new FakeTsa(_pki) { Time = now.AddHours(-2) });
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(before, Trusting()));
    }

    [Fact]
    public void AContentTimeStampLaterThanTheSignatureTimeStampIsIndeterminate()
    {
        var signed = Sign(signature: new FakeTsa(_pki) { Time = DateTimeOffset.UtcNow.AddHours(-2) });
        var result = Signature(signed, Trusting());
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.TimestampOrderFailure, result);
        Assert.Contains(result.Errors, e => e.StartsWith("The content time-stamp (", StringComparison.Ordinal));
    }

    [Fact]
    public void AnInvalidContentTimeStampIsNotUsedButDoesNotFailTheSignature()
    {
        // a token of another content, added as a signed attribute
        var token = new FakeTsa(_pki).GetTimestampToken(SHA256.HashData("another document"u8), HashAlgorithmName.SHA256);
        var options = new PdfSignatureOptions { TimestampClient = new FakeTsa(_pki) };
        options.AdditionalSignedAttributes.Add(new AsnEncodedData(OidContentTimestamp, token));
        var signed = PdfLtv.AddValidationData(PdfSigner.Sign(CreatePdf(), _pki.Rsa, options), new LtvOptions { RevocationSource = Good }).Pdf;

        var result = Signature(signed, Trusting());
        Assert.Null(result.ContentTimestampTime);
        Assert.Contains("The content time-stamp does not match the signed content.", result.Errors);
        Assert.False(result.IsIntegrityValid);
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, result);
    }

    [Fact]
    public void TwoStepSigningAddsTheContentTimeStampAsASignedAttribute()
    {
        var prepared = PdfSigner.PrepareExternalSignature(CreatePdf(), new PdfSignatureOptions(), _pki.Rsa, 32768);
        var digest = prepared.GetDocumentDigest();
        var attributes = CmsUtil.CreateSignedAttributes(digest, _pki.Rsa,
            additionalAttributes: new[] { CmsUtil.CreateContentTimestamp(digest, new FakeTsa(_pki), prepared.DigestAlgorithm) });
        var signature = _pki.RsaKey.SignHash(SHA256.HashData(attributes), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var signed = PdfSigner.CompleteExternalSignature(prepared, CmsUtil.AssembleSignedData(attributes, signature, _pki.Rsa, new[] { _pki.Ca }));

        var result = Signature(signed, Trusting(X509RevocationMode.Online, Good));
        Assert.True(result.IsIntegrityValid, string.Join("; ", result.Errors));
        Assert.True(result.IsContentTimestampTrusted);
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, result);

        // a token that does not time-stamp the digest is refused before anything is signed
        Assert.Throws<PdfException>(() => CmsUtil.CreateContentTimestamp(digest, new FakeTsa(_pki) { WrongImprint = true }, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void AFailingAuthorityStopsSigningUnlessTheTimeStampIsOptional()
    {
        var options = new PdfSignatureOptions { ContentTimestampClient = new FailingTsa() };
        Assert.Throws<HttpRequestException>(() => PdfSigner.Sign(CreatePdf(), _pki.Rsa, options));

        options.TimestampOptional = true;
        var result = PdfSigner.SignDetailed(CreatePdf(), new CertificateSigner(_pki.Rsa), options);
        Assert.Contains(result.Warnings, w => w.StartsWith("Content time-stamp failed, signed without content time-stamp: TSA down", StringComparison.Ordinal));
        var validation = Signature(result.Pdf);
        Assert.True(validation.IsIntegrityValid);
        Assert.Null(validation.ContentTimestampTime);
    }
}
