using System.Text;
using System.Text.RegularExpressions;
using MiPdf.Content;
using MiPdf.Fonts;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Text;

namespace MiPdf.Redaction;

/// <summary>Options for redaction.</summary>
public sealed class RedactionOptions
{
    /// <summary>Color of the boxes drawn over redacted areas (default black); null draws nothing.</summary>
    public PdfColor? FillColor { get; set; } = PdfColor.Black;

    /// <summary>Optional text drawn into each box (e.g. "REDACTED").</summary>
    public string? OverlayText { get; set; }

    /// <summary>
    /// Font of the <see cref="OverlayText"/> (default Helvetica, a standard font that is not embedded); the size is
    /// fitted to each box. Use a font from a font file (<see cref="PdfTrueTypeFont"/>) in PDF/A, PDF/UA and PDF/X
    /// documents: these require embedded fonts, and redaction with an overlay text in a standard font throws a
    /// <see cref="PdfException"/> before anything is redacted.
    /// </summary>
    public PdfFont OverlayFont { get; set; } = PdfStandardFont.Helvetica;

    /// <summary>Color of the <see cref="OverlayText"/> (default white).</summary>
    public PdfColor OverlayTextColor { get; set; } = PdfColor.White;

    /// <summary>Remove annotations and form fields that intersect a redacted area (default true).</summary>
    public bool RemoveAnnotations { get; set; } = true;

    /// <summary>Remove vector graphics (paths) that lie completely inside a redacted area (default true).</summary>
    public bool RemoveVectorGraphics { get; set; } = true;

    /// <summary>A glyph is removed when this share of its box overlaps a redacted area (default 0.3).</summary>
    public double GlyphOverlapThreshold { get; set; } = 0.3;

    /// <summary>
    /// The longest time redacting a page may take, the search for the text to redact included (default 60 seconds);
    /// null for no time limit. A page that takes longer is given up with a <see cref="PdfException"/> and is not
    /// redacted; the pages before it are. Do not save a document after such an exception as if it were redacted.
    /// Ordinary pages take milliseconds, but a page can be built to take hours – content drawn again and again through
    /// forms that draw each other – and no limit on the size of the file prevents that.
    /// </summary>
    public TimeSpan? Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The most glyphs the content of a page may show, counted each time a form is drawn (default 1,000,000); null for
    /// no limit. Each copy of a form that redaction makes (a form drawn at several places is copied for each place it
    /// is redacted at) counts as ten glyphs. A page that shows more is given up with a <see cref="PdfException"/> and
    /// is not redacted, as for <see cref="Timeout"/>. The densest ordinary pages show some ten thousand glyphs.
    /// </summary>
    public int? MaxGlyphs { get; set; } = 1_000_000;

    internal void Validate()
    {
        if (Timeout is { } timeout && timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(Timeout), "Timeout must be positive.");
        if (MaxGlyphs is <= 0) throw new ArgumentOutOfRangeException(nameof(MaxGlyphs), "MaxGlyphs must be positive.");
    }

    internal RedactionOptions WithOverlayText(string? overlayText) => overlayText == OverlayText ? this : new RedactionOptions
    {
        FillColor = FillColor,
        OverlayText = overlayText,
        OverlayFont = OverlayFont,
        OverlayTextColor = OverlayTextColor,
        RemoveAnnotations = RemoveAnnotations,
        RemoveVectorGraphics = RemoveVectorGraphics,
        GlyphOverlapThreshold = GlyphOverlapThreshold,
        Timeout = Timeout,
        MaxGlyphs = MaxGlyphs,
    };
}

/// <summary>What a redaction removed.</summary>
public sealed class RedactionResult
{
    /// <summary>Number of text glyphs removed.</summary>
    public int GlyphsRemoved { get; internal set; }

    /// <summary>Images removed completely (inside an area, or not decodable for partial redaction, e.g. JPEG).</summary>
    public int ImagesRemoved { get; internal set; }

    /// <summary>Images whose pixels inside the areas were blacked out.</summary>
    public int ImagesModified { get; internal set; }

    /// <summary>Number of filled or stroked paths removed (see <see cref="RedactionOptions.RemoveVectorGraphics"/>).</summary>
    public int PathsRemoved { get; internal set; }

    /// <summary>Number of annotations and form fields removed (a form field counts once, whatever its number of widgets).</summary>
    public int AnnotationsRemoved { get; internal set; }

    /// <summary>
    /// Number of texts removed from the logical structure (tags): the alternate, replacement and expansion texts
    /// (<c>/Alt</c>, <c>/ActualText</c>, <c>/E</c>) of structure elements whose content was redacted and of the
    /// elements around them, and for text redaction (<c>RedactText</c>) also every such text and title (<c>/T</c>) that
    /// contains a match.
    /// </summary>
    public int StructureTextsRemoved { get; internal set; }

    /// <summary>
    /// Number of texts outside the pages in which text redaction (<c>RedactText</c>) replaced matches or that it
    /// removed: bookmark titles (and their web links), entries of the document information, values of XMP metadata,
    /// prefixes of page labels, names of layers, and the data of XFA forms.
    /// </summary>
    public int DocumentTextsRedacted { get; internal set; }

    /// <summary>
    /// Number of embedded files that text redaction (<c>RedactText</c>) removed because their name, file name or
    /// description contains a match (file attachment annotations are counted in <see cref="AnnotationsRemoved"/>).
    /// </summary>
    public int AttachmentsRemoved { get; internal set; }

    /// <summary>Forms removed completely (those in hidden layers, and those nested too deeply to be read).</summary>
    internal int FormsRemoved { get; set; }

    /// <summary>Uses of a form inside itself that were removed (the renderer does not draw them).</summary>
    internal int FormCyclesCut { get; set; }

    /// <summary>Messages about content that could not be redacted as intended, e.g. images that had to be removed completely.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    private readonly List<string> _warnings = new();

    internal void AddWarning(string warning) => _warnings.Add(LogText.Escape(warning));

    internal void Add(RedactionResult other)
    {
        GlyphsRemoved += other.GlyphsRemoved;
        ImagesRemoved += other.ImagesRemoved;
        ImagesModified += other.ImagesModified;
        PathsRemoved += other.PathsRemoved;
        AnnotationsRemoved += other.AnnotationsRemoved;
        StructureTextsRemoved += other.StructureTextsRemoved;
        DocumentTextsRedacted += other.DocumentTextsRedacted;
        AttachmentsRemoved += other.AttachmentsRemoved;
        FormsRemoved += other.FormsRemoved;
        FormCyclesCut += other.FormCyclesCut;
        _warnings.AddRange(other.Warnings);
    }

    /// <summary>Returns the counters as a single line, for logging.</summary>
    public override string ToString() =>
        $"glyphs={GlyphsRemoved}, images removed={ImagesRemoved}, images modified={ImagesModified}, paths={PathsRemoved}, " +
        $"annotations={AnnotationsRemoved}, structure texts={StructureTextsRemoved}, document texts={DocumentTextsRedacted}, " +
        $"attachments={AttachmentsRemoved}";
}

