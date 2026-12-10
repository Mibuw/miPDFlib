using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Forms;
using MiPdf.Graphics;
using MiPdf.Layout;
using MiPdf.Objects;

namespace MiPdf.Signatures;

/// <summary>
/// Builds the visible appearance (/AP /N) of a signature widget, in the layers Acrobat builds its own signature
/// appearances of (Adobe, "Digital Signature Appearances"): the appearance stream paints the form /FRM, which paints
/// the forms /n0 (empty) and /n2 (text, image, drawing). Acrobat expects what a signature appearance stream paints
/// to be such forms with /Resources; an image painted there directly makes it report "Error during signature
/// verification. Expected a dict object." although the signature is valid.
/// </summary>
internal static class SignatureAppearanceBuilder
{
    private const string DefaultTemplate = "Digitally signed by {name}\nDate: {date}\nReason: {reason}\nLocation: {location}";

    public static void Apply(PdfDocument doc, PdfWidget widget, PdfSignatureOptions options, X509Certificate2? certificate, DateTimeOffset signingTime)
    {
        var appearance = options.Appearance;
        // on rotated pages (/Rotate) the content is rotated with the page, so that it reads upright in viewers
        int rotation = !appearance.KeepUpright ? 0
            : widget.Dictionary.GetDictionary(PdfName.MK)?.ContainsKey(PdfName.Get("R")) == true ? AppearanceGenerator.GetRotation(widget.Dictionary)
            : widget.Page?.Rotation ?? 0;
        var xobject = AppearanceGenerator.CreateRotated(doc, widget.Rect, rotation, out double w, out double h);
        var box = new PdfRectangle(0, 0, w, h);
        var layers = new PdfFormXObject(doc, box);
        var blank = new PdfFormXObject(doc, new PdfRectangle(0, 0, 100, 100));
        var content = new PdfFormXObject(doc, box);
        Paint(xobject, "q 1 0 0 1 0 0 cm /FRM Do Q\n", ("FRM", layers));
        Paint(layers, "q 1 0 0 1 0 0 cm /n0 Do Q\nq 1 0 0 1 0 0 cm /n2 Do Q\n", ("n0", blank), ("n2", content));
        Paint(blank, "% DSBlank\n");
        string text = BuildText(appearance, options, certificate, signingTime);

        using (var canvas = content.GetCanvas())
        {
            if (appearance.Background is { } bg) canvas.DrawRectangle(0, 0, w, h, fill: bg);
            if (appearance.Border is { } border) canvas.DrawRectangle(0.5, 0.5, w - 1, h - 1, border, lineWidth: 1);
            const double pad = 3;
            var textBox = new PdfRectangle(pad, pad, w - pad, h - pad);
            if (appearance.Image is { } image)
            {
                switch (appearance.ImagePosition)
                {
                    case SignatureImagePosition.ImageOnly:
                        canvas.DrawImage(image, textBox);
                        text = "";
                        break;
                    case SignatureImagePosition.Background:
                        canvas.SaveState().SetOpacity(0.3);
                        canvas.DrawImage(image, textBox);
                        canvas.RestoreState();
                        break;
                    case SignatureImagePosition.Top:
                        double strip = text.Length > 0 ? h * Math.Clamp(appearance.TextStripRatio, 0, 0.9) : 0;
                        canvas.DrawImage(image, new PdfRectangle(pad, pad + strip, w - pad, h - pad));
                        textBox = new PdfRectangle(pad, pad, w - pad, Math.Max(pad + 1, strip));
                        break;
                    default:
                        var imageBox = new PdfRectangle(pad, pad, w * 0.4, h - pad);
                        canvas.DrawImage(image, imageBox);
                        textBox = new PdfRectangle(w * 0.4 + pad, pad, w - pad, h - pad);
                        break;
                }
            }
            if (appearance.Draw is { } draw)
            {
                canvas.SaveState();
                draw(canvas, w, h);
                canvas.RestoreState();
            }
            if (text.Length > 0)
            {
                doc.RequireEmbeddedFont(appearance.Font, "PdfSignatureAppearance.Font");
                DrawText(canvas, text, appearance, textBox);
            }
        }
        widget.Dictionary[PdfName.AP] = new PdfDictionary { [PdfName.N] = xobject.Reference };
    }

    /// <summary>Gives a form its content and the forms this content paints.</summary>
    private static void Paint(PdfFormXObject form, string content, params (string Name, PdfFormXObject Form)[] painted)
    {
        var xobjects = new PdfDictionary();
        foreach (var (name, inner) in painted) xobjects[PdfName.Get(name)] = inner.Reference;
        form.Stream[PdfName.Resources] = painted.Length > 0 ? new PdfDictionary { [PdfName.XObject] = xobjects } : new PdfDictionary();
        form.Stream.SetBytes(System.Text.Encoding.ASCII.GetBytes(content), compress: false);
    }

    private static string BuildText(PdfSignatureAppearance appearance, PdfSignatureOptions options, X509Certificate2? certificate, DateTimeOffset signingTime)
    {
        var values = new Dictionary<string, string?>
        {
            ["{name}"] = options.SignerName ?? certificate?.GetNameInfo(X509NameType.SimpleName, false),
            ["{date}"] = signingTime.ToString(appearance.DateFormat, CultureInfo.InvariantCulture),
            ["{reason}"] = options.Reason,
            ["{location}"] = options.Location,
            ["{contact}"] = options.ContactInfo,
        };
        var lines = new List<string>();
        foreach (var line in (appearance.Text ?? DefaultTemplate).Split('\n'))
        {
            var result = line;
            bool empty = false;
            foreach (var (key, value) in values)
            {
                if (!result.Contains(key, StringComparison.Ordinal)) continue;
                if (string.IsNullOrEmpty(value)) empty = true;
                result = result.Replace(key, value ?? "", StringComparison.Ordinal);
            }
            if (!empty) lines.Add(result);
        }
        return string.Join('\n', lines);
    }

    private static void DrawText(PdfCanvas canvas, string text, PdfSignatureAppearance appearance, PdfRectangle box)
    {
        var font = appearance.Font;
        double size = appearance.FontSize;
        if (size <= 0)
        {
            size = 14;
            while (size > 4 && TextLayout.MeasureHeight(text, font, size, box.Width, 1.1) > box.Height) size -= 0.5;
        }
        var lines = TextLayout.BreakLines(text, font, size, box.Width);
        double lineHeight = font.GetLineHeight(size) * 1.1;
        double y = box.Top - font.GetAscent(size);
        canvas.SetFillColor(appearance.TextColor);
        foreach (var line in lines)
        {
            if (y < box.Bottom - lineHeight / 2) break;
            canvas.BeginText().SetFont(font, size).SetTextPosition(box.Left, y).ShowText(line).EndText();
            y -= lineHeight;
        }
    }
}
