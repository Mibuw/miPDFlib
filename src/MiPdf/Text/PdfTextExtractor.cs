using System.Text;
using MiPdf.Content;
using MiPdf.Graphics;
using MiPdf.Objects;
using static MiPdf.Graphics.ContentColor;

namespace MiPdf.Text;

/// <summary>A word with its position on the page (user space, axis-aligned bounds).</summary>
public sealed record TextWord(string Text, PdfRectangle Bounds, double FontSize, string FontName)
{
    /// <summary>True if most of the word's characters are bold (see <see cref="TextLetter.IsBold"/>).</summary>
    public bool IsBold { get; init; }

    /// <summary>True if most of the word's characters are italic (see <see cref="TextLetter.IsItalic"/>).</summary>
    public bool IsItalic { get; init; }

    /// <summary>
    /// Lines under or through the word and highlights: from rules drawn on the page and from text markup annotations.
    /// Found by the layout analysis (<see cref="PdfLayoutAnalyzer"/>); <see cref="TextDecorations.None"/> in plain text
    /// extraction.
    /// </summary>
    public TextDecorations Decorations { get; init; }

    /// <summary>
    /// The URI of a link annotation covering the word. Found by the layout analysis (<see cref="PdfLayoutAnalyzer"/>);
    /// null in plain text extraction.
    /// </summary>
    public string? Link { get; init; }
}

/// <summary>Lines under or through text, and highlights (see <see cref="TextWord.Decorations"/>).</summary>
[Flags]
public enum TextDecorations
{
    /// <summary>No decoration.</summary>
    None = 0,

    /// <summary>A line under the text (a rule below the baseline, or an Underline or Squiggly annotation).</summary>
    Underline = 1,

    /// <summary>A line through the text (a rule at the middle of the lower-case letters, or a StrikeOut annotation).</summary>
    StrikeOut = 2,

    /// <summary>A highlight (a Highlight annotation).</summary>
    Highlight = 4,
}

/// <summary>A line of text.</summary>
public sealed record TextLineInfo(string Text, PdfRectangle Bounds, IReadOnlyList<TextWord> Words);

/// <summary>
/// A character on the page as it is drawn: one glyph (or several characters, for a ligature or a replacement text from
/// <c>/ActualText</c>) with its position, font, colors and rendering mode. Coordinates are user space of the page
/// (points, origin bottom-left).
/// </summary>
public sealed record TextLetter
{
    /// <summary>The character(s) the glyph stands for.</summary>
    public required string Text { get; init; }

    /// <summary>Axis-aligned bounds of the glyph cell: the advance along the baseline, 0.8 em above and 0.2 em below it.</summary>
    public PdfRectangle Bounds { get; init; }

    /// <summary>
    /// The bounds of the glyph's shape – the area it actually covers ("ink"), from the outline in the embedded font
    /// program, the metrics of a standard font that is not embedded, or the bounds a Type 3 glyph declares (d1). Null if
    /// the glyph draws nothing (a space) or its shape is not known (a font that is neither embedded nor a standard font).
    /// </summary>
    public PdfRectangle? InkBounds { get; init; }

    /// <summary>Where the glyph starts on the baseline.</summary>
    public (double X, double Y) BaselineStart { get; init; }

    /// <summary>Where the glyph ends on the baseline (start plus the advance, including character and word spacing).</summary>
    public (double X, double Y) BaselineEnd { get; init; }

    /// <summary>Direction of the baseline in degrees, counterclockwise from the x axis (0 for normal text, 90 for text running upwards).</summary>
    public double Angle { get; init; }

    /// <summary>The size the text appears in, in points (font size scaled by the text and transformation matrices).</summary>
    public double FontSize { get; init; }

    /// <summary>The font name without a subset prefix, e.g. <c>Helvetica-Bold</c>.</summary>
    public string FontName { get; init; } = "";

    /// <summary>True for a bold font (by its descriptor's weight or flags, or its name).</summary>
    public bool IsBold { get; init; }

    /// <summary>True for an italic or oblique font (by its descriptor's italic angle or flags, or its name).</summary>
    public bool IsItalic { get; init; }

    /// <summary>
    /// The fill color: gray, RGB and CMYK as in the file (ICC-based colors by their number of components), other color
    /// spaces converted to RGB; null for a pattern.
    /// </summary>
    public PdfColor? FillColor { get; init; }

    /// <summary>The stroke color (used by the rendering modes that stroke), like <see cref="FillColor"/>.</summary>
    public PdfColor? StrokeColor { get; init; }

    /// <summary>The text rendering mode (0 fill, 1 stroke, 2 fill and stroke, 3 invisible, 4–7 the same and add to the clip).</summary>
    public int RenderingMode { get; init; }

    /// <summary>
    /// False for text in an invisible rendering mode (3 or 7), e.g. the text layer of a scanned page made by OCR. Whether
    /// a reader of the page can see the text at all is told by <see cref="HiddenBy"/>.
    /// </summary>
    public bool IsVisible => RenderingMode is not (3 or 7);

    /// <summary>
    /// Why a reader of the page cannot see the letter (<see cref="TextHiding.None"/> if nothing hides it): invisible
    /// rendering mode (except over an image: the text layer of a scan), a hidden layer, outside the page or the clipping
    /// path, covered by an opaque area painted later, the color of the area beneath it, fully transparent, or smaller
    /// than one point. The analysis is an approximation; see <see cref="TextExtractionOptions.VisibleTextOnly"/>.
    /// </summary>
    public TextHiding HiddenBy { get; init; }
}

/// <summary>Why text cannot be seen on the page (see <see cref="TextLetter.HiddenBy"/>); several can apply.</summary>
[Flags]
public enum TextHiding
{
    /// <summary>Nothing hides the text.</summary>
    None = 0,

    /// <summary>
    /// The text is drawn in an invisible rendering mode (3 or 7) and not over an image. Invisible text over an image is
    /// the text layer of a scanned page made by OCR and counts as visible.
    /// </summary>
    InvisibleRenderingMode = 1,

    /// <summary>
    /// The text belongs to a layer (optional content) that is hidden when the document is opened, or to the appearance
    /// of a hidden annotation.
    /// </summary>
    HiddenLayer = 2,

    /// <summary>The text lies outside the visible area of the page (its crop box).</summary>
    OutsidePage = 4,

    /// <summary>The text lies outside the clipping path.</summary>
    Clipped = 8,

    /// <summary>An opaque rectangle or image painted after the text covers it.</summary>
    Covered = 16,

    /// <summary>The text has the color of the area beneath it, e.g. white text on a white page.</summary>
    SameColorAsBackground = 32,

    /// <summary>The text is fully transparent.</summary>
    Transparent = 64,

    /// <summary>The text is smaller than one point (in height or, compressed horizontally, in width).</summary>
    TooSmall = 128,
}

/// <summary>Options for <see cref="PdfTextExtractor"/>.</summary>
public sealed class TextExtractionOptions
{
    /// <summary>Sort text by position (reading order) instead of content stream order. Default: true.</summary>
    public bool SortByPosition { get; set; } = true;

    /// <summary>Insert an empty line when the vertical gap between lines is large (paragraphs).</summary>
    public bool DetectParagraphs { get; set; }

    /// <summary>
    /// Read pages set in columns column by column (default true; false: line by line across the page). The page is split
    /// at its whitespace into columns and sections (a headline above the columns, header, footer, side notes); tables,
    /// invoices, lists and forms keep their rows. Applies with <see cref="SortByPosition"/>.
    /// </summary>
    public bool DetectColumns { get; set; } = true;

    /// <summary>Include text of form XObjects (e.g. stamps, letterheads). Default: true.</summary>
    public bool IncludeXObjects { get; set; } = true;

