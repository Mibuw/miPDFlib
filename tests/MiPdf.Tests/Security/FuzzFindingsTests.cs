using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MiPdf.Filters;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Invoicing;
using MiPdf.PostScript;
using MiPdf.PostScript.Graphics;
using MiPdf.Text;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for what the fuzzer in tests/MiPdf.Fuzz found (December 2026): exceptions other than
/// <see cref="PdfException"/> from public entry points, a loop that never ended and work that grew with the square of the
/// text or of the matches to redact.
/// </summary>
[Collection(SerialTests.Name)]
public class FuzzFindingsTests
{
    [Fact]
    public void TextWithAnInfiniteTextMatrixIsExtractedAndFound()
    {
        // the scaling overflows to infinity, so the direction of the second line is undefined (NaN); it was turned into
        // the orientation int.MinValue, and Math.Abs of it threw an OverflowException when lines were built
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var canvas = page.GetCanvas())
        {
            canvas.DrawText("Normal text", PdfStandardFont.Helvetica, 12, 72, 700);
            const string huge = "100000000000000000000000000000000000000";
            canvas.WriteRaw("q " + string.Concat(Enumerable.Repeat($"{huge} 0 0 {huge} 0 0 cm ", 9)));
            canvas.DrawText("Far away", PdfStandardFont.Helvetica, 12, 72, 650);
            canvas.WriteRaw("Q");
        }
        using var reopened = PdfDocument.Open(doc.ToArray());
        var reread = reopened.GetPage(1);

