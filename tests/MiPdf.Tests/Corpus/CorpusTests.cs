using System.Text;
using System.Text.Json;
using MiPdf.Objects;
using MiPdf.Rendering;

namespace MiPdf.Tests.Corpus;

/// <summary>
/// The regression corpus (see README.md in this folder): PDF files that corpus.py writes byte by byte, without
/// miPDFlib, sorted by feature, each with a JSON file of what is expected of it – what corpus.py put into the file,
/// with its text confirmed by Ghostscript and pdftotext and its pages rendered by Ghostscript. Every file is opened,
/// read, rendered and saved again, and compared with its expectations.
/// </summary>
public class CorpusTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Corpus");

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The most the mean gray of a cell of the grid may differ from that of Ghostscript (of 255).</summary>
    private const int GridTolerance = 12;

    public static IEnumerable<object[]> Files() =>
        Directory.EnumerateFiles(Folder, "*.pdf", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .Select(f => new object[] { f });

    [Fact]
    public void EveryFileHasItsExpectations()
    {
        var pdfs = Directory.EnumerateFiles(Folder, "*.pdf", SearchOption.AllDirectories).Select(f => Path.ChangeExtension(f, null)).ToHashSet();
        var jsons = Directory.EnumerateFiles(Folder, "*.json", SearchOption.AllDirectories).Select(f => Path.ChangeExtension(f, null)).ToHashSet();
        Assert.True(pdfs.Count >= 36, $"{pdfs.Count} files");
        Assert.Empty(pdfs.Except(jsons));
        Assert.Empty(jsons.Except(pdfs));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void FilesAreReadAsExpected(string file)
    {
        var (data, expected) = Load(file);
        if (expected.Password != null)
            Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(data));
        using var document = PdfDocument.Open(data, expected.Password);
        AssertPages(document, expected.Pages);

        if (expected.Title != null) Assert.Equal(expected.Title, document.Info.Title);
        if (expected.MetadataText != null) Assert.Contains(expected.MetadataText, Encoding.UTF8.GetString(document.GetXmpMetadata() ?? []));
        if (expected.Outlines != null)
            Assert.Equal(expected.Outlines.Select(o => o with { Open = null }), Outlines(document.Outlines, 0));
        foreach (var outline in expected.Outlines?.Where(o => o.Open != null) ?? [])
            Assert.Equal(outline.Open, Find(document.Outlines, outline.Title)!.IsOpen);
        if (expected.Links != null) Assert.Equal(expected.Links, Links(document));
        if (expected.Fields != null)
        {
            var form = document.GetForm();
            Assert.NotNull(form);
            Assert.Equal(expected.Fields, form.Fields.Select(f => new ExpectedField(f.FullName, f.Value)));
        }
        if (expected.Attachments != null)
        {
            // embedded files encrypted apart (/EFF) need their password; the rest of the document does not
            Assert.Equal(expected.EmbeddedFilesPassword != null, document.EmbeddedFilesNeedPassword);
            if (expected.EmbeddedFilesPassword == null) AssertAttachments(document, expected.Attachments);
            else
            {
                Assert.Equal(expected.Attachments.Select(a => a.Name), document.Attachments.Select(a => a.Name));
                Assert.All(document.Attachments, a => Assert.Throws<PdfPasswordException>(() => a.GetData()));
                using var withPassword = PdfDocument.Open(data, expected.EmbeddedFilesPassword);
                Assert.False(withPassword.EmbeddedFilesNeedPassword);
                AssertAttachments(withPassword, expected.Attachments);
            }
        }

        // damaged files are reported as such, others not
        var warnings = document.Diagnostics.Where(d => d.Severity >= PdfDiagnosticSeverity.Warning).ToList();
        if (expected.Damaged) Assert.NotEmpty(warnings);
        else Assert.True(warnings.Count == 0, string.Join("\n", warnings));

        // the versions before incremental updates are the starts of the file
        foreach (var version in expected.Versions ?? [])
        {
            using var before = PdfDocument.Open(data.AsSpan(0, version.Length).ToArray(), expected.Password);
            Assert.Equal(version.Pages.Select(p => p.Text), before.Pages.Select(p => Normalize(p.ExtractText())));
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void FilesOpenWithTheOwnerPassword(string file)
    {
        var (data, expected) = Load(file);
        if (expected.OwnerPassword == null) return;
        using var document = PdfDocument.Open(data, expected.OwnerPassword);
        AssertPages(document, expected.Pages);
        Assert.Equal(expected.Title, document.Info.Title);
        Assert.True(document.IsOwnerAccess);
        if (expected.Attachments != null) AssertAttachments(document, expected.Attachments);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void PagesAreRenderedAsGhostscriptRendersThem(string file)
    {
        var (data, expected) = Load(file);
        using var document = PdfDocument.Open(data, expected.Password);
        var differences = new List<string>();
        for (int i = 0; i < expected.Pages.Length; i++)
        {
            if (expected.Pages[i].Grid is not { } grid) continue;
            var rendered = Render(document.GetPage(i + 1));
            Assert.Equal((grid.Width, grid.Height), (rendered.Width, rendered.Height));
            var cells = GrayGrid(rendered);
            for (int y = 0; y < GridSize; y++)
                for (int x = 0; x < GridSize; x++)
                {
                    int reference = Convert.ToInt32(grid.Rows[y].Substring(2 * x, 2), 16);
                    if (Math.Abs(cells[y, x] - reference) > GridTolerance)
                        differences.Add($"page {i + 1}, cell ({x}, {y}): {cells[y, x]}, Ghostscript {reference}");
                }
        }
        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void FilesSavedAgainAreReadAndRenderedAsBefore(string file)
    {
        var (data, expected) = Load(file);
        // a document saved completely is encrypted again: with the password of its embedded files if they need one
        string? password = expected.Password ?? expected.EmbeddedFilesPassword;
        using var document = PdfDocument.Open(data, password);
        var renders = document.Pages.Select(p => Render(p).Rgba).ToList();
        using var saved = new MemoryStream();
        document.Save(saved);
        using var again = PdfDocument.Open(saved.ToArray(), password);
        AssertPages(again, expected.Pages);
        if (expected.Attachments != null) AssertAttachments(again, expected.Attachments);
        if (expected.EmbeddedFilesPassword != null)
        {
            using var withoutPassword = PdfDocument.Open(saved.ToArray());
            Assert.True(withoutPassword.EmbeddedFilesNeedPassword);
            AssertPages(withoutPassword, expected.Pages);
        }
        for (int i = 0; i < renders.Count; i++)
            Assert.True(renders[i].AsSpan().SequenceEqual(Render(again.GetPage(i + 1)).Rgba), $"page {i + 1} is rendered otherwise");
    }

    // ---- expectations ----

    private sealed record Expectations(
        string Description, string[] Features, string Producer, string? Password, string? OwnerPassword, bool Damaged,
        string? Title, string? MetadataText, ExpectedPage[] Pages, ExpectedOutline[]? Outlines, ExpectedLink[]? Links,
        ExpectedField[]? Fields, ExpectedVersion[]? Versions, ExpectedAttachment[]? Attachments, string? EmbeddedFilesPassword);

    private sealed record ExpectedAttachment(string Name, string Text);

    private sealed record ExpectedPage(double[] MediaBox, double[]? CropBox, int Rotation, string? Text, ExpectedGrid? Grid);

    private sealed record ExpectedGrid(int Width, int Height, string[] Rows);

    private sealed record ExpectedOutline(string Title, int Level, int? Page, bool? Open);

    private sealed record ExpectedLink(int Page, int? TargetPage, string? Uri);

    private sealed record ExpectedField(string Name, string? Value);

    private sealed record ExpectedVersion(int Length, ExpectedPage[] Pages);

    private static (byte[] Data, Expectations Expected) Load(string file)
    {
        var path = Path.Combine(Folder, file);
        var expected = JsonSerializer.Deserialize<Expectations>(File.ReadAllText(Path.ChangeExtension(path, ".json")), JsonOptions)!;
        return (File.ReadAllBytes(path), expected);
    }

    private static void AssertAttachments(PdfDocument document, ExpectedAttachment[] attachments) =>
        Assert.Equal(attachments, document.Attachments.Select(a => new ExpectedAttachment(a.Name, Encoding.UTF8.GetString(a.GetData()))));

    private static void AssertPages(PdfDocument document, ExpectedPage[] pages)
    {
        Assert.Equal(pages.Length, document.PageCount);
        for (int i = 0; i < pages.Length; i++)
        {
            var page = document.GetPage(i + 1);
            var expected = pages[i];
            Assert.Equal(Rectangle(expected.MediaBox), page.MediaBox);
            Assert.Equal(Rectangle(expected.CropBox ?? expected.MediaBox), page.CropBox);
            Assert.Equal(expected.Rotation, page.Rotation);
            if (expected.Text != null) Assert.Equal(expected.Text, Normalize(page.ExtractText()));
        }
    }

    private static PdfRectangle Rectangle(double[] box) => new(box[0], box[1], box[2], box[3]);

    /// <summary>Text as corpus.py compares it: NFC, with runs of white space as one space.</summary>
    private static string Normalize(string text) =>
        string.Join(' ', text.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static IEnumerable<ExpectedOutline> Outlines(PdfOutline parent, int level) =>
        parent.Children.SelectMany(o => Outlines(o, level + 1).Prepend(new ExpectedOutline(o.Title, level, o.PageNumber, null)));

    private static PdfOutline? Find(PdfOutline parent, string title) =>
        parent.Children.Select(o => o.Title == title ? o : Find(o, title)).FirstOrDefault(o => o != null);

    private static IEnumerable<ExpectedLink> Links(PdfDocument document) =>
        document.Pages.SelectMany((page, i) => page.Annotations.Where(a => a.Subtype == "Link").Select(a => new ExpectedLink(
            i + 1,
            document.ResolveDestinationPage(a.Dictionary.Get(PdfName.Dest) ?? a.Dictionary.GetDictionary(PdfName.Get("A"))?.Get(PdfName.Get("D"))),
            a.Uri)));

    // ---- rendering ----

    /// <summary>The grid of corpus.py: 8 x 8 cells of the mean gray (0.3 R + 0.59 G + 0.11 B) of a page at 36 dpi.</summary>
    private const int GridSize = 8;

    private static RenderedPage Render(PdfPage page) =>
        PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 36, Timeout = TestHelpers.Seconds(60) });

    private static int[,] GrayGrid(RenderedPage page)
    {
        var cells = new int[GridSize, GridSize];
        for (int gy = 0; gy < GridSize; gy++)
            for (int gx = 0; gx < GridSize; gx++)
            {
                int x0 = gx * page.Width / GridSize, x1 = (gx + 1) * page.Width / GridSize;
                int y0 = gy * page.Height / GridSize, y1 = (gy + 1) * page.Height / GridSize;
                double total = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int p = (y * page.Width + x) * 4;
                        total += 0.3 * page.Rgba[p] + 0.59 * page.Rgba[p + 1] + 0.11 * page.Rgba[p + 2];
                    }
                cells[gy, gx] = (int)Math.Round(total / ((x1 - x0) * (y1 - y0)));
            }
        return cells;
    }
}