    /// <summary>Include text in annotation appearances (e.g. filled form fields). Default: false.</summary>
    public bool IncludeAnnotations { get; set; }

    /// <summary>
    /// Include text of layers that are hidden when the document is opened (default true: all text, as in the file;
    /// false: only the text a viewer shows, see <see cref="PdfDocument.Layers"/>).
    /// </summary>
    public bool IncludeHiddenLayers { get; set; } = true;

    /// <summary>
    /// Only the text a reader of the page can see (default false: all text, as in the file). Text is left out if it
    /// is drawn in an invisible rendering mode (except over an image: the text layer of a scan made by OCR), belongs to
    /// a hidden layer, lies outside the page or the clipping path, is covered by an opaque rectangle or image painted
    /// after it, has the color of the area beneath it, is fully transparent, or is smaller than one point
    /// (<see cref="TextLetter.HiddenBy"/> tells which). Set it when the text goes to a language model or to anyone
    /// who relies on it being what the page shows: a document can carry instructions in text nobody sees (indirect
    /// prompt injection). The analysis looks at rectangles, images and the bounds of paths and clipping paths, not at
    /// their exact shape, so hidden text can still get through in rare cases, and visible text can be left out (e.g.
    /// white text on an area painted by a complex blend). Searching and redacting always see all text.
    /// </summary>
    public bool VisibleTextOnly { get; set; }

    /// <summary>
    /// The longest time reading the text of a page may take (default 60 seconds); null for no time limit. A page that
    /// takes longer is given up with a <see cref="PdfException"/>; the methods for a whole document apply the limit to
    /// each page. Ordinary pages take milliseconds, but a page can be built to take hours – content drawn again and
    /// again through forms that draw each other – and no limit on the size of the file prevents that.
    /// </summary>
    public TimeSpan? Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The most glyphs the content of a page may show, counted each time a form is drawn (default 1,000,000); null for
    /// no limit. A page that shows more is given up with a <see cref="PdfException"/>: every glyph is kept in memory
    /// (about half a kilobyte), and a few bytes of compressed content can show millions of them. The densest ordinary
    /// pages show some ten thousand. The analysis of what can be seen (<see cref="VisibleTextOnly"/>,
    /// <see cref="PdfTextExtractor.ExtractLetters"/>) also keeps the areas painted on the page – paths, images and
    /// glyphs – and accepts four times as many of them.
    /// </summary>
    public int? MaxGlyphs { get; set; } = 1_000_000;

    internal void Validate()
    {
        if (Timeout is { } timeout && timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(Timeout), "Timeout must be positive.");
        if (MaxGlyphs is <= 0) throw new ArgumentOutOfRangeException(nameof(MaxGlyphs), "MaxGlyphs must be positive.");
    }
}

/// <summary>Extracts text, words and their positions from pages.</summary>
public static class PdfTextExtractor
{
    /// <summary>Returns the text of a page; lines are separated by '\n'.</summary>
    public static string ExtractText(PdfPage page, TextExtractionOptions? options = null)
    {
        options ??= new TextExtractionOptions();
        var lines = ExtractLines(page, options);
        var sb = new StringBuilder();
        TextLineInfo? previous = null;
        foreach (var line in lines)
        {
            if (previous != null)
            {
                sb.Append('\n');
                double gap = previous.Bounds.Bottom - line.Bounds.Top;
                if (options.DetectParagraphs && gap > previous.Bounds.Height * 0.8) sb.Append('\n');
            }
            sb.Append(line.Text);
            previous = line;
        }
        return sb.ToString();
    }

    /// <summary>Returns the text of all pages separated by form feeds ('\f').</summary>
    public static string ExtractText(PdfDocument document, TextExtractionOptions? options = null) =>
        string.Join('\f', document.Pages.Select(p => ExtractText(p, options)));

    /// <summary>Returns the lines of a page with words and positions.</summary>
    /// <exception cref="PdfException">The content of the page is damaged, takes longer than
    /// <see cref="TextExtractionOptions.Timeout"/> or shows more than <see cref="TextExtractionOptions.MaxGlyphs"/>.</exception>
    public static IReadOnlyList<TextLineInfo> ExtractLines(PdfPage page, TextExtractionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        options ??= new TextExtractionOptions();
        options.Validate();
        return Limited(page, options, () => LineBuilder.Build(new GlyphCollector(options).Collect(page), options.SortByPosition, options.DetectColumns));
    }

    /// <summary>Runs the extraction of a page within the limits of the options.</summary>
    private static T Limited<T>(PdfPage page, TextExtractionOptions options, Func<T> extract) =>
        TextWork.Run(page, options.Timeout, "Text extraction of {0}", "TextExtractionOptions.Timeout", () =>
        {
            using var diagnostics = DiagnosticContext.Enter(page);
            try
            {
                return extract();
            }
            catch (Exception ex) when (PdfException.IsUnexpectedInputError(ex))
            {
                throw new PdfException("Text extraction failed (damaged content): " + ex.Message, ex);
            }
        });

    /// <summary>Returns all words of a page with their bounding boxes.</summary>
    public static IReadOnlyList<TextWord> ExtractWords(PdfPage page, TextExtractionOptions? options = null) =>
        ExtractLines(page, options).SelectMany(l => l.Words).ToList();

    /// <summary>
    /// Returns every character of a page with its position, font, colors and rendering mode, in the order of
    /// <see cref="ExtractLines"/> (reading order, or content order without <see cref="TextExtractionOptions.SortByPosition"/>).
    /// Glyphs drawn twice at the same place to look bold are returned once.
    /// </summary>
    /// <exception cref="PdfException">The content of the page is damaged, takes longer than
    /// <see cref="TextExtractionOptions.Timeout"/> or shows more than <see cref="TextExtractionOptions.MaxGlyphs"/>.</exception>
    public static IReadOnlyList<TextLetter> ExtractLetters(PdfPage page, TextExtractionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        options ??= new TextExtractionOptions();
        options.Validate();
        return Limited(page, options, () =>
        {
            var glyphs = new GlyphCollector(options, inkBounds: true).Collect(page);
            return LineBuilder.BuildGlyphLines(glyphs, options.SortByPosition, options.DetectColumns).SelectMany(line => line.Select(e => e.Glyph.ToLetter())).ToList();
        });
    }

    /// <summary>
    /// Finds all occurrences of <paramref name="search"/> on a page (within a line) and returns their bounding boxes,
    /// e.g. to place a signature or stamp at a placeholder text. The limits of <see cref="TextExtractionOptions"/> apply
    /// with their defaults.
    /// </summary>
    /// <exception cref="PdfException">The content of the page is damaged, takes longer than the default
    /// <see cref="TextExtractionOptions.Timeout"/> or shows more than the default <see cref="TextExtractionOptions.MaxGlyphs"/>.</exception>
    public static IReadOnlyList<PdfRectangle> FindText(PdfPage page, string search, StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (string.IsNullOrEmpty(search)) return new List<PdfRectangle>();
        return Search(page, Matcher(search, comparison));
    }

