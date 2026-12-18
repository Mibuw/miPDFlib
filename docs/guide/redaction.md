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
| Form XObjects (letterheads, stamps) | redacted recursively, sixteen levels deep, as the renderer draws them and text extraction reads them; a redacted copy replaces the original for this page. A form nested deeper that touches an area is removed with all it draws – reported in `RedactionResult.Warnings`. A form that draws itself (directly or through other forms) loses the inner use in its copy; the renderer does not draw that use either |
| Images | completely covered: removed; partially covered: the pixels inside the area are set to black (Flate/LZW/uncompressed images with 1, 8 or 16 bits per component, stencil masks become transparent). JPEG, JPEG 2000, JBIG2 and CCITT fax images (typical for scans) are decoded and partially redacted as well; the result is stored losslessly (Flate). Images that cannot be decoded (damaged data, JPEG 2000 with an opacity channel) are removed completely – reported in `RedactionResult.Warnings`. Inline images touching an area are removed. |
| Vector graphics | paths completely inside an area are removed; partially overlapping paths stay (covered by the box) |
| Annotations, form fields | removed when they intersect an area (`RemoveAnnotations`), together with their pop-ups and replies |
| Logical structure (tags) | the alternate text (`/Alt`), replacement text (`/ActualText`) and expansion (`/E`) of the structure elements whose content was redacted, and of the elements around them, are removed; references to removed annotations and images are removed from the structure |
| Resources | originals that are no longer drawn are dropped from the page, so they are not written to the file |
| Thumbnails, private data | a redacted page loses its thumbnail (`/Thumb`) and the private data of the application that made it (`/PieceInfo`), which can show or hold the original; redacted copies of images and forms keep neither theirs nor their XMP metadata; the thumbnails in the XMP metadata of the document go too |

`RedactText` draws no box over a match in a hidden layer that no visible text overlaps: the text is removed, and the
page looks as before instead of showing where hidden text was – unless an image, a graphic or an annotation lies under
it, which is redacted as in any area.

In a tagged document the boxes are artifacts, as PDF/UA requires. In a PDF/A, PDF/UA or PDF/X document set an embedded
`OverlayFont` (`PdfTrueTypeFont.FromFile(..)`) for the overlay text: the default, Helvetica, is not embedded, and with
it redaction throws a `PdfException` (from 1.9.0) before anything is redacted. Without overlay text no font is used.

`RedactText` also searches the text outside the page content, wherever it is on the page: annotations whose text
(contents, author, subject, rich text, the name or description of an attached file, the address of a link, also
percent-encoded as in "M%C3%BCller") contains a
match, form fields whose value or tool tip contains one, and signatures whose signer name, reason, location or contact
information contains one are removed (`RemoveAnnotations`); every text of a structure element that contains a match is
removed, and a structure element left without content goes too.

From 1.9.0 it also searches the document outside its pages:

| Where | Behaviour |
|---|---|
| Bookmarks | the matches in the titles are replaced; a bookmark whose web link contains one loses the link |
| Document information, XMP metadata | the matches are replaced – in the metadata of the document and of every page, image or other object that has some. A date that contains one is removed (changed, it would no longer be a date); the identification of PDF/A, PDF/UA and PDF/X stays |
| Page labels, layer names | the matches are replaced |
| Embedded files | files whose name, file name or description contains a match are removed |
| XFA forms | removed if their data contains a match; the fields of the AcroForm stay |

Matches outside the pages are replaced with `OverlayText`, or removed if it is null. The content of embedded files and
JavaScript are not searched: `RedactionResult.Warnings` names the files and says whether the document has JavaScript.
Remove them with `RemoveHiddenInformation` (below), `RemoveAttachment` or `RemoveActiveContent`.

`RedactionResult` reports the removed glyphs, images, paths, annotations and texts of the structure, the texts changed
outside the pages (`DocumentTextsRedacted`) and the removed attachments (`AttachmentsRemoved`).

## Important

- Redacted documents must be saved **completely**. An incremental save would keep the original content in the file;
  miPDFlib therefore throws if `PdfSaveOptions.Incremental` is used after redacting.
