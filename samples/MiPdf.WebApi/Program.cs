// miPDFlib web API sample: create an invoice PDF or a ZUGFeRD / Factur-X e-invoice, check e-invoices, sign uploaded
// PDFs (PAdES) and validate signatures.
// Run: dotnet run --project samples/MiPdf.WebApi   (or with Docker, see README.md)
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Invoicing;
using MiPdf.Layout;
using MiPdf.PdfA;
using MiPdf.Signatures;

var builder = WebApplication.CreateBuilder(args);
const long MaxUploadSize = 20 * 1024 * 1024;
const int MaxInvoiceItems = 1000;
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = MaxUploadSize);

var app = builder.Build();

// /sign signs with the server's certificate, so only callers that know the API key (header X-Api-Key) may use it.
// Without a key it is open, which is acceptable only with the self-signed demo certificate.
var apiKey = app.Configuration["Api:Key"];
if (string.IsNullOrEmpty(apiKey))
{
    if (!string.IsNullOrEmpty(app.Configuration["Signing:PfxPath"]))
        throw new InvalidOperationException("Signing:PfxPath is set but Api:Key is not: /sign would sign documents for anyone.");
    app.Logger.LogWarning("Api:Key is not set – /sign is open to everyone (demo certificate only).");
}

var signer = CreateSigner(app.Configuration, app.Logger);
var invoiceFont = LoadInvoiceFont(app.Configuration, app.Logger);
var timestampUrl = app.Configuration["Signing:TimestampUrl"];
ITimestampClient? tsa = string.IsNullOrEmpty(timestampUrl) ? null : new HttpTimestampClient(timestampUrl);
var apiKeyHash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey ?? ""));
app.Use(async (context, next) =>
{
    // checked before the upload is read
    if (context.Request.Path.StartsWithSegments("/sign") && !string.IsNullOrEmpty(apiKey) &&
        !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.Headers["X-Api-Key"].ToString())), apiKeyHash))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next(context);
});

// Processing time and parallelism: at most one document per processor is processed at a time, and a request gets
// an answer after the time limit at the latest (Processing:TimeLimitSeconds, default 30). The library cannot cancel
// signing or validation, so the work goes on after the time limit; its slot stays taken until it has ended, so that
// documents built to take long cannot pile up. For untrusted documents, prefer a separate worker process with a time
// and memory limit that can be ended (see SECURITY.md).
var slots = new SemaphoreSlim(Environment.ProcessorCount);
var timeLimit = TimeSpan.FromSeconds(app.Configuration.GetValue("Processing:TimeLimitSeconds", 30));

async Task<IResult> Process(Func<IResult> work, CancellationToken aborted)
{
    if (!await slots.WaitAsync(TimeSpan.FromSeconds(10), aborted)) return Results.Problem("The server is busy.", statusCode: 503);
    var task = Task.Run(() =>
    {
        try { return work(); }
        finally { slots.Release(); }
    });
    try
    {
        return await task.WaitAsync(timeLimit, aborted);
    }
    catch (TimeoutException)
    {
        return Results.Problem($"Processing took longer than {timeLimit.TotalSeconds:0} s.", statusCode: 503);
    }
}

app.MapGet("/", () => Results.Text(
    "miPDFlib web API sample\n" +
    "POST /invoices                 JSON invoice -> PDF\n" +
    "POST /invoices?format=zugferd  JSON invoice -> ZUGFeRD / Factur-X e-invoice (PDF/A-3b, EN 16931)\n" +
    "POST /einvoices/check          multipart file -> profile and consistency of an e-invoice (JSON)\n" +
    "POST /sign                     multipart file -> signed PDF (PAdES), header X-Api-Key\n" +
    "POST /validate                 multipart file -> signature report (JSON)\n"));

// JSON -> invoice PDF, or with ?format=zugferd an e-invoice: PDF/A-3b with the XML of EN 16931 attached
app.MapPost("/invoices", (InvoiceRequest invoice, string? format, CancellationToken aborted) =>
{
    if (invoice.Items is not { Count: > 0 }) return Task.FromResult(Results.BadRequest("The invoice needs at least one item."));
    if (invoice.Items.Count > MaxInvoiceItems) return Task.FromResult(Results.BadRequest($"At most {MaxInvoiceItems} items."));
    if (format is null or "pdf")
        return Process(() => Results.File(CreateInvoice(invoice), "application/pdf", $"invoice-{invoice.Number}.pdf"), aborted);
    if (format != "zugferd") return Task.FromResult(Results.BadRequest("format is pdf (the default) or zugferd."));
    if (EInvoice.Problem(invoice) is { } problem) return Task.FromResult(Results.BadRequest(problem));
    // PDF/A embeds the fonts it uses: the standard fonts of the plain PDF cannot be embedded
    if (invoiceFont == null) return Task.FromResult(Results.Problem("No TrueType font for PDF/A: set Invoice:FontPath.", statusCode: 501));
    return Process(() => Results.File(EInvoice.Create(invoice, invoiceFont), "application/pdf", $"invoice-{invoice.Number}.pdf"), aborted);
});

