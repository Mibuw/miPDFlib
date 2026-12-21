# How miPDFlib is tested

miPDFlib opens files from anyone, signs documents that must still verify years later and writes documents that
must meet PDF/A, PDF/UA and e-invoice standards. It is therefore tested in several independent ways. Wherever
possible, the expected results do not come from miPDFlib itself. They come from the program that wrote a test file,
from other tools (Ghostscript, pdftotext, veraPDF, OpenSSL, Mustang, the KoSIT validator) or from the standard.

| Method | What it checks | When |
|---|---|---|
| [Unit tests](#unit-tests) | 2230 tests of every feature area | every push and pull request, on Linux and Windows, with .NET 8 and .NET 10, on Windows with .NET Framework 4.8 and on Linux with Mono 6.12 |
| [Packages](#packages) | the NuGet packages in a .NET Framework 4.8 application | every push, on Windows and on Mono, and before every release |
| [Property-based tests](#property-based-tests) | 21 tests with new generated inputs on every run | every test run |
| [Regression corpus](#regression-corpus) | 37 synthetic PDF files written without miPDFlib, with results confirmed by Ghostscript and pdftotext | every test run |
| [Attack files](#attack-files) | crafted files for the published attacks on PDF processing and signatures | every test run |
| [PDF/A and PDF/UA](#pdfa-and-pdfua) | a document for every level, validated with veraPDF | every push, created with .NET 8 and on Mono |
| [Signatures](#signatures) | signed documents verified with OpenSSL | every push, signed with .NET 8 and on Mono |
| [E-invoices](#e-invoices) | Mustang and the KoSIT validator; 125 invoices of the ZUGFeRD corpus | every push, with .NET 8 and on Mono |
| [Coverage](#coverage) | 89.9 % of the lines and 74.9 % of the branches of the libraries; on .NET Framework 91.2 % and 76.4 % | every push |
| [Static analysis](#static-analysis-and-repository-checks) | CodeQL, OpenSSF Scorecard | every push and every week |
| [Fuzzing](#fuzzing) | 40,000 new mutated documents, about 40 operations on each; 20,000 of them on Mono too | every night |
| [Mutation testing](#mutation-testing) | whether the tests detect changes to the code: 92.5 % to 93.3 % of them are detected | every week |
| [Checks during development](#checks-during-development) | third-party PDFs, rendering compared with Ghostscript, signatures checked with the EU DSS validator and Adobe Acrobat, accessibility checked with PAC and Acrobat | while a feature is built |
| [Security audit](#security-audit) | OWASP ASVS 5.0 and the published attacks on PDF | December 2026; all findings fixed |

The figures are those of December 2026 (version 1.11.1).

## Unit tests

[tests/MiPdf.Tests](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.Tests) has 2230 tests (xUnit). They run on
Linux and Windows, with .NET 8 and with .NET 10, on Windows with .NET Framework 4.8 and on Linux with Mono 6.12; both
use the netstandard2.0 build of the libraries. 10 of them need .NET 10 (the ML-DSA post-quantum signatures), and 223
more need .NET, most of them because they compare the managed implementations of the netstandard2.0 build with those
of .NET:

- the RFC 3161 time-stamp types: tokens, TSTInfos, requests and responses of 126 kinds, and on every run 300 damaged
  tokens and 600 damaged TSTInfos, which must be read or refused as .NET reads or refuses them;
- the certificate chain with custom trust anchors: 58 chains – validity, signatures, path lengths, key usages, name
  constraints, damaged extensions, offline revocation, loops – with the same flags as X509Chain on Windows and the
  same decision elsewhere;
- zlib and deflate decoding: the same bytes in each read and the same errors as ZLibStream and DeflateStream for
  whole, truncated and damaged data;
- decimal numbers: 200,000 random numbers – signs, exponents, numbers beyond the range of doubles and with 1,000
  digits – read to the same double as double.Parse.

The members of .NET that the netstandard2.0 build replaces with code of its own because .NET Standard 2.0 lacks them
– Latin-1 with its best-fit characters, the one-call AES methods, zlib streams, the rounding of floats, the
enumeration of files, string, span and collection helpers and more – are tested with the same expectations on every
target framework ([BclParityTests.cs](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Tests/Core/BclParityTests.cs)):
on .NET 8 and 10 the tests check .NET itself, on .NET Framework and Mono the replacements, down to the exceptions and
edge cases such as negative zero.

The decisions of the chain, HTTP with checked redirects, the doubles of decimal numbers (midpoints between doubles go
to the even one) and the automaton of the Indic syllable grammar (compared with Regex) are tested on .NET Framework as
well, and so are the managed verification of ECDSA on six curves and of RSASSA-PSS, which must decide on valid and
altered signatures as .NET decides, and the reader of PKCS #12 files, which must find the certificates and keys that
.NET finds in nine files of OpenSSL. Mono has neither ECDSA nor RSASSA-PSS and reads no PKCS #12 file encrypted with
PBES2, so the netstandard2.0 build uses its own code there; 1885 of the tests run on Mono, and those that sign with
ECDSA or RSASSA-PSS are skipped. Two tests run on .NET Framework only: names must be resolved on the calling thread,
not on the thread pool, and the CryptoAPI of Windows must decide on the RSASSA-PSS signatures of miPDFlib as on one
of .NET (Windows 11 accepts both, Windows Server 2022 and 2025 reject both). The build treats every compiler warning
as an error, including those of NuGet's audit of packages with known vulnerabilities.

## Packages

The `package` job of CI packs the three libraries with a version of its own and builds
[tests/MiPdf.PackageTest](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.PackageTest), a .NET Framework 4.8
application that references the packages as users do: with their dependencies from nuget.org and the binding
redirects that the build generates for them. It runs on Windows and on Mono and checks that the netstandard2.0 build is loaded, and that it
creates, opens, renders, converts PostScript, encrypts, signs and validates, and writes a ZUGFeRD invoice that
passes the PDF/A-3 check. The release workflow runs it on Mono with the packages it publishes, after the unit tests
on .NET 8, .NET 10 and Mono with the same build.

## Property-based tests

21 tests with [FsCheck](https://fscheck.github.io/FsCheck/) generate new inputs on every run
([PropertyTests.cs](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Tests/Core/PropertyTests.cs),
[DocumentPropertyTests.cs](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Tests/Core/DocumentPropertyTests.cs)):

- documents built from random tokens, and the text of random content streams, also behind filters and predictors,
  raise no exception other than `PdfException`;
- objects, strings, numbers and text strings are read back as they were written;
- encrypted documents open with their passwords and with no other;
- redacted text and hidden information placed anywhere in a generated document are nowhere in the saved file;
- random page operations give the pages of a model of the document; incremental updates leave the file before them
  unchanged; saved files reference only objects of their cross-reference table and keep nothing of removed pages.

## Regression corpus

[tests/MiPdf.Tests/Corpus](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Tests/Corpus/README.md) has 37
PDF files sorted by the feature they exercise: structure and repair, text, graphics, images, navigation, encryption
and files as other producers write them. A Python script writes them byte by byte, without miPDFlib, and the
expected results do not come from miPDFlib either:

- pages, boxes, rotations, text, metadata, outlines, links, form fields, attachments, passwords and earlier
  versions are what the script put into the file;
- the text of each page is also read with Ghostscript and pdftotext, and both must read what the script wrote, or the
  file names the tool that cannot and why;
- the rendered pages are compared with Ghostscript's rendering, cell by cell of a grid;
- a damaged file must report a warning and a clean one must not, and every file must read and render the same after
  saving.

Every bug found in reading, text extraction or rendering is added to the corpus as a new file.

## Attack files

[tests/MiPdf.Tests/Security](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.Tests/Security) has tests with
crafted files for the attacks the [security audit](SECURITY-AUDIT.md) examined, among them:

- decompression bombs, huge and deeply nested objects;
- content that takes unlimited time or memory;
- hidden text;
- active content;
- changes after signing that cover the signed content (shadow attacks, evil annotations);
- broken encryption.

Every problem the fuzzer finds becomes such a test.

## PDF/A and PDF/UA

[tests/MiPdf.Conformance](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.Conformance) creates a document for
every level miPDFlib writes: PDF/A-1a to PDF/A-4f, PDF/UA-1 and PDF/UA-2, and PDF/UA together with PDF/A-2a and
PDF/A-4. Some of them are also signed with a visible signature (RSA and ECDSA), and some are redacted and stripped of
hidden information: both must keep the document conforming. The documents are created twice, with .NET 8 and with
the netstandard2.0 build on Mono (where the second signature is RSA too: Mono has no ECDSA), and both sets are
validated. Each document has the content of a typical report:
headings, a link, a list, a table, an image with alternate text, header and footer, form fields, and an attachment
where the level allows one. [veraPDF](https://verapdf.org/) validates every document on every push; its version is
pinned by the digest of its image.

## Signatures

The signed documents of the conformance job are verified with OpenSSL, independently of miPDFlib: a separate script
takes the signed bytes and the signature container from the file. The unit tests check signing and validation with
RSA, RSA-PSS, ECDSA and ML-DSA, time-stamps, the validation data of PAdES B-LT and B-LTA, certification and field
locks, and the verdicts of validation after ETSI EN 319 102-1. Their certificate authorities and time-stamp
authorities run inside the tests.

## E-invoices

- The ZUGFeRD sample and the e-invoice of the web API sample are validated with
  [Mustang](https://www.mustangproject.org/) (PDF/A-3 and the rules of EN 16931). The XML of the sample is also
  validated with the [KoSIT validator](https://github.com/itplr-kosit/validator) and the XRechnung configuration.
- [tests/MiPdf.EInvoice](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.EInvoice) reads, saves again and
  signs the 125 invoices of the [ZUGFeRD corpus](https://github.com/ZUGFeRD/corpus) (ZUGFeRD 1.0, 2.0, 2.1 /
  Factur-X and XRechnung). It compares the profile and the consistency check of each invoice with its expected
  results.
- It also creates an invoice of every profile, which Mustang validates, also signed.
- It runs twice, with .NET 8 and with the netstandard2.0 build on Mono, with the same expected results; Mustang
  validates the invoices of both.

The validators and the corpus are pinned by version, SHA-256 and commit.

## Coverage

The `coverage` job of CI measures the line and branch coverage of the libraries with coverlet, on Linux with .NET 10,
and lists the folders and files with the most branches not covered. The `coverage-netfx` job does the same on
Windows with .NET Framework 4.8, which runs the netstandard2.0 build: the code that replaces members of .NET there
runs only in that build. Each build has some code of its own, and some tests run on one platform only, so the
figures differ. In December 2026:

| Library | Lines | Branches | Lines, .NET Framework | Branches, .NET Framework |
|---|---:|---:|---:|---:|
| MiPdf | 89.6 % | 75.5 % | 91.4 % | 77.5 % |
| MiPdf.Rendering | 91.4 % | 80.3 % | 91.3 % | 80.2 % |
| MiPdf.PostScript | 90.7 % | 70.1 % | 90.7 % | 70.1 % |
| **All** | **89.9 %** | **74.9 %** | **91.2 %** | **76.4 %** |

Coverage only reports; no threshold fails the build. That a line runs does not mean that a test checks its result.
[Mutation testing](#mutation-testing) measures that.

## Static analysis and repository checks

CodeQL analyzes every change and runs every week. OpenSSF Scorecard checks the repository; the project has the
[OpenSSF Best Practices](https://www.bestpractices.dev/projects/17665) badge at the passing level and meets level 2
of the OpenSSF Baseline. The [supply chain](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md#verification) is
covered as well: actions pinned by commit, NuGet lock files, Dependabot, and attested release packages.

## Fuzzing

[tests/MiPdf.Fuzz](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Fuzz/README.md) changes 22 seed documents:
images of every codec, a TrueType font, forms, signatures, a ZUGFeRD invoice and PostScript programs. About 40
operations run on each mutant, from opening and text extraction to rendering, signature validation, redaction and
saving.

Every night 40,000 new mutants run with .NET 8, and the first 20,000 of them also with the netstandard2.0 build on
Mono. A crash, a hang or an exception other than `PdfException` fails the run. Its
log names no failing document: until the fix is released, that would be a ready-made attack. The problems the
fuzzer found are fixed and listed in the [security audit](SECURITY-AUDIT.md). Before nightly fuzzing began, about
170,000 mutated documents were run locally; what they found was fixed in 1.5.3.

## Mutation testing

[Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/) changes the code, for example an operator, a
condition or a constant, and runs the tests against each change (a mutant). A mutant that no test detects shows a
gap in the tests. It runs every week in CI
([mutation.yml](https://github.com/Mibuw/miPDFlib/blob/main/.github/workflows/mutation.yml),
[stryker-config.json](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Tests/stryker-config.json)) on the
code that reads files, the stream filters, the standard security handler, certificate encryption and the encryption
settings of documents:

| Code | Detected before the tests written for it | Detected now |
|---|---:|---:|
| reading files, stream filters, standard security handler | 76.3 % | 92.5 % |
| certificate encryption, encryption settings | 83.0 % | 93.3 % |

The tests written for it found five bugs. Most of the mutants left change only error messages, or cases that cannot
occur, or they give the same result.

## Checks during development

Some checks need files or programs that cannot be in the repository or in CI. They are made while a feature is
built:

- **Third-party PDFs:** a corpus of PDFs from other producers, which is not in the repository. Each file is opened,
  every stream is decoded, the file is written in all three modes (full, with object streams, incremental), and the
  results are opened again and checked with Ghostscript.
- **Rendering:** pages are compared with Ghostscript's rendering, among them the test files of pdf.js. For vector
  graphics and images the mean difference is below one level of 255.
- **Signatures:** signed documents are validated with the [EU DSS](https://github.com/esig/dss) validator (RSA,
  RSA-PSS and ECDSA, PAdES B-B to B-LTA, field locks, form changes and further signatures after signing) and opened in
  Adobe Acrobat. The EU DSS validator does not support ML-DSA yet; those signatures are verified with OpenSSL 3.5 and
  4.0. The same kinds of signatures, made by the netstandard2.0 build on .NET Framework and on Mono, were checked with
  the EU DSS validator too, with the same results as those of the .NET 8 build.
- **Accessibility:** PDF/UA documents are checked with [PAC](https://pac.pdf-accessibility.org/) and the
  accessibility check of Adobe Acrobat.
- **Files written by Acrobat:** documents that Acrobat encrypted are opened and saved again with miPDFlib, and the
  results are opened in Acrobat again. Such a check found that miPDFlib decrypted attachments with a crypt filter of
  their own with the wrong key (fixed in 1.10.0).

## Security audit

The [security audit](SECURITY-AUDIT.md) of December 2026 examined miPDFlib against OWASP ASVS 5.0 and the published
attacks on PDF processing, signatures and certification. It lists every finding and its status; all of them are
fixed. [SECURITY.md](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md) describes the threat model and what an
application must do itself.

## What the tests do not show

- A quarter of the branches is not run by any test; the coverage job lists where they are.
- Mutation testing covers the code that reads files and the encryption code, not yet the whole library.
- The third-party corpus and the checks with Acrobat, PAC and the EU DSS validator are not repeated on every change.
- No test proves the absence of bugs. Please report what you find, as described in
  [CONTRIBUTING.md](https://github.com/Mibuw/miPDFlib/blob/main/CONTRIBUTING.md), and vulnerabilities privately as
  [SECURITY.md](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md) describes.

## Running the tests

```bash
dotnet test                                                   # unit, property and corpus tests
dotnet run --project tests/MiPdf.Conformance -f net8.0 -- out # the PDF/A and PDF/UA documents (validate with veraPDF)
dotnet run --project tests/MiPdf.Fuzz -c Release -f net8.0 -- run --first 0 --count 1000   # 1,000 mutants
dotnet tool restore && cd tests/MiPdf.Tests && dotnet stryker # mutation testing (takes hours)
```

The [fuzzing README](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Fuzz/README.md) and the
[corpus README](https://github.com/Mibuw/miPDFlib/blob/main/tests/MiPdf.Tests/Corpus/README.md) describe their
options. `python tests/MiPdf.Tests/Corpus/corpus.py --gs <Ghostscript> --pdftotext pdftotext` writes the corpus files
and their references again.
