using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Objects;

namespace MiPdf;

/// <summary>Annotation flags (/F, ISO 32000-1 12.5.3).</summary>
[Flags]
public enum AnnotationFlags
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>Do not display an unknown annotation type with a fallback appearance.</summary>
    Invisible = 1,

    /// <summary>Neither displayed nor printed.</summary>
    Hidden = 2,

    /// <summary>Printed.</summary>
    Print = 4,

    /// <summary>The appearance is not scaled with the page zoom.</summary>
    NoZoom = 8,

    /// <summary>The appearance is not rotated with the page.</summary>
    NoRotate = 16,

    /// <summary>Not displayed on screen (may be printed).</summary>
    NoView = 32,

    /// <summary>No interaction with the user.</summary>
    ReadOnly = 64,

    /// <summary>Cannot be deleted or changed in size and position.</summary>
    Locked = 128,

    /// <summary>Inverts <see cref="NoView"/> for certain events.</summary>
    ToggleNoView = 256,

    /// <summary>The contents cannot be changed.</summary>
    LockedContents = 512,
}

/// <summary>A read/write view of an annotation dictionary.</summary>
public sealed class PdfAnnotation
{
    internal PdfAnnotation(PdfDictionary dictionary, PdfReference? reference)
    {
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>The annotation dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The indirect reference of the annotation dictionary, or null if it is a direct object.</summary>
    public PdfReference? Reference { get; }

    /// <summary>Annotation type, e.g. "Link", "Text", "Widget", "FreeText".</summary>
    public string Subtype => Dictionary.GetName(PdfName.Subtype)?.Value ?? "";

    /// <summary>The annotation rectangle (/Rect) in default user space units (points); an empty rectangle if missing.</summary>
    public PdfRectangle Rect
    {
        get => Dictionary.GetRectangle(PdfName.Rect) ?? default;
        set => Dictionary[PdfName.Rect] = PdfArray.FromRectangle(value);
    }

    /// <summary>Text of the annotation (/Contents).</summary>
    public string? Contents
    {
        get => Dictionary.GetText(PdfName.Contents);
        set => Dictionary.SetText(PdfName.Contents, value);
    }

    /// <summary>Author (/T).</summary>
    public string? Author
    {
        get => Dictionary.GetText(PdfName.T);
        set => Dictionary.SetText(PdfName.T, value);
    }

    /// <summary>Color (/C) as gray, RGB or CMYK color; null if none is set (missing or empty /C).</summary>
    public PdfColor? Color => Dictionary.GetArray(PdfName.C)?.Select(o => (o.Resolve() as PdfNumber)?.Value ?? 0).ToArray() switch
    {
        [var gray] => PdfColor.Gray(gray),
        [var r, var g, var b] => PdfColor.Rgb(r, g, b),
        [var c, var m, var y, var k] => PdfColor.Cmyk(c, m, y, k),
        _ => null,
    };

    /// <summary>
    /// The layer the annotation belongs to (/OC): it is shown and hidden with the layer. Null if it belongs to no layer
    /// (or to an optional content membership dictionary). The layer is also set on the appearance streams, for viewers
    /// that only evaluate it there and so that it is kept when the annotation is flattened.
    /// </summary>
    public PdfLayer? Layer
    {
        get => Dictionary[PdfName.Get("OC")] is PdfReference r && r.Resolve() is PdfDictionary d && d.GetName(PdfName.Type)?.Value == "OCG"
            && Document != null ? new PdfLayer(Document, d, r) : null;
        set
        {
            var key = PdfName.Get("OC");
            var appearances = Dictionary.GetDictionary(PdfName.AP)?.Select(entry => entry.Value.Resolve())
                .SelectMany(ap => ap is PdfStream s ? new[] { s } : (ap as PdfDictionary)?.Select(state => state.Value.Resolve()).OfType<PdfStream>() ?? Enumerable.Empty<PdfStream>())
                ?? Enumerable.Empty<PdfStream>();
            foreach (var target in appearances.Cast<PdfDictionary>().Prepend(Dictionary))
            {
                if (value == null) target.Remove(key);
                else target[key] = value.Reference;
            }
        }
    }

    /// <summary>The document of the page (null for annotations not obtained from a page).</summary>
    internal PdfDocument? Document { get; init; }

    /// <summary>Last modification date (/M).</summary>
    public DateTimeOffset? ModificationDate => PdfDate.Parse(Dictionary.GetText(PdfName.M));

    /// <summary>Annotation flags (/F).</summary>
    public AnnotationFlags Flags
    {
        get => (AnnotationFlags)Dictionary.GetInt(PdfName.F);
        set => Dictionary.Set(PdfName.F, (int)value);
    }

    /// <summary>Images in the annotation's appearance (e.g. the image of a visible signature), with page coordinates.</summary>
    public IReadOnlyList<Images.PdfExtractedImage> ExtractImages() => Images.PdfImageExtractor.Extract(Dictionary);

    /// <summary>The URI of a link annotation with a URI action.</summary>
    public string? Uri => Dictionary.GetDictionary(PdfName.Get("A")) is { } a && a.GetName(PdfName.S)?.Value == "URI"
        ? a.GetText(PdfName.URI)
        : null;
}

public sealed partial class PdfPage
{
    /// <summary>The annotations of the page.</summary>
    public IReadOnlyList<PdfAnnotation> Annotations
    {
        get
        {
            if (Dictionary.Get(PdfName.Annots) is not PdfArray annots) return Array.Empty<PdfAnnotation>();
            var list = new List<PdfAnnotation>();
            foreach (var item in annots)
                if (item.Resolve() is PdfDictionary d) list.Add(new PdfAnnotation(d, item as PdfReference) { Document = Document });
            return list;
        }
    }

