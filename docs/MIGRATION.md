# Migration guide: iText 7/8 and Syncfusion PDF → miPDFlib

This guide maps the most frequently used APIs. Namespaces: `MiPdf`, `MiPdf.Fonts`, `MiPdf.Graphics`,
`MiPdf.Images`, `MiPdf.Layout`, `MiPdf.Forms`, `MiPdf.Text`, `MiPdf.Security`, `MiPdf.Signatures`,
`MiPdf.Redaction`, `MiPdf.Barcodes`, `MiPdf.PdfA`, `MiPdf.PdfX`, `MiPdf.IO` (save options), `MiPdf.Objects` (low
level), and `MiPdf.Rendering` in the package miPDFlib.Rendering.

## General differences

| Topic | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Coordinates | bottom-left origin, points | **top-left** origin, points | bottom-left origin, points (PDF native) |
| Reading vs. writing | `PdfReader` + `PdfWriter` | `PdfDocument` vs. `PdfLoadedDocument` | one class: `PdfDocument.Create()` / `PdfDocument.Open()` |
| Saving | on `Close()` | `Save(stream)` + `Close(true)` | `Save(path/stream)` or `ToArray()`; any number of times |
| Font size | part of `SetFont(font, size)` | part of the font object | passed per call (`DrawText(text, font, size, ...)`), font objects are size-independent |
| Append mode | `StampingProperties.UseAppendMode()` | `PdfLoadedDocument.FileStructure.IncrementalUpdate` | `new PdfSaveOptions { Incremental = true }` |

Converting Syncfusion's top-left coordinates: `yPdf = page.Height - ySyncfusion - height` (for rectangles) or
`yPdf = page.Height - ySyncfusion - font.GetAscent(size)` (text baseline from the top of the text box).

## Documents and pages

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| New document | `new PdfDocument(new PdfWriter(path))` | `new PdfDocument()` | `PdfDocument.Create()` |
| Open | `new PdfDocument(new PdfReader(path))` | `new PdfLoadedDocument(path)` | `PdfDocument.Open(path)` |
| Open with password | `new ReaderProperties().SetPassword(pw)` | `new PdfLoadedDocument(path, pw)` | `PdfDocument.Open(path, pw)` |
| Add page | `pdf.AddNewPage(PageSize.A4)` | `doc.Pages.Add()` | `doc.AddPage(PageSize.A4)` |
| Page count | `pdf.GetNumberOfPages()` | `doc.Pages.Count` | `doc.PageCount` |
| Get page | `pdf.GetPage(n)` (1-based) | `doc.Pages[i]` (0-based) | `doc.GetPage(n)` (1-based) / `doc.Pages[i]` |
| Remove/move pages | `pdf.RemovePage(n)`, `MovePage` | `doc.Pages.RemoveAt(i)` | `doc.RemovePage(i)`, `doc.MovePage(from, to)` |
| Rotate | `page.SetRotation(90)` | `page.Rotation = PdfPageRotateAngle.RotateAngle90` | `page.Rotation = 90` |
| Metadata | `pdf.GetDocumentInfo().SetTitle(..)` | `doc.DocumentInformation.Title` | `doc.Info.Title` |
| Compression | `WriterProperties.SetFullCompressionMode(true)` | `doc.Compression = PdfCompressionLevel.Best` | `new PdfSaveOptions { UseObjectStreams = true }` |

