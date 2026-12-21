<p align="center">
  <img src="https://raw.githubusercontent.com/Mibuw/miPDFlib/main/assets/miPDFlib_logo.png" width="140" alt="miPDFlib logo">
</p>

<h1 align="center">miPDFlib</h1>

<p align="center">
  <strong>Open-source PDF library for .NET – create, edit, sign and validate PDFs without native dependencies.</strong>
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/miPDFlib/"><img src="https://img.shields.io/nuget/v/miPDFlib.svg" alt="NuGet"></a>
  <a href="https://www.nuget.org/packages/miPDFlib/"><img src="https://img.shields.io/nuget/dt/miPDFlib.svg" alt="NuGet downloads"></a>
  <a href="https://www.nuget.org/packages/miPDFlib.Rendering/"><img src="https://img.shields.io/nuget/dt/miPDFlib.Rendering.svg?label=Rendering%20downloads" alt="miPDFlib.Rendering downloads"></a>
  <a href="https://www.nuget.org/packages/miPDFlib.PostScript/"><img src="https://img.shields.io/nuget/dt/miPDFlib.PostScript.svg?label=PostScript%20downloads" alt="miPDFlib.PostScript downloads"></a>
  <a href="https://github.com/Mibuw/miPDFlib/blob/main/LICENSE"><img src="https://img.shields.io/badge/License-Apache_2.0-blue.svg" alt="License"></a>
  <a href="https://github.com/Mibuw/miPDFlib/actions/workflows/ci.yml"><img src="https://github.com/Mibuw/miPDFlib/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://www.bestpractices.dev/projects/17665"><img src="https://www.bestpractices.dev/projects/17665/badge" alt="OpenSSF Best Practices"></a>
  <a href="https://www.bestpractices.dev/projects/17665"><img src="https://www.bestpractices.dev/projects/17665/baseline" alt="OpenSSF Baseline"></a>
  <img src="https://img.shields.io/badge/.NET-8.0_%7C_10.0_%7C_Framework_4.7.2%2B-512BD4?logo=dotnet&logoColor=white" alt=".NET 8 | 10 | Framework 4.7.2+">
</p>

**On NuGet:** `dotnet add package miPDFlib` – optional packages: `miPDFlib.Rendering` (pages to images) and
`miPDFlib.PostScript` (PostScript and EPS to PDF)

An open-source (Apache-2.0) PDF library for .NET 8 / .NET 10 and .NET Framework 4.7.2+ – pure managed code, no
native dependencies.
Create, read, modify, merge, fill forms, extract text, encrypt and digitally sign (PAdES) PDF documents.

**Why miPDFlib?**

- **Apache-2.0:** free in closed commercial products – no AGPL obligations, no revenue limits, no licence key.
- **eIDAS-ready signatures:** PAdES B-B to B-LTA, HSM/cloud signers and two-step signing, built on .NET cryptography
  without BouncyCastle.
- **Archiving, print and e-invoices:** PDF/A, PDF/UA, PDF/X and ZUGFeRD / Factur-X / XRechnung hybrid invoices.
- **.NET Framework and Mono too:** the same features on .NET Framework 4.7.2 and later, tested on .NET Framework 4.8,
  and on Mono, tested on Mono 6.12 (where signing with ECDSA and RSASSA-PSS needs an external signer) – see
  [Platforms](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/platforms.md).
