using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// The overall verdict of a signature (ETSI EN 319 102-1: TOTAL-PASSED, TOTAL-FAILED, INDETERMINATE) and its reason.
/// </summary>
public class SignatureVerdictTests : IClassFixture<TestPki>
{
    private readonly TestPki _pki;

    public SignatureVerdictTests(TestPki pki) => _pki = pki;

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

    /// <summary>B-LT: signed with a time-stamp, then the validation data of <paramref name="source"/> are added.</summary>
    private byte[] SignLongTerm(X509Certificate2? certificate = null, IRevocationSource? source = null, PdfSignatureOptions? options = null)
    {
        options ??= new PdfSignatureOptions();
        options.TimestampClient ??= new FakeTsa(_pki);
        var signed = PdfSigner.Sign(CreatePdf(), certificate ?? _pki.Rsa, options);
        return PdfLtv.AddValidationData(signed, new LtvOptions { RevocationSource = source ?? Good }).Pdf;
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
    public void ASignatureWithATrustedChainAndCurrentRevocationDataPasses()
    {
        var result = Signature(SignLongTerm(), Trusting());
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, result);
        Assert.StartsWith(result.FieldName + ": PASSED, signer=", result.ToString());
    }

    [Fact]
    public void WithoutTheChainCheckTheSignatureIsIndeterminate()
    {
        var result = Signature(SignLongTerm());
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.ChainNotChecked, result);
        Assert.True(result.IsIntegrityValid);   // intact, but whoever made the certificate is unknown
        Assert.StartsWith(result.FieldName + ": INDETERMINATE (ChainNotChecked), signer=", result.ToString());
    }

    [Fact]
    public void AChainToAnotherRootIsNotTrusted()
    {
        using var otherKey = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Other Root", otherKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var other = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
        var options = new SignatureValidationOptions { CheckCertificateChain = true, TrustedRoots = { other } };
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateNotTrusted, Signature(SignLongTerm(), options));
    }

    [Fact]
    public void WithoutRevocationDataTheRevocationStatusMustBeCheckedOnline()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { TimestampClient = new FakeTsa(_pki) });
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.RevocationUnknown, Signature(signed, Trusting()));
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(signed, Trusting(X509RevocationMode.Online, Good)));
        // no responder answers
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.RevocationUnknown,
            Signature(signed, Trusting(X509RevocationMode.Online, new SignedRevocationSource(_pki))));
    }

    [Fact]
    public void OnlineTheStoredValidationDataCountWhereNoResponderAnswers()
    {
        var silent = new SignedRevocationSource(_pki);   // answers no request
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(SignLongTerm(), Trusting(X509RevocationMode.Online, silent)));

        // stored data that show a revocation before the signature was made
        var revoked = new SignedRevocationSource(_pki) { OcspRevokedAt = DateTimeOffset.UtcNow.AddHours(-1) };
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked,
            Signature(SignLongTerm(source: revoked), Trusting(X509RevocationMode.Online, silent)));

        // stored data that do not cover the time of the signature are not enough
        var stale = new SignedRevocationSource(_pki) { OcspRevokedAt = DateTimeOffset.MaxValue, IssuedAt = DateTimeOffset.UtcNow.AddHours(-1) };
        var result = Signature(SignLongTerm(source: stale), Trusting(X509RevocationMode.Online, silent));
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.RevocationUnknown, result);
        Assert.Contains(result.Errors, e => e.Contains("the stored ones are not current at the time of validation", StringComparison.Ordinal));

        // a responder that answers decides: the revocation it reports counts, whatever the stored data say
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked,
            Signature(SignLongTerm(), Trusting(X509RevocationMode.Online, revoked)));
    }

    [Fact]
    public void RevocationDataMustCoverTheTimeOfTheSignature()
    {
        var before = DateTimeOffset.UtcNow.AddHours(-1);
        // issued before the time-stamp: it does not say whether the certificate was revoked in between ...
        var stale = new SignedRevocationSource(_pki) { OcspRevokedAt = DateTimeOffset.MaxValue, IssuedAt = before };
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.RevocationUnknown, Signature(SignLongTerm(source: stale), Trusting()));
        // ... unless it is valid until after it (nextUpdate, ETSI EN 319 102-1, 5.2.5)
        var current = new SignedRevocationSource(_pki) { OcspRevokedAt = DateTimeOffset.MaxValue, IssuedAt = before, NextUpdate = before.AddDays(1) };
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(SignLongTerm(source: current), Trusting()));
    }

    [Fact]
    public void ARevokedCertificateIsIndeterminateWithoutProofThatTheSignatureIsOlder()
    {
        var revoked = new SignedRevocationSource(_pki) { OcspRevokedAt = DateTimeOffset.UtcNow.AddHours(-1) };
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked, Signature(SignLongTerm(source: revoked), Trusting()));
        // the revocation data of the document say so even without the chain check
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked, Signature(SignLongTerm(source: revoked)));
        // online
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa);
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateRevoked, Signature(signed, Trusting(X509RevocationMode.Online, revoked)));

        // revoked after the trusted time-stamp: the signature is older
        var later = DateTimeOffset.UtcNow.AddHours(1);
        var revokedLater = new SignedRevocationSource(_pki) { OcspRevokedAt = later, IssuedAt = later.AddHours(1) };
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(SignLongTerm(source: revokedLater), Trusting()));
    }

    [Fact]
    public void AnExpiredCertificatePassesOnlyWithATrustedTimeStampFromBeforeItsExpiry()
    {
        var now = DateTimeOffset.UtcNow;
        using var expired = Certificate("Expired Signer", now.AddDays(-1), now.AddHours(-1));
        var stamped = SignLongTerm(expired, options: new PdfSignatureOptions { TimestampClient = new FakeTsa(_pki) { Time = now.AddHours(-2) } });
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, Signature(stamped, Trusting()));

        var unstamped = PdfSigner.Sign(CreatePdf(), expired);
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.CertificateExpired, Signature(unstamped, Trusting(X509RevocationMode.Online, Good)));
    }

    [Fact]
    public void ASignatureMadeBeforeItsCertificateWasValidFails()
    {
        var now = DateTimeOffset.UtcNow;
        using var future = Certificate("Future Signer", now.AddDays(1), now.AddDays(30));
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.CertificateNotYetValid, Signature(SignLongTerm(future), Trusting()));
    }

    [Fact]
    public void ChangedSignedBytesFail()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa);
        int index = Encoding.Latin1.GetString(signed).IndexOf("/Producer", StringComparison.Ordinal);
        signed[index + 2] = (byte)'X';
        var result = Signature(signed, Trusting(X509RevocationMode.Online, Good));
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.IntegrityFailure, result);
        Assert.False(result.IsIntegrityValid);
    }

    [Fact]
    public void AnUnreadableSignatureFails()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa);
        // the signature value is the hex string excluded by the byte range: [0 start ...]
        var byteRange = System.Text.RegularExpressions.Regex.Match(Encoding.Latin1.GetString(signed), @"/ByteRange\s*\[\s*0\s+(\d+)");
        int start = int.Parse(byteRange.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1;
        Assert.Equal((byte)'<', signed[start - 1]);
        signed[start] = (byte)'F';   // the DER encoding no longer starts with a SEQUENCE
        signed[start + 1] = (byte)'F';
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.FormatFailure, Signature(signed));
    }

    /// <summary>
    /// A signed attribute whose value is not of its type - the message digest as an INTEGER instead of an OCTET STRING -
    /// is a format failure as well, reported with the rest of the result (the signer certificate).
    /// </summary>
    [Fact]
    public void AMessageDigestOfAnotherTypeFails()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa);
        // in the hex string of /Contents: the attribute type 1.2.840.113549.1.9.4 and a SET with the SHA-256 OCTET STRING
        int index = Encoding.Latin1.GetString(signed).IndexOf("06092A864886F70D01090431220420", StringComparison.OrdinalIgnoreCase);
        Assert.True(index > 0);
        signed[index + 27] = (byte)'2';   // 04 (OCTET STRING) becomes 02 (INTEGER)
        var result = Signature(signed);
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.FormatFailure, result);
        Assert.Contains(result.Errors, e => e.Contains("Invalid SignerInfo", StringComparison.Ordinal));
        Assert.Equal(_pki.Rsa.Thumbprint, result.SignerCertificate?.Thumbprint);
    }

    [Fact]
    public void ChangesTheSignatureDoesNotPermitFail()
    {
        using var doc = PdfDocument.Open(PdfSigner.Sign(CreatePdf(), _pki.Rsa));
        using (var canvas = doc.GetPage(1).GetCanvas()) canvas.DrawText("Added later", PdfStandardFont.Helvetica, 12, 72, 500);
        var changed = doc.ToArray(new PdfSaveOptions { Incremental = true, UpdateModificationDate = false });
        var result = Signature(changed, Trusting(X509RevocationMode.Online, Good));
        AssertVerdict(SignatureVerdict.Failed, SignatureVerdictReason.DisallowedChanges, result);
        Assert.True(result.IsIntegrityValid);   // the signed revision itself is intact
    }

    [Fact]
    public void AWeakAlgorithmIsIndeterminate()
    {
        var weak = SignLongTerm(options: new PdfSignatureOptions { DigestAlgorithm = HashAlgorithmName.SHA1 });
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.WeakAlgorithm, Signature(weak, Trusting()));
    }

    [Fact]
    public void AnInvalidSignatureTimeStampIsNotUsedButDoesNotFailTheSignature()
    {
        var signed = PdfSigner.Sign(CreatePdf(), _pki.Rsa, new PdfSignatureOptions { TimestampClient = new FakeTsa(_pki) { WrongImprint = true } });
        var result = Signature(signed, Trusting(X509RevocationMode.Online, Good));
        Assert.False(result.HasTimestamp);
        Assert.Contains("The signature time-stamp is invalid.", result.Errors);
        Assert.False(result.IsIntegrityValid);
        // ETSI EN 319 102-1, 5.5.4: the time-stamp is left out; the signature is checked at the time of validation
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, result);
    }

    [Fact]
    public void ADocumentTimeStampHasAVerdictToo()
    {
        var stamped = PdfSigner.AddDocumentTimestamp(CreatePdf(), new FakeTsa(_pki));
        var timestamp = Assert.Single(PdfSignatureValidator.Validate(stamped, Trusting(X509RevocationMode.Online, Good)));
        Assert.True(timestamp.IsDocumentTimestamp);
        AssertVerdict(SignatureVerdict.Passed, SignatureVerdictReason.None, timestamp);
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.RevocationUnknown, Assert.Single(PdfSignatureValidator.Validate(stamped, Trusting())));
    }

    [Fact]
    public void ResultsNotCreatedByTheValidatorAreIndeterminate()
    {
        var result = new SignatureValidationResult { FieldName = "Signature1", SubFilter = "ETSI.CAdES.detached", IsIntegrityValid = true };
        AssertVerdict(SignatureVerdict.Indeterminate, SignatureVerdictReason.None, result);
    }
}