/// <summary>
/// True redaction: the content inside the given areas is removed from the page content (text glyphs, image pixels,
/// vector graphics, annotations, form fields, also inside form XObjects) and covered with boxes. The document must
/// then be saved completely (not incrementally), so that the removed content is not kept in older revisions.
/// </summary>
/// <example>
/// <code>
/// using var doc = PdfDocument.Open("contract.pdf");
/// doc.RedactText("John Smith");
/// doc.RedactText(new Regex(@"AT\d{2}(?: ?\d{4}){4}"));        // IBANs
/// doc.GetPage(1).Redact(new[] { new PdfRectangle(72, 700, 300, 720) });
/// doc.Save("contract-redacted.pdf");
/// </code>
/// </example>
public static class PdfRedactor
{
    /// <summary>Redacts areas (in default user space, i.e. page coordinates) of a page.</summary>
    /// <exception cref="PdfException">The content of the page takes longer than <see cref="RedactionOptions.Timeout"/>
    /// or shows more than <see cref="RedactionOptions.MaxGlyphs"/>; the page is not redacted.</exception>
    public static RedactionResult Redact(PdfPage page, IEnumerable<PdfRectangle> areas, RedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(areas);
        options ??= new RedactionOptions();
        options.Validate();
        if (options.OverlayText is { Length: > 0 }) page.Document.RequireEmbeddedFont(options.OverlayFont, "RedactionOptions.OverlayFont");
        var list = areas.Where(a => a.Width > 0 && a.Height > 0).ToList();
        if (list.Count == 0) return new RedactionResult();
        return Limited(page, options, () => RedactAreas(page, list, options));
    }

    /// <summary>Runs the redaction of a page within <see cref="RedactionOptions.Timeout"/>.</summary>
    internal static T Limited<T>(PdfPage page, RedactionOptions options, Func<T> redact) =>
        TextWork.Run(page, options.Timeout, "Redacting {0}", "RedactionOptions.Timeout", redact);

    /// <summary>
    /// Removes the content inside <paramref name="list"/> from a page and covers the areas – those of
    /// <paramref name="boxes"/> if it is given. With <paramref name="hiddenContent"/> also the content of hidden layers;
    /// with <paramref name="keepPartlyCoveredImages"/> images that the areas cover only partly stay as they are.
    /// <paramref name="removeAnnotation"/> selects the annotations to remove instead of those intersecting the areas.
    /// Without boxes to draw the content of the page is replaced only if something was removed.
    /// </summary>
    internal static RedactionResult RedactAreas(PdfPage page, List<PdfRectangle> list, RedactionOptions options, bool hiddenContent = false,
        bool keepPartlyCoveredImages = false, Func<PdfAnnotation, bool>? removeAnnotation = null, List<PdfRectangle>? boxes = null)
    {
        boxes ??= list;
        var result = new RedactionResult();
        page.Document.PrepareFontsForReading();
        if (list.Count > 0) page.Document.MarkRedacted();

        var resources = page.Resources;
        var tree = new AreaTree(list);
        var redactor = new ContentRedactor(page, tree, options, result)
        {
            StructKey = page.Dictionary.Get(PdfName.Get("StructParents")) is PdfNumber key ? key.IntValue : null,
            RemoveHiddenContent = hiddenContent,
            KeepPartlyCoveredImages = keepPartlyCoveredImages,
        };
        var content = redactor.Rewrite(page.GetContentBytes(), resources, Matrix.Identity, 0);
        bool covers = boxes.Count > 0 && (options.FillColor != null || options.OverlayText is { Length: > 0 });
        if (covers || redactor.Changed)
        {
            page.Document.MarkRedacted();
            page.SetContent(content);
            // a thumbnail shows the page as it was, and the private data of the application that made it (Illustrator,
            // for example) can hold the whole original
            page.Dictionary.Remove(PdfName.Get("Thumb"));
            page.Dictionary.Remove(PdfName.Get("PieceInfo"));
        }

        var removed = new HashSet<int>(redactor.RemovedObjects);
        var touchedObjects = new HashSet<int>(redactor.TouchedObjects);
        if (removeAnnotation != null)
            RemoveAnnotations(page, removeAnnotation, result, removed, touchedObjects);
        else if (options.RemoveAnnotations)
        {
            RemoveAnnotations(page, a =>
            {
                int budget = 4096; // beyond it the annotation is removed: only contrived documents get there
                return tree.Any(a.Rect, static (r, area) => Intersects(area, r), static (_, _) => true, ref budget) || budget < 0;
            }, result, removed, touchedObjects);
        }
        // the logical structure keeps texts of the content (alternate and replacement texts) and references to objects
        StructureRedactor.Redact(page.Document, redactor.TouchedContent, touchedObjects, removed, null, result);

        if (boxes.Count > 0 && (options.FillColor != null || options.OverlayText != null))
        {
            using var canvas = page.GetCanvas();
            // in a tagged document the boxes are artifacts, not content of the logical structure (PDF/UA)
            bool tagged = page.Document.IsTagged || page.Document.Catalog.ContainsKey(PdfName.Get("StructTreeRoot"));
            if (tagged) canvas.BeginArtifact();
            canvas.SaveState();
            foreach (var area in boxes)
            {
                if (options.FillColor is { } f) canvas.SetFillColor(f).Rectangle(area).Fill();
                if (options.OverlayText is { Length: > 0 } text)
                {
                    double size = Math.Min(area.Height * 0.7, area.Width / Math.Max(1, options.OverlayFont.GetTextWidth(text, 1)) * 0.9);
                    if (size >= 3)
                        canvas.DrawText(text, options.OverlayFont, size, area.Left + area.Width / 2,
                            area.Bottom + (area.Height - options.OverlayFont.CapHeight * size / 1000) / 2, options.OverlayTextColor, TextAlignment.Center);
                }
            }
            canvas.RestoreState();
            if (tagged) canvas.EndArtifact();
        }
        return result;
    }

    /// <summary>
    /// Redacts every occurrence of <paramref name="text"/> in the document: in the page content; – wherever it is on
    /// the page – in the texts of annotations and in the values of form fields (which are removed, see
    /// <see cref="RedactionOptions.RemoveAnnotations"/>) and in the texts of the logical structure (tags); and outside
    /// the pages (see <see cref="RedactionResult.DocumentTextsRedacted"/> and <see cref="RedactionResult.AttachmentsRemoved"/>),
    /// where the occurrences are replaced with <see cref="RedactionOptions.OverlayText"/> (or removed if it is null).
    /// The content of embedded files and JavaScript are not searched (see <see cref="RedactionResult.Warnings"/>).
    /// A match in a hidden layer that no visible text overlaps is removed without a box, which would show where it was.
    /// </summary>
    /// <exception cref="PdfException">The content of a page takes longer than <see cref="RedactionOptions.Timeout"/>
    /// or shows more than <see cref="RedactionOptions.MaxGlyphs"/>; that page and the ones after it are not redacted.</exception>
    public static RedactionResult RedactText(PdfDocument document, string text, StringComparison comparison = StringComparison.Ordinal, RedactionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        string replacement = options?.OverlayText ?? "";
        return RedactMatches(document, PdfTextExtractor.Matcher(text, comparison), s => s.Contains(text, comparison),
            s => s.Replace(text, replacement, comparison), options);
    }

    /// <summary>
    /// Redacts every match of <paramref name="pattern"/> (matched per text line) in the document: in the page content;
    /// – wherever it is on the page – in the texts of annotations and in the values of form fields (which are removed,
    /// see <see cref="RedactionOptions.RemoveAnnotations"/>) and in the texts of the logical structure (tags); and
    /// outside the pages (see <see cref="RedactionResult.DocumentTextsRedacted"/> and
    /// <see cref="RedactionResult.AttachmentsRemoved"/>), where the matches are replaced with
    /// <see cref="RedactionOptions.OverlayText"/> (or removed if it is null). The content of embedded files and
    /// JavaScript are not searched (see <see cref="RedactionResult.Warnings"/>).
    /// </summary>
    /// <exception cref="PdfException">The content of a page takes longer than <see cref="RedactionOptions.Timeout"/>
    /// or shows more than <see cref="RedactionOptions.MaxGlyphs"/>; that page and the ones after it are not redacted.</exception>
    public static RedactionResult RedactText(PdfDocument document, Regex pattern, RedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        string replacement = options?.OverlayText ?? "";
        // per line, as on the pages (^ and $ at line breaks), then in the whole text (a match across lines)
        string Replace(string s) => pattern.Replace(
            string.Concat(LineBreaks.Split(s).Select(part => part is "\r\n" or "\r" or "\n" ? part : pattern.Replace(part, _ => replacement))),
            _ => replacement);
        return RedactMatches(document, PdfTextExtractor.Matcher(pattern), s => pattern.IsMatch(s) || s.Split('\r', '\n').Any(pattern.IsMatch),
            Replace, options);
    }