// uploaded e-invoice -> its profile and the business terms of its XML that the visible invoice does not show
app.MapPost("/einvoices/check", async (IFormFile file, CancellationToken aborted) =>
{
    var pdf = await ReadUpload(file);
    return await Process(() =>
    {
        try
        {
            using var doc = PdfDocument.Open(pdf);
            if (FacturX.GetInvoiceXml(doc) is not { } xml) return Results.BadRequest("The document has no ZUGFeRD, Factur-X or XRechnung XML.");
            return Results.Ok(new
            {
                Profile = FacturX.GetProfile(doc)?.ToString(),         // as the XMP metadata declares it
                XmlProfile = FacturX.DetectProfile(xml)?.ToString(),   // of the XML itself; the two can differ
                // amounts, dates, names, IBAN, VAT identifier ... of the XML not found in the text of the pages; values
                // from the document are given as they are, so escape them before showing them in HTML
                Findings = FacturX.CheckConsistency(doc).Select(f => new { f.BusinessTerm, f.Name, f.Value }).ToList(),
                PdfAIssues = doc.CheckPdfA(PdfAConformance.PdfA3B).Take(50).ToList(),   // PDF/A-3b, which ZUGFeRD requires
            });
        }
        catch (PdfException ex)
        {
            return Results.BadRequest(ex.Message);   // damaged or encrypted document
        }
    }, aborted);
}).DisableAntiforgery();

// uploaded PDF -> signed PDF
app.MapPost("/sign", async (IFormFile file, string? reason, CancellationToken aborted) =>
{
    var pdf = await ReadUpload(file);
    return await Process(() =>
    {
        try
        {
            var result = PdfSigner.SignDetailed(pdf, signer, new PdfSignatureOptions
            {
                Reason = reason ?? "Approved",
                TimestampClient = tsa,
                TimestampOptional = true,         // sign without time-stamp (B-B) if the TSA is unreachable
            });
            return Results.File(result.Pdf, "application/pdf", "signed-" + Path.GetFileName(file.FileName));
        }
        catch (PdfException ex)
        {
            return Results.BadRequest(ex.Message); // damaged or encrypted document, already signed field, ...
        }
    }, aborted);
}).DisableAntiforgery();

// uploaded PDF -> signature report
app.MapPost("/validate", async (IFormFile file, CancellationToken aborted) =>
{
    var pdf = await ReadUpload(file);
    return await Process(() =>
    {
        try
        {
            // the certificate chains are checked against the trust store of the machine; nothing is downloaded for the
            // certificates of an upload (RevocationMode.Online would fetch revocation data from public addresses only),
            // so only documents with validation data (PAdES B-LT, B-LTA) can pass
            var options = new SignatureValidationOptions { CheckCertificateChain = true };
            return Results.Ok(PdfSignatureValidator.Validate(pdf, options).Select(r => new
            {
                r.FieldName,
                r.SignerName,
                Verdict = r.Verdict.ToString(),             // Passed, Failed or Indeterminate
                VerdictReason = r.VerdictReason.ToString(), // why it did not pass, e.g. "RevocationUnknown"
                r.IsIntegrityValid,
                r.IsCertificateTrusted,
                r.ValidationTime,                 // the time the chain was checked at: now, or proven by a trusted time-stamp
                r.CoversWholeDocument,
                r.HasDisallowedChanges,
                ChangesAfterSigning = r.ChangesAfterSigning.Select(c => c.ToString()).ToList(),
                Level = r.Level?.ToString(),
                r.SigningTime,                    // claimed by the signer, not proven
                r.TimestampTime,
                r.IsTimestampTrusted,
                r.ContentTimestampTime,           // the document existed then: the signature was made after it
                r.IsContentTimestampTrusted,
                r.DigestAlgorithm,                // e.g. "SHA-256"
                r.SignatureAlgorithm,             // e.g. "RSA", "ECDSA", "ML-DSA-65"
                r.KeySize,
                r.HasWeakAlgorithm,               // SHA-1, MD5 or a key that is too short, in the signature or its time-stamp
                r.HasQuantumVulnerableAlgorithm,  // RSA, DSA, ECDSA or EdDSA: a quantum computer could forge it
                r.IsProtectedByQuantumSafeTimestamp, // unless a later ML-DSA or SLH-DSA document time-stamp covers it
                r.Errors,                         // control characters from the document are escaped
                r.Warnings,                       // accepted, but other validators may judge it differently
            }).ToList());
        }
        catch (PdfException ex)
        {
            return Results.BadRequest(ex.Message);
        }
    }, aborted);
}).DisableAntiforgery();

