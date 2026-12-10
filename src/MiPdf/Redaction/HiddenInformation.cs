using System.Xml.Linq;
using MiPdf.Forms;
using MiPdf.Objects;
using MiPdf.PdfA;

namespace MiPdf.Redaction;

/// <summary>What <see cref="PdfDocument.RemoveHiddenInformation"/> removes; everything by default.</summary>
public sealed class HiddenInformationOptions
{
    /// <summary>
    /// Metadata (default true): the document information except the title, the dates and the identification of PDF/X;
    /// the XMP metadata of the document except the title, the language, the dates and the identification of standards
    /// (PDF/A, PDF/UA, PDF/X, and Factur-X or ZUGFeRD while files are embedded); and the XMP metadata of pages, images,
    /// fonts and other objects. Removed are thus the author, subject and keywords, the applications that made the
    /// document, the history of its editing and its document IDs.
    /// </summary>
    public bool RemoveMetadata { get; set; } = true;

    /// <summary>
    /// Embedded files (default true): attachments, associated files (<c>/AF</c>), portfolios and file attachment
    /// annotations – an electronic invoice (ZUGFeRD, Factur-X) too.
    /// </summary>
    public bool RemoveAttachments { get; set; } = true;

    /// <summary>
    /// Active content as <see cref="PdfDocument.RemoveActiveContent"/> removes it (default true): JavaScript, actions
    /// that start programs, open files or submit data, XFA forms, media.
    /// </summary>
    public bool RemoveActiveContent { get; set; } = true;

    /// <summary>
    /// Hidden content (default true): the content of hidden layers (optional content hidden when the document is
    /// opened) and the annotations in them, and annotations and form fields marked hidden. Signature fields stay.
    /// </summary>
    public bool RemoveHiddenContent { get; set; } = true;

    /// <summary>
    /// Content outside the crop box of a page, which viewers do not show (default true): text, vector graphics,
    /// images and annotations that lie completely outside it. An image partly inside it stays as it is, with its
    /// hidden part.
    /// </summary>
    public bool RemoveCroppedContent { get; set; } = true;

    /// <summary>
    /// Private data of applications (<c>/PieceInfo</c>, default true), e.g. the editable original that Illustrator
    /// keeps in its PDF files.
    /// </summary>
    public bool RemovePrivateData { get; set; } = true;

    /// <summary>Thumbnail images of pages (<c>/Thumb</c>, and in XMP metadata), which can show the pages as they were (default true).</summary>
    public bool RemoveThumbnails { get; set; } = true;
}

/// <summary>Removes information that the pages do not show (<see cref="PdfDocument.RemoveHiddenInformation"/>).</summary>
internal static class HiddenInformation
{
    private static readonly PdfName OC = PdfName.Get("OC"), OCProperties = PdfName.Get("OCProperties"), PieceInfo = PdfName.Get("PieceInfo"),
        LastModified = PdfName.Get("LastModified"), Thumb = PdfName.Get("Thumb");

    /// <summary>The entries of the document information that stay.</summary>
    private static readonly HashSet<string> KeptInfo = new(StringComparer.Ordinal)
    {
        "Title", "CreationDate", "ModDate", "Trapped", "GTS_PDFXVersion", "GTS_PDFXConformance",
    };

    private static readonly HashSet<string> InvoiceNamespaces = new(StringComparer.Ordinal)
    {
        Invoicing.FacturX.NamespaceUri, "urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#", "urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#",
    };

    private const string PdfXNamespace = "http://www.npes.org/pdfx/ns/id/";

