// Checks e-invoices of every ZUGFeRD version and profile with the ZUGFeRD corpus (https://github.com/ZUGFeRD/corpus,
// Apache-2.0), which CI fetches at a fixed commit (.github/workflows/ci.yml, job einvoice).
//
// Reading: for each hybrid invoice of ZUGFeRD 1.0, 2.0, 2.1 / Factur-X and XRechnung the attached XML, the profile of
// the metadata (FacturX.GetProfile), the profile of the XML (FacturX.DetectProfile) and the business terms
// FacturX.CheckConsistency does not find in the visible invoice must be those in expected.txt. Saving the invoice
// again and signing it must keep them, and the signature must be intact.
//
// Creating: a hybrid invoice of each profile from an invoice of the corpus - its XML and its visible text in an
// embedded font - must pass miPDFlib's PDF/A check, declare its profile and have no findings; two of them are also
// signed, and so are invoices of the corpus of ZUGFeRD 1.0, 2.0 and Factur-X. manifest.txt lists the files CI
// validates with Mustang (PDF/A-3, the XMP metadata and the rules of the profile).
//
// Usage, from the repository root:
//   dotnet run --project tests/MiPdf.EInvoice -c Release -f net8.0 -- <corpus directory> <output directory> [--update]
// --update writes the reading results to tests/MiPdf.EInvoice/expected.txt instead of comparing them.
// The net48 build (the netstandard2.0 build of miPDFlib) runs on Mono in CI, with the same expected results.
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Invoicing;
using MiPdf.Layout;
using MiPdf.PdfA;
using MiPdf.Signatures;
using MiPdf.Tests;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: dotnet run --project tests/MiPdf.EInvoice -f net8.0 -- <corpus directory> <output directory> [--update]");
    return 2;
}
string corpus = args[0], output = args[1];
bool update = args.Contains("--update");
string expectedFile = Path.Combine("tests", "MiPdf.EInvoice", "expected.txt");
Directory.CreateDirectory(output);
string fontFile = new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists)
    ?? throw new InvalidOperationException("No font to embed: install arial.ttf or DejaVuSans.ttf (fonts-dejavu-core).");

var failures = new List<string>();
using var certificate = Tools.SelfSigned("CN=miPDFlib e-invoice test");
byte[] Sign(byte[] pdf) => PdfSigner.Sign(pdf, new CertificateSigner(certificate), new PdfSignatureOptions { Reason = "E-invoice test" });

// Reading
var files = new[] { "ZUGFeRDv1/correct", "ZUGFeRDv2/correct", "XML-Rechnung/FX" }
    .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(corpus, folder), "*.pdf", SearchOption.AllDirectories))
    .Select(file => file.Substring(corpus.Length).TrimStart('/', '\\').Replace('\\', '/'))
    .OrderBy(file => file, StringComparer.Ordinal).ToList();
if (files.Count == 0) throw new InvalidOperationException($"No invoices in {corpus}.");
var results = new List<string>();
foreach (var file in files)
{
    byte[] original = File.ReadAllBytes(Path.Combine(corpus, file));
    string result = Describe(original);
    results.Add(file + "\t" + result);
    if (result.StartsWith("-\t", StringComparison.Ordinal)) failures.Add($"{file}: no invoice XML found");

    byte[] saved;
    using (var doc = PdfDocument.Open(original)) saved = doc.ToArray();
    if (Describe(saved) is var resaved && resaved != result) failures.Add($"{file}: saved again: {resaved}");
    byte[] signed = Sign(original);
    if (Describe(signed) is var afterSigning && afterSigning != result) failures.Add($"{file}: signed: {afterSigning}");
    var signature = PdfSignatureValidator.Validate(signed)[^1];
    if (!signature.IsIntegrityValid || !signature.CoversWholeDocument) failures.Add($"{file}: the signature is not intact");
}
Console.WriteLine($"Read {files.Count} invoices of the corpus.");

const string Header = """
    # Results of tests/MiPdf.EInvoice for the ZUGFeRD corpus (github.com/ZUGFeRD/corpus at the commit in
    # .github/workflows/ci.yml, job einvoice): file, attached XML, profile of the XMP metadata (FacturX.GetProfile),
    # profile of the XML (FacturX.DetectProfile), the business terms FacturX.CheckConsistency does not find in the
    # visible invoice; "-" for none. Those findings are values the PDF of the sample shows differently or not at all.
    # Written with --update.
    """;
if (update)
{
    File.WriteAllText(expectedFile, Header.Replace("\r\n", "\n") + "\n" + string.Join("\n", results) + "\n");
    Console.WriteLine($"Wrote {expectedFile}.");
}
else
{
    var expected = File.ReadAllLines(expectedFile).Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal)).ToList();
    foreach (var line in expected.Except(results)) failures.Add("expected: " + line);
    foreach (var line in results.Except(expected)) failures.Add("found:    " + line);
}

