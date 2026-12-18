namespace MiPdf.Redaction;

/// <summary>
/// The areas of a redaction in a tree of bounding boxes, so that a glyph, a path or an image is compared only with the
/// areas near it – a document with many matches would otherwise take time that grows with the matches times the
/// content. The tree is packed once (sort-tile-recursive): the areas sorted into vertical slices by their centers and
/// within each slice from bottom to top, then grouped by 16 into nodes, and those again by 16 up to the root.
/// </summary>
internal sealed class AreaTree
{
    private const int NodeSize = 16;

    // the boxes of all levels: the areas (in the order of the tree) first, then the nodes of each level up to the root
    private readonly PdfRectangle[] _boxes;
    private readonly int[] _levelStart;
    private readonly int[] _levelCount;
    private readonly Stack<(int Level, int Index)> _stack = new();

    /// <summary>True if there are no areas.</summary>
    public bool IsEmpty => _levelCount[0] == 0;

    public AreaTree(IReadOnlyList<PdfRectangle> areas)
    {
        int n = areas.Count;
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        var centersX = new double[n];
        var centersY = new double[n];
        for (int i = 0; i < n; i++)
        {
            centersX[i] = areas[i].Left + areas[i].Right;
            centersY[i] = areas[i].Bottom + areas[i].Top;
        }
        Array.Sort(order, (a, b) => centersX[a].CompareTo(centersX[b]));
        int sliceSize = (int)Math.Ceiling(Math.Sqrt((n + NodeSize - 1) / NodeSize)) * NodeSize;
        for (int start = 0; start < n; start += Math.Max(sliceSize, 1))
            Array.Sort(order, start, Math.Min(Math.Max(sliceSize, 1), n - start), Comparer<int>.Create((a, b) => centersY[a].CompareTo(centersY[b])));

        var boxes = new List<PdfRectangle>(n + n / (NodeSize - 1) + 1);
        foreach (int i in order) boxes.Add(areas[i]);
        var starts = new List<int> { 0 };
        var counts = new List<int> { n };
        int levelStart = 0, count = n;
        while (count > 1)
        {
            int parents = (count + NodeSize - 1) / NodeSize;
            for (int p = 0; p < parents; p++)
            {
                int first = levelStart + p * NodeSize, last = Math.Min(levelStart + count, first + NodeSize);
                double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
                for (int c = first; c < last; c++)
                {
                    var b = boxes[c];
                    left = Math.Min(left, b.Left);
                    bottom = Math.Min(bottom, b.Bottom);
                    right = Math.Max(right, b.Right);
                    top = Math.Max(top, b.Top);
                }
                boxes.Add(new PdfRectangle(left, bottom, right, top));
            }
            levelStart += count;
            count = parents;
            starts.Add(levelStart);
            counts.Add(count);
        }
        _boxes = boxes.ToArray();
        _levelStart = starts.ToArray();
        _levelCount = counts.ToArray();
    }

    /// <summary>
    /// True if an area for which <paramref name="match"/> holds is found. The search goes only into nodes for which
    /// <paramref name="enter"/> holds, so <paramref name="enter"/> must hold for every box that contains a matching
    /// area. Every box looked at takes one from <paramref name="budget"/>; below zero the search stops with false.
    /// </summary>
    public bool Any<T>(T state, Func<T, PdfRectangle, bool> enter, Func<T, PdfRectangle, bool> match, ref int budget)
    {
        if (_boxes.Length == 0) return false;
        _stack.Clear();
        _stack.Push((_levelStart.Length - 1, 0));
        while (_stack.Count > 0)
        {
            var (level, index) = _stack.Pop();
            var box = _boxes[_levelStart[level] + index];
            if (--budget < 0) return false;
            if (!enter(state, box)) continue;
            if (level == 0)
            {
                if (match(state, box)) return true;
                continue;
            }
            int first = index * NodeSize, last = Math.Min(first + NodeSize, _levelCount[level - 1]);
            for (int child = first; child < last; child++) _stack.Push((level - 1, child));
        }
        return false;
    }

    /// <summary>The areas that touch <paramref name="box"/> (edges included).</summary>
    public List<PdfRectangle> Touching(PdfRectangle box)
    {
        var found = new List<PdfRectangle>();
        int budget = int.MaxValue;
        Any((box, found), static (s, b) => Touches(b, s.box), static (s, a) =>
        {
            s.found.Add(a);
            return false;
        }, ref budget);
        return found;
    }

    /// <summary>True if the rectangles overlap or touch.</summary>
    public static bool Touches(PdfRectangle a, PdfRectangle b) =>
        a.Left <= b.Right && b.Left <= a.Right && a.Bottom <= b.Top && b.Bottom <= a.Top;
}
