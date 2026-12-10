// Writes a document for every PDF/A and PDF/UA level miPDFlib creates (also signed, and redacted and without hidden
// information), and manifest.txt with the veraPDF flavours each document must pass ("file flavour [flavour ...]"). CI
// validates them with veraPDF and the signatures of the signed ones (*-signed.pdf, certificate signer.pem) with OpenSSL
// (.github/workflows/ci.yml, job conformance).
// Usage: dotnet run --project tests/MiPdf.Conformance [output directory]
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Layout;
using MiPdf.PdfA;
using MiPdf.Redaction;
using MiPdf.Signatures;

string output = args.Length > 0 ? args[0] : "conformance-output";
Directory.CreateDirectory(output);
string fontFile = new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists)
    ?? throw new InvalidOperationException("No font to embed: install arial.ttf or DejaVuSans.ttf (fonts-dejavu-core).");

var manifest = new StringBuilder();
void Write(string name, PdfAConformance? pdfA, PdfUAConformance? pdfUA, string flavours, Func<byte[], byte[]>? change = null)
{
    byte[] pdf = Create(name, pdfA, pdfUA, fontFile);
    if (change != null) pdf = change(pdf);
    File.WriteAllBytes(Path.Combine(output, name), pdf);
    manifest.Append(name).Append(' ').Append(flavours).Append('\n');
    Console.WriteLine($"{name}: {flavours}");
}

Write("pdfa-1a.pdf", PdfAConformance.PdfA1A, null, "1a");
Write("pdfa-1b.pdf", PdfAConformance.PdfA1B, null, "1b");
Write("pdfa-2a.pdf", PdfAConformance.PdfA2A, null, "2a");
Write("pdfa-2b.pdf", PdfAConformance.PdfA2B, null, "2b");
Write("pdfa-2u.pdf", PdfAConformance.PdfA2U, null, "2u");
Write("pdfa-3a.pdf", PdfAConformance.PdfA3A, null, "3a");
Write("pdfa-3b.pdf", PdfAConformance.PdfA3B, null, "3b");
Write("pdfa-3u.pdf", PdfAConformance.PdfA3U, null, "3u");
Write("pdfa-4.pdf", PdfAConformance.PdfA4, null, "4");
Write("pdfa-4e.pdf", PdfAConformance.PdfA4E, null, "4e");
Write("pdfa-4f.pdf", PdfAConformance.PdfA4F, null, "4f");
Write("pdfua-1.pdf", null, PdfUAConformance.PdfUA1, "ua1");
Write("pdfua-1-pdfa-2a.pdf", PdfAConformance.PdfA2A, PdfUAConformance.PdfUA1, "ua1 2a");
Write("pdfua-2.pdf", null, PdfUAConformance.PdfUA2, "ua2");
Write("pdfua-2-pdfa-4.pdf", PdfAConformance.PdfA4, PdfUAConformance.PdfUA2, "ua2 4");

