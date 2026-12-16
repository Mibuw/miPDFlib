// miPDFlib samples. Usage: dotnet run --project samples/MiPdf.Samples [output directory]
// Every sample writes a PDF into the output directory (default: ./samples-output).
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using MiPdf;
using MiPdf.Barcodes;
using MiPdf.Fonts;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.Invoicing;
using MiPdf.IO;
using MiPdf.Layout;
using MiPdf.PdfX;
using MiPdf.Redaction;
using MiPdf.Security;
using MiPdf.Signatures;
using MiPdf.Text;

string output = args.Length > 0 ? args[0] : "samples-output";
Directory.CreateDirectory(output);
string Out(string name) => Path.Combine(output, name);

Invoice(Out("01-invoice.pdf"));
MergeAndStamp(Out("01-invoice.pdf"), Out("02-merged-stamped.pdf"));
FormFillAndFlatten(Out("03-form.pdf"), Out("03-form-flattened.pdf"));
ExtractText(Out("01-invoice.pdf"));
Encrypt(Out("01-invoice.pdf"), Out("05-encrypted.pdf"));
EncryptAttachmentsOnly(Out("01-invoice.pdf"), Out("05-attachments-encrypted.pdf"));
Sign(Out("01-invoice.pdf"), Out("06-signed.pdf"));
Accessible(Out("07-accessible.pdf"));
ZugferdInvoice(Out("08-zugferd-invoice.pdf"));
Redact(Out("01-invoice.pdf"), Out("09-redacted.pdf"));
SplitAndExtract(Out("02-merged-stamped.pdf"), output);
PrintReady(Out("11-print-ready.pdf"));
Console.WriteLine($"Samples written to {Path.GetFullPath(output)}");