    /// <summary>
    /// Returns the bounds of all matches of <paramref name="pattern"/> (matched per text line), e.g. IBANs or e-mail
    /// addresses. The limits of <see cref="TextExtractionOptions"/> apply with their defaults.
    /// </summary>
    /// <exception cref="PdfException">The content of the page is damaged, takes longer than the default
    /// <see cref="TextExtractionOptions.Timeout"/> or shows more than the default <see cref="TextExtractionOptions.MaxGlyphs"/>.</exception>
    public static IReadOnlyList<PdfRectangle> FindText(PdfPage page, System.Text.RegularExpressions.Regex pattern)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(pattern);
        return Search(page, Matcher(pattern));
    }

    /// <summary>The places of a string in the text of a line (without overlaps).</summary>
    internal static Func<string, List<(int Index, int Length)>> Matcher(string search, StringComparison comparison) => s =>
    {
        var hits = new List<(int, int)>();
        int index = 0;
        while ((index = s.IndexOf(search, index, comparison)) >= 0)
        {
            hits.Add((index, search.Length));
            index += search.Length;
        }
        return hits;
    };

    /// <summary>The matches of a pattern in the text of a line (empty matches left out).</summary>
    internal static Func<string, List<(int Index, int Length)>> Matcher(System.Text.RegularExpressions.Regex pattern) =>
        s => pattern.Matches(s).Cast<System.Text.RegularExpressions.Match>().Where(m => m.Length > 0).Select(m => (m.Index, m.Length)).ToList();

    private static IReadOnlyList<PdfRectangle> Search(PdfPage page, Func<string, List<(int Index, int Length)>> matcher)
    {
        var options = new TextExtractionOptions();
        return TextWork.Run(page, options.Timeout, "Searching the text of {0}", "TextExtractionOptions.Timeout",
            () => FindMatches(page, matcher, options.MaxGlyphs, "TextExtractionOptions.MaxGlyphs").Select(m => m.Bounds).ToList());
    }

    /// <summary>
    /// The bounds of the matches on a page, without a time limit of its own (the caller sets it); at most
    /// <paramref name="maxGlyphs"/> glyphs are read, more end the search with a <see cref="PdfException"/> that names
    /// <paramref name="glyphOption"/>. <c>Hidden</c> is true for a match in hidden layers that no other text overlaps:
    /// nothing of it can be seen where it is.
    /// </summary>
    internal static IReadOnlyList<(PdfRectangle Bounds, bool Hidden)> FindMatches(PdfPage page, Func<string, List<(int Index, int Length)>> matcher,
        int? maxGlyphs, string glyphOption)
    {
        using var diagnostics = DiagnosticContext.Enter(page);
        try
        {
            return Matches(page, matcher, maxGlyphs, glyphOption);
        }
        catch (Exception ex) when (PdfException.IsUnexpectedInputError(ex))
        {
            throw new PdfException("Text search failed (damaged content): " + ex.Message, ex);
        }
    }

    private static List<(PdfRectangle Bounds, bool Hidden)> Matches(PdfPage page, Func<string, List<(int Index, int Length)>> matcher, int? maxGlyphs,
        string glyphOption)
    {
        var result = new List<(PdfRectangle, bool)>();
        var glyphs = new GlyphCollector(new TextExtractionOptions { MaxGlyphs = maxGlyphs }, glyphOption: glyphOption, markHiddenLayers: true).Collect(page);
        foreach (var line in LineBuilder.BuildGlyphLines(glyphs, sortByPosition: true))
        {
            var text = new StringBuilder();
            var owners = new List<TextGlyph?>();
            foreach (var (glyph, insertSpace) in line)
            {
                if (insertSpace)
                {
                    text.Append(' ');
                    owners.Add(null);
                }
                foreach (char c in glyph.Text)
                {
                    text.Append(c);
                    owners.Add(glyph);
                }
            }
            foreach (var (index, length) in matcher(text.ToString()))
            {
                var covered = owners.Skip(index).Take(length).OfType<TextGlyph>().ToList();
                if (covered.Count == 0) continue;
                var bounds = Union(covered.Select(g => g.Bounds));
                bool hidden = covered.All(g => g.InHiddenLayer) && !glyphs.Any(g => !g.InHiddenLayer && Overlap(g.Bounds, bounds));
                result.Add((bounds, hidden));
            }
        }
        return result;
    }

    private static bool Overlap(PdfRectangle a, PdfRectangle b) =>
        a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    internal static PdfRectangle Union(IEnumerable<PdfRectangle> rects)
    {
        double l = double.MaxValue, b = double.MaxValue, r = double.MinValue, t = double.MinValue;
        foreach (var x in rects)
        {
            l = Math.Min(l, x.Left);
            b = Math.Min(b, x.Bottom);
            r = Math.Max(r, x.Right);
            t = Math.Max(t, x.Top);
        }
        return l == double.MaxValue ? default : new PdfRectangle(l, b, r, t);
    }
}

/// <summary>A positioned glyph in user space.</summary>
internal sealed class TextGlyph
{
    public required string Text;
    public double X0, Y0, X1, Y1;   // baseline start and end
    public double DirX, DirY;       // unit direction of the baseline
    public double FontSize;         // effective size in user space
    public double SpaceWidth;       // in user space
    public required string FontName;
    public PdfRectangle Bounds;
    public PdfRectangle? Ink;       // the bounds of the glyph's shape (only for letters)
    public int Order;
    public bool Bold, Italic;
    public PdfColor? Fill, Stroke;
    public int RenderingMode;

    /// <summary>The marked-content identifier the glyph is shown under on its page (-1 if none).</summary>
    public int Mcid = -1;

    // for the visibility analysis (TextVisibility): when it was painted among the areas of the page, the bounds of the
    // clipping path, and what hides it
    public long Paint;
    public PdfRectangle? Clip;
    public bool Transparent, TooSmall, InHiddenLayer;
    public TextHiding Hidden;

    public TextLetter ToLetter() => new()
    {
        Text = Text,
        Bounds = Bounds,
        InkBounds = Ink,
        BaselineStart = (X0, Y0),
        BaselineEnd = (X1, Y1),
        Angle = Math.Round(Math.Atan2(DirY, DirX) * 180 / Math.PI, 2),
        FontSize = Math.Round(FontSize, 2),
        FontName = FontName,
        IsBold = Bold,
        IsItalic = Italic,
        FillColor = Fill,
        StrokeColor = Stroke,
        RenderingMode = RenderingMode,
        HiddenBy = Hidden,
    };

    public double Perpendicular => DirX * Y0 - DirY * X0;

    public double ParallelStart => DirX * X0 + DirY * Y0;

    public double ParallelEnd => DirX * X1 + DirY * Y1;

    public int Orientation
    {
        get
        {
            // an undefined direction would become int.MinValue, which Math.Abs cannot negate
            double angle = Math.Atan2(DirY, DirX) * 180 / Math.PI;
            return double.IsFinite(angle) ? (int)Math.Round(angle) : 0;
        }
    }
}

/// <summary>Executes content streams and records glyph positions.</summary>
internal sealed class GlyphCollector
{
    private readonly TextExtractionOptions _options;
    private readonly List<TextGlyph> _glyphs = new();
    private PdfDocument? _document;
    // nesting depth of marked content of hidden layers; glyphs inside are positioned but not collected
    private int _hidden;
    // the innermost marked-content identifier of the page's content (-1 outside)
    private int _mcid = -1;
    private readonly Dictionary<PdfDictionary, FontDecoder> _decoders = new(ReferenceEqualityComparer.Instance);

