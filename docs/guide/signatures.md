# Digital signatures

Signatures are always added as an **incremental update**: the original bytes stay untouched, so existing
signatures remain valid. The CMS container is assembled from the digest of the signed byte ranges (the document is
never copied for signing); certificates, keys and time-stamps use the .NET cryptography APIs.

## Signing with a certificate file

```csharp
using MiPdf.Signatures;

var signer = CertificateSigner.FromPfx("signer.pfx", "password");   // key + chain from PKCS#12
byte[] signed = PdfSigner.Sign(File.ReadAllBytes("contract.pdf"), signer, new PdfSignatureOptions
{
    Reason = "Approval",
    Location = "Vienna",
    ContactInfo = "office@example.com",
    // visible signature on page 1; omit Rectangle for an invisible signature
    PageNumber = 1,
    Rectangle = new PdfRectangle(350, 50, 550, 110),
    // RFC 3161 signature time-stamp -> PAdES B-T
    TimestampClient = new HttpTimestampClient("http://timestamp.digicert.com"),
});
File.WriteAllBytes("contract-signed.pdf", signed);
```

Overloads accept an `X509Certificate2` with private key (from the Windows certificate store, a smart card
CSP/KSP, ...) or a `PdfDocument`.

Large files are signed from file to file without loading them; the output may be the input file:

```csharp
PdfSigningResult result = PdfSigner.SignFile("archive.pdf", "archive-signed.pdf", signer, options);
```

