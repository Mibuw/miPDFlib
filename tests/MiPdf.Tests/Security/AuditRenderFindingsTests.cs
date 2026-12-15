using System.Diagnostics;
using System.Text;
using MiPdf.Rendering;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for the rendering findings F-09 and F-10 of the security audit of December 2026
/// (docs/SECURITY-AUDIT.md): pages of a few kilobytes that need gigabytes of memory or hours to render. The memory a
/// test allocates is measured on its own thread; rendering a page does not use other threads.
/// </summary>
public class AuditRenderFindingsTests
{
    private const long MB = 1024 * 1024;

    private static byte[] B(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>A document of one square page; objects 1 to 3 are the catalog, the page tree and the page.</summary>
    private sealed class RawPdf
    {
        private readonly Dictionary<int, byte[]> _objects = new();

        /// <summary>Adds a dictionary, or a stream if <paramref name="content"/> is given; returns its number.</summary>
        public int Add(string entries, string? content = null) => Add(entries, content == null ? null : B(content));

        public int Add(string entries, byte[]? content)
        {
            int number = _objects.Count + 4;
            _objects[number] = content == null
                ? B($"<< {entries} >>")
                : [.. B($"<< {entries} /Length {content.Length} >>\nstream\n"), .. content, .. B("\nendstream")];
            return number;
        }

        public PdfDocument Page(double size, string resources, string content, List<PdfDiagnostic> reported)
        {
            int contents = Add("", content);
            _objects[1] = B("<< /Type /Catalog /Pages 2 0 R >>");
            _objects[2] = B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            _objects[3] = B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size} {size}] /Resources << {resources} >> /Contents {contents} 0 R >>");
            return PdfDocument.Open(HardeningTests.BuildPdf(_objects), new PdfOpenOptions { OnDiagnostic = reported.Add });
        }
    }

    /// <summary>
    /// Renders the page at 72 dpi; returns it and the memory allocated meanwhile. The time limit is scaled, as the
    /// instrumented code of the coverage run fills the masks many times slower.
    /// </summary>
    private static (RenderedPage Page, long Allocated) Render(PdfDocument doc, long memoryLimit)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var page = PdfRenderer.Render(doc.GetPage(1), new PdfRenderOptions { Dpi = 72, MemoryLimit = memoryLimit, Timeout = TestHelpers.Seconds(60) });
        return (page, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static (byte R, byte G, byte B) Pixel(RenderedPage page, int x, int y)
    {
        int i = (y * page.Width + x) * 4;
        return (page.Rgba[i], page.Rgba[i + 1], page.Rgba[i + 2]);
    }

    /// <summary>The red square at the bottom left that the documents below paint within all their levels.</summary>
    private static void AssertRedSquare(RenderedPage page) => Assert.Equal(((byte)255, (byte)0, (byte)0), Pixel(page, 50, page.Height - 50));

    [Fact]
    public void NestedTransparencyGroupsStayWithinTheMemoryLimit()
    {
        // F-09: eight transparency groups within each other, each the size of the page; each needs a picture of its
        // own (here 16 MB) while the groups around it are still open
        var pdf = new RawPdf();
        int gs = pdf.Add("/Type /ExtGState /ca 0.9");
        int inner = pdf.Add("/Type /XObject /Subtype /Form /BBox [0 0 2000 2000] /Group << /S /Transparency >>", "1 0 0 rg 0 0 100 100 re f");
        for (int i = 0; i < 7; i++)
            inner = pdf.Add($"/Type /XObject /Subtype /Form /BBox [0 0 2000 2000] /Group << /S /Transparency >> /Resources << /XObject << /G {inner} 0 R >> /ExtGState << /A {gs} 0 R >> >>", "/A gs /G Do");
        var reported = new List<PdfDiagnostic>();
        using var doc = pdf.Page(2000, $"/XObject << /G {inner} 0 R >> /ExtGState << /A {gs} 0 R >>", "/A gs /G Do", reported);

        var (page, allocated) = Render(doc, 64 * MB);
        Assert.True(PdfRenderer.LastBudget!.Peak <= 64 * MB, $"{PdfRenderer.LastBudget.Peak / MB} MB reserved");
        // the page, its RGBA copy, and the groups that fit; without the limit more than 8 x 16 MB
        Assert.True(allocated < 112 * MB, $"{allocated / MB} MB allocated");
        Assert.Contains(reported, d => d.Code == PdfDiagnosticCode.MemoryLimit);
        // the inner groups are drawn directly on the page: the square is still there, a little lighter
        var (r, g, b) = Pixel(page, 50, page.Height - 50);
        Assert.True(r == 255 && g < 255 && g == b, $"{r} {g} {b}");
    }

    [Fact]
    public void NestedClipsStayWithinTheMemoryLimit()
    {
        // F-09: 200 clipping paths within each other that are not rectangles; each needs a mask over the page (1 MB)
        var content = new StringBuilder();
        for (int i = 0; i < 200; i++) content.Append($"q 0 0 m 1000 {i * 0.01} l 1000 1000 l {i * 0.01} 1000 l h W n\n");
        content.Append("1 0 0 rg 0 0 100 100 re f\n").Append(string.Concat(Enumerable.Repeat("Q\n", 200)));
        var reported = new List<PdfDiagnostic>();
        using var doc = new RawPdf().Page(1000, "", content.ToString(), reported);

        var (page, allocated) = Render(doc, 32 * MB);
        Assert.True(PdfRenderer.LastBudget!.Peak <= 32 * MB, $"{PdfRenderer.LastBudget.Peak / MB} MB reserved");
        // without the limit 200 MB of masks
        Assert.True(allocated < 80 * MB, $"{allocated / MB} MB allocated");
        Assert.Contains(reported, d => d.Code == PdfDiagnosticCode.MemoryLimit);
        AssertRedSquare(page);
    }

    [Fact]
    public void ClipsThatAreRectanglesNeedNoMask()
    {
        // the same number of clips as rectangles on whole pixels: no memory beyond the page, nothing reduced
        var content = new StringBuilder();
        for (int i = 0; i < 200; i++) content.Append($"q {i % 10} {i % 10} {1000 - i % 10} 990 re W n\n");
        content.Append("1 0 0 rg 0 0 100 100 re f\n").Append(string.Concat(Enumerable.Repeat("Q\n", 200)));
        var reported = new List<PdfDiagnostic>();
        using var doc = new RawPdf().Page(1000, "", content.ToString(), reported);

        Render(doc, 8 * MB);
        Assert.Equal(1000L * 1000 * 4, PdfRenderer.LastBudget!.Peak);
        Assert.Empty(reported);
    }

    [Fact]
    public void NestedSoftMasksStayWithinTheMemoryLimit()
    {
        // F-09: 100 soft masks within each other, each its own; each needs the group it is made of (4 MB) and the
        // mask (1 MB) while the levels around it hold theirs
        var pdf = new RawPdf();
        int group = pdf.Add("/Type /XObject /Subtype /Form /BBox [0 0 1000 1000] /Group << /S /Transparency >>", "1 g 0 0 1000 1000 re f");
        var states = new StringBuilder();
        var content = new StringBuilder();
        for (int i = 0; i < 100; i++)
        {
            states.Append($"/M{i} {pdf.Add($"/Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G {group} 0 R /BC [{i * 0.001}] >>")} 0 R ");
            content.Append($"q /M{i} gs\n");
        }
        content.Append("1 0 0 rg 0 0 100 100 re f\n").Append(string.Concat(Enumerable.Repeat("Q\n", 100)));
        var reported = new List<PdfDiagnostic>();
        using var doc = pdf.Page(1000, $"/ExtGState << {states} >>", content.ToString(), reported);

        var (page, allocated) = Render(doc, 32 * MB);
        Assert.True(PdfRenderer.LastBudget!.Peak <= 32 * MB, $"{PdfRenderer.LastBudget.Peak / MB} MB reserved");
        // without the limit 100 x 5 MB
        Assert.True(allocated < 200 * MB, $"{allocated / MB} MB allocated");
        Assert.Contains(reported, d => d.Code == PdfDiagnosticCode.MemoryLimit);
        AssertRedSquare(page);
    }

    [Fact]
    public void APageLargerThanTheMemoryLimitIsNotRendered()
    {
        var reported = new List<PdfDiagnostic>();
        using var doc = new RawPdf().Page(1000, "", "1 0 0 rg 0 0 100 100 re f", reported);
        var ex = Assert.Throws<PdfException>(() => Render(doc, 2 * MB));
        Assert.Contains("PdfRenderOptions.MemoryLimit", ex.Message);
        // the same page within the limit
        AssertRedSquare(Render(doc, 4 * MB).Page);
        Assert.Throws<ArgumentOutOfRangeException>(() => Render(doc, 0));
    }

    [Fact]
    public void TimeAndMemoryAreLimitedByDefault()
    {
        var options = new PdfRenderOptions();
        Assert.Equal(TimeSpan.FromSeconds(60), options.Timeout);
        Assert.Equal(1L << 30, options.MemoryLimit);
        // no limits: the page is rendered as with them
        var reported = new List<PdfDiagnostic>();
        using var doc = new RawPdf().Page(100, "", "1 0 0 rg 0 0 100 100 re f", reported);
        var page = PdfRenderer.Render(doc.GetPage(1), new PdfRenderOptions { Timeout = null, MemoryLimit = null });
        Assert.Equal(PdfRenderer.Render(doc.GetPage(1)).Rgba, page.Rgba);
    }

    [Fact]
    public void TheMemoryOfAPageIsReleasedWhenItIsDone()
    {
        // pattern cells, soft masks and images are kept while the page is rendered: afterwards only the page is left
        var pdf = new RawPdf();
        int pattern = pdf.Add("/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /Resources << >>", "0 0 1 rg 0 0 10 10 re f");
        int group = pdf.Add("/Type /XObject /Subtype /Form /BBox [0 0 200 200] /Group << /S /Transparency >>", "0.5 g 0 0 200 200 re f");
        int mask = pdf.Add($"/Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G {group} 0 R >>");
        int image = pdf.Add("/Type /XObject /Subtype /Image /Width 10 /Height 10 /ColorSpace /DeviceRGB /BitsPerComponent 8",
            Enumerable.Repeat((byte)200, 300).ToArray());
        var reported = new List<PdfDiagnostic>();
        using var doc = pdf.Page(200, $"/Pattern << /P {pattern} 0 R >> /ExtGState << /M {mask} 0 R >> /XObject << /I {image} 0 R >>",
            "q /Pattern cs /P scn 0 0 100 100 re f Q q /M gs 1 0 0 rg 100 100 50 50 re f Q q 50 0 0 50 120 20 cm /I Do Q /I Do", reported);

        Render(doc, 64 * MB);
        Assert.True(PdfRenderer.LastBudget!.Peak > 200L * 200 * 4);
        Assert.Equal(200L * 200 * 4, PdfRenderer.LastBudget.Used);
        Assert.Empty(reported);
    }

    /// <summary>Tiling patterns whose cells paint the next pattern, each cell with <paramref name="fills"/> fills.</summary>
    private static PdfDocument PatternsWithinPatterns(int levels, int fills, List<PdfDiagnostic> reported)
    {
        var pdf = new RawPdf();
        const string Tiling = "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20";
        int previous = pdf.Add($"{Tiling} /Resources << >>", "0 0 10 10 re f");
        string draws = string.Concat(Enumerable.Range(0, fills).Select(i => $"{i} {i} 20 20 re f "));
        for (int i = 1; i < levels; i++)
            previous = pdf.Add($"{Tiling} /Resources << /Pattern << /P {previous} 0 R >> >>", "/Pattern cs /P scn " + draws);
        return pdf.Page(300, $"/Pattern << /P {previous} 0 R >>", "/Pattern cs /P scn 0 0 300 300 re f", reported);
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(6, 4)]
    public void PatternsWithinPatternsAreDrawnQuickly(int levels, int fills)
    {
        // F-10: each cell of a pattern paints the cells of the next one; 16 levels took hours
        var reported = new List<PdfDiagnostic>();
        using var doc = PatternsWithinPatterns(levels, fills, reported);
        var clock = Stopwatch.StartNew();
        PdfRenderer.Render(doc.GetPage(1), new PdfRenderOptions { Dpi = 72, Timeout = TestHelpers.Seconds(20) });
        Assert.True(clock.Elapsed < TestHelpers.Seconds(10), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.Contains(reported, d => d.Code == PdfDiagnosticCode.NestingTooDeep);
    }

    [Fact]
    public void APatternWithinAPatternIsDrawn()
    {
        // within the limits nothing is left out: the innermost pattern paints black squares
        var reported = new List<PdfDiagnostic>();
        using var doc = PatternsWithinPatterns(3, 1, reported);
        var page = PdfRenderer.Render(doc.GetPage(1), new PdfRenderOptions { Dpi = 72 });
        Assert.Empty(reported);
        Assert.Equal(((byte)0, (byte)0, (byte)0), Pixel(page, 5, page.Height - 5));
        Assert.Equal(((byte)255, (byte)255, (byte)255), Pixel(page, 15, page.Height - 15));
    }
}
