using MiPdf.Content;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Objects;
using MiPdf.Fonts.Programs;
using MiPdf.Rendering.Fonts;
using MiPdf.Rendering.Raster;

namespace MiPdf.Rendering;

/// <summary>
/// Interprets content streams (ISO 32000-2, 8, 9 and 11) and paints them on a <see cref="Surface"/>: paths (fill,
/// stroke, clip), text (all rendering modes, embedded and substituted fonts, Type 3 fonts), colors, tiling and shading
/// patterns, shadings, opacity, blend modes, soft masks, transparency groups, images, image masks, form XObjects and
/// optional content. The matrix passed in maps user space to device pixels.
/// </summary>
internal sealed class ContentRenderer
{
    private const int MaxDepth = 16;
    private const double Tolerance = 0.25; // flattening tolerance in device pixels

    private Surface _surface; // swapped while transparency groups, soft masks and pattern cells are rendered
    private readonly PdfDocument _document;
    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);
    private Rasterizer _rasterizer = new() { MaxEdges = MaxPathPoints }; // replaced while a pattern cell is rendered during a fill
    private readonly Dictionary<PdfDictionary, FontOutlines> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, Shading?> _shadings = new(ReferenceEqualityComparer.Instance);
    private readonly List<((PdfStream Pattern, int Width, int Height, double LineWidth, Rgb? Color) Key, Tile Tile)> _tiles = new();
    private readonly List<((PdfDictionary Mask, Matrix Ctm, int Width) Key, byte[] Mask)> _softMasks = new();
    private int _depth, _groupDepth;
    private double _minLineWidth = 1; // device pixels (more while a supersampled pattern cell is rendered)
    private readonly MemoryBudget _budget;

    /// <summary>Tiling patterns drawn in the cell of a pattern drawn in the cell of ... at most so deep.</summary>
    private const int MaxPatternDepth = 4;

    /// <summary>
    /// The operators drawn at most per page in the cells of patterns that are themselves drawn in a pattern cell: each
    /// level draws its cell several times, so that nested patterns could multiply the work without bound.
    /// </summary>
    private const int MaxNestedPatternOperators = 1_000_000;

    private int _patternDepth, _nestedPatternOperators;

    public ContentRenderer(Surface surface, PdfDocument document, MemoryBudget budget)
    {
        _surface = surface;
        _document = document;
        _budget = budget;
    }

    /// <summary>
    /// The most segments of a path (also of the glyph outlines of text in a stroking or clipping mode), and the most
    /// points and edges of what is painted at once – some fifty bytes each; the rest is left out, with a warning. The
    /// paths of ordinary pages have some ten thousand segments at most; a few bytes of compressed content could
    /// otherwise take gigabytes.
    /// </summary>
    private const int MaxPathSegments = 1_000_000, MaxPathPoints = 2_000_000;

    /// <summary>Warns that a path or text was too large to paint whole (<see cref="MaxPathSegments"/>).</summary>
    private static void WarnIfTruncated(bool truncated)
    {
        if (truncated)
            DiagnosticContext.Warning(PdfDiagnosticCode.MemoryLimit,
                "A path or text is too large to paint at once (more than 1,000,000 segments or 2,000,000 points); the rest of it is left out.");
    }

    /// <summary>A path within the limits of <see cref="MaxPathSegments"/>.</summary>
    private static PathGeometry NewPath() => new() { MaxSegments = MaxPathSegments, MaxPoints = MaxPathPoints };

    /// <summary>
    /// Reserves memory for an intermediate image; false, with a warning that says what was simplified instead, if the
    /// page has none left (<see cref="PdfRenderOptions.MemoryLimit"/>).
    /// </summary>
    private bool Reserve(long bytes, string instead)
    {
        if (_budget.TryReserve(bytes)) return true;
        DiagnosticContext.Warning(PdfDiagnosticCode.MemoryLimit,
            $"Rendering the page needs more memory than PdfRenderOptions.MemoryLimit allows; {instead}.");
        return false;
    }

    /// <summary>Drops the cached pattern cells, soft masks and images and releases their memory (the page is done).</summary>
    public void ReleaseCaches()
    {
        foreach (var (_, tile) in _tiles) _budget.Release(tile.Bytes);
        foreach (var (_, mask) in _softMasks) _budget.Release(mask.LongLength);
        _budget.Release(_imageBytes);
        _tiles.Clear();
        _softMasks.Clear();
        _images.Clear();
        _imageBytes = 0;
    }

    /// <summary>Replaces the memory held for the clip or soft mask of a level by that of a new one (negative: unchanged).</summary>
    private void Replace(ref long held, long created)
    {
        if (created < 0) return;
        _budget.Release(held);
        held = created;
    }

    /// <summary>
    /// The clip of a graphics state: a rectangle of device pixels (inclusive bounds, empty when X1 is below X0) and
    /// the share of each of its pixels that lies inside. Nothing is painted outside of the rectangle, so a clip costs
    /// memory and time for its own region only, not for the page.
    /// </summary>
    private sealed class ClipRegion(int x0, int y0, int x1, int y1, byte[]? mask)
    {
        public static readonly ClipRegion Nothing = new(0, 0, -1, -1, null);

        public readonly int X0 = x0, Y0 = y0, X1 = x1, Y1 = y1;

        /// <summary>One value per pixel of the rectangle, row by row (0 outside, 255 inside); null if all of them are inside.</summary>
        public readonly byte[]? Mask = mask;

        public (int X0, int Y0, int X1, int Y1) Bounds => (X0, Y0, X1, Y1);

        /// <summary>Where a pixel row starts in <see cref="Mask"/>, less X0: the column is added to it.</summary>
        public int RowStart(int y) => (y - Y0) * (X1 - X0 + 1) - X0;
    }

    private sealed class GraphicsState
    {
        public Matrix Ctm;
        public ClipRegion? Clip;
        public (int X0, int Y0, int X1, int Y1)? ClipBounds => Clip?.Bounds; // device pixels the clip leaves (inclusive)
        public ColorSpace FillSpace = ColorSpace.Gray, StrokeSpace = ColorSpace.Gray;
        public double[] FillColor = { 0 }, StrokeColor = { 0 };
        public double LineWidth = 1, MiterLimit = 10, DashPhase;
        public int LineCap, LineJoin;
        public double[] Dash = Array.Empty<double>();
        public double FillAlpha = 1, StrokeAlpha = 1;
        public BlendMode BlendMode;
        public byte[]? SoftMask;          // per device pixel of the surface
        public PdfDictionary? FillPattern, StrokePattern;
        public Matrix BaseCtm;            // the default space of the content stream (pattern space parent)
        public PdfDictionary? Resources;  // of the content stream (for shading color spaces)

        // text state (ISO 32000-2, 9.3)
        public PdfDictionary? Font;
        public double FontSize = 1, CharSpacing, WordSpacing, HorizontalScale = 1, Leading, Rise;
        public int RenderMode;

        public GraphicsState Clone() => (GraphicsState)MemberwiseClone();

        public Rgb Fill => FillSpace.ToRgb(Pad(FillColor, FillSpace.Components));

        public Rgb Stroke => StrokeSpace.ToRgb(Pad(StrokeColor, StrokeSpace.Components));

        private static double[] Pad(double[] values, int n) => values.Length >= n ? values : values.Concat(new double[n - values.Length]).ToArray();
    }

    public void Render(byte[] content, PdfDictionary? resources, Matrix ctm) =>
        Render(content, resources, new GraphicsState { Ctm = ctm, BaseCtm = ctm }, 0);

    /// <summary>Renders a form XObject (e.g. an annotation appearance) with <paramref name="ctm"/> as the current matrix.</summary>
    public void RenderForm(PdfStream form, PdfDictionary? resources, Matrix ctm) =>
        DrawForm(form, resources, new GraphicsState { Ctm = ctm, BaseCtm = ctm }, 0);

    private void Render(byte[] content, PdfDictionary? resources, GraphicsState gs, int depth)
    {
        if (depth > MaxDepth)
        {
            DiagnosticContext.Warning(PdfDiagnosticCode.NestingTooDeep, $"Content is nested more than {MaxDepth} levels deep; the inner levels are not drawn.");
            return;
        }
        int outerDepth = _depth;
        _depth = depth;
        try
        {
            RenderOperators(content, resources, gs, depth);
        }
        finally
        {
            _depth = outerDepth;
        }
    }

    private const int MaxFailedOperations = 1000;
    private int _failedOperations;

    private void RenderOperators(byte[] content, PdfDictionary? resources, GraphicsState gs, int depth)
    {
        gs.Resources = resources;
        // the states saved by q with the memory of the clip and the soft mask set at their level (released with them);
        // a state dropped by the bounded stack keeps its memory reserved until the page is done
        var stack = new BoundedStack<(GraphicsState State, long Clip, long Mask)>();
        var path = NewPath();
        var marked = new Stack<bool>();
        long clipBytes = 0, maskBytes = 0;
        try
        {
            RenderOperators(content, resources, gs, depth, stack, path, marked, ref clipBytes, ref maskBytes);
        }
        finally
        {
            _budget.Release(clipBytes + maskBytes);
            foreach (var (_, clip, mask) in stack.Items()) _budget.Release(clip + mask);
        }
    }

    private void RenderOperators(byte[] content, PdfDictionary? resources, GraphicsState gs, int depth,
        BoundedStack<(GraphicsState State, long Clip, long Mask)> stack, PathGeometry path, Stack<bool> marked, ref long clipBytes, ref long maskBytes)
    {
        int? pendingClip = null; // 0 nonzero, 1 even-odd
        int hidden = 0;
        Matrix tm = Matrix.Identity, tlm = Matrix.Identity;
        PathGeometry? textClip = null; // glyph outlines of clipping text modes, applied at ET

        foreach (var op in ContentParser.Parse(content))
        {
            var o = op.Operands;
            WorkLimit.Check();
            if (_patternDepth >= 2 && ++_nestedPatternOperators > MaxNestedPatternOperators)
            {
                if (_nestedPatternOperators == MaxNestedPatternOperators + 1)
                    DiagnosticContext.Warning(PdfDiagnosticCode.NestingTooDeep,
                        $"Tiling patterns drawn in pattern cells take more than {MaxNestedPatternOperators:N0} operators; the rest of them is not painted.");
                return;
            }
            // an operation that fails on damaged data is skipped, as viewers do; the page is drawn as far as it can be
            try
            {
                switch (op.Operator)
                {
                    // graphics state
                    case "q":
                        stack.Push((gs.Clone(), clipBytes, maskBytes));
                        clipBytes = maskBytes = 0;
                        break;
                    case "Q":
                        if (stack.TryPop(out var saved))
                        {
                            _budget.Release(clipBytes + maskBytes);
                            (gs, clipBytes, maskBytes) = saved;
                        }
                        break;
                    case "cm":
                        if (o.Count >= 6) gs.Ctm = M(o).Multiply(gs.Ctm);
                        break;
                    case "w":
                        gs.LineWidth = N(o, 0);
                        break;
                    case "J":
                        gs.LineCap = (int)N(o, 0);
                        break;
                    case "j":
                        gs.LineJoin = (int)N(o, 0);
                        break;
                    case "M":
                        gs.MiterLimit = N(o, 0);
                        break;
                    case "d":
                        if (o.Count >= 2 && o[0] is PdfArray dash)
                        {
                            gs.Dash = dash.Select(v => (v.Resolve() as PdfNumber)?.Value ?? 0).ToArray();
                            gs.DashPhase = N(o, 1);
                        }
                        break;
                    case "gs":
                        if (o.Count >= 1 && o[0] is PdfName gsName && resources?.GetDictionary(PdfName.ExtGState)?.GetDictionary(gsName) is { } ext)
                        {
                            var softMask = gs.SoftMask;
                            ApplyExtGState(ext, gs);
                            if (!ReferenceEquals(softMask, gs.SoftMask))
                            {
                                long size = gs.SoftMask?.LongLength ?? 0;
                                if (size > 0 && !Reserve(size, "a soft mask was left out"))
                                {
                                    gs.SoftMask = null;
                                    size = 0;
                                }
                                Replace(ref maskBytes, size);
                            }
                        }
                        break;

                    // colors
                    case "CS":
                        gs.StrokeSpace = ColorSpace.Resolve(o.Count > 0 ? o[0] : null, resources);
                        gs.StrokeColor = gs.StrokeSpace.Initial;
                        break;
                    case "cs":
                        gs.FillSpace = ColorSpace.Resolve(o.Count > 0 ? o[0] : null, resources);
                        gs.FillColor = gs.FillSpace.Initial;
                        break;
                    case "SC" or "SCN":
                        gs.StrokeColor = Numbers(o);
                        gs.StrokePattern = gs.StrokeSpace.IsPattern ? PatternOf(o, resources) : null;
                        break;
                    case "sc" or "scn":
                        gs.FillColor = Numbers(o);
                        gs.FillPattern = gs.FillSpace.IsPattern ? PatternOf(o, resources) : null;
                        break;
                    case "G":
                        (gs.StrokeSpace, gs.StrokeColor) = (ColorSpace.Gray, Numbers(o));
                        break;
                    case "g":
                        (gs.FillSpace, gs.FillColor) = (ColorSpace.Gray, Numbers(o));
                        break;
                    case "RG":
                        (gs.StrokeSpace, gs.StrokeColor) = (ColorSpace.Rgb, Numbers(o));
                        break;
                    case "rg":
                        (gs.FillSpace, gs.FillColor) = (ColorSpace.Rgb, Numbers(o));
                        break;
                    case "K":
                        (gs.StrokeSpace, gs.StrokeColor) = (ColorSpace.Cmyk, Numbers(o));
                        break;
                    case "k":
                        (gs.FillSpace, gs.FillColor) = (ColorSpace.Cmyk, Numbers(o));
                        break;

                    // path construction
                    case "m":
                        path.MoveTo(N(o, 0), N(o, 1));
                        break;
                    case "l":
                        path.LineTo(N(o, 0), N(o, 1));
                        break;
                    case "c":
                        path.CurveTo(N(o, 0), N(o, 1), N(o, 2), N(o, 3), N(o, 4), N(o, 5));
                        break;
                    case "v":
                        path.CurveTo(path.Current.X, path.Current.Y, N(o, 0), N(o, 1), N(o, 2), N(o, 3));
                        break;
                    case "y":
                        path.CurveTo(N(o, 0), N(o, 1), N(o, 2), N(o, 3), N(o, 2), N(o, 3));
                        break;
                    case "h":
                        path.Close();
                        break;
                    case "re":
                        path.Rectangle(N(o, 0), N(o, 1), N(o, 2), N(o, 3));
                        break;

                    // path painting
                    case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                        string p = op.Operator;
                        if (p is "s" or "b" or "b*") path.Close();
                        if (hidden == 0)
                        {
                            if (p is "f" or "F" or "B" or "b") Fill(path, gs, evenOdd: false);
                            else if (p is "f*" or "B*" or "b*") Fill(path, gs, evenOdd: true);
                            if (p is "S" or "s" or "B" or "B*" or "b" or "b*") Stroke(path, gs);
                        }
                        if (pendingClip is { } rule) Replace(ref clipBytes, ApplyClip(path, gs, rule == 1));
                        pendingClip = null;
                        path.Clear();
                        break;
                    case "W":
                        pendingClip = 0;
                        break;
                    case "W*":
                        pendingClip = 1;
                        break;

                    // shadings
                    case "sh":
                        if (hidden == 0 && o.Count >= 1 && o[0] is PdfName shadingName
                            && GetShading(resources?.GetDictionary(PdfName.Get("Shading"))?.Get(shadingName), resources) is { } shading)
                            PaintShading(shading, gs);
                        break;

                    // XObjects and images
                    case "Do":
                        if (hidden > 0 || o.Count < 1 || o[0] is not PdfName name) break;
                        if (resources?.GetDictionary(PdfName.XObject)?.GetStream(name) is { } xobject && !_document.IsHiddenContent(xobject[PdfName.Get("OC")]))
                        {
                            if (xobject.GetName(PdfName.Subtype)?.Value == "Form") DrawForm(xobject, resources, gs, depth);
                            else if (xobject.GetName(PdfName.Subtype)?.Value == "Image") DrawImage(xobject, gs);
                        }
                        break;
                    case "BI":
                        if (hidden == 0 && op.InlineImage is { } inline) DrawImage(GraphicsWalker.ExpandInline(inline), gs, drawnOnce: true);
                        break;

                    // text
                    case "BT":
                        tm = tlm = Matrix.Identity;
                        textClip = null;
                        break;
                    case "ET":
                        if (textClip != null) Replace(ref clipBytes, ApplyClip(textClip, gs, evenOdd: false));
                        textClip = null;
                        break;
                    case "Tf":
                        if (o.Count >= 2 && o[0] is PdfName fontName)
                        {
                            gs.Font = resources?.GetDictionary(PdfName.Font)?.GetDictionary(fontName);
                            gs.FontSize = N(o, 1);
                        }
                        break;
                    case "Tc": gs.CharSpacing = N(o, 0); break;
                    case "Tw": gs.WordSpacing = N(o, 0); break;
                    case "Tz": gs.HorizontalScale = N(o, 0) / 100; break;
                    case "TL": gs.Leading = N(o, 0); break;
                    case "Ts": gs.Rise = N(o, 0); break;
                    case "Tr": gs.RenderMode = (int)N(o, 0); break;
                    case "Td":
                        tm = tlm = Matrix.Translate(N(o, 0), N(o, 1)).Multiply(tlm);
                        break;
                    case "TD":
                        gs.Leading = -N(o, 1);
                        tm = tlm = Matrix.Translate(N(o, 0), N(o, 1)).Multiply(tlm);
                        break;
                    case "Tm":
                        if (o.Count >= 6) tm = tlm = M(o);
                        break;
                    case "T*":
                        tm = tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                        break;
                    case "Tj":
                        if (o.Count >= 1 && o[0] is PdfString text) ShowText(text.Bytes, gs, resources, ref tm, ref textClip, hidden > 0, depth);
                        break;
                    case "'":
                        tm = tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                        if (o.Count >= 1 && o[^1] is PdfString text1) ShowText(text1.Bytes, gs, resources, ref tm, ref textClip, hidden > 0, depth);
                        break;
                    case "\"":
                        if (o.Count >= 3)
                        {
                            gs.WordSpacing = N(o, 0);
                            gs.CharSpacing = N(o, 1);
                        }
                        tm = tlm = Matrix.Translate(0, -gs.Leading).Multiply(tlm);
                        if (o.Count >= 1 && o[^1] is PdfString text2) ShowText(text2.Bytes, gs, resources, ref tm, ref textClip, hidden > 0, depth);
                        break;
                    case "TJ":
                        if (o.Count >= 1 && o[0] is PdfArray parts)
                            foreach (var part in parts)
                            {
                                if (part is PdfString piece) ShowText(piece.Bytes, gs, resources, ref tm, ref textClip, hidden > 0, depth);
                                else if (part is PdfNumber adjust)
                                    tm = Matrix.Translate(-adjust.Value / 1000 * gs.FontSize * gs.HorizontalScale, 0).Multiply(tm);
                            }
                        break;

                    // optional content
                    case "BMC":
                        marked.Push(false);
                        break;
                    case "BDC":
                        bool hides = o.Count >= 2 && o[0] is PdfName { Value: "OC" } && o[1] is PdfName property
                            && _document.IsHiddenContent(resources?.GetDictionary(PdfName.Get("Properties"))?[property]);
                        marked.Push(hides);
                        if (hides) hidden++;
                        break;
                    case "EMC":
                        if (marked.Count > 0 && marked.Pop()) hidden--;
                        break;
                }
            }
            catch (Exception ex) when (PdfException.IsUnexpectedInputError(ex))
            {
                if (++_failedOperations == 1)
                    DiagnosticContext.Warning(PdfDiagnosticCode.ContentDamaged, $"The operator {op.Operator} cannot be drawn ({ex.GetType().Name}: {ex.Message}); it is skipped.");
                if (_failedOperations > MaxFailedOperations) throw new PdfException("Rendering stopped: too many operations of the content cannot be drawn.", ex);
            }
        }
    }

    private static Matrix M(IReadOnlyList<PdfObject> o) => new(N(o, 0), N(o, 1), N(o, 2), N(o, 3), N(o, 4), N(o, 5));

    private static double N(IReadOnlyList<PdfObject> operands, int index) =>
        index < operands.Count && operands[index] is PdfNumber n ? n.Value : 0;

    private static double[] Numbers(IReadOnlyList<PdfObject> operands) =>
        operands.OfType<PdfNumber>().Select(n => n.Value).ToArray();

    /// <summary>The pattern named by the last operand of scn/SCN.</summary>
    private static PdfDictionary? PatternOf(IReadOnlyList<PdfObject> operands, PdfDictionary? resources) =>
        operands.Count > 0 && operands[^1] is PdfName name ? resources?.GetDictionary(PdfName.Get("Pattern"))?.GetDictionary(name) : null;

    private void ApplyExtGState(PdfDictionary ext, GraphicsState gs)
    {
        foreach (var (key, raw) in ext)
        {
            var value = raw.Resolve();
            switch (key.Value)
            {
                case "LW" when value is PdfNumber n: gs.LineWidth = n.Value; break;
                case "LC" when value is PdfNumber n: gs.LineCap = n.IntValue; break;
                case "LJ" when value is PdfNumber n: gs.LineJoin = n.IntValue; break;
                case "ML" when value is PdfNumber n: gs.MiterLimit = n.Value; break;
                case "CA" when value is PdfNumber n: gs.StrokeAlpha = Math.Clamp(n.Value, 0, 1); break;
                case "ca" when value is PdfNumber n: gs.FillAlpha = Math.Clamp(n.Value, 0, 1); break;
                case "D" when value is PdfArray { Count: >= 2 } d && d[0].Resolve() is PdfArray dash:
                    gs.Dash = dash.Select(v => (v.Resolve() as PdfNumber)?.Value ?? 0).ToArray();
                    gs.DashPhase = (d[1].Resolve() as PdfNumber)?.Value ?? 0;
                    break;
                case "BM":
                    // a name or an array of names: the first one known
                    var names = value is PdfArray modes ? modes.Select(m => (m.Resolve() as PdfName)?.Value) : new[] { (value as PdfName)?.Value };
                    gs.BlendMode = Surface.ParseBlendMode(names.FirstOrDefault(n => n != null && Surface.IsKnownBlendMode(n)));
                    break;
                case "SMask":
                    gs.SoftMask = value is PdfDictionary smask ? SoftMask(smask, gs) : null;
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ text

    private FontOutlines? GetFont(PdfDictionary? font)
    {
        if (font == null) return null;
        if (!_fonts.TryGetValue(font, out var renderFont)) _fonts[font] = renderFont = FontOutlines.Load(font, SystemFonts.Find);
        return renderFont;
    }

    /// <summary>
    /// Shows a string: glyph outlines placed with the text rendering matrix (ISO 32000-2, 9.4.4), filled, stroked and/or
    /// added to the clip according to the rendering mode; the text matrix advances by the glyph widths.
    /// </summary>
    private void ShowText(byte[] bytes, GraphicsState gs, PdfDictionary? resources, ref Matrix tm, ref PathGeometry? textClip, bool hidden, int depth)
    {
        var font = GetFont(gs.Font);
        if (font == null) return;
        int mode = gs.RenderMode;
        bool paint = !hidden && mode != 3 && mode != 7;
        bool clip = mode >= 4;
        var outlines = NewPath();
        double scale = gs.FontSize * gs.HorizontalScale;
        // filled text, the usual case: the glyphs go to the rasterizer as polygons, without a path in between
        bool filled = paint && mode == 0 && font.Type3 == null;
        var visible = filled ? Visible(gs) : null;
        if (filled) _rasterizer.Clear();
        foreach (var glyph in font.Decoder.Decode(bytes))
        {
            WorkLimit.Check();
            // text space -> user space for this glyph
            var trm = new Matrix(scale, 0, 0, gs.FontSize, 0, gs.Rise).Multiply(tm);
            if (font.Type3 != null)
            {
                if (paint) DrawType3Glyph(font, glyph, trm, gs, resources, depth);
            }
            else if (filled)
            {
                if (visible is { } region && font.GetGlyph(glyph) is { IsEmpty: false } shape)
                    AddGlyph(font, glyph.Cid >= 0 ? glyph.Cid : glyph.Code, shape, font.FontMatrix.Multiply(trm).Multiply(gs.Ctm), region);
            }
            else if ((paint || clip) && font.GetGlyph(glyph) is { IsEmpty: false } outline)
                AppendTransformed(outlines, outline, font.FontMatrix.Multiply(trm));
            double width = font.Advance?.Invoke(glyph) ?? glyph.Width;
            double advance = (width * gs.FontSize + gs.CharSpacing + (glyph.IsSingleByteSpace ? gs.WordSpacing : 0)) * gs.HorizontalScale;
            tm = Matrix.Translate(advance, 0).Multiply(tm);
        }
        if (filled)
        {
            PaintCoverage(evenOdd: false, gs, stroke: false);
            return;
        }
        if (outlines.IsEmpty) return;
        if (paint)
        {
            if (mode is 0 or 2 or 4 or 6) Fill(outlines, gs, evenOdd: false);
            if (mode is 1 or 2 or 5 or 6) Stroke(outlines, gs);
        }
        if (clip)
        {
            textClip ??= NewPath();
            AppendTransformed(textClip, outlines, Matrix.Identity);
        }
    }

    // ------------------------------------------------------------------ glyph polygons

    /// <summary>
    /// A glyph as polygons in device pixels, apart from where it stands (its origin is 0, 0): a glyph in one size is
    /// flattened once and only moved for every further time it is shown.
    /// </summary>
    private sealed class GlyphPolygons(double[][] contours, double minX, double minY, double maxX, double maxY)
    {
        /// <summary>Stands for a glyph that is flattened each time it is shown (see <see cref="MaxCachedGlyphExtent"/>).</summary>
        public static readonly GlyphPolygons NotKept = new(Array.Empty<double[]>(), 0, 0, 0, 0);

        public readonly double[][] Contours = contours; // x, y, x, y, ... of each closed contour
        public readonly double MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY;
    }

    private readonly record struct GlyphKey(FontOutlines Font, int Glyph, double A, double B, double C, double D);

    private readonly Dictionary<GlyphKey, GlyphPolygons> _glyphPolygons = new();
    private long _glyphPolygonPoints;

    /// <summary>
    /// Glyphs larger than this many device pixels are not kept: they are rare, and their curves are flattened with the
    /// visible region in view (a letter larger than the page, or the far-flung outline of a damaged font).
    /// </summary>
    private const double MaxCachedGlyphExtent = 512;

    /// <summary>The points kept at most; beyond that the glyphs kept so far are dropped.</summary>
    private const long MaxCachedGlyphPoints = 2_000_000;

    /// <summary>Adds a glyph to the rasterizer: its outline (glyph space) with the matrix from glyph space to the device.</summary>
    private void AddGlyph(FontOutlines font, int glyph, PathGeometry outline, Matrix matrix, (double MinX, double MinY, double MaxX, double MaxY) visible)
    {
        if (!double.IsFinite(matrix.A + matrix.B + matrix.C + matrix.D + matrix.E + matrix.F)) return;
        var key = new GlyphKey(font, glyph, matrix.A, matrix.B, matrix.C, matrix.D);
        if (!_glyphPolygons.TryGetValue(key, out var polygons))
        {
            polygons = Flattened(outline, new Matrix(matrix.A, matrix.B, matrix.C, matrix.D, 0, 0));
            if (_glyphPolygonPoints > MaxCachedGlyphPoints)
            {
                _glyphPolygons.Clear();
                _glyphPolygonPoints = 0;
            }
            _glyphPolygons[key] = polygons;
            foreach (var contour in polygons.Contours) _glyphPolygonPoints += contour.Length / 2;
        }
        if (ReferenceEquals(polygons, GlyphPolygons.NotKept))
        {
            foreach (var (points, _) in outline.Flatten(matrix, Tolerance, visible))
                if (points.Count >= 2) _rasterizer.AddPolygon(points);
            return;
        }
        // closed contours beside the visible region change nothing within it
        double dx = matrix.E, dy = matrix.F;
        if (polygons.MaxX + dx < visible.MinX || polygons.MinX + dx > visible.MaxX || polygons.MaxY + dy < visible.MinY || polygons.MinY + dy > visible.MaxY) return;
        foreach (var contour in polygons.Contours) _rasterizer.AddPolygon(contour, dx, dy);
    }

    /// <summary>The polygons of an outline with a matrix that does not move it, or <see cref="GlyphPolygons.NotKept"/>.</summary>
    private static GlyphPolygons Flattened(PathGeometry outline, Matrix matrix)
    {
        // the bounds of all points of the outline: its curves lie within them
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Include(double x, double y)
        {
            var p = matrix.Transform(x, y);
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        }
        foreach (var seg in outline.Segments)
        {
            Include(seg.X1, seg.Y1);
            if (seg.Kind != PathGeometry.Kind.Curve) continue;
            Include(seg.X2, seg.Y2);
            Include(seg.X3, seg.Y3);
        }
        if (!(maxX - minX <= MaxCachedGlyphExtent && maxY - minY <= MaxCachedGlyphExtent)) return GlyphPolygons.NotKept;
        var contours = new List<double[]>();
        foreach (var (points, _) in outline.Flatten(matrix, Tolerance))
        {
            if (points.Count < 2) continue;
            var xy = new double[2 * points.Count];
            for (int i = 0; i < points.Count; i++) (xy[2 * i], xy[2 * i + 1]) = points[i];
            contours.Add(xy);
        }
        return new GlyphPolygons(contours.ToArray(), minX, minY, maxX, maxY);
    }

    private static void AppendTransformed(PathGeometry target, PathGeometry source, Matrix m)
    {
        foreach (var seg in source.Segments)
        {
            switch (seg.Kind)
            {
                case PathGeometry.Kind.Move:
                {
                    var p = m.Transform(seg.X1, seg.Y1);
                    target.MoveTo(p.X, p.Y);
                    break;
                }
                case PathGeometry.Kind.Line:
                {
                    var p = m.Transform(seg.X1, seg.Y1);
                    target.LineTo(p.X, p.Y);
                    break;
                }
                case PathGeometry.Kind.Curve:
                {
                    var p1 = m.Transform(seg.X1, seg.Y1);
                    var p2 = m.Transform(seg.X2, seg.Y2);
                    var p3 = m.Transform(seg.X3, seg.Y3);
                    target.CurveTo(p1.X, p1.Y, p2.X, p2.Y, p3.X, p3.Y);
                    break;
                }
                case PathGeometry.Kind.Close:
                    target.Close();
                    break;
            }
        }
    }

    /// <summary>A glyph of a Type 3 font: its glyph procedure drawn with the font matrix and the text rendering matrix.</summary>
    private void DrawType3Glyph(FontOutlines font, Text.DecodedGlyph glyph, Matrix trm, GraphicsState gs, PdfDictionary? resources, int depth)
    {
        var type3 = font.Type3!;
        string? name = glyph.Code is >= 0 and < 256 ? font.CodeNames[glyph.Code] : null;
        if (name == null || type3.GetDictionary(PdfName.Get("CharProcs"))?.GetStream(PdfName.Get(name)) is not { } procedure) return;
        if (!_activeForms.Add(procedure)) return;
        try
        {
            var inner = gs.Clone();
            inner.Ctm = font.FontMatrix.Multiply(trm).Multiply(gs.Ctm);
            inner.BaseCtm = inner.Ctm;
            Render(procedure.GetBytes(), type3.GetDictionary(PdfName.Resources) ?? resources, inner, depth + 1);
        }
        finally
        {
            _activeForms.Remove(procedure);
        }
    }

    // ------------------------------------------------------------------ painting

    private void Fill(PathGeometry path, GraphicsState gs, bool evenOdd)
    {
        if (Visible(gs) is not { } visible) return;
        _rasterizer.Clear();
        foreach (var (points, _) in path.Flatten(gs.Ctm, Tolerance, visible))
            if (points.Count >= 2) _rasterizer.AddPolygon(points);
        WarnIfTruncated(path.Truncated);
        PaintCoverage(evenOdd, gs, stroke: false);
    }

    /// <summary>The device rectangle the clip leaves (the surface without a clip), or null if it leaves nothing.</summary>
    private (double MinX, double MinY, double MaxX, double MaxY)? Visible(GraphicsState gs)
    {
        var (x0, y0, x1, y1) = gs.Clip?.Bounds ?? (0, 0, _surface.Width - 1, _surface.Height - 1);
        return x1 < x0 || y1 < y0 ? null : (x0, y0, x1 + 1.0, y1 + 1.0);
    }

    private void Stroke(PathGeometry path, GraphicsState gs)
    {
        var ctm = gs.Ctm;
        double scale = Math.Sqrt(Math.Abs(ctm.A * ctm.D - ctm.B * ctm.C));
        if (scale <= 0 || !double.IsFinite(scale) || Visible(gs) is not { } visible) return;
        // lines are at least one device pixel wide (also width 0, the thinnest line the device can render)
        double width = Math.Max(gs.LineWidth, _minLineWidth / scale);
        var style = new StrokeStyle(width, gs.LineCap, gs.LineJoin, gs.MiterLimit, gs.Dash, gs.DashPhase);
        var polygons = Stroker.Stroke(path.Flatten(Matrix.Identity, Tolerance / scale, StrokeRegion(visible, gs, width)), style, Tolerance / scale,
            MaxPathPoints, out bool truncated);
        WarnIfTruncated(truncated || path.Truncated);
        _rasterizer.Clear();
        foreach (var polygon in polygons) _rasterizer.AddPolygon(polygon.Select(pt => ctm.Transform(pt.X, pt.Y)).ToList());
        PaintCoverage(evenOdd: false, gs, stroke: true);
    }

    /// <summary>
    /// The region of user space a stroked line can be seen in: the visible device rectangle in user space, widened by
    /// what a line reaches beside its path (half its width, more at miter joins). Null for a dashed line, whose dashes
    /// depend on the length of the whole path, and where the matrix cannot be inverted.
    /// </summary>
    private static (double MinX, double MinY, double MaxX, double MaxY)? StrokeRegion((double MinX, double MinY, double MaxX, double MaxY) visible, GraphicsState gs, double width)
    {
        if (gs.Dash.Length > 0 || MatrixMath.Invert(gs.Ctm) is not { } inverse) return null;
        var a = inverse.Transform(visible.MinX, visible.MinY);
        var b = inverse.Transform(visible.MaxX, visible.MinY);
        var c = inverse.Transform(visible.MinX, visible.MaxY);
        var d = inverse.Transform(visible.MaxX, visible.MaxY);
        double reach = width * Math.Max(2, gs.MiterLimit);
        if (!double.IsFinite(reach)) return null;
        return (Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) - reach, Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) - reach,
            Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) + reach, Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) + reach);
    }

    /// <summary>Paints the rasterizer's polygons with the fill or stroke color (or pattern) of the graphics state.</summary>
    private void PaintCoverage(bool evenOdd, GraphicsState gs, bool stroke)
    {
        WarnIfTruncated(_rasterizer.Truncated);
        double alpha = stroke ? gs.StrokeAlpha : gs.FillAlpha;
        if (alpha <= 0 || _rasterizer.IsEmpty) return;
        if ((stroke ? gs.StrokeSpace : gs.FillSpace).IsNone) return; // the colorant None leaves no marks
        Layer? layer = null;
        if ((stroke ? gs.StrokeSpace : gs.FillSpace).IsPattern)
        {
            layer = PatternLayer(gs, stroke, Intersect(DeviceRegion(_rasterizer.Bounds), gs.ClipBounds));
            if (layer == null) return;
        }
        try
        {
            PaintRows(evenOdd, gs, stroke ? gs.Stroke : gs.Fill, alpha, layer);
        }
        finally
        {
            Release(layer);
        }
    }

    private void PaintRows(bool evenOdd, GraphicsState gs, Rgb color, double alpha, Layer? layer)
    {
        var surface = _surface;
        var clip = gs.Clip;
        var clipMask = clip?.Mask;
        var softMask = gs.SoftMask;
        var mode = gs.BlendMode;
        // only the pixels the clip leaves are rasterized
        var (left, top, right, bottom) = clip?.Bounds ?? (0, 0, surface.Width - 1, surface.Height - 1);
        _rasterizer.Rasterize(left, top, right, bottom, evenOdd, (y, x0, x1, coverage) =>
        {
            long row = (long)y * surface.Width;
            int clipRow = clipMask != null ? clip!.RowStart(y) : 0;
            for (int x = x0; x <= x1; x++)
            {
                double shape = coverage[x];
                if (shape <= 0) continue;
                long i = row + x;
                if (clipMask != null) shape *= clipMask[clipRow + x] / 255.0;
                double opacity = softMask != null ? alpha * softMask[i] / 255.0 : alpha;
                if (shape <= 0 || opacity <= 0 && !surface.Knockout) continue;
                if (layer == null)
                {
                    surface.Paint(i, color.R, color.G, color.B, shape, opacity, mode);
                    continue;
                }
                long li = layer.IndexOf(x, y);
                if (li < 0 || layer.Rgba[li + 3] == 0) continue;
                surface.Paint(i, layer.Rgba[li], layer.Rgba[li + 1], layer.Rgba[li + 2], shape, opacity * layer.Rgba[li + 3] / 255.0, mode);
            }
        });
    }

    /// <summary>A device rectangle (inclusive pixel bounds clipped to the surface) around a floating-point box.</summary>
    private (int X0, int Y0, int X1, int Y1) DeviceRegion((double MinX, double MinY, double MaxX, double MaxY) box) =>
        (Math.Max(0, Rasterizer.ToPixel(Math.Floor(box.MinX))), Math.Max(0, Rasterizer.ToPixel(Math.Floor(box.MinY))),
            Math.Min(_surface.Width - 1, Rasterizer.ToPixel(Math.Ceiling(box.MaxX))), Math.Min(_surface.Height - 1, Rasterizer.ToPixel(Math.Ceiling(box.MaxY))));

    /// <summary>
    /// Intersects the clip of the graphics state with the path. Returns the memory the new clip holds (reserved), or -1
    /// if the clip stayed as it was.
    /// </summary>
    private long ApplyClip(PathGeometry path, GraphicsState gs, bool evenOdd)
    {
        var previous = gs.Clip;
        if (Visible(gs) is not { } visible) return -1; // nothing is left to be clipped
        _rasterizer.Clear();
        foreach (var (points, _) in path.Flatten(gs.Ctm, Tolerance, visible))
            if (points.Count >= 2) _rasterizer.AddPolygon(points);
        WarnIfTruncated(path.Truncated || _rasterizer.Truncated);
        // the pixels the path reaches into: one that begins where the path ends is not among them (so that a rectangle
        // on whole pixels covers its region fully)
        var (minX, minY, maxX, maxY) = _rasterizer.Bounds;
        var (x0, y0, x1, y1) = _rasterizer.IsEmpty ? (0, 0, -1, -1) : Intersect(DeviceRegion((minX, minY, maxX - 1, maxY - 1)), previous?.Bounds);
        if (x1 < x0 || y1 < y0)
        {
            gs.Clip = ClipRegion.Nothing;
            return 0;
        }
        int stride = x1 - x0 + 1;
        long size = (long)stride * (y1 - y0 + 1);
        var previousMask = previous?.Mask;
        byte[]? mask = null;
        bool reduced = false; // no memory for the mask: the clip is its bounding rectangle
        int whole = y0;       // the rows above it lie within the path entirely (as long as there is no mask)
        // the mask is made when the first pixel turns up that the path does not cover fully (or with a clip before
        // that has one): a rectangle on whole pixels needs none
        bool MakeMask()
        {
            if (reduced) return false;
            if (!Reserve(size, "a clipping path was reduced to its bounding rectangle"))
            {
                reduced = true;
                return false;
            }
            mask = new byte[size];
            mask.AsSpan(0, (whole - y0) * stride).Fill(255);
            return true;
        }
        if (previousMask != null) MakeMask();
        _rasterizer.Rasterize(x0, y0, x1, y1, evenOdd, (y, first, last, coverage) =>
        {
            if (reduced) return;
            // the coverage values as bit patterns: runs of full coverage (1.0f) are found many at a time
            var bits = System.Runtime.InteropServices.MemoryMarshal.Cast<float, int>(coverage.AsSpan(first, last - first + 1));
            if (mask == null)
            {
                if (y == whole && first == x0 && last == x1 && bits.IndexOfAnyExcept(FullCoverageBits) < 0)
                {
                    whole++;
                    return;
                }
                if (!MakeMask()) return;
            }
            var target = mask!;
            int row = (y - y0) * stride - x0;
            int source = previousMask != null ? previous!.RowStart(y) : 0;
            int x = first;
            while (x <= last)
            {
                int run = bits[(x - first)..].IndexOfAnyExcept(FullCoverageBits);
                if (run < 0) run = last - x + 1;
                if (run > 0)
                {
                    // fully covered pixels keep what the clip before left of them
                    if (previousMask != null) Array.Copy(previousMask, source + x, target, row + x, run);
                    else target.AsSpan(row + x, run).Fill(255);
                    x += run;
                    continue;
                }
                double value = coverage[x] * 255;
                if (previousMask != null) value = value * previousMask[source + x] / 255;
                target[row + x] = (byte)Math.Round(value);
                x++;
            }
        });
        // a clip that takes nothing away within its rectangle needs no mask; rows the path did not reach lie outside
        if (mask == null && !reduced && whole <= y1) MakeMask();
        if (mask == null)
        {
            gs.Clip = new ClipRegion(x0, y0, x1, y1, null);
            return 0;
        }
        gs.Clip = new ClipRegion(x0, y0, x1, y1, mask);
        return size;
    }

    private const int FullCoverageBits = 0x3F800000; // 1.0f

    private static (int X0, int Y0, int X1, int Y1) Intersect((int X0, int Y0, int X1, int Y1) a, (int X0, int Y0, int X1, int Y1)? b) =>
        b is { } c ? (Math.Max(a.X0, c.X0), Math.Max(a.Y0, c.Y0), Math.Min(a.X1, c.X1), Math.Min(a.Y1, c.Y1)) : a;

    // ------------------------------------------------------------------ patterns and shadings

    /// <summary>
    /// The colors of the current pattern over a device region, or null if the pattern cannot be painted. The memory of
    /// the layer is reserved; the caller releases it (<see cref="Release(Layer?)"/>) when it has painted it.
    /// </summary>
    private Layer? PatternLayer(GraphicsState gs, bool stroke, (int X0, int Y0, int X1, int Y1) region)
    {
        var pattern = stroke ? gs.StrokePattern : gs.FillPattern;
        if (pattern == null || region.X1 < region.X0 || region.Y1 < region.Y0) return null;
        long size = (long)(region.X1 - region.X0 + 1) * (region.Y1 - region.Y0 + 1) * 4;
        if (!Reserve(size, "a pattern was not painted")) return null;
        Layer? painted = null;
        try
        {
            return painted = PaintPattern(pattern, gs, stroke, region);
        }
        finally
        {
            if (painted == null) _budget.Release(size);
        }
    }

    private void Release(Layer? layer)
    {
        if (layer != null) _budget.Release(layer.Rgba.LongLength);
    }

    private Layer? PaintPattern(PdfDictionary pattern, GraphicsState gs, bool stroke, (int X0, int Y0, int X1, int Y1) region)
    {
        var layer = new Layer(region.X0, region.Y0, region.X1 - region.X0 + 1, region.Y1 - region.Y0 + 1);
        var toDevice = MatrixMath.FromArray(pattern.GetArray(PdfName.Get("Matrix"))).Multiply(gs.BaseCtm);
        switch (pattern.GetInt(PdfName.Get("PatternType")))
        {
            case 1 when pattern is PdfStream tiling:
            {
                var space = stroke ? gs.StrokeSpace : gs.FillSpace;
                Rgb? uncolored = null;
                if (tiling.GetInt(PdfName.Get("PaintType"), 1) == 2)
                {
                    var underlying = space.Underlying ?? ColorSpace.Gray;
                    var values = stroke ? gs.StrokeColor : gs.FillColor;
                    uncolored = underlying.ToRgb(values.Length >= underlying.Components ? values : values.Concat(new double[underlying.Components - values.Length]).ToArray());
                }
                return PaintTiling(tiling, toDevice, uncolored, layer) ? layer : null;
            }
            case 2:
            {
                var shading = GetShading(pattern.Get(PdfName.Get("Shading")), gs.Resources);
                if (shading == null) return null;
                shading.Render(layer, toDevice);
                if (shading.Background is { } background)
                    for (long i = 0; i < layer.Rgba.Length; i += 4)
                        if (layer.Rgba[i + 3] == 0) layer.Set(i, background);
                return layer;
            }
            default:
                DiagnosticContext.Warning(PdfDiagnosticCode.PaintNotSupported,
                    $"A pattern of type {pattern.GetInt(PdfName.Get("PatternType"), 0)} is invalid or unsupported; it is not painted.", pattern);
                return null;
        }
    }

    private Shading? GetShading(PdfObject? value, PdfDictionary? resources)
    {
        if (value?.Resolve() is not PdfDictionary dict) return null;
        if (!_shadings.TryGetValue(dict, out var shading))
        {
            shading = Shading.Load(dict, resources);
            if (shading == null)
                DiagnosticContext.Warning(PdfDiagnosticCode.PaintNotSupported,
                    $"A shading of type {dict.GetInt(PdfName.Get("ShadingType"), 0)} is invalid or unsupported; it is not painted.", dict);
            if (_shadings.Count < 256) _shadings[dict] = shading;
        }
        return shading;
    }

    /// <summary>The sh operator: the shading painted over the clip region (and its bounding box) in user space.</summary>
    private void PaintShading(Shading shading, GraphicsState gs)
    {
        if (gs.FillAlpha <= 0) return;
        _rasterizer.Clear();
        if (shading.BBox is { } bbox)
        {
            var box = new PathGeometry();
            box.Rectangle(bbox.Left, bbox.Bottom, bbox.Width, bbox.Height);
            foreach (var (points, _) in box.Flatten(gs.Ctm, Tolerance)) _rasterizer.AddPolygon(points);
        }
        else
        {
            // the whole clip region (its bounding rectangle; the mask does the rest)
            var (x0, y0, x1, y1) = gs.ClipBounds ?? (0, 0, _surface.Width - 1, _surface.Height - 1);
            if (x1 < x0 || y1 < y0) return;
            _rasterizer.AddPolygon(new[] { ((double)x0, (double)y0), (x1 + 1.0, (double)y0), (x1 + 1.0, y1 + 1.0), ((double)x0, y1 + 1.0) });
        }
        var region = Intersect(DeviceRegion(_rasterizer.Bounds), gs.ClipBounds);
        if (region.X1 < region.X0 || region.Y1 < region.Y0) return;
        long size = (long)(region.X1 - region.X0 + 1) * (region.Y1 - region.Y0 + 1) * 4;
        if (!Reserve(size, "a shading was not painted")) return;
        try
        {
            var layer = new Layer(region.X0, region.Y0, region.X1 - region.X0 + 1, region.Y1 - region.Y0 + 1);
            shading.Render(layer, gs.Ctm);
            PaintRows(evenOdd: false, gs, Rgb.Black, gs.FillAlpha, layer);
        }
        finally
        {
            _budget.Release(size);
        }
    }

    /// <summary>
    /// One cell of a tiling pattern, rendered with <see cref="Supersampling"/> times the device resolution and sampled
    /// with wrap-around: each device pixel averages a grid of samples, which gives the coverage of thin lines.
    /// </summary>
    private sealed class Tile(Surface cell, double xStep, double yStep)
    {
        public const int Supersampling = 4;

        public long Bytes => cell.Pixels.LongLength;

        public void Sample(Layer layer, Matrix toDevice)
        {
            if (MatrixMath.Invert(toDevice) is not { } inverse) return;
            const int n = Supersampling;
            double sx = cell.Width / xStep, sy = cell.Height / yStep;
            for (int y = layer.Y0; y < layer.Y0 + layer.Height; y++)
                for (int x = layer.X0; x < layer.X0 + layer.Width; x++)
                {
                    if (x == layer.X0) WorkLimit.Check(1 + layer.Width / 4); // once per row
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int j = 0; j < n; j++)
                        for (int i = 0; i < n; i++)
                        {
                            var (px, py) = inverse.Transform(x + (i + 0.5) / n, y + (j + 0.5) / n);
                            double u = px % xStep, v = py % yStep;
                            if (u < 0) u += xStep;
                            if (v < 0) v += yStep;
                            int cx = Math.Min(cell.Width - 1, (int)(u * sx)), cy = Math.Min(cell.Height - 1, (int)(v * sy));
                            long s = ((long)cy * cell.Width + cx) * 4;
                            double pa = cell.Pixels[s + 3];
                            if (pa == 0) continue;
                            r += cell.Pixels[s] * pa;
                            g += cell.Pixels[s + 1] * pa;
                            b += cell.Pixels[s + 2] * pa;
                            a += pa;
                        }
                    if (a <= 0) continue;
                    long target = layer.IndexOf(x, y);
                    layer.Rgba[target] = (byte)Math.Round(r / a);
                    layer.Rgba[target + 1] = (byte)Math.Round(g / a);
                    layer.Rgba[target + 2] = (byte)Math.Round(b / a);
                    layer.Rgba[target + 3] = (byte)Math.Round(a / (n * n));
                }
        }
    }

    /// <summary>
    /// Fills the layer with a tiling pattern: few tiles (large steps) are drawn directly at device resolution, many
    /// small ones through a cached cell.
    /// </summary>
    private bool PaintTiling(PdfStream pattern, Matrix toDevice, Rgb? uncolored, Layer layer)
    {
        double xStep = Math.Abs(pattern.GetDouble(PdfName.Get("XStep"))), yStep = Math.Abs(pattern.GetDouble(PdfName.Get("YStep")));
        if (!(xStep > 0) || !(yStep > 0) || pattern.GetRectangle(PdfName.BBox) is not { } bbox) return false;
        if (MatrixMath.Invert(toDevice) is not { } inverse) return false;

        // the tiles whose bounding box can reach the layer
        var corners = new[]
        {
            inverse.Transform(layer.X0, layer.Y0), inverse.Transform(layer.X0 + layer.Width, layer.Y0),
            inverse.Transform(layer.X0, layer.Y0 + layer.Height), inverse.Transform(layer.X0 + layer.Width, layer.Y0 + layer.Height),
        };
        double minU = corners.Min(c => c.X), maxU = corners.Max(c => c.X), minV = corners.Min(c => c.Y), maxV = corners.Max(c => c.Y);
        double i0 = Math.Floor((minU - bbox.Right) / xStep), i1 = Math.Ceiling((maxU - bbox.Left) / xStep);
        double j0 = Math.Floor((minV - bbox.Top) / yStep), j1 = Math.Ceiling((maxV - bbox.Bottom) / yStep);
        if ((i1 - i0 + 1) * (j1 - j0 + 1) <= 16)
        {
            if (!Reserve(layer.Rgba.LongLength, "a pattern was not painted")) return false;
            try
            {
                var surface = new Surface(layer.Width, layer.Height, null);
                var offset = Matrix.Translate(-layer.X0, -layer.Y0);
                for (double j = j0; j <= j1; j++)
                    for (double i = i0; i <= i1; i++)
                        RenderTile(pattern, bbox, Matrix.Translate(i * xStep, j * yStep).Multiply(toDevice).Multiply(offset), surface);
                if (uncolored is { } c) Recolor(surface, c);
                Array.Copy(surface.Pixels, layer.Rgba, layer.Rgba.Length);
                return true;
            }
            finally
            {
                _budget.Release(layer.Rgba.LongLength);
            }
        }
        var tile = TileCell(pattern, bbox, xStep, yStep, toDevice, uncolored);
        if (tile == null) return false;
        tile.Sample(layer, toDevice);
        return true;
    }

    private static void Recolor(Surface surface, Rgb color)
    {
        var px = surface.Pixels;
        for (long p = 0; p < px.Length; p += 4) (px[p], px[p + 1], px[p + 2]) = (color.R, color.G, color.B);
    }

    /// <summary>Draws the pattern's content once on a surface, clipped to its bounding box.</summary>
    private void RenderTile(PdfStream pattern, PdfRectangle bbox, Matrix ctm, Surface target, double minLineWidth = 1)
    {
        if (_patternDepth >= MaxPatternDepth)
        {
            DiagnosticContext.Warning(PdfDiagnosticCode.NestingTooDeep,
                $"Tiling patterns are drawn in pattern cells more than {MaxPatternDepth} levels deep; the inner ones are not painted.", pattern);
            return;
        }
        if (_patternDepth >= 2 && _nestedPatternOperators > MaxNestedPatternOperators) return;
        if (!_activeForms.Add(pattern)) return; // a pattern that uses itself
        var parent = _surface;
        var parentRasterizer = _rasterizer;
        double parentMinLineWidth = _minLineWidth;
        _surface = target;
        _rasterizer = new Rasterizer { MaxEdges = MaxPathPoints };
        _minLineWidth = minLineWidth;
        _patternDepth++;
        long clip = 0;
        try
        {
            var resources = pattern.GetDictionary(PdfName.Resources);
            var gs = new GraphicsState { Ctm = ctm, BaseCtm = ctm, Resources = resources };
            var box = new PathGeometry();
            box.Rectangle(bbox.Left, bbox.Bottom, bbox.Width, bbox.Height);
            clip = Math.Max(0, ApplyClip(box, gs, evenOdd: false));
            Render(pattern.GetBytes(), resources, gs, _depth + 1);
        }
        finally
        {
            _budget.Release(clip);
            _patternDepth--;
            _surface = parent;
            _rasterizer = parentRasterizer;
            _minLineWidth = parentMinLineWidth;
            _activeForms.Remove(pattern);
        }
    }

    private Tile? TileCell(PdfStream pattern, PdfRectangle bbox, double xStep, double yStep, Matrix toDevice, Rgb? uncolored)
    {
        // cell resolution: the device length of the pattern space axes, supersampled
        double sx = Math.Sqrt(toDevice.A * toDevice.A + toDevice.B * toDevice.B), sy = Math.Sqrt(toDevice.C * toDevice.C + toDevice.D * toDevice.D);
        int width = (int)Math.Clamp(Math.Ceiling(xStep * sx * Tile.Supersampling), 1, 4096);
        int height = (int)Math.Clamp(Math.Ceiling(yStep * sy * Tile.Supersampling), 1, 4096);
        if ((long)width * height > 4_000_000) (width, height) = ((int)Math.Max(1, width * Math.Sqrt(4e6 / ((long)width * height))), (int)Math.Max(1, height * Math.Sqrt(4e6 / ((long)width * height))));
        // cell pixels per device pixel (for the minimum line width)
        double lineWidth = Math.Max(1, Math.Min(width / (xStep * sx), height / (yStep * sy))) * _minLineWidth;
        // the cell depends on its size, not on where the pattern lies on the device: a pattern drawn in the cells of
        // another one is drawn once for all of them
        var key = (pattern, width, height, lineWidth, uncolored);
        foreach (var (k, cached) in _tiles)
            if (k.Equals(key)) return cached;
        long size = (long)width * height * 4;
        if (!Reserve(size, "a pattern was not painted")) return null;
        Tile tile;
        try
        {
            var cell = new Surface(width, height, null);
            var cellMatrix = Matrix.Scale(width / xStep, height / yStep);
            // the cell and its neighbors, so that content reaching over the cell boundary is included
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    RenderTile(pattern, bbox, Matrix.Translate(i * xStep, j * yStep).Multiply(cellMatrix), cell, lineWidth);
            if (uncolored is { } color) Recolor(cell, color);
            tile = new Tile(cell, xStep, yStep);
        }
        catch
        {
            _budget.Release(size);
            throw;
        }
        // the cached cells keep their memory until they are dropped
        if (_tiles.Count >= 16)
        {
            _budget.Release(_tiles[0].Tile.Bytes);
            _tiles.RemoveAt(0);
        }
        _tiles.Add((key, tile));
        return tile;
    }

    // ------------------------------------------------------------------ transparency

    /// <summary>
    /// A soft mask from an ExtGState /SMask dictionary (ISO 32000-2, 11.6.5.2): the group rendered in the current
    /// coordinate system, its alpha or luminosity (over the backdrop color) as mask values, through /TR.
    /// </summary>
    private byte[]? SoftMask(PdfDictionary smask, GraphicsState gs)
    {
        if (smask.GetStream(PdfName.Get("G")) is not { } group) return null;
        foreach (var (k, known) in _softMasks)
            if (ReferenceEquals(k.Mask, smask) && k.Ctm == gs.Ctm && k.Width == _surface.Width) return known;
        bool luminosity = smask.GetName(PdfName.S)?.Value == "Luminosity";
        var backdrop = Rgb.Black;
        if (luminosity && smask.GetArray(PdfName.Get("BC")) is { Count: > 0 } bc)
        {
            var groupSpace = ColorSpace.Resolve(group.GetDictionary(PdfName.Get("Group"))?.Get(PdfName.Get("CS")), group.GetDictionary(PdfName.Resources));
            var values = bc.Select(v => (v.Resolve() as PdfNumber)?.Value ?? 0).ToArray();
            backdrop = groupSpace.ToRgb(values.Length >= groupSpace.Components ? values : values.Concat(new double[groupSpace.Components - values.Length]).ToArray());
        }
        // the group is rendered on a surface of its own, of which the mask keeps one value per pixel
        long pixels = (long)_surface.Width * _surface.Height;
        if (!Reserve(pixels * 5, "a soft mask was left out")) return null;
        bool cached = false;
        try
        {
            return CachedSoftMask(smask, gs, group, luminosity, backdrop, pixels, ref cached);
        }
        finally
        {
            _budget.Release(pixels * 4 + (cached ? 0 : pixels));
        }
    }

    private byte[] CachedSoftMask(PdfDictionary smask, GraphicsState gs, PdfStream group, bool luminosity, Rgb backdrop, long pixels, ref bool cached)
    {
        var target = new Surface(_surface.Width, _surface.Height, luminosity ? (backdrop.R, backdrop.G, backdrop.B) : null);
        var parent = _surface;
        _surface = target;
        try
        {
            DrawForm(group, gs.Resources, new GraphicsState { Ctm = gs.Ctm, BaseCtm = gs.Ctm, Resources = gs.Resources }, _depth + 1);
        }
        finally
        {
            _surface = parent;
        }
        byte[]? transfer = null;
        if (PdfFunction.Load(smask.Get(PdfName.Get("TR"))) is { Inputs: 1, Outputs: >= 1 } tr)
        {
            transfer = new byte[256];
            Span<double> output = stackalloc double[tr.Outputs];
            Span<double> input = stackalloc double[1];
            for (int v = 0; v < 256; v++)
            {
                input[0] = v / 255.0;
                tr.Evaluate(input, output);
                transfer[v] = (byte)Math.Round(Math.Clamp(output[0], 0, 1) * 255);
            }
        }
        var mask = new byte[pixels];
        var px = target.Pixels;
        for (long i = 0; i < mask.LongLength; i++)
        {
            int value = luminosity ? (int)Math.Round(0.3 * px[4 * i] + 0.59 * px[4 * i + 1] + 0.11 * px[4 * i + 2]) : px[4 * i + 3];
            mask[i] = transfer != null ? transfer[value] : (byte)value;
        }
        // the cached masks keep their memory until they are dropped
        if (_softMasks.Count >= 8)
        {
            _budget.Release(_softMasks[0].Mask.LongLength);
            _softMasks.RemoveAt(0);
        }
        _softMasks.Add(((smask, gs.Ctm, _surface.Width), mask));
        cached = true;
        return mask;
    }

    private void DrawForm(PdfStream form, PdfDictionary? parentResources, GraphicsState gs, int depth)
    {
        if (!_activeForms.Add(form))
        {
            DiagnosticContext.Warning(PdfDiagnosticCode.NestingTooDeep, "A form XObject uses itself; the inner use is not drawn.", form);
            return;
        }
        long clip = 0;
        try
        {
            var inner = gs.Clone();
            inner.Ctm = MatrixMath.FromArray(form.GetArray(PdfName.Get("Matrix"))).Multiply(gs.Ctm);
            inner.BaseCtm = inner.Ctm;
            var resources = form.GetDictionary(PdfName.Resources) ?? parentResources;
            inner.Resources = resources;
            var bbox = form.GetRectangle(PdfName.BBox);
            if (bbox is { } box)
            {
                var path = new PathGeometry();
                path.Rectangle(box.Left, box.Bottom, box.Width, box.Height);
                clip = Math.Max(0, ApplyClip(path, inner, evenOdd: false));
            }
            // a transparency group is composited as a whole (isolated) when it has opacity, a blend mode or a soft
            // mask, is a knockout group or is an element of one; other groups are drawn directly (non-isolated)
            var groupDict = form.GetDictionary(PdfName.Get("Group"));
            bool group = groupDict?.GetName(PdfName.S)?.Value == "Transparency";
            bool knockout = group && groupDict!.GetBool(PdfName.Get("K"));
            bool plain = gs.FillAlpha >= 1 && gs.BlendMode == BlendMode.Normal && gs.SoftMask == null;
            // a non-isolated knockout group without effects starts from (and knocks out to) what is below it
            bool fromBackdrop = knockout && plain && !_surface.Knockout && !groupDict!.GetBool(PdfName.Get("I"));
            long pixels = (long)_surface.Width * _surface.Height;
            long size = fromBackdrop ? pixels * 8 : pixels * 4 + (_surface.Knockout ? pixels : 0);
            if (group && (!plain || knockout || _surface.Knockout) && _groupDepth < 8
                && Reserve(size, "a transparency group was drawn directly on the page"))
            {
                try
                {
                    inner.FillAlpha = inner.StrokeAlpha = 1;
                    inner.BlendMode = BlendMode.Normal;
                    inner.SoftMask = null;
                    var target = fromBackdrop
                        ? new Surface(_surface) { Knockout = true, Backdrop = (byte[])_surface.Pixels.Clone() }
                        : new Surface(_surface.Width, _surface.Height, null) { Knockout = knockout, Shape = _surface.Knockout ? new byte[pixels] : null };
                    var parent = _surface;
                    _surface = target;
                    _groupDepth++;
                    try
                    {
                        Render(form.GetBytes(), resources, inner, depth + 1);
                    }
                    finally
                    {
                        _surface = parent;
                        _groupDepth--;
                    }
                    if (fromBackdrop) Array.Copy(target.Pixels, parent.Pixels, parent.Pixels.Length);
                    else CompositeGroup(target, gs);
                    return;
                }
                finally
                {
                    _budget.Release(size);
                }
            }
            Render(form.GetBytes(), resources, inner, depth + 1);
        }
        finally
        {
            _budget.Release(clip);
            _activeForms.Remove(form);
        }
    }

    private void CompositeGroup(Surface group, GraphicsState gs)
    {
        var px = group.Pixels;
        var softMask = gs.SoftMask;
        long count = (long)group.Width * group.Height;
        for (long i = 0; i < count; i++)
        {
            if ((i & 0xFFFF) == 0) WorkLimit.Check(256);
            byte a = px[4 * i + 3];
            // the group's shape and opacity (its alpha divided by its shape) when the shape was recorded
            double shape = group.Shape != null ? group.Shape[i] / 255.0 : a / 255.0;
            if (a == 0 && (group.Shape == null || !_surface.Knockout) || shape <= 0) continue;
            double opacity = group.Shape != null ? Math.Min(1, a / 255.0 / shape) : 1;
            opacity *= softMask != null ? gs.FillAlpha * softMask[i] / 255.0 : gs.FillAlpha;
            _surface.Paint(i, px[4 * i], px[4 * i + 1], px[4 * i + 2], shape, opacity, gs.BlendMode);
        }
    }

    /// <summary>Draws an image XObject: the unit square in user space, sampled per device pixel (nearest neighbor).</summary>
    private readonly Dictionary<PdfStream, (int Width, int Height, byte[] Rgb, byte[]? Alpha)?> _images = new(ReferenceEqualityComparer.Instance);
    private long _imageBytes;

    /// <summary>The decoded images kept at most (bytes); an image of more than a quarter of it is not kept.</summary>
    private const long MaxCachedImageBytes = 64L * 1024 * 1024;

    /// <summary>
    /// The pixels of an image, or null if it cannot be decoded. An image drawn again and again on a page (a logo, a
    /// bullet, the tiles of a background) is decoded once; an inline image is part of the content and drawn once.
    /// </summary>
    /// <remarks>
    /// The memory of an image is reserved: by the cache as long as it keeps the image, otherwise in
    /// <paramref name="held"/>, which the caller releases when it has drawn the image.
    /// </remarks>
    private (int Width, int Height, byte[] Rgb, byte[]? Alpha)? Decoded(PdfStream image, bool drawnOnce, out long held)
    {
        held = 0;
        if (!drawnOnce && _images.TryGetValue(image, out var known)) return known;
        // the decoded pixels (red, green, blue and alpha), estimated from the stated size before they are decoded
        long estimate = Math.Max(0, image.GetInt(PdfName.Get("Width"))) * (long)Math.Max(0, image.GetInt(PdfName.Get("Height"))) * 4;
        if (!Reserve(estimate, "an image was not drawn")) return null;
        (int Width, int Height, byte[] Rgb, byte[]? Alpha)? decoded;
        try
        {
            decoded = ImageDecoder.Decode(image);
        }
        catch (PdfException)
        {
            decoded = null;
        }
        finally
        {
            _budget.Release(estimate);
        }
        long size = decoded is { } d ? d.Rgb.LongLength + (d.Alpha?.LongLength ?? 0) : 0;
        if (!Reserve(size, "an image was not drawn")) return null;
        if (drawnOnce || size > MaxCachedImageBytes / 4)
        {
            held = size;
            return decoded;
        }
        if (_imageBytes + size > MaxCachedImageBytes)
        {
            _budget.Release(_imageBytes);
            _images.Clear();
            _imageBytes = 0;
        }
        _images[image] = decoded;
        _imageBytes += size;
        return decoded;
    }

    private void DrawImage(PdfStream image, GraphicsState gs, bool drawnOnce = false)
    {
        var decoded = Decoded(image, drawnOnce, out long held);
        Layer? layer = null;
        try
        {
            if (decoded is { } img && img.Width > 0 && img.Height > 0) DrawImage(image, img, gs, ref layer);
        }
        finally
        {
            _budget.Release(held);
            Release(layer);
        }
    }

    private void DrawImage(PdfStream image, (int Width, int Height, byte[] Rgb, byte[]? Alpha) img, GraphicsState gs, ref Layer? layer)
    {
        bool stencil = image.GetBool(PdfName.Get("ImageMask"));
        var ctm = gs.Ctm;
        if (MatrixMath.Invert(ctm) is not { } inverse) return;
        var corners = new[] { ctm.Transform(0, 0), ctm.Transform(1, 0), ctm.Transform(0, 1), ctm.Transform(1, 1) };
        var region = Intersect(DeviceRegion((corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y))), gs.ClipBounds);
        if (region.X1 < region.X0 || region.Y1 < region.Y0) return;
        // a stencil mask painted with a pattern takes the pattern's colors
        if (stencil && gs.FillSpace.IsNone) return;
        if (stencil && gs.FillSpace.IsPattern && (layer = PatternLayer(gs, stroke: false, region)) == null) return;
        var fill = gs.Fill;
        var clip = gs.Clip;
        var clipMask = clip?.Mask;
        for (int y = region.Y0; y <= region.Y1; y++)
        {
            WorkLimit.Check(1 + (region.X1 - region.X0) / 32);
            int clipRow = clipMask != null ? clip!.RowStart(y) : 0;
            for (int x = region.X0; x <= region.X1; x++)
            {
                var (u, v) = inverse.Transform(x + 0.5, y + 0.5);
                if (u < 0 || u >= 1 || v < 0 || v >= 1) continue;
                int ix = Math.Min(img.Width - 1, (int)(u * img.Width)), iy = Math.Min(img.Height - 1, (int)((1 - v) * img.Height));
                int p = iy * img.Width + ix;
                // stencil masks and masked images: the mask is shape; the alpha constant and the soft mask are opacity
                long index = (long)y * _surface.Width + x;
                double shape = clipMask != null ? clipMask[clipRow + x] / 255.0 : 1;
                if (stencil && img.Alpha != null) shape *= img.Alpha[p] / 255.0;
                double opacity = gs.FillAlpha * (!stencil && img.Alpha != null ? img.Alpha[p] / 255.0 : 1);
                if (gs.SoftMask != null) opacity *= gs.SoftMask[index] / 255.0;
                if (shape <= 0 || opacity <= 0 && !_surface.Knockout) continue;
                if (layer != null)
                {
                    long li = layer.IndexOf(x, y);
                    if (li >= 0 && layer.Rgba[li + 3] > 0)
                        _surface.Paint(index, layer.Rgba[li], layer.Rgba[li + 1], layer.Rgba[li + 2], shape, opacity * layer.Rgba[li + 3] / 255.0, gs.BlendMode);
                }
                else if (stencil) _surface.Paint(index, fill.R, fill.G, fill.B, shape, opacity, gs.BlendMode);
                else _surface.Paint(index, img.Rgb[p * 3], img.Rgb[p * 3 + 1], img.Rgb[p * 3 + 2], shape, opacity, gs.BlendMode);
            }
        }
    }
}
