# How to replace iText with an Apache-2.0 library in .NET

iText for .NET is mature and powerful, but licensed under the AGPLv3 or a commercial licence: an application that
uses it under the AGPL and is distributed or offered over a network must publish its own source code. For a closed
product that means a commercial licence. [miPDFlib](https://github.com/Mibuw/miPDFlib) is an alternative under the
Apache-2.0 licence – free in closed commercial products, without revenue limits or licence keys – for the typical
iText tasks: forms, digital signatures (PAdES) and their verification, text extraction, merging, stamping, redaction
and PDF/A.

This how-to shows the most common tasks side by side. The complete API mapping is in the
[migration guide](../MIGRATION.md); an honest comparison of the libraries is in [COMPARISON.md](../COMPARISON.md).

```bash
dotnet remove package itext            # and itext.bouncy-castle-adapter, itext7.* packages
dotnet add package miPDFlib
```

## Differences to keep in mind

- **One document class:** iText separates `PdfReader` and `PdfWriter`; miPDFlib has `PdfDocument.Create()` and
  `PdfDocument.Open(..)`, saved with `Save(..)` or `ToArray()` – as often as needed.
- **Incremental saving:** iText's append mode (`StampingProperties.UseAppendMode()`) is
  `new PdfSaveOptions { Incremental = true }`. Signing is always incremental.
- **No BouncyCastle:** signatures use the CMS support in .NET; the `itext.bouncy-castle-adapter` package and the
  BouncyCastle key wrappers are no longer needed. Keys come as `X509Certificate2` or through `IExternalSigner`.
- **Coordinates:** both use points with the origin at the bottom left, so rectangles can be taken over unchanged.
- **Font size:** passed per call (`DrawText(text, font, size, ..)`); font objects are size-independent.

## Fill and flatten a form

```csharp
// iText: PdfAcroForm.GetAcroForm(pdf, true) -> GetField("name").SetValue(..) -> FlattenFields()
using var doc = PdfDocument.Open("application.pdf");
var form = doc.GetForm()!;
form.SetValue("name", "Erika Mustermann");
form.GetField<PdfCheckBox>("accepted")!.IsChecked = true;
form.Flatten();
doc.Save("application-filled.pdf");
```

## Add a stamp without breaking existing signatures

```csharp
// iText: new PdfDocument(reader, writer, new StampingProperties().UseAppendMode()) + PdfCanvas
using var doc = PdfDocument.Open("signed.pdf");
using (var canvas = doc.GetPage(1).GetCanvas())
    canvas.DrawText("Received 2026-11-02", PdfStandardFont.HelveticaBold, 10, 400, 800, PdfColor.Red);
doc.Save("signed-stamped.pdf", new PdfSaveOptions { Incremental = true });
```

The original bytes stay untouched; the change is appended as a new revision.

## Sign with PAdES and a time-stamp

```csharp
// iText: PdfSigner + IExternalSignature (PrivateKeySignature with BouncyCastle key) + TSAClientBouncyCastle
byte[] signed = PdfSigner.Sign(File.ReadAllBytes("contract.pdf"), CertificateSigner.FromPfx("signer.pfx", "password"),
    new PdfSignatureOptions
    {
        Reason = "Approved",
        Rectangle = new PdfRectangle(350, 50, 550, 110),
        TimestampClient = new HttpTimestampClient("http://timestamp.digicert.com"),
    });
byte[] archived = PdfLtv.MakeLta(signed, new HttpTimestampClient("http://timestamp.digicert.com")).Pdf;   // B-LTA
```

HSM and cloud signers implement `IExternalSigner` (the counterpart of iText's `IExternalSignature`); deferred
signing (`IExternalSignatureContainer` + `SignDeferred`) is `PdfSigner.PrepareExternalSignature` +
`CompleteExternalSignature`. Details: [How to sign a PDF with PAdES in .NET](sign-pdf-pades-dotnet.md).

## Verify signatures

```csharp
// iText: SignatureUtil.ReadSignatureData(name).VerifySignatureIntegrityAndAuthenticity() + certificate verification
var options = new SignatureValidationOptions { CheckCertificateChain = true };   // system trust store, or TrustedRoots
foreach (var result in PdfSignatureValidator.Validate(File.ReadAllBytes("contract-signed.pdf"), options))
    Console.WriteLine($"{result.FieldName}: {result.Verdict} ({result.VerdictReason}), integrity {result.IsIntegrityValid}, " +
                      $"trusted {result.IsCertificateTrusted}, whole document {result.CoversWholeDocument}, " +
                      $"disallowed changes {result.HasDisallowedChanges}, weak algorithm {result.HasWeakAlgorithm}");
```

`Verdict` (from 1.9.0) combines the checks into one result after ETSI EN 319 102-1: `Passed`, `Failed` or
`Indeterminate`, with the reason in `VerdictReason` – see [Accepting a signature](../guide/signatures.md#accepting-a-signature).

The certificates are checked at the time of validation unless a time-stamp of a trusted authority proves that the
signature is older; the signing time a signature states is not used. Changes made after signing are listed in
`ChangesAfterSigning` and checked against what the signature or certification permits. `HasWeakAlgorithm` reports
SHA-1, MD5 and keys that are too short. Nothing is downloaded for the certificates of the document unless online
revocation checking is switched on. Details:
[Verifying signatures](../guide/signatures.md#verifying-signatures).

## Redact text

```csharp
// iText pdfSweep: PdfCleaner.AutoSweepCleanUp(pdf, new RegexBasedCleanupStrategy(..))
using var doc = PdfDocument.Open("contract.pdf");
var result = doc.RedactText(new Regex(@"AT\d{2}(?: ?\d{4}){4}"));   // IBANs
Console.WriteLine(result);                                            // what was removed
doc.Save("contract-redacted.pdf");
```

The text is removed from the page content, not only covered; comments and form fields that contain it are removed,
the texts of the tags are cleared, and from 1.9.0 it is replaced in bookmarks and metadata. Areas are redacted with
`page.Redact(..)`; `doc.RemoveHiddenInformation()` (from 1.9.0) removes metadata, attachments, hidden layers and other information
the pages do not show. Details: [Redaction](../guide/redaction.md).

## Extract text

```csharp
// iText: PdfTextExtractor.GetTextFromPage(pdf.GetPage(1))
using var doc = PdfDocument.Open("report.pdf");
string text = doc.GetPage(1).ExtractText();
var hits = doc.GetPage(1).FindText("Total");          // positions of a search term
// for a language model: only the text a reader sees, without white, tiny or covered text
string forModel = doc.GetPage(1).ExtractText(new TextExtractionOptions { VisibleTextOnly = true });
```

## Merge documents

```csharp
// iText: new PdfMerger(pdf).Merge(source, 1, source.GetNumberOfPages())
using var merged = PdfDocument.Merge("cover.pdf", "report.pdf", "appendix.pdf");
merged.Save("complete.pdf");
```

## What miPDFlib does not do

HTML to PDF (iText pdfHTML) and OCR are not part of miPDFlib; the
[migration guide](../MIGRATION.md#not-yet-covered-by-mipdflib) lists alternatives. Rendering pages to images is in the
separate package miPDFlib.Rendering ([Rendering](../guide/rendering.md)). Office documents can be converted
with LibreOffice via Gotenberg (see the [README](https://github.com/Mibuw/miPDFlib#office-documents-word-excel-powerpoint)).

## Checklist

1. Replace the packages and namespaces (`MiPdf`, `MiPdf.Forms`, `MiPdf.Signatures`, ..).
2. Map the APIs with the [migration guide](../MIGRATION.md).
3. Remove BouncyCastle code that only served iText (key wrappers, `Pkcs12Store`).
4. Run your tests with your own documents – especially forms and documents with existing signatures.
5. Check signed output with an EU DSS based validator and PDF/A output with [veraPDF](https://verapdf.org).
6. Keep the Apache-2.0 `LICENSE` and `NOTICE` when you redistribute miPDFlib.
