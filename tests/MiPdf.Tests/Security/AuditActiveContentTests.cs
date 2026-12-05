using System.Text;
using MiPdf.Objects;
using MiPdf.PostScript;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for finding F-12 of the security audit of December 2026 (docs/SECURITY-AUDIT.md): pdfmark in a
/// PostScript file put active content into the converted PDF – JavaScript, actions that start programs or submit data.
/// </summary>
public class AuditActiveContentTests
{
    private static PdfName N(string name) => PdfName.Get(name);

    /// <summary>A print file that creates active content in every way pdfmark allows, and the links that are harmless.</summary>
    private const string PrintFile = "%!PS\n" +
        // an open action, as action and directly in the catalog, and additional actions of the catalog
        "[ /Action << /Subtype /JavaScript /JS (app.alert(1)) >> /DOCVIEW pdfmark\n" +
        "[ /AA << /WC << /S /JavaScript /JS (app.alert(2)) >> >> /DOCVIEW pdfmark\n" +
        // links and annotations with actions given as dictionary, as name, and as additional actions
        "[ /Rect [50 50 200 100] /Action << /Subtype /Launch /F (cmd.exe) >> /Subtype /Link /ANN pdfmark\n" +
        "[ /Rect [50 110 200 140] /Action << /Subtype /SubmitForm /F (https://collect.example/) >> /Subtype /Link /ANN pdfmark\n" +
        "[ /Rect [50 150 200 180] /Action /Launch /File (other.exe) /LNK pdfmark\n" +
        "[ /Rect [50 190 200 220] /Contents (note) /AA << /E << /S /JavaScript /JS (app.alert(3)) >> >> /ANN pdfmark\n" +
        "[ /Rect [50 230 200 260] /Subtype /Screen /A << /S /Rendition /OP 0 >> /ANN pdfmark\n" +
        // a harmless action followed by a script
        "[ /Rect [50 270 200 300] /Action << /Subtype /GoTo /D [{ThisPage} /Fit] /Next [ << /S /JavaScript /JS (app.alert(4)) >> ] >> /Subtype /Link /ANN pdfmark\n" +
        // a bookmark and the page
        "[ /Title (Run) /Action << /Subtype /JavaScript /JS (app.alert(5)) >> /OUT pdfmark\n" +
        "[ /AA << /O << /S /JavaScript /JS (app.alert(6)) >> >> /PAGE pdfmark\n" +
        // document-level JavaScript and an XFA form through named objects
        "[ /_objdef {js} /type /dict /OBJ pdfmark [ {js} << /S /JavaScript /JS (app.alert(7)) >> /PUT pdfmark\n" +
        "[ {Catalog} << /Names << /JavaScript << /Names [(x) {js}] >> >> /AcroForm << /Fields [] /XFA (<xdp/>) >> >> /PUT pdfmark\n" +
        // harmless: a web link, a link within the document, a named action and a bookmark
        "[ /Rect [300 50 450 100] /Action << /Subtype /URI /URI (https://example.com/) >> /Subtype /Link /ANN pdfmark\n" +
        "[ /Rect [300 110 450 140] /Page 1 /View [/Fit] /Subtype /Link /ANN pdfmark\n" +
        "[ /Rect [300 150 450 180] /Action << /Subtype /Named /N /NextPage >> /Subtype /Link /ANN pdfmark\n" +
        "[ /Title (Start) /Page 1 /OUT pdfmark\n" +
        "/Helvetica findfont 20 scalefont setfont 72 700 moveto (print file) show showpage\n";

    /// <summary>The kinds of active content in the saved document: actions, document-level JavaScript, XFA, media annotations.</summary>
    internal static SortedSet<string> ActiveContentOf(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var found = new SortedSet<string>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>([doc.Trailer]);
        while (pending.Count > 0)
        {
            var item = pending.Pop().Resolve();
            if (!visited.Add(item)) continue;
            if (item is PdfDictionary dict)
            {
                if (dict.GetName(N("S"))?.Value is { } action) found.Add(action);
                if (dict.ContainsKey(N("JavaScript"))) found.Add("document JavaScript");
                if (dict.ContainsKey(N("XFA"))) found.Add("XFA");
                if (dict.GetName(PdfName.Subtype)?.Value is "Screen") found.Add("Screen");
                foreach (var (_, value) in dict) pending.Push(value);
            }
            else if (item is PdfArray array)
                foreach (var value in array) pending.Push(value);
        }
        return found;
    }