        Assert.Contains("Normal text", reread.ExtractText());
        Assert.NotEmpty(reread.FindText("Normal"));
        Assert.NotEmpty(PdfTextExtractor.ExtractLines(reread));
        _ = PdfLayoutAnalyzer.Analyze(reread);
    }

    [Fact]
    public void AnErrorWithAFullOperandStackEndsTheProgramWithAPostScriptError()
    {
        // fills the operand stack up to its limit, then raises a typecheck: there was no room left for the command of
        // the error, and the internal stackoverflow error escaped from the converter
        var program = Encoding.ASCII.GetBytes("{ count 999998 ge { exit } if 0 } loop /x /y add showpage");

        var error = Assert.Throws<PostScriptException>(() => PostScriptConverter.ToPdf(program));

        Assert.Equal("typecheck", error.ErrorName);
        Assert.ThrowsAny<PdfException>(() => PostScriptConverter.ToPdf(program, new PostScriptOptions { IgnoreErrors = true }));
    }

    [Fact]
    public void AJbig2ImageOfTheLargestWidthIsRejectedWithAPdfException()
    {
        // the bytes per row were computed as int: (width + 7) / 8 overflowed to a negative size, and the array
        // allocation threw an OverflowException instead of the size limit applying
        var data = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Resources", "jbig2-fixtures.txt"))
            .Select(l => l.Split('\t')).Where(p => p[0] == "annex-h").Select(p => Convert.FromBase64String(p[1])).Single();

        Assert.ThrowsAny<PdfException>(() => Jbig2Decoder.Decode(data, null, int.MaxValue, 56));
    }

    [Fact]
    public void AnObjectStreamWithAHugeObjectCountIsRead()
    {
        // without a cross-reference table the repair finds the object stream; its /N was used as the capacity of two
        // lists, and the allocation of int.MaxValue entries threw an OutOfMemoryException
        const string objects = "4 0 << /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>";
        var pdf = Encoding.ASCII.GetBytes(
            "%PDF-1.7\n" +
            "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [4 0 R] /Count 1 >> endobj\n" +
            $"3 0 obj << /Type /ObjStm /N 2147483647 /First 4 /Length {objects.Length} >> stream\n{objects}\nendstream endobj\n" +
            "trailer << /Root 1 0 R >>\n%%EOF\n");

        using var doc = PdfDocument.Open(pdf);

        Assert.Equal(1, doc.PageCount);
        Assert.Equal(200, doc.GetPage(1).Width);
    }

    [Fact]
    public void FacturXMetadataThatEndsInTheConformanceLevelHasNoProfile()
    {
        // the value of fx:ConformanceLevel ends at the next '<'; without one the range ended at -1 and threw an
        // ArgumentOutOfRangeException
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes($"<x:xmpmeta xmlns:fx=\"{FacturX.NamespaceUri}\"><fx:ConformanceLevel>EN 16931"));
        using var reopened = PdfDocument.Open(doc.ToArray());

        Assert.Null(FacturX.GetProfile(reopened));
    }

    [Fact]
    public void TextDrawnManyTimesAtOnePlaceIsCheckedForVisibilityInLinearTime()
    {
        // every letter was compared with every area in its cell of a grid over the page, the letters painted before it
        // included, and text outside the page fell into the cells at its edge: a few kilobytes of compressed content
        // kept the check of what can be seen busy for minutes
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var canvas = page.GetCanvas())
        {
            canvas.DrawText("Visible", PdfStandardFont.Helvetica, 12, 72, 700);
            const string letters = "iWlMjQ.,|_";
            for (int i = 0; i < 80_000; i++) canvas.DrawText(letters.Substring(i % letters.Length, 1), PdfStandardFont.Helvetica, 10, 100, 400);
            for (int i = 0; i < 400; i++) canvas.DrawText(new string('x', 100), PdfStandardFont.Helvetica, 10, 1000, 12 * i);
        }
        using var reopened = PdfDocument.Open(doc.ToArray());

        var clock = Stopwatch.StartNew();
        var extracted = PdfTextExtractor.ExtractLetters(reopened.GetPage(1));
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(40_000, extracted.Count(l => l.HiddenBy == TextHiding.OutsidePage));
        Assert.All(extracted.Where(l => l.Text == "V"), l => Assert.Equal(TextHiding.None, l.HiddenBy));
    }

    [Fact]
    public void TextWithManyMatchesIsRedactedInLinearTime()
    {
        // every glyph of the page was compared with every area to redact: 30,000 matches on a page of 30,000 lines
        // took minutes
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var canvas = page.GetCanvas())
            for (int i = 0; i < 30_000; i++) canvas.DrawText($"Row {10_000 + i}", PdfStandardFont.Helvetica, 10, 72, 780 - 12 * i);
        using var reopened = PdfDocument.Open(doc.ToArray());

        var clock = Stopwatch.StartNew();
        var result = reopened.RedactText(new Regex("[0-9]{3,}"));
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(150_000, result.GlyphsRemoved);
        using var redacted = PdfDocument.Open(reopened.ToArray());
        var text = redacted.GetPage(1).ExtractText();
        Assert.Contains("Row", text);
        Assert.DoesNotMatch("[0-9]", text);
    }

    [Theory]
    [InlineData("0 0 10 0 -1e30 arc")]
    [InlineData("0 0 10 0 1e30 arcn")]
    [InlineData("0 0 10 0 1e9 arc")]
    [InlineData("0 0 10 -3e38 3e38 arc")]
    public void AnArcOfAHugeAngleIsDrawn(string arc)
    {
        // the end angle was moved by 360 degrees in a loop: from 1e30 on an addition no longer changes it, and the loop
        // never ended; an angle of a billion degrees made millions of curves
        using var doc = PostScriptConverter.ToPdf(Encoding.ASCII.GetBytes($"newpath {arc} stroke showpage"));
        Assert.Equal(1, doc.PageCount);

        var path = new PsPath();
        var parts = arc.Split(' ');
        path.Arc(Matrix.Identity, 0, 0, 10, double.Parse(parts[3], CultureInfo.InvariantCulture),
            double.Parse(parts[4], CultureInfo.InvariantCulture), parts[5] == "arcn");
        Assert.InRange(path.Segments.Count, 1, 1 + 16); // the start point and at most two turns in curves of 90 degrees
    }
}
