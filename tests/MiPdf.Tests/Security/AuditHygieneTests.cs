using System.Net;
using System.Text;
using MiPdf.Signatures;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for the hygiene findings of the security audit of December 2026 (F-17 to F-20,
/// docs/SECURITY-AUDIT.md): messages that carry text from a document, IPv6 addresses that carry an IPv4 address,
/// attachment names, and URIs and form options with characters outside ASCII.
/// </summary>
public class AuditHygieneTests
{
    private const string Backslash = "\\";

    /// <summary>A character as <see cref="LogText"/> writes it.</summary>
    private static string Escaped(int c) => Backslash + "u" + c.ToString("X4");

    private static byte[] B(string s) => Encoding.Latin1.GetBytes(s);

    // F-17

    [Fact]
    public void DiagnosticMessagesCannotStartANewLogLine()
    {
        // a font named "Missing", line break, "2026-12-04 ERROR forged log line", with a ToUnicode map that cannot be read
        var content = B("BT /F1 12 Tf 10 50 Td (Hello) Tj ET");
        var objects = new Dictionary<int, byte[]>
        {
            [1] = B("<< /Type /Catalog /Pages 2 0 R >>"),
            [2] = B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            [3] = B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>"),
            [4] = [.. B($"<< /Length {content.Length} >>\nstream\n"), .. content, .. B("\nendstream")],
            [5] = B("<< /Type /Font /Subtype /Type1 /BaseFont /Missing#0D#0A2026-12-04#20ERROR#20forged#20log#20line /ToUnicode 6 0 R >>"),
            [6] = B("<< /Filter /NoSuchDecode /Length 7 >>\nstream\ngarbage\nendstream"),
        };
        var reported = new List<PdfDiagnostic>();
        using var doc = PdfDocument.Open(HardeningTests.BuildPdf(objects), new PdfOpenOptions { OnDiagnostic = reported.Add });
        doc.GetPage(1).ExtractText();

        var diagnostic = Assert.Single(reported, d => d.Code == PdfDiagnosticCode.ToUnicodeDamaged);
        Assert.Contains("Missing" + Escaped(13) + Escaped(10) + "2026-12-04 ERROR forged log line", diagnostic.Message);
        Assert.DoesNotContain(diagnostic.ToString(), c => c is '\r' or '\n');
    }

    [Fact]
    public void ExceptionMessagesSignatureErrorsAndSummariesAreEscaped()
    {
        string forged = "name" + (char)13 + (char)10 + "ERROR forged " + (char)0x202E + "txt.exe" + (char)0x2028 + (char)0x2066;
        string escaped = "name" + Escaped(13) + Escaped(10) + "ERROR forged " + Escaped(0x202E) + "txt.exe" + Escaped(0x2028) + Escaped(0x2066);
        Assert.Equal(escaped, new PdfException(forged).Message);
        Assert.Equal(escaped + " (at offset 7)", new PdfParseException(forged, 7).Message);

        var result = new SignatureValidationResult { FieldName = forged, SubFilter = "ETSI.CAdES.detached", Errors = [forged] };
        Assert.Equal(escaped, Assert.Single(result.Errors));
        Assert.StartsWith(escaped + ": INDETERMINATE", result.ToString());   // not created by the validator

        // other text, including letters and symbols outside ASCII, is left as it is
        Assert.Equal("Größe – 10 € (ä)", new PdfException("Größe – 10 € (ä)").Message);
    }

    // F-18

    [Theory]
    [InlineData("64:ff9b::10.0.0.1", false)]                     // NAT64
    [InlineData("64:ff9b::169.254.169.254", false)]
    [InlineData("64:ff9b::8.8.8.8", true)]
    [InlineData("64:ff9b:1::10.0.0.1", false)]                   // local-use NAT64
    [InlineData("64:ff9b:1::8.8.8.8", false)]
    [InlineData("2002:0a00:0001::1", false)]                     // 6to4 of 10.0.0.1
    [InlineData("2002:7f00:0001::1", false)]                     // 6to4 of 127.0.0.1
    [InlineData("2002:a9fe:a9fe::1", false)]                     // 6to4 of 169.254.169.254
    [InlineData("2002:0808:0808::1", true)]                      // 6to4 of 8.8.8.8
    [InlineData("::10.0.0.1", false)]                            // IPv4-compatible
    [InlineData("::127.0.0.1", false)]
    [InlineData("::ffff:0:192.168.1.1", false)]                  // SIIT
    [InlineData("::ffff:127.0.0.1", false)]                      // IPv4-mapped
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2", false)]  // Teredo
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("2a00:1450:4001:80b::200e", true)]
    public void IPv6AddressesThatCarryAnIPv4AddressAreChecked(string address, bool expected) =>
        Assert.Equal(expected, SafeHttp.IsPublic(IPAddress.Parse(address)));

    // F-19

    [Fact]
    public void AttachmentNamesAreMadeSafeToSave()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.AddAttachment("../../.ssh/authorized_keys", [1, 2, 3]);
        doc.AddAttachment("invoice" + (char)0x202E + "fdp.exe", [4]);
        using var reopened = PdfDocument.Open(doc.ToArray());

        Assert.Equal(["authorized_keys", "invoice_fdp.exe"], reopened.Attachments.Select(a => a.SafeFileName).Order());
        Assert.Contains(reopened.Attachments, a => a.FileName == "../../.ssh/authorized_keys"); // as the document states it
        Assert.All(reopened.Attachments, a => Assert.DoesNotContain((char)0x202E, a.ToString()));
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts", "hosts")]
    [InlineData(@"..\..\evil.exe", "evil.exe")]
    [InlineData("..", "attachment")]
    [InlineData("", "attachment")]
    [InlineData("dir/", "attachment")]
    [InlineData(" .profile. ", "profile")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("com1 .tar.gz", "_com1 .tar.gz")]
    [InlineData("console.txt", "console.txt")]
    [InlineData("a<b>c:d\"e|f?g*h.txt", "a_b_c_d_e_f_g_h.txt")]
    [InlineData("data.xml:hidden", "data.xml_hidden")]
    [InlineData("Größe 10 €.pdf", "Größe 10 €.pdf")]
    public void FileNamesAreMadeSafe(string name, string expected) =>
        Assert.Equal(expected, PdfAttachment.MakeSafeFileName(name));

    [Fact]
    public void FileNamesLoseControlAndDirectionCharactersAndAreShortened()
    {
        Assert.Equal("a_b_c.txt", PdfAttachment.MakeSafeFileName("a" + (char)10 + "b" + (char)0x2066 + "c.txt"));
        Assert.Equal("a_b.txt", PdfAttachment.MakeSafeFileName("a" + (char)0xD800 + "b.txt")); // a lone surrogate
        string emoji = char.ConvertFromUtf32(0x1F600);
        Assert.Equal("a" + emoji + ".txt", PdfAttachment.MakeSafeFileName("a" + emoji + ".txt"));

        string ascii = PdfAttachment.MakeSafeFileName(new string('a', 300) + ".pdf");
        Assert.Equal(255, ascii.Length);
        Assert.EndsWith(".pdf", ascii);
        foreach (var name in new[] { new string('ä', 200) + ".pdf", string.Concat(Enumerable.Repeat(emoji, 100)) + ".pdf" })
        {
            string shortened = PdfAttachment.MakeSafeFileName(name);
            Assert.InRange(Encoding.UTF8.GetByteCount(shortened), 240, 255);
            Assert.EndsWith(".pdf", shortened);
            Assert.Equal(shortened, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(shortened))); // no surrogate pair split
        }
    }

    // F-20

    [Fact]
    public void LinkUrisArePercentEncoded()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var link = page.AddLink(new PdfRectangle(10, 10, 100, 30), "https://example.com/Größe 10?q=ä&r=%41#x");
        Assert.Equal("https://example.com/Gr%C3%B6%C3%9Fe%2010?q=%C3%A4&r=%41#x", link.Uri);
        var lone = page.AddLink(new PdfRectangle(10, 40, 100, 60), "https://example.com/" + (char)0xD800);
        Assert.Equal("https://example.com/%EF%BF%BD", lone.Uri);

        using var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal(link.Uri, reopened.GetPage(1).Annotations.First().Uri);
    }

    [Fact]
    public void ComboBoxOptionsWithALoneSurrogateAreKept()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var form = doc.GetOrCreateForm();
        string option = "A" + (char)0xD800 + "B", stored = "A" + (char)0xFFFD + "B";
        var combo = form.AddComboBox(page, "choice", new PdfRectangle(100, 480, 250, 498), ["X", option], option);
        Assert.Equal(["X", stored], combo.Options.Select(o => o.Display));
        Assert.Equal(stored, combo.Value);
        var text = form.AddTextField(page, "text", new PdfRectangle(100, 440, 250, 458), option);
        Assert.Equal(stored, text.Value);

        using var reopened = PdfDocument.Open(doc.ToArray());
        var field = Assert.IsType<MiPdf.Forms.PdfChoiceField>(reopened.GetForm()!.GetField("choice"));
        Assert.Equal(["X", stored], field.Options.Select(o => o.Display));
        Assert.Equal(stored, field.Value);
        Assert.Equal(stored, reopened.GetForm()!.GetField("text")!.Value);
    }
}
