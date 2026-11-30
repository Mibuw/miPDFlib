using MiPdf.Images;
using MiPdf.Objects;

namespace MiPdf.Tests.Core;

/// <summary>The internal time limit and cancellation of long-running work (<see cref="WorkLimit"/>).</summary>
public class WorkLimitTests
{
    /// <summary>A time limit that has passed when it is looked at.</summary>
    private static WorkLimit Passed()
    {
        var limit = WorkLimit.Enter(TimeSpan.FromTicks(1), CancellationToken.None)!;
        Thread.Sleep(2);
        return limit;
    }

    [Fact]
    public void WithoutATimeAndATokenThereIsNoLimit()
    {
        Assert.Null(WorkLimit.Enter(null, CancellationToken.None));
        WorkLimit.Check(1_000_000);
        WorkLimit.CheckNow();
    }

    [Fact]
    public void TheTimeIsLookedAtWhenWorkHasAddedUp()
    {
        using var limit = Passed();
        WorkLimit.Check(100); // too little work to look at the clock
        Assert.Throws<WorkLimit.TimeLimitException>(() => WorkLimit.Check(200));
        Assert.Throws<WorkLimit.TimeLimitException>(WorkLimit.CheckNow);
        // the limit is an OperationCanceledException for code that knows nothing of it
        Assert.ThrowsAny<OperationCanceledException>(WorkLimit.CheckNow);
    }

    [Fact]
    public void ACancelledTokenEndsTheWork()
    {
        using var source = new CancellationTokenSource();
        using var limit = WorkLimit.Enter(null, source.Token);
        Assert.NotNull(limit);
        WorkLimit.CheckNow();
        source.Cancel();
        var ex = Assert.Throws<OperationCanceledException>(WorkLimit.CheckNow);
        Assert.Equal(source.Token, ex.CancellationToken);
    }

    [Fact]
    public void ALimitWithinAnotherDoesNotOutlastIt()
    {
        using var source = new CancellationTokenSource();
        using (Passed())
        {
            using (WorkLimit.Enter(TimeSpan.FromHours(1), CancellationToken.None))
                Assert.Throws<WorkLimit.TimeLimitException>(WorkLimit.CheckNow);
            Assert.Throws<WorkLimit.TimeLimitException>(WorkLimit.CheckNow); // the outer limit is back
        }
        WorkLimit.CheckNow(); // and gone
        using (WorkLimit.Enter(null, source.Token))
        using (WorkLimit.Enter(TimeSpan.FromHours(1), CancellationToken.None))
        {
            WorkLimit.CheckNow();
            source.Cancel();
            Assert.Throws<OperationCanceledException>(WorkLimit.CheckNow); // the token of the outer limit
        }
        WorkLimit.CheckNow();
    }

    [Fact]
    public void ALimitBelongsToTheThreadThatEnteredIt()
    {
        using var limit = Passed();
        Exception? other = null;
        var thread = new Thread(() => other = Record.Exception(WorkLimit.CheckNow));
        thread.Start();
        thread.Join();
        Assert.Null(other);
        Assert.Throws<WorkLimit.TimeLimitException>(WorkLimit.CheckNow);
    }

    [Fact]
    public void DecodingAndEncodingImagesLookAtTheLimit()
    {
        var image = new PdfStream(new byte[32 * 32 * 3]);
        image[PdfName.Get("Width")] = new PdfNumber(32);
        image[PdfName.Get("Height")] = new PdfNumber(32);
        image[PdfName.BitsPerComponent] = new PdfNumber(8);
        image[PdfName.ColorSpace] = PdfName.Get("DeviceRGB");
        var decoded = ImageDecoder.Decode(image)!.Value;
        Assert.NotEmpty(PngEncoder.Encode(32, 32, decoded.Rgb));
        using var limit = Passed();
        // not a PdfException: the decoder does not take the limit for damaged data
        Assert.Throws<WorkLimit.TimeLimitException>(() => ImageDecoder.Decode(image));
        Assert.Throws<WorkLimit.TimeLimitException>(() => PngEncoder.Encode(32, 32, decoded.Rgb));
    }
}
