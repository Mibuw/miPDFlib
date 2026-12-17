# Contributing to miPDFlib

Thank you for helping to improve miPDFlib! Bug reports with a reproducible example are the most valuable
contribution – a PDF library gets robust through the unusual files of its users.

Everyone taking part in issues, discussions and pull requests is expected to follow the
[Code of Conduct](CODE_OF_CONDUCT.md).

## Reporting bugs and requesting features

- Use the issue templates (*Issues → New issue*). Please state the miPDFlib version, the .NET version and the
  operating system, and add a minimal code example.
- **Sample PDFs:** attach a file only if it contains no confidential or personal data. If the problem only
  occurs with a confidential document, try to reproduce it with a document you create yourself, or describe the
  producing software (`/Producer`) and the error.
- **Security problems** are reported privately, never in a public issue – see [SECURITY.md](SECURITY.md).
- Questions about using the library and feature ideas are best asked in
  [Discussions](https://github.com/Mibuw/miPDFlib/discussions) (*Q&A* and *Ideas*).

There is no guaranteed response time for bugs and feature requests; the project is maintained alongside other
work – see [SUPPORT.md](SUPPORT.md) for the guideline. Security reports are answered within the times given in
[SECURITY.md](SECURITY.md).

## Pull requests

Looking for a place to start? Issues labelled
[good first issue](https://github.com/Mibuw/miPDFlib/labels/good%20first%20issue) are small and well described;
[help wanted](https://github.com/Mibuw/miPDFlib/labels/help%20wanted) marks larger features.

1. For larger changes, open an issue first so that the approach can be agreed on before you invest time.
2. Fork the repository and create a branch from `main`.
3. Make your change, add tests and update the documentation (see below).
4. Run `dotnet build -c Release` and `dotnet test -c Release` – both must pass without errors and without warnings
   (CI treats warnings as errors). CI also validates the documents of `tests/MiPdf.Conformance` with veraPDF and
   verifies their signatures with OpenSSL; after changes to PDF/A, PDF/UA, tagging or redaction, run
   `dotnet run --project tests/MiPdf.Conformance -f net8.0 -- <directory>` and check the files with the flavours in
   `manifest.txt`. After changes to e-invoices or text extraction, run
   `dotnet run --project tests/MiPdf.EInvoice -f net8.0 -- <ZUGFeRD corpus> <directory>` from the repository root
   (the corpus commit is in `.github/workflows/ci.yml`); `--update` rewrites `tests/MiPdf.EInvoice/expected.txt`, whose changes
   belong into the pull request. The line and branch coverage that CI reports in the summary of the `coverage` job
   is measured locally with
   `dotnet test tests/MiPdf.Tests -c Release -f net10.0 --settings tests/coverage.runsettings --results-directory coverage`
   (set `MIPDF_TEST_TIME_SCALE=10`: instrumented code is slower than the time limits of some tests allow) and
   summarized with `python tests/coverage-summary.py coverage`. Mutation testing with Stryker.NET runs every week in
   [mutation.yml](.github/workflows/mutation.yml) and locally: `dotnet tool restore` installs it (dotnet-tools.json),
   then run `dotnet stryker` in `tests/MiPdf.Tests` (with `MIPDF_TEST_TIME_SCALE=10`). [stryker-config.json](tests/MiPdf.Tests/stryker-config.json)
   mutates the reading of files (lexer, parser, cross-reference tables, repair), the stream filters, the standard
   security handler, certificate encryption and the encryption settings of documents; add the files you changed to
   `mutate`. A mutant that survives needs a test unless it cannot change a result.
5. Open the pull request and fill in the checklist.
6. On your first pull request the CLA bot asks you to accept the [Contributor License Agreement](CLA.md) by
   posting a comment. This is needed once.

### Why a CLA?

You keep the copyright in your contribution. The CLA grants the maintainer the rights to distribute it as part
of miPDFlib – under the Apache License 2.0 and, if ever needed, under other license terms – and confirms that the
code is yours to contribute. This keeps the licensing of the project clear for all users.

## Rules for code

- **From the specifications:** implement from the public specifications (ISO 32000, ISO 19005, ISO 14289,
  ETSI EN 319 142, the RFCs). Do not copy or translate code from iText, Syncfusion, PDFBox, pdf.js or any other
  project, and do not read their sources while implementing the same feature. The exceptions – a few tables and the
  Indic shaping rules from permissively licensed projects – are listed in [NOTICE](https://github.com/Mibuw/miPDFlib/blob/main/NOTICE) with their licenses; a new
  one needs prior discussion.
- **No new dependencies** without prior discussion. The library deliberately depends only on
  `System.Security.Cryptography.Pkcs`, and its netstandard2.0 build on the Microsoft packages that bring what .NET has
  built in (see [ARCHITECTURE.md](docs/ARCHITECTURE.md#netstandard20)). No native code, no `unsafe`. Every project has a NuGet lock file
  (`packages.lock.json`) that pins the dependency tree with content hashes; when you change a package reference, run
  `dotnet restore` and commit the updated lock files – CI restores in locked mode and fails if they do not match.
- **Targets:** net8.0, net10.0 and netstandard2.0. Everything must work on Windows, Linux and macOS, and on .NET
  Framework, which uses the netstandard2.0 build: run the tests with `-f net48` on Windows too. CI also runs them on
  Mono, which has no ECDSA and no RSASSA-PSS: mark tests that sign with them `[NotOnMonoFact]` or
  `[NotOnMonoTheory]`. Write the code for all
  targets alike; for an API that netstandard2.0 lacks, add an internal polyfill with its name in
  `src/MiPdf/Polyfills` (`#if NETSTANDARD2_0`) rather than a second version of the code, and a test to
  `tests/MiPdf.Tests/Core/BclParityTests.cs`: it runs against .NET on net8.0 and net10.0 and against the polyfill
  on net48, with the same expectations.
- **Untrusted input:** parsing code must stay within `PdfLimits`, detect cycles and raise `PdfException` for
  malformed input (see [SECURITY.md](SECURITY.md) and [ARCHITECTURE.md](docs/ARCHITECTURE.md)).
- **Style:** follow the style of the surrounding code (nullable reference types enabled, file-scoped namespaces,
  XML documentation for public APIs). Comments, documentation and commit messages are written in English.
- **Public API:** keep breaking changes to a minimum and describe them in the pull request. The public API of each
  package is recorded in `PublicAPI.Shipped.txt` (released) and `PublicAPI.Unshipped.txt` (since the last release)
  in its project folder (`src/MiPdf`, `src/MiPdf.Rendering`, `src/MiPdf.PostScript`); members that exist only on
  .NET 10 are in `src/MiPdf/PublicAPI/net10.0`. A public member that is added, removed or changed without updating
  `PublicAPI.Unshipped.txt` fails the build (RS0016/RS0017); the IDE quick fix or
  `dotnet format analyzers src/MiPdf/MiPdf.csproj --diagnostics RS0016 --severity info` adds the entries. On a
  release the entries move to `PublicAPI.Shipped.txt`.

## Tests

- Every bug fix comes with a regression test, every feature with tests (xUnit, `tests/MiPdf.Tests`).
- Prefer round-trip tests: create → save → open with the library's own parser → check.
- What must hold for any input – reading never raises anything but `PdfException`, what is written is read back,
  redacted text is left nowhere in the file – is tested as a property with FsCheck ([PropertyTests.cs](tests/MiPdf.Tests/Core/PropertyTests.cs)); properties of
  whole documents – page operations compared with a model of the pages, incremental updates, the cross-reference
  table, extracted text, graphics states – are in [DocumentPropertyTests.cs](tests/MiPdf.Tests/Core/DocumentPropertyTests.cs). Add a property where one fits.
  A failing property names the input and the seed to generate it again.
- Every bug found in reading, text extraction or rendering also gets a file in the regression corpus
  ([tests/MiPdf.Tests/Corpus](tests/MiPdf.Tests/Corpus/README.md)). Its files are written by a script without
  miPDFlib, and their expected results are confirmed with Ghostscript and pdftotext.
- Test documents are generated in the test code. Small binary fixtures may be added to `tests/MiPdf.Tests/Resources`
  if they are synthetic and free of confidential or personal data.
- Signature tests use the test PKI in the test project; never commit real certificates or private keys.
- Changes to parsing, decoding, text extraction or rendering: run the fuzzer for some thousand mutants
  ([tests/MiPdf.Fuzz](tests/MiPdf.Fuzz/README.md)); it also runs every night.

## Documentation

- Update the guides in `docs/guide` and the XML documentation for public API changes.
- Add an entry to [CHANGELOG.md](CHANGELOG.md) under "Unreleased".
- `README.md` is shown on GitHub, `src/MiPdf/NUGET-README.md` on nuget.org (Markdown only, no HTML, absolute links).
  Keep both in sync when features or links change.

## Maintainers and roles

| Role | Who | Access and responsibilities |
|---|---|---|
| Maintainer | Wolfgang Mitterbucher ([Mibuw](https://github.com/Mibuw)) | The only person with access to sensitive resources: administrator of the GitHub repository (settings, rulesets, releases, secrets), owner of the packages on nuget.org (published only by the release workflow through Trusted Publishing) and recipient of the private vulnerability reports. Reviews and merges pull requests, decides on dependencies and releases, and handles security reports as described in [SECURITY.md](SECURITY.md). |
| Contributor | anyone | Proposes changes through pull requests (after signing the [CLA](CLA.md)) and reports bugs; no access to sensitive resources. |

## License

By contributing you agree that your contributions are licensed under the [Apache License 2.0](LICENSE) and
the terms of the [CLA](CLA.md).
