using MiPdf.Content;
using MiPdf.Objects;

namespace MiPdf.PdfX;

/// <summary>The kinds of color a content stream uses.</summary>
[Flags]
internal enum ColorKinds
{
    None = 0,
    Gray = 1,
    Rgb = 2,
    Cmyk = 4,
    /// <summary>Device-independent colors: ICC-based, calibrated (CalGray, CalRGB) or Lab.</summary>
    Managed = 8,
}

/// <summary>A content stream with the resources it is drawn with (where default color spaces are looked up).</summary>
internal sealed record ContentStreamInfo(byte[] Content, PdfDictionary? Resources, string Where);

/// <summary>Finds the device color spaces the content of a document uses.</summary>
internal static class DeviceColors
{
    private const int MaxDepth = 16;

    /// <summary>
    /// The content streams of the pages, of the form XObjects and tiling patterns of their resources, and of the
    /// appearance streams of the annotations, however deeply nested (walked with a stack, not by recursion).
    /// </summary>
    public static IEnumerable<ContentStreamInfo> ContentStreams(PdfDocument document)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < document.PageCount; i++)
        {
            var page = document.GetPage(i + 1);
            string where = $"page {i + 1}";
            var pageResources = page.GetInheritable(PdfName.Resources)?.Resolve() as PdfDictionary;
            yield return new ContentStreamInfo(page.GetContentBytes(), pageResources, where);

            var pending = new Stack<(PdfStream Stream, PdfDictionary? Inherited)>();
            void PushResources(PdfDictionary? resources)
            {
                if (resources == null || !visited.Add(resources)) return;
                foreach (var category in new[] { PdfName.XObject, PdfName.Get("Pattern") })
                {
                    if (resources.GetDictionary(category) is not { } entries) continue;
                    foreach (var (_, value) in entries)
                    {
                        if (value.Resolve() is not PdfStream stream) continue;
                        bool form = stream.GetName(PdfName.Subtype)?.Value == "Form";
                        bool tiling = stream.GetInt(PdfName.Get("PatternType")) == 1;
                        if ((form || tiling) && visited.Add(stream)) pending.Push((stream, resources));
                    }
                }
            }
            PushResources(pageResources);
            foreach (var annotation in page.Annotations)
            {
                var appearances = annotation.Dictionary.GetDictionary(PdfName.AP);
                if (appearances == null) continue;
                foreach (var (_, value) in appearances)
                {
                    var resolved = value.Resolve();
                    var streams = resolved is PdfStream single ? new[] { single }
                        : resolved is PdfDictionary states ? states.Select(kv => kv.Value.Resolve()).OfType<PdfStream>().ToArray()
                        : Array.Empty<PdfStream>();
                    foreach (var stream in streams)
                        if (visited.Add(stream)) pending.Push((stream, null));
                }
            }
            while (pending.Count > 0)
            {
                var (stream, inherited) = pending.Pop();
                // a form without resources of its own uses those of the content that draws it (deprecated, but read)
                var resources = stream.GetDictionary(PdfName.Resources) ?? inherited;
                byte[] content;
                try
                {
                    content = stream.GetBytes();
                }
                catch (PdfException)
                {
                    continue; // unreadable content is reported by the checks of the content itself
                }
                yield return new ContentStreamInfo(content, resources, where);
                PushResources(stream.GetDictionary(PdfName.Resources));
            }
        }
    }

    /// <summary>The kinds of color a content stream uses: color operators, color spaces, images, inline images and shadings.</summary>
    public static ColorKinds Of(byte[] content, PdfDictionary? resources)
    {
        var kinds = ColorKinds.None;
        foreach (var op in ContentParser.Parse(content))
        {
            switch (op.Operator)
            {
                case "g" or "G":
                    kinds |= ColorKinds.Gray;
                    break;
                case "rg" or "RG":
                    kinds |= ColorKinds.Rgb;
                    break;
                case "k" or "K":
                    kinds |= ColorKinds.Cmyk;
                    break;
                case "cs" or "CS" when op.Operands.Count > 0:
                    kinds |= OfSpace(op.Operands[0], resources, 0);
                    break;
                case "sh" when op.Operands.Count > 0 && op.Operands[0] is PdfName shading:
                    kinds |= OfSpace(resources?.GetDictionary(PdfName.Get("Shading"))?.Get(shading)?.Resolve() is PdfDictionary s
                        ? s.Get(PdfName.ColorSpace) : null, resources, 0);
                    break;
                case "Do" when op.Operands.Count > 0 && op.Operands[0] is PdfName name:
                    if (resources?.GetDictionary(PdfName.XObject)?.Get(name)?.Resolve() is PdfStream image
                        && image.GetName(PdfName.Subtype) == PdfName.Image && !image.GetBool(PdfName.Get("ImageMask")))
                        kinds |= OfSpace(image.Get(PdfName.ColorSpace), resources, 0);
                    break;
                case "BI" when op.InlineImage is { } inline:
                    if (!(inline.GetBool(PdfName.Get("IM")) || inline.GetBool(PdfName.Get("ImageMask"))))
                        kinds |= OfSpace(inline.Get(PdfName.Get("CS")) ?? inline.Get(PdfName.ColorSpace), resources, 0);
                    break;
            }
        }
        // shading patterns are counted when they are in the resources, whether they are used or not
        if (resources?.GetDictionary(PdfName.Get("Pattern")) is { } patterns)
        {
            foreach (var (_, value) in patterns)
                if (value.Resolve() is PdfDictionary pattern && pattern.GetInt(PdfName.Get("PatternType")) == 2
                    && pattern.Get(PdfName.Get("Shading"))?.Resolve() is PdfDictionary shading)
                    kinds |= OfSpace(shading.Get(PdfName.ColorSpace), resources, 0);
        }
        return kinds;
    }

    /// <summary>The kinds of color of a color space, including the base and alternate spaces of Indexed, Separation and DeviceN.</summary>
    public static ColorKinds OfSpace(PdfObject? space, PdfDictionary? resources, int depth)
    {
        if (depth > MaxDepth) return ColorKinds.None;
        switch (space?.Resolve())
        {
            case PdfName name:
                switch (name.Value)
                {
                    case "DeviceGray" or "G":
                        return ColorKinds.Gray;
                    case "DeviceRGB" or "RGB":
                        return ColorKinds.Rgb;
                    case "DeviceCMYK" or "CMYK":
                        return ColorKinds.Cmyk;
                    case "Pattern":
                        return ColorKinds.None;
                    default:
                        // a color space resource; DefaultGray/RGB/CMYK are not looked up here (they replace device spaces)
                        var named = resources?.GetDictionary(PdfName.ColorSpace)?.Get(name);
                        return named == null ? ColorKinds.None : OfSpace(named, resources, depth + 1);
                }
            case PdfArray { Count: > 0 } array when array[0].Resolve() is PdfName family:
                return family.Value switch
                {
                    "ICCBased" or "CalRGB" or "CalGray" or "Lab" => ColorKinds.Managed,
                    "Indexed" or "I" when array.Count > 1 => OfSpace(array[1], resources, depth + 1),
                    "Separation" or "DeviceN" when array.Count > 2 => OfSpace(array[2], resources, depth + 1),
                    "Pattern" when array.Count > 1 => OfSpace(array[1], resources, depth + 1),
                    _ => ColorKinds.None,
                };
            default:
                return ColorKinds.None;
        }
    }

    /// <summary>True if the resources map the device space of <paramref name="kind"/> with a default color space.</summary>
    public static bool HasDefault(PdfDictionary? resources, ColorKinds kind) =>
        resources?.GetDictionary(PdfName.ColorSpace)?.ContainsKey(DefaultName(kind)) == true;

    public static PdfName DefaultName(ColorKinds kind) => PdfName.Get(kind switch
    {
        ColorKinds.Gray => "DefaultGray",
        ColorKinds.Rgb => "DefaultRGB",
        _ => "DefaultCMYK",
    });
}
