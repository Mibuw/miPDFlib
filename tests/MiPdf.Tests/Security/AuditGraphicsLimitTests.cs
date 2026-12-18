using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MiPdf.Content;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Redaction;
using MiPdf.Rendering;
using MiPdf.Text;

namespace MiPdf.Tests.Security;

/// <summary>
/// The limits of the work on the graphics of a page (F-22 to F-25): <see cref="PathExtractionOptions.Timeout"/> and
/// <see cref="PathExtractionOptions.MaxSegments"/>, <see cref="ImageExtractionOptions"/>, the nesting of graphics
/// states and marked content that every reader of content streams keeps (<see cref="BoundedStack{T}"/>), the operands
/// of one operation, and the paths the renderer paints at once. A few bytes of compressed content could make each of
/// them hold gigabytes.
/// </summary>
[Collection(SerialTests.Name)]
public class AuditGraphicsLimitTests
{
    private const long MB = 1024 * 1024;

    private static byte[] B(string s) => Encoding.Latin1.GetBytes(s);

    private static string Repeat(string s, int count) => new StringBuilder(s.Length * count).Insert(0, s, count).ToString();

    /// <summary>
    /// The most memory held while <paramref name="work"/> runs: the largest heap after a garbage collection, less the
    /// heap before. What is allocated and dropped again (most of the work) does not count. Null on .NET Framework, where
    /// the work only runs: it has no size of the heap after a collection, and its count of the bytes allocated also
    /// counts what older generations have not freed yet (twice the memory held and more, depending on the collections
    /// before). .NET 8 and .NET 10 measure the same code.
    /// </summary>
    internal static long? PeakHeap(Action work)
    {
#if NETFRAMEWORK
        work();
        return null;
#else
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long baseline = GC.GetGCMemoryInfo().HeapSizeBytes, peak = baseline;
        using var done = new ManualResetEventSlim();
        var sampler = new Thread(() =>
        {
            while (!done.Wait(1)) peak = Math.Max(peak, GC.GetGCMemoryInfo().HeapSizeBytes);
        });
        sampler.Start();
        try
        {
            work();
        }
        finally
        {
            done.Set();
            sampler.Join();
        }
        return Math.Max(peak, GC.GetGCMemoryInfo().HeapSizeBytes) - baseline;
#endif
    }

    private const string Visible = "BT /F1 12 Tf 72 700 Td (Visible) Tj ET\n";

    /// <summary>Thin filled rectangles: 18 segments each as <see cref="PathExtractionOptions.MaxSegments"/> counts.</summary>
    private static string Fills(int count) => Repeat("10 10 100 0.5 re f\n", count);

    /// <summary>Images drawn with the resource name /Im1.</summary>
    private static string Images(int count) => Repeat("q 10 0 0 10 0 0 cm /Im1 Do Q\n", count);

    /// <summary>Paths that are built and ended without painting: work, but nothing to keep.</summary>
    private static string Unpainted(int count) => Repeat("1 1 m 2 2 l n\n", count);

    /// <summary>A document of one page (595 x 842, the font /F1); objects 1 to 3 are the catalog, the page tree and the page.</summary>
    private sealed class RawPdf
    {
        private readonly Dictionary<int, byte[]> _objects = new();

        /// <summary>Adds a dictionary, or a stream if <paramref name="content"/> is given; returns its number.</summary>
        public int Add(string entries, string? content = null)
        {
            int number = _objects.Count + 4;
            _objects[number] = content == null
                ? B($"<< {entries} >>")
                : [.. B($"<< {entries} /Length {B(content).Length} >>\nstream\n"), .. B(content), .. B("\nendstream")];
            return number;
        }

        /// <summary>Forms nested <paramref name="levels"/> deep, each drawing the next ten times; the innermost holds <paramref name="leaf"/>.</summary>
        public int Chain(int levels, string leaf, string leafResources = "")
        {
            int form = Add($"/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << {leafResources} >>", leaf);
            for (int level = 1; level < levels; level++)
                form = Add($"/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /XObject << /Fx {form} 0 R >> >>", Repeat("/Fx Do\n", 10));
            return form;
        }

        /// <summary>An image of one gray pixel.</summary>
        public int Image() => Add("/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", "\u0080");

