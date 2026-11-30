using System.Diagnostics;
using System.Text;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Objects;
using MiPdf.Rendering;

namespace MiPdf.Tests.Rendering;

/// <summary>The time limit and the cancellation of rendering (<see cref="PdfRenderOptions.Timeout"/>, CancellationToken).</summary>
public class RenderLimitTests
{
    private static PdfName N(string name) => PdfName.Get(name);

    /// <summary>
    /// A page of a few kilobytes that takes hours to render: a path of 500 lines, filled 20 x 20 x 20 x 20 times
    /// through forms that use each other.
    /// </summary>
    private static PdfPage PageDrawnAgainAndAgain(PdfDocument doc)
    {
        var path = new StringBuilder("0 0 m ");
        var random = new Random(1);
        for (int i = 0; i < 500; i++) path.Append($"{random.Next(200)} {random.Next(200)} l ");
        path.Append("f*");
        PdfObject? inner = null;
        string uses = string.Concat(Enumerable.Repeat("/F Do ", 20));
        for (int level = 0; level < 4; level++)
        {
            var form = new PdfStream(Encoding.ASCII.GetBytes(level == 0 ? path.ToString() : uses));
            form[N("Type")] = N("XObject");
            form[N("Subtype")] = N("Form");
            form[N("BBox")] = new PdfArray(new PdfObject[] { new PdfNumber(0), new PdfNumber(0), new PdfNumber(200), new PdfNumber(200) });
            if (inner != null) form[N("Resources")] = new PdfDictionary { [PdfName.XObject] = new PdfDictionary { [N("F")] = inner } };
            inner = doc.AddObject(form);
        }
        var page = doc.AddPage(new PdfRectangle(0, 0, 200, 200));
        page.Resources[PdfName.XObject] = new PdfDictionary { [N("F")] = inner! };
        page.SetContent(Encoding.ASCII.GetBytes(uses));
        return page;
    }

