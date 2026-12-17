// Smoke test of the NuGet packages in a .NET Framework 4.8 application (on Windows, and on Mono in CI): the
// netstandard2.0 build of each package loads with its dependencies, and the main features work. Exit code 0 if all
// checks pass.
// Usage: dotnet build tests/MiPdf.PackageTest -p:MiPdfVersion=<version> [-p:MiPdfPackages=<folder>], then run
// tests/MiPdf.PackageTest/bin/<configuration>/net48/MiPdf.PackageTest.exe (with mono on Linux).
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Invoicing;
using MiPdf.PdfA;
using MiPdf.PostScript;
using MiPdf.Rendering;
using MiPdf.Security;
using MiPdf.Signatures;
using MiPdf.Tests;

var failures = new List<string>();
void Check(string name, Func<bool> check)
{
    try
    {
        bool ok = check();
        Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {name}");
        if (!ok) failures.Add(name);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAILED {name}: {ex}");
        failures.Add(name);
    }
}

Console.WriteLine($"{(Type.GetType("Mono.Runtime") != null ? "Mono" : ".NET Framework")} {Environment.Version}");
foreach (var type in new[] { typeof(PdfDocument), typeof(PdfRenderer), typeof(PostScriptConverter) })
{
    var assembly = type.Assembly;
    string framework = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName ?? "?";
    string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
    Console.WriteLine($"{assembly.GetName().Name} {version} ({framework})");
    Check($"{assembly.GetName().Name} is the netstandard2.0 build", () => framework == ".NETStandard,Version=v2.0");
}

const string Text = "miPDFlib package test: Grüße";
byte[] pdf = Array.Empty<byte>();
Check("create", () =>
{
    using var doc = PdfDocument.Create();
    doc.Info.Title = "Package test";
    using (var canvas = doc.AddPage().GetCanvas()) canvas.DrawText(Text, PdfStandardFont.Helvetica, 14, 72, 700);
    pdf = doc.ToArray();
    return pdf.Length > 0;
});
Check("open and extract text", () =>
{
    using var doc = PdfDocument.Open(pdf);
    return doc.PageCount == 1 && doc.GetPage(1).ExtractText().Contains(Text);
});
Check("render", () =>
{
    using var doc = PdfDocument.Open(pdf);
    var page = doc.GetPage(1);
    var rendered = PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72 });
    var png = rendered.ToPng();
    bool dark = false;
    for (int i = 0; i < rendered.Rgba.Length && !dark; i += 4) dark = rendered.Rgba[i] < 128;
    return Math.Abs(rendered.Width - page.Width) <= 1 && Math.Abs(rendered.Height - page.Height) <= 1 && png.Length > 8 && png[1] == (byte)'P' && dark;
});
Check("PostScript", () =>
{
    using var doc = PostScriptConverter.ToPdf(Encoding.ASCII.GetBytes(
        "%!PS\n/Helvetica findfont 20 scalefont setfont 72 700 moveto (PostScript page) show showpage\n"));
    return doc.PageCount == 1 && doc.GetPage(1).ExtractText().Contains("PostScript page");
});
Check("encrypt with AES-256", () =>
{
    using var doc = PdfDocument.Open(pdf);
    doc.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = PdfEncryptionAlgorithm.Aes256 });
    var encrypted = doc.ToArray();
    using var reopened = PdfDocument.Open(encrypted, "user");
    return reopened.IsEncrypted && reopened.GetPage(1).ExtractText().Contains(Text);
});
Check("sign and validate", () =>
{
    using var certificate = Tools.SelfSigned("CN=miPDFlib package test");
    var signed = PdfSigner.Sign(pdf, new CertificateSigner(certificate), new PdfSignatureOptions { Reason = "Package test" });
    var signature = PdfSignatureValidator.Validate(signed).Single();
    return signature.IsIntegrityValid && signature.CoversWholeDocument;
});
Check("ZUGFeRD and PDF/A-3", () =>
{
    var xml = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "factur-x.xml"));
    var profile = FacturX.DetectProfile(xml) ?? throw new InvalidOperationException("no profile");
    string fontFile = new[] { @"C:\Windows\Fonts\arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists)
        ?? throw new InvalidOperationException("No font to embed: install arial.ttf or DejaVuSans.ttf (fonts-dejavu-core).");
    using var doc = PdfDocument.Create();
    doc.Info.Title = "Package test invoice";
    using (var canvas = doc.AddPage().GetCanvas()) canvas.DrawText("Invoice", PdfTrueTypeFont.FromFile(fontFile), 14, 72, 700);
    FacturX.Attach(doc, xml, profile);
    if (doc.CheckPdfA(PdfAConformance.PdfA3B).Any()) return false;
    using var reopened = PdfDocument.Open(doc.ToArray());
    return FacturX.GetProfile(reopened) == profile && FacturX.GetInvoiceXml(reopened) is { } embedded && embedded.SequenceEqual(xml);
});

Console.WriteLine(failures.Count == 0 ? "All checks passed." : $"{failures.Count} checks failed: {string.Join(", ", failures)}");
return failures.Count == 0 ? 0 : 1;
