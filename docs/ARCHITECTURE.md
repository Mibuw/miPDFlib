# Architecture

This document describes the internal structure of miPDFlib for contributors.

## Packages

miPDFlib is managed code only: no native libraries, no P/Invoke. Every package is built for .NET 8, .NET 10 and
.NET Standard 2.0 (.NET Framework 4.7.2 and later).

| Package | Project | Contents | Depends on |
|---|---|---|---|
| miPDFlib | `src/MiPdf` | everything except rendering and PostScript | System.Security.Cryptography.Pkcs |
| miPDFlib.Rendering | `src/MiPdf.Rendering` | `PdfRenderer`: pages to pixels and PNG, with its own rasterizer | miPDFlib |
| miPDFlib.PostScript | `src/MiPdf.PostScript` | `PostScriptConverter`: PostScript and EPS to PDF, with its own interpreter | miPDFlib |

### netstandard2.0

The netstandard2.0 build compiles the same code as the others. What netstandard2.0 lacks comes from three places:

- **Microsoft packages**, referenced for netstandard2.0 only: System.Memory, Microsoft.Bcl.Memory,
  Microsoft.Bcl.HashCode, Microsoft.Bcl.Cryptography and System.Formats.Asn1.
- **Polyfills** (`src/MiPdf/Polyfills`, under `#if NETSTANDARD2_0`): internal members with the names of the .NET
  APIs, so that the code that calls them is the same for every target – C# 14 extension members for the methods that
  .NET 5 to 8 added, the attributes the compiler needs, and replacements that need code of their own (zlib streams,
  positional file reads). MiPdf.Rendering and MiPdf.PostScript have a few of their own and see those of MiPdf
  through InternalsVisibleTo. Interfaces have no default implementations there: `IExternalSigner` declares all its
  members, and `ExternalSigner` implements the optional ones.
