using MiPdf.Graphics;
using MiPdf.Objects;
using MiPdf.Text;

namespace MiPdf.Content;

/// <summary>
/// Finds empty areas of a page, e.g. to place a signature or a stamp where it does not cover content. Occupied are
/// text (word boxes), images, painted vector graphics (bounding boxes) and – optionally – annotations. The result
/// consists of maximal free rectangles (they may overlap), largest first.
/// </summary>
public static class FreeSpaceFinder
{
    /// <summary>Maximum number of candidate rectangles kept during the search (protects against very complex pages).</summary>
    private const int MaxCandidates = 2000;

    /// <summary>
    /// The most occupied rectangles kept one by one; what is painted beyond them counts as occupying the bounds of all
    /// of it together, so that a page of millions of shapes takes little memory and leaves out no content.
    /// </summary>
    private const int MaxOccupied = 100_000;

    /// <summary>
    /// Maximal free rectangles of at least <paramref name="minWidth"/> x <paramref name="minHeight"/> points within the
    /// crop box of <paramref name="page"/>, largest first.
    /// </summary>
    /// <param name="page">The page to analyze.</param>
    /// <param name="minWidth">Minimum width of a free rectangle in points.</param>
    /// <param name="minHeight">Minimum height of a free rectangle in points.</param>
    /// <param name="includeAnnotations">Treat the rectangles of annotations as occupied (popup and hidden annotations are ignored).</param>
    /// <exception cref="PdfException">The content of the page is damaged, takes longer than the default
    /// <see cref="TextExtractionOptions.Timeout"/> or shows more than the default <see cref="TextExtractionOptions.MaxGlyphs"/>.</exception>
    public static IReadOnlyList<PdfRectangle> Find(PdfPage page, double minWidth, double minHeight, bool includeAnnotations = true)
    {
        ArgumentNullException.ThrowIfNull(page);
        return TextWork.Run(page, new TextExtractionOptions().Timeout, "Finding free space on {0}", "TextExtractionOptions.Timeout",
            () => FindOnPage(page, minWidth, minHeight, includeAnnotations));
    }

    private static IReadOnlyList<PdfRectangle> FindOnPage(PdfPage page, double minWidth, double minHeight, bool includeAnnotations)
    {
        var occupied = new List<PdfRectangle>();
        PdfRectangle? rest = null;
        void Occupy(PdfRectangle box)
        {
            if (occupied.Count < MaxOccupied) occupied.Add(box);
            else rest = rest is { } r ? PdfTextExtractor.Union([r, box]) : box;
        }
        foreach (var word in PdfTextExtractor.ExtractWords(page)) Occupy(word.Bounds);
        new GraphicsWalker
        {
            Image = (_, ctm, _) =>
            {
                var c = new[] { ctm.Transform(0, 0), ctm.Transform(1, 0), ctm.Transform(0, 1), ctm.Transform(1, 1) };
                Occupy(new PdfRectangle(c.Min(p => p.X), c.Min(p => p.Y), c.Max(p => p.X), c.Max(p => p.Y)));
            },
            Path = box =>
            {
                // hairlines have no area: give them a minimal extent so they still separate free areas
                Occupy(new PdfRectangle(box.Left - 0.5, box.Bottom - 0.5, box.Right + 0.5, box.Top + 0.5));
            },
        }.Walk(page.GetContentBytes(), page.GetInheritable(PdfName.Resources) as PdfDictionary, Matrix.Identity);
        if (includeAnnotations)
            foreach (var annotation in page.Annotations)
                if (annotation.Subtype != "Popup" && (annotation.Flags & AnnotationFlags.Hidden) == 0 && annotation.Rect.Width > 0) Occupy(annotation.Rect);
        if (rest is { } all) occupied.Add(all);
        return Find(page.CropBox, occupied, minWidth, minHeight);
    }

    /// <summary>Maximal free rectangles inside <paramref name="area"/> that do not intersect any occupied rectangle.</summary>
    public static IReadOnlyList<PdfRectangle> Find(PdfRectangle area, IEnumerable<PdfRectangle> occupied, double minWidth, double minHeight)
    {
        var free = new List<PdfRectangle> { area };
        foreach (var block in occupied)
        {
            if (block.Right <= area.Left || block.Left >= area.Right || block.Top <= area.Bottom || block.Bottom >= area.Top) continue;
            WorkLimit.Check(1 + free.Count);
            var next = new List<PdfRectangle>(free.Count + 8);
            foreach (var f in free)
            {
                if (block.Left >= f.Right || block.Right <= f.Left || block.Bottom >= f.Top || block.Top <= f.Bottom)
                {
                    next.Add(f);
                    continue;
                }
                // up to four maximal fragments around the block
                if (block.Left > f.Left) next.Add(new PdfRectangle(f.Left, f.Bottom, block.Left, f.Top));
                if (block.Right < f.Right) next.Add(new PdfRectangle(block.Right, f.Bottom, f.Right, f.Top));
                if (block.Bottom > f.Bottom) next.Add(new PdfRectangle(f.Left, f.Bottom, f.Right, block.Bottom));
                if (block.Top < f.Top) next.Add(new PdfRectangle(f.Left, block.Top, f.Right, f.Top));
            }
            free = RemoveContained(next.Where(r => r.Width >= minWidth && r.Height >= minHeight).ToList());
            if (free.Count > MaxCandidates) free = free.OrderByDescending(r => r.Width * r.Height).Take(MaxCandidates).ToList();
            if (free.Count == 0) break;
        }
        return free.OrderByDescending(r => r.Width * r.Height).ThenByDescending(r => r.Top).ThenBy(r => r.Left).ToList();
    }

    private static List<PdfRectangle> RemoveContained(List<PdfRectangle> rects)
    {
        rects.Sort((a, b) => (b.Width * b.Height).CompareTo(a.Width * a.Height));
        var result = new List<PdfRectangle>(rects.Count);
        foreach (var r in rects)
        {
            bool contained = false;
            foreach (var k in result)
            {
                if (r.Left >= k.Left - 1e-6 && r.Right <= k.Right + 1e-6 && r.Bottom >= k.Bottom - 1e-6 && r.Top <= k.Top + 1e-6)
                {
                    contained = true;
                    break;
                }
            }
            if (!contained) result.Add(r);
        }
        return result;
    }
}
