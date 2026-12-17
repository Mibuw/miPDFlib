# How to sign a PDF with PAdES in .NET (C#)

This how-to signs a PDF document in C# with an advanced electronic signature in the PAdES format (ETSI EN 319 142),
the format for PDF that public sector bodies in the EU must accept for advanced electronic signatures under eIDAS
(Implementing Decision (EU) 2015/1506). It covers the four PAdES baseline levels: B-B, B-T (time-stamp),
B-LT (validation data) and B-LTA (archive time-stamp). The library is
[miPDFlib](https://github.com/Mibuw/miPDFlib) (Apache-2.0); the signature is built with the CMS support in .NET,
no BouncyCastle is needed.

```bash
dotnet add package miPDFlib
```

## 1. Sign with a certificate (PAdES B-B)

```csharp
using MiPdf;
using MiPdf.Signatures;

var signer = CertificateSigner.FromPfx("signer.pfx", "password");   // private key + chain from a PKCS#12 file
byte[] signed = PdfSigner.Sign(File.ReadAllBytes("contract.pdf"), signer, new PdfSignatureOptions
{
    Reason = "Approved",
    Location = "Vienna",
});
File.WriteAllBytes("contract-signed.pdf", signed);
```

The signature is appended as an incremental update, so existing signatures in the document stay valid. The default
format is PAdES (`ETSI.CAdES.detached` with the signing-certificate-v2 attribute) with SHA-256. RSA (PKCS#1 v1.5
or RSASSA-PSS) and ECDSA keys (NIST and Brainpool curves) are supported.

A certificate from the Windows certificate store or a smart card works the same way: pass an `X509Certificate2`
with private key instead of the `CertificateSigner`.

## 2. Visible signature

```csharp
var options = new PdfSignatureOptions
{
    PageNumber = 1,
    Rectangle = new PdfRectangle(350, 50, 550, 110),                  // points, origin bottom left
    Appearance = new PdfSignatureAppearance
    {
        Text = "Signed by {name}\n{date}\nReason: {reason}",
        Image = MiPdf.Images.PdfImage.FromFile("signature.png"),      // optional: handwritten signature image
    },
};
```

On rotated pages the appearance is drawn upright automatically. Without `Rectangle` the signature is invisible.

In PDF/A, PDF/UA and PDF/X documents set `Font` to an embedded font, e.g.
`Font = MiPdf.Fonts.PdfTrueTypeFont.FromFile("DejaVuSans.ttf")`: the default, Helvetica, is not embedded, and signing
such a document with it throws a `PdfException` (from 1.9.0). Invisible signatures keep every PDF/A level conforming.

## 3. Add a time-stamp (PAdES B-T)

A time-stamp from a time-stamp authority (RFC 3161) proves when the document was signed. Several authorities can be
combined; the next one is tried if one fails:

```csharp
var tsa = FailoverTimestampClient.FromUrls(new[]
{
    "http://timestamp.digicert.com",
    "http://timestamp.sectigo.com",
});
byte[] signed = PdfSigner.Sign(pdf, signer, new PdfSignatureOptions { TimestampClient = tsa });
```

For qualified time-stamps use the authority of your trust service provider.

## 4. Long-term validation (PAdES B-LT and B-LTA)

A signature has to remain verifiable after the signer certificate has expired or the CA has stopped answering
revocation requests. B-LT embeds the certificates, OCSP responses and CRLs in the document (Document Security
Store); B-LTA adds a document time-stamp over everything:

```csharp
LtvResult lta = PdfLtv.MakeLta(signed, tsa);                      // validation data + document time-stamp
if (!lta.IsComplete)
    Console.WriteLine(string.Join(Environment.NewLine, lta.Warnings));
File.WriteAllBytes("contract-lta.pdf", lta.Pdf);                  // lta.Level == PadesLevel.BLTA
```

`PdfLtv.AddValidationData(signed)` stops at B-LT. Both also work for signatures created by other software, and
`MakeLta` can be called again before the last time-stamp expires to extend the archive period.

## 5. Keys in an HSM, smart card or cloud signing service

If the private key cannot be exported, implement `IExternalSigner`, most simply by deriving from `ExternalSigner`,
which works on .NET Framework as well. Only the hash is passed to it:

```csharp
public sealed class HsmSigner(X509Certificate2 certificate, IReadOnlyList<X509Certificate2> chain) : ExternalSigner
{
    public override X509Certificate2 Certificate => certificate;                    // signer certificate
    public override IReadOnlyList<X509Certificate2> CertificateChain => chain;      // intermediates to embed
    public override byte[] SignHash(byte[] hash, HashAlgorithmName algorithm) => hsm.Sign(hash, algorithm);
}
```

For services that sign in a separate step (remote signing, mobile signatures), split signing in two:
`PdfSigner.PrepareExternalSignature` returns the digest to sign, and `PdfSigner.CompleteExternalSignature` embeds
the CMS container returned by the service. See [Signatures](../guide/signatures.md#deferred-two-step-signing-with-a-signing-service).

## 6. Verify the signature

```csharp
var options = new SignatureValidationOptions { CheckCertificateChain = true };   // system trust store
foreach (var result in PdfSignatureValidator.Validate(File.ReadAllBytes("contract-lta.pdf"), options))
    Console.WriteLine($"{result.FieldName}: {result.Verdict} ({result.VerdictReason}), integrity {result.IsIntegrityValid}, " +
                      $"trusted {result.IsCertificateTrusted}, level {result.Level}, whole document {result.CoversWholeDocument}, " +
                      $"time-stamp {result.TimestampTime} (trusted authority: {result.IsTimestampTrusted}), " +
                      $"weak algorithm {result.HasWeakAlgorithm}");
```

`Verdict` (from 1.9.0) is the overall result after ETSI EN 319 102-1: `Passed` only if the signature is intact, the chain is
trusted, no certificate was revoked or had expired and the revocation status is known – here from the validation
data that B-LT and B-LTA added. `Failed` means the signature is invalid; `Indeterminate` that a check could not be
completed, and `VerdictReason` says which – see [Accepting a signature](../guide/signatures.md#accepting-a-signature).

With the chain check, the certificates are checked at the time of validation unless a time-stamp of a trusted
authority proves that the signature is older (`ValidationTime`), and only such time-stamps count for the level. If
you pass your own trust anchors in `TrustedRoots` (they replace the system trust store), include the root of the
time-stamping authority – see [Time of validation](../guide/signatures.md#time-of-validation).

`HasWeakAlgorithm` is true if the signature or its time-stamp uses SHA-1, MD5 or a key that is too short (RSA under
2,048 bits); `IsIntegrityValid` stays true then, and `Errors` says which algorithm – see
[Weak algorithms](../guide/signatures.md#weak-algorithms).

For a full assessment against the EU trusted lists use a validation service based on the EU DSS library, for example
[miPDFvalidator](https://github.com/Mibuw/miPDFvalidator).

## More

- Certification (DocMDP) and field locks (FieldMDP), custom signed attributes, deferred signing with a raw
  signature value: [Signatures guide](../guide/signatures.md)
- Post-quantum signatures: which signatures of a document a quantum computer could forge, ML-DSA verification and
  experimental ML-DSA signing with .NET 10 – [Post-quantum cryptography](../guide/signatures.md#post-quantum-cryptography)
- Coming from iText or Syncfusion: [comparison](../COMPARISON.md) and [migration guide](../MIGRATION.md)
- Background on the levels: [PAdES B-T, LT and LTA explained](https://www.mitterbucher.com/en/articles/pades-b-t-lt-lta/)
