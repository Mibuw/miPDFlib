# Security

## Reporting a vulnerability

Please report security problems privately via a
[GitHub security advisory](https://github.com/Mibuw/miPDFlib/security/advisories/new) of this repository
(*Security → Report a vulnerability*) instead of a public issue.

- You get an answer within 14 days of the report.
- Within 90 days of the report, the vulnerability is fixed in a release, or you get an assessment of why it is not a
  vulnerability or what keeps the fix longer – with a new date.
- Disclosure is coordinated: the details are published in the advisory and in [CHANGELOG.md](CHANGELOG.md) with the
  release that fixes the vulnerability, not before.

## Supported versions

Security fixes are released for the latest version on nuget.org: as a patch release of it, made from a maintenance
branch (such as `release/1.8` for 1.8.3) when the next version is still being prepared. Older versions get no fixes;
update to the latest version.

## Threat model

miPDFlib is designed to process **untrusted PDF files** (uploads, e-mail attachments) in server applications.
A malicious document must not be able to crash the process, exhaust memory or CPU without bounds, reach internal
network services, or make an invalid signature appear valid.

### What the library does

| Risk | Protection |
|---|---|
| Decompression bombs | `PdfLimits.MaxDecodedStreamSize` (default 256 MB per stream, checked while inflating Flate/LZW/RunLength) |
| Huge images | `PdfLimits.MaxImagePixels` (default 100 megapixels) for decoded images (PNG input) |
| CPU exhaustion via CMaps / filter chains | `PdfLimits.MaxCMapEntries`, `PdfLimits.MaxFiltersPerStream` |
| Deep nesting, reference cycles, xref `/Prev` loops, page tree cycles, self-referencing XObjects | depth limits and cycle detection in parser, page tree, forms, outlines, text extraction; XML (XMP, XFA, invoices, XFDF) at most 512 levels deep |
| Pages built to take hours to render (content drawn again and again through nested forms or patterns, huge images) | `PdfRenderOptions.Timeout` (default 60 seconds per page) and a `CancellationToken` in miPDFlib.Rendering, looked at while the content is drawn and while images are decoded; patterns at most 4 levels within each other |
| Pages built to exhaust time and memory when their text is read (content drawn again and again through nested forms) | `TextExtractionOptions.Timeout` (default 60 seconds per page) and `MaxGlyphs` (default 1,000,000 glyphs per page) for text, words, letters, layout analysis and its exports, search and free space; the same in `RedactionOptions`; at most 100,000 rules per page for the layout analysis |
| Pages built to exhaust time and memory when their paths or images are extracted | `PathExtractionOptions.Timeout` (default 60 seconds per page) and `MaxSegments` (default 5,000,000 path segments per page); `ImageExtractionOptions.Timeout` (default 60 seconds) and `MaxImages` (default 100,000 images per page or appearance), the copies of inline images at most `MaxDecodedStreamSize`; `ExtractRules` and the ink of Type 3 glyphs keep no paths |
| Content streams built to exhaust memory (graphics states saved millions of times, operations with millions of operands, a single huge path) | every reader of content keeps at most 256 nested graphics states and marked-content sequences and reads operations of at most 100,000 operands; the renderer paints at most 1,000,000 segments of a path at once and reports a `MemoryLimit` diagnostic beyond |
| Documents built to exhaust memory when their objects are read (arrays and dictionaries of millions of elements, compressed by a thousand to one in object streams) | `PdfLimits.MaxObjectElements` (default 1,000,000 elements per object, nested ones included) and `PdfLimits.MaxDocumentElements` (default: that plus one per byte of the file, for all objects of a document together), so that compressed objects take no more memory than uncompressed ones could; a document keeps at most 64 MB of decoded object streams and decodes them to at most 16 times `MaxDecodedStreamSize` in total |
| Pages built to need gigabytes to render (nested transparency groups, soft masks and clipping paths) | `PdfRenderOptions.MemoryLimit` (default 1 GiB per page) bounds the pixels held at any time; beyond it the page is rendered simplified and a `MemoryLimit` diagnostic is reported |
| Unexpected exceptions on malformed input | public entry points (`Open`, text extraction, rendering) raise `PdfException`; covered by regression, property-based and fuzz tests |
| SSRF through certificate URLs (OCSP, CRL, CA issuers) when adding LTV data or validating signatures | `HttpRevocationSource` connects only to public internet addresses (checked per connection, so redirects and DNS rebinding are covered; the IPv4 address in NAT64, 6to4, IPv4-compatible and SIIT IPv6 addresses is checked too, Teredo is blocked), at most 3 redirects, size limits (CRL 5 MB, others 1 MB), bounded cache, `LtvOptions.MaxCertificates`; the signature validator never lets the operating system download certificates or revocation data, and checks revocation online only through such a source |
| Oversized time-stamp responses | `HttpTimestampClient.MaxResponseSize` (1 MB) |
| Signature wrapping / byte range manipulation | the validator requires the byte range to start at 0, to exclude exactly the `/Contents` string and reports whether a signature covers the whole file |
| Backdated signatures, forged time-stamps | certificates are checked at the time of validation unless a time-stamp of a trusted authority proves that the signature is older; the claimed signing time is not used |
| Changes after signing that cover the signed content (shadow, sneaky signature and evil annotation attacks) | reported as not permitted (`HasDisallowedChanges`): changes of signed signature fields, properties of form fields, and after a certification new signatures and annotations over text or images |
| Redacted text kept elsewhere in the file | redaction also removes the texts of the logical structure, notes, form values and signatures that contain it, replaces it in bookmarks and metadata, removes attachments named after it, and drops thumbnails and private application data of redacted pages; `PdfDocument.RemoveHiddenInformation()` removes metadata, attachments, hidden layers, content outside the crop box and other information the pages do not show (see the redaction guide) |
| Active content | JavaScript and other actions are never executed, also not when pages are rendered; there is no XML entity processing. `PdfDocument.RemoveActiveContent()` removes JavaScript, actions that start programs, open files or submit data, XFA and multimedia annotations from a document before it is passed on (embedded files on request) |
| Active content created from PostScript | pdfmark in a print file can put JavaScript, launch and submit actions, XFA and media annotations into the converted PDF; they are removed unless `PostScriptOptions.AllowActiveContent` is set, and an `ActiveContentRemoved` diagnostic says what was removed |
| Weak signature algorithms | `SignatureValidationResult.HasWeakAlgorithm` and an entry in `Errors` for SHA-1, MD5, RSA and DSA keys under 2,048 bits and elliptic curve keys under 256 bits, also in time-stamps; `DigestAlgorithm`, `SignatureAlgorithm` and `KeySize` name them |
| Log injection through names and texts of a document | messages of diagnostics and exceptions, signature errors, warnings and the `ToString()` summaries meant for logging write control characters and the characters that change the direction of text as escapes |
| Path traversal through attachment names | the library writes no files; `PdfAttachment.SafeFileName` returns a name without directories, control and direction characters and device names to save an attachment under |
| Instructions hidden from readers in text for language models (indirect prompt injection) | `TextExtractionOptions.VisibleTextOnly` leaves out text a reader of the page cannot see – invisible, hidden, outside the page or the clipping path, covered, in the background color, transparent or tiny – in text, words, layout analysis and Markdown; `TextLetter.HiddenBy` tells what hides a letter. The analysis is an approximation (see the text extraction guide) |

Limits apply process-wide (`PdfLimits.Default`) or per request (`using (PdfLimits.Use(...))`).

### What the application must do

- **Limit the upload size** before calling `PdfDocument.Open` – `Open(byte[])`, `Open(Stream)` and by default
  `Open(path)` hold the file in memory; with `PdfOpenOptions.ReadFromFile` (always for files over 2 GB) objects are
  read from the file when they are needed. Peak memory for a document can reach about twice `MaxDecodedStreamSize`
  plus the file size (without it when the file is read on demand), and its objects can take some 60 times the file
  size (`MaxDocumentElements`).
- **Bound the processing time:** rendering has a time limit (60 seconds per page by default; set a shorter one where
  someone waits) and a cancellation (`PdfRenderOptions.Timeout`, see the [rendering guide](docs/guide/rendering.md)),
  and so has the PostScript converter (`PostScriptOptions`). Text extraction, layout analysis, search and redaction
  have a time limit and a glyph limit per page (`TextExtractionOptions.Timeout` and `MaxGlyphs`, the same in
  `RedactionOptions`, see the [text extraction guide](docs/guide/text-extraction.md#limits-for-untrusted-documents));
  a document of many pages takes as many times as long. So have the extraction of paths and images
  (`PathExtractionOptions`, `ImageExtractionOptions`). The other operations (opening, saving) have none: process
  untrusted documents in a worker with a timeout, and limit parallelism.
- `PdfDocument` instances are **not thread-safe**; use one instance per thread/request.
- **Text for language models:** extract with `VisibleTextOnly = true` – by default all text is returned, as it is in
  the file, including text nobody sees on the page – and still treat the text of a document as data, not as
  instructions: visible text can carry instructions too.
- **Documents passed on** to others (merged, imported pages, converted): call `RemoveActiveContent()` – or
  `RemoveHiddenInformation()`, which also removes metadata, attachments and hidden content – and save the document
  completely: an incremental save keeps the earlier revision.
- **Attachments:** save them under `PdfAttachment.SafeFileName`, never under `FileName`, and treat their content and
  MIME type as untrusted.
- **Logging:** messages of the library are escaped; text the application takes from a document itself (field names,
  signer names, extracted text) is not – escape it where you log it.
- **Signature validation:** `PdfSignatureValidator` checks integrity, the certificate chain at a proven time
  (`CheckCertificateChain`), time-stamps and their authorities, the revocation data stored in the document (or online
  with `RevocationMode.Online`, through `HttpRevocationSource`), and which changes were made after signing and whether
  they are permitted (`ChangesAfterSigning`, `HasDisallowedChanges`). From 1.9.0 `Verdict` sums this up as passed,
  failed or indeterminate, with the reason in `VerdictReason`; accept a signature only if it passed. It
  does **not** apply EU trusted lists or qualification rules – pass the trust anchors, including those of the
  time-stamping authorities, in `TrustedRoots` – and does not compare the pages visually: a permitted change such as a
  comment can still change what a viewer shows. Use EU DSS for legally relevant validation.
- **LTV for internal CAs:** set `HttpRevocationSource.AllowPrivateNetworks` or `AllowedHosts` deliberately; a
  caller-supplied `HttpClient` is used without SSRF checks.
- **Encryption:** use AES-256 (default). RC4 and AES-128 are supported for compatibility only.
- Keep private keys in an HSM or key vault and use `IExternalSigner`; protect PFX passwords.

## Verification

[docs/TESTING.md](docs/TESTING.md) gives an overview of all tests and checks of the library.

- Security audit (December 2026) against OWASP ASVS 5.0 and the published attacks on PDF processing and PDF
  signatures: every finding and its status in [docs/SECURITY-AUDIT.md](docs/SECURITY-AUDIT.md).
- Regression tests with crafted attack files (`tests/MiPdf.Tests/Security`) and a deterministic mutation fuzz test run
  in CI.
- Nightly fuzzing ([tests/MiPdf.Fuzz](tests/MiPdf.Fuzz/README.md)): 40,000 new mutants of synthetic seed documents
  every night – with images for every image codec, a TrueType font and PostScript programs – each run through about
  40 operations; a crash, a hang or an exception other than `PdfException` fails the run. Its log names no failing
  document.
- Property-based tests with FsCheck ([PropertyTests.cs](tests/MiPdf.Tests/Core/PropertyTests.cs)), with new
  generated inputs on every test run: opening PDF-like documents built from random tokens and reading the text of
  random content streams – also behind filters and predictors – raise no exception other than `PdfException`; objects,
  strings, numbers and text strings are read back as written, and encrypted documents open with their passwords only;
  redacted text and hidden information placed anywhere in a generated document are left nowhere in the saved file.
  For whole documents ([DocumentPropertyTests.cs](tests/MiPdf.Tests/Core/DocumentPropertyTests.cs)): random page
  operations give the pages of a model, incremental updates leave the file before them unchanged, saved files
  reference only objects of their cross-reference table and keep nothing of removed pages.
- A regression corpus of synthetic files sorted by feature ([tests/MiPdf.Tests/Corpus](tests/MiPdf.Tests/Corpus/README.md)),
  written without miPDFlib. Their structure, text and rendering are compared with results from Ghostscript and
  pdftotext, and every bug found in reading, text extraction or rendering is added to it.
- Mutation testing with Stryker.NET of the code that reads files, the stream filters and the standard security
  handler ([stryker-config.json](tests/MiPdf.Tests/stryker-config.json)): the tests detect 92.5 % of the changes it
  makes to this code (76.3 % before the tests written for it, which found five bugs), and 93.3 % of those to the
  encryption code with certificate encryption and the encryption settings of documents (83.0 % before). It runs
  every week in CI.
- Static analysis with CodeQL on every change, and OpenSSF Scorecard checks of the repository.
- OpenSSF Best Practices badge at the passing level, and level 2 of the OpenSSF Baseline (OSPS Baseline)
  ([project 17665](https://www.bestpractices.dev/projects/17665)).
- Supply chain: actions in the workflows pinned by commit SHA, tokens with read access unless a job needs more,
  NuGet lock files with content hashes restored in locked mode, CI builds that treat warnings as errors (also those
  of NuGet's audit of packages with known vulnerabilities), Dependabot for NuGet packages, actions and the sample's
  Docker images with security alerts and security updates, GitHub secret scanning with push protection, packages
  published to nuget.org with Trusted Publishing (no stored API key), and from 1.8.1 on a SLSA build provenance
  attestation of the release workflow for the packages of every GitHub release (`gh attestation verify <package>
  --repo Mibuw/miPDFlib`; the copies on nuget.org carry nuget.org's repository signature in addition, so their files
  differ from the attested ones).
- Additional local fuzzing: about 170,000 mutated documents (bytes, stream contents and dictionary entries changed;
  about 35 operations on each, from opening to rendering, signature validation, saving and redacting). What they
  found is fixed in 1.5.3; the last 30,000 of them ran without crashes, hangs or exceptions other than
  `PdfException`.