    private static readonly Regex LineBreaks = new(@"(\r\n|\r|\n)", RegexOptions.CultureInvariant);

    private static PdfRectangle Widen(PdfRectangle r) => new(r.Left - 0.5, r.Bottom - 0.5, r.Right + 0.5, r.Top + 0.5);

    private static RedactionResult RedactMatches(PdfDocument document, Func<string, List<(int Index, int Length)>> matcher,
        Func<string, bool> matches, Func<string, string> replace, RedactionOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new RedactionOptions();
        options.Validate();
        if (options.OverlayText is { Length: > 0 }) document.RequireEmbeddedFont(options.OverlayFont, "RedactionOptions.OverlayFont");
        var total = new RedactionResult();
        foreach (var page in document.Pages)
        {
            // the search and the redaction of a page share its time limit
            var result = Limited(page, options, () =>
            {
                var matches = PdfTextExtractor.FindMatches(page, matcher, options.MaxGlyphs, "RedactionOptions.MaxGlyphs");
                var hits = matches.Select(m => Widen(m.Bounds)).ToList();
                // text in hidden layers is removed without a box, which would show where it was: the page looks as before
                var boxes = matches.Where(m => !m.Hidden).Select(m => Widen(m.Bounds)).ToList();
                return hits.Count > 0 ? RedactAreas(page, hits, options, boxes: boxes) : null;
            });
            if (result != null) total.Add(result);
        }

        // the same text outside the page content: notes, form values and the texts of the tags
        var found = new RedactionResult();
        var removed = new HashSet<int>();
        var touched = new HashSet<int>();
        if (options.RemoveAnnotations)
        {
            if (document.GetForm() is { } form)
                foreach (var field in form.Fields.ToList())
                {
                    bool match = field is PdfSignatureField signature
                        ? signature.SignatureDictionary is { } value && SignatureTexts.Any(key => value.GetText(key) is { } t && matches(t))
                        : field.Value is { } text && matches(text);
                    if (!match && !(field.ToolTip is { } tip && matches(tip))) continue;
                    foreach (var widget in field.Widgets)
                    {
                        if (document.GetReference(widget.Dictionary) is { } r) removed.Add(r.ObjectNumber);
                        if (widget.Dictionary.Get(StructParent) is PdfNumber key) touched.Add(key.IntValue);
                    }
                    if (field is PdfSignatureField { SignatureDictionary: { } signed }) RemovePermissions(document, signed);
                    form.RemoveField(field);
                    found.AnnotationsRemoved++;
                }
            foreach (var page in document.Pages)
                RemoveAnnotations(page, a => a.Subtype != "Widget" && AnnotationMatches(a, matches), found, removed, touched);
        }
        StructureRedactor.Redact(document, Array.Empty<(int, int)>(), touched, removed, matches, found);
        // bookmarks, document information, XMP metadata, page labels, layer names, embedded files, XFA forms
        DocumentTextRedactor.Redact(document, matches, replace, found);
        if (found.AnnotationsRemoved > 0 || found.StructureTextsRemoved > 0 || found.DocumentTextsRedacted > 0 || found.AttachmentsRemoved > 0)
            document.MarkRedacted();
        total.Add(found);
        return total;
    }

    private static readonly PdfName StructParent = PdfName.Get("StructParent");

    /// <summary>The texts of an annotation: contents, author or title, subject, rich text.</summary>
    private static readonly PdfName[] AnnotationTexts = { PdfName.Contents, PdfName.Get("T"), PdfName.Get("Subj"), PdfName.Get("RC") };

    /// <summary>The texts of a signature: the name of the signer, the reason, the location and the contact information.</summary>
    private static readonly PdfName[] SignatureTexts = { PdfName.Name, PdfName.Get("Reason"), PdfName.Get("Location"), PdfName.Get("ContactInfo") };

    /// <summary>
    /// True if a text of the annotation contains a match, the file of a file attachment (its name or description), or
    /// the address of a web or mail link.
    /// </summary>
    private static bool AnnotationMatches(PdfAnnotation annotation, Func<string, bool> matches)
    {
        var dictionary = annotation.Dictionary;
        if (AnnotationTexts.Any(key => dictionary.GetText(key) is { } t && matches(t))) return true;
        if (dictionary.Get(PdfName.Get("FS")) is PdfDictionary spec && DocumentTextRedactor.FileMatches(spec, null, matches)) return true;
        return dictionary.Get(PdfName.Get("A")) is PdfDictionary action && DocumentTextRedactor.UriMatches(action, matches);
    }

    /// <summary>Removes the permissions (/Perms of the catalog: DocMDP, UR3) that refer to a removed signature.</summary>
    private static void RemovePermissions(PdfDocument document, PdfDictionary signature)
    {
        if (document.Catalog.GetDictionary(PdfName.Get("Perms")) is not { } permissions) return;
        foreach (var key in permissions.Keys.ToList())
            if (ReferenceEquals(permissions.Get(key), signature)) permissions.Remove(key);
        if (!permissions.Keys.Any()) document.Catalog.Remove(PdfName.Get("Perms"));
    }

    /// <summary>Marks an area for redaction with a Redact annotation (reviewable before <see cref="ApplyRedactions"/>).</summary>
    public static PdfAnnotation MarkForRedaction(PdfPage page, PdfRectangle area, string? overlayText = null)
    {
        var dict = new PdfDictionary();
        dict[PdfName.Subtype] = PdfName.Get("Redact");
        dict[PdfName.Rect] = PdfArray.FromRectangle(area);
        dict[PdfName.Get("QuadPoints")] = PdfArray.FromNumbers(area.Left, area.Top, area.Right, area.Top, area.Left, area.Bottom, area.Right, area.Bottom);
        dict[PdfName.Get("IC")] = PdfArray.FromNumbers(0, 0, 0);
        dict[PdfName.C] = PdfArray.FromNumbers(1, 0, 0);
        if (overlayText != null) dict.SetText(PdfName.Get("OverlayText"), overlayText);
        dict.Set(PdfName.F, 4);
        return page.AddAnnotation(dict);
    }

