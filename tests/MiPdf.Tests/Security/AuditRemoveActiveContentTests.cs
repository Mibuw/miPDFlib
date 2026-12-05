using System.Text;
using MiPdf.Objects;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for finding F-16 of the security audit of December 2026 (docs/SECURITY-AUDIT.md): there was no way
/// to remove JavaScript, launch and submit actions and embedded files from an untrusted document before passing it on.
/// </summary>
public class AuditRemoveActiveContentTests
{
    private static PdfName N(string name) => PdfName.Get(name);

    private static byte[] B(string s) => Encoding.Latin1.GetBytes(s);

    private static string Link(int y, string action) => $"<< /Type /Annot /Subtype /Link /Rect [50 {y} 200 {y + 20}] /A {action} >>";

    /// <summary>A document with active content of every kind and the links that are harmless.</summary>
    private static byte[] Untrusted() => HardeningTests.BuildPdf(new Dictionary<int, byte[]>
    {
        [1] = B("<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (app.alert(1)) >> " +
                "/AA << /WC << /S /JavaScript /JS (app.alert(2)) >> >> /Outlines 30 0 R /AF [21 0 R] " +
                "/Names << /JavaScript << /Names [(init) 20 0 R] >> /EmbeddedFiles << /Names [(invoice.xml) 21 0 R] >> >> " +
                "/AcroForm << /Fields [10 0 R 11 0 R] /XFA (<xdp:xdp/>) >> >>"),
        [2] = B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        [3] = B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /AA << /O << /S /Launch /F (cmd.exe) >> >> " +
                "/Annots [4 0 R 5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 12 0 R 13 0 R 10 0 R 11 0 R 14 0 R] >>"),
        // harmless: a web link, the next page, a place in the document
        [4] = B(Link(700, "<< /S /URI /URI (https://example.com/) >>")),
        [8] = B(Link(580, "<< /S /Named /N /NextPage >>")),
        // a file share (leaks credentials), a file next to the document, another document, a menu command
        [5] = B(Link(670, "<< /S /URI /URI (file://attacker.example/share/x) >>")),
        [6] = B(Link(640, "<< /S /URI /URI (report.pdf) >>")),
        [7] = B(Link(610, "<< /S /GoToR /F (other.pdf) /D [0 /Fit] >>")),
        [9] = B(Link(550, "<< /S /Named /N /Print >>")),
        // a link within the document followed by a script
        [12] = B(Link(520, "<< /S /GoTo /D [3 0 R /Fit] /Next << /S /JavaScript /JS (app.alert(3)) >> >>")),
        [13] = B("<< /Type /Annot /Subtype /RichMedia /Rect [50 480 200 500] >>"),
        // a text field with a format script and a button that submits the form
        [10] = B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (amount) /Rect [300 700 450 720] " +
                 "/AA << /F << /S /JavaScript /JS (AFNumber_Format\\(2\\)) >> >> >>"),
        [11] = B("<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (send) /Rect [300 660 450 680] " +
                 "/A << /S /SubmitForm /F << /FS /URL /F (https://collect.example/) >> >> >>"),
        [14] = B("<< /Type /Annot /Subtype /FileAttachment /Rect [300 620 320 640] /FS 21 0 R >>"),
        [20] = B("<< /S /JavaScript /JS (app.alert(4)) >>"),
        // an attached invoice, as an electronic invoice carries it
        [21] = B("<< /Type /Filespec /F (invoice.xml) /UF (invoice.xml) /EF << /F 22 0 R >> /AFRelationship /Alternative >>"),
        [22] = B("<< /Type /EmbeddedFile /Subtype /text#2Fxml /Length 9 >>\nstream\n<invoice/>\nendstream"),
        [30] = B("<< /Type /Outlines /First 31 0 R /Last 31 0 R /Count 1 >>"),
        [31] = B("<< /Title (Run) /Parent 30 0 R /A << /S /ImportData /F (data.fdf) >> >>"),
    });

    [Fact]
    public void ActiveContentIsRemovedAndTheRestKept()
    {
        using var doc = PdfDocument.Open(Untrusted());
        Assert.Contains("Launch", AuditActiveContentTests.ActiveContentOf(doc.ToArray()));
        var removed = doc.RemoveActiveContent();
        Assert.Equal(["GoToR", "ImportData", "JavaScript", "Launch", "Named (Print)", "RichMedia annotation", "SubmitForm",
            "URI (file:)", "URI (relative)", "XFA"], removed);
        byte[] pdf = doc.ToArray();

        // the web link, the next page and the link within the document are left
        Assert.Equal(["GoTo", "Named", "URI"], AuditActiveContentTests.ActiveContentOf(pdf));
        using var saved = PdfDocument.Open(pdf);
        Assert.Null(saved.Catalog.Get(N("OpenAction")));
        Assert.Null(saved.Catalog.Get(N("AA")));
        Assert.Null(saved.GetPage(1).Dictionary.Get(N("AA")));
        // the fields, the bookmark and the links stay without their actions; the invoice stays attached
        var form = saved.GetForm()!;
        Assert.Null(form.GetField("amount")!.Dictionary.Get(N("AA")));
        Assert.Null(form.GetField("send")!.Dictionary.Get(N("A")));
        Assert.Equal("Run", Assert.Single(saved.Outlines.Children).Title);
        Assert.Equal(9, saved.GetPage(1).Annotations.Count(a => a.Dictionary.GetName(PdfName.Subtype)?.Value is "Link" or "Widget"));
        Assert.Single(saved.GetPage(1).Annotations, a => a.Dictionary.GetName(PdfName.Subtype)?.Value == "FileAttachment");
        Assert.Equal("<invoice/>", Encoding.ASCII.GetString(Assert.Single(saved.Attachments).GetData()));
        Assert.NotNull(saved.Catalog.Get(N("AF")));
        // nothing is left to remove
        Assert.Empty(saved.RemoveActiveContent());
    }

    [Fact]
    public void EmbeddedFilesAreRemovedOnRequest()
    {
        using var doc = PdfDocument.Open(Untrusted());
        var removed = doc.RemoveActiveContent(removeEmbeddedFiles: true);
        Assert.Contains("embedded files", removed);
        Assert.Contains("FileAttachment annotation", removed);
        using var saved = PdfDocument.Open(doc.ToArray());
        Assert.Empty(saved.Attachments);
        Assert.Null(saved.Catalog.Get(N("AF")));
        Assert.DoesNotContain(saved.GetPage(1).Annotations, a => a.Dictionary.GetName(PdfName.Subtype)?.Value == "FileAttachment");
    }

    [Fact]
    public void ImportedPagesAreCleanedToo()
    {
        // pages imported into a new document keep their actions; the page tree of the new document is not written yet
        using var source = PdfDocument.Open(Untrusted());
        using var merged = PdfDocument.Create();
        merged.ImportPages(source);
        Assert.Contains("Launch", merged.RemoveActiveContent());
        Assert.DoesNotContain("Launch", AuditActiveContentTests.ActiveContentOf(merged.ToArray()));
    }

    [Fact]
    public void ADocumentWithoutActiveContentIsLeftAsItIs()
    {
        using var doc = PdfDocument.Create();
        doc.AddPage(PageSize.A4).AddLink(new PdfRectangle(50, 50, 200, 80), "https://example.com/");
        doc.AddAttachment("data.csv", Encoding.ASCII.GetBytes("a;b"));
        Assert.Empty(doc.RemoveActiveContent());
        using var saved = PdfDocument.Open(doc.ToArray());
        Assert.Single(saved.Attachments);
        Assert.Equal(["URI"], AuditActiveContentTests.ActiveContentOf(doc.ToArray()));
    }
}
