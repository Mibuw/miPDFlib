# Changelog

## 1.11.1

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.11.1. A security release:
redaction left text, images and graphics in forms nested more than nine levels deep, and `RemoveHiddenInformation`
left the hidden layers inside forms (F-27 and F-28 in `docs/SECURITY-AUDIT.md`). Both were found while checking a
finding of the fuzzer: a form that draws itself took text and path extraction gigabytes. Update if you redact
documents or remove hidden information from them. The public API is the same as in 1.11.0.

Changes of behaviour to check when updating:

- Redaction reads forms sixteen levels deep instead of nine. A form nested deeper is removed with all it draws where
  it touches an area, with a warning in `RedactionResult.Warnings`; `RemoveHiddenInformation` removes such forms
  from documents with layers.
- A form that draws itself, directly or through other forms, is read once by text and path extraction, as the
  renderer draws it. Redaction and `RemoveHiddenInformation` remove the inner use from the copy they make.

### Fixed

- **Redaction:** text, images and graphics in forms nested more than nine levels deep stayed in the document, without
  a warning, although the renderer and the text extraction read sixteen levels. Redaction now reads forms as deep as
  the renderer and the text extraction and removes a form nested deeper where it touches an area (F-27).
- **Hidden information:** `RemoveHiddenInformation` did not read forms, so the content of hidden layers inside a
  form stayed in the document. It now removes it there as well (F-28).
- **Forms that draw themselves:** text and path extraction read a form that draws itself again and again up to their
  nesting limits, 65,535 times for a form that draws itself twice, decoding its content each time: a page of 3 KB
  took gigabytes. Redaction left the original at the end of nine redacted copies, where a reader that does not stop
  at the second use could still draw it.

## 1.11.0

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.11.0. They are also built
for .NET Standard 2.0 and run on .NET Framework 4.7.2 and later and on Mono with the features of the .NET 8 build. CI
runs the unit tests on .NET Framework 4.8 and on Mono 6.12 as well, and the signatures of this build were checked with
the EU DSS validator. The .NET 8 and .NET 10 builds have no new dependencies. The public API is extended
(`ExternalSigner`, `SignatureValidationResult.Warnings`), nothing is removed; existing code compiles as before.
Changes of behaviour to check when updating:

- With the .NET 8 build, text shaping, line breaking and the analysis of text use the general categories of Unicode
  16.0 instead of those of Unicode 15.0.
- With the .NET 8 build, an AES-encrypted string or stream of 16 to 31 bytes is read as empty instead of throwing
  `IndexOutOfRangeException`.
- An unpaired surrogate in text is shaped as U+FFFD instead of throwing `ArgumentException`, and `PdfName.Get` turns
  it into U+FFFD: two names that differ only there are the same name now.
- Glyph names `uniD800` to `uniDFFF` give no character in text extraction.
- `SignatureValidationResult.ToString()` includes the warnings.
- With the .NET 8 build, a document encrypted for an EC key (ECDH) opens with a certificate from a PKCS #12 file
  where the platform's CMS decrypts the entry, and throws `PdfPasswordException` instead of `ArgumentException` where
  it does not.
- A signature with a signed attribute of the wrong type is still a format failure, but its result has the signer
  certificate and the other details.

### Added

