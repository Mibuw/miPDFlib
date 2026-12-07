using System.Globalization;

namespace MiPdf.Text;

/// <summary>
/// Runs the work on the content of a page – text extraction, search, layout analysis, redaction, the extraction of
/// paths, rules and images – within its time limit (<see cref="TextExtractionOptions.Timeout"/>,
/// <see cref="Redaction.RedactionOptions.Timeout"/>, <see cref="Content.PathExtractionOptions.Timeout"/>,
/// <see cref="Images.ImageExtractionOptions.Timeout"/>), and words the exceptions of the limits.
/// </summary>
internal static class TextWork
{
    /// <summary>
    /// Runs <paramref name="work"/> within <paramref name="timeout"/>; a time limit reached becomes a
    /// <see cref="PdfException"/> that names the work (<paramref name="what"/>, with {0} for the page) and the option.
    /// </summary>
    public static T Run<T>(PdfPage page, TimeSpan? timeout, string what, string option, Func<T> work) =>
        Run(PageName(page), timeout, what, option, work);

    /// <summary>
    /// As above, for content named by <paramref name="name"/> (e.g. "the appearance"). Within an operation with an
    /// earlier time limit (finding free space extracts the words) the time running out is reported by that one.
    /// </summary>
    public static T Run<T>(string name, TimeSpan? timeout, string what, string option, Func<T> work)
    {
        using var limit = WorkLimit.Enter(timeout, CancellationToken.None);
        try
        {
            return work();
        }
        catch (WorkLimit.TimeLimitException) when (timeout != null && limit is { EndsWithOuter: false })
        {
            string seconds = timeout.Value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
            throw new PdfException(string.Format(CultureInfo.InvariantCulture, what, name) +
                $" exceeds the time limit of {seconds} s ({option}).");
        }
    }

    /// <summary>"page 3", or "the page" for a page that is not (or no longer) in its document.</summary>
    public static string PageName(PdfPage page) =>
        page.Document.PageNumberOf(page) is int number ? "page " + number.ToString(CultureInfo.InvariantCulture) : "the page";

    /// <summary>A number with thousands separators, as the limits are documented.</summary>
    public static string Count(long count) => count.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>"Page 3", or "The page": the page at the start of a sentence.</summary>
    public static string Subject(PdfPage? page)
    {
        string name = page != null ? PageName(page) : "the page";
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>The exception for a page that shows more glyphs than the limit.</summary>
    public static PdfException TooManyGlyphs(PdfPage? page, long limit, string option, string? detail = null) =>
        new($"{Subject(page)} shows more than {Count(limit)} glyphs{detail} ({option}).");

    /// <summary>
    /// The exception for content that restores a graphics state saved more than
    /// <see cref="Content.ContentLimits.MaxNesting"/> levels further out (see <see cref="Content.BoundedStack{T}"/>),
    /// where the work cannot go on without knowing that state.
    /// </summary>
    public static PdfException NestedTooDeeply(PdfPage? page, string consequence) =>
        new($"{Subject(page)} restores graphics states nested more than {Count(Content.ContentLimits.MaxNesting)} deep; {consequence}.");
}
