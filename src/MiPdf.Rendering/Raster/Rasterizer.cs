using MiPdf.Graphics;
namespace MiPdf.Rendering.Raster;

/// <summary>
/// Scanline polygon rasterizer with anti-aliasing: each pixel row is sampled with <see cref="SubSamples"/> sub-rows,
/// each sub-row covers the spans between its edge crossings exactly (fractional coverage at the span ends). Supports
/// the nonzero winding and even-odd rules. Coordinates are device pixels (y down).
/// </summary>
internal sealed class Rasterizer
{
    private const int SubSamples = 16;

    private struct Edge
    {
        public double X0, Y0, X1, Y1, Slope;
        public int Direction;
    }

    private readonly List<Edge> _edges = new();
    private double _minY = double.MaxValue, _maxY = double.MinValue, _minX = double.MaxValue, _maxX = double.MinValue;

    public bool IsEmpty => _edges.Count == 0;

    /// <summary>The most edges taken until <see cref="Clear"/> (no limit by default); beyond, <see cref="Truncated"/> is set.</summary>
    public int MaxEdges { get; init; } = int.MaxValue;

    /// <summary>True if edges were left out since <see cref="Clear"/> (<see cref="MaxEdges"/>).</summary>
    public bool Truncated { get; private set; }

    /// <summary>The bounding box of the added edges (device pixels).</summary>
    public (double MinX, double MinY, double MaxX, double MaxY) Bounds => (_minX, _minY, _maxX, _maxY);

    public void Clear()
    {
        _edges.Clear();
        Truncated = false;
        (_minX, _minY, _maxX, _maxY) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
    }