- **Managed implementations** where .NET Framework lacks a feature or behaves differently: the RFC 3161 time-stamp
  types (`Polyfills/Rfc3161.cs`, with the names and members of .NET's), the certificate chain with custom trust
  anchors (`Signatures/ChainBuilder.cs`), zlib and deflate decoding (`Filters/InflateStream.cs`), HTTP/1.1 with
  checked redirects (`Signatures/SafeHttpHandler.cs`) and decimal numbers as the nearest double (`IO/RealNumbers.cs`;
  the double.Parse of .NET Framework is off in the last bit for some long numbers). They are compiled for every
  target – the RFC 3161 types in a namespace of their own – so that the tests compare them with .NET on .NET 8 and
  .NET 10. The HTTP handler resolves names, sends and reads on the calling thread (the library sends its requests
  synchronously): the asynchronous versions of .NET Framework wait for the thread pool, and a busy pool would hold
  requests up until they time out. The automaton of the Indic syllable grammar
  (`Text/Shaping/PatternAutomaton.cs`) replaces regular expressions on every target, because the backtracking engine
  of .NET Framework takes exponential time for some texts. It keeps the sets of states that texts reach as the states
  of a deterministic automaton (up to a limit), so that it reads a character with one table look-up. For Mono,
  whose cryptography has no ECDSA and no RSASSA-PSS, signatures of both are verified by code of its own
  (`Signatures/ManagedSignatures.cs`, used through `Signatures/PublicKeys.cs` wherever the platform lacks the
  algorithm), and PKCS #12 files are read by `Signatures/Pkcs12Reader.cs`; the tests check both with data of
  OpenSSL and compare them with .NET.

The nullable annotations are checked in the net8.0 and net10.0 builds; netstandard2.0's own libraries have none.

## Layers

```
 Features        Layout · Forms · Signatures · Redaction · Tagging · PdfA · PdfX · Invoicing · Barcodes
                 Text (extraction, layout analysis, shaping) · Content · Images · Fonts · Graphics (PdfCanvas)
 ───────────────────────────────────────────────────────────────────────────────────────────────────────
 Document        PdfDocument · PdfPage · outlines, attachments, layers, metadata, page import (MiPdf, folder Document/)
 ───────────────────────────────────────────────────────────────────────────────────────────────────────
 Object model    PdfObject and subclasses (MiPdf.Objects)
 ───────────────────────────────────────────────────────────────────────────────────────────────────────
 File I/O        PdfFileData · PdfLexer · PdfObjectParser · PdfObjectStore · PdfFileWriter (MiPdf.IO)
                 Stream filters (MiPdf.Filters) · Security handlers (MiPdf.Security)
```

`MiPdf.Rendering` and `MiPdf.PostScript` sit on top of the feature layer. The limits against hostile documents
(`PdfLimits`, `WorkLimit`, see [Limits](#limits)) apply in every layer.

## Object model (`MiPdf.Objects`)

| Class | PDF type | Notes |
|---|---|---|
| `PdfNull`, `PdfBoolean` | null, boolean | singletons |
| `PdfNumber` | integer / real | keeps the integer/real distinction; reals are written without exponent |
| `PdfString` | string | raw bytes; `Text` decodes PDFDocEncoding / UTF-16BE / UTF-8 |
| `PdfName` | name | interned; implicit conversion from `string` (`dict["Type"]`) |
| `PdfArray` | array | `IList<PdfObject>`; typed getters resolve references |
| `PdfDictionary` | dictionary | indexer returns raw values, typed getters (`GetInt`, `GetDictionary`, ...) resolve references; assigning `null` removes a key |
| `PdfStream` | stream | derives from `PdfDictionary`; `RawBytes` (encoded) vs. `GetBytes()` (decoded) |
| `PdfReference` | indirect reference | bound to the owning document; `Resolve()` loads the target lazily |

Objects are mutable. A dictionary or array can contain direct objects or references. Streams must be
indirect; the writer automatically allocates object numbers for streams that were stored directly.

## Reading (`PdfObjectStore`)

1. The bytes of the file (`PdfFileData`) are an array in memory, or – with `PdfOpenOptions.ReadFromFile`, and always
   for files larger than 2 GB – read from the file when needed, with 64-bit offsets (`RandomAccess`); the file then
   stays open until the document is disposed. The lexer reads through windows of the data (`FileWindow`), so parsing
   is the same for both. A 2.5 GB file is opened with about 35 MB (see `benchmarks/`).
2. `startxref` is located at the end of the file; xref sections are read following `/Prev`.
   Supported: classic xref tables, xref streams (PDF 1.5), hybrid files (`/XRefStm`), object streams.
3. Objects are loaded **lazily** on first access and cached.
4. **Repair**: if the xref information is missing or inconsistent (wrong offsets, missing trailer,
   broken `/Prev` chain), the file is scanned for `n g obj` headers, trailers, xref streams and object
   streams, and the cross-reference table is rebuilt. `PdfDocument.WasRepaired` reports this.
5. Stream data is read using `/Length`; if the length is wrong, the data is delimited by `endstream`.
6. Encrypted files: strings and streams are decrypted while loading (see Security).

## Writing (`PdfFileWriter`)

- **Full save**: objects reachable from the trailer (`/Root`, `/Info`, `/Encrypt`) are collected
  breadth-first and renumbered compactly. Unreachable objects are dropped (garbage collection).
  Options: classic xref table, or object streams + xref stream (`PdfSaveOptions.UseObjectStreams`).
  Streams that were not changed are copied with their encoded bytes, without decoding them.
- **Incremental save** (`PdfSaveOptions.Incremental`): the original bytes are copied unchanged and
  only modified/new objects are appended with a new xref section pointing to the previous one.
  This is required to keep existing digital signatures valid. An incremental save without changes appends nothing.

### Change detection for incremental updates

Objects do not track their own modifications. Instead, every *loaded* object is compared with a
fresh copy parsed from the original file (by serializing both). Unloaded objects cannot have been
modified. This makes change tracking reliable even when users manipulate dictionaries directly.

## Pages

The page tree is flattened into a list on first access. Inheritable attributes (`/Resources`,
`/MediaBox`, `/CropBox`, `/Rotate`) are resolved through the `/Parent` chain. When pages are
added, removed or reordered, the tree is rewritten as a single flat `/Pages` node before saving
and inherited attributes are copied into the page dictionaries. Pages imported from another document are deep-copied
by `ObjectImporter`, together with their structure elements.

## Content streams

- `ContentParser` (`MiPdf.Content`) splits a content stream into operators with their operands; `GraphicsWalker`
  follows the transformation matrix through it and into form XObjects to find images and painted paths.
- Text extraction (`MiPdf.Text`) runs the text operators with the fonts' decoders (encodings, CMaps, `ToUnicode`) and
  produces glyphs with their positions. Words, lines, reading order, columns and tables (`PdfLayoutAnalyzer`), the
  search and the visibility of text (`TextVisibility`) build on these glyphs.
- Redaction (`MiPdf.Redaction`) uses the same glyph positions and rewrites the content streams without the glyphs,
  image pixels and paths inside the areas, then removes the matching annotations, form fields and structure texts, and
  for text redaction the matches outside the pages (bookmarks, metadata, attachments). The removal of hidden
  information rewrites the content streams the same way without hidden layers and content outside the crop box.
- Rendering (`MiPdf.Rendering`) interprets all operators – paths, text in all modes, colors and color spaces,
  patterns, shadings, transparency groups, soft masks, blend modes, images, optional content – and paints them with
  its own anti-aliasing rasterizer and stroker.

## Creating content

- `PdfCanvas` (`MiPdf.Graphics`) writes the operators of a page or form XObject: paths, text, images, colors,
  transparency, and marked content for tagging.
- `PdfTrueTypeFont` embeds TrueType and OpenType fonts as composite fonts (Type0, Identity-H): TrueType outlines are
  subset to the used glyphs, a `ToUnicode` map is always written. The shaper (`MiPdf.Text`) applies the OpenType
  GSUB and GPOS tables, Arabic joining, the Unicode bidi algorithm (UAX #9) and the Indic syllable rules.
- The layout engine (`MiPdf.Layout`) places paragraphs, lists, tables, images and barcodes on pages, breaks pages,
  draws headers and footers and, when tagging is on, writes the structure tree (`MiPdf.Tagging`).
- Saving a document with `Conformance` (PDF/A), `UAConformance` (PDF/UA) or `XConformance` (PDF/X) set writes the
  XMP identification, output intent and PDF version the standard requires; `CheckPdfA`, `CheckPdfUA` and
  `CheckPdfX` report what does not conform.

## Signatures (`MiPdf.Signatures`)

- **Signing** is an incremental update: `PdfSigner` writes the signature dictionary with a fixed `/ByteRange` and a
  placeholder for `/Contents`, computes the digest of the byte ranges in blocks (without copying them), builds the
  CMS container (`CmsBuilder`; the key signs through `IExternalSigner`, so HSMs and remote services work the same as
  local certificates) and writes it into the placeholder. Deferred signing stops after the placeholder
  (`PreparedSignature`) and is completed later with the container. `PdfLtv` adds validation data and document
  time-stamps for PAdES B-LT and B-LTA.
- **Validation** (`PdfSignatureValidator`) checks the message digest and the signature value itself (`CmsVerifier`),
  builds the certificate chain with certificate downloads switched off and fetches issuers, OCSP responses and CRLs
  through an `IRevocationSource`, whose HTTP client refuses private networks (`SafeHttp`). The claimed signing time
  is never trusted; only a trusted time-stamp moves the validation time. `ChangeAnalyzer` compares the signed
  revision with every later one and classifies each change as permitted or not (DocMDP, FieldMDP, content that could
  hide the signed content). `SignatureVerdictRules` derives the overall verdict of each result from these checks
  (passed, failed or indeterminate, after ETSI EN 319 102-1).

## Limits

Documents may come from untrusted sources, so the work they can cause is bounded:

- `PdfLimits` (global or for a scope): decoded stream size, image pixels, CMap entries, filters per stream, elements
  per object and per document. Exceeding a limit raises a `PdfException`, except an object of more than
  `MaxObjectElements` elements, which reads as null with an `ObjectUnreadable` diagnostic.
- `WorkLimit`: time limits and cancellation for rendering, text extraction, redaction and the extraction of paths and
  images; the loops report their progress cheaply, so a limit is checked without reading the clock every time.
- `MemoryBudget` (rendering): the pixels a page may hold at once, including transparency groups, masks and decoded
  images.

The [threat model](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md#threat-model) describes what the library
does and what is left to the application.

## Validation

An overview of all tests and checks, with their figures and limits, is in [TESTING.md](TESTING.md).

- Unit tests: `tests/MiPdf.Tests`, run in CI on Linux and Windows with .NET 8 and .NET 10, and on Windows with .NET
  Framework 4.8 (the netstandard2.0 build). The `mono` job runs them on Mono 6.12 (a Docker image pinned by its
  digest), without those that sign with ECDSA or RSASSA-PSS. The `coverage` job measures their line and branch
  coverage of the libraries (coverlet) with .NET 10 and writes a summary by library, folder and file, and `coverage-netfx` does the same for the netstandard2.0 build on .NET Framework 4.8; they report and do not
  fail on a threshold. `tests/MiPdf.Tests/Core/BclParityTests.cs` holds the polyfills of the netstandard2.0 build to
  the expectations that .NET itself meets.
- Packages: the `package` job packs the three libraries and builds `tests/MiPdf.PackageTest`, a .NET Framework 4.8
  application that uses them as users do, and runs it on Windows and on Mono; the release workflow runs it on Mono
  with the packages it publishes, after the unit tests on .NET 8, .NET 10 and Mono.
- Mutation testing: Stryker.NET (pinned in `dotnet-tools.json`) with `tests/MiPdf.Tests/stryker-config.json` checks
  that the unit tests detect changes to the code that reads files, to the stream filters, to the standard security
  handler, to certificate encryption and to the encryption settings of documents. `.github/workflows/mutation.yml`
  runs it every week in three jobs at once (reading files, stream filters, the rest) and keeps the HTML reports; it
  only reports, no score fails the run. Stryker gives the tests of a mutant 30 seconds more than the time it expects
  from the run without mutants (`additional-timeout`) before it counts a timeout, so the slower CI runners give the
  same scores as local runs.
- External validators in CI: `tests/MiPdf.Conformance` creates a document for every PDF/A and PDF/UA level (alone,
  combined, signed, and redacted without hidden information), which veraPDF validates on every push, and OpenSSL
  verifies the signatures of the signed ones; the ZUGFeRD sample is validated with Mustang and the KoSIT validator.
  `tests/MiPdf.EInvoice` reads, saves again and signs every invoice of the ZUGFeRD corpus (ZUGFeRD 1.0, 2.0, 2.1 /
  Factur-X, XRechnung) and compares the results with `expected.txt`; it creates an invoice of every profile, which Mustang validates, also signed. Both
  tools also run as net48 builds on Mono, and the validators check their documents too.
- Fuzzing: `tests/MiPdf.Fuzz` mutates seed documents and runs about 40 operations on each result; the fuzz workflow
  runs it every night with .NET 8 and with the net48 build on Mono.
- Real-world corpus: during development, a corpus of third-party PDFs is opened, every stream is
  decoded and the file is re-written in all three modes (full, object streams, incremental); the
  results are re-opened and checked with Ghostscript. The corpus is not part of the repository.
