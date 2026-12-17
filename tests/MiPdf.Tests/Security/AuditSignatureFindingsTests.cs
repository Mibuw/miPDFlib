using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Fonts;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Signatures;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for the findings of the security audit of December 2026 about signature validation (F-06 to F-08
/// and F-15, docs/SECURITY-AUDIT.md): requests to URLs from a document, the time at which certificates are checked,
/// changes after signing that cover the signed content, and weak algorithms.
/// </summary>
public sealed class AuditSignatureFindingsTests : IDisposable
{
    private const string OidTimeStamping = "1.3.6.1.5.5.7.3.8";
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private readonly X509Certificate2 _ca;

    public AuditSignatureFindingsTests()
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Audit Test CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        _ca = request.CreateSelfSigned(_now.AddYears(-3), _now.AddYears(3));
    }

    public void Dispose() => _ca.Dispose();

    private X509Certificate2 Issue(string name, DateTimeOffset from, DateTimeOffset to, bool timeStamping = false, int bits = 2048)
    {
        using var key = TestRsa.Create(bits);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (timeStamping) request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(OidTimeStamping) }, true));
        return request.Create(_ca, from, to, Signatures.TestPki.NewSerialNumber()).CopyWithPrivateKey(key);
    }

    private X509Certificate2 Signer() => Issue("Signer", _now.AddYears(-1), _now.AddYears(1));

    private SignatureValidationOptions TrustingTheCa(X509RevocationMode revocation = X509RevocationMode.NoCheck)
    {
        var options = new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = revocation };
        options.TrustedRoots.Add(_ca);
        return options;
    }

    private static byte[] Contract()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 612, 792));
        using (var canvas = page.GetCanvas()) canvas.DrawText("Pay 100 EUR to Alice.", PdfStandardFont.Helvetica, 14, 72, 700);
        doc.GetOrCreateForm().AddTextField(page, "amount", new PdfRectangle(72, 650, 300, 670), "100");
        return doc.ToArray();
    }

    private static byte[] Update(byte[] pdf, Action<PdfDocument> change)
    {
        using var doc = PdfDocument.Open(pdf);
        change(doc);
        return doc.ToArray(new PdfSaveOptions { Incremental = true });
    }

    private sealed class OnDispose(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>A time-stamp authority that stamps any hash with a fixed time.</summary>
    private sealed class Tsa(X509Certificate2 certificate, DateTimeOffset time) : ITimestampClient
    {
        public byte[] GetTimestampToken(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            var info = new Rfc3161TimestampTokenInfo(new Oid("1.2.3.4"), new Oid(CmsBuilder.DigestOid(hashAlgorithm)), hash,
                Signatures.TestPki.NewSerialNumber(), time);
            var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()), detached: false);
            var signer = new CmsSigner(certificate) { IncludeOption = X509IncludeOption.EndCertOnly };
            signer.SignedAttributes.Add(new AsnEncodedData(CmsBuilder.OidSigningCertificateV2, CmsBuilder.SigningCertificateV2(certificate)));
            cms.ComputeSignature(signer, silent: true);
            return cms.Encode();
        }
    }

    private Tsa TrustedTsa(DateTimeOffset time) => new(Issue("Trusted TSA", _now.AddYears(-1), _now.AddYears(1), timeStamping: true), time);

    private static Tsa ForgedTsa(DateTimeOffset time)
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Forged TSA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(OidTimeStamping) }, true));
        return new Tsa(request.CreateSelfSigned(time.AddYears(-1), time.AddYears(1)), time);
    }

    // ------------------------------------------------------------------ F-07: the time of validation

    [Fact]
    public void AnExpiredCertificateIsTrustedOnlyWithATrustedTimestamp()
    {
        using var expired = Issue("Expired", _now.AddYears(-2), _now.AddDays(-1));
        var thirtyDaysAgo = _now.AddDays(-30);

        // the signing time is a claim of the signer
        var claimed = Assert.Single(PdfSignatureValidator.Validate(
            PdfSigner.Sign(Contract(), expired, new PdfSignatureOptions { SigningTime = thirtyDaysAgo }), TrustingTheCa()));
        Assert.True(claimed.IsIntegrityValid);
        Assert.False(claimed.IsCertificateTrusted);
        Assert.True(claimed.ValidationTime >= _now);
        Assert.Contains(claimed.Errors, e => e.Contains("no trusted time-stamp", StringComparison.Ordinal));

        // so is a time-stamp of an authority of one's own
        var forged = Assert.Single(PdfSignatureValidator.Validate(
            PdfSigner.Sign(Contract(), expired, new PdfSignatureOptions { TimestampClient = ForgedTsa(thirtyDaysAgo) }), TrustingTheCa()));
        Assert.True(forged.HasTimestamp);
        Assert.False(forged.IsTimestampTrusted);
        Assert.False(forged.IsCertificateTrusted);
        Assert.Equal(PadesLevel.BB, forged.Level);

        // a time-stamp of a trusted authority proves that the signature existed while the certificate was valid
        var stamped = Assert.Single(PdfSignatureValidator.Validate(
            PdfSigner.Sign(Contract(), expired, new PdfSignatureOptions { TimestampClient = TrustedTsa(thirtyDaysAgo) }), TrustingTheCa()));
        Assert.True(stamped.IsTimestampTrusted);
        Assert.True(stamped.IsCertificateTrusted, string.Join("; ", stamped.Errors));
        Assert.Equal(PadesLevel.BT, stamped.Level);
        Assert.True(Math.Abs((stamped.ValidationTime!.Value - thirtyDaysAgo).TotalSeconds) < 2);
    }

    [Fact]
    public void DocumentTimestampsCountOnlyFromTrustedAuthorities()
    {
        using var signer = Signer();
        byte[] signedPdf = PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions());

        var forged = PdfSignatureValidator.Validate(PdfSigner.AddDocumentTimestamp(signedPdf, ForgedTsa(_now)), TrustingTheCa());
        Assert.False(forged.Single(r => r.IsDocumentTimestamp).IsCertificateTrusted);
        Assert.Equal(PadesLevel.BB, forged.Single(r => !r.IsDocumentTimestamp).Level);

        var trusted = PdfSignatureValidator.Validate(PdfSigner.AddDocumentTimestamp(signedPdf, TrustedTsa(_now)), TrustingTheCa());
        Assert.True(trusted.Single(r => r.IsDocumentTimestamp).IsCertificateTrusted);
        Assert.Equal(PadesLevel.BT, trusted.Single(r => !r.IsDocumentTimestamp).Level);
    }

    // ------------------------------------------------------------------ F-06: requests to URLs from the document

    [Fact]
    public void TheValidatorMakesNoRequestsToUrlsFromTheDocument()
    {
        // a listener on the loopback address stands for an internal service
        var listener = new TcpListener(IPAddress.Loopback, 0); // not IDisposable on .NET Framework
        using var stopListener = new OnDispose(listener.Stop);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        int connections = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref connections);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                    return;
                }
            }
        });

        // a signer of an issuer the document does not contain, pointing to "internal" URLs for its issuer and its status
        using var unknownCaKey = TestRsa.Create(2048);
        var caRequest = new CertificateRequest("CN=Unknown CA", unknownCaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var unknownCa = caRequest.CreateSelfSigned(_now.AddYears(-1), _now.AddYears(1));
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Uploader", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(
            new[] { $"http://127.0.0.1:{port}/internal/ocsp" }, new[] { $"http://127.0.0.1:{port}/internal/issuer.cer" }));
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(new[] { $"http://127.0.0.1:{port}/internal/crl" }));
        using var leaf = request.Create(unknownCa, _now.AddDays(-1), _now.AddMonths(6), new byte[] { 1, 2, 3 }).CopyWithPrivateKey(key);
        byte[] signedPdf = PdfSigner.Sign(Contract(), leaf, new PdfSignatureOptions());

        foreach (var mode in new[] { X509RevocationMode.NoCheck, X509RevocationMode.Offline, X509RevocationMode.Online })
        {
            var result = Assert.Single(PdfSignatureValidator.Validate(signedPdf, new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = mode }));
            Assert.False(result.IsCertificateTrusted);
        }
        Thread.Sleep(300);
        Assert.Equal(0, Volatile.Read(ref connections));
    }

    /// <summary>A revocation source with a CRL of the test CA that lists the given serial numbers.</summary>
    private sealed class CrlSource(X509Certificate2 ca, params (byte[] Serial, DateTimeOffset Time)[] revoked) : IRevocationSource
    {
        public int Requests { get; private set; }

        public IReadOnlyList<X509Certificate2> GetIssuers(X509Certificate2 certificate) => Array.Empty<X509Certificate2>();

        public byte[]? GetOcspResponse(X509Certificate2 certificate, X509Certificate2 issuer) => null;

        public IReadOnlyList<byte[]> GetCrls(X509Certificate2 certificate)
        {
            Requests++;
            var builder = new CertificateRevocationListBuilder();
            foreach (var (serial, time) in revoked) builder.AddEntry(serial, time);
            return new[] { builder.Build(ca, BigInteger.One, DateTimeOffset.UtcNow.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) };
        }
    }

    [Fact]
    public void OnlineRevocationCheckingAsksTheRevocationSource()
    {
        using var good = Signer();
        using var revoked = Signer();
        var source = new CrlSource(_ca, (revoked.SerialNumberBytes.ToArray(), _now.AddDays(-1)));
        var options = TrustingTheCa(X509RevocationMode.Online);
        options.RevocationSource = source;

        var ok = Assert.Single(PdfSignatureValidator.Validate(PdfSigner.Sign(Contract(), good, new PdfSignatureOptions()), options));
        Assert.True(ok.IsCertificateTrusted, string.Join("; ", ok.Errors));
        var bad = Assert.Single(PdfSignatureValidator.Validate(PdfSigner.Sign(Contract(), revoked, new PdfSignatureOptions()), options));
        Assert.False(bad.IsCertificateTrusted);
        Assert.Contains(bad.Errors, e => e.Contains("revoked", StringComparison.Ordinal));
        Assert.Equal(2, source.Requests);
    }

    // ------------------------------------------------------------------ F-08: changes after signing

    [Fact]
    public void ChangingASignedSignatureFieldIsNotPermitted()
    {
        using var signer = Signer();
        byte[] signedPdf = PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions());
        // the "shadow" attack: the signed field gets a white appearance over the whole page
        byte[] hidden = Update(signedPdf, doc =>
        {
            var widget = doc.GetForm()!.Fields.OfType<PdfSignatureField>().Single().Widgets[0];
            var white = new PdfFormXObject(doc, new PdfRectangle(0, 0, 612, 792));
            using (var canvas = white.GetCanvas()) canvas.SetFillColor(PdfColor.White).Rectangle(0, 0, 612, 792).Fill();
            widget.Dictionary[PdfName.AP] = new PdfDictionary { [PdfName.N] = white.Reference };
            widget.Dictionary[PdfName.Rect] = PdfArray.FromRectangle(new PdfRectangle(0, 0, 612, 792));
        });
        var result = Assert.Single(PdfSignatureValidator.Validate(hidden));
        Assert.True(result.IsIntegrityValid);
        Assert.True(result.HasDisallowedChanges);
        Assert.Contains(result.ChangesAfterSigning, c => !c.IsPermitted && c.Description.Contains("changed after it was signed", StringComparison.Ordinal));
    }

    [Fact]
    public void ChangingThePropertiesOfAFormFieldIsNotPermitted()
    {
        using var signer = Signer();
        byte[] signedPdf = PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions());

        // filling in the form is permitted
        var filled = Assert.Single(PdfSignatureValidator.Validate(Update(signedPdf, d => d.GetForm()!.GetField<PdfTextField>("amount")!.Value = "200")));
        Assert.False(filled.HasDisallowedChanges, string.Join("; ", filled.ChangesAfterSigning));

        // a new tool tip or a field made read-only is a change of the signed form (Adobe Acrobat reports it as well)
        foreach (var change in new Action<PdfDocument>[]
        {
            d => d.GetForm()!.GetField("amount")!.ToolTip = "changed",
            d => d.GetForm()!.GetField("amount")!.Flags |= FieldFlags.ReadOnly,
        })
        {
            var result = Assert.Single(PdfSignatureValidator.Validate(Update(signedPdf, change)));
            Assert.True(result.HasDisallowedChanges);
            Assert.Contains(result.ChangesAfterSigning, c => c.Kind == DocumentChangeKind.FormFields && c.Description.Contains("properties changed", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(CertificationLevel.FormFilling)]
    [InlineData(CertificationLevel.FormFillingAndAnnotations)]
    public void AfterACertificationNothingNewMayCoverTheSignedContent(CertificationLevel level)
    {
        using var author = Signer();
        using var other = Signer();
        byte[] certified = PdfSigner.Sign(Contract(), author, new PdfSignatureOptions { Certification = level });
        SignatureValidationResult Certification(byte[] pdf) => PdfSignatureValidator.Validate(pdf).Single(r => r.CertificationLevel != null);

        // the "sneaky signature": a new signature field whose appearance covers the signed text
        var sneaky = PdfSigner.Sign(certified, other, new PdfSignatureOptions
        {
            Rectangle = new PdfRectangle(70, 690, 400, 720),
            Appearance = new PdfSignatureAppearance { Text = "Pay 900 EUR to Mallory.", Background = PdfColor.White },
        });
        Assert.True(Certification(sneaky).HasDisallowedChanges);

        // a further signature in an empty part of the page is permitted
        var beside = PdfSigner.Sign(certified, other, new PdfSignatureOptions { Rectangle = new PdfRectangle(350, 50, 550, 100) });
        var besideResult = Certification(beside);
        Assert.False(besideResult.HasDisallowedChanges, string.Join("; ", besideResult.ChangesAfterSigning));

        if (level != CertificationLevel.FormFillingAndAnnotations) return;
        // the "evil annotation": free text over the signed text; a comment in the margin is permitted
        var evil = Update(certified, d => d.GetPage(1).AddFreeText(new PdfRectangle(70, 690, 300, 720), "Pay 900 EUR to Mallory."));
        Assert.True(Certification(evil).HasDisallowedChanges);
        var comment = Update(certified, d => d.GetPage(1).AddFreeText(new PdfRectangle(400, 50, 550, 100), "Checked."));
        Assert.False(Certification(comment).HasDisallowedChanges, string.Join("; ", Certification(comment).ChangesAfterSigning));
    }

    // ------------------------------------------------------------------ F-15: weak algorithms

    [Fact]
    public void WeakAlgorithmsAreReported()
    {
        using var signer = Signer();
        var strong = Assert.Single(PdfSignatureValidator.Validate(PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions())));
        Assert.Equal(("SHA-256", "RSA", 2048), (strong.DigestAlgorithm, strong.SignatureAlgorithm, strong.KeySize));
        Assert.False(strong.HasWeakAlgorithm);
        Assert.Empty(strong.Errors);

        var sha1 = Assert.Single(PdfSignatureValidator.Validate(
            PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions { DigestAlgorithm = HashAlgorithmName.SHA1 })));
        Assert.Equal("SHA-1", sha1.DigestAlgorithm);
        Assert.True(sha1.HasWeakAlgorithm);
        // the signature is intact, but SHA-1 allows forging it
        Assert.True(sha1.IsIntegrityValid);
        Assert.Contains(sha1.Errors, e => e.Contains("uses SHA-1"));

        using var small = Issue("Small Key", _now.AddYears(-1), _now.AddYears(1), bits: 1024);
        var rsa1024 = Assert.Single(PdfSignatureValidator.Validate(PdfSigner.Sign(Contract(), small, new PdfSignatureOptions())));
        Assert.Equal(1024, rsa1024.KeySize);
        Assert.True(rsa1024.HasWeakAlgorithm);
        Assert.True(rsa1024.IsIntegrityValid);
        Assert.Contains(rsa1024.Errors, e => e.Contains("RSA key of the signer has 1024 bits"));

        if (TestPlatform.IsMono) return; // Mono has no ECDSA
        using var ecKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=EC Signer", ecKey, HashAlgorithmName.SHA256);
        using var ec = request.CreateSelfSigned(_now.AddYears(-1), _now.AddYears(1));
        var p256 = Assert.Single(PdfSignatureValidator.Validate(PdfSigner.Sign(Contract(), ec, new PdfSignatureOptions())));
        Assert.Equal(("ECDSA", 256), (p256.SignatureAlgorithm, p256.KeySize));
        Assert.False(p256.HasWeakAlgorithm);
    }

    [Fact]
    public void WeakTimestampsAreReported()
    {
        using var signer = Signer();
        var weakTsa = new Tsa(Issue("Weak TSA", _now.AddYears(-1), _now.AddYears(1), timeStamping: true, bits: 1024), _now);
        var stamped = Assert.Single(PdfSignatureValidator.Validate(
            PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions { TimestampClient = weakTsa })));
        Assert.True(stamped.HasTimestamp);
        Assert.True(stamped.HasWeakAlgorithm);
        Assert.Equal(2048, stamped.KeySize);
        Assert.Contains(stamped.Errors, e => e.Contains("RSA key of the time-stamping authority has 1024 bits"));

        // a document time-stamp over a SHA-1 digest
        byte[] signedPdf = PdfSigner.Sign(Contract(), signer, new PdfSignatureOptions());
        var results = PdfSignatureValidator.Validate(PdfSigner.AddDocumentTimestamp(signedPdf, TrustedTsa(_now), digestAlgorithm: HashAlgorithmName.SHA1));
        var timestamp = results.Single(r => r.IsDocumentTimestamp);
        Assert.Equal("SHA-1", timestamp.DigestAlgorithm);
        Assert.True(timestamp.HasWeakAlgorithm);
        Assert.Contains(timestamp.Errors, e => e.StartsWith("The document time-stamp uses SHA-1"));
        Assert.False(results.Single(r => !r.IsDocumentTimestamp).HasWeakAlgorithm);
    }
}