app.Run();

static async Task<byte[]> ReadUpload(IFormFile file)
{
    using var buffer = new MemoryStream();
    await file.CopyToAsync(buffer);
    return buffer.ToArray();
}

static byte[] CreateInvoice(InvoiceRequest invoice)
{
    using var pdf = PdfDocument.Create();
    pdf.Info.Title = "Invoice " + invoice.Number;
    var font = PdfStandardFont.Helvetica;
    var bold = PdfStandardFont.HelveticaBold;
    using (var layout = new LayoutDocument(pdf, PageSize.A4, new Thickness(50)))
    {
        layout.Footer = page => page.Canvas.DrawText($"Page {page.PageNumber} of {page.TotalPages}", font, 8,
            page.ContentArea.Right, 30, alignment: TextAlignment.Right);
        layout.Add(new Paragraph(invoice.Customer ?? "", font, 10) { SpacingAfter = 20 });
        layout.Add(new Paragraph("Invoice " + invoice.Number, bold, 16) { SpacingAfter = 12 });
        var table = new Table(4, 1, 1.4, 1.4) { HeaderFont = bold, SpacingAfter = 12 };
        foreach (var header in new[] { "Description", "Quantity", "Unit price", "Amount" }) table.AddHeaderCell(header);
        decimal total = 0;
        foreach (var item in invoice.Items!)
        {
            decimal amount = item.Quantity * item.UnitPrice;
            total += amount;
            table.AddCell(item.Description);
            table.AddCell(new Cell(item.Quantity.ToString("0.##")) { TextAlignment = TextAlignment.Right });
            table.AddCell(new Cell(item.UnitPrice.ToString("N2")) { TextAlignment = TextAlignment.Right });
            table.AddCell(new Cell(amount.ToString("N2")) { TextAlignment = TextAlignment.Right });
        }
        table.AddCell(new Cell("Total", colSpan: 3) { Font = bold, TextAlignment = TextAlignment.Right });
        table.AddCell(new Cell(total.ToString("N2")) { Font = bold, TextAlignment = TextAlignment.Right });
        layout.Add(table);
    }
    return pdf.ToArray();
}

// The TrueType font of e-invoices (Invoice:FontPath), else a common one of Windows or Linux; null if there is none.
static PdfTrueTypeFont? LoadInvoiceFont(IConfiguration configuration, ILogger logger)
{
    var path = configuration["Invoice:FontPath"];
    path = string.IsNullOrEmpty(path)
        ? new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists)
        : path;
    if (path != null) return PdfTrueTypeFont.FromFile(path);
    logger.LogWarning("No TrueType font found – set Invoice:FontPath for /invoices?format=zugferd.");
    return null;
}

// Signing certificate from configuration (Signing:PfxPath, Signing:PfxPassword), otherwise a self-signed demo certificate.
static IExternalSigner CreateSigner(IConfiguration configuration, ILogger logger)
{
    var path = configuration["Signing:PfxPath"];
    if (!string.IsNullOrEmpty(path)) return CertificateSigner.FromPfx(path, configuration["Signing:PfxPassword"]);
    logger.LogWarning("Signing:PfxPath is not set – signing with a self-signed demo certificate.");
    using var key = RSA.Create(3072);
    var request = new CertificateRequest("CN=miPDFlib Web API Demo", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
    // round trip through PKCS#12 so that the key is usable on every platform
    return new CertificateSigner(X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null));
}

record InvoiceItem(string Description, decimal Quantity, decimal UnitPrice);

// customer is the address of the plain PDF; an e-invoice (format=zugferd) needs seller and buyer instead. Without dates
// the invoice is issued today and due in 14 days.
record InvoiceRequest(string Number, string? Customer, List<InvoiceItem>? Items,
    Party? Seller = null, Party? Buyer = null, DateOnly? IssueDate = null, DateOnly? DueDate = null,
    DateOnly? DeliveryDate = null, decimal VatRate = 19, string Currency = "EUR", string? Iban = null);

// countryCode as ISO 3166 (DE, AT, FR); vatId is required for the seller
record Party(string Name, string Street, string PostCode, string City, string CountryCode, string? VatId = null);