// Creating: from the visible text and the XML of an invoice of the corpus that Mustang finds valid
var sources = new (FacturXProfile Profile, string Pdf)[]
{
    (FacturXProfile.Minimum, "ZUGFeRDv2/correct/FNFE-factur-x-examples/Facture_FR_MINIMUM.pdf"),
    (FacturXProfile.BasicWL, "ZUGFeRDv2/correct/symtrax/Beispiele/BASIC WL/zugferd_2p1_BASIC-WL_Buchungshilfe.pdf"),
    (FacturXProfile.Basic, "ZUGFeRDv2/correct/symtrax/Beispiele/BASIC/zugferd_2p1_BASIC_Einfach.pdf"),
    (FacturXProfile.EN16931, "XML-Rechnung/FX/EN16931_Einfach.pdf"),
    (FacturXProfile.Extended, "ZUGFeRDv2/correct/symtrax/Beispiele/EXTENDED/zugferd_2p1_EXTENDED_Warenrechnung.pdf"),
    (FacturXProfile.XRechnung, "XML-Rechnung/FX/XRECHNUNG_Einfach.pdf"),
};
var manifest = new List<string>();
void Write(string name, byte[] pdf)
{
    File.WriteAllBytes(Path.Combine(output, name), pdf);
    manifest.Add(name);
    Console.WriteLine(name);
}
foreach (var (profile, pdf) in sources)
{
    string text;
    byte[] xml;
    using (var source = PdfDocument.Open(Path.Combine(corpus, pdf)))
    {
        text = source.ExtractText();
        xml = FacturX.GetInvoiceXml(source) ?? throw new InvalidOperationException($"{pdf}: no invoice XML");
    }
    string name = "created-" + FacturX.ConformanceLevel(profile).Replace(" ", "").ToLowerInvariant();
    byte[] created = Create(profile, xml, text, fontFile, failures, name);
    Write(name + ".pdf", created);
    if (profile is FacturXProfile.EN16931 or FacturXProfile.XRechnung) Write(name + "-signed.pdf", Sign(created));
}
// invoices of the corpus, signed: ZUGFeRD 1.0, ZUGFeRD 2.0 and Factur-X / ZUGFeRD 2.1 and later
Write("corpus-zugferd-1.0-signed.pdf", Sign(File.ReadAllBytes(Path.Combine(corpus, "ZUGFeRDv1/correct/Intarsys/ZUGFeRD_1p0_COMFORT_Einfach.pdf"))));
Write("corpus-zugferd-2.0-signed.pdf", Sign(File.ReadAllBytes(Path.Combine(corpus, "ZUGFeRDv2/correct/intarsys/EN16931/zugferd_2p0_EN16931_Einfach.pdf"))));
Write("corpus-factur-x-signed.pdf", Sign(File.ReadAllBytes(Path.Combine(corpus, "XML-Rechnung/FX/EN16931_Einfach.pdf"))));
File.WriteAllText(Path.Combine(output, "manifest.txt"), string.Join("\n", manifest) + "\n");

foreach (var failure in failures) Console.Error.WriteLine(failure);
return failures.Count == 0 ? 0 : 1;

// The attached XML, the profile of the metadata and of the XML, and the findings of the consistency check
static string Describe(byte[] pdf)
{
    using var doc = PdfDocument.Open(pdf);
    string attachment = new[] { "factur-x.xml", "zugferd-invoice.xml", "ZUGFeRD-invoice.xml", "xrechnung.xml" }
        .Select(doc.GetAttachment).FirstOrDefault(a => a != null)?.FileName ?? "-";
    if (FacturX.GetInvoiceXml(doc) is not { } xml) return "-\t-\t-\t-";
    var findings = FacturX.CheckConsistency(doc).Select(f => f.BusinessTerm).ToList();
    return string.Join("\t", attachment, Name(FacturX.GetProfile(doc)), Name(FacturX.DetectProfile(xml)),
        findings.Count > 0 ? string.Join(" ", findings) : "-");
}

static string Name(FacturXProfile? profile) => profile?.ToString() ?? "-";

// A hybrid invoice: the lines of the text in an embedded font and the XML
static byte[] Create(FacturXProfile profile, byte[] xml, string text, string fontFile, List<string> failures, string name)
{
    var font = PdfTrueTypeFont.FromFile(fontFile);
    using var doc = PdfDocument.Create();
    doc.Info.Title = "E-invoice test " + name;
    doc.Info.Author = "miPDFlib";
    using (var layout = new LayoutDocument(doc))
        foreach (var line in text.Split('\n'))
        {
            // characters the font has, the others as "?" (an unpaired surrogate too)
            var visible = new StringBuilder();
            string tabs = line.Replace('\t', ' ');
            for (int i = 0; i < tabs.Length; i += char.IsSurrogatePair(tabs, i) ? 2 : 1)
            {
                int c = char.IsSurrogatePair(tabs, i) ? char.ConvertToUtf32(tabs, i) : char.IsSurrogate(tabs[i]) ? 0xFFFD : tabs[i];
                if (c >= 0x10000 || !char.IsControl((char)c)) visible.Append(font.CanDisplay(c) ? char.ConvertFromUtf32(c) : "?");
            }
            if (visible.ToString().Trim().Length > 0) layout.Add(new Paragraph(visible.ToString().TrimEnd(), font, 8));
        }
    FacturX.Attach(doc, xml, profile);
    var issues = doc.CheckPdfA(PdfAConformance.PdfA3B).ToList();
    if (issues.Count > 0) failures.Add($"{name}: PDF/A issues: {string.Join("; ", issues)}");
    byte[] pdf = doc.ToArray();

    using var reopened = PdfDocument.Open(pdf);
    if (FacturX.GetProfile(reopened) != profile) failures.Add($"{name}: declares {Name(FacturX.GetProfile(reopened))}");
    if (FacturX.GetInvoiceXml(reopened) is not { } embedded || !embedded.AsSpan().SequenceEqual(xml)) failures.Add($"{name}: the XML changed");
    foreach (var finding in FacturX.CheckConsistency(reopened)) failures.Add($"{name}: {finding}");
    return pdf;
}