// 1. Generate a multi-page invoice with the flow layout
static void Invoice(string path)
{
    using var pdf = PdfDocument.Create();
    pdf.Info.Title = "Invoice 2026-0042";
    pdf.Info.Author = "miPDFlib Samples";
    var font = PdfStandardFont.Helvetica;
    var bold = PdfStandardFont.HelveticaBold;
    using (var layout = new LayoutDocument(pdf, PageSize.A4, new Thickness(50, 60, 50, 60)))
    {
        layout.Footer = ctx => ctx.Canvas.DrawText($"Page {ctx.PageNumber} of {ctx.TotalPages}", font, 8,
            ctx.ContentArea.Right, 35, alignment: TextAlignment.Right);
        layout.Add(new Paragraph("Invoice No. 2026-0042", bold, 20) { SpacingAfter = 12, Color = PdfColor.FromHex("#1F4E79") });
        layout.Add(new Paragraph("Thank you for your order. We invoice the following services:") { SpacingAfter = 8 });
        var table = new Table(0.6, 4, 1, 1.4) { AlternateRowBackground = PdfColor.Gray(0.96), SpacingAfter = 10 };
        foreach (var h in new[] { "Item", "Description", "Quantity", "Amount" }) table.AddHeaderCell(h);
        decimal sum = 0;
        for (int i = 1; i <= 40; i++)
        {
            decimal amount = i * 12.5m;
            sum += amount;
            table.AddCell(i.ToString());
            table.AddCell($"Service {i}");
            table.AddCell(new Cell("1") { TextAlignment = TextAlignment.Right });
            table.AddCell(new Cell($"{amount:N2} €") { TextAlignment = TextAlignment.Right });
        }
        table.AddCell(new Cell("Total", colSpan: 3) { Font = bold, TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell($"{sum:N2} €") { Font = bold, TextAlignment = TextAlignment.Right });
        layout.Add(table);
        layout.Add(new Paragraph("Payable within 14 days without deduction.") { Alignment = TextAlignment.Justify, SpacingAfter = 4 });
        layout.Add(new Paragraph("Bank account: miPDFlib Samples Ltd., IBAN AT61 1904 3002 3457 3201") { SpacingAfter = 8 });
        // payment QR code ("Zahlen mit Code" / GiroCode)
        layout.Add(new BarcodeElement(EpcQrCode.Create(new EpcPayment
        {
            Name = "miPDFlib Samples Ltd.",
            Iban = "AT61 1904 3002 3457 3201",
            Amount = sum,
            Text = "Invoice 2026-0042",
        }), 80) { AlternateText = "QR code for the bank transfer" });
    }
    pdf.Save(path, new PdfSaveOptions { UseObjectStreams = true });
}

// 2. Merge documents, add a watermark and bookmarks. Merged pages keep their actions: remove JavaScript and actions
//    that start programs or submit data before passing on documents from untrusted sources.
static void MergeAndStamp(string source, string path)
{
    using var merged = PdfDocument.Merge(source, source);
    var removed = merged.RemoveActiveContent();
    merged.Outlines.AddChild("Original", merged.GetPage(1));
    merged.Outlines.AddChild("Kopie", merged.GetPage(merged.PageCount / 2 + 1));
    for (int i = merged.PageCount / 2 + 1; i <= merged.PageCount; i++)
        merged.GetPage(i).AddTextWatermark("KOPIE", opacity: 0.2);
    merged.Save(path);
    Console.WriteLine($"Merge: {merged.PageCount} pages, active content removed: {(removed.Count == 0 ? "none" : string.Join(", ", removed))}");
}

// 3. Create a form, fill it and flatten a copy
static void FormFillAndFlatten(string path, string flattenedPath)
{
    using (var doc = PdfDocument.Create())
    {
        var page = doc.AddPage();
        var form = doc.GetOrCreateForm();
        using (var c = page.GetCanvas())
        {
            c.DrawText("Name:", PdfStandardFont.Helvetica, 11, 50, 755);
            c.DrawText("Agreed:", PdfStandardFont.Helvetica, 11, 50, 715);
            c.DrawText("Country:", PdfStandardFont.Helvetica, 11, 50, 675);
        }
        form.AddTextField(page, "name", new PdfRectangle(150, 750, 400, 770));
        form.AddCheckBox(page, "agree", new PdfRectangle(150, 710, 164, 724));
        form.AddComboBox(page, "country", new PdfRectangle(150, 670, 300, 688), new[] { "Austria", "Germany", "Switzerland" });
        doc.Save(path);
    }
    using var filled = PdfDocument.Open(path);
    var f = filled.GetForm()!;
    f.SetValue("name", "Jane Doe");
    f.GetField<PdfCheckBox>("agree")!.IsChecked = true;
    f.SetValue("country", "Austria");
    f.Flatten();
    filled.Save(flattenedPath);
}

// 4. Extract text with positions; for a language model, only the text a reader of the page sees, with a shorter time
//    limit per page than the default 60 seconds where someone waits for the result
static void ExtractText(string path)
{
    using var doc = PdfDocument.Open(path);
    var first = doc.GetPage(1).ExtractText().Split('\n').First();
    var hit = doc.GetPage(1).FindText("Total").FirstOrDefault();
    var options = new TextExtractionOptions { VisibleTextOnly = true, Timeout = TimeSpan.FromSeconds(10) };
    string markdown = PdfLayoutExport.ToMarkdown(doc, textOptions: options);
    Console.WriteLine($"First line: {first}; 'Total' at {hit}; Markdown for a language model: {markdown.Length} characters");
}

// 5. Encrypt with AES-256
static void Encrypt(string source, string path)
{
    using var doc = PdfDocument.Open(source);
    doc.Encrypt(new PdfEncryptionOptions
    {
        UserPassword = "user",
        OwnerPassword = "owner",
        Permissions = PdfPermissions.Print | PdfPermissions.CopyContents,
    });
    doc.Save(path);
}

// 5b. Encrypt only the attachments: the invoice opens without a password, its attachment needs one
static void EncryptAttachmentsOnly(string source, string path)
{
    using (var doc = PdfDocument.Open(source))
    {
        doc.AddAttachment("terms.txt", System.Text.Encoding.UTF8.GetBytes("Payment within 30 days."), "text/plain");
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", EncryptEmbeddedFilesOnly = true });
        doc.Save(path);
    }
    using var opened = PdfDocument.Open(path);
    Console.WriteLine($"Attachments encrypted: page text readable, attachment needs the password: {opened.EmbeddedFilesNeedPassword}");
}

// 6. Sign with a (self-signed demo) certificate, visible signature
static void Sign(string source, string path)
{
    using var key = RSA.Create(2048);
    var request = new CertificateRequest("CN=Demo Signer, O=miPDFlib Samples", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
    var signed = PdfSigner.Sign(File.ReadAllBytes(source), certificate, new PdfSignatureOptions
    {
        Reason = "Approval",
        Location = "Vienna",
        Rectangle = new PdfRectangle(350, 60, 545, 115),
        Appearance = new PdfSignatureAppearance { Border = PdfColor.Blue },
        // TimestampClient = new HttpTimestampClient("http://timestamp.digicert.com"),
        // ContentTimestampClient = new HttpTimestampClient("http://timestamp.digicert.com"), // the document existed before signing
    });
    File.WriteAllBytes(path, signed);

    // Check the certificate chain too. The demo certificate is self-signed, so it is trusted explicitly here; real
    // certificates are checked against the system trust store or the trust anchors in TrustedRoots, and need
    // revocation data (PAdES B-LT) or RevocationMode = X509RevocationMode.Online to pass. Without a time-stamp of a
    // trusted authority the certificate is checked at the time of validation (ValidationTime).
    var options = new SignatureValidationOptions { CheckCertificateChain = true, TrustedRoots = { certificate } };
    foreach (var result in PdfSignatureValidator.Validate(signed, options))
    {
        Console.WriteLine($"{result}, trusted={result.IsCertificateTrusted} (checked at {result.ValidationTime:u}), " +
            $"{result.DigestAlgorithm} with {result.SignatureAlgorithm} {result.KeySize} bits, weak={result.HasWeakAlgorithm}, " +
            $"quantum-vulnerable={result.HasQuantumVulnerableAlgorithm}");
        // the verdict combines all checks: Passed, Failed or Indeterminate, with the reason in VerdictReason
        if (result.Verdict != SignatureVerdict.Passed)
            throw new InvalidOperationException($"The signature did not pass: {result.Verdict} ({result.VerdictReason})");
    }

    // Inventory for the move to post-quantum cryptography: what a quantum computer could break in this document
    using var document = PdfDocument.Open(signed);
    foreach (var finding in document.CheckQuantumSafety()) Console.WriteLine("Quantum safety: " + finding);
}

// 7. Accessible (tagged) document conforming to PDF/UA-1 and PDF/A-2a (level A: tagged as well)
static void Accessible(string path)
{
    string? fontFile = new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists);
    if (fontFile == null) return; // PDF/UA requires an embeddable font
    var font = PdfTrueTypeFont.FromFile(fontFile);
    using var pdf = PdfDocument.Create();
    pdf.Info.Title = "Accessible document";
    pdf.Language = "en-US";
    pdf.UAConformance = PdfUAConformance.PdfUA1;
    pdf.Conformance = MiPdf.PdfA.PdfAConformance.PdfA2A;
    using (var layout = new LayoutDocument(pdf))
    {
        layout.Footer = ctx => ctx.Canvas.DrawText($"Page {ctx.PageNumber} of {ctx.TotalPages}", font, 8,
            ctx.ContentArea.Right, 30, alignment: TextAlignment.Right);
        layout.Add(new Paragraph("Accessible PDF", font, 20).AsHeading(1));
        layout.Add(new Paragraph("Headings, paragraphs, tables and images are tagged automatically.", font, 10) { SpacingAfter = 8 });
        var table = new Table(1, 3) { Font = font, HeaderFont = font };
        table.AddHeaderCell("No.");
        table.AddHeaderCell("Name");
        for (int i = 1; i <= 5; i++)
        {
            table.AddCell(i.ToString());
            table.AddCell($"Entry {i}");
        }
        layout.Add(table);
    }
    Console.WriteLine($"PDF/UA check: {(pdf.CheckPdfUA().Count == 0 ? "ok" : string.Join("; ", pdf.CheckPdfUA()))}");
    pdf.Save(path);
}

// 8. ZUGFeRD / Factur-X e-invoice (PDF/A-3b with the EN 16931 XML from factur-x.xml); validated in CI with Mustang and KoSIT
static void ZugferdInvoice(string path)
{
    string? fontFile = new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists);
    if (fontFile == null) return; // PDF/A requires an embeddable font
    var font = PdfTrueTypeFont.FromFile(fontFile);
    using var pdf = PdfDocument.Create();
    pdf.Info.Title = "Invoice 2026-0042";
    using (var layout = new LayoutDocument(pdf, PageSize.A4, new Thickness(50)))
    {
        layout.Add(new Paragraph("Example Seller GmbH · Example Street 1 · 10115 Berlin", font, 8) { SpacingAfter = 20 });
        layout.Add(new Paragraph("Example Buyer AG\nSample Road 2\n80331 Munich", font, 10) { SpacingAfter = 20 });
        layout.Add(new Paragraph("Invoice 2026-0042", font, 16) { SpacingAfter = 4 });
        layout.Add(new Paragraph("Date: 2026-11-02 · Delivery: 2026-10-31 · VAT ID: DE123456789", font, 9) { SpacingAfter = 12 });
        var table = new Table(3, 1, 1.2, 1.2) { Font = font, HeaderFont = font, SpacingAfter = 12 };
        foreach (var header in new[] { "Description", "Hours", "Price", "Amount" }) table.AddHeaderCell(header);
        table.AddCell("Consulting");
        table.AddCell(new Cell("10") { TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell("100.00 EUR") { TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell("1,000.00 EUR") { TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell("VAT 19 %", colSpan: 3) { TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell("190.00 EUR") { TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell("Total", colSpan: 3) { TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell("1,190.00 EUR") { TextAlignment = TextAlignment.Right });
        layout.Add(table);
        layout.Add(new Paragraph("Payable by 2026-11-16 to IBAN DE02 1203 0000 0000 2020 51.", font, 10));
    }
    FacturX.Attach(pdf, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "factur-x.xml")), FacturXProfile.EN16931);
    pdf.Save(path);

    using var check = PdfDocument.Open(path);
    var findings = FacturX.CheckConsistency(check);
    // to save an attachment of a document you did not create, use SafeFileName: FileName is as the document states it
    string attachment = check.Attachments.Single().SafeFileName;
    Console.WriteLine($"ZUGFeRD: profile {FacturX.GetProfile(check)}, PDF/A issues {check.CheckPdfA(MiPdf.PdfA.PdfAConformance.PdfA3B).Count}, " +
        $"attachment {attachment}, consistency {(findings.Count == 0 ? "ok" : string.Join("; ", findings))}");
}

// 9. Remove the IBAN permanently (the text is gone, not only covered). RedactText also removes comments and form
//    fields that contain it, clears it from the tags and replaces it in bookmarks and metadata. The payment QR code
//    still encodes it: redact its area with page.Redact(...) as well if the document is passed on. An embedded
//    e-invoice would contain it too: RedactText does not search embedded files and names them in its warnings.
//    RemoveHiddenInformation removes them, with the metadata and everything else the pages do not show.
static void Redact(string source, string path)
{
    using var doc = PdfDocument.Open(source);
    var iban = new Regex(@"[A-Z]{2}\d{2}(?: ?\d{4}){4} ?\d{0,2}");
    var result = doc.RedactText(iban, new RedactionOptions { OverlayText = "IBAN removed" });
    foreach (var warning in result.Warnings) Console.WriteLine($"Redaction: {warning}");
    var removed = doc.RemoveHiddenInformation();
    doc.Save(path);

    using var check = PdfDocument.Open(path);
    bool gone = !iban.IsMatch(PdfTextExtractor.ExtractText(check)) && check.Attachments.Count == 0;
    Console.WriteLine($"Redaction: {result}, IBAN {(gone ? "no longer in the text" : "STILL PRESENT")}, " +
        $"hidden information removed: {string.Join(", ", removed)}");
    if (!gone) throw new InvalidOperationException("The IBAN was not removed.");
}

// 10. Split a document into single pages and extract selected pages
static void SplitAndExtract(string source, string output)
{
    using var doc = PdfDocument.Open(source);
    int n = 0;
    foreach (var part in doc.Split(pagesPerDocument: 1))
        using (part) part.Save(Path.Combine(output, $"10-page-{++n}.pdf"));
    using var lastPages = doc.ExtractPages(new[] { doc.PageCount - 1, doc.PageCount }.Where(p => p >= 1).Distinct());
    lastPages.Save(Path.Combine(output, "10-last-pages.pdf"));
    Console.WriteLine($"Split: {n} single-page documents, extracted {lastPages.PageCount} pages");
}

// 11. Print-ready flyer for a printer: PDF/X-1a (CMYK only, fonts embedded, no transparency) in A5 with 3 mm bleed.
//     A registered printing condition needs no ICC profile; for PDF/X-3 and PDF/X-4 pass the printer's profile with
//     new PdfOutputIntent(File.ReadAllBytes("ISOcoated_v2_eci.icc"), "FOGRA39").
static void PrintReady(string path)
{
    string? fontFile = new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists);
    if (fontFile == null) return; // PDF/X requires embedded fonts
    var font = PdfTrueTypeFont.FromFile(fontFile);
    const double mm = 72 / 25.4, bleed = 3 * mm, width = 148 * mm, height = 210 * mm;
    using var pdf = PdfDocument.Create();
    pdf.Info.Title = "Open day flyer";
    pdf.Info.Trapped = false;               // trapping is left to the printer (the default for PDF/X)
    pdf.XConformance = PdfXConformance.PdfX1A;
    pdf.OutputIntent = PdfOutputIntent.Registered("FOGRA39", "Coated FOGRA39 (ISO 12647-2:2004)");
    var page = pdf.AddPage(new PdfRectangle(0, 0, width + 2 * bleed, height + 2 * bleed));
    page.TrimBox = new PdfRectangle(bleed, bleed, bleed + width, bleed + height);    // the final size
    page.BleedBox = page.MediaBox;                                                     // the background runs into the bleed
    var blue = PdfColor.Cmyk(1, 0.6, 0, 0.1);
    using (var c = page.GetCanvas())
    {
        c.DrawRectangle(0, 0, width + 2 * bleed, 80 * mm + bleed, fill: blue);
        c.DrawText("Open day", font, 36, bleed + 15 * mm, bleed + height - 40 * mm, PdfColor.Cmyk(0, 0, 0, 1));
        c.DrawText("Saturday, 10 am to 4 pm", font, 16, bleed + 15 * mm, bleed + height - 52 * mm, PdfColor.Cmyk(0, 0.5, 1, 0));
        c.DrawText("Example Street 1, 10115 Berlin", font, 12, bleed + 15 * mm, bleed + 40 * mm, PdfColor.Cmyk(0, 0, 0, 0));
    }
    pdf.Save(path);

    using var check = PdfDocument.Open(path);
    var issues = check.CheckPdfX(PdfXConformance.PdfX1A);
    Console.WriteLine($"PDF/X: {check.GetPdfXVersion()}, {(issues.Count == 0 ? "no issues" : string.Join("; ", issues))}");
}
