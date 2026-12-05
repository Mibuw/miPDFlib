using MiPdf.Graphics;

namespace MiPdf.Text;

/// <summary>
/// What is painted on a page besides text, as far as it decides whether text can be seen
/// (<see cref="TextLetter.HiddenBy"/>, <see cref="TextExtractionOptions.VisibleTextOnly"/>): filled areas with their
/// colors, images, shadings and glyphs, in the order they are painted. Areas are kept as rectangles: the bounds of a
/// path, of an image, of the clipping path – so an area may be taken for larger than it is. An area that is a
/// rectangle exactly (clipped by rectangles only) is beneath text where the text's center is; a glyph where it holds
/// the ink of the text (a symbol with a letter on it); any other area where it holds the ink of the text and is at
/// least as wide and high as the text's line – a circle behind a word, not the outlines of the same word. An area
/// counts as covering text only if it is a rectangle exactly and opaque.
/// </summary>
internal sealed class TextVisibility
{
    /// <summary>
    /// A painted area: its color (null: an image, a shading, a pattern or a glyph), whether its bounds are its shape,
    /// whether it surely covers what is beneath.
    /// </summary>
    private readonly record struct Area(PdfRectangle Bounds, long Paint, Rgb? Color, bool Exact, bool Covers, bool IsImage, bool IsGlyph = false);

    private const int GridSize = 32;
    // colors that differ by no more than this in each channel (of 255) count as the same
    private const int SameColor = 13;
    private static readonly Rgb White = new(255, 255, 255);

    private readonly List<Area> _areas = new();

    /// <summary>
    /// A filled path or rectangle (<paramref name="color"/> null for a pattern or a translucent fill;
    /// <paramref name="exact"/>: a rectangle clipped by rectangles only).
    /// </summary>
    public void AddFill(PdfRectangle bounds, long paint, PdfColor? color, bool exact) =>
        Add(new Area(bounds, paint, color is { } c ? ToRgb(c) : null, exact, Covers: exact && color != null, IsImage: false));

    /// <summary>An image (or an image mask, which paints with the fill color: <paramref name="covers"/> false).</summary>
    public void AddImage(PdfRectangle bounds, long paint, bool exact, bool covers) =>
        Add(new Area(bounds, paint, null, exact, covers && exact, IsImage: true));

    /// <summary>A shading painted over an area: its colors are not known.</summary>
    public void AddShading(PdfRectangle bounds, long paint, bool exact) => Add(new Area(bounds, paint, null, exact, Covers: false, IsImage: false));

    /// <summary>
    /// A glyph filled (its ink): text painted over it is not compared with what is beneath the glyph – such as a
    /// symbol in a box, or a word printed twice, as text and as outlines.
    /// </summary>
    public void AddGlyph(PdfRectangle ink, long paint) => Add(new Area(ink, paint, null, Exact: false, Covers: false, IsImage: false, IsGlyph: true));

    private void Add(Area area)
    {
        if (area.Bounds.Width > 0 && area.Bounds.Height > 0) _areas.Add(area);
    }

    /// <summary>Sets <see cref="TextGlyph.Hidden"/> of every glyph of the page.</summary>
    public void Analyze(List<TextGlyph> glyphs, PdfRectangle page)
    {
        var grid = new Grid(page, _areas);
        foreach (var glyph in glyphs)
        {
            var hidden = TextHiding.None;
            var box = glyph.Bounds;
            double x = (box.Left + box.Right) / 2, y = (box.Bottom + box.Top) / 2;
            var candidates = grid.At(x, y);
            bool invisibleMode = glyph.RenderingMode is 3 or 7;
            if (invisibleMode && !candidates.Any(i => _areas[i].IsImage && Contains(_areas[i].Bounds, x, y)))
                hidden |= TextHiding.InvisibleRenderingMode;
            if (glyph.InHiddenLayer) hidden |= TextHiding.HiddenLayer;
            if (!Contains(page, x, y)) hidden |= TextHiding.OutsidePage;
            if (glyph.Clip is { } clip && !Contains(clip, x, y)) hidden |= TextHiding.Clipped;
            if (glyph.Transparent) hidden |= TextHiding.Transparent;
            if (glyph.TooSmall) hidden |= TextHiding.TooSmall;
            if (!invisibleMode)
            {
                // the area painted last before the text where the text is (the page itself is white)
                Area? beneath = null;
                var ink = glyph.Ink ?? box;
                foreach (int i in candidates)
                {
                    var area = _areas[i];
                    if (area.Paint < glyph.Paint && (area.Exact ? Contains(area.Bounds, x, y) : Contains(area.Bounds, ink) && (area.IsGlyph || Holds(area.Bounds, box)))
                        && (beneath == null || area.Paint > beneath.Value.Paint))
                        beneath = area;
                    if (area.Paint > glyph.Paint && area.Covers && Contains(area.Bounds, ink)) hidden |= TextHiding.Covered;
                }
                var background = beneath == null ? White : beneath.Value.Color;
                if (background is { } paper && SameAs(glyph, paper)) hidden |= TextHiding.SameColorAsBackground;
            }
            glyph.Hidden = hidden;
        }
    }