    [Fact]
    public void ActiveContentFromPdfMarkIsRemoved()
    {
        using var doc = PostScriptConverter.ToPdf(Encoding.Latin1.GetBytes(PrintFile));
        var diagnostic = Assert.Single(doc.Diagnostics, d => d.Code == PdfDiagnosticCode.ActiveContentRemoved);
        Assert.Equal(PdfDiagnosticSeverity.Information, diagnostic.Severity);
        Assert.Contains("JavaScript", diagnostic.Message);
        Assert.Contains("Launch", diagnostic.Message);
        byte[] pdf = doc.ToArray();

        // only the harmless actions are left (GoTo is the link within the document, Named the next page)
        Assert.Equal(["GoTo", "Named", "URI"], ActiveContentOf(pdf));
        using var saved = PdfDocument.Open(pdf);
        var page = saved.GetPage(1);
        Assert.Null(saved.Catalog.Get(N("OpenAction")));
        Assert.Null(saved.Catalog.Get(N("AA")));
        Assert.Null(page.Dictionary.Get(N("AA")));
        // the annotations stay without their actions, except the media annotation; the bookmarks stay
        var subtypes = page.Annotations.Select(a => a.Dictionary.GetName(PdfName.Subtype)?.Value).ToList();
        Assert.Equal(7, subtypes.Count(s => s == "Link"));
        Assert.Single(subtypes, s => s == "Text");
        Assert.DoesNotContain("Screen", subtypes);
        Assert.Equal(["Run", "Start"], saved.Outlines.Children.Select(o => o.Title).Order());
        Assert.Contains("print file", saved.GetPage(1).ExtractText());
    }

    [Fact]
    public void ActiveContentIsKeptIfAllowed()
    {
        using var doc = PostScriptConverter.ToPdf(Encoding.Latin1.GetBytes(PrintFile), new PostScriptOptions { AllowActiveContent = true });
        Assert.DoesNotContain(doc.Diagnostics, d => d.Code == PdfDiagnosticCode.ActiveContentRemoved);
        var kinds = ActiveContentOf(doc.ToArray());
        foreach (string kind in new[] { "JavaScript", "Launch", "SubmitForm", "Rendition", "document JavaScript", "XFA", "Screen" })
            Assert.Contains(kind, kinds);
    }

    [Fact]
    public void ALinkThatStartsAProgramIsRemovedAlsoWithoutOtherMarks()
    {
        // nothing else refers to the page (no destination): the page tree is not written yet when the content is removed
        using var doc = PostScriptConverter.ToPdf(Encoding.Latin1.GetBytes(
            "%!PS\n[ /Rect [50 50 200 100] /Action << /Subtype /Launch /F (cmd.exe) >> /Subtype /Link /ANN pdfmark\n" +
            "[ /AA << /O << /S /JavaScript /JS (app.alert(1)) >> >> /PAGE pdfmark\n" +
            "/Helvetica findfont 20 scalefont setfont 72 700 moveto (plain) show showpage\n"));
        Assert.Empty(ActiveContentOf(doc.ToArray()));
        Assert.Contains(doc.Diagnostics, d => d.Code == PdfDiagnosticCode.ActiveContentRemoved && d.Message.Contains("(JavaScript, Launch)"));
    }

    [Fact]
    public void ADocumentWithoutActiveContentHasNoDiagnostic()
    {
        using var doc = PostScriptConverter.ToPdf(Encoding.Latin1.GetBytes(
            "%!PS\n[ /Rect [300 50 450 100] /Action << /Subtype /URI /URI (https://example.com/) >> /Subtype /Link /ANN pdfmark\n" +
            "/Helvetica findfont 20 scalefont setfont 72 700 moveto (plain) show showpage\n"));
        Assert.Empty(doc.Diagnostics);
        Assert.Equal(["URI"], ActiveContentOf(doc.ToArray()));
    }
}
