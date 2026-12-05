# Redaction

Redaction **removes** content – it does not just paint black boxes over it. Namespace `MiPdf.Redaction`.

```csharp
using var doc = PdfDocument.Open("contract.pdf");

doc.RedactText("John Smith");                                             // every occurrence
doc.RedactText(new Regex(@"AT\d{2}(?: ?\d{4}){4}"));                      // IBANs, e-mail addresses, ...
doc.GetPage(2).Redact(new[] { new PdfRectangle(72, 500, 300, 560) },     // areas in page coordinates
    new RedactionOptions { OverlayText = "REDACTED", FillColor = PdfColor.Black });

doc.Save("contract-redacted.pdf");                                        // always a complete save
```

Two-step workflow (review before applying):

```csharp
page.MarkForRedaction(page.FindText("Confidential")[0], "removed");   // Redact annotation, visible in viewers
doc.Save("marked.pdf");
// ... later
doc.ApplyRedactions();
```

Every mark keeps its own overlay text (`/OverlayText`); it takes precedence over `RedactionOptions.OverlayText`,
while fill color and the other settings come from the options passed to `ApplyRedactions`.

## What is removed

| Content | Behaviour |
|---|---|
| Text | Glyphs whose box overlaps an area (default ≥ 30 %, `GlyphOverlapThreshold`) are removed from the content stream; the remaining text keeps its exact position. Works for simple and CID fonts, invisible text, `Tj`/`TJ`/`'`/`"`. |
| Form XObjects (letterheads, stamps) | redacted recursively; a redacted copy replaces the original for this page |
| Images | completely covered: removed; partially covered: the pixels inside the area are set to black (Flate/LZW/uncompressed images with 1, 8 or 16 bits per component, stencil masks become transparent). JPEG, JPEG 2000, JBIG2 and CCITT fax images (typical for scans) are decoded and partially redacted as well; the result is stored losslessly (Flate). Images that cannot be decoded (damaged data, JPEG 2000 with an opacity channel) are removed completely – reported in `RedactionResult.Warnings`. Inline images touching an area are removed. |
| Vector graphics | paths completely inside an area are removed; partially overlapping paths stay (covered by the box) |
| Annotations, form fields | removed when they intersect an area (`RemoveAnnotations`), together with their pop-ups and replies |
| Logical structure (tags) | the alternate text (`/Alt`), replacement text (`/ActualText`) and expansion (`/E`) of the structure elements whose content was redacted, and of the elements around them, are removed; references to removed annotations and images are removed from the structure |
| Resources | originals that are no longer drawn are dropped from the page, so they are not written to the file |

`RedactText` also searches the text outside the page content, wherever it is on the page: annotations whose text
(contents, author, subject, rich text) contains a match and form fields whose value or tool tip contains one are
removed (`RemoveAnnotations`), and every text of a structure element that contains a match is removed.

`RedactionResult` reports the removed glyphs, images, paths, annotations and texts of the structure.

## Important

- Redacted documents must be saved **completely**. An incremental save would keep the original content in the file;
  miPDFlib therefore throws if `PdfSaveOptions.Incremental` is used after redacting.
- Redaction works on page content, annotations, form fields and the logical structure. Text in bookmarks, document
  information, XMP metadata, attachments or JavaScript is not changed – check or remove these separately (`doc.Info`,
  `doc.Outlines`, `doc.RemoveAttachment`).
- Redacting an area removes what is inside that area on that page. A form XObject that is drawn on other pages as well
  is redacted on this page only (it gets a redacted copy); `RedactText` redacts every page.
- Signatures covering redacted pages become invalid (the content changes), as with any other tool.

## Limits

Redacting a page has the limits of text extraction (see
[Limits for untrusted documents](text-extraction.md#limits-for-untrusted-documents)), set in `RedactionOptions`:
`Timeout` (default 60 seconds per page, the search for the text included) and `MaxGlyphs` (default 1,000,000 glyphs
per page; each copy of a form that redaction makes counts as ten). A page beyond them is given up with a
`PdfException` and is **not redacted**; the pages before it are, and `ApplyRedactions` keeps the marks of the page.
Do not save a document after such an exception as if it were redacted.
