using System.Text.RegularExpressions;
using MiPdf.IO;
using MiPdf.Redaction;

namespace MiPdf;

public sealed partial class PdfDocument
{
    private bool _redacted;

    /// <summary>
    /// Notes that content was redacted, so that the document cannot be saved incrementally; the first time also removes
    /// the thumbnails from the XMP metadata of the document (with <paramref name="removeThumbnails"/>), which show the
    /// first page as it was.
    /// </summary>
    internal void MarkRedacted(bool removeThumbnails = true)
    {
        if (_redacted) return;
        _redacted = true;
        if (!removeThumbnails) return;
        try
        {
            if (GetXmpMetadata() is { } xmp && PdfA.XmpMetadata.RemoveThumbnails(xmp) is { } updated) SetXmpMetadata(updated);
        }
        catch (PdfException)
        {
            // metadata that cannot be decoded: left as it is
        }
    }

    /// <summary>Redacts every occurrence of <paramref name="text"/> (see <see cref="PdfRedactor"/>).</summary>
    public RedactionResult RedactText(string text, StringComparison comparison = StringComparison.Ordinal, RedactionOptions? options = null) =>
        PdfRedactor.RedactText(this, text, comparison, options);

    /// <summary>Redacts every match of <paramref name="pattern"/>, e.g. IBANs or e-mail addresses.</summary>
    public RedactionResult RedactText(Regex pattern, RedactionOptions? options = null) => PdfRedactor.RedactText(this, pattern, options);

    /// <summary>Applies all Redact annotations (see <see cref="PdfRedactor.MarkForRedaction"/>).</summary>
    public RedactionResult ApplyRedactions(RedactionOptions? options = null) => PdfRedactor.ApplyRedactions(this, options);

    /// <summary>
    /// Removes information that the pages do not show but the file keeps, like "Remove hidden information" in Acrobat:
    /// metadata, embedded files, active content, the content of hidden layers and hidden annotations, content outside
    /// the crop box, private data of applications and thumbnails – everything by default, see
    /// <see cref="HiddenInformationOptions"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not removed: text that cannot be seen on the page although it is part of the content – invisible text (the
    /// recognized text of scans), white text or text covered by other content –, comments, the values of form fields,
    /// bookmarks, the title and the logical structure (tags). Use <see cref="RedactText(string, StringComparison, RedactionOptions?)"/>
    /// or <see cref="PdfPage.Redact"/> for such content.
    /// </para>
    /// <para>
    /// Save the document completely afterwards: an incremental update would keep the removed information in the
    /// earlier revision of the file, so <see cref="IO.PdfSaveOptions.Incremental"/> throws, as after redaction. Like
    /// every change of the content, it invalidates signatures.
    /// </para>
    /// </remarks>
    /// <returns>
    /// The kinds of information removed, e.g. "document information", "XMP metadata", "embedded files", "JavaScript",
    /// "hidden layers", "hidden annotations", "cropped content", "private application data", "thumbnails"; empty if the
    /// document had none.
    /// </returns>
    /// <exception cref="PdfException">
    /// The content of a page with hidden or cropped content takes longer than 60 seconds or shows more than 1,000,000
    /// glyphs (<see cref="RedactionOptions.Timeout"/>, <see cref="RedactionOptions.MaxGlyphs"/>); that page and the
    /// ones after it keep their hidden and cropped content.
    /// </exception>
    public IReadOnlyList<string> RemoveHiddenInformation(HiddenInformationOptions? options = null) =>
        HiddenInformation.Remove(this, options ?? new HiddenInformationOptions());

    private void CheckRedactedSave(PdfSaveOptions options)
    {
        if (_redacted && options.Incremental)
            throw new PdfException("Redacted documents must be saved completely (Incremental = false); an incremental update would keep the removed content in the file.");
    }
}

public sealed partial class PdfPage
{
    /// <summary>Removes all content inside <paramref name="areas"/> and covers them (see <see cref="PdfRedactor"/>).</summary>
    public RedactionResult Redact(IEnumerable<PdfRectangle> areas, RedactionOptions? options = null) => PdfRedactor.Redact(this, areas, options);

    /// <summary>Marks an area for later redaction with <see cref="PdfDocument.ApplyRedactions"/>.</summary>
    public PdfAnnotation MarkForRedaction(PdfRectangle area, string? overlayText = null) => PdfRedactor.MarkForRedaction(this, area, overlayText);
}
