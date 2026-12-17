# miPDFlib fuzzer

Mutation fuzzing of the library with the documents in [seeds/](seeds/). A number chooses a seed and changes it in
one of three ways:

- the bytes of the file;
- the content of a stream (decoded, or encoded for image codecs and other filters);
- entries of dictionaries (references and cycles, huge arrays and strings, wrong types and names).

About 40 operations then run on the result: opening, document information, outlines, forms, the Factur-X invoice and
attachments; per page text, visible text, lines, letters, search, layout analysis with all exports, paths, images and
rendering; then signature validation, the PDF/A and PDF/UA checks, saving (also incrementally), removing hidden
information, importing pages, flattening, extracting pages, redacting areas and text and removing active content.
PostScript seeds are converted first.

A finding is:

| Kind | Meaning | Fails the run |
|---|---|---|
| `CRASH` | the worker process ended (a stack overflow, for example) | yes |
| `HANG` | an operation printed nothing for 90 seconds | yes |
| `EXCEPTION` | an exception other than `PdfException` | yes |
| `SLOW` | an operation took more than 10 seconds | no, reported only |
| `MEMORY` | an operation allocated more than 3 GB | no, reported only |

## Running it

```bash
dotnet build tests/MiPdf.Fuzz -c Release -f net8.0
dotnet tests/MiPdf.Fuzz/bin/Release/net8.0/MiPdf.Fuzz.dll run --first 0 --count 20000 --findings fuzz-findings
```

`run` starts one worker process per processor (`--workers`), each limited to 2 GB of memory, and restarts a worker
after a crash or a hang. The summary lists every kind of finding with the number of the first mutant; that mutant is
saved in the findings directory. Then:

```bash
dotnet tests/MiPdf.Fuzz/bin/Release/net8.0/MiPdf.Fuzz.dll repro fuzz-findings/4513-exception.pdf   # every step, exceptions in full
dotnet tests/MiPdf.Fuzz/bin/Release/net8.0/MiPdf.Fuzz.dll mutant 4513 mutant.pdf                    # a mutant by its number
```

A mutant depends on its number, the seed files and the library source: use the same commit to reproduce one.
Mutants of the bytes are the same bytes every time. Mutants of streams and dictionaries are saved again by the
library, so their bytes differ a little from run to run (the date of saving) and between the builds (compression);
the saved file of a finding is the exact mutant.

## On .NET Framework and Mono

The fuzzer also targets net48 and then runs the netstandard2.0 build of the libraries:

```bash
dotnet build tests/MiPdf.Fuzz -c Release -f net48
tests/MiPdf.Fuzz/bin/Release/net48/MiPdf.Fuzz.exe run --first 0 --count 1000        # .NET Framework (Windows)
mono tests/MiPdf.Fuzz/bin/Release/net48/MiPdf.Fuzz.exe run --first 0 --count 1000   # Mono
```

`repro`, `mutant` and `seeds` work the same way. The workers of Mono are limited to 2 GB of memory as well; those of
.NET Framework are not limited. Mono does not count the bytes allocated, so it reports no `MEMORY` finding.

## Nightly run

The workflow [fuzz.yml](../../.github/workflows/fuzz.yml) runs 40,000 other mutants every night with .NET 8, and
the first 20,000 of them with the net48 build on Mono; any crash, hang or unexpected exception fails it. As the
repository is public, the log names only the number of findings and the range, not the mutants or where in the code
they fail – documents that crash the library would be ready-made attacks until the fix is released. Run the range
from the log locally with the commit of the run to get them, and report or fix them as described in
[SECURITY.md](../../SECURITY.md).

## Seeds

The seeds are kept in the repository so that a number means the same document everywhere. `seeds <dir>` writes them
again (from the repository root):

```bash
dotnet tests/MiPdf.Fuzz/bin/Release/net8.0/MiPdf.Fuzz.dll seeds tests/MiPdf.Fuzz/seeds
```

They are synthetic: layout with lists and tables, tagged PDF, annotations with a script and a launch action, forms,
vector graphics, nested content (forms that draw each other, graphics states saved deeper than the readers keep, a
Type 3 glyph that paints paths, long operand arrays), images, layers, encryption, a signature, a Factur-X invoice, a TrueType font made in code
([TestFont.cs](TestFont.cs)), pages with the images of the decoder tests (JPEG, JPEG 2000, JBIG2 – from SerenityOS,
BSD-2-Clause, see [NOTICE](../../NOTICE) – and CCITT fax) and two PostScript programs. Writing them again changes the
mutants, as the signature, the encryption and the file identifiers are new each time.
