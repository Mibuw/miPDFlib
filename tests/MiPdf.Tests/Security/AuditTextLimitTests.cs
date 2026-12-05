using System.Diagnostics;
using System.Text.RegularExpressions;
using MiPdf.Content;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Redaction;
using MiPdf.Text;

namespace MiPdf.Tests.Security;

/// <summary>
/// The limits of the work on the text of a page (F-21): <see cref="TextExtractionOptions.Timeout"/> and
/// <see cref="TextExtractionOptions.MaxGlyphs"/>, the same for redaction, and the bounds of what the layout analysis and
/// the search for free space keep. A form drawn again and again – by forms that draw each other – makes the work of a
/// page grow without the file growing.
/// </summary>
[Collection(SerialTests.Name)]
public class AuditTextLimitTests
{
    private static readonly PdfRectangle Area = new(0, 0, 600, 800);

    /// <summary>
    /// A page with "Visible" and forms nested <paramref name="levels"/> deep, each drawing the next ten times one above
    /// the other (the innermost <paramref name="offset"/> apart, the next ten times as far, ...), so that every place is
    /// drawn at once; the innermost form is drawn by <paramref name="leaf"/>.
    /// </summary>
    private static PdfDocument Nested(int levels, Action<PdfCanvas> leaf, double offset = 0, int pages = 1)
    {
        var doc = PdfDocument.Create();
        var inner = new PdfFormXObject(doc, Area);
        using (var canvas = inner.GetCanvas()) leaf(canvas);
        for (int level = 1; level < levels; level++, offset *= 10)
        {
            var outer = new PdfFormXObject(doc, Area);
            using (var canvas = outer.GetCanvas())
                for (int i = 0; i < 10; i++) canvas.DrawXObject(inner, 0, i * offset);
            inner = outer;
        }
        for (int p = 0; p < pages; p++)
        {
            using var canvas = doc.AddPage().GetCanvas();
            canvas.DrawText("Visible", PdfStandardFont.Helvetica, 12, 72, 700);
            canvas.DrawXObject(inner, 0, 0);
        }
        return PdfDocument.Open(doc.ToArray());
    }

    /// <summary>100 glyphs of text.</summary>
    private static void Text(PdfCanvas canvas) => canvas.DrawText(new string('x', 100), PdfStandardFont.Helvetica, 4, 10, 10);

    /// <summary>1,000 stroked lines.</summary>
    private static void Lines(PdfCanvas canvas)
    {
        for (int i = 0; i < 1000; i++) canvas.MoveTo(0, i % 50).LineTo(10, i % 50 + 5).Stroke();
    }