        public PdfDocument Page(string content, string resources = "", string fonts = "", string annots = "", List<PdfDiagnostic>? reported = null)
        {
            int contents = Add("", content);
            _objects[1] = B("<< /Type /Catalog /Pages 2 0 R >>");
            _objects[2] = B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            _objects[3] = B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << " +
                $"/F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> {fonts} >> {resources} >> /Contents {contents} 0 R {annots} >>");
            return PdfDocument.Open(HardeningTests.BuildPdf(_objects), new PdfOpenOptions { OnDiagnostic = d => reported?.Add(d) });
        }

        /// <summary>A page that draws the form <paramref name="form"/> (after "Visible").</summary>
        public PdfDocument PageDrawing(int form, string resources = "") =>
            Page(Visible + "/Fx Do\n", $"/XObject << /Fx {form} 0 R >> {resources}");

        /// <summary>A page with a stamp whose appearance is the form <paramref name="form"/>.</summary>
        public PdfDocument PageWithStamp(int form)
        {
            int annot = Add($"/Type /Annot /Subtype /Stamp /Rect [100 100 300 300] /AP << /N {form} 0 R >>");
            return Page(Visible, annots: $"/Annots [{annot} 0 R]");
        }
    }

    // ------------------------------------------------------------------ paths (F-22)

    [Fact]
    public void PathAndImageExtractionAreLimitedByDefault()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), new PathExtractionOptions().Timeout);
        Assert.Equal(5_000_000, new PathExtractionOptions().MaxSegments);
        Assert.Equal(TimeSpan.FromSeconds(60), new ImageExtractionOptions().Timeout);
        Assert.Equal(100_000, new ImageExtractionOptions().MaxImages);
    }

    [Fact]
    public void APageWithMorePathSegmentsThanTheLimitIsGivenUp()
    {
        // a million paths from a few kilobytes: all of them were kept in memory, and two levels more ran out of it
        var pdf = new RawPdf();
        using var doc = pdf.PageDrawing(pdf.Chain(5, Fills(100)));
        var clock = Stopwatch.StartNew();
        PdfException? ex = null;

        long? held = PeakHeap(() => ex = Assert.Throws<PdfException>(() => PdfGraphicsExtractor.ExtractPaths(doc.GetPage(1))));

        Assert.Equal("Page 1 has more than 5,000,000 path segments (PathExtractionOptions.MaxSegments).", ex!.Message);
        Assert.True(clock.Elapsed < TestHelpers.Seconds(20), $"{clock.Elapsed.TotalSeconds:F1} s");
        // the paths kept until the limit: some 50 bytes for each segment counted
        Assert.True(held is null or < 512 * MB, $"{held / MB} MB held");
    }

    [Theory]
    [InlineData("0 0 m 10 0 l 10 10 l h f", 17)]          // 4 segments, a subpath (3 more) and a path (10 more)
    [InlineData("0 0 10 10 re f", 18)]                     // a rectangle is 5 segments
    [InlineData("[3 2] 0 d 0 0 m 10 0 l S", 17)]          // 2 segments and 2 numbers of the dash pattern
    [InlineData("0 0 m 5 5 m 10 0 l S", 15)]              // a move after a move replaces it
    [InlineData("0 0 m 10 0 l S 0 0 m 10 0 l S", 30)]     // two paths
    [InlineData("0 0 m 10 0 l n 0 0 m 10 0 l S", 15)]     // a path ended without painting is not kept
    public void PathSegmentsAreCountedAsDocumented(string content, int count)
    {
        using var doc = new RawPdf().Page(content);
        var page = doc.GetPage(1);

        Assert.NotEmpty(PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = count }));
        var ex = Assert.Throws<PdfException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = count - 1 }));
        Assert.Equal($"Page 1 has more than {count - 1} path segments (PathExtractionOptions.MaxSegments).", ex.Message);
    }

    [Fact]
    public void APathCountsWhileItIsBuilt()
    {
        // a path that is never painted takes the memory of its segments until the content stream ends
        using var doc = new RawPdf().Page("0 0 m " + Repeat("1 1 l ", 2_000));
        var page = doc.GetPage(1);

        Assert.Throws<PdfException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = 2_003 }));
        Assert.Empty(PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = 2_004 }));

        // dropped at the end of a form: ten forms of 904 each never hold more than one of them
        var pdf = new RawPdf();
        using var forms = pdf.PageDrawing(pdf.Chain(2, "0 0 m " + Repeat("1 1 l ", 900)));
        Assert.Empty(PdfGraphicsExtractor.ExtractPaths(forms.GetPage(1), new PathExtractionOptions { MaxSegments = 1_000 }));
    }

    [Fact]
    public void ThePathLimitsCanBeSetAndSwitchedOff()
    {
        var pdf = new RawPdf();
        using var doc = pdf.PageDrawing(pdf.Chain(2, Fills(100))); // 1,000 paths of 18
        var page = doc.GetPage(1);

        Assert.Equal(1_000, PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = 18_000 }).Count);
        Assert.Throws<PdfException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = 17_999 }));
        Assert.Equal(1_000, PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = null, Timeout = null }).Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { MaxSegments = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { Timeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { Timeout = TimeSpan.FromSeconds(-1) }));
    }

    [Fact]
    public void TheRulesKeepNoPaths()
    {
        // ten million thin rectangles drawn at one place: one rule, and only the path being built is held
        var pdf = new RawPdf();
        using var doc = pdf.PageDrawing(pdf.Chain(4, Fills(100)));
        var clock = Stopwatch.StartNew();

        var rule = Assert.Single(PdfGraphicsExtractor.ExtractRules(doc.GetPage(1)));

        Assert.Equal(new PdfRectangle(10, 10.25, 110, 10.25), new PdfRectangle(rule.Start.X, rule.Start.Y, rule.End.X, rule.End.Y));
        Assert.True(clock.Elapsed < TestHelpers.Seconds(20), $"{clock.Elapsed.TotalSeconds:F1} s");
    }

    // ------------------------------------------------------------------ images (F-22)

    public static TheoryData<string> ImageSources => new() { "page", "page method", "annotation", "annotation method" };

    private static IReadOnlyList<PdfExtractedImage> ImagesOf(PdfDocument doc, string source, ImageExtractionOptions? options = null)
    {
        var page = doc.GetPage(1);
        return source switch
        {
            "page" => PdfImageExtractor.Extract(page, options),
            "page method" => options == null ? page.ExtractImages() : page.ExtractImages(options),
            "annotation" => PdfImageExtractor.Extract(page.Annotations[0].Dictionary, options),
            "annotation method" => page.Annotations[0].ExtractImages(),
            _ => throw new ArgumentException(source),
        };
    }

    private static PdfDocument WithImages(string source, int levels, int count)
    {
        var pdf = new RawPdf();
        int form = pdf.Chain(levels, Images(count), $"/XObject << /Im1 {pdf.Image()} 0 R >>");
        return source.StartsWith("annotation", StringComparison.Ordinal) ? pdf.PageWithStamp(form) : pdf.PageDrawing(form);
    }

    [Theory]
    [MemberData(nameof(ImageSources))]
    public void ContentThatDrawsMoreImagesThanTheLimitIsGivenUp(string source)
    {
        // a million images from a few kilobytes: every image drawn was returned
        using var doc = WithImages(source, 5, 100);
        var clock = Stopwatch.StartNew();

        var ex = Assert.Throws<PdfException>(() => ImagesOf(doc, source));

        Assert.True(clock.Elapsed < TestHelpers.Seconds(20), $"{clock.Elapsed.TotalSeconds:F1} s");
        string subject = source.StartsWith("annotation", StringComparison.Ordinal) ? "The appearance" : "Page 1";
        Assert.Equal($"{subject} draws more than 100,000 images (ImageExtractionOptions.MaxImages).", ex.Message);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("page method")]
    [InlineData("annotation")]
    public void TheImageLimitsCanBeSetAndSwitchedOff(string source)
    {
        using var doc = WithImages(source, 2, 100); // 1,000 images

        Assert.Equal(1_000, ImagesOf(doc, source, new ImageExtractionOptions { MaxImages = 1_000 }).Count);
        Assert.Throws<PdfException>(() => ImagesOf(doc, source, new ImageExtractionOptions { MaxImages = 999 }));
        Assert.Equal(1_000, ImagesOf(doc, source, new ImageExtractionOptions { MaxImages = null, Timeout = null }).Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImagesOf(doc, source, new ImageExtractionOptions { MaxImages = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImagesOf(doc, source, new ImageExtractionOptions { Timeout = TimeSpan.Zero }));
    }

    [Fact]
    public void TheCopiesOfInlineImagesAreLimited()
    {
        // an inline image of 10,000 bytes drawn a thousand times: each one returned is a copy of its data
        string inline = "q 10 0 0 10 0 0 cm BI /W 100 /H 100 /BPC 8 /CS /G ID " + new string('\u0080', 10_000) + " EI Q\n";
        var pdf = new RawPdf();
        using var doc = pdf.PageDrawing(pdf.Chain(3, Repeat(inline, 10)));
        var page = doc.GetPage(1);

        Assert.Equal(1_000, page.ExtractImages().Count);
        using (PdfLimits.Use(PdfLimits.Default with { MaxDecodedStreamSize = 1_000_000 }))
        {
            var ex = Assert.Throws<PdfException>(() => page.ExtractImages());
            Assert.Equal("Page 1 draws inline images of more than 1,000,000 bytes (PdfLimits.MaxDecodedStreamSize).", ex.Message);
        }
    }

    // ------------------------------------------------------------------ time limits (F-22)

    [Theory]
    [InlineData("paths", "Extracting the paths of page 1", "PathExtractionOptions.Timeout")]
    [InlineData("images", "Finding the images of page 1", "ImageExtractionOptions.Timeout")]
    [InlineData("annotation images", "Finding the images of the appearance", "ImageExtractionOptions.Timeout")]
    public void WorkThatTakesLongerThanTheTimeoutIsGivenUp(string operation, string what, string option)
    {
        // ten million paths that are not painted: nothing to keep, only the time limit ends it
        var pdf = new RawPdf();
        int form = pdf.Chain(6, Unpainted(100));
        using var doc = operation == "annotation images" ? pdf.PageWithStamp(form) : pdf.PageDrawing(form);
        var page = doc.GetPage(1);
        var timeout = TimeSpan.FromSeconds(0.3);
        var clock = Stopwatch.StartNew();

        var ex = Assert.Throws<PdfException>(() => operation switch
        {
            "paths" => (object)PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { Timeout = timeout }),
            "images" => page.ExtractImages(new ImageExtractionOptions { Timeout = timeout }),
            _ => PdfImageExtractor.Extract(page.Annotations[0].Dictionary, new ImageExtractionOptions { Timeout = timeout }),
        });

        Assert.True(clock.Elapsed < TestHelpers.Seconds(5), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.Equal($"{what} exceeds the time limit of 0.3 s ({option}).", ex.Message);
    }

    [Fact]
    public void TheTimeLimitThatEndsTheWorkIsReportedByTheOperationThatSetIt()
    {
        var pdf = new RawPdf();
        using var doc = pdf.PageDrawing(pdf.Chain(6, Unpainted(100)));
        var page = doc.GetPage(1);

        // the rules have a limit of 60 s; an earlier outer limit ends them, and it is the outer operation's to report
        using (WorkLimit.Enter(TimeSpan.FromSeconds(0.3), CancellationToken.None))
            Assert.Throws<WorkLimit.TimeLimitException>(() => PdfGraphicsExtractor.ExtractRules(page));

        // an inner limit that ends earlier reports itself
        using (WorkLimit.Enter(TimeSpan.FromSeconds(60), CancellationToken.None))
        {
            var ex = Assert.Throws<PdfException>(() => PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { Timeout = TimeSpan.FromSeconds(0.3) }));
            Assert.EndsWith("0.3 s (PathExtractionOptions.Timeout).", ex.Message);
        }
    }

    // ------------------------------------------------------------------ Type 3 glyphs (F-22)

    private static PdfDocument Type3(string procedure)
    {
        var pdf = new RawPdf();
        int proc = pdf.Add("", procedure);
        int font = pdf.Add("/Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] " +
            $"/CharProcs << /a {proc} 0 R >> /Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000]");
        return pdf.Page("BT /F3 100 Tf 72 500 Td (aa) Tj ET", fonts: $"/F3 {font} 0 R");
    }

    [Fact]
    public void TheInkOfAColoredType3GlyphIsTheUnionOfThePathsItPaints()
    {
        using var doc = Type3("1000 0 d0 0 0 100 100 re f 500 500 m 600 500 l 600 800 l f");

        var letters = PdfTextExtractor.ExtractLetters(doc.GetPage(1));

        Assert.Equal(2, letters.Count);
        // (0, 0, 600, 800) in glyph space, at 100 pt
        var ink = letters[0].InkBounds!.Value;
        Assert.Equal((72.0, 500.0, 132.0, 580.0), (Math.Round(ink.Left, 6), Math.Round(ink.Bottom, 6), Math.Round(ink.Right, 6), Math.Round(ink.Top, 6)));
    }

    [Fact]
    public void AType3GlyphWithAPathOfMoreThanAMillionSegmentsHasNoInk()
    {
        // measured without keeping the glyph's paths; a single path of more is not measured
        using var doc = Type3("1000 0 d0 0 0 m " + Repeat("1 1 l ", 1_000_000) + "f");

        var letters = PdfTextExtractor.ExtractLetters(doc.GetPage(1));

        Assert.Equal(2, letters.Count);
        Assert.All(letters, l => Assert.Null(l.InkBounds));
    }

    // ------------------------------------------------------------------ nesting (F-23)

    [Fact]
    public void ABoundedStackKeepsTheBottomAndTheInnermostItems()
    {
        var stack = new BoundedStack<int>();
        for (int i = 0; i < 1_000; i++) stack.Push(i);

        Assert.Equal(ContentLimits.MaxNesting, stack.Count);
        Assert.Equal(999, stack.Peek());
        Assert.Equal(Enumerable.Range(745, 255).Reverse().Append(0), stack.Items());
        for (int i = 999; i >= 745; i--)
        {
            Assert.True(stack.TryPop(out int item));
            Assert.Equal(i, item);
        }
        Assert.False(stack.Lost);
        Assert.Equal(0, stack.Peek());
        for (int i = 744; i >= 1; i--) Assert.False(stack.TryPop(out _));
        Assert.True(stack.Lost);
        Assert.True(stack.TryPop(out int bottom));
        Assert.Equal(0, bottom);
        Assert.Equal(0, stack.Count);
        Assert.False(stack.TryPop(out _));

        // pushed again after the bottom was popped
        stack.Push(7);
        Assert.Equal(7, stack.Peek());
    }

    [Fact]
    public void GraphicsStatesSavedAndNeverRestoredStayExact()
    {
        // 1,000 levels: the innermost 255 and the outermost one are kept, those between are restored as the state they
        // were saved in (all red, as content that saves states without restoring them has)
        using var doc = new RawPdf().Page("q 1 0 0 rg " + Repeat("q ", 999) + "0 0 1 rg 0 0 10 10 re f Q 0 0 20 20 re f " +
            Repeat("Q ", 998) + "0 0 30 30 re f Q 0 0 40 40 re f");

        var paths = PdfGraphicsExtractor.ExtractPaths(doc.GetPage(1));

        Assert.Equal(new PdfColor?[] { PdfColor.Rgb(0, 0, 1), PdfColor.Rgb(1, 0, 0), PdfColor.Rgb(1, 0, 0), PdfColor.Black }, paths.Select(p => p.FillColor));
    }

    [Theory]
    [InlineData(256, false)]
    [InlineData(257, true)]
    public void RestoringAStateNestedTooDeeplyIsAnErrorWhereVisibilityMatters(int levels, bool lost)
    {
        // between the levels a state is dropped; restoring it again would show text the dropped state hides
        using var doc = new RawPdf().Page(Repeat("q ", levels) + Repeat("Q ", levels) + Visible);
        var page = doc.GetPage(1);

        Assert.Equal("Visible", page.ExtractText());
        if (!lost)
        {
            Assert.Equal("Visible", page.ExtractText(new TextExtractionOptions { VisibleTextOnly = true }));
            Assert.Equal(7, PdfTextExtractor.ExtractLetters(page).Count);
            Assert.Equal(0, PdfRedactor.Redact(page, [new PdfRectangle(0, 0, 10, 10)]).GlyphsRemoved);
            return;
        }
        var ex = Assert.Throws<PdfException>(() => page.ExtractText(new TextExtractionOptions { VisibleTextOnly = true }));
        Assert.Equal("Page 1 restores graphics states nested more than 256 deep; what can be seen on it cannot be determined.", ex.Message);
        Assert.Throws<PdfException>(() => PdfTextExtractor.ExtractLetters(page));
        ex = Assert.Throws<PdfException>(() => PdfRedactor.Redact(page, [new PdfRectangle(0, 0, 10, 10)]));
        Assert.Equal("Page 1 restores graphics states nested more than 256 deep; what lies in the areas to redact cannot be determined.", ex.Message);
    }

    public static TheoryData<string> PageOperations => new() { "text", "visible", "letters", "paths", "rules", "images", "free space", "redact", "render" };

    private static object Run(PdfPage page, string operation) => operation switch
    {
        "text" => page.ExtractText(),
        "visible" => page.ExtractText(new TextExtractionOptions { VisibleTextOnly = true }),
        "letters" => PdfTextExtractor.ExtractLetters(page),
        "paths" => PdfGraphicsExtractor.ExtractPaths(page),
        "rules" => PdfGraphicsExtractor.ExtractRules(page),
        "images" => page.ExtractImages(),
        "free space" => page.FindFreeSpaces(50, 50),
        "redact" => PdfRedactor.Redact(page, [new PdfRectangle(0, 0, 10, 10)]),
        "render" => PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 10 }),
        _ => throw new ArgumentException(operation),
    };

    [Theory]
    [MemberData(nameof(PageOperations))]
    public void GraphicsStatesAndMarkedContentNestedAMillionDeepTakeLittleMemory(string operation)
    {
        // two million saved states and a million marked-content sequences, from some kilobytes of compressed content:
        // each operation kept them all, a copy of the graphics state for each q (some 50 to 400 bytes)
        using var doc = new RawPdf().Page(Visible + Repeat("q ", 2_000_000) + Repeat("/A BMC ", 1_000_000) + "0 0 10 10 re f");
        var page = doc.GetPage(1);
        page.GetContentBytes();

        long? held = PeakHeap(() => Run(page, operation));

        Assert.True(held is null or < 64 * MB, $"{held / MB} MB held");
    }

    /// <summary>
    /// A page with the form /Fx, which shows "Self", fills a rectangle and draws itself twice, each time a little lower:
    /// it has no resources of its own, so its /Fx is the page's, the form itself. The page draws it, or it is the
    /// appearance of a stamp.
    /// </summary>
    private static PdfDocument PageWithAFormThatDrawsItself(bool appearance)
    {
        var pdf = new RawPdf();
        int form = pdf.Add("/Type /XObject /Subtype /Form /BBox [0 0 595 842]",
            "BT /F1 12 Tf 72 600 Td (Self) Tj ET\n72 580 100 4 re f\nq 1 0 0 1 0 -10 cm /Fx Do Q\nq 1 0 0 1 0 -20 cm /Fx Do Q\n");
        if (!appearance) return pdf.PageDrawing(form);
        int annot = pdf.Add($"/Type /Annot /Subtype /Stamp /Rect [0 0 595 842] /AP << /N {form} 0 R >>");
        return pdf.Page(Visible, $"/XObject << /Fx {form} 0 R >>", annots: $"/Annots [{annot} 0 R]");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFormThatDrawsItselfIsReadOnceAsTheRendererDrawsIt(bool appearance)
    {
        // up to the nesting limits, text extraction read it 65,535 times and path extraction 4,095 times, decoding its
        // content each time: gigabytes for a page of 3 KB
        using var doc = PageWithAFormThatDrawsItself(appearance);
        var page = doc.GetPage(1);
        var text = new TextExtractionOptions { IncludeAnnotations = true };

        Assert.Equal("VisibleSelf", string.Concat(PdfTextExtractor.ExtractLetters(page, text).Select(letter => letter.Text)));
        Assert.Single(Regex.Matches(page.ExtractText(text), "Self"));
        Assert.Single(PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { IncludeAnnotations = true }));
        // as the renderer draws it: the rectangle, and no copy of it 10 pt lower
        var rendered = PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72 });
        int Gray(int x, int y) => rendered.Rgba[((rendered.Height - y) * rendered.Width + x) * 4];
        Assert.Equal(0, Gray(100, 582));
        Assert.Equal(255, Gray(100, 572));
    }

    // ------------------------------------------------------------------ operands (F-25)

    [Theory]
    [InlineData("[{0}] 0 d", "1 ", 99_000, 101_000)]                 // the elements of an array operand
    [InlineData("{0}0 0 d", "1 ", 99_000, 101_000)]                  // operands before an operator
    [InlineData("/Span << {0}>> BDC EMC", "/A 1 ", 49_000, 101_000)] // the entries of a dictionary operand
    public void AnOperationWithMoreThanAHundredThousandOperandsEndsTheContentStream(string operation, string element, int below, int above)
    {
        // each operand took some 60 bytes: a content stream of 200 MB could take 12 GB
        string Content(int count) => "BT /F1 12 Tf 72 700 Td (Before) Tj ET\n" + operation.Replace("{0}", Repeat(element, count), StringComparison.Ordinal) +
            "\nBT /F1 12 Tf 72 600 Td (After) Tj ET";
        var reported = new List<PdfDiagnostic>();

        using (var doc = new RawPdf().Page(Content(below), reported: reported))
            Assert.Contains("After", doc.GetPage(1).ExtractText());
        Assert.Empty(reported);

        using (var doc = new RawPdf().Page(Content(above), reported: reported))
        {
            string text = doc.GetPage(1).ExtractText();
            Assert.Contains("Before", text);
            Assert.DoesNotContain("After", text);
        }
        var warning = Assert.Single(reported);
        Assert.Equal(PdfDiagnosticCode.ContentDamaged, warning.Code);
        Assert.StartsWith("A content stream has an operation with more than 100,000 operands", warning.Message);

        Assert.Throws<PdfParseException>(() => ContentParser.Parse(B(Content(above)), strict: true).Count());
    }

    // ------------------------------------------------------------------ rendering (F-24)

    public static TheoryData<string> LargePaths => new() { "dashes", "stroked text", "clipping text", "segments", "curves" };

    private static string LargePath(string kind) => kind switch
    {
        "dashes" => "[0.01] 0 d " + Repeat("0 400 m 595 400 l ", 200) + "S",                                  // 6 million dashes
        "stroked text" => "BT 1 Tr /F1 10 Tf 72 700 Td (" + new string('a', 200_000) + ") Tj ET",             // one path of all glyphs
        "clipping text" => "BT 7 Tr /F1 10 Tf 72 700 Td " + Repeat("(" + new string('a', 50) + ") Tj ", 4_000) + "ET",
        "segments" => "0 0 m " + Repeat("1 1 l 0 0 l ", 600_000) + "f",                                       // 1.2 million segments
        "curves" => "0 0 m " + Repeat("0 842 595 842 595 0 c 0 842 595 842 0 0 c ", 25_000) + "f",           // many points each
        _ => throw new ArgumentException(kind),
    };

    [Theory]
    [MemberData(nameof(LargePaths))]
    public void APathTooLargeToPaintAtOnceIsCutWithAWarning(string kind)
    {
        var reported = new List<PdfDiagnostic>();
        using var doc = new RawPdf().Page(LargePath(kind), reported: reported);
        var page = doc.GetPage(1);
        page.GetContentBytes();
        var clock = Stopwatch.StartNew();

        // the default time limit of rendering, scaled as the test's own for the instrumented coverage run
        long? held = PeakHeap(() => PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72, Timeout = TestHelpers.Seconds(60) }));

        Assert.True(clock.Elapsed < TestHelpers.Seconds(30), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.True(held is null or < 512 * MB, $"{held / MB} MB held");
        Assert.Contains(reported, d => d.Code == PdfDiagnosticCode.MemoryLimit && d.Message.StartsWith("A path or text is too large to paint at once", StringComparison.Ordinal));
    }

    [Fact]
    public void OrdinaryPathsArePaintedWhole()
    {
        var reported = new List<PdfDiagnostic>();
        using var doc = new RawPdf().Page(Visible + "[3 2] 0 d " + Repeat("0 400 m 595 400 l ", 100) + "S 0 0 m " +
            Repeat("0 842 595 842 595 0 c ", 100) + "f BT 7 Tr /F1 10 Tf 72 700 Td (Clip) Tj ET 0 0 595 842 re f", reported: reported);

        PdfRenderer.Render(doc.GetPage(1), new PdfRenderOptions { Dpi = 72 });

        Assert.DoesNotContain(reported, d => d.Code == PdfDiagnosticCode.MemoryLimit);
    }
}