    // the forms being drawn: a form that draws itself (directly or through other forms) is drawn once, as the renderer
    // draws it; at the nesting limit it would be drawn 2^16 times if it draws itself twice
    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);

    private sealed class State
    {
        public Matrix Ctm = Matrix.Identity;
        public PdfDictionary? Font;
        public double FontSize = 1, CharSpacing, WordSpacing, HorizontalScale = 1, Leading, Rise;
        public int RenderingMode;
        public ColorSpace FillSpace = ColorSpace.Gray, StrokeSpace = ColorSpace.Gray;
        public PdfColor? Fill = PdfColor.Black, Stroke = PdfColor.Black;
        // for the visibility analysis: the bounds of the clipping path (null: none) and whether it is a rectangle,
        // the opacity, and whether a soft mask or a blend mode makes what is painted translucent in other ways
        public PdfRectangle? Clip;
        public bool ClipExact = true;
        public double FillAlpha = 1, StrokeAlpha = 1;
        public bool SoftMask, Blended;
        public bool Opaque(double alpha) => alpha >= 1 && !SoftMask && !Blended;
        public State Clone() => (State)MemberwiseClone();
    }

    private readonly Dictionary<PdfDictionary, (bool Bold, bool Italic)> _styles = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Bold and italic from the font descriptor (weight 600 or more or the ForceBold flag; an italic angle or the
    /// Italic flag), for a composite font that of its descendant, and from the font name.
    /// </summary>
    private (bool Bold, bool Italic) Style(PdfDictionary? font)
    {
        if (font == null) return (false, false);
        if (_styles.TryGetValue(font, out var style)) return style;
        var descriptor = font.GetDictionary(PdfName.Get("FontDescriptor"))
            ?? (font.GetArray(PdfName.Get("DescendantFonts"))?.Count > 0 ? (font.GetArray(PdfName.Get("DescendantFonts"))![0].Resolve() as PdfDictionary)?.GetDictionary(PdfName.Get("FontDescriptor")) : null);
        string name = font.GetName(PdfName.BaseFont)?.Value ?? "";
        int flags = (int)(descriptor?.GetDouble(PdfName.Get("Flags")) ?? 0);
        double weight = descriptor?.GetDouble(PdfName.Get("FontWeight")) ?? 0;
        double angle = descriptor?.GetDouble(PdfName.Get("ItalicAngle")) ?? 0;
        string bare = name.Contains('+') ? name[(name.IndexOf('+') + 1)..] : name;
        bool bold = weight >= 600 || (flags & 0x40000) != 0
            || name.Contains("Bold", StringComparison.OrdinalIgnoreCase) || name.Contains("Black", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Heavy", StringComparison.OrdinalIgnoreCase) || name.Contains("Semibold", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Demi", StringComparison.OrdinalIgnoreCase) || name.Contains("-Medi", StringComparison.Ordinal)
            // TeX fonts: Computer Modern and its relatives name the series (CMBX12, SFBX1200, CMSSBX10, EUBX, ...)
            || System.Text.RegularExpressions.Regex.IsMatch(bare, @"^(CM|SF|EC|TC|LM|EU)[A-Z]*BX\d");
        bool italic = Math.Abs(angle) > 0.5 || (flags & 0x40) != 0
            || name.Contains("Italic", StringComparison.OrdinalIgnoreCase) || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Ital", StringComparison.Ordinal)
            || System.Text.RegularExpressions.Regex.IsMatch(bare, @"^(CM|SF|EC|TC|LM)(TI|SL|BXTI|BXSL|SSI)\d");
        // fonts with generic names ("F1", "CIDFont+F2") and without a weight: what the embedded program records
        if ((!bold || !italic) && MiPdf.Fonts.Programs.FontProgramStyle.Read(descriptor) is { } program)
        {
            bold |= program.Bold;
            italic |= program.Italic;
        }
        return _styles[font] = (bold, italic);
    }

    // the glyph boxes of the fonts (only when collecting letters: it reads the font programs), kept with the font
    // dictionaries for the other pages of the document
    private readonly bool _inkBounds;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfDictionary, System.Runtime.CompilerServices.StrongBox<MiPdf.Fonts.Programs.FontOutlines?>> SharedOutlines = new();

    /// <summary>
    /// A collector for one page; with <paramref name="markHiddenLayers"/>, the glyphs in hidden layers are marked
    /// (<see cref="TextGlyph.InHiddenLayer"/>) also without the analysis of what can be seen.
    /// </summary>
    public GlyphCollector(TextExtractionOptions options, bool inkBounds = false, string glyphOption = "TextExtractionOptions.MaxGlyphs",
        bool markHiddenLayers = false)
    {
        _options = options;
        _inkBounds = inkBounds;
        _maxGlyphs = options.MaxGlyphs ?? long.MaxValue;
        _glyphOption = glyphOption;
        // letters tell what hides them; other text only if hidden text is left out
        if (options.VisibleTextOnly || inkBounds) _visibility = new TextVisibility(options.MaxGlyphs is int max ? 4L * max : long.MaxValue);
        _markLayers = _visibility != null || markHiddenLayers;
    }

    /// <summary>The glyphs in hidden layers are marked (<see cref="TextGlyph.InHiddenLayer"/>).</summary>
    private readonly bool _markLayers;

    // the glyphs shown so far (also those without text and in hidden layers, forms counted each time they are drawn),
    // and the most the options allow
    private long _shown;
    private readonly long _maxGlyphs;
    private readonly string _glyphOption;
    private PdfPage? _page;

    /// <summary>Ends the collection if the analysis of what can be seen would need more areas than it may keep.</summary>
    private void CheckAreas()
    {
        if (_visibility is { Overflowed: true } visibility)
            throw new PdfException($"{TextWork.Subject(_page)} paints more than {TextWork.Count(visibility.MaxAreas)} areas, more than the " +
                $"analysis of what can be seen keeps (four times {_glyphOption}).");
    }

    // the visibility analysis (null if not needed): the areas painted on the page, a counter of everything painted,
    // the nesting depth of hidden layers whose text is collected, the current path (its bounds, the number of its
    // subpaths and whether it is one rectangle), a pending clip (W, W*) and the bounds of text that clips (modes 4-7)
    private readonly TextVisibility? _visibility;
    private long _paint;
    private int _hiddenLayer;
    private double _pathLeft = double.MaxValue, _pathBottom = double.MaxValue, _pathRight = double.MinValue, _pathTop = double.MinValue;
    private int _pathParts;
    private bool _pathRect, _pathCurved, _clipPending;
    private readonly List<(double X, double Y)> _corners = new();
    private PdfRectangle? _textClip;

    private MiPdf.Fonts.Programs.FontOutlines? Outlines(PdfDictionary? font)
    {
        if (font == null) return null;
        return SharedOutlines.GetValue(font, f =>
        {
            try
            {
                return new(MiPdf.Fonts.Programs.FontOutlines.Load(f));
            }
            catch (Exception ex) when (PdfException.IsUnexpectedInputError(ex) || ex is PdfException)
            {
                return new(null);   // a damaged font costs the ink boxes, not the text
            }
        }).Value;
    }

    private PdfRectangle? GlyphBox(PdfDictionary? font, DecodedGlyph glyph)
    {
        if (Outlines(font) is not { } outlines) return null;
        lock (outlines) return outlines.GetGlyphBox(glyph);   // the boxes are cached in the outlines, shared between threads
    }

    /// <summary>A glyph box in text space mapped to user space (the bounds of its transformed corners).</summary>
    private static PdfRectangle MapBox(PdfRectangle box, Matrix trm)
    {
        var a = trm.Transform(box.Left, box.Bottom);
        var b = trm.Transform(box.Right, box.Bottom);
        var c = trm.Transform(box.Right, box.Top);
        var d = trm.Transform(box.Left, box.Top);
        return new PdfRectangle(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)),
            Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)), Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)));
    }

    public List<TextGlyph> Collect(PdfPage page)
    {
        page.Document.PrepareFontsForReading();
        _document = page.Document;
        _page = page;
        var resources = page.GetInheritable(PdfName.Resources) as PdfDictionary;
        Process(page.GetContentBytes(), resources, new State(), 0);
        if (_options.IncludeAnnotations)
        {
            foreach (var annot in page.Annotations)
            {
                if (annot.Dictionary.GetDictionary(PdfName.AP)?.Get(PdfName.N) is not PdfStream ap || IsHidden(annot.Dictionary)) continue;
                var rect = annot.Rect;
                var bbox = ap.GetRectangle(PdfName.BBox) ?? rect;
                var state = new State
                {
                    Ctm = Matrix.Translate(rect.Left - bbox.Left, rect.Bottom - bbox.Bottom),
                    Clip = rect,
                };
                // the flags Hidden and NoView, or a hidden layer
                bool hidden = (annot.Dictionary.GetInt(PdfName.Get("F")) & (2 | 32)) != 0 || IsHiddenLayer(annot.Dictionary);
                if (hidden) _hiddenLayer++;
                ProcessForm(ap, resources, state, 1);
                if (hidden) _hiddenLayer--;
            }
        }
        if (_visibility != null)
        {
            CheckAreas();
            _visibility.Analyze(_glyphs, page.CropBox);
            if (_options.VisibleTextOnly) _glyphs.RemoveAll(g => g.Hidden != TextHiding.None);
        }
        return _glyphs;
    }

    /// <summary>The content of a form, unless the form is being drawn already (it draws itself).</summary>
    private void ProcessForm(PdfStream form, PdfDictionary? resources, State initial, int depth)
    {
        if (!_activeForms.Add(form)) return;
        try
        {
            Process(form.GetBytes(), form.GetDictionary(PdfName.Resources) ?? resources, initial, depth);
        }
        finally
        {
            _activeForms.Remove(form);
        }
    }

    private void Process(byte[] content, PdfDictionary? resources, State initial, int depth)
    {
        if (depth > 16) return;
        var stack = new BoundedStack<State>();
        // per marked-content sequence: does it hide its content, its replacement text (/ActualText) with the number of
        // glyphs collected before it, the identifier in effect inside it (its own or the innermost around it), and
        // whether it or a sequence around it has replacement text – so that nesting of any depth costs constant time
        // (a sequence dropped by the bounded stack leaves its layer hidden – more is hidden, never less – and loses its
        // replacement text; the outermost sequence is kept)
        var marked = new BoundedStack<(bool Hides, bool InLayer, string? ActualText, int Start, int Mcid, bool InActualText)>();
        int outerMcid = _mcid; // the identifier around this content (of the page, around a form)
        var gs = initial;
        Matrix tm = Matrix.Identity, tlm = Matrix.Identity;
        foreach (var op in ContentParser.Parse(content))
        {
            // forms drawn again and again make the work of a page grow without the file growing
            WorkLimit.Check();
            CheckAreas();
            var o = op.Operands;
            switch (op.Operator)
            {
                case "q":
                    stack.Push(gs.Clone());
                    break;
                case "Q":
                    if (stack.TryPop(out var saved)) gs = saved;
                    // the state a viewer restores here is unknown: what can be seen cannot be told
                    else if (stack.Lost && _visibility != null) throw TextWork.NestedTooDeeply(_page, "what can be seen on it cannot be determined");
                    break;
                case "cm":
                    if (o.Count >= 6) gs.Ctm = new Matrix(N(o, 0), N(o, 1), N(o, 2), N(o, 3), N(o, 4), N(o, 5)).Multiply(gs.Ctm);
                    break;
                case "BT":
                    tm = tlm = Matrix.Identity;
                    _textClip = null;
                    break;
                case "ET":
                    // text drawn in a clipping mode (4-7) clips what follows to the glyphs: here to their bounds
                    if (_textClip is { } glyphs)
                    {
                        gs.Clip = Intersect(gs.Clip, glyphs);
                        gs.ClipExact = false;
                        _textClip = null;
                    }
                    break;
                case "BMC":
                    marked.Push((false, false, null, _glyphs.Count, _mcid, marked.Count > 0 && marked.Peek().InActualText));
                    break;
                case "BDC":
                {
                    // a hidden layer: its text is left out, or (for the visibility analysis) marked as hidden
                    bool layer = (!_options.IncludeHiddenLayers || _markLayers) && o.Count >= 2 && o[0] is PdfName { Value: "OC" }
                        && o[1] is PdfName property && _document != null && _document.IsHiddenContent(resources?.GetDictionary(PdfName.Get("Properties"))?[property]);
                    bool hides = layer && !_options.IncludeHiddenLayers;
                    bool inLayer = layer && !hides;
                    var properties = o.Count >= 2 ? o[1] switch
                    {
                        PdfDictionary inline => inline,
                        PdfName named => resources?.GetDictionary(PdfName.Get("Properties"))?.GetDictionary(named),
                        _ => null,
                    } : null;
                    // the outermost replacement text wins
                    bool inActualText = marked.Count > 0 && marked.Peek().InActualText;
                    string? actual = inActualText ? null : properties?.GetText(PdfName.ActualText);
                    // the marked-content identifier that links the content to the structure tree (of the page itself);
                    // a sequence without one is under the identifier of the sequence around it
                    int mcid = depth == 0 && properties?.Get(PdfName.Get("MCID")) is PdfNumber id ? (int)id.Value : _mcid;
                    marked.Push((hides, inLayer, actual, _glyphs.Count, mcid, inActualText || actual != null));
                    if (hides) _hidden++;
                    if (inLayer) _hiddenLayer++;
                    _mcid = mcid;
                    break;
                }
                case "EMC":
                    if (marked.TryPop(out var sequence))
                    {
                        var (hides, inLayer, actual, start, _, _) = sequence;
                        if (hides) _hidden--;
                        if (inLayer) _hiddenLayer--;
                        _mcid = marked.Count > 0 ? marked.Peek().Mcid : outerMcid;
                        if (actual != null) ReplaceWithActualText(start, actual);
                    }
                    break;
                case "Tf":
                    if (o.Count >= 2)
                    {
                        gs.Font = o[0] is PdfName fn ? resources?.GetDictionary(PdfName.Font)?.GetDictionary(fn) : null;
                        gs.FontSize = N(o, 1);
                    }
                    break;
                case "Tr": gs.RenderingMode = Math.Clamp((int)N(o, 0), 0, 7); break;
                // colors (only for TextLetter)
                case "g":
                    gs.FillSpace = ColorSpace.Gray;
                    gs.Fill = ToColor(gs.FillSpace, o);
                    break;
                case "G":
                    gs.StrokeSpace = ColorSpace.Gray;
                    gs.Stroke = ToColor(gs.StrokeSpace, o);
                    break;
                case "rg":
                    gs.FillSpace = ColorSpace.Rgb;
                    gs.Fill = ToColor(gs.FillSpace, o);
                    break;
                case "RG":
                    gs.StrokeSpace = ColorSpace.Rgb;
                    gs.Stroke = ToColor(gs.StrokeSpace, o);
                    break;
                case "k":
                    gs.FillSpace = ColorSpace.Cmyk;
                    gs.Fill = ToColor(gs.FillSpace, o);
                    break;
                case "K":
                    gs.StrokeSpace = ColorSpace.Cmyk;
                    gs.Stroke = ToColor(gs.StrokeSpace, o);
                    break;
                case "cs":
                    if (o.Count >= 1)
                    {
                        gs.FillSpace = ResolveSpace(o[0], resources);
                        gs.Fill = InitialColor(gs.FillSpace);
                    }
                    break;
                case "CS":
                    if (o.Count >= 1)
                    {
                        gs.StrokeSpace = ResolveSpace(o[0], resources);
                        gs.Stroke = InitialColor(gs.StrokeSpace);
                    }
                    break;
                case "sc" or "scn":
                    gs.Fill = ToColor(gs.FillSpace, o);
                    break;
                case "SC" or "SCN":
                    gs.Stroke = ToColor(gs.StrokeSpace, o);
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
                    if (o.Count >= 1 && o[0] is PdfString s) Show(s.Bytes, gs, ref tm);
                    break;
                case "'":
                    tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                    tm = tlm;
                    if (o.Count >= 1 && o[^1] is PdfString s1) Show(s1.Bytes, gs, ref tm);
                    break;
                case "\"":
                    if (o.Count >= 3)
                    {
                        gs.WordSpacing = N(o, 0);
                        gs.CharSpacing = N(o, 1);
                    }
                    tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                    tm = tlm;
                    if (o.Count >= 1 && o[^1] is PdfString s2) Show(s2.Bytes, gs, ref tm);
                    break;
                case "TJ":
                    if (o.Count >= 1 && o[0] is PdfArray array)
                    {
                        foreach (var item in array)
                        {
                            if (item is PdfString part) Show(part.Bytes, gs, ref tm);
                            else if (item is PdfNumber adjust)
                                tm = Matrix.Translate(-adjust.Value / 1000 * gs.FontSize * gs.HorizontalScale, 0).Multiply(tm);
                        }
                    }
                    break;
                case "Do":
                {
                    if (o.Count < 1 || o[0] is not PdfName name || resources?.GetDictionary(PdfName.XObject)?.GetStream(name) is not { } xobject) break;
                    if (xobject.GetName(PdfName.Subtype)?.Value == "Image")
                    {
                        AddImage(xobject, gs, mask: xobject.GetBool(PdfName.Get("ImageMask")),
                            translucent: xobject.ContainsKey(PdfName.Get("SMask")) || xobject.ContainsKey(PdfName.Get("Mask")) || xobject.GetInt(PdfName.Get("SMaskInData")) != 0);
                        break;
                    }
                    if (!_options.IncludeXObjects || xobject.GetName(PdfName.Subtype) != PdfName.Form || IsHidden(xobject)) break;
                    var inner = gs.Clone();
                    if (xobject.GetArray(PdfName.Get("Matrix")) is { Count: 6 } m)
                        inner.Ctm = new Matrix(m.GetDouble(0), m.GetDouble(1), m.GetDouble(2), m.GetDouble(3), m.GetDouble(4), m.GetDouble(5)).Multiply(gs.Ctm);
                    // a form is clipped to its bounding box
                    if (_visibility != null && xobject.GetRectangle(PdfName.BBox) is { } bbox)
                    {
                        inner.Clip = Intersect(inner.Clip, Transform(bbox, inner.Ctm));
                        inner.ClipExact &= AxisAligned(inner.Ctm);
                    }
                    bool inLayer = _markLayers && IsHiddenLayer(xobject);
                    if (inLayer) _hiddenLayer++;
                    ProcessForm(xobject, resources, inner, depth + 1);
                    if (inLayer) _hiddenLayer--;
                    break;
                }
                case "BI":
                    if (op.InlineImage is { } inlineImage)
                        AddImage(inlineImage, gs, mask: inlineImage.GetBool(PdfName.Get("IM")) || inlineImage.GetBool(PdfName.Get("ImageMask")), translucent: false);
                    break;
                case "gs":
                    if (o.Count >= 1 && o[0] is PdfName stateName && resources?.GetDictionary(PdfName.Get("ExtGState"))?.GetDictionary(stateName) is { } ext)
                    {
                        if (ext.Get(PdfName.Get("ca")) is PdfNumber fillAlpha) gs.FillAlpha = fillAlpha.Value;
                        if (ext.Get(PdfName.Get("CA")) is PdfNumber strokeAlpha) gs.StrokeAlpha = strokeAlpha.Value;
                        if (ext.Get(PdfName.Get("SMask")) is { } softMask) gs.SoftMask = softMask is not PdfName { Value: "None" };
                        if (ext.Get(PdfName.Get("BM")) is { } blend)
                            gs.Blended = (blend is PdfArray { Count: > 0 } modes ? modes.Get(0) : blend) is not PdfName { Value: "Normal" or "Compatible" };
                    }
                    break;
                // paths: their bounds, for the areas they fill and the clipping paths they make
                case "m":
                    _pathParts++;
                    _pathRect = false;
                    PathPoint(gs, o, 0);
                    Corner(gs, o);
                    break;
                case "l":
                    _pathRect = false;
                    PathPoint(gs, o, 0);
                    Corner(gs, o);
                    break;
                case "c":
                    _pathRect = false;
                    _pathCurved = true;
                    PathPoint(gs, o, 0);
                    PathPoint(gs, o, 2);
                    PathPoint(gs, o, 4);
                    break;
                case "v" or "y":
                    _pathRect = false;
                    _pathCurved = true;
                    PathPoint(gs, o, 0);
                    PathPoint(gs, o, 2);
                    break;
                case "re":
                    if (o.Count >= 4 && _visibility != null)
                    {
                        _pathRect = _pathParts == 0 && AxisAligned(gs.Ctm);
                        _pathParts++;
                        double x = N(o, 0), y = N(o, 1), w = N(o, 2), h = N(o, 3);
                        PathPoint(gs, x, y);
                        PathPoint(gs, x + w, y + h);
                        PathPoint(gs, x + w, y);
                        PathPoint(gs, x, y + h);
                    }
                    break;
                case "W" or "W*":
                    _clipPending = true;
                    break;
                case "f" or "F" or "f*" or "B" or "B*" or "b" or "b*":
                    EndPath(gs, fill: true);
                    break;
                case "S" or "s" or "n":
                    EndPath(gs, fill: false);
                    break;
                case "sh":
                    _visibility?.AddShading(gs.Clip ?? new PdfRectangle(-1e9, -1e9, 1e9, 1e9), _paint++, gs.ClipExact);
                    break;
            }
        }
    }

    private static double N(IReadOnlyList<PdfObject> operands, int index) =>
        index < operands.Count && operands[index] is PdfNumber n ? n.Value : 0;

    /// <summary>A corner of a path of straight lines (the first five), to tell whether the path is a rectangle.</summary>
    private void Corner(State gs, IReadOnlyList<PdfObject> operands)
    {
        if (_visibility != null && _corners.Count <= 5 && operands.Count >= 2) _corners.Add(gs.Ctm.Transform(N(operands, 0), N(operands, 1)));
    }

    /// <summary>True if the path is a rectangle drawn with four lines along the axes (as with re).</summary>
    private bool IsRectangle()
    {
        if (_pathCurved || _pathParts != 1 || _corners.Count is < 4 or > 5) return false;
        if (_corners.Count == 5 && (Math.Abs(_corners[4].X - _corners[0].X) > 0.01 || Math.Abs(_corners[4].Y - _corners[0].Y) > 0.01)) return false;
        bool? previous = null;
        for (int i = 0; i < 4; i++)
        {
            var (a, b) = (_corners[i], _corners[(i + 1) % 4]);
            bool vertical = Math.Abs(a.X - b.X) <= 0.01, horizontal = Math.Abs(a.Y - b.Y) <= 0.01;
            // a slanted side or none at all, or two sides one way
            if (vertical == horizontal || vertical == previous) return false;
            previous = vertical;
        }
        return true;
    }

    private void PathPoint(State gs, IReadOnlyList<PdfObject> operands, int index)
    {
        if (_visibility != null && index + 1 < operands.Count) PathPoint(gs, N(operands, index), N(operands, index + 1));
    }

    private void PathPoint(State gs, double x, double y)
    {
        var (px, py) = gs.Ctm.Transform(x, y);
        if (!double.IsFinite(px) || !double.IsFinite(py)) return;
        _pathLeft = Math.Min(_pathLeft, px);
        _pathRight = Math.Max(_pathRight, px);
        _pathBottom = Math.Min(_pathBottom, py);
        _pathTop = Math.Max(_pathTop, py);
    }

    /// <summary>A path is painted (or only used to clip): the area it fills, and the clipping path it makes.</summary>
    private void EndPath(State gs, bool fill)
    {
        if (_visibility != null && _pathParts > 0 && _pathLeft <= _pathRight && _pathBottom <= _pathTop)
        {
            var bounds = new PdfRectangle(_pathLeft, _pathBottom, _pathRight, _pathTop);
            bool rectangle = _pathRect || IsRectangle();
            if (fill && Intersect(gs.Clip, bounds) is { } painted)
            {
                bool opaque = gs.Opaque(gs.FillAlpha);
                _visibility.AddFill(painted, _paint++, opaque ? gs.Fill : null, exact: rectangle && gs.ClipExact);
            }
            if (_clipPending)
            {
                gs.Clip = Intersect(gs.Clip, bounds);
                gs.ClipExact &= rectangle;
            }
        }
        _pathLeft = _pathBottom = double.MaxValue;
        _pathRight = _pathTop = double.MinValue;
        _pathParts = 0;
        _pathRect = _clipPending = _pathCurved = false;
        _corners.Clear();
    }

    /// <summary>An image is painted: the unit square in the current transformation.</summary>
    private void AddImage(PdfDictionary image, State gs, bool mask, bool translucent)
    {
        if (_visibility == null) return;
        var bounds = Intersect(gs.Clip, Transform(new PdfRectangle(0, 0, 1, 1), gs.Ctm));
        if (bounds is { } painted)
            _visibility.AddImage(painted, _paint++, exact: AxisAligned(gs.Ctm) && gs.ClipExact, covers: !mask && !translucent && gs.Opaque(gs.FillAlpha));
    }

    private static PdfRectangle Transform(PdfRectangle r, Matrix m)
    {
        var a = m.Transform(r.Left, r.Bottom);
        var b = m.Transform(r.Right, r.Bottom);
        var c = m.Transform(r.Right, r.Top);
        var d = m.Transform(r.Left, r.Top);
        return new PdfRectangle(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)),
            Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)), Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)));
    }

    /// <summary>The intersection of a clip (null: none) and a rectangle; an empty rectangle if they do not meet.</summary>
    private static PdfRectangle Intersect(PdfRectangle? clip, PdfRectangle r)
    {
        if (clip is not { } c) return r;
        double left = Math.Max(c.Left, r.Left), bottom = Math.Max(c.Bottom, r.Bottom);
        return new PdfRectangle(left, bottom, Math.Max(left, Math.Min(c.Right, r.Right)), Math.Max(bottom, Math.Min(c.Top, r.Top)));
    }

    private static bool AxisAligned(Matrix m) =>
        (Math.Abs(m.B) < 1e-9 && Math.Abs(m.C) < 1e-9) || (Math.Abs(m.A) < 1e-9 && Math.Abs(m.D) < 1e-9);

    /// <summary>
    /// Replaces the glyphs collected since <paramref name="start"/> by one glyph with the replacement text of the
    /// marked content (ISO 32000-2, 14.9.4), e.g. right-to-left text in logical order or ligatures.
    /// </summary>
    private void ReplaceWithActualText(int start, string text)
    {
        if (start >= _glyphs.Count) return; // nothing shown (or hidden)
        var parts = _glyphs.GetRange(start, _glyphs.Count - start);
        _glyphs.RemoveRange(start, parts.Count);
        var first = parts[0];
        var low = parts.MinBy(g => Math.Min(g.ParallelStart, g.ParallelEnd))!;
        var high = parts.MaxBy(g => Math.Max(g.ParallelStart, g.ParallelEnd))!;
        bool lowStarts = low.ParallelStart <= low.ParallelEnd, highEnds = high.ParallelEnd >= high.ParallelStart;
        _glyphs.Add(new TextGlyph
        {
            Text = text,
            X0 = lowStarts ? low.X0 : low.X1, Y0 = lowStarts ? low.Y0 : low.Y1,
            X1 = highEnds ? high.X1 : high.X0, Y1 = highEnds ? high.Y1 : high.Y0,
            DirX = first.DirX, DirY = first.DirY,
            FontSize = first.FontSize,
            SpaceWidth = first.SpaceWidth,
            FontName = first.FontName,
            Bounds = new PdfRectangle(parts.Min(g => g.Bounds.Left), parts.Min(g => g.Bounds.Bottom), parts.Max(g => g.Bounds.Right), parts.Max(g => g.Bounds.Top)),
            Ink = parts.Any(g => g.Ink != null) ? PdfTextExtractor.Union(parts.Where(g => g.Ink != null).Select(g => g.Ink!.Value)) : null,
            Order = start,
            Mcid = first.Mcid,
            Bold = first.Bold,
            Italic = first.Italic,
            Fill = first.Fill,
            Stroke = first.Stroke,
            RenderingMode = first.RenderingMode,
            Paint = first.Paint,
            Clip = first.Clip,
            Transparent = first.Transparent,
            TooSmall = first.TooSmall,
            InHiddenLayer = first.InHiddenLayer,
        });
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

    /// <summary>True if hidden text is excluded and the object (form XObject, annotation) belongs to a hidden layer.</summary>
    private bool IsHidden(PdfDictionary dict) => !_options.IncludeHiddenLayers && IsHiddenLayer(dict);

    /// <summary>True if the object (form XObject, annotation) belongs to a layer hidden when the document is opened.</summary>
    private bool IsHiddenLayer(PdfDictionary dict) => _document != null && _document.IsHiddenContent(dict[PdfName.Get("OC")]);

    private void Show(byte[] bytes, State gs, ref Matrix tm)
    {
        var decoder = GetDecoder(gs.Font);
        if (decoder == null) return;
        string fontName = gs.Font?.GetName(PdfName.BaseFont)?.Value ?? "";
        if (fontName.Contains('+')) fontName = fontName[(fontName.IndexOf('+') + 1)..]; // subset prefix
        var (bold, italic) = Style(gs.Font);
        foreach (var glyph in decoder.Decode(bytes))
        {
            if (++_shown > _maxGlyphs) throw TextWork.TooManyGlyphs(_page, _maxGlyphs, _glyphOption);
            WorkLimit.Check();
            double tx = (glyph.Width * gs.FontSize + gs.CharSpacing + (glyph.IsSingleByteSpace ? gs.WordSpacing : 0)) * gs.HorizontalScale;
            var trm = new Matrix(gs.FontSize * gs.HorizontalScale, 0, 0, gs.FontSize, 0, gs.Rise).Multiply(tm).Multiply(gs.Ctm);
            var start = trm.Transform(0, 0);
            var endMatrix = Matrix.Translate(tx, 0).Multiply(tm).Multiply(gs.Ctm);
            var end = endMatrix.Transform(0, gs.Rise);
            var up = trm.Transform(0, 1);
            double dx = end.X - start.X, dy = end.Y - start.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            double dirX, dirY;
            if (len > 1e-6)
            {
                dirX = dx / len;
                dirY = dy / len;
            }
            else
            {
                var unit = trm.Transform(1, 0);
                double ul = Math.Max(1e-9, Math.Sqrt((unit.X - start.X) * (unit.X - start.X) + (unit.Y - start.Y) * (unit.Y - start.Y)));
                dirX = (unit.X - start.X) / ul;
                dirY = (unit.Y - start.Y) / ul;
            }
            // a text matrix with infinite or undefined values: the direction is undefined too, take that of normal text
            if (!double.IsFinite(dirX) || !double.IsFinite(dirY)) (dirX, dirY) = (1, 0);
            double size = Math.Sqrt((up.X - start.X) * (up.X - start.X) + (up.Y - start.Y) * (up.Y - start.Y));
            bool fills = gs.RenderingMode is 0 or 2 or 4 or 6, strokes = gs.RenderingMode is 1 or 2 or 5 or 6;
            // the shape of the glyph: for letters, to tell whether something painted later covers it, and as what text painted over it lies on
            PdfRectangle? ink = (_inkBounds || _visibility != null) && _hidden == 0 && (glyph.Text.Length > 0 || _visibility != null && fills)
                && GlyphBox(gs.Font, glyph) is { } box ? MapBox(box, trm) : null;
            long paint = _paint++;
            if (_visibility != null && fills && ink is { } inkBox && _hiddenLayer == 0 && gs.FillAlpha > 0) _visibility.AddGlyph(inkBox, paint);
            if (glyph.Text.Length > 0)
            {
                // bounding box: baseline from start to end, ascent 0.8 em, descent 0.2 em
                double ax = -dirY * size, ay = dirX * size;
                double x0 = start.X - ax * 0.2, x1 = end.X - ax * 0.2, x2 = start.X + ax * 0.8, x3 = end.X + ax * 0.8;
                double y0 = start.Y - ay * 0.2, y1 = end.Y - ay * 0.2, y2 = start.Y + ay * 0.8, y3 = end.Y + ay * 0.8;
                var cell = new PdfRectangle(Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)), Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)),
                    Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)), Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)));
                if (gs.RenderingMode >= 4 && _visibility != null)
                    _textClip = _textClip is { } clip ? PdfTextExtractor.Union([clip, cell]) : cell;
                if (_hidden == 0)
                    _glyphs.Add(new TextGlyph
                    {
                        Ink = ink,
                        Text = glyph.Text,
                        X0 = start.X, Y0 = start.Y, X1 = end.X, Y1 = end.Y,
                        DirX = dirX, DirY = dirY,
                        FontSize = size,
                        SpaceWidth = decoder.SpaceWidth * size * gs.HorizontalScale,
                        FontName = fontName,
                        Bounds = cell,
                        Order = _glyphs.Count,
                        Paint = paint,
                        Clip = gs.Clip,
                        Transparent = (fills || strokes) && (!fills || gs.FillAlpha <= 0) && (!strokes || gs.StrokeAlpha <= 0),
                        TooSmall = size * decoder.EmScale < 1 || size * decoder.EmScale * Math.Abs(gs.HorizontalScale) < 1,
                        InHiddenLayer = _hiddenLayer > 0,
                        Mcid = _mcid,
                        Bold = bold,
                        Italic = italic,
                        Fill = gs.Fill,
                        Stroke = gs.Stroke,
                        RenderingMode = gs.RenderingMode,
                    });
            }
            tm = Matrix.Translate(tx, 0).Multiply(tm);
        }
    }
}