    public static IReadOnlyList<string> Remove(PdfDocument document, HiddenInformationOptions options)
    {
        var removed = new SortedSet<string>(StringComparer.Ordinal);
        // first: pages whose content changes below lose their private data and thumbnails on the way, and marking the
        // document as redacted removes the thumbnails of its metadata – they would not be reported
        if (options.RemovePrivateData || options.RemoveThumbnails)
            foreach (var dictionary in ReachableObjects.Dictionaries(document))
            {
                if (options.RemovePrivateData && dictionary.Remove(PieceInfo))
                {
                    dictionary.Remove(LastModified);
                    removed.Add("private application data");
                }
                if (options.RemoveThumbnails && dictionary.Remove(Thumb)) removed.Add("thumbnails");
                if (options.RemoveThumbnails && dictionary.Get(PdfName.Metadata) is PdfStream metadata && RemoveThumbnails(document, dictionary, metadata))
                    removed.Add("thumbnails");
            }
        // an incremental update would keep all of it in the earlier revision; the thumbnails go only if they should
        document.MarkRedacted(removeThumbnails: options.RemoveThumbnails);
        if (options.RemoveActiveContent || options.RemoveAttachments)
            removed.UnionWith(ActiveContent.Remove(document, options.RemoveActiveContent, options.RemoveAttachments));
        // PDF/A-4f requires an embedded file: without them the document is PDF/A-4
        if (options.RemoveAttachments && document.GetPdfAIdentification() is { Part: 4, Conformance: "F" }
            && document.GetXmpMetadata() is { } identified && XmpMetadata.RemoveConformanceLevel(identified) is { } level)
            document.SetXmpMetadata(level);
        if (options.RemoveHiddenContent) RemoveHiddenContent(document, removed);
        if (options.RemoveCroppedContent) RemoveCroppedContent(document, removed);
        if (options.RemoveMetadata) RemoveMetadata(document, removed);
        return removed.ToList();
    }

    /// <summary>True if an annotation is marked hidden or is in a hidden layer.</summary>
    private static bool IsHidden(PdfDocument document, PdfDictionary annotation) =>
        (annotation.GetInt(PdfName.F) & 2) != 0 || document.IsHiddenContent(annotation[OC]);

    private static void RemoveHiddenContent(PdfDocument document, SortedSet<string> removed)
    {
        bool layers = document.Catalog.ContainsKey(OCProperties);
        // the widgets of the fields that are hidden completely; signature fields stay
        var hiddenWidgets = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (document.GetForm() is { } form)
            foreach (var field in form.Fields)
                if (field is not PdfSignatureField && field.Widgets.Any() && field.Widgets.All(w => IsHidden(document, w.Dictionary)))
                    foreach (var widget in field.Widgets) hiddenWidgets.Add(widget.Dictionary);
        bool Hidden(PdfAnnotation a) => a.Subtype switch
        {
            "Widget" => hiddenWidgets.Contains(a.Dictionary),
            "Popup" => false, // shown or not with the annotation it belongs to
            _ => IsHidden(document, a.Dictionary),
        };

        var options = new RedactionOptions { FillColor = null, RemoveAnnotations = false };
        foreach (var page in document.Pages)
        {
            if (!layers && !page.Annotations.Any(Hidden)) continue;
            var result = PdfRedactor.Limited(page, options, () =>
                PdfRedactor.RedactAreas(page, new List<PdfRectangle>(), options, hiddenContent: layers, removeAnnotation: Hidden));
            if (result.GlyphsRemoved + result.ImagesRemoved + result.PathsRemoved + result.FormsRemoved > 0) removed.Add("hidden layers");
            if (result.AnnotationsRemoved > 0) removed.Add("hidden annotations");
        }
    }