| Option | Description |
|---|---|
| `Format` | `PAdES` (default, `ETSI.CAdES.detached`, with signing-certificate-v2) or `Pkcs7Detached` (`adbe.pkcs7.detached`, with signing-time and signing-certificate-v2) |
| `DigestAlgorithm` | SHA-256 (default), SHA-384, SHA-512 |
| `RsaPadding` | RSA keys: `RSASignaturePadding.Pkcs1` (default, PKCS#1 v1.5) or `RSASignaturePadding.Pss` (RSASSA-PSS, MGF1 with the digest algorithm, salt length = digest length) |
| `FieldName` | existing empty signature field to sign, or name of the new field (default `Signature1`, `Signature2`, ...) |
| `TimestampClient` | time-stamp authority (B-T level) |
| `ContentTimestampClient` | from 1.9.0: time-stamp authority for a content time-stamp, see [content time-stamps](#content-time-stamps) |
| `Certification` | certify the document (DocMDP): `NoChanges`, `FormFilling`, `FormFillingAndAnnotations` |
| `FieldLock` | form fields locked by this signature (FieldMDP): `PdfFieldLock.All()`, `Include(..)`, `Exclude(..)` |
| `Appearance` | text template (`{name}`, `{date}`, `{reason}`, `{location}`, `{contact}`), image (left, background or image only), font (an embedded one in PDF/A, PDF/UA and PDF/X documents), colors |
| `Password` | password of an encrypted document |
| `Tagging` | tagged documents: whether the signature is added to the logical structure – `Automatic` (default: the first signature of a document), `Always`, `Never`; see [below](#several-signatures-in-tagged-documents) |
| `SignatureSize` | reserved container size (default: estimated automatically) |

### Key types

| Key | Supported |
|---|---|
| RSA | PKCS#1 v1.5 and RSASSA-PSS, any key size |
| ECDSA | NIST P-256, P-384, P-521 and Brainpool P256r1, P384r1, P512r1 (tested); any other curve the platform supports. Use a digest that matches the curve size (e.g. P-384 with SHA-384). |

Certificates issued with RSASSA-PSS are supported for chain building, LTV and validation as well.

## HSM, smart cards, cloud signing – `IExternalSigner`

When the private key cannot be exported, implement `IExternalSigner`; only the hash is passed to it. The base class
`ExternalSigner` (from 1.11.0) implements the optional members, on every platform – on .NET Framework interfaces
have no default implementations, so a class that implements `IExternalSigner` directly must implement all its
members there:

```csharp
public sealed class MyHsmSigner : ExternalSigner
{
    public override X509Certificate2 Certificate { get; }                  // signer certificate (public)
    public override IReadOnlyList<X509Certificate2> CertificateChain { get; } // intermediates to embed
    public override byte[] SignHash(byte[] hash, HashAlgorithmName alg)
        => hsm.Sign(hash, alg);  // RSA: PKCS#1 v1.5 signature; ECDSA: IEEE P1363 (r||s)

    // optional, only needed for RsaPadding = RSASignaturePadding.Pss
    public override byte[] SignHash(byte[] hash, HashAlgorithmName alg, RSASignaturePadding padding)
        => hsm.Sign(hash, alg, padding);
}
byte[] signed = PdfSigner.Sign(pdf, new MyHsmSigner(...), options);
```

Signers that do not implement the padding overload are rejected with `NotSupportedException` when PSS is
requested; they are not asked to sign. For a certificate with an ML-DSA key, miPDFlib calls `SignData` instead, with
the signed attributes rather than a hash (see [signing with ML-DSA](#signing-with-ml-dsa-experimental)).

## Deferred (two-step) signing with a signing service

For services that return a complete CMS/PKCS#7 container (e.g. remote/mobile signature services):

```csharp
// step 1: prepare (store PreparedPdf if step 2 runs later or in another process)
var prepared = PdfSigner.PrepareExternalSignature(pdf, new PdfSignatureOptions { FieldName = "sig1" }, certificate);
byte[] digest = prepared.GetDocumentDigest();      // SHA-256 of the signed byte ranges
// ... send digest to the service, receive a detached CMS signature container ...
byte[] signed = PdfSigner.CompleteExternalSignature(prepared, cmsFromService);
// or later: PdfSigner.CompleteExternalSignature(storedPreparedPdf, "sig1", cmsFromService);
```

### Deferred signing with a raw signature value

For services that only sign a hash and return the raw signature value (possibly in a later HTTP round trip),
build the signed attributes yourself and assemble the CMS afterwards:

```csharp
var prepared = PdfSigner.PrepareExternalSignature(pdf, options, signerCertificate, containerSize: 65536);
byte[] attributes = CmsUtil.CreateSignedAttributes(prepared.GetDocumentDigest(), signerCertificate,
    additionalAttributes: biometricAttributes);          // store PreparedPdf + attributes between the steps
byte[] hashToSign = SHA256.HashData(attributes);
// ... later: signature value from the service (RSA PKCS#1 v1.5 or PSS, or ECDSA r||s / DER)
byte[] cms = CmsUtil.AssembleSignedData(attributes, signatureValue, signerCertificate, chain);
// RSASSA-PSS value: CmsUtil.AssembleSignedData(..., rsaPadding: RSASignaturePadding.Pss)
cms = CmsUtil.AddSignatureTimestamp(cms, tsa);           // optional: B-T
byte[] signed = PdfSigner.CompleteExternalSignature(prepared, cms);
```

With an ML-DSA key the service signs `attributes` itself, not their hash, and the document digest is SHA-512: set
`options.DigestAlgorithm = HashAlgorithmName.SHA512` before preparing; `AssembleSignedData` uses SHA-512 for ML-DSA
certificates (experimental, see [signing with ML-DSA](#signing-with-ml-dsa-experimental)). ML-DSA certificates and
signatures take several kilobytes each: reserve 32768 bytes or more instead of the default 16384.

`CmsUtil.AddSignatureTimestamp` also works for containers created by other software (remote signing services,
smart card middleware, ...): the signed parts are copied byte by byte. `CmsUtil.GetSignedAttribute`/`GetUnsignedAttribute`
read attributes of any container.

## Custom signed attributes (e.g. biometric data)

```csharp
var w = new AsnWriter(AsnEncodingRules.DER);
w.WriteOctetString(encryptedBiometricBlob);
// use an OID from your own arc; 1.3.6.1.4.1.32473 is the example enterprise number of RFC 5612
options.AdditionalSignedAttributes.Add(new AsnEncodedData("1.3.6.1.4.1.32473.1.1", w.Encode()));
// reading: PdfSignatureValidator.Validate(pdf)[0].GetSignedAttribute("1.3.6.1.4.1.32473.1.1")
```

The reserved signature size is enlarged automatically.

## Custom entries in the signature dictionary

Some applications store data directly in the signature dictionary (inside the signed byte range):

```csharp
options.SignatureDictionaryEntries["Biometrics"] = new PdfString(encryptedBase64);
options.SignatureDictionaryEntries["MyAppData"] = new PdfString("100.5;200");
options.SignatureCreator = "MyApp";                        // /Prop_Build /App /Name
// reading
string? bio = PdfSignatureValidator.Validate(pdf)[0].GetSignatureDictionaryText("Biometrics");
```

## Field locks (FieldMDP)

A signature can lock form fields: the lock (/Lock on the signature field) and a FieldMDP reference in the signature
dictionary are covered by the signature, so a later change of a locked field makes the signature invalid in Adobe
Acrobat instead of being shown as permitted form filling. Without a lock, approval signatures only protect the
signed revision, and filling any field afterwards is an allowed change.

```csharp
// lock the fields of this signer when signing
var options = new PdfSignatureOptions { FieldName = "Employee", FieldLock = PdfFieldLock.Include("name", "date") };
byte[] signed = PdfSigner.Sign(pdf, signer, options);

// or let the form author define the lock in advance: whoever signs the field applies it
form.AddSignatureField(page, "Manager", rect).Lock = PdfFieldLock.All();

// validation: locked fields changed after signing
var result = PdfSignatureValidator.Validate(signed)[0];
Console.WriteLine($"{result.FieldLock}: changed {string.Join(", ", result.ModifiedLockedFields)}");
```

Field names are fully qualified (`"address.street"`); unknown names are rejected when signing. `FieldLock` can be
combined with `Certification` (both references are written, DocMDP first) and works with deferred signing.
`PdfFieldLock.All()` and `Exclude(..)` also lock fields that are added later.

## Content time-stamps

From 1.9.0 a signature can contain a content time-stamp: a time-stamp of the document taken before signing, included
as a signed attribute (content-time-stamp, ETSI EN 319 122-1). It proves that the document existed at that time, so the
signature was made after it – the signature time-stamp proves the opposite bound, that the signature existed at its
time:

```csharp
var tsa = new HttpTimestampClient("http://timestamp.digicert.com");
var signed = PdfSigner.Sign(pdf, certificate, new PdfSignatureOptions { ContentTimestampClient = tsa, TimestampClient = tsa });
```

A validator uses it to tell that a signature was made after its certificate was revoked or had expired: such a
signature fails instead of being indeterminate (see [accepting a signature](#accepting-a-signature)). It does not
change the PAdES level. In two-step signing, add it with
`CmsUtil.CreateContentTimestamp(prepared.GetDocumentDigest(), tsa, prepared.DigestAlgorithm)` to the attributes of
`CmsUtil.CreateSignedAttributes`. `TimestampOptional` applies to it as well.

## Time-stamp failover and optional time-stamps

```csharp
var tsa = FailoverTimestampClient.FromUrls(new[] { "http://tsa.belgium.be/connect", "http://timestamp.digicert.com" });
var result = PdfSigner.SignDetailed(pdf, signer, new PdfSignatureOptions { TimestampClient = tsa, TimestampOptional = true });
Console.WriteLine($"{result.Level} {string.Join("; ", result.Warnings)}");   // BT, or BB if all TSAs failed
```

## Handwritten signatures and custom appearances

```csharp
options.Appearance = new PdfSignatureAppearance
{
    Text = "",                                            // no text
    Draw = (canvas, width, height) => InkRenderer.Draw(canvas, strokes,  // pressure-sensitive vector ink
        minWidth: 0.35, maxWidth: 2.4, topLeftHeight: height),           // screen coordinates (top-left origin)
};
// image above a text strip:
options.Appearance = new PdfSignatureAppearance { Image = png, ImagePosition = SignatureImagePosition.Top, Text = "Signed by {name}\n{date}" };
```

On rotated pages (`/Rotate`) the appearance is drawn upright as seen in viewers (`KeepUpright`, default true); an
existing signature field with `/MK /R` is drawn with that rotation. `Rectangle` stays in unrotated page coordinates,
so on a page rotated by 90 or 270 degrees the visible width of the signature is the rectangle's height. The `Draw`
callback receives the upright width and height.

Adobe Acrobat expects the appearance of a signature in the layers it uses for its own: the appearance stream paints
the form `/FRM`, which paints the forms `/n0` (empty) and `/n2` (text, image, drawing). miPDFlib builds every
appearance this way. An appearance stream that paints an image directly makes Acrobat report "Error during signature
verification. Expected a dict object." for a signature that is valid.

## Signing PDF/A, PDF/UA and PDF/X documents

Signing keeps a PDF/A document conforming, at every level from PDF/A-1 to PDF/A-4 and with RSA, ECDSA and the other
key types alike. Two things matter:

- **The font of a visible signature.** PDF/A, PDF/UA and PDF/X require embedded fonts, and the default font of the
  signature text, Helvetica, is not embedded. Set `Appearance.Font` to a font from a font file. In a document that is
  or claims to be one of these standards, signing with a standard font throws a `PdfException` (from 1.9.0) before
  anything is signed. An appearance without text (`ImagePosition = SignatureImagePosition.ImageOnly`) needs no font.
- **Invisible signatures and document time-stamps** get an empty appearance of size 0×0, as Acrobat gives them:
  PDF/A-1 requires an appearance for every form field. Up to 1.8.3 they had none, so a PDF/A-1 document with an
  invisible signature, a second signature or a document time-stamp (PAdES B-LTA) no longer conformed.

```csharp
var options = new PdfSignatureOptions
{
    Rectangle = new PdfRectangle(350, 50, 550, 110),
    Appearance = new PdfSignatureAppearance { Font = PdfTrueTypeFont.FromFile("DejaVuSans.ttf") },   // embedded
};
```

CI signs documents of PDF/A-1b (invisible, ECDSA), 2b, 3b (visible, ECDSA), 4 and PDF/UA-1 with PDF/A-2a and
validates them with veraPDF on every push; OpenSSL verifies the signatures. For PDF/UA see also the next section.

## Several signatures in tagged documents

In a tagged document (PDF/UA) the first signature is added to the logical structure: its field gets a `Form`
structure element and its page `/Tabs /S`. A further signature leaves the structure as it is. A change of the
structure is no part of the new signature, so viewers list it as a change of the document the earlier signatures
signed (Acrobat: "1 miscellaneous change"), and strict validators may reject it. The price is that the widget of the
further signature is in no structure element, which PDF/UA requires (veraPDF: rule 7.18.4-1).

For several signatures in a PDF/UA document, create the fields, their descriptions and their structure elements
before the first signature:

```csharp
var field = form.AddSignatureField(page, "Seller", new PdfRectangle(300, 80, 500, 160));
field.ToolTip = "Signature of the seller";
field.Widgets[0].Dictionary.SetText(PdfName.Contents, field.ToolTip);   // PDF/UA-2 wants it on the widget as well
var widget = page.Annotations.Single(a => ReferenceEquals(a.Dictionary, field.Widgets[0].Dictionary));
doc.EnableTagging().Root.AddChild(StructureType.Form, field.ToolTip).AddAnnotation(widget, page);
page.Dictionary[PdfName.Get("Tabs")] = PdfName.S;
// ... later, for each signer:
PdfSigner.Sign(pdf, certificate, new PdfSignatureOptions { FieldName = "Seller" });
```

A field that exists in a signed document gets its value and its appearance when it is signed, and nothing else.
Acrobat takes any other change of such a field – a description, a link to the structure – for a change of the
properties of a form field and reports the earlier signatures as invalid. So a field that is to be signed later has
to be complete when the first signature is made.

Where the fields cannot be prepared, `Tagging = SignatureTagging.Always` adds every signature that creates its own
field to the structure (the earlier signatures stay valid, with the change listed), and `SignatureTagging.Never`
leaves the structure alone also for the first signature.

## Long-term validation: PAdES B-LT and B-LTA

```csharp
var lt = PdfLtv.AddValidationData(signedPdf);                    // B-LT: certificates, OCSP responses, CRLs in /DSS
var lta = PdfLtv.MakeLta(signedPdf, tsa);                        // B-LTA: + document time-stamp (+ its validation data)
Console.WriteLine($"{lta.Level} complete={lta.IsComplete} {string.Join("; ", lta.Warnings)}");
```

- Works for all signatures in the document, including signatures created by other software (`FieldNames` restricts it).
- Missing issuer certificates are downloaded via AIA (caIssuers); OCSP is preferred, CRLs are the fallback
  (`IncludeCrlsWithOcsp`, `UseOcsp`, `UseCrls`). Delegated OCSP responder certificates are embedded as well.
- `HttpRevocationSource` caches CRLs and issuers (reuse the instance), limits CRL size (`MaxCrlSize`, default 5 MB).
  Implement `IRevocationSource` for custom caching, proxies or offline data.
- Failures never break the document: they are listed in `Warnings`, `IsComplete` tells whether every certificate is covered.
- `/VRI` entries are optional (`IncludeVri`). The PAdES extension (`/Extensions /ESIC`) is declared.
- Verified against DigiCert (OCSP responses checked with `openssl ocsp`, CRLs with `openssl crl`).

## Document time-stamps

```csharp
byte[] stamped = PdfSigner.AddDocumentTimestamp(signedPdf, new HttpTimestampClient("http://timestamp.digicert.com"));
```

## Verifying signatures

```csharp
var options = new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = X509RevocationMode.Online };
foreach (var r in PdfSignatureValidator.Validate(File.ReadAllBytes("signed.pdf"), options))
{
    Console.WriteLine($"{r.FieldName}: {r.Verdict} ({r.VerdictReason}), signer={r.SignerName}, " +
                      $"whole document={r.CoversWholeDocument}, timestamp={r.TimestampTime}");
}
```

`PdfSignatureValidator.Validate("signed.pdf")` reads the file on demand and hashes the signed byte ranges from it, for
files of any size.

| Property | Meaning |
|---|---|
| `Verdict`, `VerdictReason` | from 1.9.0: the overall result – `Passed`, `Failed` or `Indeterminate` – and why (see [accepting a signature](#accepting-a-signature)) |
| `IsIntegrityValid` | signed bytes unchanged, message digest and signature value correct (RSA PKCS#1 v1.5 and PSS, ECDSA, ML-DSA with .NET 10), byte range excludes exactly the container |
| `CoversWholeDocument` | no incremental updates after this signature; otherwise `GetSignedRevision` returns the signed version |
| `SigningTime` | the signing time the signer claims (`/M` or the signing-time attribute); never used to check the certificate |
| `TimestampTime`, `IsTimestampTrusted` | verified signature time-stamp or document time-stamp; whether its authority is trusted (when `CheckCertificateChain` is set) |
| `ContentTimestampTime`, `IsContentTimestampTrusted` | from 1.9.0: verified [content time-stamp](#content-time-stamps) – the signature was made after it – and whether its authority is trusted |
| `IsCertificateTrusted`, `ValidationTime` | chain built against the system store or `TrustedRoots` at `ValidationTime` (when `CheckCertificateChain` is set, see [time of validation](#time-of-validation)); chain problems are listed in `Errors` but do not change `IsIntegrityValid` |
| `DigestAlgorithm`, `SignatureAlgorithm`, `KeySize`, `HasWeakAlgorithm` | the algorithms of the signature ("SHA-256", "RSA", 2048 or "SHA-512", "ML-DSA-65"), and whether it or its time-stamp uses one that is no longer secure (see [weak algorithms](#weak-algorithms)) |
| `HasQuantumVulnerableAlgorithm`, `IsProtectedByQuantumSafeTimestamp` | whether the signature or its time-stamp uses an algorithm a quantum computer could break, and whether a later post-quantum document time-stamp covers it (see [post-quantum cryptography](#post-quantum-cryptography)) |
| `CertificationLevel` | DocMDP level of a certification signature |
| `FieldLock`, `ModifiedLockedFields` | FieldMDP lock of the signature and the locked fields whose value was changed or that were removed after signing |
| `ChangesAfterSigning`, `HasDisallowedChanges` | what was changed in later revisions and whether it is permitted (see [changes after signing](#changes-after-signing)) |
| `Level` | PAdES level (B-B, B-T, B-LT, B-LTA) derived from time-stamps, DSS and later document time-stamps |
| `Revocation`, `RevocationDetails` | revocation status at the time of signing from the OCSP responses and CRLs stored in the document (see below) |
| `Cms`, `Certificates`, `GetSignedAttribute(oid)` | raw container, embedded certificates, attribute values (e.g. biometric data) |
| `Errors`, `Warnings` | what failed or is not secure; what was accepted but other validators may judge differently (`Warnings` from 1.11.0; see [accepting a signature](#accepting-a-signature)) – warnings change neither `IsIntegrityValid` nor `Verdict` |

### Accepting a signature

Each property answers one question, and none of them alone says that a signature can be relied on:
`IsIntegrityValid` says that the signed bytes are unchanged – not who signed them, whether a certificate was revoked,
whether the algorithms are still secure or what was changed afterwards. `Verdict` (from 1.9.0) combines all checks into one
result, following the validation of ETSI EN 319 102-1 (TOTAL-PASSED, TOTAL-FAILED, INDETERMINATE):

```csharp
var options = new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = X509RevocationMode.Online };
foreach (var r in PdfSignatureValidator.Validate(File.ReadAllBytes("signed.pdf"), options))
{
    if (r.Verdict == SignatureVerdict.Passed) Console.WriteLine($"{r.FieldName}: signed by {r.SignerName}");
    else Console.WriteLine($"{r.FieldName}: {r.Verdict} – {r.VerdictReason}");   // e.g. "Indeterminate – CertificateRevoked"
}
```

| `Verdict` | Meaning |
|---|---|
| `Passed` | the signature is intact; the document was not changed afterwards in a way the signature does not permit; the certificate chain leads to a trust anchor; no certificate of the chain was revoked or had expired at the time the signature provably existed, and the revocation status of the chain is known; no weak algorithm is used |
| `Failed` | the signature is proven invalid – also when a content time-stamp proves that it was made after its certificate was revoked or had expired |
| `Indeterminate` | the signature is not known to be invalid, but not every check could be completed: do not rely on it as it is |

`VerdictReason` says why a signature did not pass; the first reason found is reported, a reason for `Failed` before
the others. The corresponding sub-indication of ETSI EN 319 102-1 is in brackets.

| `VerdictReason` | `Verdict` | Meaning |
|---|---|---|
| `FormatFailure` | `Failed` | the signature cannot be read, or the byte range does not exclude exactly the signature value (FORMAT_FAILURE) |
| `IntegrityFailure` | `Failed` | the signed bytes were changed or the signature value is wrong (HASH_FAILURE, SIG_CRYPTO_FAILURE) |
| `DisallowedChanges` | `Failed` | the document was changed after signing in a way the signature does not permit, see [changes after signing](#changes-after-signing) |
| `CertificateNotYetValid` | `Failed` | the signature existed before its certificate became valid (NOT_YET_VALID) |
| `AlgorithmNotSupported` | `Indeterminate` | the algorithm cannot be verified here, for example ML-DSA with the .NET 8 or .NET Framework build |
| `SignerCertificateNotFound` | `Indeterminate` | the signature does not contain its certificate (NO_SIGNING_CERTIFICATE_FOUND) |
| `ChainNotChecked` | `Indeterminate` | `CheckCertificateChain` is off, so whoever made the certificate is unknown |
| `CertificateNotTrusted` | `Indeterminate` | the chain does not lead to the trust store or to `TrustedRoots` (NO_CERTIFICATE_CHAIN_FOUND) |
| `CertificateChainInvalid` | `Indeterminate` | another error of the chain, for example a time-stamping authority without the time-stamping purpose (CERTIFICATE_CHAIN_GENERAL_FAILURE, CHAIN_CONSTRAINTS_FAILURE) |
| `CertificateRevoked` | `Failed` | a trusted content time-stamp after the revocation of the signer certificate proves that the signature was made afterwards (REVOKED) |
| `CertificateExpired` | `Failed` | a trusted content time-stamp after the expiry of the signer certificate proves that the signature was made afterwards (EXPIRED) |
| `CertificateRevoked` | `Indeterminate` | otherwise: a certificate of the chain was revoked before the time the signature provably existed (REVOKED_NO_POE, REVOKED_CA_NO_POE) |
| `CertificateExpired` | `Indeterminate` | otherwise: a certificate of the chain had expired at that time (OUT_OF_BOUNDS_NO_POE) |
| `TimestampOrderFailure` | `Indeterminate` | the content time-stamp is later than the time-stamp that proves when the signature existed (TIMESTAMP_ORDER_FAILURE) |
| `RevocationUnknown` | `Indeterminate` | no revocation data cover that time, and the revocation mode did not obtain them either (TRY_LATER) |
| `WeakAlgorithm` | `Indeterminate` | SHA-1, MD5, MD2 or a short key, see [weak algorithms](#weak-algorithms) (CRYPTO_CONSTRAINTS_FAILURE_NO_POE) |

The time the signature provably existed is that of a trusted time-stamp – its own, or a later document time-stamp –
otherwise the time of validation (see [time of validation](#time-of-validation)). A signature can only pass with
`CheckCertificateChain` and a known revocation status of its chain: from validation data in the document (PAdES
B-LT and B-LTA) that were issued at or after that time or are valid until after it (their `nextUpdate`, the default
of ETSI EN 319 102-1), with [online revocation checking](#online-revocation-checking), or with
`X509RevocationMode.Offline` where the operating system has revocation data of the chain cached (not with the .NET
Framework build, see [Platforms](platforms.md#net-framework)). A signer certificate that is
itself a trust anchor needs no revocation data. With online checking, the answers of the responders come first; where
none answers – as for archived documents whose CA no longer exists – the validation data in the document count as
without it.

Where the verdict differs from ETSI EN 319 102-1:

- A revoked certificate gives `Failed` only where the revocation time is known – from the validation data in the
  document or from online checking through the revocation source. A revocation the operating system reports with
  `X509RevocationMode.Offline` gives `Indeterminate`.
- The algorithms of a content time-stamp are not checked: it can only make a signature fail, never pass, and it is
  covered by the signature.
- When an algorithm became weak is not taken into account: a weak algorithm gives `Indeterminate`, also when an
  archive time-stamp from before protects the signature.
- Changes after signing that are not permitted give `Failed`, as in Adobe Acrobat; ETSI EN 319 102-1 has no
  sub-indication for them, and EU DSS reports them as warnings with its default validation policy.
- No signature policy or formal validation policy is evaluated; the constraints are the ones described here.

As in ETSI EN 319 102-1, a signature time-stamp that is invalid is left out: the signature is checked without it.
`IsIntegrityValid` is false then and `Errors` says why, but the verdict does not fail because of it.

Some time-stamp tokens are encoded as PKCS #7 did, without the OCTET STRING around the TSTInfo that RFC 5652
requires – SignedCms of .NET Framework writes them so. miPDFlib uses such a time-stamp, as .NET reads it, and adds an
entry to `Warnings`: other validators, such as EU DSS, leave it out and see a lower PAdES level. A time-stamping
authority built on SignedCms of .NET Framework writes its tokens as RFC 5652 requires when it gets the TSTInfo in an
OCTET STRING as content.

Add what your application requires beyond that, such as a trusted time-stamp (`IsTimestampTrusted`), a minimum PAdES
level (`Level`) or the trust anchors of the EU trusted lists for qualified signatures
([signatures from EU trusted list CAs](#signatures-from-eu-trusted-list-cas)). miPDFlib does not evaluate the
qualification rules of eIDAS; for a legally binding validation use EU DSS as well.

### Weak algorithms

SHA-1, MD5 and MD2 digests, RSA and DSA keys under 2,048 bits and elliptic curve keys under 256 bits are no longer secure
for signatures (ETSI TS 119 312, BSI TR-02102-1): a forger may have been able to make such a signature. The validator
checks the signature, its time-stamp and document time-stamps; for each weak algorithm it sets `HasWeakAlgorithm` and
adds an entry to `Errors`, such as "The signature uses SHA-1, which is no longer secure for signatures".
`IsIntegrityValid` stays true when the signed bytes are intact – documents signed years ago can still be checked –
and `Verdict` is `Indeterminate` with the reason `WeakAlgorithm` ([accepting a signature](#accepting-a-signature)):

```csharp
foreach (var r in PdfSignatureValidator.Validate(File.ReadAllBytes("signed.pdf")))
    Console.WriteLine($"{r.FieldName}: {r.DigestAlgorithm} with {r.SignatureAlgorithm} ({r.KeySize} bits), weak={r.HasWeakAlgorithm}");
```

`Errors`, `Warnings` and `ToString()` write control characters and the characters that change the direction of text as
`\uXXXX`, so they can be logged as they are. `FieldName`, `SignerName`, `Reason` and `Location` are returned as the
document states them: escape them where you log them.

### Post-quantum cryptography

A cryptographically relevant quantum computer could break RSA, DSA, ECDSA and EdDSA (Shor's algorithm) and then forge
signatures made with them. Signatures keep their value if a document time-stamp with a post-quantum algorithm covers
them before that – the same way archive time-stamps (PAdES B-LTA) preserve signatures whose algorithms become weak.
For every signature and document time-stamp the validator reports whether it or its time-stamp uses such an algorithm
(`HasQuantumVulnerableAlgorithm`) and whether a later, intact document time-stamp with ML-DSA or SLH-DSA covers it
(`IsProtectedByQuantumSafeTimestamp`; with `CheckCertificateChain`, only one of a trusted authority).

`CheckQuantumSafety` lists what a quantum computer could break in a document – the inventory that migration plans to
post-quantum cryptography start with: signatures and time-stamps that are vulnerable and not protected, encryption for
certificates (RSA key transport or ECDH: a copy of the file could be decrypted later, "harvest now, decrypt later"),
and password encryption with AES-128 or RC4. Password encryption with AES-256 is not affected.

```csharp
using var doc = PdfDocument.Open("archive/contract.pdf");
foreach (var finding in doc.CheckQuantumSafety())
    Console.WriteLine(finding);
// Signature 'Signature1' uses RSA, which a quantum computer could break to forge it; a later document time-stamp
// with ML-DSA or SLH-DSA preserves it (as PAdES B-LTA does).
```

Signatures with **ML-DSA** (FIPS 204; ML-DSA-44, -65 and -87 as specified for CMS in RFC 9882) are verified by the
.NET 10 build of miPDFlib, with their certificate chains, time-stamps, OCSP responses and CRLs, where the operating
system supports ML-DSA: Windows with post-quantum cryptography in CNG, Linux with OpenSSL 3.5 or later (not macOS).
Elsewhere, and with the .NET 8 and .NET Framework builds, `Errors` says that the signature cannot be verified on
this platform.
SLH-DSA (FIPS 205) is recognized and reported as post-quantum, but not verified yet. Signatures made with ML-DSA by
miPDFlib, by .NET and by OpenSSL 3.5 are checked in the tests.

A document time-stamp from an authority that signs with ML-DSA – `PdfSigner.AddDocumentTimestamp(pdf, tsa)` with
its `HttpTimestampClient` – protects the existing signatures of a document already.

#### Signing with ML-DSA (experimental)

The .NET 10 build signs with ML-DSA-44, -65 and -87 on the same platforms: pass the certificate and its ML-DSA key
to `CertificateSigner`. The result is a PAdES signature (`ETSI.CAdES.detached`) whose CMS follows RFC 9882 – pure
ML-DSA over the signed attributes, SHA-512 as digest algorithm whatever `DigestAlgorithm` says. Time-stamps,
validation data and document time-stamps (B-T to B-LTA) are added as for RSA and ECDSA signatures, so a document can
be signed and archived with post-quantum algorithms only.

```csharp
#pragma warning disable MIPDF001, SYSLIB5006 // experimental: ML-DSA signing in miPDFlib, PKCS#8 import in .NET 10
using MLDsa key = MLDsa.ImportPkcs8PrivateKey(File.ReadAllBytes("signer-mldsa.p8"));
var signer = new CertificateSigner(certificate, key, chain);
var signed = PdfSigner.Sign(pdf, signer, new PdfSignatureOptions { TimestampClient = tsa });
```

The constructor is marked experimental (diagnostic `MIPDF001`): the PDF specification does not include ML-DSA yet –
the PDF Association agreed in 2025 to add ML-DSA and SLH-DSA – and Adobe Acrobat and most validators, the EU DSS
among them, do not verify such signatures so far; details may change when PDF specifies them. Use them for tests and
pilots, or in addition to a signature that recipients can verify today (a document can carry several signatures).
OpenSSL 3.5 and 4.0 verify the signatures miPDFlib makes. In .NET 10, importing ML-DSA keys from PKCS#8 and getting
them from a certificate (`GetMLDsaPrivateKey`) are experimental themselves (`SYSLIB5006`); both are stable from
.NET 11. An `IExternalSigner` for an HSM or a signing service implements `SignData`, which receives the signed
attributes instead of a hash; such signers make ML-DSA signatures with the .NET 8 and .NET Framework builds too.

### Time of validation

A certificate is checked at the time of validation, unless a trusted time-stamp proves that the signature existed
earlier – its own signature time-stamp, or a document time-stamp added after it (proof of existence, ETSI EN 319 102-1).
Then it is checked at the time of the time-stamp, so a signature stays valid after its certificate has expired.
`ValidationTime` tells which time was used. The signing time a signature states (`SigningTime`) is a claim of the
signer and proves nothing: whoever holds the key of an expired certificate could otherwise date a new signature back.

A time-stamp is trusted (`IsTimestampTrusted`) when the certificate of its authority chains to the trust anchors
and is meant for time-stamping (extended key usage `timeStamping`). Only trusted time-stamps count as proof and for
`Level` (B-T, B-LTA); a time-stamp of an authority that is not trusted is reported in `Errors`. With `TrustedRoots`,
add the roots of the time-stamping authorities you accept as well as those of the signers:

```csharp
var options = new SignatureValidationOptions { CheckCertificateChain = true };
options.TrustedRoots.Add(issuingCaFromTrustedList);   // signers
options.TrustedRoots.Add(timestampRoot);              // time-stamping authorities
```

Without `CheckCertificateChain`, the authorities are not checked: every cryptographically valid time-stamp counts for
`Level` and for the time of the revocation check. A [content time-stamp](#content-time-stamps) counts only with
`CheckCertificateChain` and a trusted authority (`IsContentTimestampTrusted`); its authority is checked at the time the
signature provably existed.

### Online revocation checking

With `RevocationMode = X509RevocationMode.Online`, the validator fetches OCSP responses (or else CRLs) for the
certificates of the chain, and issuer certificates the document lacks, through `SignatureValidationOptions.RevocationSource`.
The URLs come from the certificates of the document, so by default an `HttpRevocationSource` is used that connects
to public internet addresses only (see [long-term validation](#long-term-validation-pades-b-lt-and-b-lta)); for an
internal CA, set a source with `AllowPrivateNetworks` or `AllowedHosts`. Where no responder answers or the answer
cannot be verified, the [stored validation data](#revocation-status-from-the-stored-validation-data) of the document
are used: a revocation they show counts, and a good status if they cover the time the signature provably existed
(`ValidationTime`). A revoked
certificate, or one whose status cannot be obtained either way, makes `IsCertificateTrusted` false, and `Verdict`
`Indeterminate` with the reason `CertificateRevoked` or `RevocationUnknown`. The operating system never downloads anything for a
certificate of a document – in no revocation mode – so the chain is built from the certificates in the signature, in
the Document Security Store and in the trust store.

```csharp
var options = new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = X509RevocationMode.Online };
options.RevocationSource = new HttpRevocationSource { AllowedHosts = new[] { "ocsp.example-ca.com", "crl.example-ca.com" } };
```

### Signatures from EU trusted list CAs

EU trusted lists name the CA certificates that issue qualified certificates; these trust anchors are usually not
self-signed. Add them to `TrustedRoots`: the chain is trusted when it reaches one of them, the part above it is not
evaluated.

```csharp
var options = new SignatureValidationOptions { CheckCertificateChain = true };
options.TrustedRoots.Add(issuingCaFromTrustedList);     // X509Certificate2 from the trusted list
var results = PdfSignatureValidator.Validate(File.ReadAllBytes("qualified.pdf"), options);

// CA certificates often do not name where their issuer can be downloaded (no AIA "CA Issuers"):
// pass the root, so that the validation data for the CA certificate is complete
var ltvOptions = new LtvOptions();
ltvOptions.AdditionalCertificates.Add(root);
var ltv = PdfLtv.AddValidationData(File.ReadAllBytes("qualified.pdf"), ltvOptions);
```

Tested with a qualified signature from a CA of the Austrian trusted list, created with another application: it is
validated as trusted, and stays valid after adding B-LT and B-LTA data, filling a form field and adding a second
signature with miPDFlib.

### Revocation status from the stored validation data

```csharp
foreach (var r in PdfSignatureValidator.Validate(File.ReadAllBytes("signed-lt.pdf")))
{
    Console.WriteLine($"{r.FieldName}: {r.Revocation}");                       // Good, Revoked, Unknown – null without data
    foreach (var c in r.RevocationDetails)
        Console.WriteLine($"  {c.Certificate.Subject}: {c.Status} via {c.Source}, issued {c.IssuedAt}, fresh={c.IsFresh}");
}
```

The validator evaluates the OCSP responses and CRLs of the Document Security Store and of the
`adbe-revocationInfoArchival` signature attribute – offline, without contacting any service:

- Every certificate of the signer's chain is checked up to a self-signed root or a certificate in `TrustedRoots`. For
  document time-stamps, the chain of the time-stamping authority is checked.
- Only validly signed revocation data counts: CRLs signed by the issuer, OCSP responses signed by the issuer or by
  a responder certificate the issuer authorised (extended key usage OCSP signing). Everything else is ignored, and
  the certificate is `Unknown`.
- The decisive time is the verified signature time-stamp, otherwise the earliest later document time-stamp,
  otherwise the time of validation – the claimed signing time (`/M`) is not trusted. A revocation *after* that time
  keeps the status `Good` (`RevocationTime` shows when it happened); a revocation at or before it gives `Revoked`.
- `IsFresh` tells whether the evidence was issued after the time of signing, i.e. whether it proves the status *at*
  that time. Right after signing this is usually false: OCSP responders and CRLs publish data that is hours or
  days old. For archiving, add the validation data again after a grace period (for example a day later with
  `PdfLtv.AddValidationData` or `MakeLta`).
- `IsIntegrityValid` is not affected. `Verdict` takes the revocation status into account: a signature passes only if
  the evidence for every certificate covers the decisive time – issued at or after it, or with a `nextUpdate` after
  it – and is `Indeterminate` with the reason `CertificateRevoked` if a certificate was revoked before it (see
  [accepting a signature](#accepting-a-signature)). For online checking, see
  [online revocation checking](#online-revocation-checking).
- With `CheckCertificateChain`, only time-stamps of trusted authorities count for the decisive time (see
  [time of validation](#time-of-validation)).
- Tested with real DigiCert OCSP responses and CRLs (time-stamping chain with three certificates).

### Changes after signing

A signature that does not cover the whole file (`CoversWholeDocument` false) was followed by incremental updates.
The signed bytes stay intact, so `IsIntegrityValid` is still true; `ChangesAfterSigning` lists what the later
revisions changed, and whether each change is permitted. A change that is not permitted makes `HasDisallowedChanges`
true and `Verdict` `Failed` with the reason `DisallowedChanges`:

```csharp
foreach (var r in PdfSignatureValidator.Validate(File.ReadAllBytes("signed-and-filled.pdf")))
{
    Console.WriteLine($"{r.FieldName}: disallowed changes = {r.HasDisallowedChanges}");
    foreach (var change in r.ChangesAfterSigning)
        Console.WriteLine($"  {change}");   // e.g. "FormFill: field 'name': value changed"
                                            //      "PageContent: page 1: content changed (not permitted)"
}
```

The validator compares the signed revision with the file object by object and assigns each changed object to the
part of the document it belongs to:

| Kind | Changes | Permitted |
|---|---|---|
| `ValidationData`, `DocumentTimestamp`, `Metadata` | Document Security Store, document time-stamps, document information and XMP | always |
| `Signature`, `FormFill`, `Structure` | signing, new signature fields, field values and appearances, tags | from certification level `FormFilling`, and without certification – except the changes below |
| `Annotation` | comments, markup, stamps added, changed or removed | at `FormFillingAndAnnotations`, and without certification – except the changes below |
| `FormFields`, `PageContent`, `Pages`, `Other` | other form fields added or removed, properties of form fields changed, page content and resources, pages added or removed, embedded files, actions, permissions, ... | never |

Some changes of a permitted kind can cover the signed content, and are not permitted at any level:

- a change of a signature field that was signed already (its appearance, position or flags – the "shadow" attacks
  replace the appearance of a signed field with one that hides the page), and a change of the position or visibility
  of any signature field;
- after a certification: a new signature field, or a new free-text, stamp or redaction annotation, whose rectangle
  covers text or images of the page as it was signed (the "sneaky signature" and "evil annotation" attacks); in an
  empty part of the page they are permitted;
- a change of the properties of a form field other than its value and appearance – for example its tool tip, its
  flags (read-only) or its position (`FormFields`); Adobe Acrobat reports such a change as well.

Changes that are permitted can still change what a viewer shows: after a signature without certification, a new
comment may be placed anywhere on the page. `HasDisallowedChanges = false` therefore means that the document was
changed only in the ways the signer permitted, not that every page looks as it did; `GetSignedRevision` returns
the signed version for comparison. With miPDFlib.Rendering the pages can be compared as a viewer shows them:

```csharp
byte[] pdf = File.ReadAllBytes("signed.pdf");
using var current = PdfDocument.Open(pdf);
foreach (var r in PdfSignatureValidator.Validate(pdf).Where(r => !r.CoversWholeDocument))
{
    using var signed = PdfDocument.Open(PdfSignatureValidator.GetSignedRevision(pdf, r));
    if (current.PageCount != signed.PageCount)
        Console.WriteLine($"{r.FieldName}: {signed.PageCount} pages signed, {current.PageCount} now");
    for (int i = 1; i <= Math.Min(signed.PageCount, current.PageCount); i++)
        if (!PdfRenderer.Render(signed.GetPage(i)).Rgba.AsSpan().SequenceEqual(PdfRenderer.Render(current.GetPage(i)).Rgba))
            Console.WriteLine($"{r.FieldName}: page {i} looks different from the signed version");
}
```

A comment added after signing (permitted) is reported this way, and so is the appearance of a later visible
signature; show the differing pages side by side to a person who decides whether they matter.

The certification level is the DocMDP level of the certification signature (`CertificationLevel`). Without
certification, the changes that do not alter the signed content are permitted – page content changes after a
signature are reported as not permitted, so that content added later (for example to imitate signed content) does
not go unnoticed. Changes of locked fields (`FieldLock`) are not permitted at any level. `HasDisallowedChanges` is
true if a change is not permitted or a locked field was modified; Adobe Acrobat and EU DSS then report the signature
as invalid or the document as modified. Tested with documents signed by miPDFlib and by other applications
(PDF-Over/PDF-AS), and compared with EU DSS: the same changes are reported there as permitted or not. EU DSS
classifies changes of form fields that it reaches through the structure tree of a tagged document as "undefined"
and warns about them, even when they belong to signing or form filling.

## Standards and verification

- PAdES baseline B-B / B-T (ETSI EN 319 142-1): `ETSI.CAdES.detached`, signing-certificate-v2,
  no signing-time attribute, claimed time in `/M`, signature time-stamp as unsigned attribute.
- Verified independently with OpenSSL (`openssl cms -verify` over the extracted byte ranges).
- Validated with EU DSS: RSA PKCS#1 v1.5 and RSASSA-PSS (SHA-256/512, also deferred and with
  a PSS-issued certificate), ECDSA P-256/P-384/P-521 and Brainpool P256r1/P384r1/P512r1 (incl. raw deferred
  signature values), multiple
  signatures with certification, PKCS#7, ink appearances are cryptographically intact and valid; DSS classifies
  the output as PAdES-BASELINE-B / -T / -LT / -LTA and accepts the embedded OCSP responses and CRLs. For B-LT,
  every certificate of the chain needs revocation data – private CAs must publish a CRL/OCSP or provide it via
  a custom `IRevocationSource`.
- PAdES B-LT / B-LTA: DSS with certificates, OCSP responses and CRLs, document time-stamps.
- Field locks: EU DSS reads the /SigFieldLock and FieldMDP dictionaries (action and field list) and accepts them; Adobe
  Acrobat keeps the signature valid when an unlocked field is filled and reports it as invalid when a locked field is changed.
- Not yet supported: /P in field locks (PDF 2.0), legacy `adbe.x509.rsa_sha1` creation, a visual comparison of the
  pages before and after the changes (EU DSS compares renderings).
