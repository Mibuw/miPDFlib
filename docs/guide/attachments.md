# Attachments and e-invoices (ZUGFeRD / Factur-X)

## Embedded files

```csharp
doc.AddAttachment("data.csv", bytes, "text/csv", "Raw data", AttachmentRelationship.Data);

foreach (var a in doc.Attachments)
    Console.WriteLine($"{a.FileName} {a.MimeType} {a.Size} {a.Relationship}");
byte[] content = doc.GetAttachment("data.csv")!.GetData();

doc.RemoveAttachment("data.csv");
```

Attachments are stored in the `EmbeddedFiles` name tree with MIME type, size, MD5 checksum and dates, and listed
as associated files (`/AF`) with an `/AFRelationship` – as required by PDF/A-3. `CheckPdfA(PdfA3B)` reports
attachments without these entries. PDF/A-4f and PDF/A-4e (PDF 2.0) allow arbitrary attachments as well; PDF/A-1,
PDF/A-2 and PDF/A-4 do not.

### Saving attachments of documents you did not create

`FileName` is the name as the document states it. In a document from an untrusted source it can contain directories,
`..`, an absolute path, control characters, or the right-to-left override (U+202E), which makes a name ending in
`.exe` look like one ending in `.pdf`. Never use it as a path; save under `SafeFileName`:

```csharp
foreach (var a in doc.Attachments)
{
    string path = Path.Combine(targetDirectory, a.SafeFileName);   // e.g. "../../evil.exe" becomes "evil.exe"
    if (!File.Exists(path)) File.WriteAllBytes(path, a.GetData());
}
```

`SafeFileName` keeps only the part after the last `/` or `\`, replaces control and direction characters and the
characters `<>:"|?*` with `_`, removes leading and trailing dots and spaces, prefixes Windows device names (CON, NUL,
COM1, ...) with `_`, shortens the name to 255 bytes in UTF-8 keeping the extension, and returns "attachment" if
nothing is left. Two attachments can still have the same name, and the MIME type and the content are as untrusted as
the name.

## ZUGFeRD 2.x / Factur-X hybrid invoices

```csharp
using var pdf = PdfDocument.Create();
pdf.Info.Title = "Invoice 2026-0042";
// render the invoice with embedded fonts (PdfTrueTypeFont) – required for PDF/A
FacturX.Attach(pdf, File.ReadAllBytes("factur-x.xml"), FacturXProfile.EN16931);
pdf.Save("invoice.pdf");
```

`FacturX.Attach`

- switches the document to PDF/A-3b (unless a PDF/A-3 level – 3a, 3b or 3u – is already set),
- embeds the XML as `factur-x.xml` (`xrechnung.xml` for the XRechnung profile) with MIME type `text/xml` and
  `/AFRelationship /Alternative` (`/Data` for MINIMUM and BASIC WL),
- writes the Factur-X XMP extension schema (`fx:DocumentType`, `DocumentFileName`, `Version`, `ConformanceLevel`)
  including the PDF/A extension schema declaration,
- rejects XML that is not well-formed (DTDs are not processed),
- rejects a profile that contradicts the guideline ID in the XML (BT-24), for example `FacturXProfile.EN16931` for an
  XML that declares `urn:factur-x.eu:1p0:minimum`. `FacturX.DetectProfile(xml)` returns the declared profile.

Reading: `FacturX.GetInvoiceXml(doc)` returns the XML (also `zugferd-invoice.xml` of ZUGFeRD 2.0 and
`ZUGFeRD-invoice.xml` of 1.0), `FacturX.GetProfile(doc)` the profile the XMP metadata declare – for Factur-X and
ZUGFeRD 2.1 and later, and for ZUGFeRD 2.0 and 1.0, whose metadata have their own namespaces (the 1.0 level COMFORT
gives `EN16931`). The profile the XML declares is `FacturX.DetectProfile(FacturX.GetInvoiceXml(doc)!)`, of
ZUGFeRD 1.0 too. Creating the CII XML itself (invoice content) is up to the application. The PDF/A-3b output is
validated with veraPDF; check the XML with a ZUGFeRD/XRechnung validator (e.g. Mustang, KoSIT validator).

CI reads every invoice of the [ZUGFeRD corpus](https://github.com/ZUGFeRD/corpus) – ZUGFeRD 1.0, 2.0, 2.1 /
Factur-X and XRechnung, every profile – saves it again and signs it, and compares the profiles and the findings of
`CheckConsistency` with the expected ones. It creates an invoice of every profile and has
[Mustang](https://www.mustangproject.org/) validate them, also signed, and signed invoices of ZUGFeRD 1.0 and 2.0
([`tests/MiPdf.EInvoice`](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.EInvoice)).

### Blazor WebAssembly

Use `pdf.ToArray()` and `PdfDocument.Open(byte[])` to save and reopen PDFs in browser memory. For a hybrid
invoice, load fonts with `PdfTrueTypeFont.FromBytes` and pass the CII XML bytes directly to `FacturX.Attach`.
No JavaScript interop or extra configuration is required.

New file identifiers use 16 random bytes. Embedded files and file attachment annotations keep their MD5
checksums. In the browser miPDFlib computes them in managed code following [RFC 1321](https://www.rfc-editor.org/rfc/rfc1321).
Other platforms use .NET's MD5 implementation. Encryption and digital signatures still depend on platform
cryptography support.

### Does the visible invoice match the XML?

```csharp
using var doc = PdfDocument.Open("incoming.pdf");
foreach (var finding in FacturX.CheckConsistency(doc))
    Console.WriteLine(finding);   // Payment account identifier (IBAN) (BT-84) "DE02…" was not found in the visible invoice.
```

`CheckConsistency` looks for the key values of the XML in the visible text:

| Business term | Value | Also found as |
|---|---|---|
| BT-1, BT-2 | invoice number, issue date | written dates ("2. November 2026", "November 2, 2026") |
| BT-9 | payment due date | a term in days from the issue date ("zahlbar innerhalb von 14 Tagen", "net 14 days", "14 jours") |
| BT-10 | buyer reference (the Leitweg-ID of an XRechnung) | |
| BT-27, BT-44 | seller and buyer name | a name of several lines if each line appears ("Herrn" and "Name: Max Mustermann") |
| BT-31, BT-32 | seller VAT identifier and tax number | grouped ("DE 123 456 789"); one of the two is enough |
| BT-83 | payment reference | |
| BT-84, BT-86 | IBAN and BIC of the payee | grouped IBAN; BIC with or without the branch code XXX |
| BT-109, BT-110, BT-112, BT-115 | totals | German, English and Swiss notation ("1.190,00", "1,190.00", "1'190.00"); the total VAT also as the VAT amounts of the rates that add up to it |

A German invoice may state the tax number instead of the VAT identifier (§ 14 (4) UStG), so the two are reported
only if neither appears. The buyer's account debited by direct debit (BT-91) is not checked: invoices show it masked.

It is a plausibility check, not a validation: a PDF has no semantic structure, so a value counts as found wherever it
appears. For incoming invoices the XML is legally binding – a value that is missing or different in the PDF, such as
another IBAN or payment reference, is a reason to look closer. Scanned invoices without a text layer report every value.