// Signed with a visible signature: the appearance must keep the document conforming (embedded font, tagged for PDF/UA)
using var key = RSA.Create(2048);
var request = new CertificateRequest("CN=miPDFlib conformance test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
// and with an ECDSA seal (P-256)
using var ecKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var ecRequest = new CertificateRequest("CN=miPDFlib conformance test seal", ecKey, HashAlgorithmName.SHA256);
using var seal = ecRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
// the certificates for checking the signatures with OpenSSL (signature-parts.py)
File.WriteAllText(Path.Combine(output, "signer.pem"), certificate.ExportCertificatePem() + "\n" + seal.ExportCertificatePem() + "\n");
var appearance = new PdfSignatureAppearance { Font = PdfTrueTypeFont.FromFile(fontFile) };
Func<byte[], byte[]> sign = pdf => PdfSigner.Sign(pdf, new CertificateSigner(certificate), new PdfSignatureOptions
{
    Reason = "Conformance test",
    PageNumber = 1,
    Rectangle = new PdfRectangle(320, 60, 520, 120),
    Appearance = appearance,
});
Write("pdfa-2b-signed.pdf", PdfAConformance.PdfA2B, null, "2b", sign);
Write("pdfa-4-signed.pdf", PdfAConformance.PdfA4, null, "4", sign);
Write("pdfua-1-pdfa-2a-signed.pdf", PdfAConformance.PdfA2A, PdfUAConformance.PdfUA1, "ua1 2a", sign);
// PDF/A-1 requires an appearance for every form field, an invisible signature too
Write("pdfa-1b-signed.pdf", PdfAConformance.PdfA1B, null, "1b", pdf => PdfSigner.Sign(pdf, new CertificateSigner(seal), new PdfSignatureOptions { Reason = "Conformance test" }));
Write("pdfa-3b-signed.pdf", PdfAConformance.PdfA3B, null, "3b", pdf => PdfSigner.Sign(pdf, new CertificateSigner(seal), new PdfSignatureOptions
{
    Reason = "Conformance test",
    PageNumber = 1,
    Rectangle = new PdfRectangle(320, 60, 520, 120),
    Appearance = appearance,
}));

// Redacted (text on the page, in a form field and in the title) and without hidden information (metadata, the
// attachment): both change the content and the metadata, which must stay conforming
Func<byte[], byte[]> redact = pdf =>
{
    using var doc = PdfDocument.Open(pdf);
    var options = new RedactionOptions { OverlayText = "REDACTED", OverlayFont = PdfTrueTypeFont.FromFile(fontFile) };
    doc.RedactText("Item 2", options: options);
    doc.RedactText("Jane Doe", options: options);
    doc.RedactText("test", options: options);
    doc.RemoveHiddenInformation();
    return doc.ToArray();
};
Write("pdfa-3b-redacted.pdf", PdfAConformance.PdfA3B, null, "3b", redact);
// PDF/A-4f requires an embedded file: without its attachment the document identifies itself as PDF/A-4
Write("pdfa-4f-redacted.pdf", PdfAConformance.PdfA4F, null, "4", redact);
Write("pdfua-1-pdfa-2a-redacted.pdf", PdfAConformance.PdfA2A, PdfUAConformance.PdfUA1, "ua1 2a", redact);
Write("pdfua-2-pdfa-4-redacted.pdf", PdfAConformance.PdfA4, PdfUAConformance.PdfUA2, "ua2 4", redact);

File.WriteAllText(Path.Combine(output, "manifest.txt"), manifest.ToString());

// A document with the content of a typical report: headings, a paragraph with a link, a list, a table, an image with
// alternate text (with transparency where the level allows it), header and footer, form fields, and an attachment
// where the level allows arbitrary ones. Fails if miPDFlib's own checks find an issue.
static byte[] Create(string name, PdfAConformance? pdfA, PdfUAConformance? pdfUA, string fontFile)
{
    var font = PdfTrueTypeFont.FromFile(fontFile);
    using var doc = PdfDocument.Create();
    doc.Info.Title = "Conformance test " + Path.GetFileNameWithoutExtension(name);
    doc.Info.Author = "miPDFlib";
    doc.Language = "en-US";
    if (pdfUA is { } ua) doc.UAConformance = ua;
    if (pdfA is { } a) doc.Conformance = a;
    bool transparency = pdfA is not (PdfAConformance.PdfA1A or PdfAConformance.PdfA1B);

    using (var layout = new LayoutDocument(doc))
    {
        layout.Header = ctx => ctx.Canvas.DrawText(doc.Info.Title, font, 8, ctx.ContentArea.Left, ctx.ContentArea.Top + 20);
        layout.Footer = ctx => ctx.Canvas.DrawText($"Page {ctx.PageNumber} of {ctx.TotalPages}", font, 8,
            ctx.ContentArea.Right, 30, alignment: TextAlignment.Right);
        layout.Add(new Paragraph(doc.Info.Title, font, 20).AsHeading(1));
        layout.Add(new Paragraph("Created by miPDFlib and validated with veraPDF. Source: ", font, 10)
            .AddLink("github.com/Mibuw/miPDFlib", "https://github.com/Mibuw/miPDFlib"));
        layout.Add(new Paragraph("Content", font, 14).AsHeading(2));
        var list = new ListElement(ListStyle.Decimal) { Font = font, FontSize = 10 };
        list.AddItems("Text in an embedded font: Grüße, déjà vu, 100 €", "A table with header cells", "An image with alternate text");
        layout.Add(list);
        var table = new Table(1, 3, 2) { Font = font, HeaderFont = font, FontSize = 10 };
        foreach (var header in new[] { "No.", "Item", "Amount" }) table.AddHeaderCell(header);
        for (int i = 1; i <= 3; i++)
        {
            table.AddCell(i.ToString());
            table.AddCell($"Item {i}");
            table.AddCell($"{i * 12.5:0.00} EUR");
        }
        layout.Add(table);
        layout.Add(new ImageElement(Gradient(transparency), 120) { AlternateText = "A blue to green gradient" });
    }
    var page = doc.GetPage(1);
    var form = doc.GetOrCreateForm();
    form.AppearanceFont = font;
    form.AddTextField(page, "name", new PdfRectangle(72, 200, 272, 220), "Jane Doe").ToolTip = "Name";
    form.AddCheckBox(page, "agree", new PdfRectangle(72, 170, 86, 184), isChecked: true).ToolTip = "I agree";
    form.AddComboBox(page, "country", new PdfRectangle(72, 140, 222, 158), new[] { "Austria", "Germany", "Switzerland" },
        "Austria").ToolTip = "Country";
    if (pdfA is PdfAConformance.PdfA3A or PdfAConformance.PdfA3B or PdfAConformance.PdfA3U or PdfAConformance.PdfA4F or PdfAConformance.PdfA4E)
        doc.AddAttachment("data.csv", Encoding.UTF8.GetBytes("item,amount\n1,12.50\n2,25.00\n3,37.50\n"), "text/csv",
            "The table as CSV", AttachmentRelationship.Data);

    var issues = new List<string>();
    if (pdfA is { } level) issues.AddRange(doc.CheckPdfA(level));
    if (pdfUA != null) issues.AddRange(doc.CheckPdfUA());
    if (issues.Count > 0) throw new InvalidOperationException($"{name}: {string.Join("; ", issues)}");

    using var stream = new MemoryStream();
    doc.Save(stream);
    return stream.ToArray();
}

static PdfImage Gradient(bool alpha)
{
    const int size = 64;
    var pixels = new byte[size * size * 3];
    var opacity = alpha ? new byte[size * size] : null;
    for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int i = y * size + x;
            pixels[3 * i] = 0;
            pixels[3 * i + 1] = (byte)(x * 4);
            pixels[3 * i + 2] = (byte)(255 - y * 4);
            if (opacity != null) opacity[i] = (byte)(255 - x * 2);
        }
    return PdfImage.FromPixels(size, size, pixels, 3, opacity);
}