    /// <summary>
    /// Applies all Redact annotations of the document and removes them. The /OverlayText of an annotation takes
    /// precedence over <see cref="RedactionOptions.OverlayText"/>; all other settings come from <paramref name="options"/>.
    /// </summary>
    /// <exception cref="PdfException">The content of a page takes longer than <see cref="RedactionOptions.Timeout"/>
    /// or shows more than <see cref="RedactionOptions.MaxGlyphs"/>; that page keeps its Redact annotations, and it and
    /// the pages after it are not redacted.</exception>
    public static RedactionResult ApplyRedactions(PdfDocument document, RedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new RedactionOptions();
        options.Validate();
        // before anything is redacted: an overlay text in a standard font would break PDF/A, PDF/UA and PDF/X
        if (options.OverlayFont is PdfStandardFont && document.Pages.Any(p => p.Annotations.Any(a => a.Subtype == "Redact"
                && (a.Dictionary.GetText(PdfName.Get("OverlayText")) ?? options.OverlayText) is { Length: > 0 })))
            document.RequireEmbeddedFont(options.OverlayFont, "RedactionOptions.OverlayFont");
        var total = new RedactionResult();
        foreach (var page in document.Pages)
        {
            var marks = page.Annotations.Where(a => a.Subtype == "Redact").ToList();
            if (marks.Count == 0) continue;
            var areas = new List<(PdfRectangle Area, string? Overlay)>();
            foreach (var mark in marks)
            {
                string? overlay = mark.Dictionary.GetText(PdfName.Get("OverlayText")) ?? options.OverlayText;
                if (mark.Dictionary.GetArray(PdfName.Get("QuadPoints")) is { Count: >= 8 } q)
                {
                    for (int i = 0; i + 7 < q.Count; i += 8)
                    {
                        var xs = new[] { q.GetDouble(i), q.GetDouble(i + 2), q.GetDouble(i + 4), q.GetDouble(i + 6) };
                        var ys = new[] { q.GetDouble(i + 1), q.GetDouble(i + 3), q.GetDouble(i + 5), q.GetDouble(i + 7) };
                        areas.Add((new PdfRectangle(xs.Min(), ys.Min(), xs.Max(), ys.Max()), overlay));
                    }
                }
                else areas.Add((mark.Rect, overlay));
                page.RemoveAnnotation(mark);
            }
            try
            {
                // one pass per overlay text, so every mark keeps its own text; all of them within the time limit of the page
                total.Add(Limited(page, options, () =>
                {
                    var result = new RedactionResult();
                    foreach (var group in areas.GroupBy(a => a.Overlay))
                    {
                        var list = group.Select(a => a.Area).Where(a => a.Width > 0 && a.Height > 0).ToList();
                        if (list.Count > 0) result.Add(RedactAreas(page, list, options.WithOverlayText(group.Key)));
                    }
                    return result;
                }));
            }
            catch (PdfException)
            {
                // the page is not redacted (or only by some of its marks): the marks stay, so that it can be redacted again
                foreach (var mark in marks) page.AddAnnotation(mark.Dictionary);
                throw;
            }
        }
        return total;
    }

    /// <summary>
    /// Removes the annotations that <paramref name="remove"/> selects (for widgets: their form fields), and with them
    /// their pop-ups and replies, which refer to them. Collects the object numbers of what was removed, and the
    /// <c>/StructParent</c> keys by which the logical structure refers to it.
    /// </summary>
    internal static void RemoveAnnotations(PdfPage page, Func<PdfAnnotation, bool> remove, RedactionResult result,
        HashSet<int> removed, HashSet<int> structParents)
    {
        var form = page.Document.GetForm();
        var gone = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Note(PdfAnnotation annotation)
        {
            gone.Add(annotation.Dictionary);
            if (annotation.Reference is { } r) removed.Add(r.ObjectNumber);
            if (annotation.Dictionary.Get(StructParent) is PdfNumber key) structParents.Add(key.IntValue);
        }
        foreach (var annotation in page.Annotations.ToList())
        {
            if (!remove(annotation)) continue;
            if (annotation.Subtype == "Widget" && form != null)
            {
                var field = form.Fields.FirstOrDefault(f => f.Widgets.Any(w => ReferenceEquals(w.Dictionary, annotation.Dictionary)));
                if (field != null)
                {
                    foreach (var widget in field.Widgets)
                        Note(new PdfAnnotation(widget.Dictionary, page.Document.GetReference(widget.Dictionary)));
                    form.RemoveField(field);
                    result.AnnotationsRemoved++;
                    continue;
                }
            }
            Note(annotation);
            page.RemoveAnnotation(annotation);
            result.AnnotationsRemoved++;
        }
        if (gone.Count == 0) return;
        // a pop-up (/Parent) or a reply (/IRT) would keep the removed annotation, with its text, in the file
        for (bool more = true; more;)
        {
            more = false;
            foreach (var annotation in page.Annotations.ToList())
            {
                if (annotation.Dictionary.Get(PdfName.Parent) is PdfDictionary parent && gone.Contains(parent)
                    || annotation.Dictionary.Get(PdfName.Get("IRT")) is PdfDictionary replyTo && gone.Contains(replyTo))
                {
                    Note(annotation);
                    page.RemoveAnnotation(annotation);
                    more = true;
                }
            }
        }
    }

    internal static bool Intersects(PdfRectangle a, PdfRectangle b) =>
        a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;
}

/// <summary>Rewrites a content stream without the content inside the redacted areas.</summary>
internal sealed class ContentRedactor
{
    // at most this many boxes of the tree are looked at for one question; beyond it the answer is the one that removes
    // more (only contrived documents get there: real ones need a few dozen)
    private const int MaxBoxesPerQuestion = 4096;

    // a copy of a form counts as this many glyphs against RedactionOptions.MaxGlyphs (about the memory it takes)
    private const int GlyphsPerCopy = 10;

    private readonly PdfPage _page;
    private readonly PdfDocument _document;
    private readonly AreaTree _areas;
    private readonly RedactionOptions _options;
    private readonly RedactionResult _result;
    private readonly Dictionary<PdfDictionary, FontDecoder> _decoders = new(ReferenceEqualityComparer.Instance);
    private readonly PdfObjectSerializer _serializer = new();

    // the glyphs shown so far (forms counted each time they are drawn, copies of forms as GlyphsPerCopy), and the most
    // the options allow
    private long _shown;
    private readonly long _maxGlyphs;

    public ContentRedactor(PdfPage page, AreaTree areas, RedactionOptions options, RedactionResult result)
    {
        _page = page;
        _document = page.Document;
        _areas = areas;
        _options = options;
        _result = result;
        _maxGlyphs = options.MaxGlyphs ?? long.MaxValue;
    }

    /// <summary>Counts glyphs (or their equivalent) against <see cref="RedactionOptions.MaxGlyphs"/>.</summary>
    private void Count(int glyphs)
    {
        if ((_shown += glyphs) > _maxGlyphs)
            throw TextWork.TooManyGlyphs(_page, _maxGlyphs, "RedactionOptions.MaxGlyphs", ", counting each copy of a form that redaction makes as ten");
    }

    /// <summary>The <c>/StructParents</c> key of the content being rewritten, to which its MCIDs refer; null if none.</summary>
    public int? StructKey { get; set; }

    /// <summary>Also remove the content of hidden layers (optional content hidden in the default configuration).</summary>
    public bool RemoveHiddenContent { get; init; }

    /// <summary>Keep images (and inline images) that the areas cover only partly, instead of clearing their pixels in the areas.</summary>
    public bool KeepPartlyCoveredImages { get; init; }

    /// <summary>True if anything was removed or replaced.</summary>
    public bool Changed => Removed > 0;

    // inside a marked-content sequence of a hidden layer (with RemoveHiddenContent)
    private bool _hidden;

    private static readonly PdfName OC = PdfName.Get("OC");

    /// <summary>Marked content (structure key, MCID) from which something was removed.</summary>
    public HashSet<(int Key, int Mcid)> TouchedContent { get; } = new();

    /// <summary>The <c>/StructParent</c> keys of images that were removed or changed.</summary>
    public HashSet<int> TouchedObjects { get; } = new();

    /// <summary>Object numbers of images that were removed or replaced by a redacted copy.</summary>
    public HashSet<int> RemovedObjects { get; } = new();

    private int Removed => _result.GlyphsRemoved + _result.ImagesRemoved + _result.ImagesModified + _result.PathsRemoved + _result.FormsRemoved
        + _result.FormCyclesCut;

    // forms are read as deep as the renderer draws them and the text extractor reads them: 16 levels below the page
    private const int MaxFormDepth = 16;