/// <summary>Groups glyphs into lines and words.</summary>
internal static class LineBuilder
{
    /// <summary>Returns lines as glyph sequences; the flag marks glyphs that need a space before them.</summary>
    public static List<List<(TextGlyph Glyph, bool SpaceBefore)>> BuildGlyphLines(List<TextGlyph> glyphs, bool sortByPosition, bool detectColumns = false)
    {
        var result = new List<List<(TextGlyph, bool)>>();
        if (glyphs.Count == 0) return result;
        List<List<TextGlyph>> lines;
        if (sortByPosition)
        {
            lines = new List<List<TextGlyph>>();
            foreach (var group in glyphs.GroupBy(g => g.Orientation).OrderBy(g => Math.Abs(g.Key)))
            {
                var sorted = group.OrderByDescending(g => g.Perpendicular).ThenBy(g => g.ParallelStart).ToList();
                List<TextGlyph>? current = null;
                double linePerp = 0;
                foreach (var g in sorted)
                {
                    double tolerance = Math.Max(1, g.FontSize * 0.4);
                    if (current == null || Math.Abs(linePerp - g.Perpendicular) > tolerance)
                    {
                        current = new List<TextGlyph>();
                        lines.Add(current);
                        linePerp = g.Perpendicular;
                    }
                    current.Add(g);
                }
            }
            foreach (var line in lines) line.Sort((a, b) => a.ParallelStart.CompareTo(b.ParallelStart));
        }
        else
        {
            // content order; a new line starts when the baseline changes noticeably or text goes backwards
            lines = new List<List<TextGlyph>>();
            List<TextGlyph>? current = null;
            foreach (var g in glyphs.OrderBy(g => g.Order))
            {
                var last = current?[^1];
                bool newLine = last == null || last.Orientation != g.Orientation ||
                               Math.Abs(last.Perpendicular - g.Perpendicular) > Math.Max(1, g.FontSize * 0.4) ||
                               g.ParallelStart < last.ParallelStart - g.FontSize;
                if (newLine)
                {
                    current = new List<TextGlyph>();
                    lines.Add(current);
                }
                current!.Add(g);
            }
        }

        foreach (var line in lines)
        {
            var entries = new List<(TextGlyph, bool)>();
            TextGlyph? previous = null;
            foreach (var g in line)
            {
                bool space = false;
                if (previous != null)
                {
                    double gap = g.ParallelStart - previous.ParallelEnd;
                    double threshold = Math.Max(previous.SpaceWidth, g.SpaceWidth) * 0.5;
                    if (threshold <= 0) threshold = g.FontSize * 0.15;
                    threshold = Math.Min(threshold, g.FontSize * 0.2);
                    bool hasSpace = previous.Text.EndsWith(' ') || g.Text.StartsWith(' ');
                    space = !hasSpace && gap > threshold;
                    // overlapping duplicates (fake bold): skip identical glyph at the same position
                    if (g.Text == previous.Text && Math.Abs(gap + (previous.ParallelEnd - previous.ParallelStart)) < g.FontSize * 0.05)
                        continue;
                    // a space drawn over the letter before it leaves no gap ("0 5.03.2018" of a generator that moves
                    // back after each space); a gap after it is still found from the positions
                    if (g.Text.Length > 0 && string.IsNullOrWhiteSpace(g.Text) && gap < 0
                        && g.ParallelEnd <= previous.ParallelEnd + g.FontSize * 0.05)
                        continue;
                }
                entries.Add((g, space));
                previous = g;
            }
            if (entries.Count > 0) result.Add(entries);
        }
        return sortByPosition && detectColumns ? ColumnLayout.Order(result) : result;
    }