    [Fact]
    public void ATimeLimitEndsAPageThatIsDrawnAgainAndAgain()
    {
        var doc = PdfDocument.Create();
        var page = PageDrawnAgainAndAgain(doc);
        var options = new PdfRenderOptions { Dpi = 72, Timeout = TimeSpan.FromMilliseconds(100) };
        var clock = Stopwatch.StartNew();
        var ex = Assert.Throws<PdfException>(() => PdfRenderer.Render(page, options));
        Assert.Contains("time limit of 0.1 s", ex.Message);
        Assert.Contains("time limit", Assert.Throws<PdfException>(() => PdfRenderer.RenderToPng(page, options)).Message);
        // far from the hours the page takes (the bound is wide: build machines are slow)
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"gave up after {clock.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public void ACancellationEndsTheRendering()
    {
        var doc = PdfDocument.Create();
        var page = PageDrawnAgainAndAgain(doc);
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var ex = Assert.Throws<OperationCanceledException>(() => PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72 }, source.Token));
        Assert.Equal(source.Token, ex.CancellationToken);
        // a token that is cancelled already: nothing is rendered
        Assert.Throws<OperationCanceledException>(() => PdfRenderer.RenderToPng(page, null, new CancellationToken(canceled: true)));
        // a cancellation is not a time limit, also when both are given
        using var both = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.Throws<OperationCanceledException>(() =>
            PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72, Timeout = TimeSpan.FromMinutes(10) }, both.Token));
    }

    [Fact]
    public void WithinTheTimeLimitAPageIsRenderedAsWithoutOne()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 100, 50));
        using (var canvas = page.GetCanvas())
            canvas.SetFillColor(PdfColor.Red).Rectangle(10, 10, 30, 20).Fill().SetStrokeColor(PdfColor.Blue).MoveTo(0, 0).LineTo(100, 50).Stroke();
        var plain = PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72 });
        using var source = new CancellationTokenSource();
        var limited = PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72, Timeout = TimeSpan.FromMinutes(1) }, source.Token);
        Assert.Equal(plain.Rgba, limited.Rgba);
        Assert.Equal(PdfRenderer.RenderToPng(page, new PdfRenderOptions { Dpi = 72 }),
            PdfRenderer.RenderToPng(page, new PdfRenderOptions { Dpi = 72, Timeout = TimeSpan.FromMinutes(1) }, source.Token));
        // the limit ends with the rendering: nothing is left of it on this thread
        Assert.Null(WorkLimit.Enter(null, CancellationToken.None));
        WorkLimit.CheckNow();
    }

    [Fact]
    public void AfterAnInterruptedRenderingThePageIsRenderedAsBefore()
    {
        var created = PdfDocument.Create();
        var page = created.AddPage(new PdfRectangle(0, 0, 200, 200));
        using (var canvas = page.GetCanvas())
        {
            var pixels = new byte[48 * 48 * 3];
            new Random(2).NextBytes(pixels);
            canvas.DrawImage(PdfImage.FromPixels(48, 48, pixels, 3), 10, 10, 100, 100);
            canvas.DrawText("Interrupted", PdfStandardFont.Helvetica, 24, 20, 150);
            canvas.SaveState().Rectangle(20, 20, 150, 150).Clip();
            for (int i = 0; i < 200; i++) canvas.SetFillColor(PdfColor.Rgb(i / 200.0, 0.5, 1 - i / 200.0)).Rectangle(i, 200 - i, 30, 20).Fill();
            canvas.RestoreState();
            canvas.SetOpacity(0.5).SetStrokeColor(PdfColor.Blue).SetLineWidth(3).SetDashPattern(5, 3).MoveTo(0, 0).LineTo(200, 200).Stroke();
        }
        byte[] file = created.ToArray();
        var options = new PdfRenderOptions { Dpi = 72 };
        var expected = PdfRenderer.Render(PdfDocument.Open(file).GetPage(1), options).Rgba;

        // the rendering is given up at one point or another (also while objects are read from the file for the first
        // time); what was left unfinished does not show in the next rendering of the same document
        int interrupted = 0;
        foreach (long ticks in new long[] { 1, 100, 200, 500, 1000, 2000, 3000, 5000, 7000, 10_000, 15_000, 20_000, 30_000, 50_000 })
        {
            var doc = PdfDocument.Open(file);
            try
            {
                PdfRenderer.Render(doc.GetPage(1), new PdfRenderOptions { Dpi = 72, Timeout = TimeSpan.FromTicks(ticks) });
            }
            catch (PdfException ex)
            {
                Assert.Contains("time limit", ex.Message);
                interrupted++;
            }
            Assert.Equal(expected, PdfRenderer.Render(doc.GetPage(1), options).Rgba);
        }
        Assert.True(interrupted > 0);
    }

    [Fact]
    public void ATimeLimitMustBePositive()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 100, 50));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfRenderer.Render(page, new PdfRenderOptions { Timeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfRenderer.RenderToPng(page, new PdfRenderOptions { Timeout = TimeSpan.FromSeconds(-1) }));
    }

    [Fact]
    public void TheTimeLimitIsLookedAtWhileAnImageIsDecoded()
    {
        // a page of one image: the limit (passed at the first look) ends its decoding; it is not taken for damaged
        // image data, which would leave the image out and render the page
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 100, 100));
        var image = new PdfStream(new byte[64 * 64 * 3]);
        image[N("Type")] = N("XObject");
        image[N("Subtype")] = N("Image");
        image[N("Width")] = new PdfNumber(64);
        image[N("Height")] = new PdfNumber(64);
        image[N("BitsPerComponent")] = new PdfNumber(8);
        image[N("ColorSpace")] = N("DeviceRGB");
        page.Resources[PdfName.XObject] = new PdfDictionary { [N("Im")] = doc.AddObject(image) };
        page.SetContent("q 100 0 0 100 0 0 cm /Im Do Q"u8.ToArray());
        Assert.Equal(64, ImageDecoder.Decode(image)!.Value.Width);
        var ex = Assert.Throws<PdfException>(() => PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 72, Timeout = TimeSpan.FromTicks(1) }));
        Assert.Contains("time limit", ex.Message);
        Assert.Empty(doc.Diagnostics);
    }
}