- **.NET Framework:** All three packages are also built for .NET Standard 2.0 and run on .NET Framework 4.7.2 and
  later with the features of the .NET 8 build: creating, reading and changing documents, forms, text extraction,
  redaction, PDF/A, PDF/UA and e-invoices, rendering, PostScript, signatures with time-stamps, validation and LTV,
  and encryption with passwords and certificates. CI runs the unit tests on .NET Framework 4.8 as well. See
  [Platforms](docs/guide/platforms.md) for what to know: C# 9 or later, `ExternalSigner` for signers, ML-DSA with
  .NET 10 only, and `X509RevocationMode.Offline`.
  - Where .NET Framework lacks a feature, the build has a managed implementation, and the tests compare it with the
    one of .NET: the RFC 3161 time-stamp types (also with hundreds of damaged tokens on every run), the certificate
    chain with custom trust anchors (the same flags as X509Chain on Windows), zlib and deflate decoding that reports
    damaged data as .NET does, HTTP requests whose redirects are checked as on .NET, and decimal numbers read as the
    nearest double (.NET Framework's `double.Parse` is off in the last bit for some numbers of 17 and more digits).
  - The smaller members of .NET that .NET Standard 2.0 lacks are replaced by code of the build, and the tests hold it
    to the same expectations as .NET itself, on .NET 8 and 10 against .NET and on .NET Framework and Mono against the
    replacement: results, exceptions and edge cases such as the best-fit characters of Latin-1 and negative zero.
  - CI also measures the coverage of the build on .NET Framework, and tests the NuGet packages in a .NET Framework
    application on Windows and on Mono, before every release as well.
  - Requests for time-stamps, OCSP responses and CRLs wait for no thread of the thread pool, which may be busy on
    .NET Framework: they resolve names, send and read on the calling thread.
  - The build depends on Microsoft packages for what .NET has built in: System.Memory, Microsoft.Bcl.Memory,
    Microsoft.Bcl.HashCode, Microsoft.Bcl.Cryptography and System.Formats.Asn1.
- **Mono:** the netstandard2.0 build runs on Mono too, and CI runs the unit tests on Mono 6.12. Mono has no ECDSA and
  no RSASSA-PSS: miPDFlib verifies such signatures with code of its own there, and signing with them throws
  `PlatformNotSupportedException` – sign through an `ExternalSigner` instead. `CertificateSigner.FromPfx` reads PKCS #12
  files itself on Mono, which cannot read the PBES2 files of OpenSSL 3 and current Windows. See
  [Platforms](docs/guide/platforms.md#mono). The documents of the PDF/A, PDF/UA and e-invoice tests are also created
  on Mono and validated with veraPDF, OpenSSL and Mustang, and the fuzzer runs on Mono every night.
- **`ExternalSigner`:** a base class for `IExternalSigner` that implements the optional members – `SignHash` with an
  RSA padding and `SignData` – as the default implementations of the interface do. On .NET Framework interfaces have
  no default implementations, so a signer derives from it there.
- **Validation warnings:** `SignatureValidationResult.Warnings` lists what the validation accepted but other
  validators may judge differently, and `ToString()` includes it. A time-stamp token encoded as PKCS #7 did, without
  the OCTET STRING around the TSTInfo that RFC 5652 requires – SignedCms of .NET Framework writes it so – is still
  used, with a warning: EU DSS, for one, leaves such a time-stamp out and sees a lower PAdES level.

### Changed

- **Unicode 16.0 everywhere:** text shaping, line breaking and the analysis of text use the general categories of
  Unicode 16.0, the version of miPDFlib's other Unicode tables, on every target framework instead of those of the
  runtime (Unicode 15.0 on .NET 8, 8.0 on .NET Framework).
- **Indic scripts:** the syllables are found by an automaton of the syllable grammar instead of regular expressions,
  with the same results, in time linear in the length of the text on every platform.

### Fixed

- **Encryption:** with the .NET 8 build, an AES-encrypted string or stream of 16 to 31 bytes (an initialization
  vector and no whole block) threw `IndexOutOfRangeException`. It is read as empty, as with .NET 10.
- **Unpaired surrogates:** text with an unpaired surrogate threw `ArgumentException` when it was shaped for a
  TrueType font (right-to-left or Indic text, combining marks, ligatures); the surrogate is shaped as U+FFFD now, as
  UTF-8 writes it. `PdfName.Get` turns an unpaired surrogate
  into U+FFFD as well: two names that differed only there were two keys of a dictionary but one key in the saved
  file.
- **Rendering:** text in a font that is not embedded was not drawn, with a warning of damaged content, when a code
  of it had an unpaired surrogate as `ToUnicode` entry or glyph name. Glyph names `uniD800` to `uniDFFF` name no character, as the Adobe Glyph List specification
  says, also for text extraction.
- **Arabic and other joining scripts:** with the .NET 8 build, a mark that is new in Unicode 16.0, such as U+0897
  ARABIC PEPET, broke the joining of the letters around it.
- **Certificate encryption:** opening a document that another program encrypted for an EC key (ECDH key agreement)
  with that certificate threw `ArgumentException` with the .NET 8 build when the certificate came from a PKCS #12
  file. Such documents open where the platform's CMS decrypts the entry; otherwise `PdfPasswordException` says that
  the document is encrypted for the certificate but its private key cannot decrypt it here.
- **Signatures:** a signed attribute of the wrong type, such as a message digest that is no OCTET STRING, is still a
  format failure, but the result now has the signer certificate and the other details; before, the validation of
  the signature stopped there.
- **Redaction:** an image that an area covers partly was decoded, cleared and compressed again for every time the
  page drew it, and every drawing got a copy of its own: a content stream of 100 KB that drew its images three
  thousand times took seconds and hundreds of MB. Drawings at the same place now share one copy, and an image is
  decoded once per page.

## 1.10.0

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.10.0. It reads and writes
documents whose embedded files are encrypted apart from the rest (`/EFF`, in Acrobat "Encrypt only file
attachments"), reports the font problems of PostScript programs, and fixes the bugs that the new regression corpus,
property-based tests, mutation testing and a check with files written by Acrobat found. The web API sample creates
and checks ZUGFeRD / Factur-X e-invoices, and [How miPDFlib is tested](docs/TESTING.md) describes all tests. The
public API is extended (`PdfDocument.EmbeddedFilesNeedPassword`, `PdfEncryptionOptions.EncryptEmbeddedFilesOnly`),
nothing is removed; existing code compiles as before. Changes of behaviour to check when updating:

- Text in the standard font ZapfDingbats has other widths, those of Adobe's font metrics.
- Text in the standard font Symbol without a font program is extracted as Greek letters and symbols instead of the
  Latin letters of its codes.
- Encrypting with RC4 raises the PDF version (1.4; 1.5 with certificates or unencrypted metadata), and RC4 with
  unencrypted metadata is written with revision 4.
- Documents read from a file throw `ObjectDisposedException` after `Dispose` instead of `PdfException`.
- A stream whose `/Length` is missing or does not end at `endstream` reports the warning `StreamDamaged`.
- Documents whose embedded files only are encrypted open without a password; before, they could not be opened
  without it.

### Added

- **Encryption, embedded files (`/EFF`):** Embedded files encrypted with a crypt filter of their own are read and
  written with it. Before, `/EFF` was ignored: such embedded files were decrypted as the other streams, and the data
  of the attachments came out wrong.
  - Documents whose embedded files only are encrypted (`/StmF` and `/StrF /Identity`, the crypt filter of `/EFF` with
    `/AuthEvent /EFOpen`; in Acrobat "Encrypt only file attachments") open without a password, as the standard
    describes. Before, they could not be opened without the password at all.
  - `PdfDocument.EmbeddedFilesNeedPassword` tells that such a document was opened without its password. Its pages and
    the rest of it are read and changed as usual. `PdfAttachment.GetData` throws a `PdfPasswordException`, and so
    does a complete save; an incremental save works while the embedded files are left as they are.
  - New option `PdfEncryptionOptions.EncryptEmbeddedFilesOnly` writes such documents, with passwords or for
    certificates (PDF 1.6, with AES-256 2.0).
  - Embedded files are recognized by `/Type /EmbeddedFile`, which is optional: the embedded files of the
    EmbeddedFiles name tree count without it, and saving gives the embedded files of all file specifications the
    type.
  - A stream with a `/Crypt` filter of its own is encrypted with the crypt filter it names. Before, every name other
    than `/Identity` meant the crypt filter of the streams.
  - The regression corpus has a file whose two embedded files only are encrypted, one of them without `/Type`.
- **Web API sample, e-invoices:** `POST /invoices?format=zugferd` creates a ZUGFeRD / Factur-X e-invoice (PDF/A-3b
  with the CII XML of the EN 16931 profile) from the same JSON request as the visible invoice, with seller, buyer,
  VAT and payment terms; `POST /einvoices/check` reports the profile of an uploaded e-invoice, the business terms of
  its XML that its pages do not show, and its PDF/A-3b issues. CI creates the e-invoice of
  `samples/MiPdf.WebApi/zugferd-invoice.json` with the API and validates it with Mustang.
- **PostScript, diagnostics of fonts:** `PostScriptConverter` reports the font problems of a program in
  `PdfDocument.Diagnostics`: a font the program uses but does not define, with the standard font that replaces it
  (`FontSubstituted`, Information, on the page that first uses it); `charpath` with such a font, which has no
  outlines, so its glyphs are left out of the path (`FontMissing`, Warning); and a font that could not be written to
  the PDF, whose text is shown with Helvetica (`FontDamaged`, Warning). Before, nothing showed that a font was
  replaced.

### Fixed

- **Streams with a crypt filter of their own:** A stream whose first filter is `/Crypt` with a crypt filter of `/CF`
  is decrypted and encrypted with the file key itself, as Acrobat writes embedded files: the standard adds the object
  number to the key only for strings and streams without such a filter (ISO 32000-2, 7.6.3.1, Algorithm 1). Before,
  the key of the object was used, so attachments that Acrobat encrypted with AES-128 ("Encrypt only file
  attachments") came out empty. AES-256 has no keys of objects and was not affected. The regression corpus has such a
  file. Found by a check with files written by Acrobat.
- **Repairing files:** A file whose cross-reference table gave the wrong offset for the catalog could not be opened
  ("The document has no catalog"). The repair that scans the file for its objects started while the catalog was
  being read, and then could not read the catalog itself. Such files now open, with the warning `XrefRepaired`.
  Found by the new regression corpus.
- **Text of the Symbol font:** Text in the standard font Symbol without a font program was extracted as the Latin
  letters of its codes ("abgd" instead of "αβγδ"). It is now decoded with the built-in encoding of the font, from
  Adobe's table of Symbol to Unicode, as ZapfDingbats text already was. Found by the new regression corpus.
- **Stream lengths:** A stream whose `/Length` is missing or does not end at `endstream` is still read up to
  `endstream`, but this is now reported (`StreamDamaged`, Warning). Before, there was no diagnostic. Found by the new
  regression corpus.
- **Reading numbers:** Real numbers were read up to one unit in the last place away from the nearest `double`
  ("0.87" as 0.8700000000000001, "-.7" as -0.7000000000000001), as the digits after the point were added one by one.
  They are now read as the nearest `double`. Pages with transparency, for example, were rendered with some colors 1
  off after the document was saved and read again. Found by the new property-based tests.
- **Encryption:** A document encrypted with AES-256 whose `/OE` or `/UE` entry is shorter or longer than the 32 bytes
  the standard requires threw a `CryptographicException` when its text or streams were read; it now throws a
  `PdfException` if the entry is shorter, and bytes after the first 32 are ignored, as after `/O` and `/U`.
- **Encryption, RC4 with unencrypted metadata:** `PdfEncryptionAlgorithm.Rc4_128` with `EncryptMetadata = false`
  wrote revision 3, which cannot leave the metadata unencrypted (`/EncryptMetadata` has a meaning from `/V 4` on
  only): other readers decrypted the unencrypted XMP metadata and could not read it. Such documents are now written
  with revision 4 and an RC4 crypt filter (PDF 1.5). Found by mutation testing.
- **Encryption, PDF version:** Encrypting with RC4 or with certificates and RC4 left the PDF version as it was; it is
  now raised to the version that introduced the encryption: 1.4 for RC4 with a 128-bit key, 1.5 for crypt filters
  (certificates, RC4 with unencrypted metadata), as before 1.6 for AES-128 and 2.0 for AES-256.
- **Encryption, RC4 crypt filters:** Documents encrypted with revision 4 and an RC4 crypt filter whose key length is
  given only in the crypt filter could not be opened ("Invalid password"): the length was read from `/Length` of the
  encryption dictionary only, 40 bits if it was missing. The length is now taken from the crypt filter, in bytes as
  the standard security handler gives it (values from 40 on as bits, as the standard gives 128 and 256 for AES), else
  from the encryption dictionary, else 128 bits; the regression corpus has a file with a 40-bit key in a crypt filter.
  Found by mutation testing.
- **Encryption, owner password:** Documents encrypted with RC4 (revision 3 or 4) and a key shorter than 128 bits
  could not be opened with the owner password, only with the user password: the 50 rounds of MD5 that give the key
  of `/O` hashed all 16 bytes instead of the first bytes of the key length. They now hash these, as xpdf, Ghostscript
  and MuPDF do. Documents encrypted by miPDFlib have 128-bit keys and were not affected. Found by mutation testing.
- **TIFF predictor:** Streams with the TIFF predictor (`/Predictor 2`) and 1, 2, 4 or 16 bits per component were
  returned with the differences as they were, so such images were drawn wrong; only 8 bits were decoded. All bit
  depths are now decoded, compared with Ghostscript pixel for pixel. Found by mutation testing.
- **Disposed documents:** Reading or saving a document read from a file (`PdfOpenOptions.ReadFromFile`) after
  `Dispose` threw a `PdfException` ("Text extraction failed"), as if the file were damaged; it now throws
  `ObjectDisposedException`. `Dispose` also closes the file of a document with data before its `%PDF-` header
  (such as print job data); before, the file stayed open until the garbage collector released it.
- **Rendering, Type 1 fonts:** A line or curve that a glyph draws right after `hsbw` or `closepath` without a move
  started at the origin or at the start of the subpath; it now starts at the current point (the side bearing after
  `hsbw`; `closepath` does not move it), as the Type 1 specification and FreeType have it.
- **Rendering, CFF fonts:** The charstring operator `index` with a negative argument put 0 on the stack; it now copies
  the top element, as the Type 2 charstring specification says.
- **PostScript, Type 1 fonts:** `charpath` drew a flex (the standard OtherSubrs) at the start of a subpath from the
  wrong point, and placed the accent of a character composed with `seac` without the side bearing of the character;
  both now as FreeType and Ghostscript draw them.
- **PostScript, CIDFontType 0:** Charstrings of font dictionaries without `lenIV` were read as not encrypted; `lenIV`
  now defaults to 4 as in Type 1 fonts (FreeType and Ghostscript do the same). Before, such glyphs had no width and
  `charpath` gave no outlines.
- **PostScript, `pathbbox`:** A `moveto` at the end of the path was part of the box; it is now left out unless it is
  the whole path, as in Ghostscript. Text measured with `charpath pathbbox` reached up to the current point after the
  last glyph.
- **ZapfDingbats:** The standard font knew the widths of only seven glyphs and gave all others 788/1000 em, and three
  of the seven were wrong (the check mark "4" 760 instead of 846, the cross "8" 846 instead of 677, the diamond "u"
  759 instead of 788); it now has the widths of all 202 glyphs from the Adobe Core 14 AFM file. This changes text
  written with `PdfStandardFont.ZapfDingbats` (`GetTextWidth` and the `Widths` of the font), text read from PDFs
  whose ZapfDingbats font has no `Widths`, and `stringwidth` in PostScript. Check boxes draw their symbols as vector
  graphics and look the same.

### Project

- New page [How miPDFlib is tested](docs/TESTING.md), also in the README: the unit, property and corpus tests, the
  external validators in CI, fuzzing, mutation testing, coverage, the checks made during development and what the
  tests do not show.
- CI measures the line and branch coverage of the libraries (coverlet, on Linux with .NET 10: 89.8 % of the lines and
  74.4 % of the branches, 87.1 % and 70.5 % when the job was added) and writes a summary by library, folder and file
  into the job summary; it does not fail on a threshold. The time limits of the tests are scaled for the instrumented run (`MIPDF_TEST_TIME_SCALE`), the time limit of
  rendering in the memory limit tests too.
- New tests: every entry of the encryption dictionary of documents encrypted with passwords (AES-256, AES-128,
  RC4) and for certificates, removed or replaced in turn by other values and damaged versions of itself, and a damaged
  trailer only give `PdfException`; separate documents read, rendered, filled and signed on many threads at once give
  the results they give one after the other, also with one font shared by all; documents read from a file throw
  `ObjectDisposedException` after `Dispose`. The error handling guide says what is thread-safe.
- New tests for the font programs: the charstring operators of CFF (Type 2) and Type 1 fonts with subroutines, flex,
  hint replacement, `seac` and all encodings of numbers; the structures of CFF fonts (INDEX offsets of all sizes,
  charsets, encodings, CID-keyed fonts with FDSelect, damaged offsets) and of Type 1 programs (binary, hexadecimal and
  PFB, `lenIV`), with the outlines compared to those of the Type 1 interpreter of miPDFlib.PostScript; on the
  PostScript side TrueType outlines (off-curve points, composite glyphs), CIDFontType 0 glyph data after
  `StartData`, the CID maps of CIDFontType 2, CMaps with all their blocks, the mappings of composite fonts, `Metrics`
  and the widths of the standard fonts.
- New property-based tests of whole documents (FsCheck, new inputs on every run):
  - Pages of any size and rotation keep their boxes when saved.
  - Random sequences of page operations (add, insert, remove, move, reorder with repeated pages, import, rotate)
    give the pages of a model of the document, in a page tree that has each page once and the fonts of its content.
  - Incremental updates leave the file before them unchanged, and every version opens with its own pages.
  - Saved files have a cross-reference table entry for each object they reference, and no object of a removed page.
  - Text of the standard fonts and of an embedded TrueType font (Latin, Greek, Cyrillic) is extracted as written.
  - What is drawn after a graphics state is restored is not changed by random drawing within it, and rendering
    gives the same pixels after saving.
  - Real numbers of any number of digits are read as the nearest `double`.
- New regression corpus ([tests/MiPdf.Tests/Corpus](tests/MiPdf.Tests/Corpus/README.md)): 37 synthetic PDF files,
  sorted by feature (file structure and damaged files, text, graphics, images, encryption, navigation and forms, files
  of other producers).
  - A Python script writes the files without miPDFlib, each with a JSON file of its expected results: what the script
    put into the file, the text as confirmed by Ghostscript and pdftotext (encrypted files with the user and the owner
    password), and grids of the mean gray of the pages as Ghostscript renders them.
  - The tests open, read, render and save every file.
  - Every bug found in reading, text extraction or rendering gets a file in it.
- Mutation testing with Stryker.NET 5.2.0 (pinned in `dotnet-tools.json`), every week in the new workflow
  `mutation.yml`, which keeps the HTML reports and fails on no score, and locally (CONTRIBUTING.md says how): it
  changes the code that reads files (lexer, parser, cross-reference tables, object store, repair), the stream
  filters and the standard security handler one change at a time and runs the tests on each change. The tests
  detected 76.3 % of these mutants before and 92.5 % now; those left change error messages, or cases that cannot
  occur or give the same result.
  Of the mutants of the encryption code with certificate encryption and the encryption settings of documents, they
  detected 83.0 % before and 93.3 % now; besides those of that kind, the recipients with keys agreed by ECDH or
  named by subject key identifier are left, which miPDFlib does not write. The new tests for what they did not
  detect found the last five bugs under Fixed:
  - Lexer and parser: literal and hexadecimal strings, names, stray delimiters, and damaged objects, which are read
    as far as they go.
  - File structure: cross-reference tables with several subsections, without the `trailer` keyword or beginning at
    object 1; objects added between saves and replaced missing objects; object headers found by the repair; stream
    data read up to `endstream` with every end of line and a missing or wrong `/Length`; changes after signing in
    documents with object streams.
  - Filters: Flate data without the zlib header, ASCII85, ASCIIHex and RunLength at their edges, LZW with codes of
    every length (with and without clear codes and early change, compared with Ghostscript), the limits of decoded
    data and of filters per stream, PNG and TIFF predictors of every bit depth.
  - Encryption: strings in arrays and dictionaries, streams with a `/Crypt` filter, the random owner password when
    none is given, AES-256 passwords of more than 127 bytes, test vectors of the password hash of revision 6
    (confirmed with pypdf), and the encryption dictionaries of the corpus files with entries changed (the key length
    of crypt filters in bits, `/StmF` or `/StrF` `/Identity` or missing, longer `/O` and `/U`, shorter `/OE` and
    `/UE`, revision 2 with another `/Length`, other security handlers), crypt filters with `/CFM /None`, and AES data
    without valid padding.
  - Certificate encryption: the file key computed as the standard says, independently of miPDFlib (SHA-1 and
    SHA-256, unencrypted metadata, key lengths in bits and bytes, the entry for the certificate among others), the
    older form with `/Recipients` in the encryption dictionary (`adbe.pkcs7.s4`), the entries of the encryption
    dictionary written, the PDF version, and the kinds of keys named in the quantum safety report.
  - Seven new corpus files: AES-256 of revision 5, AES-128 and RC4 crypt filters with unencrypted metadata, RC4 with
    40 bits in a crypt filter and in revision 3 without `/Length` and with object numbers and generations of more
    than one byte, and hybrid files whose hidden objects are free in the same section or in an update section.

## 1.9.2

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.9.2. A maintenance release
from a new check in CI, which reads every invoice of the ZUGFeRD corpus: text extraction no longer splits words and
numbers at spaces that some invoice generators draw over the letter before them, and the checks of incoming
e-invoices recognise ZUGFeRD 1.0 COMFORT and report fewer values that the invoice does show. The public API is
the same as in 1.9.1.

### Fixed

- **Text extraction:** A space a PDF draws over the letter before it – some invoice generators move back after each
  space – no longer splits a word or a number: "Nr. 4 71102 vom 0 5.03.2018" is now "Nr. 471102 vom 05.03.2018", as
  Ghostscript reads it. A gap after such a space is still found from the positions of the letters.
- **`FacturX.DetectProfile`** recognises the guideline ID of ZUGFeRD 1.0 COMFORT
  (`urn:ferd:CrossIndustryDocument:invoice:1p0:comfort`) as `EN16931`, as `GetProfile` does for the metadata; it
  returned null.
- **`FacturX.CheckConsistency`** finds a seller or buyer name of several lines if each line appears ("Herrn" and
  "Name: Max Mustermann"), and the total VAT (BT-110) as the VAT amounts of the rates (BT-117) that add up to it, as
  invoices with several rates often show it.

### Project

- CI reads every invoice of the [ZUGFeRD corpus](https://github.com/ZUGFeRD/corpus) (at a fixed commit: 125 invoices
  of ZUGFeRD 1.0, 2.0, 2.1 / Factur-X and XRechnung, every profile), saves it again and signs it, and compares the
  attached XML, the profiles and the findings of `CheckConsistency` with `tests/MiPdf.EInvoice/expected.txt`. It
  creates an invoice of every profile from invoices of the corpus; Mustang validates them, two of them also signed,
  and signed invoices of ZUGFeRD 1.0, 2.0 and Factur-X of the corpus. The fixes above come from this check: before,
  `CheckConsistency` reported values in 15 invoices that their PDF does show, and `DetectProfile` returned null for 12.
  The findings left are values the PDF of the sample shows differently or not at all.

## 1.9.1

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.9.1. A maintenance release:
miPDFlib works in Blazor WebAssembly, and the checks of incoming e-invoices are more precise – `CheckConsistency`
compares more values of the XML with the visible invoice and no longer reports the masked account of a direct debit,
and `GetProfile` reads the profile of every ZUGFeRD version. The public API is the same as in 1.9.0.

### Fixed

- **Blazor WebAssembly:** Saving a PDF, embedding a file (including a Factur-X invoice) and adding a file
  attachment annotation no longer fail when .NET's MD5 implementation is unavailable in the browser.
  New file identifiers use 16 random bytes. Embedded files keep their MD5 checksums. Contributed by @ipax77 (#26).
- **E-invoices – direct debit:** `FacturX.CheckConsistency` compared every IBAN of the XML with the visible invoice,
  also the buyer's account debited by direct debit (BT-91), and reported it as the payment account (BT-84) when the
  invoice showed it masked, as most do ("DE75 **** **** **** 6199"). Only the payee's account is checked now.
- **E-invoices – VAT identifier or tax number:** `CheckConsistency` reported the seller VAT identifier (BT-31) of an
  invoice that states the tax number instead, as German invoices may (§ 14 (4) UStG). Of the VAT identifier and the
  tax number (BT-32) one is enough now; both are reported if neither appears.
- **E-invoices – profile of older ZUGFeRD versions:** `FacturX.GetProfile` returned null for ZUGFeRD 1.0 and 2.0
  invoices, whose XMP metadata use their own namespaces, and for metadata that state the conformance level as an
  attribute (`fx:ConformanceLevel="EN 16931"`) – both valid XMP. It reads all of them now, ignores case and spaces in
  the level ("EN16931") and gives `EN16931` for the ZUGFeRD 1.0 level COMFORT.

### Changed

- **E-invoices – more values compared:** `CheckConsistency` also looks for the payment due date (BT-9; found as a
  date or as a term in days from the issue date, "zahlbar innerhalb von 14 Tagen", "net 14 days"), the buyer
  reference (BT-10, the Leitweg-ID of an XRechnung), the payment reference (BT-83) and the BIC of the payee (BT-86,
  with or without the branch code XXX); like the IBAN, the payment reference is a value a payment is made with.
  Invoices whose XML has these values but whose PDF does not show them get new findings.

## 1.9.0

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.9.0. It adds the redaction
of text outside the pages and the removal of hidden information, an overall verdict of a signature after
ETSI EN 319 102-1 and content time-stamps; online revocation checking falls back on the validation data stored in the
document, and signing keeps every PDF/A level conforming. The public API is extended, nothing is removed; existing
code compiles as before. Three changes of behaviour to check when updating: `RedactText` also replaces or removes the
text outside the pages (bookmarks, metadata, attachments, signatures and links that contain it);
`SignatureValidationResult.ToString()` shows the verdict and its reason instead of "valid" or "INVALID"; and signing
or redacting a PDF/A, PDF/UA or PDF/X document with text in a standard font, which is not embedded, throws a
`PdfException`.

### Added

- **Text redaction outside the pages:** `RedactText` now also replaces the matches in bookmark titles, the document
  information, the XMP metadata of the document and of every object that has some, page labels and layer names (with
  `RedactionOptions.OverlayText`, or removes them if it is null; a date that contains a match is removed, the
  identification of PDF/A, PDF/UA and PDF/X stays). It removes embedded files whose name or description contains a
  match, XFA forms whose data contains one, signatures whose signer name, reason, location or contact information
  contains one, file attachment annotations and links whose file or address contains one (with `RemoveAnnotations`,
  the default), and bookmark links to such addresses. `RedactionResult.DocumentTextsRedacted` counts the texts
  replaced or removed, `AttachmentsRemoved` the embedded files removed, and `AnnotationsRemoved` also the signatures,
  file attachment annotations and links; `Warnings` names the embedded files whose content is not searched and says
  whether the document has JavaScript.
- **Removing hidden information** (`PdfDocument.RemoveHiddenInformation`, `HiddenInformationOptions`), like "Remove
  hidden information" in Acrobat: metadata (the document information and XMP metadata except the title, the language,
  the dates and the identification of standards; the XMP metadata of all other objects), embedded files, active content, the
  content of hidden layers and hidden annotations, content outside the crop box, private data of applications
  (`/PieceInfo`) and thumbnails. The pages look as before; PDF/A and PDF/UA documents stay conforming (PDF/A-4f
  without its embedded files becomes PDF/A-4). Returns the kinds of information removed.
- **Overall verdict of a signature** (`SignatureValidationResult.Verdict`, `VerdictReason`): `Passed`, `Failed` or
  `Indeterminate`, following the validation of ETSI EN 319 102-1, with the reason – for example
  `IntegrityFailure`, `DisallowedChanges`, `CertificateNotTrusted`, `CertificateRevoked`, `RevocationUnknown` or
  `WeakAlgorithm`. A signature passes only if it is intact, was not changed afterwards in a way it does not permit,
  its chain leads to a trusted certificate, no certificate was revoked or had expired at the time the signature
  provably existed, the revocation status is known (from validation data that cover that time, or online) and no
  weak algorithm is used. `ToString()` shows the verdict and its reason after the field name (for example
  `Signature1: FAILED (IntegrityFailure), …`) instead of "valid" or "INVALID".
- **Content time-stamps** (`PdfSignatureOptions.ContentTimestampClient`; `CmsUtil.CreateContentTimestamp` for two-step
  signing): a time-stamp of the document taken before signing, included as a signed attribute (content-time-stamp,
  ETSI EN 319 122-1). The validator verifies it and checks its authority (`ContentTimestampTime`,
  `IsContentTimestampTrusted`): a signature that it proves to be made after its certificate was revoked or had expired
  fails (`CertificateRevoked`, `CertificateExpired`), and one whose content time-stamp is later than the time-stamp
  that proves when the signature existed is indeterminate (`TimestampOrderFailure`). `PdfLtv` adds the validation
  data of its authority too.

### Changed

- **Online revocation checking falls back on the stored validation data:** with `RevocationMode.Online`, where no
  responder answers or its answer cannot be verified, the OCSP responses and CRLs stored in the document (DSS,
  `adbe-revocationInfoArchival`) count – a revocation they show, and a good status if they cover the time of
  validation. Before, the status was unknown then, so that archived documents whose responders no longer answer had to
  be validated without online checking.
- **Signing and redacting PDF/A, PDF/UA and PDF/X documents with text in a standard font throws a `PdfException`:**
  a visible signature whose text is in `PdfSignatureAppearance.Font` and a redaction whose overlay text is in
  `RedactionOptions.OverlayFont` need an embedded font (`PdfTrueTypeFont.FromFile`) in a document that is or claims to
  be PDF/A, PDF/UA or PDF/X. The default, Helvetica, is not embedded, so the document no longer conformed. The
  exception comes before anything is signed or redacted; an appearance without text (an image only) and a redaction
  without overlay text need no font.

### Fixed

- **Invisible signatures and document time-stamps in PDF/A-1:** their fields get an empty appearance of size 0×0, as
  Acrobat gives them. PDF/A-1 requires an appearance for every form field, so a PDF/A-1 document with an invisible
  signature, a document time-stamp (PAdES B-LTA) or a second signature no longer conformed (veraPDF: rule 6.9-2).
  `CheckPdfA` reports such a field for PDF/A-1 now.

- **Redaction in tagged documents:** the boxes and overlay texts are artifacts. They were content outside the logical
  structure, which PDF/UA does not allow.
- **Redaction and the logical structure:** a structure element left without content when an annotation or a form
  field is removed goes too. A Form element without its widget does not conform to PDF/UA.
- **Redaction, thumbnails and private data:** a redacted page loses its thumbnail and the private data of the
  application that made it (`/PieceInfo`), and redacted copies of images and forms no longer take over those of the
  original or its XMP metadata – they could show or hold the redacted content. The thumbnails in the XMP metadata of
  the document are removed as well.
- **Layout analysis and Markdown of numbered pages:** blocks at the top or the bottom of the pages that repeat with
  numbers other than the page number changing are content, not headers or footers. The titles of reports with a page
  each ("Region 2 Sales", "Report 002") and a first paragraph that also stood in the top tenth of the page were left
  out of documents of two pages or more. Only page numbers change in a running header or footer ("2 A. Author et al.",
  "Form W-4 (2026) Page 3"); a counter with leading zeros ("002") is no page number.
- **Tables without rules:** columns set closer together than 1.5 em are split where no row crosses the gap between
  them and the gap separates words in three rows or more. An amount set flush right next to a status set flush left
  was read as one column; result tables of scientific papers and timetables lost columns the same way.
- **Redaction of web addresses:** `RedactText` also finds the text in the percent-encoded address of a link on a page
  or of a bookmark ("Müller" written as M%C3%BCller, a space as %20, as a URI in PDF is 7-bit ASCII). Such a link was
  left in the document, with the text in it.
- `RemoveActiveContent(removeEmbeddedFiles: true)` also removes the pop-ups and replies of the file attachment
  annotations it removes: they referred to the annotation and so kept the embedded file in the saved document.
- Signature validation: a signature whose time-stamp is invalid is checked for changes after signing too
  (`ChangesAfterSigning`); before, the list stayed empty for it.
- `RedactText` draws no box over a match in a hidden layer that no visible text overlaps. The text was removed, but
  the box showed where hidden text had been, on a page that otherwise looked as before.

### Project

- CI validates a document of every PDF/A and PDF/UA level miPDFlib creates with veraPDF on every push: PDF/A-1a to
  4f, PDF/UA-1 and PDF/UA-2, alone, combined, signed, and redacted without hidden information, with text, a link, a
  list, a table, an image, form fields and attachments (`tests/MiPdf.Conformance`). OpenSSL verifies the signatures of
  the signed ones, from the signed bytes and the signature container that a script independent of miPDFlib takes from
  the file. Signed are PDF/A-1b (invisible ECDSA seal), 2b, 3b (visible ECDSA seal), 4 and PDF/UA-1 with PDF/A-2a.
- [SUPPORT.md](SUPPORT.md) says where to get help and what response times to expect.

## 1.8.3

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.8.3. A maintenance release:
on .NET 8, miPDFlib no longer brings in a package version with a known vulnerability. Nothing else changes; the public
API is the same as in 1.8.2.

### Changed

- miPDFlib depends on System.Security.Cryptography.Pkcs 10.0.16 (before: 10.0.15). On .NET 8, version 10.0.15 brings
  in Microsoft.Bcl.Cryptography 10.0.15, which has a known vulnerability
  ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)); NuGet's audit reports it as NU1903.
  Applications on .NET 8 that stay on miPDFlib 1.8.2 or earlier can reference Microsoft.Bcl.Cryptography 10.0.16
  directly; on .NET 10 the package is not used.

## 1.8.2

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.8.2. It adds PDF/A level A,
PDF/A-4e and PDF/X, a check of what a quantum computer could break in a document, the validation of ML-DSA
post-quantum signatures and, as an experimental feature, signing with ML-DSA. An incremental save without changes
appends nothing, and pages rendered in parallel no longer lose text. The public API is extended, nothing is removed;
existing code compiles as before, except `new CertificateSigner(certificate, null)` with the .NET 10 build, which is
now ambiguous – write `new CertificateSigner(certificate)`.

### Added

- **PDF/A level A** (`PdfAConformance.PdfA1A`, `PdfA2A`, `PdfA3A`): a complete logical structure on top of level U.
  Setting it enables tagging like `UAConformance`, saving adds the annotations to the structure tree, and
  `CheckPdfA` reports content that is neither tagged nor an artifact. Validated with veraPDF.
- **PDF/A-4e** (`PdfAConformance.PdfA4E`, engineering): arbitrary attachments, 3D and RichMedia annotations.
  `CheckPdfA` now also reports Sound, Movie and Screen annotations, and 3D and RichMedia annotations outside PDF/A-4e.
- **PDF/X** (`PdfDocument.XConformance`: `PdfXConformance.PdfX1A` for PDF/X-1a:2003, `PdfX3` for PDF/X-3:2003,
  `PdfX4` for PDF/X-4) with the printing condition as `PdfDocument.OutputIntent` (`PdfOutputIntent`: an ICC output
  profile and its identifier, or for PDF/X-1a a registered condition without profile). Saving writes the
  identification, the trapping state, the output intent, XMP metadata and a `TrimBox`, and maps RGB colors to sRGB
  with `DefaultRGB` for a CMYK printing condition. `CheckPdfX` and `PdfXChecker` report what the part does not allow
  (RGB in PDF/X-1a, transparency in PDF/X-1a and -3, fonts not embedded, annotations on the page, ...). PDF/X can be
  combined with PDF/A-1 to -3 and PDF/UA-1; the output intents then share one profile.
- `PdfDocument.OutputIntent` also replaces the sRGB output intent of PDF/A documents, e.g. to archive a document for
  print with a CMYK printing condition.
- `PdfDocumentInfo.Trapped` (true, false or null for unknown) and `PdfDocument.GetPdfXVersion()`.
- **Post-quantum cryptography**, first steps: `PdfDocument.CheckQuantumSafety()` lists what a quantum computer could
  break in a document – signatures and time-stamps with RSA, DSA, ECDSA or EdDSA that no later document time-stamp
  with ML-DSA or SLH-DSA protects, encryption for certificates (RSA key transport, ECDH; "harvest now, decrypt
  later"), password encryption with AES-128 or RC4. `SignatureValidationResult.HasQuantumVulnerableAlgorithm` and
  `IsProtectedByQuantumSafeTimestamp` tell it per signature.
- **ML-DSA signatures are verified** (FIPS 204, RFC 9882; ML-DSA-44, -65 and -87) by the .NET 10 build where the
  operating system supports ML-DSA (Windows with post-quantum CNG, Linux with OpenSSL 3.5 or later): signatures,
  signature and document time-stamps, certificate chains, OCSP responses and CRLs. Elsewhere `Errors` says that the
  signature cannot be verified on this platform. SLH-DSA is recognized but not verified yet. Signatures made by .NET
  and by OpenSSL 3.5 are tested; OpenSSL 3.5 and 4.0 verify those made with .NET.
- **Signing with ML-DSA**, experimental (diagnostic `MIPDF001`): with the .NET 10 build,
  `new CertificateSigner(certificate, mlDsaKey, chain)` makes PAdES signatures with ML-DSA-44, -65 or -87 – a CMS as
  RFC 9882 specifies, pure ML-DSA over the signed attributes with SHA-512 – also with time-stamps, validation data and
  document time-stamps up to B-LTA. `IExternalSigner.SignData` lets HSMs and signing services sign with ML-DSA, also
  with the .NET 8 build, and `CmsUtil.AssembleSignedData` accepts raw ML-DSA signature values. Experimental because
  the PDF specification does not include ML-DSA yet and Adobe Acrobat and most validators do not verify it; OpenSSL
  3.5 and 4.0 verify the signatures.

### Changed

- The trapping state of the document information (`/Trapped` `True` or `False`) is kept when saving PDF/A and PDF/UA
  documents and repeated in the XMP metadata (`pdf:Trapped`, declared as extension for PDF/A-1 to -3); before, it was
  removed. `/Unknown` is still removed.

- An incremental save without changes appends nothing: the file stays as it is, byte for byte. The modification date
  and the producer note ("; modified with miPDFlib") are set only if an incremental save appends changes. Before, such
  a save appended the document information with a new date and the note – or, with `UpdateModificationDate` and
  `UpdateProducer` switched off, an empty cross-reference section – so a signature no longer covered the whole
  document, and whether the date changed depended on the second the save fell into. A repaired file still gets the
  update that lists its objects, without a new date or note. Full saves are unchanged.

### Fixed

- `UpdateModificationDate = false` is respected for documents with `Conformance`, `UAConformance` or `XmpExtensions`;
  their modification date was set to the current time on every save.
- Pages rendered in parallel no longer lose text in fonts that are not embedded. The installed fonts that stand in
  for them are shared, and one rendering could read their glyph locations and names while another was still filling
  them in, find no outline and leave the text out. A rendering test that failed once now and then led to this.

## 1.8.1

All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.8.1. A maintenance release:
very large real numbers are written correctly again, miPDFlib uses the current version of
System.Security.Cryptography.Pkcs, and the packages are the first with a build provenance attestation. The public API
is unchanged.

### Added

- The packages of every GitHub release get a SLSA build provenance attestation of the release workflow:
  `gh attestation verify <package> --repo Mibuw/miPDFlib` checks that a package was built from this repository. The
  packages on nuget.org have the same content and, in addition, nuget.org's repository signature, so their files
  differ from the attested ones.

### Changed

- miPDFlib depends on System.Security.Cryptography.Pkcs 10.0.15 (before: 10.0.14).

### Fixed

- Real numbers of 10^15 and more are written with all the digits of their integer part. Before, they kept 15
  significant digits, and the largest ones (near the end of the range of `double`) were read back as infinity and
  written as 0 by the next save. Found by the new property-based tests.

## 1.8.0

Security fixes of the audit of 1.7.0, continued: rendering (F-09 and F-10 in `docs/SECURITY-AUDIT.md`), PostScript
conversion (F-12), text for language models (F-13), F-15 to F-20, the supply chain (S-01 to S-05), F-21, found by the
fuzzer after the audit, and F-22 to F-26 – all findings are fixed with this release. All three packages (miPDFlib,
miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.8.0. Update if your application processes documents from
untrusted sources. The new limits are on by default and can be raised or switched off (see "Changed"): rendering now
has a time limit and a memory limit; a page that takes longer than 60 seconds raises a `PdfException`. Text
extraction, search, layout analysis, free space and redaction have a time limit of 60 seconds and a limit of 1,000,000
glyphs per page by default, path extraction a time limit and a limit of 5,000,000 path segments, image extraction a
time limit and a limit of 100,000 images. An object read from a document may have at most 1,000,000 elements, and all
objects of a document together at most that plus one per byte of the file. Active content that a PostScript program
creates with pdfmark is removed by default, signature validation reports weak algorithms, and messages escape control
characters.

### Added

- `PdfRenderOptions.MemoryLimit` (default 1 GiB, `null` for no limit): the most memory the pixels of a page may take
  while it is rendered – the page and the images made on the way for transparency groups, soft masks, clipping paths,
  patterns, shadings and decoded images. Beyond it the page is rendered simplified: groups are drawn directly on the
  page, clipping paths are reduced to their bounding rectangle, and soft masks, patterns, shadings and images are left
  out. A page whose own pixels need more than the limit raises a `PdfException`.
- `PdfDiagnosticCode.MemoryLimit`: the warning that a page was rendered simplified because of the memory limit.
- `TextExtractionOptions.VisibleTextOnly` (default false): only the text a reader of the page can see, for text that
  goes to a language model. Text is left out if it is drawn in an invisible rendering mode (except over an image: the
  text layer of a scan), in a hidden layer or hidden annotation, outside the page or the clipping path, covered by an
  opaque rectangle or image painted after it, in the color of the area beneath it, fully transparent, or smaller than
  one point. Applies to text, words, lines, the layout analysis and its exports (Markdown, hOCR, ALTO, PAGE).
- `TextLetter.HiddenBy` and the flags `TextHiding`: what hides a letter from a reader, filled in by `ExtractLetters`.
- `PostScriptOptions.AllowActiveContent` (default false): keep the active content pdfmark creates.
- `PdfDiagnosticCode.ActiveContentRemoved`: the information that active content was removed from a converted document.
- `PdfDocument.RemoveActiveContent(removeEmbeddedFiles = false)`: removes JavaScript, actions other than going to a
  place in the document, web and mail links, four named actions and article threads, XFA forms and multimedia and 3D
  annotations from a document from an untrusted source; returns what it removed. Embedded files are removed on
  request.
- `SignatureValidationResult.DigestAlgorithm`, `SignatureAlgorithm`, `KeySize` and `HasWeakAlgorithm`: the algorithms
  of a signature, and whether it or its time-stamp uses SHA-1, MD5, an RSA or DSA key under 2,048 bits or an elliptic
  curve key under 256 bits.
- `PdfAttachment.SafeFileName`: the file name of an attachment made safe to save under – without directories, control
  and direction characters, Windows device names and characters Windows does not allow, at most 255 bytes.
- `TextExtractionOptions.Timeout` (default 60 seconds) and `TextExtractionOptions.MaxGlyphs` (default 1,000,000): the
  longest a page may take and the most glyphs it may show, forms counted each time they are drawn, for text, words,
  lines, letters and the layout analysis and its exports. `FindText` and `FindFreeSpaces` use the defaults. `null`
  switches a limit off.
- `RedactionOptions.Timeout` (default 60 seconds) and `RedactionOptions.MaxGlyphs` (default 1,000,000): the same for
  redaction, where each copy of a form that redaction makes counts as ten glyphs.
- `PathExtractionOptions.Timeout` (default 60 seconds) and `PathExtractionOptions.MaxSegments` (default 5,000,000):
  the longest `ExtractPaths` may take for a page and the most path segments its paths may have, forms counted each time
  they are drawn; a path counts ten more and each of its subpaths three more, and so does each number of its dash
  pattern. `ExtractRules` uses the default time limit. `null` switches a limit off.
- `ImageExtractionOptions` with `Timeout` (default 60 seconds) and `MaxImages` (default 100,000), and the overloads
  `PdfImageExtractor.Extract(page, options)`, `PdfImageExtractor.Extract(annotation, options)` and
  `PdfPage.ExtractImages(options)`. The methods without options use the defaults.
- `PdfLimits.MaxObjectElements` (default 1,000,000): the most elements one object read from a document may have – the
  elements of its arrays and the entries of its dictionaries, also of those within it. A larger object reads as null,
  with a warning `ObjectUnreadable`.
- `PdfLimits.MaxDocumentElements` (default `null`: `MaxObjectElements` plus one per byte of the file): the most
  elements all objects read from a document may have together, each object counting as one too. Reading more raises a
  `PdfException`; `long.MaxValue` switches the limit off. Ordinary documents have far less than one element per byte.

### Changed

- `PdfRenderOptions.Timeout` is 60 seconds by default (before: no limit). A page that takes longer raises a
  `PdfException`; `Timeout = null` renders without a limit, as before.
- Tiling patterns are drawn at most four levels within each other, and the cells of nested patterns at most a million
  operators per page; beyond that a warning `NestingTooDeep` is reported and the inner part is not drawn.
- PostScript conversion removes the active content pdfmark creates: actions other than going to a place in the
  document, web links, named actions and article threads (JavaScript, Launch, SubmitForm, ImportData, media actions,
  ...), also as additional and following actions, document-level JavaScript, XFA, and multimedia and 3D annotations.
  Links and bookmarks stay without the action. `PostScriptOptions.AllowActiveContent = true` keeps everything, as
  before. The conversion uses `RemoveActiveContent`, so it also removes links to addresses other than `http`, `https`,
  `mailto` and `ftp`, and named actions other than NextPage, PrevPage, FirstPage and LastPage.
- Signature validation adds an entry to `Errors` for each weak algorithm (see `HasWeakAlgorithm`);
  `IsIntegrityValid` is unchanged.
- The messages of `PdfDiagnostic` and `PdfException`, the `Errors` of signature validation, the warnings of signing,
  LTV and redaction, and the summaries of `ToString()` meant for logging write control characters, line and paragraph
  separators and the characters that change the direction of text as `\uXXXX`.
- `AddLink` percent-encodes characters outside printable ASCII in the URI as UTF-8 (before: `?`). Text with a lone
  surrogate is stored with U+FFFD in its place.
- A page beyond the time or glyph limit of text extraction, search, layout analysis, free space or redaction raises a
  `PdfException` (before: no limit). A page given up by redaction is not redacted, and `ApplyRedactions` keeps its
  redaction marks. The methods for a whole document apply the limits to each page.
- The analysis of what can be seen (`VisibleTextOnly`, `ExtractLetters`) keeps at most four times `MaxGlyphs` painted
  areas; a page that paints more raises a `PdfException`. The layout analysis takes at most 100,000 rules of a page,
  `ExtractRules` returns at most 100,000, and the free-space search keeps 100,000 shapes one by one and counts the rest
  as one occupied area.
- A page beyond the limits of path or image extraction raises a `PdfException` (before: no limit), and so do inline
  images whose copies take more than `PdfLimits.MaxDecodedStreamSize` together. `ExtractRules` raises one after 60
  seconds.
- Every reader of content streams keeps at most 256 nested graphics states (`q`) and marked-content sequences – the
  outermost and the innermost ones. Content that restores a state that was not kept goes on with the state it has;
  `VisibleTextOnly`, `ExtractLetters` and redaction raise a `PdfException` for such a page instead.
- The rest of a content stream with an operation of more than 100,000 operands (the elements of arrays and
  dictionaries included) is ignored with a warning `ContentDamaged`, as after a syntax error.
- The renderer paints at most 1,000,000 segments of a path – also of the outlines of stroked text and of the clip of
  text in a clipping mode – and at most 2,000,000 points once it is flattened, dashed and stroked; the rest is left out
  with a warning `MemoryLimit`.
- A time limit that runs out within another operation is reported by the operation that set it (finding free space
  extracts the words of the page).
- An object of more than 1,000,000 elements reads as null with a warning `ObjectUnreadable`, and reading more elements
  from a document than `PdfLimits.MaxDocumentElements` raises a `PdfException` (before: no limit).
- A document keeps at most 64 MB of decoded object streams (the one read last even if it is larger) and decodes the
  others again when one of their objects is read; it decodes its object streams to at most 16 times
  `PdfLimits.MaxDecodedStreamSize` in total (at least 1 GiB), and reading objects from them beyond raises a
  `PdfException`. An object stream that cannot be decoded within the limits raises its `PdfException` again without
  being decoded again.

### Fixed

- Rendering bounds the memory of nested transparency groups, soft masks and clipping paths. Every level kept an image
  of its own, so a page of a few kilobytes needed gigabytes or ran out of memory (F-09). A clipping path that is a
  rectangle on whole pixels no longer needs a mask.
- Nested tiling patterns are rendered in linear time. The cell of an inner pattern was drawn anew for every position
  the outer cell needed it at, so sixteen nested patterns kept the rendering of a page busy for hours (F-10).
- A PostScript print file could put JavaScript and actions that start programs or submit data into the converted PDF
  (F-12).
- Text a reader of the page cannot see could not be left out of the text and the Markdown handed to a language model,
  where it can carry instructions (F-13): see `VisibleTextOnly`.
- Signatures with SHA-1 digests or 1,024-bit keys validated without a warning (F-15).
- There was no way to remove active content from a document from an untrusted source (F-16).
- A name in a document could put a line break into a diagnostic message and so forge a log line (F-17).
- The address check of requests for certificates and revocation data did not look into NAT64, 6to4, IPv4-compatible
  and SIIT IPv6 addresses (F-18).
- Attachment file names could contain directories and direction characters; use `SafeFileName` to save them (F-19).
- Non-ASCII characters in link URIs became `?`; a lone surrogate in an option of a combo or list box raised an
  `ArgumentException` (F-20).
- Text search, line extraction and layout analysis threw an `OverflowException` for text whose matrix overflows to
  infinity (found by the new fuzzer).
- The PostScript converter threw an internal exception type instead of a `PostScriptException` when an error occurred
  while the operand stack was full (found by the new fuzzer).
- A JBIG2 image with a width close to the largest integer threw an `OverflowException` instead of the `PdfException`
  of the size limit (found by the new fuzzer).
- A damaged object stream that declares billions of objects ran out of memory when the cross-reference table was
  rebuilt (found by the new fuzzer).
- `FacturX.GetProfile` threw an `ArgumentOutOfRangeException` for XMP metadata that ends within the conformance level
  (found by the new fuzzer).
- A PostScript arc of a huge angle never finished or made millions of curves; it is drawn with at most two turns
  (found by the new fuzzer).
- Redaction compared every glyph, path and image of a page with every area to redact, so text with many matches took
  minutes to redact (found by the new fuzzer). The result is the same as before.
- Text extraction and redaction had no limit on time and memory per page: forms that draw each other again and again
  made a page of a few kilobytes show a hundred million glyphs and every text operation run out of memory (F-21, found
  by the new fuzzer). See `TextExtractionOptions.Timeout` and `MaxGlyphs`.
- The layout analysis kept every path of a page in memory to find its rules (3 GB for a page of 1 KB), and redaction
  named each copy of a form by searching through all names before it.
- Path and image extraction had no limit on time and memory: forms that draw each other made a page of 2 KB run out
  of memory, and so did a Type 3 glyph that draws them, in `ExtractLetters`, `VisibleTextOnly` and the validation of
  certified documents, whose glyph ink kept every path (F-22). `ExtractRules` had no time limit. See
  `PathExtractionOptions` and `ImageExtractionOptions`.
- Graphics states saved without a limit (20 KB of `q` took 3.4 GB in text extraction; F-23), a single large path in the
  renderer (a dashed line of 0.7 KB ran out of memory; F-24) and an operation with millions of operands (F-25)
  exhausted the memory.
- Objects in object streams exhausted the memory: an array of fifty million elements compressed into 95 KB took 2.5 GB,
  the same split into forty objects 1.9 GB, and every decoded object stream was kept as long as the document (F-26).
  See `PdfLimits.MaxObjectElements` and `MaxDocumentElements`.
- PostScript conversion: glyphs that a program adds to a font and its encoding after it used the font were lost, so
  print jobs of the Windows PostScript driver (PScript5), which downloads its Type 3 fonts glyph by glyph, lost almost
  all their text (#18). A code now takes the glyph name its encoding gives it when it is first shown; a code shown
  before under another name goes on in another PDF font. Unicode text given by a CMap no longer changes the glyph name
  of a code in the PDF font.

### Project

- Supply chain (S-01 to S-05 of the audit): the actions of the workflows are pinned by commit SHA, tokens have read
  access unless a job needs more, the test project uses current packages without known advisories, CodeQL analyzes
  every change, OpenSSF Scorecard checks the repository, and a fuzzer (`tests/MiPdf.Fuzz`) runs 40,000 new mutated
  documents every night. The web API sample requires an API key for `/sign` and limits parallelism and response time.

## 1.7.2

Security fixes of the audit of 1.7.0, continued (F-04 to F-08, F-11 and F-14 in `docs/SECURITY-AUDIT.md`). All three
packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.7.2. Update if your application
processes documents from untrusted sources, validates signatures or redacts documents. One documented guarantee of
`PdfName` no longer holds (see F-05), and signature validation and redaction are stricter (see F-06 to F-08 and F-14
under "Changed").

### Added

- `SignatureValidationResult.ValidationTime` (the time at which the certificate chain was checked) and
  `IsTimestampTrusted` (whether the time-stamp authority is trusted).
- `SignatureValidationOptions.RevocationSource`: where the validator fetches revocation data and missing issuer
  certificates with `RevocationMode.Online` (default: `HttpRevocationSource`, public internet addresses only).
- `RedactionResult.StructureTextsRemoved`: texts removed from the logical structure.

### Changed

- The certificate chain of a signature is checked at the time of validation unless a time-stamp of a trusted authority
  proves that the signature is older (F-07). A signature whose certificate has expired is no longer trusted without
  such a time-stamp; the signing time the signature states is no longer used.
- Time-stamps count only if the certificate chain of their authority reaches the trust anchors and is meant for
  time-stamping: for the time of validation and, with `CheckCertificateChain`, for `Level` B-T and B-LTA (F-07). If you
  pass `TrustedRoots`, include the roots of the time-stamping authorities. `IsCertificateTrusted` is now also set for
  document time-stamps.
- The validator never lets the operating system download certificates or revocation data (F-06). Chains are built
  from the signature, the validation data of the document, the certificate store and `TrustedRoots`; with
  `RevocationMode.Online` the validator fetches missing issuers, OCSP responses and CRLs through `RevocationSource`.
- Changes after signing that are no longer permitted (F-08): any change of a signature field that was already signed;
  moving, resizing, showing or hiding a signature field; changes of form-field properties other than the value and its
  appearance (reported as `FormFields`); and, after a certification, a new signature field or a new free-text, stamp or
  redaction annotation over visible text or images of the signed page.
- Redaction removes the alternate and replacement texts (`/Alt`, `/ActualText`, `/E`) of the structure elements of the
  redacted content and of the elements that enclose them, and the structure references to removed annotations and
  images (F-14). `RedactText` also removes comments and form fields that contain the text, with their pop-ups and
  replies, and structure texts and titles that contain it. `RedactText(string)` raises an `ArgumentException` for an
  empty text.

### Fixed


- Text extraction handles nested marked-content sequences in constant time per sequence. Deeply nested sequences made
  its time grow with the square of the depth: a page of 22.5 KB kept text extraction, lines, letters, search, layout
  analysis and its exports and text redaction busy for minutes (F-04).
- PDF names read from a document are released with the document. Every name was kept for the lifetime of the process,
  so a service that opened many documents with many distinct names grew without bound (F-05). A name read from a
  document is now the shared instance only if one exists already (the names of the library and those the application
  asked for with `PdfName.Get`); `PdfName.Get` keeps at most 16,384 names as shared instances. Compare names with `==`
  or `Equals`, which compare by value, not with `ReferenceEquals`.
- XML is not accepted nested deeper than 512 levels: XMP metadata, XFA, Factur-X/ZUGFeRD invoices and XFDF. The depth
  is checked with a streaming reader before the tree is built, which took time growing with the square of the depth –
  a small document kept an ordinary save busy for minutes (F-11). XMP that deep counts as unreadable, like malformed
  XMP; invoices and XFA forms are reported as malformed XML. `ImportXfdf` also ended the process with a stack overflow
  for XFDF with fields nested about 20,000 levels deep; it raises a `PdfException` now.

## 1.7.1

Security fixes, no API changes. All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the
version 1.7.1. Update if your application processes documents from untrusted sources.

Security audit of 1.7.0 (December 2026): every finding and its status in `docs/SECURITY-AUDIT.md`. Fixed in 1.7.1:

- Copying pages (`ImportPage`, `ImportPages`, `ExtractPages`, `Split`, `Merge`, `ImportObject`) follows references
  between objects without recursion. A document with a long chain of objects that refer to each other ended the
  process with a stack overflow (F-01).
- `CheckPdfUA` and `CheckPdfA` walk the resources of nested forms without recursion; deeply nested forms ended the
  process (F-02).
- A PDF function with more than 32 inputs is invalid, and the inputs of a function are allocated on the stack only
  within that limit. A function with a huge `/Domain` ended the process in text extraction, rendering and nearly
  every operation that converts colors (F-03).

## 1.7.0

Fixes for signatures as Adobe Acrobat shows them – visible signatures with an image, and further signatures in tagged
documents – with one new option; no breaking API changes. All three packages (miPDFlib, miPDFlib.Rendering,
miPDFlib.PostScript) have the version 1.7.0.

- Signatures: the visible appearance of a signature is built of the layers Adobe Acrobat uses for its own: the
  appearance stream paints the form `/FRM`, which paints the forms `/n0` (empty) and `/n2` (text, image, drawing).
  Acrobat reported "Error during signature verification. Expected a dict object." for signatures with an image in
  their appearance (`PdfSignatureAppearance.Image`), although they were valid: it expects what a signature appearance
  stream paints to be forms with `/Resources`, and the image was painted there directly. Appearances of text only were
  not affected. The appearance looks as before, on rotated pages too.
- Signatures: a visible signature in a new field no longer leaves an empty appearance stream in the file that no
  object refers to.
- Signatures in tagged documents: only the first signature of a document is added to the logical structure (a `Form`
  structure element for its field, `/Tabs /S` for its page); a further signature and a document time-stamp leave the
  structure as it is. A change of the structure after a signature is no part of the new signature: Acrobat lists it
  as "1 miscellaneous change" under the earlier signature, and strict validators may reject it. The new option
  `PdfSignatureOptions.Tagging` (`SignatureTagging.Automatic`, `Always`, `Never`) changes that. Note for PDF/UA: the
  widget of a further signature is then in no structure element (veraPDF rule 7.18.4-1) unless the fields and their
  structure elements are created before the first signature – signing such a field never changed the structure – or
  `Tagging` is set to `Always`.
- Signatures: a signature field that exists in a tagged document which is signed already gets its value and its
  appearance when it is signed, and nothing else. Signing it added a description to the field (`/TU`, `/Contents`);
  Acrobat takes that for a change of the properties of a form field and reported the earlier signature as invalid.
  Documents without tags were not affected.
- Incremental updates: the cross-reference stream of an update lists object 0, as its cross-reference table does and
  as Acrobat writes it. An update of a repaired file with object streams, which is the only section of its file, now
  covers all object numbers from 0.
- PDF/A-1: a font that is added to a PDF/A-1 document read from a file – the text of a signature appearance in an
  embedded TrueType font – gets the `CIDSet` entry PDF/A-1 requires. veraPDF reported rule 6.3.5-3 for signed
  PDF/A-1b documents; PDF/A-2, PDF/A-3 and PDF/UA were not affected.

## 1.6.0

A time limit and cancellation for rendering: new API in miPDFlib.Rendering, no breaking API changes. All three
packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.6.0.

- miPDFlib.Rendering: a time limit and cancellation for rendering. `PdfRenderOptions.Timeout` gives up a page that
  takes longer with a `PdfException`; the new overloads `PdfRenderer.Render(page, options, cancellationToken)` and
  `RenderToPng(page, options, cancellationToken)` end with an `OperationCanceledException` when the token is cancelled.
  A page can be built to take hours – nine kilobytes of content that is drawn again and again through nested forms, a
  path of 400,000 lines, one huge JPEG 2000 image – and no limit on sizes prevents that, so set a time limit for
  documents from untrusted sources. The limit is looked at while the content is drawn, while images are decoded (in the
  core library: JPEG 2000, JPEG, JBIG2, CCITT, Flate, LZW and the color conversion) and while the PNG is encoded: 18
  pages built to be expensive, seven of which take more than a minute, end at most 30 ms after limits of 0.1, 0.5 and
  2 seconds. After a rendering that was given up the document can be used as before. Rendering is as fast as it was,
  with and without a limit.

## 1.5.3

Faster rendering, hardening after a stress test and inline formatting in the Markdown export; no breaking API changes.
All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.5.3.

- Markdown export with inline formatting: bold words as `**bold**`, italic ones as `*italic*`, struck-out ones as
  `~~struck out~~`, and words under a link annotation as `[text](uri)` (web and mail links). A style of a whole block
  and single symbols (variables in formulas) are not marked; `MarkdownExportOptions.InlineFormatting` and `Links` turn
  it off.
- `TextWord.IsBold` and `IsItalic` (by most of the word's characters); the layout analysis also fills in
  `TextWord.Decorations` (underline, strike-out, highlight – from rules drawn under or through the words and from text
  markup annotations) and `TextWord.Link`. Checked on arXiv papers, IRS forms and ZUGFeRD invoices: table rules, form
  boxes, chart lines and fraction bars are not taken for decorations.
- Bold and italic of fonts with generic names and no weight in their descriptor ("F1", "CIDFont+F2") are read from the
  embedded font program (OS/2 or head table, Type 1 and CFF weight and italic angle).
- Layout analysis: a bold line in the size of the running text that is a row of three cells or more (a table head) or
  ends with an amount ("Total 18,08") is no heading.
- Rendering is two to five times as fast and allocates a sixth of the memory. Measured per page at 72 dpi: arXiv papers
  81 → 33 ms, ZUGFeRD invoices 20 → 9 ms, IRS forms 39 → 19 ms; at 110 dpi a mixed set of 400 pages 167 → 31 ms. A clip
  costs time and memory for its own region instead of for the whole page, nothing outside of the clip is rasterized,
  rectangles take a shortcut in the rasterizer, a glyph in one size is flattened once per page, and an image drawn
  several times on a page is decoded once (a page with two photos drawn 216 times each: 5.8 → 0.14 s). The 400 pages
  come out the same pixel for pixel at 72 dpi; at 110 dpi a few pixels on 13 of them differ by one of the sixteen
  coverage steps of a row (glyph edges that lie exactly on a sampling line).
- Content streams are parsed with a third less memory (operators and plain names are not allocated again for every
  token, numbers are not looked at as possible references); text extraction, layout analysis and the path API are 2 to
  10 % faster.
- Hardening after a stress test with about 170,000 mutated documents (bytes, stream contents and dictionary entries of
  sample documents changed; about 35 operations on each result, from opening to rendering, signature validation,
  saving and redacting):
  - A CFF font whose accented character has itself as its base or accent no longer ends the process with a stack
    overflow.
  - TrueType fonts: a composite glyph that contains itself is drawn without that part, and at most 128 parts over all
    levels are drawn; a glyph that claims more points than it has bytes is not drawn. A page of text in such a font
    took half a minute and gigabytes of memory to render.
  - Curves that reach far beyond the page are flattened only where they can be seen, and curves outside of the clip
    not at all.
  - Rendering: an operator that fails on damaged data is skipped with a `ContentDamaged` diagnostic, as viewers do
    (a `PdfException` after 1,000 of them); nothing but a `PdfException` leaves the renderer.
  - Rendering: clip paths and fills with coordinates beyond the range of pixel numbers no longer depend on the
    runtime (on .NET 8 nothing was drawn after such a clip).
  - `/W` arrays of composite fonts that repeat their ranges over and over (each range of three numbers gives up to
    65,536 widths) are not read to the end; text extraction took a second per page and font.
  - The ALTO, PAGE, hOCR and XFDF exports and the XMP metadata written on saving replace characters XML 1.0 does not
    allow (control characters, lone surrogates) by U+FFFD instead of failing with an exception of the XML writer.
  - Functions, Lab color spaces and PostScript color ranges with bounds the wrong way round no longer raise an
    `ArgumentException`: such a function is invalid, the other bounds are swapped.
  - Flate data the native library rejects with an error of its own (a preset dictionary) is damaged data with a
    `StreamDamaged` diagnostic instead of an `IOException`.
  - Signature validation: a signature without `/Contents` is reported as invalid instead of raising a
    `NullReferenceException`, and a signature that cannot be evaluated no longer stops the validation of the others.

## 1.5.2

Bug fix, no API changes. All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version
1.5.2.

- PostScript: TrueType fonts from the Windows PostScript driver keep their original names. The driver names the fonts
  it downloads TT…t00 and keeps the original name and style in OrigFontName and OrigFontStyle of FontInfo; the PDF
  fonts are now named after them ("Arial", "Arial,Bold"), so PDF viewers show the actual fonts.

## 1.5.1

Bug fix, no API changes. All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version
1.5.1.

- PostScript: TrueType fonts that are downloaded incrementally – as Type 42 or CIDFontType 2 fonts with an empty glyf
  table whose glyphs follow in GlyphDirectory, as the Windows PostScript driver (pscript5) writes them – keep their
  glyphs. Before, the embedded font programs were empty and the text of such print files was invisible.

## 1.5.0

New features for reading the graphics and text of pages, no breaking API changes. All three packages (miPDFlib,
miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.5.0.

- `PdfGraphicsExtractor.ExtractPaths` returns the vector graphics of a page: every path painted, in painting order,
  with its subpaths (move, line, Bézier curve, close) in user space of the page, whether it is filled and stroked, the
  fill rule, fill and stroke color, opacity, line width, cap, join and dash pattern (scaled to the page) and its bounds
  (curves by their extent). Paths in form XObjects are included; clipping paths, annotation appearances and hidden
  layers by option. Compared with PdfPig on 2,800 pages (700,000 paths): the same paths with the same bounds, painting
  operators and fill colors. `ExtractRules` and the table detection now build on it (results unchanged).
- Layout export to PAGE XML (2019-07-15, as Transkribus, OCR-D and eScriptorium use it): `PdfLayoutExport.ToPageXml`
  writes a document per page with text regions by block kind, lines with baselines, words, tables with a region per
  cell (row, column, spans) and the reading order, in pixels of page images at a chosen resolution; valid against the
  PAGE schema on 2,800 test pages.
- `TextLetter.InkBounds`: the area a glyph actually covers – from its outline in the embedded font program (TrueType,
  CFF, Type 1), the glyph boxes of the Adobe font metrics for standard 14 fonts that are not embedded (also under the
  names of their Windows and URW equivalents), or the bounds a Type 3 glyph declares or paints. Compared with PdfPig on
  7 million letters: 99.5 % within 2 % of the font size. The font program readers moved from miPDFlib.Rendering into
  the core library (internal).
- Rendering and text: composite TrueType fonts whose program has CFF outlines (an OpenType font as FontFile2) now map
  their glyphs through the CIDToGIDMap (before, such glyphs were drawn wrong or not at all).
- Tables without rules: pieces of a row no longer share a column – a cell's span ends where the next cell begins,
  and a piece within the columns of the cell before it is part of that cell.

## 1.4.0

New features for reading and analysing text, no breaking API changes. One change in behaviour: text extraction now
reads pages set in columns column by column (`TextExtractionOptions.DetectColumns`, on by default; set it to false
for the previous line-by-line order). All three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have
the version 1.4.0.

- Incremental saving of damaged files: when the cross-reference data had to be repaired on opening, the update now
  lists every object of the file and has no `/Prev`, so the result opens without repair in any reader (before, the
  update was chained to the damaged data, and a file without `startxref` got `/Prev -1`, which strict readers
  reject). The original bytes are kept as before. Checked with 886 damaged copies of the test corpus, read back by
  miPDFlib, pypdf (strict) and Ghostscript.
- Damaged encrypted files whose objects are in object streams can be opened: the object streams are read once the
  password is known (before: "no catalog found").
- Text extraction: `PdfTextExtractor.ExtractLetters` returns every character with its position (bounds, baseline,
  angle), font (name, size as it appears, bold, italic), fill and stroke color and rendering mode – e.g. to find
  headings, colored text or the invisible OCR layer of scanned pages (`TextLetter.IsVisible`).
- Text extraction reads pages set in columns column by column (`TextExtractionOptions.DetectColumns`, on by default;
  set it to false for the previous line-by-line order). The page is split at its whitespace into columns and sections;
  headers, title blocks, captions across the page and footers are read where they stand, while tables, invoices, lists,
  forms and line numbers keep their rows. On pages of recent arXiv papers the word order matches the order of the LaTeX
  output to 96.9 % on average (line by line: 84.8 %), on IRS forms and instructions to 98.7 % (median; line by line
  50.8 %); the reading order of 151 ZUGFeRD / Factur-X invoices is unchanged.
- Layout analysis: `PdfLayoutAnalyzer.Analyze` returns the text of a page or document as blocks in reading order –
  headings with their levels, paragraphs, list items, tables, captions, running headers and footers – with their
  lines, bounds, font size and weight. Compared with the structure tree of tagged IRS instructions, 89 % of the
  headings, 88 % of the list items and 83 % of the paragraphs are recognised.
- Layout export: `PdfLayoutExport.ToMarkdown` (headings, paragraphs, lists, pipe tables, captions; words hyphenated
  at line ends and paragraphs broken by a page or column end joined again), `ToHocr` (hOCR 1.2) and `ToAlto` (ALTO 4.4,
  valid against its schema), with the positions of blocks, lines and words. Text running in another direction than
  the page's text, such as a stamp in the margin, is a block of the kind `Other`.
- Tables of the layout analysis come with their cells (`LayoutBlock.Table`: rows, columns, text, bounds, row and
  column spans). Tables drawn with rules are found from the grid their lines, thin filled rectangles and cell
  backgrounds form; data rows without rules between them and columns whose rules divide only the head are divided
  again by the text, while form fields and the frames of a page layout are not taken as tables. Tables without rules
  get their columns from the gaps of their rows. Markdown export writes the cells into pipe tables.
- `PdfGraphicsExtractor.ExtractRules` returns the horizontal and vertical rules of a page (stroked lines, thin filled
  rectangles, edges of filled areas, also in form XObjects), with touching pieces joined.
- Text extraction: bold and italic are also recognised for TeX fonts (CMBX, SFTI, ...) and Times fonts named "Medi"
  and "Ital".

## 1.3.0

New features, no breaking changes. A third package, **miPDFlib.PostScript**, converts PostScript to PDF and places
EPS graphics; all three packages (miPDFlib, miPDFlib.Rendering, miPDFlib.PostScript) have the version 1.3.0.

- New package **miPDFlib.PostScript** – a PostScript interpreter (LanguageLevel 3) in pure managed code, without
  Ghostscript:
  - `PostScriptConverter.ToPdf` converts PostScript files to PDF: paths, clipping and all color spaces; text with
    Type 1, Type 3, Type 42 and CID-keyed fonts (embedded fonts are embedded, the standard fonts referenced);
    images in all forms with the LanguageLevel 3 filters (JPEG data unchanged); patterns, shadings (all seven types)
    and forms as vectors; `setpagedevice` with BeginPage, EndPage and Install. `pdfmark` adds document information,
    viewer settings, bookmarks, annotations and links, named destinations, page entries, article threads, embedded
    files, named objects and reusable pictures. The document information is also taken from the DSC comments
    (%%Title, %%Creator, %%For); pages are rotated to be read upright, by the DSC orientation or the direction of
    their text, as Ghostscript's ps2pdf does. EPS files become a page of their bounding box; print files with a PJL
    header and DOS EPS binary files are read.
  - `PdfDocument.ImportEps` places EPS graphics as form XObjects of their bounding box, to be drawn with
    `PdfCanvas.DrawXObject` at any size.
  - The interpreter runs in a sandbox without file system access, with limits on operations, memory and time
    (`PostScriptOptions`, `CancellationToken`); PostScript errors raise `PostScriptException` with the error name,
    the offending command and the program's output, or are ignored with `IgnoreErrors`.
  - Checked page by page against Ghostscript – also through Ghostscript's own ps2write and eps2write output – and
    with randomly generated and mutated programs.
  - Known limits: `charpath` with standard fonts that the program does not embed gives an empty path (the package
    contains no font programs; showing text is not affected); spot colors are converted to their alternate color
    space; binary tokens are not read. See the guide "PostScript and EPS".
- Images: color key masking (`/Mask` arrays) is applied in rendering and image extraction, and soft or stencil masks
  with a higher resolution than their image keep their detail.
- Images: JBIG2 (ITU-T T.88) and JPEG 2000 (ISO/IEC 15444-1) are decoded – in rendering, `ToPng` and redaction
  (partially covered images are blanked like JPEG images instead of being removed). JBIG2: generic, refinement,
  text and halftone regions, symbol and pattern dictionaries, arithmetic and Huffman coding including user tables
  and MMR, `/JBIG2Globals`; compared with Ghostscript on 221 images of real PDFs. JPEG 2000: JP2 files and raw
  codestreams, all progression orders and progression changes, tiles, precincts, packed packet headers, all
  code-block modes, region of interest, 5/3 and 9/7 wavelets, component transforms, subsampling, palettes; the
  color space comes from the image dictionary or the JP2 header, `/SMaskInData` uses the opacity channel. All
  files of the ISO/IEC 15444-4 conformance suite match the reference images within the tolerances of the standard.
  No native libraries are needed.
- CCITT fax (Group 4) decoding takes linear instead of quadratic time for rows with many color changes.
- Barcodes: PDF417 (ISO/IEC 15438) – `Pdf417.Create` with text, numeric and byte compaction, error correction
  levels 0–8, selectable number of columns and row height, UTF-8 text with ECI. Checked by decoding about 500
  symbols with zxing-cpp, also after rendering the PDF with Ghostscript and miPDFlib.Rendering.
- Text shaping for the Indic scripts Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada and
  Malayalam: syllables, reordering of pre-base vowel signs and split vowels, reph, conjuncts, half, below-base and
  post-base forms, ZWJ/ZWNJ, dotted circles for broken clusters and invalid vowel sequences, for fonts with the
  current (`dev2`, ...) and the older (`deva`, ...) OpenType script tags. Glyphs and positions are identical to
  HarfBuzz for about 89,000 generated syllables in Nirmala UI and the Noto Sans fonts. Like right-to-left text, the
  text carries `/ActualText` and is extracted in logical order.
- OpenType layout, for all scripts: feature variations of variable fonts are applied at the default instance; input
  glyphs of a lookup must have the feature (as in HarfBuzz); ZWJ and ZWNJ are skipped in contexts; mark-to-mark
  positioning skips marks outside the lookup's mark filtering set; glyphs added by a multiple substitution inside a
  contextual lookup get their own sequence indices; a ligature of a base and marks stays a base glyph.

## 1.2.0

New features, no breaking changes. **miPDFlib.Rendering** leaves preview: with shadings, patterns, transparency and
colors (1.2.0-preview.2) it renders the full PDF graphics model and its API is now stable as well. Both packages
also contain the changes of the two previews below.

- Text shaping for TrueType/OpenType fonts: Arabic and other joining scripts with their joining forms and required
  ligatures, mark positioning (harakat, Hebrew points, combining accents) and right-to-left text ordered with the
  Unicode Bidirectional Algorithm (UAX #9, passes all 91,707 cases of the Unicode conformance test), in `ShowText`,
  `DrawText`, paragraphs and `GetTextWidth`; OpenType GSUB and GPOS are applied (all lookup types). Right-to-left
  text carries `/ActualText` with its logical text. Optional standard ligatures for Latin text:
  `PdfTrueTypeFont.Ligatures`. Indic scripts are not shaped yet.
- Text extraction uses `/ActualText` of marked content (right-to-left text and ligatures in reading order).
- Diagnostics: problems miPDFlib tolerates instead of failing – a repaired cross-reference table, unreadable objects,
  damaged streams, unreadable ToUnicode maps, images that cannot be decoded and, when rendering, substituted or
  missing fonts and unsupported shadings – are reported as `PdfDiagnostic` (severity, stable code, message, page and
  object number). They are collected in `PdfDocument.Diagnostics` and passed to `PdfOpenOptions.OnDiagnostic`, for
  example to log them; no logging framework is required. See the guide "Error handling and diagnostics".

## 1.2.0-preview.2

Second preview of the rendering package: shadings, patterns, transparency and colors complete the renderer
(miPDFlib itself gets the image color fixes below; the stable version stays 1.1.0).

- miPDFlib.Rendering: shadings (all seven types, with the `sh` operator and as shading patterns), tiling patterns
  (colored and uncolored), PDF functions (sampled, exponential, stitching, PostScript calculator), all blend modes,
  soft masks (alpha and luminosity) and transparency groups including knockout groups. Pages are composited on a
  transparent backdrop like in Acrobat.
- miPDFlib.Rendering: spot colors (Separation, DeviceN) through their tint transforms, the colorant None, CMYK
  approximating the SWOP press profile (coefficients from pdf.js, see NOTICE), Lab with its range.
- Images: `ToPng` and the renderer convert Separation, DeviceN, Lab and Indexed images (also with spot-color or Lab
  bases) through their color spaces and apply any Decode array; CMYK images use the SWOP approximation. Before,
  spot-color images were shown as gray and CMYK colors too bright.

## 1.2.0-preview.1

Preview release of the new rendering package; miPDFlib itself only has the fixes below (the stable version stays
1.1.0, `miPDFlib.Rendering` requires exactly the miPDFlib version of its release).

- New package **miPDFlib.Rendering** (preview): renders pages to PNG or RGBA pixels at any
  resolution (`PdfRenderer.Render` / `RenderToPng`) – vector graphics with anti-aliasing, clipping, colors, opacity,
  images, form XObjects, annotation appearances and layers; text with embedded TrueType, OpenType, CFF, Type 1 and
  Type 3 fonts (all rendering modes), and installed substitutes for fonts that are not embedded. Shadings and
  transparency effects follow.
- Image decoding: soft masks compressed with DCT (JPEG) or CCITT are now applied (before, such images lost their
  transparency in `ToPng`).
- Text extraction: ZapfDingbats text without a ToUnicode map is extracted for all codes of the font (before, only
  common check marks and bullets); word spacing is also recognized for the one-byte code 32 in composite fonts.

## 1.1.0

New features, no breaking changes.

- Changes after signing (DocMDP): `SignatureValidationResult.ChangesAfterSigning` lists what the incremental updates
  after a signature changed – validation data, document time-stamps, signatures, form filling, annotations,
  metadata, page content, pages, ... – and whether each change is permitted by the certification level;
  `HasDisallowedChanges` summarises it (including modified locked fields). Without certification, page content
  changes after a signature are reported as not permitted.
- Merging, splitting and extracting keep the logical structure of tagged pages (`ImportPages`, `Merge`,
  `ExtractPages`, `Split`): the structure elements with content on the copied pages and their ancestors, with a
  rebuilt parent tree; documents are merged below a single `Document` element. Results validated with veraPDF
  (PDF/UA-1, PDF/UA-2). Before, imported pages lost their tags.
- Image decoding: JPEG (baseline, extended and progressive; 1, 3 or 4 components, any subsampling, restart intervals;
  pixels identical to libjpeg-turbo) and CCITT fax images (Group 3 one- and two-dimensional, Group 4). `ToPng` now
  works for these images, and redaction blacks out the covered pixels of scans instead of removing the whole image.
  JPEG 2000 and JBIG2 are still not decoded.
- Layers (optional content): `PdfDocument.Layers` and `AddLayer`, `PdfLayer.IsVisible` / `IsLocked` / `Name` for the
  initial state, `canvas.BeginLayer` / `EndLayer` / `Layer(...)` for content and `PdfAnnotation.Layer` for
  annotations (also set on their appearance streams). `TextExtractionOptions.IncludeHiddenLayers = false` leaves out
  the text of hidden layers. `CheckPdfA` checks the optional content rules (not in PDF/A-1, named configurations).
- Certificate encryption (public-key security handler, `/Adobe.PubSec`): `PdfEncryptionOptions.Recipients` encrypts a
  document for the certificates of its recipients (AES-256, AES-128 or RC4, with permissions);
  `PdfOpenOptions.Certificate` opens such documents with the private key, also from byte arrays and streams (new
  `Open` overloads with `PdfOpenOptions`). `PdfDocument.IsCertificateEncrypted` tells the kind of encryption.
  Cross-checked with Apache PDFBox in both directions.

## 1.0.0

First stable release. The public API is recorded in `PublicAPI.Shipped.txt` and follows Semantic Versioning: no
breaking changes before 2.0.

Breaking changes compared with 0.6.0 (API review before 1.0):

- `PdfAnnotation.Flags` is an `AnnotationFlags` enum instead of `int`, and `PdfAnnotation.Color` a `PdfColor?`
  instead of `double[]` (consistent with form fields and the rest of the API).
- The stream filter classes (`MiPdf.Filters`: `FlateFilter`, `LzwFilter`, `Ascii85Filter`, ...) are internal;
  use `PdfStream.GetDecodedData()`.
- The obsolete members `PdfFormField.Tooltip` (use `ToolTip`), `PdfString.FromText` and `PdfString.FromBytes` (use
  the constructors) are removed.

- PDF/A-4 and PDF/A-4f (`PdfAConformance.PdfA4`, `PdfA4F`): written as PDF 2.0 with `pdfaid:rev`, without the document
  information dictionary (the information is in the XMP metadata only). `CheckPdfA` knows the attachment rules of
  PDF/A-4 and -4f. Validated with veraPDF.
- PDF/UA-2 (`PdfUAConformance.PdfUA2`, can be combined with PDF/A-4): PDF 2.0 structure namespace for the structure
  elements, `pdfuaid:rev`, `/Contents` for form fields; `CheckPdfUA` checks the PDF/UA-2 rules for namespaces, list
  numbering and notes, and no longer reports skipped heading levels for PDF/UA-2. Validated with veraPDF.
- PDF 2.0 structure types: `StructureType.Title`, `Aside`, `FENote`, `Sub`, `Emphasis`, `Strong`, `DocumentFragment`.
- Lists produced by the layout engine get the `ListNumbering` attribute.
- Links in running text: `paragraph.AddLink("text", "https://...")` or `TextRun.Uri` place a link annotation over the
  text on every line it covers (also in table cells); in tagged documents the text and the annotations form a `Link`
  element inside the paragraph, as PDF/UA requires.
- Headings of the layout engine (`AsHeading`) get bookmarks nested by level, as accessibility checkers (PAC) expect
  for documents with headings (`LayoutDocument.HeadingBookmarks`, default true). Documents with headings now open
  with the bookmarks panel. In tagged documents the bookmarks point to the heading's structure element (structure
  destination, required by PDF/UA-2); `CheckPdfUA` reports bookmarks and internal links without one in PDF/UA-2.
- Signature validation: `TrustedRoots` also accepts CA certificates that are not self-signed, such as the trust
  anchors of EU trusted lists (the chain is trusted when it reaches one of them). Tested with a qualified signature
  from the Austrian trusted list, also after B-LT/B-LTA, a form change and a second signature with miPDFlib.
- Fixed: a certificate chain that could not be built set `IsIntegrityValid` to false. Chain problems now only
  affect `IsCertificateTrusted` (and are listed in `Errors`), as documented.
- `doc.Info` of documents without a document information dictionary (PDF 2.0, PDF/A-4) is read from the XMP metadata.
- Saving an opened PDF/A document also writes changed title, author, subject, keywords and creator into its XMP
  metadata (before, only the dates and the producer were updated, so the information and the XMP metadata differed).
- Signature fields in tagged documents get the description as `/Contents` (PDF/UA-2).
- The public API is recorded in `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` (Microsoft.CodeAnalysis.PublicApiAnalyzers,
  build-time only, no runtime dependency): unintended API changes fail the build.

## 0.6.0

- Performance: large documents need far less memory. Stream data of opened files is no longer copied (it is shared
  with the file data until it is changed), `Save(path)` writes directly to a temporary file that then replaces the
  target, and `ToArray()` no longer copies the output repeatedly while it grows. For a 300 MB file with images the
  peak memory drops from 1.2 GB to 330 MB for an incremental save, from 1.6 GB to 330 MB for a full save and from
  3.4 GB to 630 MB for merging it with itself.
- Signatures are created and verified from the digest of the signed byte ranges instead of a copy of them: signing
  the 300 MB file needs 635 MB instead of 1.5 GB (input and output), validating 330 MB instead of 930 MB. The CMS is
  assembled directly (signed attributes, signature value, unsigned attributes, time-stamp) instead of with
  `SignedCms`; the structure is unchanged (verified with EU DSS for RSA, RSASSA-PSS, ECDSA, PKCS#7 and B-T). The
  validator checks the message digest and the signature value itself (RSA PKCS#1 v1.5 and PSS, ECDSA).
- Large files: `PdfDocument.Open(path, new PdfOpenOptions { ReadFromFile = true })` reads objects from the file when
  they are needed instead of loading the file into memory; files larger than 2 GB (which could not be opened before)
  are always read this way. The file stays open until the document is disposed; saving over the own file works.
  `PdfSigner.SignFile(input, output, ...)` and `PdfSignatureValidator.Validate(path)` sign and validate files without
  loading them. A 2.5 GB file is opened with about 35 MB, saved and signed with under 50 MB.
- `PdfDocument.Dispose` closes the file of a document read on demand (it did nothing before).
- `Save(path)` leaves an existing file unchanged if saving fails (it used to be truncated).
- `PdfDocument.Open(Stream)` reads seekable streams once into an array of the final size.
- Text extraction allocates a third less memory and is faster.
- Benchmarks: `benchmarks/MiPdf.Benchmarks` measures time and memory for large documents.
- Page labels (#10): `doc.PageLabels.Add(startPage, PdfPageLabelStyle.LowerRoman, prefix, startNumber)` and
  `doc.GetPageLabel(n)` write and read /PageLabels (number trees with /Kids are read).
- Viewer settings (#8): `doc.PageLayout`, `doc.PageMode` and `doc.ViewerPreferences` (HideToolbar, HideMenubar,
  HideWindowUI, FitWindow, CenterWindow, DisplayDocTitle).
- Page sizes (#7): `PageSize.A0`, `A1`, `A2`, `A6`, `B4`, `B5`, `Tabloid`, `Ledger`, `Executive`.
- Samples (#9): redacting an IBAN and splitting/extracting pages.
- `PdfCanvas.DrawTextBox` justifies text with `TextAlignment.Justify`; `PdfColor.Lime`; `StructureType` constants for
  all standard structure types (`Article`, `Code`, `Reference`, `Index`, `H`, Ruby and Warichu types, ...);
  `ContentParser.Parse(content, strict: true)` throws instead of ending silently; `Spacer.Height`;
  `PdfWidget.IsHidden` is settable.

### API cleanup before 1.0 (#13)

Changes that can affect existing code:

- `PdfChoiceField.Value` returns the first selected value instead of all values joined with ", ", so it round-trips;
  use `SelectedValues` for all of them (also for `PdfAcroForm.GetValues`).
- `PdfTextField.Alignment = TextAlignment.Justify` throws instead of silently writing left alignment.
- `PdfCanvas.RestoreState()` restores the font that was current at the matching `SaveState()` (it used to forget the
  font, so text after a `DrawText` call needed `SetFont` again).
- `PdfFormXObject.Matrix` is a `Graphics.Matrix?` instead of `double[]?`.
- `PageSize.Landscape` keeps the lower-left corner of rectangles that do not start at (0, 0).
- `PdfPage.TrimBox`, `BleedBox` and `ArtBox` default to the crop box (ISO 32000) instead of returning null; they are
  no longer nullable.
- `PdfNumber.LongValue` and `IntValue` round a real number like the constructor does instead of truncating it.
- `ListStyle.LowerAlpha` renders "a." like the other numbered styles (it rendered "a)"; use `LabelFormatter` for that).
- `Barcode.TotalHeightModules` was removed from linear barcodes (it was always 0); `MatrixBarcode.TotalHeightModules`
  stays.
- `RedactionResult.Warnings` is an `IReadOnlyList<string>`; `RedactionOptions` properties are settable like the
  other options classes.
- Obsolete (still working): `PdfFormField.Tooltip` (use `ToolTip`), `PdfString.FromText` and `FromBytes` (use the
  constructors).
- Documented: field flags set on a field no longer inherit from the parent; `SetDashPattern(3, 2)` versus
  `SetDashPattern(new[] { 3.0 }, 2)`; `PdfColor` factories (`Rgb` 0..1, `FromRgb` 0..255) and `PdfColor.Green` (CSS
  green); `PdfArray.Contains` compares arrays and dictionaries by reference; `CertificateSigner.SignHash` ignores the
  RSA padding for EC keys.

## 0.5.0

- Signatures: `PdfSignatureValidator` evaluates the stored revocation data – OCSP responses and CRLs from the
  Document Security Store and from the `adbe-revocationInfoArchival` attribute – and reports the revocation status
  at the time of signing for every certificate of the chain (`Revocation`, `RevocationDetails`; also for the
  time-stamping authority of document time-stamps). Only revocation data signed by the issuer or an authorised OCSP
  responder counts.
- Forms: export and import (merge) field values as XFDF and FDF – `PdfAcroForm.ExportXfdf`, `ImportXfdf`,
  `ExportFdf`, `ImportFdf` with `FormDataImportResult` (fields set, unknown fields, invalid values).
- Fix: `PdfRedactor.ApplyRedactions` kept only the first /OverlayText of a page and ignored the overlay texts of the
  Redact annotations entirely when options were passed. Every mark now keeps its own text; it takes precedence over
  `RedactionOptions.OverlayText`.
- Fix: `PdfSignatureValidator.Validate(PdfDocument)` reported "(the signed revision cannot be read)" for field locks of
  encrypted documents; the password the document was opened with is now used.
- Fix: a CMYK outline color (`PdfOutline.Color`) was stored as gray from its cyan component; it is converted to RGB.
- `HttpTimestampClient.Password` is no longer publicly readable (breaking: the getter was removed; the constructor is
  unchanged).
- Samples: ZUGFeRD / Factur-X invoice (`08-zugferd-invoice.pdf`); CI validates it with Mustang (PDF/A-3, EN 16931
  rules) and the KoSIT validator on every push.
- Docs: API reference and guides on GitHub Pages (https://mibuw.github.io/miPDFlib/), generated with DocFX.
- Docs: every public type and member has an XML documentation comment (IntelliSense and API reference); the
  compiler warning for missing comments is enabled again.

## 0.4.0

- E-invoices: `FacturX.CheckConsistency(doc)` checks whether the invoice number, issue date, seller and buyer, VAT
  identifier, IBAN and totals of the embedded XML appear in the visible PDF (plausibility check, e.g. for incoming
  invoices).
- E-invoices: `FacturX.Attach` rejects a profile that contradicts the guideline ID (BT-24) in the XML, for example
  `FacturXProfile.EN16931` for a MINIMUM invoice (behaviour change: this used to be accepted). XML without a
  guideline ID or with an unknown one is accepted as before. New: `FacturX.DetectProfile(xml)`.
- Docs: kerning is supported (removed from the "not supported" list in the creating documents guide).
- Docs: article "ZUGFeRD in .NET" linked in both readmes; generating the e-invoice XML stays out of scope
  (see the design decisions in `docs/PROGRESS.md`).

## 0.3.1

- Saving updates the document information: the modification date is set to now and, for documents opened from a
  file, "; modified with miPDFlib" is appended to the producer (once). Existing XMP metadata is kept in sync, so PDF/A
  documents stay valid. Options: `PdfSaveOptions.UpdateModificationDate`, `UpdateProducer`. Signing and LTV updates
  do not change the document information.
- Docs: comparison with iText and Syncfusion PDF (`docs/COMPARISON.md`), "Why miPDFlib?" and article links in both
  readmes, more descriptive package description.
- Docs: "Used by" section in both readmes.
- Docs: how-to guides for PAdES signing, ZUGFeRD / XRechnung invoices and replacing iText (`docs/howto`).
- Samples: ASP.NET Core web API (`samples/MiPdf.WebApi`) with Dockerfile – create, sign and validate PDFs.
- Docs fixes: signature options table in the signatures guide; barcodes and PAdES LTV are no longer listed as
  "not covered" in the migration guide.

## 0.3.0

- First stable (non-prerelease) release: installs without `--prerelease`. Same code as 0.2.8-alpha. Releases follow
  Semantic Versioning; until 1.0 the public API may still change between minor versions.

## 0.2.8-alpha

- Forms: radio groups, combo boxes and list boxes no longer set a white background (/MK /BG) either; `AddRadioGroup`,
  `AddComboBox` and `AddListBox` take `border`, `background` and `borderWidth` like the other field types. An invalid
  border width is rejected before the field is added.

## 0.2.7-alpha

- Forms: `AddCheckBox` no longer sets a white background (/MK /BG), like `AddTextField`, so a check box does not cover
  the page content below it; the new `background` parameter sets one.

## 0.2.6-alpha

- Forms: `AddTextField` and `AddCheckBox` take a `borderWidth` (0 = no border). `PdfWidget.Rotation` (/MK /R),
  `BorderColor`, `BackgroundColor` and `BorderWidth` change an existing widget and rebuild its appearance.
- Forms: check boxes and radio buttons rebuild their on/off appearances (`RegenerateAppearance`) from /MK, including
  the rotation /MK /R, and keep their state; their appearances now honor /MK /R.
- Signatures: the visible appearance is drawn upright on rotated pages (`PdfSignatureAppearance.KeepUpright`, default
  true) and honors /MK /R of an existing signature field. Code that rotated the appearance itself must drop that.

## 0.2.5-alpha

- Separate package readme for nuget.org (`src/MiPdf/NUGET-README.md`): nuget.org shows HTML as text and decoded
  the GitHub README incorrectly. The GitHub README uses absolute links and logo URL.

## 0.2.4-alpha

- The NuGet package is now published as `miPDFlib` (previously `MiPdf`, deprecated). Only the package reference
  changes: namespace and assembly stay `MiPdf`, the API is unchanged.

## 0.2.3-alpha

- Signatures: field locks (FieldMDP). `PdfSignatureOptions.FieldLock` / `PdfSignatureField.Lock` with
  `PdfFieldLock.All()`, `Include(..)`, `Exclude(..)` write /Lock and a FieldMDP signature reference; the validator
  reports the lock (`FieldLock`) and locked fields changed after signing (`ModifiedLockedFields`).

## 0.2.2-alpha

- First public release, published on nuget.org (Trusted Publishing).
- Contributing guide, Contributor License Agreement with CLA bot, issue and pull request templates, Dependabot.
- `NOTICE` with third-party attributions, included in the package.

## 0.2.1-alpha

- Signatures: RSASSA-PSS (`PdfSignatureOptions.RsaPadding`, `IExternalSigner.SignHash(hash, alg, padding)`,
  `CmsUtil.AssembleSignedData(..., rsaPadding)`), certificates issued with RSASSA-PSS in chain building and LTV.
- Tests and EU DSS validation for ECDSA P-384, P-521 and Brainpool P256r1/P384r1/P512r1.
- Fix: a raw ECDSA value (r || s) whose first byte is 0x30 was taken for DER in `CmsUtil.AssembleSignedData`
  (about one signature in 256 became invalid).
- PDF 2.0: files with data before the `%PDF-` header and offsets relative to the header are opened without repair
  and can be saved incrementally and signed; tested with the PDF Association's PDF 2.0 example files.

## 0.2.0-alpha

- Barcodes: QR Code, EPC QR (GiroCode), Data Matrix incl. GS1, Code 128/GS1-128, EAN-13/8, UPC-A, Code 39, ITF.
- Tagged PDF and PDF/UA-1 (layout engine tags headings, paragraphs, lists, tables, figures; PDF/UA checker).
- Signatures: PAdES B-LT/B-LTA (DSS with OCSP/CRL, document time-stamps), custom signed CMS attributes and
  signature dictionary entries, time-stamp failover, `SignDetailed`, `CmsUtil` (deferred signing with raw RSA/ECDSA
  values, adding time-stamps to foreign CMS), ink appearances, `SignatureCreator`.
- Hardening: `PdfLimits` (decompression bombs, image size, CMap entries), `PdfException` for malformed input,
  SSRF-safe revocation fetching, fuzz tests, `SECURITY.md`.
- Attachments and ZUGFeRD / Factur-X / XRechnung hybrid invoices (PDF/A-3).
- Annotations: text markup, free text, stamps, ink, shapes, lines, file attachments, flattening.
- Redaction with true removal of text, image pixels, vector graphics, annotations and form fields.
- Layout: lists, row spans, rows split across pages, kerning, soft hyphens and pattern hyphenation.
- Images: BMP and GIF input, image extraction (PNG/JPEG), free-space detection.
- Forms: push buttons with images, check box styles, XFA data, `ToolTip`.
- `IgnorePermissions`, PDF/A identification, text extraction before saving.
- Validated with veraPDF (PDF/A-1b/2b/2u/3b/3u, PDF/UA-1) and EU DSS (PAdES B-B to B-LTA).

## 0.1.0-alpha

- Core (parser, writer, incremental saving, repair), content creation, fonts, images, layout, manipulation,
  text extraction, forms, encryption, PAdES B-B/B-T signatures, PDF/A.
