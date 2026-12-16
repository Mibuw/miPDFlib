# Regression corpus

PDF files sorted by the feature they exercise, each with a JSON file of what is expected of it.
[CorpusTests.cs](CorpusTests.cs) opens every file and compares miPDFlib's results with the expectations:

- the pages, with their boxes, rotations and text;
- the title, the XMP metadata, outlines, links, form fields and attachments;
- the earlier versions of incremental updates;
- the rendered pages;
- a damaged file must report a warning, a clean one must not;
- after saving, the file reads and renders as before.

The files are written byte by byte by [corpus.py](corpus.py), without miPDFlib. The expected results do not come
from miPDFlib either:

- **Facts:** pages, boxes, rotations, text, metadata, outlines, links, fields, attachments, passwords and earlier
  versions are what corpus.py put into the file.
- **Text:** the text of each page is also read with Ghostscript (`txtwrite`) and pdftotext (`-raw`). Both must read
  the text corpus.py wrote, or the case names the tool that cannot and why (`unconfirmedBy`). For example, Ghostscript
  ignores `/ActualText`, and pdftotext reads past a wrong stream length. Encrypted files are read with the user
  password and with the owner password. A file that a tool cannot open names it in `notOpenedBy`: without
  Ghostscript, its text is confirmed by pdftotext alone, and it has no grid; without pdftotext, by Ghostscript alone.
- **Rendering:** a page whose look does not depend on installed fonts has a grid of 8 x 8 cells. Each cell holds the
  mean gray (0.3 R + 0.59 G + 0.11 B) of the page as Ghostscript renders it at 288 dpi, over the cells of the page at
  36 dpi. miPDFlib renders at 36 dpi, and each cell must be within 12 of Ghostscript's (at most 10 with Ghostscript
  10.07.1). Ghostscript renders at 288 dpi because at low resolutions it widens small fills and samples images.

The JSON files are written again on every run of corpus.py, so a change of a reference shows in the diff of the
commit that makes it. `references` in each file names the tool versions.

## Categories

| Folder | What the files exercise |
|---|---|
| `structure` | cross-reference tables and streams, hybrid files (with the free entries in the same section or in an update section), incremental updates, page trees with inherited attributes, damaged files |
| `text` | standard fonts and their encodings, `/Differences`, ToUnicode CMaps, `/ActualText`, Type 3 fonts |
| `graphics` | paths, colors, clipping, shadings, transparency, patterns, form XObjects |
| `images` | Flate images with predictors, low bit depths, palettes, stencil masks and soft masks; JPEG images |
| `encryption` | the standard security handler: RC4 40 and 128 bits, AES-128, AES-256 (revisions 5 and 6), crypt filters (RC4 with 40 and 128 bits, AES-128), unencrypted metadata, embedded files encrypted alone (`/EFF`, also with a crypt filter of their own as Acrobat writes them), object numbers and generations of more than one byte |
| `navigation` | outlines, named destinations, links, AcroForm fields |
| `producers` | files written by other programs (Ghostscript's `pdfwrite`) from programs of corpus.py |

## Adding a case

Every bug found in reading, text extraction or rendering gets a case here, unless it cannot be shown in a synthetic
file. The case is added with its fix.

1. Write a function in corpus.py with the `@case(category, name, description, features)` decorator. It returns the
   bytes of the file and its facts: `pages` (see `page_facts`), and if needed `password`, `ownerPassword`,
   `embeddedFilesPassword`, `title`, `metadataText`, `outlines`, `links`, `fields`, `attachments`, `versions`,
   `damaged`, `unconfirmedBy`, `notOpenedBy` and `referenceNote`.
2. Run the generator. Without case names it runs every case:

   ```
   python tests/MiPdf.Tests/Corpus/corpus.py --gs <path of gswin64c or gs> --pdftotext pdftotext structure/my-case
   ```

   It prints `PROBLEM` where Ghostscript or pdftotext read other text than the case says, or report problems with a
   file that is not damaged. Look into each one: the case may be wrong, or the tool may be. If the tool is wrong, name
   it in `unconfirmedBy` with the reason.
3. Run `CorpusTests` and commit the PDF and the JSON file with the fix.

An existing PDF is not written again unless `--rewrite` is given: files that Ghostscript writes contain dates and
IDs, so writing them again changes them.

Requirements: Python 3.10 or later with the packages `cryptography` (AES) and `Pillow` (JPEG, PPM), Ghostscript,
and pdftotext of xpdf or poppler. The references in the repository were made with Ghostscript 10.07.1 and xpdf's
pdftotext 4.00.

## Content

The files contain only content made by corpus.py:

- synthetic text and pictures;
- fonts whose glyphs are boxes (Type 3, and a Type 1 font for Ghostscript);
- the standard fonts without font programs.

Do not add sample files of other projects, fonts with licenses of their own, documents found on the web, or anything
with personal data.