- **Coming from iText or Syncfusion?** See the [comparison](https://github.com/Mibuw/miPDFlib/blob/main/docs/COMPARISON.md) (also with
  PDFBox, PdfPig, PDFsharp/MigraDoc, QuestPDF and OfficeIMO) and the [migration guide](https://github.com/Mibuw/miPDFlib/blob/main/docs/MIGRATION.md).

> Status: **1.11.1** (stable) – all planned feature areas are implemented and tested (2225 unit tests, real-world
> corpus checks with Ghostscript/OpenSSL, every PDF/A and PDF/UA level validated with veraPDF in CI on every push). See [docs/PROGRESS.md](https://github.com/Mibuw/miPDFlib/blob/main/docs/PROGRESS.md).

### New in 1.11

- **.NET Framework and Mono** – all three packages are also built for .NET Standard 2.0 and run on .NET Framework
  4.7.2 and later and on Mono with the features of the .NET 8 build. CI runs the unit tests on .NET Framework 4.8 and
  on Mono 6.12, and the PDF/A, PDF/UA, signature and e-invoice checks and the nightly fuzzer on Mono too; see
  [Platforms](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/platforms.md). The .NET 8 and .NET 10 builds
  have no new dependencies.
- **`ExternalSigner`** – a base class for HSM, smart card and cloud signers that implements the optional members of
  `IExternalSigner`; on .NET Framework interfaces have no default implementations.
- **Validation warnings** – `SignatureValidationResult.Warnings` lists what the validation accepted but other
  validators may judge differently, such as a time-stamp token encoded as PKCS #7.
- **Unicode 16.0 on every platform**, and the fixes that the tests of the new build found: AES strings of 16 to 31
  bytes and certificate encryption with EC keys with .NET 8, unpaired surrogates in text and names.
- **Redaction of nested forms** (1.11.1) – redaction reads forms sixteen levels deep, as the renderer draws them, and
  `RemoveHiddenInformation` removes the hidden layers inside forms (F-27 and F-28 of the security audit).

### New in 1.10

- **Attachments encrypted apart** – documents whose embedded files only are encrypted (`/EFF`; in Acrobat "Encrypt
  only file attachments") open without a password, `EncryptEmbeddedFilesOnly` writes them, and the attachments that
  Acrobat encrypts with AES-128 open with their data.
- **Fixes found by new kinds of tests** – a regression corpus of 37 PDF files written without miPDFlib, property-based
  tests of whole documents and mutation testing found bugs in the repair of files, the Symbol font, the reading of
  numbers, RC4 encryption, the TIFF predictor, Type 1 and CFF fonts and the ZapfDingbats widths, all fixed;
  [How miPDFlib is tested](https://github.com/Mibuw/miPDFlib/blob/main/docs/TESTING.md) describes all tests.
- **Font diagnostics of the PostScript conversion** – fonts it replaces, leaves out of `charpath` or cannot write.
- **E-invoices in the web API sample** – `POST /invoices?format=zugferd` creates a ZUGFeRD / Factur-X invoice from
  JSON, `POST /einvoices/check` checks an uploaded one.

### New in 1.9

- **Redaction outside the pages** – `RedactText` also replaces or removes the text in bookmarks, metadata, page labels,
  layer names, attachments, XFA data and signatures; `RemoveHiddenInformation` removes what the pages do not show
  (metadata, attachments, active content, hidden layers, content outside the crop box, private data, thumbnails).
- **Overall verdict of a signature** – `Verdict` (`Passed`, `Failed`, `Indeterminate`) and `VerdictReason` after
  ETSI EN 319 102-1; online revocation checking falls back on the validation data stored in the document.
- **Content time-stamps** – a time-stamp of the document taken before signing; a signature it proves to be made after
  its certificate was revoked or had expired fails.
- **Signing keeps every PDF/A level conforming** – invisible signatures and document time-stamps in PDF/A-1 too;
  signing or redacting a PDF/A, PDF/UA or PDF/X document with text in a font that is not embedded throws.
- **Blazor WebAssembly and incoming e-invoices** (1.9.1) – saving and attachments work in the browser;
  `CheckConsistency` also compares the due date, the Leitweg-ID, the payment reference and the BIC with the visible
  invoice, and `GetProfile` reads the profile of every ZUGFeRD version; since 1.9.2 CI checks them with the 125
  invoices of the ZUGFeRD corpus.

### New in 1.8

- **Security audit completed** (1.7.1, 1.7.2, 1.8.0) – an audit against OWASP ASVS and the published attacks on PDF
  processing and PDF signatures, with every finding and its status published in the
  [security audit](https://github.com/Mibuw/miPDFlib/blob/main/docs/SECURITY-AUDIT.md); all findings are fixed. 1.8.0
  limits time and memory by default – rendering, text, path and image extraction and redaction give up a page after 60
  seconds, and documents built to exhaust the memory are refused – removes active content from converted PostScript,
  leaves out text a reader cannot see for language models (`TextExtractionOptions.VisibleTextOnly`), reports weak
  signature algorithms and removes active content from untrusted documents on request (`RemoveActiveContent`).
- Nightly fuzzing of the library with mutated documents, CodeQL and OpenSSF Scorecard.
- **Verifiable packages** (1.8.1) – every package of a release has a build provenance attestation of the release
  workflow (`gh attestation verify`). Property-based tests with FsCheck found one bug, fixed in 1.8.1: real numbers
  of 10^15 and more lost digits when written.
- **PDF/A level A, PDF/A-4e and PDF/X** (1.8.2) – tagged archive documents (PDF/A-1a, 2a and 3a), PDF/A-4e for
  engineering documents, and print-ready PDF/X-1a, X-3 and X-4 with the printing condition as output intent and
  `PdfXChecker`.
- **Post-quantum cryptography** (1.8.2) – `CheckQuantumSafety` lists what a quantum computer could break in a
  document, ML-DSA signatures are validated with .NET 10, and signing with ML-DSA is available as an experimental
  feature (see the [signature guide](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/signatures.md#post-quantum-cryptography)).

### New in 1.7

- **Security audit** (1.7.1, 1.7.2) – 1.7.1 fixes three ways a crafted document could end the process; 1.7.2 fixes
  excessive time and memory use, checks certificates at a time proven by a trusted time-stamp, no longer lets the
  operating system fetch URLs from signatures, reports changes after signing that cover the signed content, and
  redacts the logical structure, comments and form fields too.
- **Signatures as Adobe Acrobat expects them** (1.7.0) – a visible signature with an image no longer makes Acrobat
  report "Error during signature verification. Expected a dict object.": the appearance is built of the layers
  Acrobat uses for its own. A further signature in a tagged document changes nothing but what belongs to it, so that Acrobat
  lists no other change under the earlier signatures and keeps them valid (`PdfSignatureOptions.Tagging`, see the
  [signature guide](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/signatures.md#several-signatures-in-tagged-documents)).
- Since 1.6.0: a time limit and cancellation for rendering (`PdfRenderOptions.Timeout`, `CancellationToken`), for
  documents from untrusted sources whose pages can be built to take hours.
- Since 1.5: rendering two to five times as fast and hardened by a stress test with about 170,000 mutated documents;
  Markdown export with bold, italic and struck-out words and links; the vector graphics of a page
  (`PdfGraphicsExtractor.ExtractPaths`); export to PAGE XML; ink boxes of letters (`TextLetter.InkBounds`).
- Since 1.4.0: reading order across columns, layout analysis with headings, lists and tables down to their cells.

See the [text extraction guide](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/text-extraction.md).

All changes: [CHANGELOG](https://github.com/Mibuw/miPDFlib/blob/main/CHANGELOG.md).

## Features

| Area | Highlights |
|---|---|
| **Core** | tolerant parser (xref tables/streams, object streams, automatic repair), lazy loading, full and **incremental** saving, compact output with object streams, files of any size read from disk on demand instead of into memory (`ReadFromFile`, always above 2 GB); **diagnostics** for tolerated problems in damaged files |
| **Creating content** | canvas (paths, colors RGB/CMYK/gray, transparency, transformations), standard 14 fonts, **TrueType/OpenType embedding with subsetting** (full Unicode), JPEG/PNG images incl. alpha |
| **Layout** | paragraphs with mixed formatting, justification, kerning and hyphenation; Arabic, Hebrew and other right-to-left text (shaping, bidi), Indic scripts (Devanagari, Bengali, Tamil, ...), optional ligatures; lists (nested, numbered); tables with repeated headers, column and row spans and rows split across pages; images, barcodes, automatic page breaks, header/footer with "page x of y" |
| **Manipulation** | merge, split, import/reorder/rotate/delete pages, page templates (letterheads), watermarks, bookmarks, links, **layers** (optional content), **annotations** (highlight/underline/strike-out, free text, stamps, ink, shapes, file attachments, flattening), removing active content (JavaScript, actions, XFA) from untrusted documents |
| **Redaction** | true removal of text, image pixels, vector graphics, annotations and form fields in areas, by text or regular expression, including the texts of the tags, bookmarks, metadata and attachment names; removal of hidden information (metadata, attachments, hidden layers, cropped content) |
| **Text extraction** | reading order, rotated text, ToUnicode/encodings/glyph names, words, lines and letters with positions, ink boxes, fonts and colors, **layout analysis** (headings, paragraphs, lists, tables with their cells from rules and alignment, headers/footers) with export to **Markdown** (with bold, italic and links), hOCR, ALTO and PAGE, **only the text a reader can see** (for language models), columns, text search (string/regex), **vector paths** (lines, curves, colors, line styles), **image extraction** (PNG/JPEG with transparency; JPEG, JPEG 2000, JBIG2 and CCITT fax images decoded), **free-space detection** |
| **Rendering** | separate package **miPDFlib.Rendering**: pages to PNG or RGBA pixels at any resolution – vector graphics, text (embedded fonts or substitutes), images, shadings, patterns, blend modes, soft masks, transparency groups, spot colors; managed code only |
| **PostScript / EPS** | separate package **miPDFlib.PostScript**: PostScript to PDF (LanguageLevel 3 with fonts, images, patterns, shadings, pdfmark) and EPS graphics placed as vectors; sandboxed interpreter, managed code only; active content from pdfmark (JavaScript, launch actions) removed by default |
| **Forms** | read/fill/create AcroForm fields (text, check box with styles, radio, combo, list, push button with image, signature) with appearance generation, flattening, merging; FDF/XFDF import and export; XFA data |
| **Encryption** | open and create encrypted PDFs: AES-256, AES-128, RC4; passwords and permissions, or encryption for the certificates of recipients |
| **Signatures** | PAdES B-B/B-T/**B-LT/B-LTA** (CAdES detached, signing-certificate-v2, DSS with OCSP/CRL), custom signed attributes, handwritten ink appearances, TSA failover, RFC 3161 time-stamps, content time-stamps, document time-stamps, visible signatures, certification (DocMDP), field locks (FieldMDP), **HSM/cloud signers**, deferred two-step signing, multiple signatures, verification with an overall verdict after ETSI EN 319 102-1 (passed, failed or indeterminate: certificate trust and revocation at a time proven by trusted time-stamps, changes after signing, weak algorithms), **ML-DSA** post-quantum signatures with .NET 10 (verification; signing experimental), check of what a quantum computer could break |
| **PDF/A** | PDF/A-1a/1b, 2a/2b/2u, 3a/3b/3u, 4/4e/4f output (XMP, sRGB or print output intent) and a basic conformance checker |
| **PDF/X** | PDF/X-1a:2003, PDF/X-3:2003 and PDF/X-4 output with an ICC printing condition, `TrimBox` and RGB mapped to sRGB, also combined with PDF/A; checker for what the part does not allow |
| **Accessibility** | tagged PDF, **PDF/UA-1** and **PDF/UA-2**: automatic tagging by the layout engine (headings, paragraphs, tables, figures, artifacts), manual tagging API, PDF/UA checker |
| **Attachments / e-invoices** | embedded files with PDF/A-3 associated files, ZUGFeRD 2.x / Factur-X / XRechnung hybrid invoices, consistency check of the visible invoice against the XML |
| **Hardening** | resource limits against decompression bombs, huge objects and CPU exhaustion, time and memory limits and cancellation for rendering, time and glyph limits for text extraction and redaction, time and size limits for path and image extraction, SSRF-safe revocation fetching, hidden text left out for language models, parser, decoders and renderer fuzz-tested every night – see [SECURITY.md](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md) and the [security audit](https://github.com/Mibuw/miPDFlib/blob/main/docs/SECURITY-AUDIT.md) with all findings and their status |
| **Barcodes** | QR Code, EPC/GiroCode, Data Matrix (incl. GS1), PDF417, Code 128/GS1-128, EAN-13/8, UPC-A, Code 39, ITF – vector output |

The only dependency is `System.Security.Cryptography.Pkcs` (MIT, Microsoft) for CMS signatures.

## Quick start

```csharp
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Layout;
using MiPdf.Signatures;

// create
using var pdf = PdfDocument.Create();
using (var layout = new LayoutDocument(pdf, PageSize.A4, new Thickness(50)))
{
    layout.Add(new Paragraph("Hello miPDFlib", PdfStandardFont.HelveticaBold, 20));
    var table = new Table(1, 3);
    table.AddHeaderCell("Pos"); table.AddHeaderCell("Description");
    table.AddCell("1"); table.AddCell("Consulting");
    layout.Add(table);
}
pdf.Save("hello.pdf");

// modify
using var doc = PdfDocument.Open("hello.pdf");
doc.GetPage(1).AddTextWatermark("DRAFT");
doc.Save("hello-draft.pdf");

// sign
byte[] signed = PdfSigner.Sign(File.ReadAllBytes("hello.pdf"), CertificateSigner.FromPfx("me.pfx", "pw"),
    new PdfSignatureOptions { Reason = "Approved", TimestampClient = new HttpTimestampClient("http://timestamp.digicert.com") });
```

More examples: [samples/MiPdf.Samples](https://github.com/Mibuw/miPDFlib/blob/main/samples/MiPdf.Samples/Program.cs) (`dotnet run --project samples/MiPdf.Samples`)
and an ASP.NET Core web API with Dockerfile that creates, signs and validates PDFs and creates and checks ZUGFeRD /
Factur-X e-invoices: [samples/MiPdf.WebApi](https://github.com/Mibuw/miPDFlib/blob/main/samples/MiPdf.WebApi/README.md).

## Office documents (Word, Excel, PowerPoint)

miPDFlib is a PDF library and does not convert Office formats. For converting `.docx`, `.xlsx`, `.pptx`
(also `.doc`, `.xls`, `.ppt`, `.rtf`, `.odt`, ...) to PDF we recommend **LibreOffice via
[Gotenberg](https://gotenberg.dev)** (MIT, LibreOffice MPL-2.0): a Docker container with a simple HTTP API.
Convert the document there and process or sign the resulting PDF with miPDFlib:

```csharp
// docker run --rm -p 3000:3000 gotenberg/gotenberg:8
using var http = new HttpClient { BaseAddress = new Uri("http://gotenberg:3000"), Timeout = TimeSpan.FromMinutes(2) };
using var form = new MultipartFormDataContent();
form.Add(new ByteArrayContent(File.ReadAllBytes("contract.docx")), "files", "contract.docx");
form.Add(new StringContent("PDF/A-2b"), "pdfa");                       // optional: PDF/A output
var response = await http.PostAsync("/forms/libreoffice/convert", form);
response.EnsureSuccessStatusCode();
byte[] pdf = await response.Content.ReadAsByteArrayAsync();

byte[] signed = PdfSigner.Sign(pdf, signer, options);
```

Notes:

- Run the container in an internal network without internet access, limit file size and conversion time.
- Install the fonts used by your documents in the container (or metric-compatible ones such as Carlito for
  Calibri and Caladea for Cambria) – missing fonts are the most common cause of layout differences.
- LibreOffice renders Office documents very well, but not always pixel-identical to Microsoft Office.

## How it is tested

Every push runs 2225 unit tests on Linux and Windows with .NET 8 and .NET 10, on Windows with .NET Framework 4.8 and on
Linux with Mono 6.12, and the results are checked with tools that do not depend on miPDFlib:

- a **regression corpus** of 37 PDF files written without miPDFlib, whose text Ghostscript and pdftotext confirm and
  whose rendering is compared with Ghostscript's;
- **property-based tests** (FsCheck) with new generated documents and content on every run;
- **veraPDF** validates a document of every PDF/A and PDF/UA level, **OpenSSL** verifies its signatures, and
  **Mustang** and the **KoSIT validator** validate the e-invoices; the 125 invoices of the ZUGFeRD corpus are read,
  saved again and signed – with .NET 8 and with the netstandard2.0 build on Mono;
- the **NuGet packages** are tested in a .NET Framework application on Windows and on Mono;
- **fuzzing** with 40,000 new mutated documents every night (20,000 of them on Mono too), and **mutation testing** with Stryker.NET every week:
  the tests detect 92.5 % to 93.3 % of the changes it makes to the code that reads files and to the encryption code;
- line coverage of 89.9 % and branch coverage of 74.9 % (91.2 % and 76.4 % on .NET Framework), CodeQL on every
  change, and a
  [security audit](https://github.com/Mibuw/miPDFlib/blob/main/docs/SECURITY-AUDIT.md) against OWASP ASVS 5.0 whose
  findings are all fixed.

Details, the checks made during development and what the tests do not show:
[How miPDFlib is tested](https://github.com/Mibuw/miPDFlib/blob/main/docs/TESTING.md).

## Documentation

**[API reference and guides](https://mibuw.github.io/miPDFlib/)** – every namespace, class and method, searchable.

**How-to guides:**
[Sign a PDF with PAdES in .NET](https://github.com/Mibuw/miPDFlib/blob/main/docs/howto/sign-pdf-pades-dotnet.md) ·
[Create a ZUGFeRD / XRechnung invoice in C#](https://github.com/Mibuw/miPDFlib/blob/main/docs/howto/zugferd-xrechnung-invoice-csharp.md) ·
[Replace iText with an Apache-2.0 library](https://github.com/Mibuw/miPDFlib/blob/main/docs/howto/replace-itext-dotnet.md)

- [Creating documents](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/creating-documents.md) – fonts, canvas, images, flow layout, tables
- [Opening and manipulating](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/manipulating-documents.md) – save options, pages, merge/split, stamps, bookmarks, links
- [Text extraction](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/text-extraction.md) – text, words, positions, search
- [Redaction](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/redaction.md) – removing confidential content
- [Forms](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/forms.md) – read, fill, create and flatten form fields
- [Security](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/security.md) – passwords, permissions, AES/RC4 encryption
- [Signatures](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/signatures.md) – PAdES signing, HSM/external signers, time-stamps, verification
- [Accessibility / PDF/UA](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/accessibility.md) – tagged PDF, PDF/UA, checker
- [Attachments and e-invoices](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/attachments.md) – embedded files, ZUGFeRD / Factur-X, [Blazor WebAssembly](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/attachments.md#blazor-webassembly)
- [Barcodes](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/barcodes.md) – QR, EPC payment codes, Data Matrix, PDF417, Code 128, EAN
- [Rendering to images](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/rendering.md) – package miPDFlib.Rendering: pages to PNG
- [PostScript and EPS](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/postscript.md) – package miPDFlib.PostScript: PostScript to PDF, EPS graphics
- [Error handling and diagnostics](https://github.com/Mibuw/miPDFlib/blob/main/docs/guide/diagnostics.md) – exceptions, tolerated problems, logging
- [Migration from iText / Syncfusion](https://github.com/Mibuw/miPDFlib/blob/main/docs/MIGRATION.md) and [comparison](https://github.com/Mibuw/miPDFlib/blob/main/docs/COMPARISON.md)
- [Architecture](https://github.com/Mibuw/miPDFlib/blob/main/docs/ARCHITECTURE.md) – internal structure for contributors
- [How miPDFlib is tested](https://github.com/Mibuw/miPDFlib/blob/main/docs/TESTING.md) – tests, validators, fuzzing, mutation testing and their limits
- [Project plan](https://github.com/Mibuw/miPDFlib/blob/main/docs/PLAN.md) and [progress](https://github.com/Mibuw/miPDFlib/blob/main/docs/PROGRESS.md)

## Used by

- [miPDFsign Community](https://github.com/Mibuw/miPDFsign-Community) – open-source (Apache-2.0) signature app for
  Windows tablets: handwritten signatures with biometric data as PAdES B to LTA
- miPDFsign and miPDFsign Cloud – commercial signing app and service by the author
  ([mitterbucher.com](https://www.mitterbucher.com))

## Articles

- [ZUGFeRD in .NET: creating, validating and signing e-invoices](https://www.mitterbucher.com/en/articles/zugferd-e-invoice-dotnet/)
  ([German](https://www.mitterbucher.com/artikel/zugferd-e-rechnung-dotnet/)) – deadlines, profiles, PDF/A-3 structure and validation
- [miPDFlib or aiPDFlib? A PDF library built from specifications – with AI](https://www.mitterbucher.com/en/articles/mipdflib-aipdflib/)
  ([German](https://www.mitterbucher.com/artikel/mipdflib-kipdflib/)) – how the library was planned, built and tested
- [iText or Syncfusion PDF? A practical comparison for forms and digital signatures in .NET](https://www.mitterbucher.com/en/articles/itext-vs-syncfusion-pdf/)
  ([German](https://www.mitterbucher.com/artikel/itext-vs-syncfusion-pdf/)) – now including miPDFlib
- [Project page](https://www.mitterbucher.com/mipdflib.html)

## Installation

The package [`miPDFlib`](https://www.nuget.org/packages/miPDFlib/) is published on nuget.org:

```bash
dotnet add package miPDFlib
```

The namespace is `MiPdf` (`using MiPdf;`). Versions up to 0.2.3-alpha were published under the package ID `MiPdf`,
which is deprecated; switch the package reference to `miPDFlib`, no code changes are needed.

Every release is also available as a [GitHub release](https://github.com/Mibuw/miPDFlib/releases) with the
`.nupkg` and symbol package attached. From 1.8.1 on, these packages have a build provenance attestation of the
release workflow: `gh attestation verify miPDFlib.<version>.nupkg --repo Mibuw/miPDFlib` checks that a package of the
GitHub release was built from this repository. The packages on nuget.org have the same content and, in addition,
nuget.org's repository signature (checked by `dotnet nuget verify`), so their files differ from the attested ones.

> **Versioning:** releases follow [Semantic Versioning](https://semver.org). Since 1.0 the public API is stable:
> breaking changes only in a new major version, recorded in
> [CHANGELOG.md](https://github.com/Mibuw/miPDFlib/blob/main/CHANGELOG.md). There is no guaranteed support – see
> [SUPPORT.md](https://github.com/Mibuw/miPDFlib/blob/main/SUPPORT.md).

## Building

```bash
dotnet build
dotnet test
dotnet pack src/MiPdf -c Release   # NuGet package incl. symbols (SourceLink)
```

## Contributing

Questions and ideas are welcome in [Discussions](https://github.com/Mibuw/miPDFlib/discussions), bug reports as
[issues](https://github.com/Mibuw/miPDFlib/issues). Issues labelled
[good first issue](https://github.com/Mibuw/miPDFlib/labels/good%20first%20issue) are a good start for a first pull
request – see [CONTRIBUTING.md](https://github.com/Mibuw/miPDFlib/blob/main/CONTRIBUTING.md). Pull requests require
a one-time [Contributor License Agreement](https://github.com/Mibuw/miPDFlib/blob/main/CLA.md) (accepted by a comment on the pull request). Security problems
are reported privately as described in [SECURITY.md](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md). Everyone
taking part follows the [Code of Conduct](https://github.com/Mibuw/miPDFlib/blob/main/CODE_OF_CONDUCT.md).

## License

Licensed under the **Apache License, Version 2.0**. See [LICENSE](https://github.com/Mibuw/miPDFlib/blob/main/LICENSE) and [NOTICE](https://github.com/Mibuw/miPDFlib/blob/main/NOTICE).

Copyright 2026 Wolfgang Mitterbucher.

miPDFlib is implemented from the public ISO 32000, ISO 19005, ETSI EN 319 142 and IETF specifications; it contains
no code from iText or Syncfusion. A few tables and the Indic shaping rules come from permissively licensed projects
listed in [NOTICE](https://github.com/Mibuw/miPDFlib/blob/main/NOTICE). The only dependency
(`System.Security.Cryptography.Pkcs`, MIT) is compatible with this license.

---

## Author

**Wolfgang Mitterbucher** — Software Engineering & Digital Identity, Leonding (Austria)

🌐 [www.mitterbucher.com](https://www.mitterbucher.com) · 💼 [LinkedIn](https://at.linkedin.com/in/wolfgangmitterbucher) · ✉️ office@mitterbucher.com

**More open-source projects:** [miPDFconvert](https://github.com/Mibuw/miPDFconvert) · [miPDFvalidator](https://github.com/Mibuw/miPDFvalidator) · [miEUDIverifier](https://github.com/Mibuw/miEUDIverifier)