    /// <summary>Adds an annotation dictionary to the page and returns it.</summary>
    public PdfAnnotation AddAnnotation(PdfDictionary annotation)
    {
        annotation[PdfName.Type] = PdfName.Annot;
        annotation[PdfName.P] = Reference;
        var reference = Document.AddObject(annotation);
        GetOrCreateAnnotations().Add(reference);
        return new PdfAnnotation(annotation, reference) { Document = Document };
    }

    /// <summary>Removes an annotation from the page.</summary>
    public bool RemoveAnnotation(PdfAnnotation annotation)
    {
        if (Dictionary.Get(PdfName.Annots) is not PdfArray annots) return false;
        for (int i = 0; i < annots.Count; i++)
        {
            if (ReferenceEquals(annots[i].Resolve(), annotation.Dictionary))
            {
                annots.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Adds a link to a web address. A URI in PDF is 7-bit ASCII: other characters (such as "ä" in a path) and spaces
    /// and control characters are percent-encoded as UTF-8 (<c>%C3%A4</c>), as browsers do.
    /// </summary>
    public PdfAnnotation AddLink(PdfRectangle area, string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var action = new PdfDictionary();
        action[PdfName.S] = PdfName.URI;
        action[PdfName.URI] = new PdfString(UriBytes(uri));
        var link = CreateLink(area);
        link[PdfName.Get("A")] = action;
        return AddAnnotation(link);
    }

    /// <summary>The bytes of a URI: printable ASCII as it is, everything else percent-encoded as UTF-8.</summary>
    internal static byte[] UriBytes(string uri)
    {
        var result = new List<byte>(uri.Length);
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(uri)) // a lone surrogate becomes U+FFFD
        {
            if (b is > 0x20 and < 0x7F) result.Add(b);
            else result.AddRange(System.Text.Encoding.ASCII.GetBytes("%" + b.ToString("X2")));
        }
        return result.ToArray();
    }

    /// <summary>Adds a link to a page of this document (optionally to a vertical position).</summary>
    public PdfAnnotation AddLink(PdfRectangle area, PdfPage target, double? top = null)
    {
        if (!ReferenceEquals(target.Document, Document)) throw new ArgumentException("The target page must belong to the same document.", nameof(target));
        var link = CreateLink(area);
        link[PdfName.Dest] = PdfOutline.CreateDestination(target, top);
        return AddAnnotation(link);
    }

    private static PdfDictionary CreateLink(PdfRectangle area)
    {
        var link = new PdfDictionary();
        link[PdfName.Subtype] = PdfName.Link;
        link[PdfName.Rect] = PdfArray.FromRectangle(area);
        link[PdfName.Border] = PdfArray.FromNumbers(0, 0, 0);
        link.Set(PdfName.F, 4); // print
        return link;
    }

    /// <summary>Adds a sticky note (text annotation) at the given position.</summary>
    public PdfAnnotation AddTextNote(double x, double y, string text, string? author = null, PdfColor? color = null)
    {
        var note = new PdfDictionary();
        note[PdfName.Subtype] = PdfName.Get("Text");
        note[PdfName.Rect] = PdfArray.FromNumbers(x, y - 20, x + 20, y);
        note.SetText(PdfName.Contents, text);
        if (author != null) note.SetText(PdfName.T, author);
        note[PdfName.M] = new PdfString(PdfDate.Format(DateTimeOffset.Now));
        var c = color ?? PdfColor.Rgb(1, 0.85, 0);
        note[PdfName.C] = PdfArray.FromNumbers(c.Components);
        note.Set(PdfName.F, 4 | 8 | 16); // print, no zoom, no rotate
        note[PdfName.Name] = PdfName.Get("Comment");
        // icon appearance (required for PDF/A)
        SetAppearance(note, new PdfRectangle(x, y - 20, x + 20, y), canvas =>
        {
            canvas.DrawRectangle(x + 1, y - 17, 18, 16, PdfColor.Gray(0.25), c, 0.8);
            canvas.MoveTo(x + 5, y - 17).LineTo(x + 4, y - 20).LineTo(x + 9, y - 17).ClosePath().SetFillColor(c).Fill();
            for (int i = 0; i < 3; i++) canvas.DrawLine(x + 4, y - 5 - i * 4, x + 16, y - 5 - i * 4, PdfColor.Gray(0.25), 0.8);
        });
        return AddAnnotation(note);
    }

    /// <summary>
    /// Draws a text watermark centered on the visible page area. The angle is relative to the page as
    /// displayed, so the watermark looks the same on rotated pages.
    /// </summary>
    public void AddTextWatermark(string text, PdfFont? font = null, double fontSize = 60, PdfColor? color = null,
        double opacity = 0.25, double angle = 45, bool behindContent = false)
    {
        font ??= PdfStandardFont.HelveticaBold;
        var box = CropBox;
        double cx = box.Left + box.Width / 2, cy = box.Bottom + box.Height / 2;
        double textWidth = font.GetTextWidth(text, fontSize);
        using var canvas = GetCanvas(behindContent);
        canvas.SaveState().SetOpacity(opacity).SetFillColor(color ?? PdfColor.Gray(0.5));
        canvas.Rotate(angle + Rotation, cx, cy);
        canvas.BeginText().SetFont(font, fontSize)
            .SetTextPosition(cx - textWidth / 2, cy - font.CapHeight * fontSize / 2000)
            .ShowText(text).EndText();
        canvas.RestoreState();
    }
}