    [Fact]
    public void TextWorkIsLimitedByDefault()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), new TextExtractionOptions().Timeout);
        Assert.Equal(1_000_000, new TextExtractionOptions().MaxGlyphs);
        Assert.Equal(TimeSpan.FromSeconds(60), new RedactionOptions().Timeout);
        Assert.Equal(1_000_000, new RedactionOptions().MaxGlyphs);
    }

    public static TheoryData<string> Operations => new()
    {
        "text", "lines", "words", "letters", "visible", "layout", "markdown", "find", "find regex", "free space", "redact text", "redact regex",
    };

    private static object Run(PdfDocument doc, string operation)
    {
        var page = doc.GetPage(1);
        return operation switch
        {
            "text" => page.ExtractText(),
            "lines" => PdfTextExtractor.ExtractLines(page),
            "words" => PdfTextExtractor.ExtractWords(page),
            "letters" => PdfTextExtractor.ExtractLetters(page),
            "visible" => page.ExtractText(new TextExtractionOptions { VisibleTextOnly = true }),
            "layout" => PdfLayoutAnalyzer.Analyze(page),
            "markdown" => PdfLayoutExport.ToMarkdown(doc),
            "find" => page.FindText("xyz"),
            "find regex" => page.FindText(new Regex("[0-9]+")),
            "free space" => page.FindFreeSpaces(50, 50),
            "redact text" => doc.RedactText("xyz"),
            "redact regex" => doc.RedactText(new Regex("[0-9]+")),
            _ => throw new ArgumentException(operation),
        };
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public void APageThatShowsMoreGlyphsThanTheLimitIsGivenUp(string operation)
    {
        // ten million glyphs from a few kilobytes: all of them were kept in memory, and one level more ran out of it
        using var doc = Nested(6, Text);
        var clock = Stopwatch.StartNew();

        var ex = Assert.Throws<PdfException>(() => Run(doc, operation));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.StartsWith("Page 1 shows more than 1,000,000 glyphs", ex.Message);
        Assert.Contains(operation.StartsWith("redact", StringComparison.Ordinal) ? "RedactionOptions.MaxGlyphs" : "TextExtractionOptions.MaxGlyphs", ex.Message);
    }

    [Fact]
    public void TheGlyphLimitCanBeSetAndSwitchedOff()
    {
        using var doc = Nested(2, Text); // 7 + 1,000 glyphs
        var page = doc.GetPage(1);

        Assert.Throws<PdfException>(() => page.ExtractText(new TextExtractionOptions { MaxGlyphs = 1_000 }));
        Assert.Contains("Visible", page.ExtractText(new TextExtractionOptions { MaxGlyphs = 1_007 }));
        Assert.Contains("Visible", page.ExtractText(new TextExtractionOptions { MaxGlyphs = null }));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.ExtractText(new TextExtractionOptions { MaxGlyphs = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.ExtractText(new TextExtractionOptions { Timeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfLayoutAnalyzer.Analyze(doc, new TextExtractionOptions { MaxGlyphs = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.RedactText("x", options: new RedactionOptions { MaxGlyphs = 0 }));
    }

    [Fact]
    public void TheMethodsForADocumentApplyTheLimitsToEachPage()
    {
        using var doc = Nested(2, Text, pages: 3);
        var options = new TextExtractionOptions { MaxGlyphs = 1_100 };

        Assert.Equal(3, PdfTextExtractor.ExtractText(doc, options).Split('\f').Length);
        Assert.Equal(3, PdfLayoutAnalyzer.Analyze(doc, options).Count);
        Assert.StartsWith("Page 2 shows", Assert.Throws<PdfException>(() => PdfTextExtractor.ExtractText(doc.GetPage(2), new TextExtractionOptions { MaxGlyphs = 1_000 })).Message);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("letters")]
    [InlineData("layout")]
    public void APageThatTakesLongerThanTheTimeoutIsGivenUp(string operation)
    {
        // ten million lines and no glyph: only the time limit ends it
        using var doc = Nested(5, Lines);
        var page = doc.GetPage(1);
        var options = new TextExtractionOptions { Timeout = TimeSpan.FromSeconds(0.3) };
        var clock = Stopwatch.StartNew();

        var ex = Assert.Throws<PdfException>(() => operation switch
        {
            "text" => (object)page.ExtractText(options),
            "letters" => PdfTextExtractor.ExtractLetters(page, options),
            _ => PdfLayoutAnalyzer.Analyze(page, options),
        });

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.EndsWith("of page 1 exceeds the time limit of 0.3 s (TextExtractionOptions.Timeout).", ex.Message);
    }

    [Fact]
    public void TheAnalysisOfWhatCanBeSeenKeepsAtMostFourTimesMaxGlyphsAreas()
    {
        var doc = PdfDocument.Create();
        using (var canvas = doc.AddPage().GetCanvas())
        {
            for (int i = 0; i < 500; i++) canvas.Rectangle(i % 25 * 20, i / 25 * 20, 10, 10).Fill();
            canvas.DrawText("Visible", PdfStandardFont.Helvetica, 12, 72, 700);
        }
        using var reopened = PdfDocument.Open(doc.ToArray());
        var page = reopened.GetPage(1);

        // all text: no analysis, nothing kept
        Assert.Equal("Visible", page.ExtractText(new TextExtractionOptions { MaxGlyphs = 100 }));
        var ex = Assert.Throws<PdfException>(() => page.ExtractText(new TextExtractionOptions { MaxGlyphs = 100, VisibleTextOnly = true }));
        Assert.Equal("Page 1 paints more than 400 areas, more than the analysis of what can be seen keeps (four times TextExtractionOptions.MaxGlyphs).", ex.Message);
        Assert.Throws<PdfException>(() => PdfTextExtractor.ExtractLetters(page, new TextExtractionOptions { MaxGlyphs = 100 }));
        Assert.Equal("Visible", page.ExtractText(new TextExtractionOptions { MaxGlyphs = 200, VisibleTextOnly = true }));
    }

    [Fact]
    public void TheRulesOfAPageAreLimited()
    {
        // 150,000 separate rules: the paths were all kept before the rules were taken from them
        using var doc = Nested(3, canvas =>
        {
            for (int i = 0; i < 1_500; i++) canvas.Rectangle(i % 50 * 12, i / 50 * 3, 10, 0.5).Fill();
        }, offset: 100);
        var page = doc.GetPage(1);

        Assert.Equal(100_000, PdfGraphicsExtractor.ExtractRules(page).Count);
        Assert.Contains("Visible", PdfLayoutExport.ToMarkdown(doc));
    }

    [Fact]
    public void FreeSpaceIsFoundBesidePagesOfVeryManyShapes()
    {
        // 150,000 lines below y = 300: beyond 100,000 they count as one occupied area together
        using var doc = Nested(3, canvas =>
        {
            for (int i = 0; i < 1_500; i++) canvas.MoveTo(i % 50 * 12, i / 50 * 0.1).LineTo(i % 50 * 12 + 5, i / 50 * 0.1).Stroke();
        }, offset: 3);
        var page = doc.GetPage(1);

        var free = page.FindFreeSpaces(100, 100, includeAnnotations: false);

        Assert.NotEmpty(free);
        Assert.All(free, r => Assert.True(r.Bottom >= 300, r.ToString()));
    }

    [Fact]
    public void RedactingAPageWithMoreGlyphsThanTheLimitLeavesThePageAsItWas()
    {
        using var doc = Nested(2, Text);
        var page = doc.GetPage(1);
        var content = page.GetContentBytes();

        var ex = Assert.Throws<PdfException>(() => doc.RedactText("x", options: new RedactionOptions { MaxGlyphs = 500 }));
        Assert.Contains("RedactionOptions.MaxGlyphs", ex.Message);
        Assert.Throws<PdfException>(() => page.Redact(new[] { Area }, new RedactionOptions { MaxGlyphs = 500 }));

        Assert.Equal(content, page.GetContentBytes());
        Assert.Equal(1_000, doc.RedactText("x", options: new RedactionOptions { MaxGlyphs = 2_000 }).GlyphsRemoved);
    }

    [Fact]
    public void ACopyOfAFormThatRedactionMakesCountsAsTenGlyphs()
    {
        // 1,007 glyphs; redacting all of them copies 100 + 10 + 1 forms
        using var doc = Nested(3, canvas => canvas.DrawText("0123456789", PdfStandardFont.Helvetica, 4, 10, 10), offset: 0.5);

        var ex = Assert.Throws<PdfException>(() => doc.GetPage(1).Redact(new[] { Area }, new RedactionOptions { MaxGlyphs = 2_000 }));
        Assert.Contains("counting each copy of a form that redaction makes as ten (RedactionOptions.MaxGlyphs)", ex.Message);

        var result = doc.GetPage(1).Redact(new[] { Area }, new RedactionOptions { MaxGlyphs = 2_200 });
        Assert.Equal(1_007, result.GlyphsRemoved);
    }

    [Fact]
    public void RedactionThatTakesLongerThanTheTimeoutIsGivenUp()
    {
        using var doc = Nested(5, Lines);
        var page = doc.GetPage(1);
        var content = page.GetContentBytes();
        page.MarkForRedaction(new PdfRectangle(0, 0, 5, 5));
        Assert.Single(page.Annotations, a => a.Subtype == "Redact");
        var options = new RedactionOptions { Timeout = TimeSpan.FromSeconds(0.3) };
        var clock = Stopwatch.StartNew();

        var ex = Assert.Throws<PdfException>(() => page.Redact(new[] { new PdfRectangle(0, 0, 5, 5) }, options));
        Assert.Equal("Redacting page 1 exceeds the time limit of 0.3 s (RedactionOptions.Timeout).", ex.Message);
        Assert.Throws<PdfException>(() => PdfRedactor.ApplyRedactions(doc, options));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(content, page.GetContentBytes());
        // the page keeps its mark, so that it can be redacted again
        Assert.Single(page.Annotations, a => a.Subtype == "Redact");
    }
}