    // the forms being rewritten, to find a form drawn inside itself (directly or through other forms)
    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);

    // without areas (hidden layers only), what goes from a form does not depend on where it is drawn: the name to draw
    // for each form and resource dictionary, so that a form drawn a thousand times gets one copy and not a thousand
    private readonly Dictionary<(PdfDictionary Resources, PdfStream Form), PdfName> _formsWithoutAreas = new();

    /// <summary>True if a <c>BDC</c> begins content of a hidden layer (<c>/OC</c> with a group or membership that is hidden).</summary>
    private bool BeginsHiddenLayer(IReadOnlyList<PdfObject> operands, PdfDictionary? resources) =>
        operands.Count >= 2 && operands[0] is PdfName { Value: "OC" }
        && _document.IsHiddenContent(operands[1] is PdfName property ? resources?.GetDictionary(PdfName.Get("Properties"))?[property] : operands[1]);

    /// <summary>The MCID of a <c>BDC</c> (properties inline or in the resources), or null.</summary>
    private static int? Mcid(IReadOnlyList<PdfObject> operands, PdfDictionary? resources)
    {
        if (operands.Count < 2) return null;
        var properties = operands[1] is PdfName name ? resources?.GetDictionary(PdfName.Get("Properties"))?.GetDictionary(name) : operands[1].Resolve() as PdfDictionary;
        return properties?.Get(PdfName.Get("MCID")) is PdfNumber id ? id.IntValue : null;
    }

    private sealed class State
    {
        public Matrix Ctm = Matrix.Identity;
        public PdfDictionary? Font;
        public double FontSize = 1, CharSpacing, WordSpacing, HorizontalScale = 1, Leading, Rise;
        public State Clone() => (State)MemberwiseClone();
    }

    public byte[] Rewrite(byte[] content, PdfDictionary? resources, Matrix ctm, int depth)
    {
        var output = new MemoryStream();
        var gs = new State { Ctm = ctm };
        var stack = new BoundedStack<State>();
        Matrix tm = Matrix.Identity, tlm = Matrix.Identity;
        var path = new List<(double X, double Y)>();
        var pathOps = new List<ContentOperation>();
        var usedNames = new HashSet<PdfName>();
        var replacedNames = new HashSet<PdfName>();
        // marked content: the MCID in effect, to find the structure elements of what is removed, and whether it is in a
        // hidden layer
        var marked = new BoundedStack<int>();
        var hiddenStack = new BoundedStack<bool>();
        int mcid = -1, seen = Removed;
        void Note()
        {
            if (Removed == seen) return;
            seen = Removed;
            if (StructKey is int key && mcid >= 0) TouchedContent.Add((key, mcid));
        }

        foreach (var op in ContentParser.Parse(content))
        {
            // forms drawn again and again make the work of a page grow without the file growing
            WorkLimit.Check();
            Note();
            var o = op.Operands;
            switch (op.Operator)
            {
                case "BDC":
                    marked.Push(mcid);
                    mcid = Mcid(o, resources) ?? mcid;
                    hiddenStack.Push(_hidden);
                    if (RemoveHiddenContent && !_hidden && BeginsHiddenLayer(o, resources)) _hidden = true;
                    break;
                case "BMC":
                    marked.Push(mcid);
                    hiddenStack.Push(_hidden);
                    break;
                case "EMC":
                    if (marked.TryPop(out int outer)) mcid = outer;
                    if (hiddenStack.TryPop(out bool wasHidden)) _hidden = wasHidden;
                    // whether the content from here on is in a hidden layer is unknown: it must not stay
                    else if (hiddenStack.Lost && RemoveHiddenContent) throw TextWork.NestedTooDeeply(_page, "which content is in hidden layers cannot be determined");
                    break;
                case "sh":
                    if (_hidden)
                    {
                        _result.PathsRemoved++;
                        continue;
                    }
                    break;
                case "q":
                    stack.Push(gs.Clone());
                    break;
                case "Q":
                    if (stack.TryPop(out var saved)) gs = saved;
                    // where the content is drawn from here on is unknown: redaction must not miss it
                    else if (stack.Lost) throw TextWork.NestedTooDeeply(_page, "what lies in the areas to redact cannot be determined");
                    break;
                case "cm":
                    if (o.Count >= 6) gs.Ctm = new Matrix(N(o, 0), N(o, 1), N(o, 2), N(o, 3), N(o, 4), N(o, 5)).Multiply(gs.Ctm);
                    break;
                case "BT":
                    tm = tlm = Matrix.Identity;
                    break;
                case "Tf":
                    if (o.Count >= 2)
                    {
                        gs.Font = o[0] is PdfName fn ? resources?.GetDictionary(PdfName.Font)?.GetDictionary(fn) : null;
                        gs.FontSize = N(o, 1);
                    }
                    break;
                case "Tc": gs.CharSpacing = N(o, 0); break;
                case "Tw": gs.WordSpacing = N(o, 0); break;
                case "Tz": gs.HorizontalScale = N(o, 0) / 100; break;
                case "TL": gs.Leading = N(o, 0); break;
                case "Ts": gs.Rise = N(o, 0); break;
                case "Td":
                    tlm = Matrix.Translate(N(o, 0), N(o, 1)).Multiply(tlm);
                    tm = tlm;
                    break;
                case "TD":
                    gs.Leading = -N(o, 1);
                    tlm = Matrix.Translate(N(o, 0), N(o, 1)).Multiply(tlm);
                    tm = tlm;
                    break;
                case "Tm":
                    if (o.Count >= 6) tm = tlm = new Matrix(N(o, 0), N(o, 1), N(o, 2), N(o, 3), N(o, 4), N(o, 5));
                    break;
                case "T*":
                    tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                    tm = tlm;
                    break;
                case "Tj":
                case "'":
                case "\"":
                case "TJ":
                    WriteText(output, op, gs, ref tm, ref tlm);
                    continue;
                case "Do":
                    if (o.Count >= 1 && o[0] is PdfName name && resources?.GetDictionary(PdfName.XObject)?.GetStream(name) is { } xobject)
                    {
                        if (_hidden || RemoveHiddenContent && _document.IsHiddenContent(xobject[OC]))
                        {
                            // in a hidden layer: removed with everything it draws
                            NoteReplaced(name, xobject, resources);
                            if (xobject.GetName(PdfName.Subtype) == PdfName.Image) _result.ImagesRemoved++;
                            else _result.FormsRemoved++;
                            replacedNames.Add(name);
                            continue;
                        }
                        var replacement = RedactXObject(name, xobject, resources, gs.Ctm, depth);
                        if (replacement != name) replacedNames.Add(name);
                        if (replacement == null) continue; // removed
                        usedNames.Add(replacement);
                        WriteOp(output, "Do", replacement);
                        continue;
                    }
                    break;
                case "BI":
                    if (op.InlineImage != null && (_hidden || Covered(UnitSquare(gs.Ctm)) is var covered
                        && (covered == Coverage.Full || covered == Coverage.Partial && !KeepPartlyCoveredImages)))
                    {
                        _result.ImagesRemoved++;
                        continue;
                    }
                    break;
                // path construction
                case "m":
                case "l":
                    if (o.Count >= 2) path.Add(gs.Ctm.Transform(N(o, 0), N(o, 1)));
                    pathOps.Add(op);
                    continue;
                case "c":
                    if (o.Count >= 6) for (int i = 0; i < 6; i += 2) path.Add(gs.Ctm.Transform(N(o, i), N(o, i + 1)));
                    pathOps.Add(op);
                    continue;
                case "v":
                case "y":
                    if (o.Count >= 4) for (int i = 0; i < 4; i += 2) path.Add(gs.Ctm.Transform(N(o, i), N(o, i + 1)));
                    pathOps.Add(op);
                    continue;
                case "re":
                    if (o.Count >= 4)
                    {
                        double x = N(o, 0), y = N(o, 1), w = N(o, 2), h = N(o, 3);
                        path.Add(gs.Ctm.Transform(x, y));
                        path.Add(gs.Ctm.Transform(x + w, y));
                        path.Add(gs.Ctm.Transform(x, y + h));
                        path.Add(gs.Ctm.Transform(x + w, y + h));
                    }
                    pathOps.Add(op);
                    continue;
                case "h":
                case "W":
                case "W*":
                    pathOps.Add(op);
                    continue;
                case "S":
                case "s":
                case "f":
                case "F":
                case "f*":
                case "B":
                case "B*":
                case "b":
                case "b*":
                case "n":
                    foreach (var p in pathOps) WriteOperation(output, p);
                    bool remove = op.Operator != "n" && path.Count > 0 && (_hidden || _options.RemoveVectorGraphics && Covered(Bounds(path)) == Coverage.Full);
                    if (remove) _result.PathsRemoved++;
                    if (remove) output.Write("n\n"u8);
                    else WriteOperation(output, op);
                    path.Clear();
                    pathOps.Clear();
                    continue;
            }
            WriteOperation(output, op);
        }
        Note();
        foreach (var p in pathOps) WriteOperation(output, p);

        // drop resources that are no longer drawn, otherwise the original (unredacted) objects stay in the file
        if (resources?.GetDictionary(PdfName.XObject) is { } xobjects)
            foreach (var name in replacedNames)
                if (!usedNames.Contains(name)) xobjects.Remove(name);
        return output.ToArray();
    }

    // ------------------------------------------------------------------ text

    private void WriteText(MemoryStream output, ContentOperation op, State gs, ref Matrix tm, ref Matrix tlm)
    {
        var o = op.Operands;
        var prefix = new List<string>();
        var parts = new List<PdfObject>();
        switch (op.Operator)
        {
            case "Tj":
                if (o.Count >= 1) parts.Add(o[0]);
                break;
            case "'":
                tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                tm = tlm;
                prefix.Add("T*");
                if (o.Count >= 1) parts.Add(o[^1]);
                break;
            case "\"":
                if (o.Count >= 3)
                {
                    gs.WordSpacing = N(o, 0);
                    gs.CharSpacing = N(o, 1);
                    prefix.Add($"{PdfNumber.FormatReal(gs.WordSpacing)} Tw");
                    prefix.Add($"{PdfNumber.FormatReal(gs.CharSpacing)} Tc");
                }
                tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                tm = tlm;
                prefix.Add("T*");
                if (o.Count >= 1) parts.Add(o[^1]);
                break;
            default:
                if (o.Count >= 1 && o[0] is PdfArray array) parts.AddRange(array);
                break;
        }

        var decoder = GetDecoder(gs.Font);
        var newArray = new PdfArray();
        bool changed = false;
        double pendingAdjust = 0;
        foreach (var part in parts)
        {
            if (part is PdfNumber adjust)
            {
                tm = Matrix.Translate(-adjust.Value / 1000 * gs.FontSize * gs.HorizontalScale, 0).Multiply(tm);
                pendingAdjust += adjust.Value;
                continue;
            }
            if (part is not PdfString str) continue;
            if (decoder == null)
            {
                if (_hidden)
                {
                    // without its font the width is unknown: the text after it may move, but hidden text must go
                    changed = true;
                    _result.GlyphsRemoved += str.Bytes.Length;
                    continue;
                }
                FlushAdjust(newArray, ref pendingAdjust);
                newArray.Add(str);
                continue;
            }
            var kept = new List<byte>();
            int pos = 0;
            foreach (var glyph in decoder.Decode(str.Bytes))
            {
                Count(1);
                WorkLimit.Check();
                double tx = (glyph.Width * gs.FontSize + gs.CharSpacing + (glyph.IsSingleByteSpace ? gs.WordSpacing : 0)) * gs.HorizontalScale;
                bool remove = _hidden || IsGlyphRedacted(glyph, gs, tm, tx);
                int length = Math.Min(glyph.Length, str.Bytes.Length - pos);
                if (remove)
                {
                    changed = true;
                    _result.GlyphsRemoved++;
                    if (kept.Count > 0)
                    {
                        FlushAdjust(newArray, ref pendingAdjust);
                        newArray.Add(new PdfString(kept.ToArray(), str.IsHex));
                        kept.Clear();
                    }
                    if (gs.FontSize != 0 && gs.HorizontalScale != 0) pendingAdjust -= tx * 1000 / (gs.FontSize * gs.HorizontalScale);
                }
                else
                {
                    if (kept.Count == 0) FlushAdjust(newArray, ref pendingAdjust);
                    kept.AddRange(str.Bytes.AsSpan(pos, length).ToArray());
                }
                pos += length;
                tm = Matrix.Translate(tx, 0).Multiply(tm);
            }
            if (kept.Count > 0)
            {
                FlushAdjust(newArray, ref pendingAdjust);
                newArray.Add(new PdfString(kept.ToArray(), str.IsHex));
            }
        }

        if (!changed)
        {
            WriteOperation(output, op);
            return;
        }
        foreach (var p in prefix) output.Write(Encoding.ASCII.GetBytes(p + "\n"));
        FlushAdjust(newArray, ref pendingAdjust);
        WriteOp(output, "TJ", newArray);
    }

    private static void FlushAdjust(PdfArray array, ref double adjust)
    {
        if (Math.Abs(adjust) > 1e-6) array.Add(new PdfNumber(Math.Round(adjust, 3)));
        adjust = 0;
    }

    private bool IsGlyphRedacted(DecodedGlyph glyph, State gs, Matrix tm, double tx)
    {
        var trm = tm.Multiply(gs.Ctm);
        double size = gs.FontSize;
        // glyph box in text space: advance horizontally, 0.25 em below to 0.85 em above the baseline
        double width = Math.Abs(tx) > 1e-6 ? tx : glyph.Width * size * gs.HorizontalScale;
        var corners = new[]
        {
            trm.Transform(0, gs.Rise - 0.25 * size), trm.Transform(width, gs.Rise - 0.25 * size),
            trm.Transform(0, gs.Rise + 0.85 * size), trm.Transform(width, gs.Rise + 0.85 * size),
        };
        var box = Bounds(corners);
        double area = box.Width * box.Height;
        int budget = MaxBoxesPerQuestion;
        bool found;
        if (area <= 1e-9)
        {
            var center = new PdfRectangle(box.Left + box.Width / 2, box.Bottom + box.Height / 2, box.Left + box.Width / 2, box.Bottom + box.Height / 2);
            found = _areas.Any(center, static (c, a) => AreaTree.Touches(a, c), static (_, _) => true, ref budget);
        }
        else
        {
            found = _areas.Any((box, need: area * _options.GlyphOverlapThreshold),
                static (s, a) => PdfRedactor.Intersects(a, s.box),
                static (s, a) =>
                {
                    double ix = Math.Min(a.Right, s.box.Right) - Math.Max(a.Left, s.box.Left);
                    double iy = Math.Min(a.Top, s.box.Top) - Math.Max(a.Bottom, s.box.Bottom);
                    return ix > 0 && iy > 0 && ix * iy >= s.need;
                }, ref budget);
        }
        return found || budget < 0;
    }

    private FontDecoder? GetDecoder(PdfDictionary? font)
    {
        if (font == null) return null;
        if (!_decoders.TryGetValue(font, out var decoder))
        {
            decoder = new FontDecoder(font);
            _decoders[font] = decoder;
        }
        return decoder;
    }

    // ------------------------------------------------------------------ XObjects

    /// <summary>Returns the name to draw (original or redacted copy), or null if the XObject is removed.</summary>
    private PdfName? RedactXObject(PdfName name, PdfStream xobject, PdfDictionary resources, Matrix ctm, int depth)
    {
        if (xobject.GetName(PdfName.Subtype) == PdfName.Image)
        {
            var coverage = Covered(UnitSquare(ctm));
            if (coverage == Coverage.None || coverage == Coverage.Partial && KeepPartlyCoveredImages) return name;
            // the structure may refer to the image itself (an object reference with /StructParent)
            NoteReplaced(name, xobject, resources);
            if (coverage == Coverage.Full)
            {
                _result.ImagesRemoved++;
                return null;
            }
            // drawn again with the same matrix, the image gets the same copy (a page that draws an image a thousand times
            // at one place would otherwise get a thousand copies, each decoded and compressed)
            var key = (resources, xobject, ctm);
            if (!_blanked.TryGetValue(key, out var copy))
            {
                var blanked = BlankImage(xobject, ctm);
                if (blanked == null)
                    _result.AddWarning($"Image /{name.Value} could not be decoded for partial redaction and was removed completely.");
                _blanked[key] = copy = blanked == null ? null : AddXObject(resources, _document.AddObject(blanked));
            }
            if (copy == null)
            {
                _result.ImagesRemoved++;
                return null;
            }
            _result.ImagesModified++;
            return copy;
        }

        if (xobject.GetName(PdfName.Subtype) != PdfName.Form) return name;
        var formMatrix = xobject.GetArray(PdfName.Get("Matrix")) is { Count: 6 } m
            ? new Matrix(m.GetDouble(0), m.GetDouble(1), m.GetDouble(2), m.GetDouble(3), m.GetDouble(4), m.GetDouble(5))
            : Matrix.Identity;
        var total = formMatrix.Multiply(ctm);
        var bbox = xobject.GetRectangle(PdfName.BBox);
        // its box clips what it draws: outside the areas there is nothing to redact in it, but hidden layers can be anywhere
        if (!RemoveHiddenContent && bbox is { } b && Covered(Bounds(new[] { total.Transform(b.Left, b.Bottom), total.Transform(b.Right, b.Bottom), total.Transform(b.Left, b.Top), total.Transform(b.Right, b.Top) })) == Coverage.None)
            return name;
        if (_activeForms.Contains(xobject))
        {
            // drawn inside itself: the renderer and the text extraction draw it once, but a reader that does not stop
            // there draws it again and again, the original with all that the copy leaves out. The inner use goes; it
            // counts as a change, so that the copies on the way here are kept and none of them leads to the original.
            _result.FormCyclesCut++;
            return null;
        }
        if (depth >= MaxFormDepth)
        {
            // what it draws is not read here (nor drawn by the renderer), but a reader that nests deeper draws it
            NoteReplaced(name, xobject, resources);
            _result.FormsRemoved++;
            _result.AddWarning($"Form /{name.Value} is nested more than {MaxFormDepth} levels deep and was removed with all it draws.");
            return null;
        }
        if (_areas.IsEmpty && _formsWithoutAreas.TryGetValue((resources, xobject), out var drawn)) return drawn;
        int cyclesBefore = _result.FormCyclesCut;
        var replacement = RedactForm(name, xobject, resources, total, depth);
        // a copy without a use of a form inside itself fits only the way here
        if (_areas.IsEmpty && _result.FormCyclesCut == cyclesBefore) _formsWithoutAreas[(resources, xobject)] = replacement;
        return replacement;
    }

    /// <summary>Returns the name to draw for a form: the original, or a copy of it without what is removed.</summary>
    private PdfName RedactForm(PdfName name, PdfStream xobject, PdfDictionary resources, Matrix total, int depth)
    {
        var formCopy = new PdfStream(Array.Empty<byte>());
        foreach (var (key, value) in xobject)
            if (!NotCopied.Contains(key)) formCopy[key] = value.Clone();
        var innerResources = (xobject.GetDictionary(PdfName.Resources) ?? resources).Clone() as PdfDictionary ?? new PdfDictionary();
        formCopy[PdfName.Resources] = innerResources;
        var before = Removed;
        // the MCIDs inside a form refer to its own /StructParents (without it, the form is part of the content around it)
        var outerKey = StructKey;
        bool outerHidden = _hidden;
        StructKey = xobject.Get(PdfName.Get("StructParents")) is PdfNumber formKey ? formKey.IntValue : null;
        _activeForms.Add(xobject);
        byte[] content;
        try
        {
            content = Rewrite(xobject.GetBytes(), innerResources, total, depth + 1);
        }
        finally
        {
            StructKey = outerKey;
            _hidden = outerHidden;
            _activeForms.Remove(xobject);
        }
        if (Removed == before) return name;
        Count(GlyphsPerCopy);
        // the original stays in the file as long as the structure refers to it
        NoteReplaced(name, xobject, resources);
        formCopy.SetBytes(content, compress: true);
        return AddXObject(resources, _document.AddObject(formCopy));
    }

    /// <summary>
    /// Entries not copied to a redacted copy of an image or a form: those of the encoded data, the private data of the
    /// application that made it and the XMP metadata, which can hold the original (a thumbnail, for example).
    /// </summary>
    private static readonly HashSet<PdfName> NotCopied = new()
    {
        PdfName.Length, PdfName.Filter, PdfName.DecodeParms, PdfName.Get("PieceInfo"), PdfName.Get("LastModified"), PdfName.Metadata,
    };

    /// <summary>
    /// An XObject that is removed or replaced by a redacted copy: the structure may refer to it (an object reference
    /// with /StructParent), which would keep the original in the file.
    /// </summary>
    private void NoteReplaced(PdfName name, PdfStream xobject, PdfDictionary resources)
    {
        if (resources.GetDictionary(PdfName.XObject)?[name] is PdfReference original) RemovedObjects.Add(original.ObjectNumber);
        if (xobject.Get(PdfName.Get("StructParent")) is PdfNumber key) TouchedObjects.Add(key.IntValue);
    }

    // per resource dictionary, the number after which the next free name is looked for: a form drawn at many places
    // gets many copies, and looking from 1 each time would take time with the square of their number
    private readonly Dictionary<PdfDictionary, int> _lastName = new(ReferenceEqualityComparer.Instance);

    private PdfName AddXObject(PdfDictionary resources, PdfReference reference)
    {
        var xobjects = resources.GetDictionary(PdfName.XObject);
        if (xobjects == null) resources[PdfName.XObject] = xobjects = new PdfDictionary();
        _lastName.TryGetValue(xobjects, out int last);
        for (int i = last + 1; ; i++)
        {
            var name = PdfName.Get("Rd" + i);
            if (xobjects.ContainsKey(name)) continue;
            xobjects[name] = reference;
            _lastName[xobjects] = i;
            return name;
        }
    }

    // the redacted copies of the images drawn on this page, by resources, image and matrix (null: removed)
    private readonly Dictionary<(PdfDictionary Resources, PdfStream Image, Matrix Ctm), PdfName?> _blanked = new();

    // the decoded samples of the images cleared on this page, so that an image drawn at many places is decoded once;
    // at most DecodedBytes in all, images beyond it are decoded each time
    private const long DecodedBytes = 64L << 20;
    private readonly Dictionary<PdfStream, Samples?> _decoded = new(ReferenceEqualityComparer.Instance);
    private long _decodedBytes;

    private sealed record Samples(byte[] Data, int Bpc, int Components, PdfObject? JpxColorSpace);

    /// <summary>The decoded samples of an image, shared by its copies (not to be changed); null if not decodable.</summary>
    private Samples? Decode(PdfStream image, int width, int height, bool mask)
    {
        if (_decoded.TryGetValue(image, out var cached)) return cached;
        Samples? samples = null;
        if (Images.ImageDecoder.IsJpx(image))
        {
            // JPEG 2000: the color samples are stored losslessly; an opacity channel in the data is not supported
            if (!mask && image.GetInt(PdfName.Get("SMaskInData")) == 0 && width > 0 && height > 0)
            {
                PdfLimits.Current.CheckImage(width, height);
                if (Images.ImageDecoder.DecodeJpxSamples(image, width, height) is { } jpx)
                    samples = new Samples(jpx.Samples, 8, jpx.Components, jpx.ColorSpace);
            }
        }
        else
        {
            try
            {
                var data = Filters.StreamFilters.DecodeImage(image.RawBytes, image, out var remaining);
                if (remaining == null) // else not decodable
                    samples = new Samples(data, mask ? 1 : image.GetInt(PdfName.BitsPerComponent, 8),
                        mask ? 1 : ColorComponents(image.Get(PdfName.ColorSpace)), null);
            }
            catch (PdfException)
            {
            }
        }
        long size = samples?.Data.Length ?? 0;
        if (_decodedBytes + size <= DecodedBytes)
        {
            _decoded[image] = samples;
            _decodedBytes += size;
        }
        return samples;
    }

    /// <summary>Copy of an image with the pixels inside the areas set to black (or transparent for stencil masks); null if not decodable.</summary>
    private PdfStream? BlankImage(PdfStream image, Matrix ctm)
    {
        int width = image.GetInt(PdfName.Get("Width")), height = image.GetInt(PdfName.Get("Height"));
        bool mask = image.GetBool(PdfName.Get("ImageMask"));
        if (Decode(image, width, height, mask) is not { } samples) return null;
        var (shared, bpc, components, jpxColorSpace) = samples;
        if (width <= 0 || height <= 0 || components <= 0 || bpc is not (1 or 8 or 16)) return null;
        long rowBytes = ((long)width * components * bpc + 7) / 8;
        if (rowBytes * height > shared.Length) return null;
        if (!Invert(ctm, out var inverse)) return null;
        var data = (byte[])shared.Clone();

        bool invertedMask = mask && image.GetArray(PdfName.Decode) is { Count: >= 2 } d && d.GetDouble(0) == 1;
        byte maskFill = (byte)(invertedMask ? 0x00 : 0xFF); // stencil masks: make the area unpainted
        bool cmyk = components == 4;
        foreach (var area in _areas.Touching(UnitSquare(ctm)))
        {
            var pts = new[] { inverse.Transform(area.Left, area.Bottom), inverse.Transform(area.Right, area.Bottom), inverse.Transform(area.Left, area.Top), inverse.Transform(area.Right, area.Top) };
            double u0 = pts.Min(p => p.X), u1 = pts.Max(p => p.X), v0 = pts.Min(p => p.Y), v1 = pts.Max(p => p.Y);
            // every pixel touched by the area (floor/ceil) is cleared
            int c0 = Math.Clamp((int)Math.Floor(u0 * width), 0, width), c1 = Math.Clamp((int)Math.Ceiling(u1 * width), 0, width);
            int r0 = Math.Clamp((int)Math.Floor((1 - v1) * height), 0, height), r1 = Math.Clamp((int)Math.Ceiling((1 - v0) * height), 0, height);
            for (int row = r0; row < r1; row++)
            {
                long rowStart = row * rowBytes;
                for (int col = c0; col < c1; col++)
                {
                    if (bpc == 1)
                    {
                        long bit = (long)col * components;
                        for (int k = 0; k < components; k++, bit++)
                        {
                            ref byte b = ref data[rowStart + bit / 8];
                            byte flag = (byte)(0x80 >> (int)(bit % 8));
                            b = (mask ? maskFill : (byte)0) != 0 ? (byte)(b | flag) : (byte)(b & ~flag);
                        }
                        continue;
                    }
                    int bytesPerSample = bpc / 8;
                    long offset = rowStart + (long)col * components * bytesPerSample;
                    for (int k = 0; k < components * bytesPerSample; k++)
                        data[offset + k] = cmyk && k / bytesPerSample == 3 ? (byte)0xFF : (byte)0;
                }
            }
        }
        var copy = new PdfStream(Array.Empty<byte>());
        foreach (var (key, value) in image)
            if (!NotCopied.Contains(key)) copy[key] = value.Clone();
        if (jpxColorSpace != null)
        {
            // the decoded samples: 8 bits, the color space the image was painted with, no Decode array (ignored for JPEG 2000)
            copy.Set(PdfName.BitsPerComponent, 8);
            copy[PdfName.ColorSpace] = jpxColorSpace.Clone();
            copy.Remove(PdfName.Decode);
            copy.Remove(PdfName.Get("SMaskInData"));
        }
        copy.SetBytes(data, compress: true);
        return copy;
    }

    private static int ColorComponents(PdfObject? colorSpace)
    {
        switch (colorSpace?.Resolve())
        {
            case PdfName n:
                return n.Value switch { "DeviceGray" or "G" or "CalGray" => 1, "DeviceRGB" or "RGB" or "CalRGB" or "Lab" => 3, "DeviceCMYK" or "CMYK" => 4, _ => -1 };
            case PdfArray a when a.Count > 0 && a[0].Resolve() is PdfName family:
                return family.Value switch
                {
                    "ICCBased" => (a.Count > 1 ? (a[1].Resolve() as PdfStream)?.GetInt(PdfName.N, -1) : -1) ?? -1,
                    "Indexed" or "I" or "Separation" => 1,
                    "CalGray" => 1,
                    "CalRGB" or "Lab" => 3,
                    "DeviceN" => a.Count > 1 && a[1].Resolve() is PdfArray names ? names.Count : -1,
                    _ => -1,
                };
            default:
                return -1;
        }
    }

    // ------------------------------------------------------------------ geometry and output

    private enum Coverage { None, Partial, Full }

    private Coverage Covered(PdfRectangle box)
    {
        // an area that holds the box: only nodes that hold it can contain one
        int budget = MaxBoxesPerQuestion;
        if (_areas.Any(box, static (b, a) => Holds(a, b), static (_, _) => true, ref budget) || budget < 0) return Coverage.Full;
        budget = MaxBoxesPerQuestion;
        bool any = _areas.Any(box, static (b, a) => AreaTree.Touches(a, b),
            static (b, a) => PdfRedactor.Intersects(a, b) || (b.Width == 0 || b.Height == 0) && AreaTree.Touches(a, b), ref budget);
        return any || budget < 0 ? Coverage.Partial : Coverage.None;

        static bool Holds(PdfRectangle a, PdfRectangle b) =>
            b.Left >= a.Left - 0.01 && b.Right <= a.Right + 0.01 && b.Bottom >= a.Bottom - 0.01 && b.Top <= a.Top + 0.01;
    }

    private static PdfRectangle UnitSquare(Matrix ctm) =>
        Bounds(new[] { ctm.Transform(0, 0), ctm.Transform(1, 0), ctm.Transform(0, 1), ctm.Transform(1, 1) });

    private static PdfRectangle Bounds(IReadOnlyCollection<(double X, double Y)> points) =>
        new(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

    private static bool Invert(Matrix m, out Matrix inverse)
    {
        double det = m.A * m.D - m.B * m.C;
        if (Math.Abs(det) < 1e-12)
        {
            inverse = Matrix.Identity;
            return false;
        }
        inverse = new Matrix(m.D / det, -m.B / det, -m.C / det, m.A / det, (m.C * m.F - m.D * m.E) / det, (m.B * m.E - m.A * m.F) / det);
        return true;
    }

    private static double N(IReadOnlyList<PdfObject> operands, int index) =>
        index < operands.Count && operands[index] is PdfNumber n ? n.Value : 0;

    private void WriteOp(MemoryStream output, string op, PdfObject operand)
    {
        _serializer.Write(operand, new PdfOutput(output));
        output.Write(Encoding.ASCII.GetBytes(" " + op + "\n"));
    }

    private void WriteOperation(MemoryStream output, ContentOperation op)
    {
        if (op.Operator == "BI" && op.InlineImage is { } image)
        {
            output.Write("BI"u8);
            foreach (var (key, value) in image)
            {
                if (key == PdfName.Length) continue;
                output.WriteByte((byte)' ');
                _serializer.Write(key, new PdfOutput(output));
                output.WriteByte((byte)' ');
                _serializer.Write(value, new PdfOutput(output));
            }
            output.Write(" ID "u8);
            output.Write(image.RawBytes);
            output.Write("\nEI\n"u8);
            return;
        }
        foreach (var operand in op.Operands)
        {
            _serializer.Write(operand, new PdfOutput(output));
            output.WriteByte((byte)' ');
        }
        output.Write(Encoding.Latin1.GetBytes(op.Operator));
        output.WriteByte((byte)'\n');
    }
}
