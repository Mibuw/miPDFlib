# Creating documents

## Minimal example

```csharp
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;

using var doc = PdfDocument.Create();
doc.Info.Title = "Hello";
var page = doc.AddPage(PageSize.A4);
using (var canvas = page.GetCanvas())
{
    canvas.DrawText("Hello, PDF!", PdfStandardFont.HelveticaBold, 24, 72, 760);
}
doc.Save("hello.pdf");
```

Coordinates are PDF user space: points (1/72 inch), origin at the **bottom-left** corner of the page.
`PageSize` contains the ISO sizes A0–A6, B4 and B5, the North American sizes Letter, Legal, Tabloid, Ledger and
Executive, `Landscape(...)` (width and height swapped) and `FromMillimeters(...)`.

## Fonts

| Font type | Usage | Characters |
|---|---|---|
| `PdfStandardFont.Helvetica`, `TimesRoman`, `Courier` (+ bold and italic/oblique variants, e.g. `HelveticaBoldOblique`, `TimesItalic`), `Symbol`, `ZapfDingbats` | not embedded, smallest files | WinAnsi (Western European incl. umlauts, €) |
| `PdfTrueTypeFont.FromFile("arial.ttf")` | embedded as subset (Type0/Identity-H) | full Unicode (Latin, Greek, Cyrillic, CJK, ...) |

```csharp
var arial = PdfTrueTypeFont.FromFile(@"C:\Windows\Fonts\arial.ttf");
canvas.DrawText("Zażółć gęślą jaźń · Ελληνικά", arial, 12, 72, 700);
double width = arial.GetTextWidth("measure me", 12);  // points
```

Font objects are independent of documents and can be reused (e.g. as static fields). Each document
embeds only the glyphs it actually uses. `.ttc` collections: `FromFile(path, collectionIndex)`.
CFF-based OpenType fonts (`.otf`) are embedded completely. Fonts whose license forbids embedding are
rejected unless `ignoreLicenseRestrictions: true` is passed.

### Right-to-left text, Arabic and ligatures