    /// <summary>Adds a closed polygon (the closing edge is added automatically).</summary>
    public void AddPolygon(IReadOnlyList<(double X, double Y)> points)
    {
        WorkLimit.Check(1 + (points.Count >> 6));
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            AddEdge(a.X, a.Y, b.X, b.Y);
        }
    }

    /// <summary>Adds a closed polygon given as x, y, x, y, ... and moved by an offset.</summary>
    public void AddPolygon(double[] xy, double dx, double dy)
    {
        int count = xy.Length / 2;
        if (count < 2) return;
        WorkLimit.Check(1 + (count >> 6));
        double x0 = xy[2 * count - 2] + dx, y0 = xy[2 * count - 1] + dy;
        for (int i = 0; i < count; i++)
        {
            double x1 = xy[2 * i] + dx, y1 = xy[2 * i + 1] + dy;
            AddEdge(x0, y0, x1, y1);
            (x0, y0) = (x1, y1);
        }
    }

    public void AddEdge(double x0, double y0, double x1, double y1)
    {
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1) || y0 == y1) return;
        if (_edges.Count >= MaxEdges)
        {
            Truncated = true;
            return;
        }
        int direction = 1;
        if (y0 > y1)
        {
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
            direction = -1;
        }
        _edges.Add(new Edge { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Slope = (x1 - x0) / (y1 - y0), Direction = direction });
        _minY = Math.Min(_minY, y0);
        _maxY = Math.Max(_maxY, y1);
        _minX = Math.Min(_minX, Math.Min(x0, x1));
        _maxX = Math.Max(_maxX, Math.Max(x0, x1));
    }

    private struct Crossing
    {
        public double X;
        public int Direction, Edge;
    }

    private struct CrossingByX : IComparer<Crossing>
    {
        public int Compare(Crossing a, Crossing b) => a.X.CompareTo(b.X);
    }

    // buffers kept between calls: the coverage of a row (all zero between rows), the edges crossing the current row
    // and their crossings with the current sub-row
    private float[] _coverage = Array.Empty<float>();
    private int[] _active = new int[64];
    private int[] _reordered = new int[64];
    private Crossing[] _crossings = new Crossing[64];

    /// <summary>
    /// Rasterizes the polygons within a window of device pixels (inclusive bounds) and calls <paramref name="row"/>
    /// for every pixel row with coverage: the row, the first and last column (inclusive) and the coverage values
    /// (0..1) indexed by column. Nothing outside of the window is computed or reported.
    /// </summary>
    public void Rasterize(int left, int top, int right, int bottom, bool evenOdd, Action<int, int, int, float[]> row)
    {
        if (_edges.Count == 0) return;
        int y0 = Math.Max(top, ToPixel(Math.Floor(_minY))), y1 = Math.Min(bottom, ToPixel(Math.Ceiling(_maxY)));
        int x0 = Math.Max(left, ToPixel(Math.Floor(_minX))), x1 = Math.Min(right, ToPixel(Math.Ceiling(_maxX)));
        if (y0 > y1 || x0 > x1) return;
        // edges above or below the rows of the window never take part
        if (_minY < y0 || _maxY > y1 + 1)
        {
            int rowsEnd = y1 + 1;
            _edges.RemoveAll(e => e.Y1 <= y0 || e.Y0 >= rowsEnd);
            if (_edges.Count == 0) return;
        }
        WorkLimit.Check(1 + (_edges.Count >> 4));
        _edges.Sort((a, b) => a.Y0.CompareTo(b.Y0));
        var edges = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_edges);
        if (_coverage.Length < right + 2) _coverage = new float[right + 2];
        var coverage = _coverage;
        int activeCount = 0, next = 0;
        const float weight = 1f / SubSamples;
        double clampMax = right + 1.0;
        for (int y = y0; y <= y1; y++)
        {
            // edges overlapping this pixel row
            while (next < edges.Length && edges[next].Y0 < y + 1)
            {
                if (activeCount == _active.Length)
                {
                    Array.Resize(ref _active, 2 * activeCount);
                    Array.Resize(ref _reordered, 2 * activeCount);
                    Array.Resize(ref _crossings, 2 * activeCount);
                }
                _active[activeCount++] = next++;
            }
            int kept = 0;
            for (int i = 0; i < activeCount; i++)
                if (edges[_active[i]].Y1 > y) _active[kept++] = _active[i];
            activeCount = kept;
            if (activeCount == 0) continue;
            WorkLimit.Check(1 + (activeCount >> 3));
            int spanMin = int.MaxValue, spanMax = int.MinValue;
            if (activeCount == 2 && CoversRowVertically(in edges[_active[0]], y) && CoversRowVertically(in edges[_active[1]], y))
            {
                // the inside of a rectangle: every sub-row has the same span, whatever the rule
                double a = Math.Clamp(Math.Min(edges[_active[0]].X0, edges[_active[1]].X0), left, clampMax);
                double b = Math.Clamp(Math.Max(edges[_active[0]].X0, edges[_active[1]].X0), left, clampMax);
                if (b <= a) continue;
                AddSpanOfAllSubRows(coverage, a, b, weight);
                spanMin = (int)a;
                spanMax = Math.Min(right, (int)b);
            }
            else
            {
                for (int s = 0; s < SubSamples; s++)
                {
                    double sy = y + (s + 0.5) / SubSamples;
                    int n = 0, skipped = 0;
                    for (int i = 0; i < activeCount; i++)
                    {
                        int index = _active[i];
                        ref readonly var e = ref edges[index];
                        if (sy < e.Y0 || sy >= e.Y1)
                        {
                            _reordered[activeCount - 1 - skipped++] = index;
                            continue;
                        }
                        _crossings[n++] = new Crossing { X = e.X0 + (sy - e.Y0) * e.Slope, Direction = e.Direction, Edge = index };
                    }
                    if (n < 2) continue;
                    SortByX(_crossings, n);
                    // the edges are kept in the order of their crossings: the next sub-row finds them almost sorted
                    for (int c = 0; c < n; c++) _reordered[c] = _crossings[c].Edge;
                    Array.Reverse(_reordered, n, skipped);
                    (_active, _reordered) = (_reordered, _active);

                    int winding = 0;
                    for (int c = 0; c < n - 1; c++)
                    {
                        winding += _crossings[c].Direction;
                        bool inside = evenOdd ? ((c + 1) & 1) == 1 : winding != 0;
                        if (!inside) continue;
                        double a = Math.Clamp(_crossings[c].X, left, clampMax), b = Math.Clamp(_crossings[c + 1].X, left, clampMax);
                        if (b <= a) continue;
                        AddSpan(coverage, a, b, weight);
                        spanMin = Math.Min(spanMin, (int)a);
                        spanMax = Math.Max(spanMax, Math.Min(right, (int)b));
                    }
                }
                if (spanMin > spanMax) continue;
                for (int x = spanMin; x <= spanMax; x++) coverage[x] = Math.Min(coverage[x], 1f);
            }
            try
            {
                row(y, spanMin, spanMax, coverage);
            }
            finally
            {
                // also after a failure: the buffer is used again and must be empty
                Array.Clear(coverage, spanMin, spanMax - spanMin + 1);
            }
        }
    }

    /// <summary>A device coordinate as a pixel number; values no surface has become the largest or smallest number.</summary>
    internal static int ToPixel(double value) => value >= int.MaxValue ? int.MaxValue : value <= int.MinValue ? int.MinValue : (int)value;

    /// <summary>True for a vertical edge that crosses every sub-row of a pixel row.</summary>
    private static bool CoversRowVertically(in Edge e, int y) => e.Slope == 0 && e.Y0 <= y && e.Y1 >= y + 1;

    /// <summary>
    /// Sorts the crossings of a sub-row by x. They are almost sorted already (the order of the sub-row before), so an
    /// insertion sort is linear; if it has to move too much (edges crossing each other everywhere) a general sort
    /// takes over.
    /// </summary>
    private static void SortByX(Crossing[] crossings, int count)
    {
        long budget = 16L * count + 64;
        for (int i = 1; i < count; i++)
        {
            var item = crossings[i];
            int j = i - 1;
            while (j >= 0 && crossings[j].X > item.X)
            {
                crossings[j + 1] = crossings[j];
                j--;
                if (--budget < 0)
                {
                    crossings[j + 1] = item;
                    crossings.AsSpan(0, count).Sort(new CrossingByX());
                    return;
                }
            }
            crossings[j + 1] = item;
        }
    }

    /// <summary>
    /// The span a..b added once for every sub-row to a row without coverage, with the same sums as
    /// <see cref="AddSpan"/> gives: the pixels within are fully covered, those at the ends by their share.
    /// </summary>
    private static void AddSpanOfAllSubRows(float[] coverage, double a, double b, float weight)
    {
        int ia = (int)a, ib = (int)b;
        if (ia == ib)
        {
            coverage[ia] = Math.Min(Repeated((float)(b - a) * weight), 1f);
            return;
        }
        coverage[ia] = Math.Min(Repeated((float)(ia + 1 - a) * weight), 1f);
        if (ib - ia > 1) coverage.AsSpan(ia + 1, ib - ia - 1).Fill(1f);
        if (ib < coverage.Length) coverage[ib] = Math.Min(Repeated((float)(b - ib) * weight), 1f);

        // the value added sub-row by sub-row, as the general case does (not the same as one multiplication)
        static float Repeated(float value)
        {
            float sum = 0;
            for (int s = 0; s < SubSamples; s++) sum += value;
            return sum;
        }
    }

    private static void AddSpan(float[] coverage, double a, double b, float weight)
    {
        int ia = (int)a, ib = (int)b;
        if (ia == ib)
        {
            coverage[ia] += (float)(b - a) * weight;
            return;
        }
        coverage[ia] += (float)(ia + 1 - a) * weight;
        for (int i = ia + 1; i < ib; i++) coverage[i] += weight;
        if (ib < coverage.Length) coverage[ib] += (float)(b - ib) * weight;
    }
}