Documents are read within limits against malicious files (`PdfLimits`, process-wide or per request): an object of
more than 1,000,000 elements reads as null with a warning, and the objects of a document may have at most 1,000,000
elements plus one per byte of the file together – ordinary documents have far less than one per byte
(`MaxObjectElements`, `MaxDocumentElements`; see [SECURITY.md](https://github.com/Mibuw/miPDFlib/blob/main/SECURITY.md)).

## Drawing

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Canvas | `new PdfCanvas(page)` | `page.Graphics` | `using var c = page.GetCanvas();` (`background: true` = under content) |
| Text | `canvas.BeginText().SetFontAndSize(f, 12).MoveText(x, y).ShowText(s).EndText()` | `g.DrawString(s, font, brush, point)` | `c.DrawText(s, font, 12, x, y, color, alignment)` |
| Standard font | `PdfFontFactory.CreateFont(StandardFonts.HELVETICA)` | `new PdfStandardFont(PdfFontFamily.Helvetica, 12)` | `PdfStandardFont.Helvetica` |
| TrueType (Unicode) | `PdfFontFactory.CreateFont(path, PdfEncodings.IDENTITY_H)` | `new PdfTrueTypeFont(stream, 12)` | `PdfTrueTypeFont.FromFile(path)` |
| Measure text | `font.GetWidth(s, size)` | `font.MeasureString(s)` | `font.GetTextWidth(s, size)` |
| Colors | `ColorConstants.RED`, `new DeviceRgb(...)` | `PdfBrushes.Red`, `new PdfColor(...)` | `PdfColor.Red`, `PdfColor.Rgb(...)`, `PdfColor.FromHex("#..")` |
| Lines/rects | `canvas.Rectangle(..).Stroke()` | `g.DrawRectangle(pen, brush, rect)` | `c.DrawRectangle(x, y, w, h, stroke, fill)` or `c.Rectangle(..).Stroke()` |
| Transparency | `PdfExtGState.SetFillOpacity` | `g.SetTransparency(0.5f)` | `c.SetOpacity(0.5)` |
| Images | `ImageDataFactory.Create(path)` + `canvas.AddImageAt` | `new PdfBitmap(stream)` + `g.DrawImage` | `PdfImage.FromFile(path)` + `c.DrawImage(img, x, y, w, h)` |
| Templates | `PdfFormXObject` | `PdfTemplate` | `PdfFormXObject` + `c.DrawXObject` |
| Page as template | `page.CopyAsFormXObject(pdf)` | `loadedPage.CreateTemplate()` | `doc.ImportPageAsTemplate(page)` |

## Layout

| Task | iText (`Document`) | Syncfusion | miPDFlib (`LayoutDocument`) |
|---|---|---|---|
| Flow document | `new Document(pdf, PageSize.A4)` | `PdfLayoutFormat` / `PdfTextElement.Draw` | `new LayoutDocument(pdf, PageSize.A4, new Thickness(50))` |
| Paragraph | `new Paragraph("..").SetFont(f).SetFontSize(10)` | `new PdfTextElement(text, font)` | `new Paragraph("..", font, 10)` |
| Styled runs | `new Text("..").SetBold()` | `PdfHTMLTextElement` | `paragraph.Add(new TextRun("..", bold) { Underline = true })` |
| Alignment | `SetTextAlignment(TextAlignment.JUSTIFIED)` | `PdfStringFormat.Alignment` | `Alignment = TextAlignment.Justify` |
| Table | `new Table(UnitValue.CreatePercentArray(..))` | `PdfGrid` | `new Table(1, 3, 1)` |
| Header rows | `table.AddHeaderCell(..)` | `grid.Headers.Add(1)` | `table.AddHeaderCell(..)` (repeated per page) |
| Cell span | `new Cell(1, 2)` | `cell.ColumnSpan = 2` | `new Cell("..", colSpan: 2)` |
| Image | `new Image(ImageDataFactory.Create(..))` | `PdfBitmap.Draw` | `new ImageElement(PdfImage.FromFile(..), width: 200)` |
| Page break | `new AreaBreak()` | `PdfLayoutResult` / new page | `new PageBreak()` |
| Header/footer | event handler `PdfDocumentEvent.END_PAGE` | `PdfPageTemplateElement` | `layout.Header`/`layout.Footer` callbacks (with `TotalPages`) |

## Merge, split, bookmarks, links

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Merge | `new PdfMerger(pdf).Merge(src, 1, n)` | `PdfDocumentBase.Merge(doc, sources)` | `PdfDocument.Merge(paths)` or `target.ImportPages(src)` |
| Import pages | `src.CopyPagesTo(1, 3, dest)` | `doc.ImportPageRange(src, 0, 2)` | `dest.ImportPages(src, new[] { 1, 2, 3 })` |
| Split | `PdfSplitter` | `doc.Split(pattern)` | `doc.Split(pagesPerDocument)` / `doc.ExtractPages(..)` |
| Bookmarks | `pdf.GetOutlines(false).AddOutline(..)` | `doc.Bookmarks.Add(..)` | `doc.Outlines.AddChild(title, page)` |
| Links | `new PdfLinkAnnotation(rect).SetAction(PdfAction.CreateURI(..))` | `PdfUriAnnotation` | `page.AddLink(rect, "https://..")` |
| Watermark | canvas + `PdfExtGState` | `g.SetTransparency` + `DrawString` | `page.AddTextWatermark("DRAFT")` |

## Forms

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Get form | `PdfAcroForm.GetAcroForm(pdf, true)` | `loadedDoc.Form` | `doc.GetForm()` / `doc.GetOrCreateForm()` |
| Set value | `form.GetField("x").SetValue("v")` | `(form.Fields["x"] as PdfLoadedTextBoxField).Text = "v"` | `form.SetValue("x", "v")` |
| Check box | `field.SetValue("Yes")` | `checkBox.Checked = true` | `form.GetField<PdfCheckBox>("x").IsChecked = true` |
| All fields | `form.GetAllFormFields()` | `form.Fields` | `form.Fields` / `form.GetValues()` |
| Flatten | `form.FlattenFields()` | `form.Flatten = true` | `form.Flatten()` |
| Create field | `new TextFormFieldBuilder(pdf, "x").SetWidgetRectangle(..).CreateText()` | `new PdfTextBoxField(page, "x")` | `form.AddTextField(page, "x", rect)` |
| Unicode font | `field.SetFont(font)` | `field.Font = new PdfTrueTypeFont(..)` | `form.AppearanceFont = PdfTrueTypeFont.FromFile(..)` |

## Text extraction

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Page text | `PdfTextExtractor.GetTextFromPage(page)` | `loadedPage.ExtractText()` | `page.ExtractText()` |
| With positions | `LocationTextExtractionStrategy` / `IEventListener` | `ExtractText(out TextLineCollection)` | `PdfTextExtractor.ExtractLines(page)` / `ExtractWords(page)` |
| Search | `RegexBasedLocationExtractionStrategy` | `loadedDoc.FindText(..)` | `page.FindText("..")` |

Every page has a time limit and a glyph limit while its text is read (`TextExtractionOptions.Timeout` and
`MaxGlyphs`, defaults 60 seconds and 1,000,000 glyphs): a page beyond them throws a `PdfException` – see
[Limits for untrusted documents](guide/text-extraction.md#limits-for-untrusted-documents). The same holds for the
paths and images of a page (`PathExtractionOptions.Timeout` and `MaxSegments`, 60 seconds and 5,000,000 path
segments; `ImageExtractionOptions.Timeout` and `MaxImages`, 60 seconds and 100,000 images).

## Redaction

| Task | iText (pdfSweep add-on) | Syncfusion | miPDFlib |
|---|---|---|---|
| Redact areas | `PdfCleaner.CleanUp(pdf, locations)` with `PdfCleanUpLocation` | `loadedPage.AddRedaction(new PdfRedaction(bounds))` + `loadedDoc.Redact()` | `page.Redact(areas, options)` |
| Redact text and patterns | `PdfCleaner.AutoSweepCleanUp(pdf, new RegexBasedCleanupStrategy(..))` | `loadedDoc.FindText(..)` + a redaction per hit | `doc.RedactText("..")` / `doc.RedactText(regex)` – also removes comments and form fields that contain the text and clears it from the tags; from 1.9.0 also replaces it in bookmarks, metadata, page labels and layer names and removes attachments, XFA data and signatures that contain it; see [Redaction](guide/redaction.md) |

## Rendering

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Page to image | – | `PdfToImageConverter` (package Syncfusion.PdfToImageConverter.Net) | `PdfRenderer.RenderToPng(page, options)` (package miPDFlib.Rendering, managed code only; a time and a memory limit per page, `Timeout` and `MemoryLimit`) – see [Rendering](guide/rendering.md) |

## Security

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Encrypt | `WriterProperties.SetStandardEncryption(user, owner, perms, ENCRYPTION_AES_256)` | `doc.Security.UserPassword = ..; Algorithm = PdfEncryptionAlgorithm.AES` | `doc.Encrypt(new PdfEncryptionOptions { UserPassword, OwnerPassword, Permissions })` |
| Permissions | `EncryptionConstants.ALLOW_PRINTING` | `PdfPermissionsFlags.Print` | `PdfPermissions.Print` |
| Remove | open with owner password, write without encryption | `doc.Security.UserPassword = ""` … | `doc.RemoveEncryption()` |

## Digital signatures

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Sign | `PdfSigner.SignDetached(digest, pks, chain, crl, ocsp, tsa, size, CryptoStandard.CADES)` | `new PdfSignature(doc, page, cert, "Sig")` | `PdfSigner.Sign(pdf, signer, options)` |
| Key from PFX | `Pkcs12Store` (BouncyCastle) | `new PdfCertificate(path, pw)` | `CertificateSigner.FromPfx(path, pw)` or `X509Certificate2` |
| HSM / external | `IExternalSignature` | `signature.ComputeHash += ..` / `IPdfExternalSigner` | `IExternalSigner.SignHash(hash, alg)` (ML-DSA keys: `SignData(data)`) |
| Deferred signing | `IExternalSignatureContainer` + `SignDeferred` | `PdfSignature.ReplaceEmptySignature` | `PrepareExternalSignature` + `CompleteExternalSignature` |
| CAdES/PAdES | `CryptoStandard.CADES` | `CryptographicStandard.CADES` | `Format = PdfSignatureFormat.PAdES` (default) |
| Time-stamp | `new TSAClientBouncyCastle(url)` | `signature.TimeStampServer = new TimeStampServer(uri)` | `TimestampClient = new HttpTimestampClient(url)`; from 1.9.0 a content time-stamp of the document before signing with `ContentTimestampClient` |
| Visible signature | `signer.GetSignatureAppearance().SetPageRect(..)` | `signature.Bounds`, `Appearance.Normal.Graphics` | `Rectangle = new PdfRectangle(..)`, `Appearance = new PdfSignatureAppearance { .. }` |
| Certify | `signer.SetCertificationLevel(..)` | `signature.Certificated = true` | `Certification = CertificationLevel.FormFilling` |
| Lock fields (FieldMDP) | `signer.SetFieldLockDict(new PdfSigFieldLock()..)` | – | `FieldLock = PdfFieldLock.Include("name", "date")` |
| Doc time-stamp | `signer.Timestamp(tsa, name)` | `PdfSignature.AddTimeStamp` | `PdfSigner.AddDocumentTimestamp(pdf, tsa)` |
| Verify | `SignatureUtil` + `PdfPKCS7.VerifySignatureIntegrityAndAuthenticity()` | `loadedDoc.Form.Fields[..] as PdfLoadedSignatureField` + `ValidateSignature()` | `PdfSignatureValidator.Validate(pdf, new SignatureValidationOptions { CheckCertificateChain = true, RevocationMode = X509RevocationMode.Online })`: from 1.9.0 an overall verdict (`Verdict`: passed, failed or indeterminate, with `VerdictReason`) from integrity, trust of the certificate at a time proven by a trusted time-stamp, revocation, changes after signing, weak algorithms (`HasWeakAlgorithm`) – see [Verifying signatures](guide/signatures.md#verifying-signatures) |

## PDF/A

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Create PDF/A | `new PdfADocument(writer, PdfAConformanceLevel.PDF_A_2B, outputIntent)` | `new PdfDocument(PdfConformanceLevel.Pdf_A2B)` | `doc.Conformance = PdfAConformance.PdfA2B` (embedded fonts required) |
| Check | built-in checker (throws) | – | `doc.CheckPdfA(level)` (basic) + veraPDF for full validation |
| Level A (tagged) | `PdfAConformanceLevel.PDF_A_2A` + `pdfDoc.SetTagged()` | `PdfConformanceLevel.Pdf_A2A` | `doc.Conformance = PdfAConformance.PdfA2A` (enables tagging) |
| PDF/X | – (iText 5: `writer.setPDFXConformance(..)`, PDF/X-1a:2001 and X-3:2002) | `new PdfDocument(PdfConformanceLevel.Pdf_X1A2001)` | `doc.XConformance = PdfXConformance.PdfX4` + `doc.OutputIntent = new PdfOutputIntent(profile, "FOGRA39")`, check with `doc.CheckPdfX(..)` |

## Barcodes and long-term validation

| Task | iText | Syncfusion | miPDFlib |
|---|---|---|---|
| Barcodes / QR codes | `BarcodeQRCode`, `Barcode128`, `BarcodeEAN`, `BarcodeDataMatrix` | `PdfQRBarcode`, `PdfCode128Barcode`, `PdfEan13Barcode`, `PdfDataMatrixBarcode` | `QrCode`, `Code128`, `Ean`, `DataMatrix`, `Pdf417`, `Code39`, `Interleaved2Of5`, `EpcQrCode` + `canvas.DrawBarcode(...)` / `BarcodeElement` – see [guide/barcodes.md](guide/barcodes.md) |
| PAdES B-LT/B-LTA (DSS) | `LtvVerification` / `PdfPadesSigner` | `EnableLtv` | `PdfLtv.AddValidationData` / `PdfLtv.MakeLta` |

## Not (yet) covered by miPDFlib

| Feature | Alternative |
|---|---|
| HTML → PDF (iText pdfHTML, Syncfusion HtmlConverter) | headless browser (e.g. Playwright/Chromium `page.PdfAsync`) |
| Office → PDF | LibreOffice headless, OpenXML-based converters |
| OCR | Tesseract |
| Dynamic XFA forms (layout and rendering) | not planned; the XFA data can be read and replaced (`form.Xfa`) |