    /// <summary>True if the colors the text is drawn in (fill, stroke or both, by its rendering mode) are all that of the background.</summary>
    private static bool SameAs(TextGlyph glyph, Rgb background)
    {
        bool fills = glyph.RenderingMode is 0 or 2 or 4 or 6, strokes = glyph.RenderingMode is 1 or 2 or 5 or 6;
        if (fills && (glyph.Fill is not { } fill || !Near(ToRgb(fill), background))) return false;
        if (strokes && (glyph.Stroke is not { } stroke || !Near(ToRgb(stroke), background))) return false;
        return fills || strokes;
    }

    private static bool Near(Rgb a, Rgb b) => Math.Abs(a.R - b.R) <= SameColor && Math.Abs(a.G - b.G) <= SameColor && Math.Abs(a.B - b.B) <= SameColor;

    private static Rgb ToRgb(PdfColor color) => color.ColorSpace switch
    {
        PdfColorSpace.Gray => ColorSpace.Gray.ToRgb([color.C1]),
        PdfColorSpace.Rgb => ColorSpace.Rgb.ToRgb([color.C1, color.C2, color.C3]),
        _ => ColorSpace.Cmyk.ToRgb([color.C1, color.C2, color.C3, color.C4]),
    };

    private static bool Contains(PdfRectangle r, double x, double y) => x >= r.Left && x <= r.Right && y >= r.Bottom && y <= r.Top;

    /// <summary>True if the area is at least as wide and as high as the box.</summary>
    private static bool Holds(PdfRectangle area, PdfRectangle box) => area.Width >= box.Width - 0.01 && area.Height >= box.Height - 0.01;

    private static bool Contains(PdfRectangle outer, PdfRectangle inner) =>
        inner.Left >= outer.Left - 0.01 && inner.Right <= outer.Right + 0.01 && inner.Bottom >= outer.Bottom - 0.01 && inner.Top <= outer.Top + 0.01;

    /// <summary>The areas by the cells of a grid over the page, so that a glyph looks only at those near it.</summary>
    private sealed class Grid
    {
        private readonly List<int>[] _cells = new List<int>[GridSize * GridSize];
        private readonly double _left, _bottom, _cellWidth, _cellHeight;

        public Grid(PdfRectangle page, List<Area> areas)
        {
            _left = page.Left;
            _bottom = page.Bottom;
            _cellWidth = Math.Max(page.Width, 1) / GridSize;
            _cellHeight = Math.Max(page.Height, 1) / GridSize;
            for (int i = 0; i < areas.Count; i++)
            {
                var (c0, r0) = Cell(areas[i].Bounds.Left, areas[i].Bounds.Bottom);
                var (c1, r1) = Cell(areas[i].Bounds.Right, areas[i].Bounds.Top);
                for (int r = r0; r <= r1; r++)
                    for (int c = c0; c <= c1; c++)
                        (_cells[r * GridSize + c] ??= new List<int>()).Add(i);
            }
        }

        private (int Column, int Row) Cell(double x, double y) =>
            (Math.Clamp((int)Math.Floor((x - _left) / _cellWidth), 0, GridSize - 1), Math.Clamp((int)Math.Floor((y - _bottom) / _cellHeight), 0, GridSize - 1));

        public IReadOnlyList<int> At(double x, double y)
        {
            var (column, row) = Cell(x, y);
            return (IReadOnlyList<int>?)_cells[row * GridSize + column] ?? Array.Empty<int>();
        }
    }
}