    public static IReadOnlyList<TextLineInfo> Build(List<TextGlyph> glyphs, bool sortByPosition, bool detectColumns = false)
    {
        var lines = new List<TextLineInfo>();
        foreach (var line in BuildGlyphLines(glyphs, sortByPosition, detectColumns))
            if (ToLineInfo(line) is { } info) lines.Add(info);
        return lines;
    }

    /// <summary>A line of glyphs as text with its words; null for a line of nothing but whitespace.</summary>
    public static TextLineInfo? ToLineInfo(List<(TextGlyph Glyph, bool SpaceBefore)> line)
    {
        var words = new List<TextWord>();
        var wordText = new StringBuilder();
        var wordGlyphs = new List<TextGlyph>();
        var lineText = new StringBuilder();

        void FlushWord()
        {
            if (wordText.Length == 0) return;
            var first = wordGlyphs[0];
            // the style most of the word's characters have
            int chars = wordGlyphs.Sum(g => g.Text.Length);
            words.Add(new TextWord(wordText.ToString(), PdfTextExtractor.Union(wordGlyphs.Select(g => g.Bounds)), Math.Round(first.FontSize, 2), first.FontName)
            {
                IsBold = 2 * wordGlyphs.Where(g => g.Bold).Sum(g => g.Text.Length) > chars,
                IsItalic = 2 * wordGlyphs.Where(g => g.Italic).Sum(g => g.Text.Length) > chars,
            });
            wordText.Clear();
            wordGlyphs.Clear();
        }

        foreach (var (g, spaceBefore) in line)
        {
            if (spaceBefore)
            {
                lineText.Append(' ');
                FlushWord();
            }
            lineText.Append(g.Text);
            foreach (char c in g.Text)
            {
                if (char.IsWhiteSpace(c)) FlushWord();
                else
                {
                    wordText.Append(c);
                    if (wordGlyphs.Count == 0 || !ReferenceEquals(wordGlyphs[^1], g)) wordGlyphs.Add(g);
                }
            }
        }
        FlushWord();
        var text = lineText.ToString().TrimEnd();
        return text.Length == 0 ? null : new TextLineInfo(text, PdfTextExtractor.Union(line.Select(e => e.Glyph.Bounds)), words);
    }
}
