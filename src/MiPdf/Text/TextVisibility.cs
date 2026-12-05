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

    // colors that differ by no more than this in each channel (of 255) count as the same
    private const int SameColor = 13;
    private static readonly Rgb White = new(255, 255, 255);

    private readonly List<Area> _areas = new();

    /// <param name="maxAreas">The most areas kept; beyond it nothing more is kept and <see cref="Overflowed"/> is set.</param>
    public TextVisibility(long maxAreas = long.MaxValue) => MaxAreas = maxAreas;

    /// <summary>The most areas kept.</summary>
    public long MaxAreas { get; }

    /// <summary>
    /// True if more areas were painted than are kept: what can be seen is not known then, and the caller gives up
    /// instead of analyzing.
    /// </summary>
    public bool Overflowed { get; private set; }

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
        if (!(area.Bounds.Width > 0 && area.Bounds.Height > 0)) return;
        if (_areas.Count >= MaxAreas) Overflowed = true;
        else _areas.Add(area);
    }

    /// <summary>Sets <see cref="TextGlyph.Hidden"/> of every glyph of the page.</summary>
    public void Analyze(List<TextGlyph> glyphs, PdfRectangle page)
    {
        var all = new Grid(page, _areas, _ => true);
        var covering = new Grid(page, _areas, a => a.Covers);
        var images = new Grid(page, _areas, a => a.IsImage);
        var cells = new List<int>?[Grid.Levels];
        foreach (var glyph in glyphs)
        {
            var hidden = TextHiding.None;
            var box = glyph.Bounds;
            double x = (box.Left + box.Right) / 2, y = (box.Bottom + box.Top) / 2;
            // the areas are in the order they are painted: those painted before the glyph come before this position
            int position = PaintPosition(glyph.Paint);
            bool invisibleMode = glyph.RenderingMode is 3 or 7;
            if (invisibleMode && !OverImage(images, cells, x, y)) hidden |= TextHiding.InvisibleRenderingMode;
            if (glyph.InHiddenLayer) hidden |= TextHiding.HiddenLayer;
            if (!Contains(page, x, y)) hidden |= TextHiding.OutsidePage;
            if (glyph.Clip is { } clip && !Contains(clip, x, y)) hidden |= TextHiding.Clipped;
            if (glyph.Transparent) hidden |= TextHiding.Transparent;
            if (glyph.TooSmall) hidden |= TextHiding.TooSmall;
            if (!invisibleMode)
            {
                var ink = glyph.Ink ?? box;
                if (IsCovered(covering, cells, x, y, ink, position)) hidden |= TextHiding.Covered;
                // the area painted last before the text where the text is (the page itself is white); unknown if too
                // many areas lie there to look at
                var (found, beneath) = Beneath(all, cells, x, y, box, ink, position);
                var background = !found ? null : beneath == null ? White : beneath.Value.Color;
                if (background is { } paper && SameAs(glyph, paper)) hidden |= TextHiding.SameColorAsBackground;
            }
            glyph.Hidden = hidden;
        }
    }

    // at most this many areas are looked at for each question about a glyph: text drawn many times over the same place
    // would otherwise make the work grow with the square of the text
    private const int MaxAreasPerGlyph = 1024;

    /// <summary>The index of the first area painted at or after <paramref name="paint"/>.</summary>
    private int PaintPosition(long paint)
    {
        int low = 0, high = _areas.Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (_areas[middle].Paint < paint) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>True if an image lies where the glyph is (invisible text over a scan); false if too many images are there.</summary>
    private bool OverImage(Grid images, List<int>?[] cells, double x, double y)
    {
        images.At(x, y, cells);
        int budget = MaxAreasPerGlyph;
        foreach (var list in cells)
        {
            if (list == null) continue;
            foreach (int i in list)
            {
                if (--budget < 0) return false;
                if (Contains(_areas[i].Bounds, x, y)) return true;
            }
        }
        return false;
    }

    /// <summary>True if an opaque rectangle or image painted after the glyph holds its ink.</summary>
    private bool IsCovered(Grid covering, List<int>?[] cells, double x, double y, PdfRectangle ink, int position)
    {
        covering.At(x, y, cells);
        int budget = MaxAreasPerGlyph;
        foreach (var list in cells)
        {
            if (list == null) continue;
            int start = list.BinarySearch(position);
            for (int j = start < 0 ? ~start : start; j < list.Count; j++)
            {
                if (--budget < 0) return false;
                if (Contains(_areas[list[j]].Bounds, ink)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The area painted last before the glyph where the glyph is (null: none, the page); not found if more areas than
    /// <see cref="MaxAreasPerGlyph"/> would have to be looked at.
    /// </summary>
    private (bool Found, Area? Area) Beneath(Grid all, List<int>?[] cells, double x, double y, PdfRectangle box, PdfRectangle ink, int position)
    {
        all.At(x, y, cells);
        int budget = MaxAreasPerGlyph;
        Area? beneath = null;
        foreach (var list in cells)
        {
            if (list == null) continue;
            int start = list.BinarySearch(position);
            // each list runs in the order of painting: the first area that lies beneath, going back, is the last one
            for (int j = (start < 0 ? ~start : start) - 1; j >= 0; j--)
            {
                var area = _areas[list[j]];
                if (beneath != null && area.Paint < beneath.Value.Paint) break;
                if (--budget < 0) return (false, null);
                if (area.Exact ? Contains(area.Bounds, x, y) : Contains(area.Bounds, ink) && (area.IsGlyph || Holds(area.Bounds, box)))
                {
                    beneath = area;
                    break;
                }
            }
        }
        return (true, beneath);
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

    /// <summary>
    /// The areas by the cells of grids over the page, so that a glyph looks only at those near it. There are grids of
    /// 1, 2, 4 … 32 cells in each direction; an area is kept in the finest grid whose cells are as large as the area at
    /// least, so it lies in four cells at most. Areas wholly outside the page are left out: they cannot be beneath or
    /// over visible text. Every list holds the indices of the areas in the order they are painted.
    /// </summary>
    private sealed class Grid
    {
        public const int Levels = 6;
        private readonly List<int>?[][] _cells = new List<int>?[Levels][];
        private readonly double _left, _bottom, _width, _height;

        public Grid(PdfRectangle page, List<Area> areas, Func<Area, bool> include)
        {
            _left = page.Left;
            _bottom = page.Bottom;
            _width = Math.Max(page.Width, 1);
            _height = Math.Max(page.Height, 1);
            for (int level = 0; level < Levels; level++) _cells[level] = new List<int>?[1 << (2 * level)];
            for (int i = 0; i < areas.Count; i++)
            {
                var b = areas[i].Bounds;
                if (!include(areas[i]) || b.Right < page.Left || b.Left > page.Right || b.Top < page.Bottom || b.Bottom > page.Top) continue;
                int level = Levels - 1;
                while (level > 0 && (b.Width > _width / (1 << level) || b.Height > _height / (1 << level))) level--;
                var (c0, r0) = Cell(level, b.Left, b.Bottom);
                var (c1, r1) = Cell(level, b.Right, b.Top);
                int size = 1 << level;
                for (int r = r0; r <= r1; r++)
                    for (int c = c0; c <= c1; c++)
                        (_cells[level][r * size + c] ??= new List<int>()).Add(i);
            }
        }

        private (int Column, int Row) Cell(int level, double x, double y)
        {
            int size = 1 << level;
            return (Math.Clamp((int)Math.Floor((x - _left) / _width * size), 0, size - 1),
                Math.Clamp((int)Math.Floor((y - _bottom) / _height * size), 0, size - 1));
        }

        /// <summary>Fills <paramref name="cells"/> with the areas of the cell at the point in each grid (null: none).</summary>
        public void At(double x, double y, List<int>?[] cells)
        {
            for (int level = 0; level < Levels; level++)
            {
                var (column, row) = Cell(level, x, y);
                cells[level] = _cells[level][row * (1 << level) + column];
            }
        }
    }
}