- Text redaction does not search the content of embedded files, JavaScript, or the certificates and validation data
  (`/DSS`) of the signatures that stay – certificates name the signers. Area redaction (`Redact`, `ApplyRedactions`)
  removes what lies in the areas, nothing outside the pages. Remove metadata, attachments and the like with
  `RemoveHiddenInformation`.
- Redacting an area removes what is inside that area on that page. A form XObject that is drawn on other pages as well
  is redacted on this page only (it gets a redacted copy); `RedactText` redacts every page.
- All signatures of the document become invalid: a redacted document must be saved completely, which rewrites the
  signed bytes. Sign it again after redaction if needed.

## Removing hidden information

`RemoveHiddenInformation` (from 1.9.0) removes what the pages do not show but the file keeps, like "Remove hidden information" in
Acrobat. Use it before a document is passed on, together with redaction or alone:

```csharp
using var doc = PdfDocument.Open("report.pdf");
doc.RedactText("John Smith");
IReadOnlyList<string> removed = doc.RemoveHiddenInformation();   // e.g. ["XMP metadata", "document information", "embedded files"]
doc.Save("report-public.pdf");                                    // always a complete save
```

| `HiddenInformationOptions` (all true by default) | Removes |
|---|---|
| `RemoveMetadata` | the document information except the title, the dates and the identification of PDF/X; the XMP metadata of the document except the title, the language, the dates and the identification of PDF/A, PDF/UA and PDF/X (and of Factur-X or ZUGFeRD while files stay embedded); the XMP metadata of pages, images, fonts and other objects. Gone are the author, subject and keywords, the applications that made the document, the history of its editing and its document IDs |
| `RemoveAttachments` | embedded files: attachments, associated files, portfolios, file attachment annotations – an electronic invoice too. A PDF/A-4f document becomes PDF/A-4, as 4f requires an embedded file |
| `RemoveActiveContent` | what `RemoveActiveContent()` removes: JavaScript, actions that start programs, open files or submit data, XFA forms, media (see [manipulating documents](manipulating-documents.md#removing-active-content)) |
| `RemoveHiddenContent` | the content of hidden layers – text, images, graphics, forms, also inside forms – and the annotations in them; annotations and form fields marked hidden. Signature fields stay. In a document with layers, forms nested more than sixteen levels deep are removed, as what is hidden in them cannot be read |
| `RemoveCroppedContent` | text, graphics, images and annotations that lie completely outside the crop box. An image partly inside it stays as it is |
| `RemovePrivateData` | private data of applications (`/PieceInfo`), e.g. the editable original that Illustrator keeps |
| `RemoveThumbnails` | thumbnails of the pages (`/Thumb`, and in XMP metadata) |

The pages look as before: what is removed was not shown. PDF/A and PDF/UA documents stay conforming – CI validates
redacted documents without hidden information with veraPDF on every push
([tests/MiPdf.Conformance](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.Conformance)). The result lists the
kinds of information removed.

Not removed: text that is part of the content but cannot be seen – invisible text such as the recognized text of
scans, white text, text covered by other content –, comments, the values of form fields, bookmarks, the title and the
tags. Redact such content with `RedactText` or `Redact`. Save the document completely afterwards, as after
redaction. A page with hidden or cropped content is rewritten within the limits below (with their default values); a
page beyond them throws a `PdfException`: that page, the pages after it and the steps after it (cropped content,
metadata) are not processed. Do not pass such a document on.

## Limits

Redacting a page has the limits of text extraction (see
[Limits for untrusted documents](text-extraction.md#limits-for-untrusted-documents)), set in `RedactionOptions`:
`Timeout` (default 60 seconds per page, the search for the text included) and `MaxGlyphs` (default 1,000,000 glyphs
per page; each copy of a form that redaction makes counts as ten). A page beyond them is given up with a
`PdfException` and is **not redacted**; the pages before it are, and `ApplyRedactions` keeps the marks of the page.
Do not save a document after such an exception as if it were redacted.