Text in TrueType/OpenType fonts is **shaped** with the font's OpenType tables (GSUB, GPOS) when it needs it:
Arabic and other joining scripts get their joining forms and required ligatures (lam-alef), marks such as Arabic
harakat, Hebrew points or combining accents are positioned on their base letters, and right-to-left text (Hebrew,
Arabic) is ordered with the Unicode Bidirectional Algorithm (UAX #9), including numbers and mirrored brackets in
mixed text. Nothing has to be switched on – `ShowText`, `DrawText` and paragraphs do it, and `GetTextWidth` measures
the shaped text:

```csharp
var arial = PdfTrueTypeFont.FromFile(@"C:\Windows\Fonts\arial.ttf");
canvas.DrawText("السلام عليكم", arial, 14, 72, 700);                 // joined, right to left
canvas.DrawText("Preis: 120 ₪ (שקלים) heute", arial, 12, 72, 680);   // mixed directions

var paragraph = new Paragraph("עברית היא שפה שמית…", arial, 12) { Alignment = TextAlignment.Right };
```

Shaped right-to-left text carries its logical text (`/ActualText`), so text extraction, search and screen readers
get it in reading order, also in tagged PDF/UA documents. Standard ligatures of Latin text ("fi", "fl", "ffi") are
optional, because they change the look of existing documents: `font.Ligatures = true`. Kerning uses GPOS or the
`kern` table (see below).

Paragraphs in a right-to-left language should be right-aligned (`Alignment = TextAlignment.Right` or `Justify`);
the direction of each paragraph is taken from its first strong character. The standard 14 fonts are never shaped
(they have no OpenType tables and no Arabic, Hebrew or Indic glyphs).

### Indic scripts

Devanagari (Hindi, Marathi, Nepali, Sanskrit), Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada and
Malayalam are shaped as well – again without any option, with a font that has the script (Nirmala UI on Windows,
the Noto Sans fonts, Lohit, ...):

```csharp
var nirmala = PdfTrueTypeFont.FromFile(@"C:\Windows\Fonts\Nirmala.ttc");    // Nirmala UI, the first font of the collection
canvas.DrawText("नमस्ते दुनिया, क्षत्रिय और कार्यक्रम", nirmala, 14, 72, 700);
layout.Add(new Paragraph("தமிழ் மொழி · മലയാളം ഭാഷ · ਪੰਜਾਬੀ", nirmala, 12));
```

The text is split into syllables; vowel signs that are written before the consonant (ि, ে, െ) and the parts of split
vowels (ো, ொ, ൊ) are moved to their place, Ra + virama becomes the reph above the following consonant, consonant
clusters become conjuncts, half forms or below-base forms as the font defines them, and marks are positioned. ZWJ and
ZWNJ select half forms or a visible virama as usual. Vowel signs without a consonant, and vowel sequences that would
look like another vowel, are shown on a dotted circle (◌), like in other software. Fonts with the current OpenType
script tags (`dev2`, `bng2`, ...) and older fonts (`deva`, `beng`, ...) are supported. The result was compared with
HarfBuzz, the shaper of most browsers and Linux desktops: glyphs and positions were identical for about 89,000
generated syllables in Nirmala UI and the Noto Sans fonts of all nine scripts.

The text keeps its logical order for extraction, search and screen readers (`/ActualText`), also in tagged PDF/UA
documents. Not supported yet: Sinhala and the scripts of the Universal Shaping Engine (Khmer, Myanmar, Tibetan,
Javanese, Balinese, ...); text in these scripts is written without reordering.

## Canvas (`page.GetCanvas()`)

The canvas collects drawing operations and appends them to the page when disposed.
`page.GetCanvas(background: true)` draws *below* the existing content.

| Area | Methods |
|---|---|
| State | `SaveState`, `RestoreState`, `Translate`, `Scale`, `Rotate(deg, cx, cy)`, `Transform` |
| Style | `SetFillColor`, `SetStrokeColor` (`PdfColor.Rgb/Cmyk/Gray/FromHex`), `SetLineWidth`, `SetDashPattern`, `SetLineCap`, `SetLineJoin`, `SetOpacity` |
| Paths | `MoveTo`, `LineTo`, `CurveTo`, `Rectangle`, `RoundedRectangle`, `Ellipse`, `Circle`, `ClosePath`, `Stroke`, `Fill`, `FillAndStroke`, `Clip` |
| Shortcuts | `DrawLine`, `DrawRectangle`, `DrawText` (left/center/right), `DrawImage`, `DrawXObject` |
| Text (low level) | `BeginText`, `SetFont`, `SetTextPosition`, `ShowText`, `SetCharacterSpacing`, `SetTextRenderingMode`, `EndText` |
| Raw | `WriteRaw("...")` writes content stream operators directly |

## Images

```csharp
var logo = PdfImage.FromFile("logo.png");         // JPEG, PNG (incl. transparency), BMP or GIF
canvas.DrawImage(logo, 72, 700, 120, 40);         // exact rectangle
canvas.DrawImage(logo, new PdfRectangle(72, 600, 300, 700)); // fit into box, keep aspect ratio
```

JPEGs are embedded unchanged. PNGs are decoded; alpha channels become soft masks.
An image used on many pages is embedded only once.

## Reusable content (form XObjects)

```csharp
var stamp = new PdfFormXObject(doc, new PdfRectangle(0, 0, 200, 50));
using (var c = stamp.GetCanvas()) c.DrawRectangle(0, 0, 200, 50, PdfColor.Red);
foreach (var p in doc.Pages)
    using (var c = p.GetCanvas()) c.DrawXObject(stamp, 300, 50);
```

## Flow layout (`MiPdf.Layout`)

`LayoutDocument` places paragraphs, tables and images from top to bottom and creates pages as needed.

```csharp
using var pdf = PdfDocument.Create();
using (var layout = new LayoutDocument(pdf, PageSize.A4, new Thickness(50)))
{
    layout.Footer = ctx => ctx.Canvas.DrawText($"Page {ctx.PageNumber} of {ctx.TotalPages}",
        PdfStandardFont.Helvetica, 8, ctx.ContentArea.Right, 30, alignment: TextAlignment.Right);

    layout.Add(new Paragraph("Invoice", PdfStandardFont.HelveticaBold, 20) { SpacingAfter = 10 }.AsHeading(1));

    var text = new Paragraph { Alignment = TextAlignment.Justify };
    text.Add("Normal text, ");
    text.Add(new TextRun("bold and underlined", PdfStandardFont.HelveticaBold) { Underline = true });
    text.Add(", a ").AddLink("link", "https://example.com");   // blue, underlined, clickable
    text.Add(" and a\nhard line break.");
    layout.Add(text);

    var table = new Table(1, 4, 1) { AlternateRowBackground = PdfColor.Gray(0.95) };
    table.AddHeaderCell("Pos"); table.AddHeaderCell("Description"); table.AddHeaderCell("Amount");
    table.AddCell("1"); table.AddCell("Consulting"); table.AddCell(new Cell("100.00") { TextAlignment = TextAlignment.Right });
    table.AddCell(new Cell("Total", colSpan: 2)); table.AddCell("100.00");
    layout.Add(table);

    layout.Add(new ImageElement(PdfImage.FromFile("logo.png"), width: 150));
    layout.Add(new PageBreak());
}
pdf.Save("invoice.pdf");
```

| Element | Features |
|---|---|
| `Paragraph` | runs with individual font/size/color/underline/strikethrough, alignment incl. justify, line spacing, indents, spacing before/after; kerning (TrueType/OpenType, default on), soft hyphens and hyphenation; splits across pages line by line |
| `Table` | relative column widths, header rows repeated on each page, column and **row spans**, rows taller than a page are split across pages (`SplitRowsAcrossPages`), padding, borders, backgrounds, zebra rows, vertical alignment, nested elements in cells |
| `ListElement` | bullet, dash, decimal, a., A., i., I. or custom labels (such as "a)"), nested lists, any content per item, continues across pages |
| `BarcodeElement` | QR, Data Matrix, Code 128, EAN, ... (see [barcodes](barcodes.md)) |
| `ImageElement` | natural size (96 dpi), fixed width/height, alignment; scaled down if larger than the page |
| `HorizontalLine`, `Spacer`, `PageBreak` | |

`TextLayout.BreakLines(text, font, size, width)` and `TextLayout.MeasureHeight(...)` are available for
custom layouts. Headers/footers are rendered when the layout is closed, so `TotalPages` is known.
Headings (`AsHeading(level)`) get bookmarks nested by level; set `layout.HeadingBookmarks = false` to turn this off.

### Lists

```csharp
var list = new ListElement(ListStyle.Decimal) { Font = font, FontSize = 11 };
list.AddItem("First item");
list.AddItem("Second item").Add(new ListElement(ListStyle.LowerAlpha) { Font = font }.AddItems("a", "b"));
list.AddItem(new Paragraph("Paragraph"), new ImageElement(image, 100));   // any content
layout.Add(list);
```

Styles: `Bullet`, `Dash`, `Decimal` (1.), `LowerAlpha` (a.), `UpperAlpha` (A.), `LowerRoman` (i.), `UpperRoman` (I.) and
`None`. Other labels come from `LabelFormatter`, e.g. `n => $"{(char)('a' + n - 1)})"` for "a)".

### Row spans and long rows

```csharp
table.AddCell(new Cell("Group A", rowSpan: 3) { VerticalAlignment = VerticalAlignment.Middle });
table.AddCell(new Cell("spanning two columns", colSpan: 2));
```

Rows connected by row spans stay on one page. A row that does not fit on the current page moves to the next page;
a row taller than a whole page is split (content continues in the same cells, the header row is repeated).

### Kerning and hyphenation

- Kerning (GPOS or `kern` table) is applied for TrueType/OpenType fonts (`Paragraph.Kerning`, default true;
  `canvas.DrawText(..., kerning: true)`, `font.GetTextWidth(text, size, kerning: true)`). The standard 14 fonts have
  no kerning data.
- Soft hyphens (U+00AD) in the text are used as break points; hard hyphens are break points as well.
- Automatic hyphenation with TeX patterns (Liang's algorithm). The pattern files are not bundled – get them from the
  hyph-utf8 project (e.g. `hyph-de-1996.tex`, MIT licensed):

```csharp
TextLayout.DefaultHyphenator = PatternHyphenator.FromTex(File.ReadAllText("hyph-de-1996.tex"));
// or per paragraph: paragraph.Hyphenator = ...
```

### Image formats

`PdfImage.FromBytes` accepts JPEG (embedded unchanged), PNG (all color types, transparency), BMP (1/4/8/16/24/32 bit,
RLE, bit fields with alpha) and GIF (first frame, transparency, interlacing).

## PDF/A (long-term archiving)

```csharp
var doc = PdfDocument.Create();
doc.Info.Title = "Annual report 2026";
doc.Conformance = PdfAConformance.PdfA2B;   // or PdfA1A/1B, PdfA2A/2U, PdfA3A/3B/3U, PdfA4, PdfA4E, PdfA4F
// ... content with embedded fonts (PdfTrueTypeFont); the standard 14 fonts are not embedded
var issues = doc.CheckPdfA(PdfAConformance.PdfA2B);   // basic checks; use veraPDF for a full validation
doc.Save("report.pdf");
```

Saving writes the XMP metadata with the PDF/A identification and an sRGB output intent, and sets the PDF version the
part requires:

| Level | Based on | Notes |
|---|---|---|
| `PdfA1B`, `PdfA1A` | PDF 1.4 | no transparency, no object streams |
| `PdfA2B`, `PdfA2U`, `PdfA2A` | PDF 1.7 | `U`: all text mappable to Unicode (always the case with `PdfTrueTypeFont`) |
| `PdfA3B`, `PdfA3U`, `PdfA3A` | PDF 1.7 | like PDF/A-2, arbitrary attachments allowed (ZUGFeRD / Factur-X) |
| `PdfA4` | PDF 2.0 | attachments must be PDF/A files |
| `PdfA4F` | PDF 2.0 | arbitrary attachments, at least one required |
| `PdfA4E` | PDF 2.0 | engineering: arbitrary attachments, 3D and RichMedia annotations allowed |

Level A (`PdfA1A`, `PdfA2A`, `PdfA3A`) adds a complete logical structure to level U: setting it enables tagging, so
the layout engine tags headings, paragraphs, tables, lists and images, page headers and footers become artifacts, and
saving adds the annotations to the structure tree (see [accessibility](accessibility.md) for tagging your own drawing).
`CheckPdfA` also reports content that is neither tagged nor an artifact – stricter than veraPDF, which does not check
this for level A. Set `doc.Language` and alternate text for images as well: level A does not require them, PDF/UA
does.

CI validates a document of every level with veraPDF on every push – with text, a link, a list, a table, an image,
form fields and attachments, also signed, and redacted without hidden information ([`tests/MiPdf.Conformance`](https://github.com/Mibuw/miPDFlib/tree/main/tests/MiPdf.Conformance)).

PDF/A-4 does not allow the document information dictionary: miPDFlib writes title, author and dates only into the
XMP metadata, and `doc.Info` of an opened PDF/A-4 (or other PDF 2.0) document reads them from there. Changes to
`doc.Info` of an opened PDF/A document are written into its XMP metadata on saving, so the document stays conforming
without setting `Conformance` again. PDF/A-4 can be combined with PDF/UA-2 (see [accessibility](accessibility.md)),
PDF/A-1 to -3 with PDF/UA-1.

To archive a document for print, give it the printing condition instead of the built-in sRGB output intent:
`doc.OutputIntent = new PdfOutputIntent(iccProfile, "FOGRA39")` (see PDF/X below). RGB colors are then mapped to sRGB
with a `DefaultRGB` color space, as PDF/A requires for a CMYK output intent.

## PDF/X (print data exchange)

```csharp
using MiPdf.PdfX;                          // PdfXConformance; PdfOutputIntent is in MiPdf.Graphics

var doc = PdfDocument.Create();
doc.Info.Title = "Flyer";                  // required by PDF/X
doc.XConformance = PdfXConformance.PdfX4;  // or PdfX1A, PdfX3
doc.OutputIntent = new PdfOutputIntent(File.ReadAllBytes("ISOcoated_v2_eci.icc"), "FOGRA39")
{
    OutputCondition = "Coated FOGRA39 (ISO 12647-2:2004)",
    RegistryName = "http://www.color.org",
};
// doc.Info.Trapped = true;                // if the document has been trapped; false otherwise
// ... content with embedded fonts
var issues = doc.CheckPdfX(PdfXConformance.PdfX4);   // basic checks; use a preflight tool for a full check
doc.Save("flyer.pdf");
```

PDF/X needs the printing condition the document is prepared for – an ICC output profile (device class `prtr`) and its
identifier, usually a name of the [ICC registry](https://www.color.org/registry/) such as `FOGRA39`, `FOGRA51` or
`CGATS TR 006`. miPDFlib ships no printing profiles: use the one of your print shop or of the printing condition (e.g.
the profiles of the ICC or the ECI). For PDF/X-1a, a registered CMYK condition can also be named without its profile:
`PdfOutputIntent.Registered("FOGRA39")`.

| Level | Based on | Notes |
|---|---|---|
| `PdfX1A` | PDF 1.4 | PDF/X-1a:2003: CMYK and spot colors only, CMYK printing condition, no transparency |
| `PdfX3` | PDF 1.4 | PDF/X-3:2003: also color-managed colors (ICC-based, RGB through `DefaultRGB`), gray, RGB or CMYK printing condition, no transparency |
| `PdfX4` | PDF 1.6 | PDF/X-4: color-managed colors, transparency, layers; the profile is required |

Saving writes the identification (`GTS_PDFXVersion`; for PDF/X-4 also in the XMP metadata), the trapping state
(`doc.Info.Trapped`, `False` unless set), the output intent and XMP metadata with a document ID, and sets the
`TrimBox` of pages that have neither `TrimBox` nor `ArtBox` to the visible area (set `page.TrimBox` and
`page.BleedBox` yourself for documents with bleed). Device colors that do not match the printing condition are
mapped where the part allows it: RGB to sRGB with `DefaultRGB` for a gray or CMYK condition (PDF/X-3 and PDF/X-4),
gray to a gray profile with the sRGB tone curve for an RGB condition. Everything else is reported by `CheckPdfX`,
not converted: RGB colors and images in PDF/X-1a, CMYK colors for an RGB condition, transparency in PDF/X-1a and
PDF/X-3, fonts that are not embedded, and annotations on the page – links, form fields and comments are not allowed
inside the `BleedBox` (print marks only outside the `TrimBox`).

PDF/X can be combined with PDF/A-1 to -3 (e.g. `PdfX4` with `PdfA2B`, `PdfX1A` with `PdfA1B`) and with PDF/UA-1; both
output intents then share the profile, as PDF/A requires. PDF/X-1a and PDF/X-3 do not allow object streams. veraPDF
validates the PDF/A part of such a document; check the PDF/X part with a preflight tool such as the one of Adobe
Acrobat.