    private static void RemoveCroppedContent(PdfDocument document, SortedSet<string> removed)
    {
        // a glyph goes only when it lies outside completely; partly covered images stay as they are
        var options = new RedactionOptions { FillColor = null, RemoveAnnotations = false, GlyphOverlapThreshold = 0.999 };
        const double Far = 1e9, Tolerance = 0.5;
        foreach (var page in document.Pages)
        {
            var media = page.MediaBox;
            var crop = page.CropBox;
            if (crop.Left - media.Left < Tolerance && crop.Bottom - media.Bottom < Tolerance
                && media.Right - crop.Right < Tolerance && media.Top - crop.Top < Tolerance)
                continue;
            // everything outside the crop box, beyond the media box too: four bands, each of the full height or width,
            // so that what lies outside lies in one of them completely
            var outside = new List<PdfRectangle>
            {
                new(-Far, -Far, crop.Left, Far), new(crop.Right, -Far, Far, Far),
                new(-Far, -Far, Far, crop.Bottom), new(-Far, crop.Top, Far, Far),
            };
            // pop-ups (often placed beside the page) go with the annotation they belong to; form fields stay
            bool Outside(PdfAnnotation a) => a.Subtype is not ("Popup" or "Widget") && a.Rect.Width > 0 && a.Rect.Height > 0
                && !PdfRedactor.Intersects(a.Rect, crop);
            var result = PdfRedactor.Limited(page, options, () =>
                PdfRedactor.RedactAreas(page, outside, options, keepPartlyCoveredImages: true, removeAnnotation: Outside));
            if (result.GlyphsRemoved + result.ImagesRemoved + result.ImagesModified + result.PathsRemoved + result.FormsRemoved
                + result.AnnotationsRemoved > 0)
                removed.Add("cropped content");
        }
    }

    private static void RemoveMetadata(PdfDocument document, SortedSet<string> removed)
    {
        bool pdfx = document.Info.Get(PdfName.Get("GTS_PDFXVersion")) != null;
        if (document.Info.Dictionary is { } info)
        {
            foreach (var key in info.Keys.ToList())
                if (!KeptInfo.Contains(key.Value) && info.Remove(key)) removed.Add("document information");
        }

        byte[]? xmp;
        try
        {
            xmp = document.GetXmpMetadata();
        }
        catch (PdfException)
        {
            xmp = null;
            document.SetXmpMetadata(null);
            removed.Add("XMP metadata");
        }
        if (xmp != null)
        {
            pdfx |= System.Text.Encoding.UTF8.GetString(xmp).Contains(PdfXNamespace, StringComparison.Ordinal);
            // the identification of an electronic invoice stays as long as the invoice is embedded
            bool invoice = document.Attachments.Count > 0;
            var kept = XmpMetadata.KeepOnly(xmp, name => Keep(name, pdfx, invoice), out bool parsed);
            if (!parsed) document.SetXmpMetadata(null);
            else if (kept != null) document.SetXmpMetadata(kept);
            if (!parsed || kept != null) removed.Add("XMP metadata");
        }

        foreach (var dictionary in ReachableObjects.Dictionaries(document))
            if (!ReferenceEquals(dictionary, document.Catalog) && dictionary.Remove(PdfName.Metadata)) removed.Add("XMP metadata of objects");
    }

    /// <summary>The properties of the XMP metadata of the document that stay.</summary>
    private static bool Keep(XName name, bool pdfx, bool invoice) => name.NamespaceName switch
    {
        "http://www.aiim.org/pdfa/ns/id/" or "http://www.aiim.org/pdfua/ns/id/" or PdfXNamespace or "http://www.aiim.org/pdfa/ns/extension/" => true,
        "http://purl.org/dc/elements/1.1/" => name.LocalName is "title" or "format" or "language",
        "http://ns.adobe.com/pdf/1.3/" => name.LocalName is "Trapped" or "PDFVersion",
        "http://ns.adobe.com/xap/1.0/" => name.LocalName is "CreateDate" or "ModifyDate" or "MetadataDate",
        // PDF/X-4 requires them
        "http://ns.adobe.com/xap/1.0/mm/" => pdfx && name.LocalName is "DocumentID" or "VersionID" or "RenditionClass",
        var other => invoice && InvoiceNamespaces.Contains(other),
    };

    private static bool RemoveThumbnails(PdfDocument document, PdfDictionary owner, PdfStream metadata)
    {
        byte[]? updated;
        try
        {
            updated = XmpMetadata.RemoveThumbnails(metadata.GetBytes());
        }
        catch (PdfException)
        {
            return false;
        }
        if (updated == null) return false;
        // the document information is read from the metadata of the document when it has none of its own: a new stream
        if (ReferenceEquals(owner, document.Catalog)) document.SetXmpMetadata(updated);
        else metadata.SetBytes(updated, compress: false);
        return true;
    }
}
