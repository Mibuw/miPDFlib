using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Invoicing;
using MiPdf.IO;
using MiPdf.Layout;
using MiPdf.Objects;
using MiPdf.Security;
using MiPdf.Signatures;

namespace MiPdf.Fuzz;

/// <summary>
/// The seed documents: small synthetic documents that use many features, and pages with the images of the decoder
/// tests (JPEG, JPEG 2000, JBIG2, CCITT fax). They are written once with <c>seeds</c> and kept in the repository, so
/// that a mutant number means the same document everywhere.
/// </summary>
internal static class Seeds
{
    private const string Body = "The analysis splits the text of a page into blocks and tells what each of them is, so that a reader " +
                                "of the extracted text finds the structure again that the layout gave the page.";

    public static IReadOnlyList<string> List()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "seeds");
        var files = Directory.Exists(dir)
            ? Directory.GetFiles(dir).Where(f => f.EndsWith(".pdf", StringComparison.Ordinal) || f.EndsWith(".ps", StringComparison.Ordinal))
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList()
            : new List<string>();
        if (files.Count == 0) throw new InvalidOperationException($"No seed documents in {dir}.");
        return files;
    }

    public static void Write(string dir, string repository)
    {
        Directory.CreateDirectory(dir);
        string resources = Path.Combine(repository, "tests", "MiPdf.Tests", "Resources");
        void Save(string name, Func<byte[]> make)
        {
            File.WriteAllBytes(Path.Combine(dir, name), make());
            Console.WriteLine($"{name} {new FileInfo(Path.Combine(dir, name)).Length:N0} bytes");
        }

        Save("layout.pdf", () => Layout(false).ToArray());
        Save("layout-objstm.pdf", () => Layout(false).ToArray(new PdfSaveOptions { UseObjectStreams = true }));
        Save("tagged.pdf", () => Layout(true).ToArray());
        Save("annotations.pdf", Annotations);
        Save("forms.pdf", Forms);
        Save("vector.pdf", Vector);
        Save("nesting.pdf", Nesting);
        Save("images.pdf", Images);
        Save("layers.pdf", Layers);
        Save("truetype.pdf", TrueType);
        Save("encrypted.pdf", () =>
        {
            var doc = Layout(false);
            doc.Encrypt(new PdfEncryptionOptions { OwnerPassword = "owner" });
            return doc.ToArray();
        });
        Save("signed.pdf", () =>
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=miPDFlib Fuzz Seed", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            return PdfSigner.Sign(Layout(false).ToArray(), certificate);
        });
        Save("invoice.pdf", () =>
        {
            var doc = Layout(false);
            FacturX.Attach(doc, File.ReadAllBytes(Path.Combine(repository, "samples", "MiPdf.Samples", "factur-x.xml")), FacturXProfile.EN16931);
            return doc.ToArray();
        });

        var jpeg = Fixtures(resources, "jpeg");
        Save("image-jpeg.pdf", () => ImagePage(jpeg.Select(f => Image(Convert.FromBase64String(f[4]), int.Parse(f[1]), int.Parse(f[2]), "DCTDecode",
            f[3] switch { "1" => "DeviceGray", "4" => "DeviceCMYK", _ => "DeviceRGB" }, 8)).ToList()));
        var jpx = Fixtures(resources, "jpx");
        Save("image-jpx-gray.pdf", () => ImagePage(jpx.Where(f => f[0].StartsWith("gray", StringComparison.Ordinal))
            .Select(f => Image(Convert.FromBase64String(f[1]), 61, 47, "JPXDecode", null, 0)).ToList()));
        Save("image-jpx-rgb.pdf", () => ImagePage(jpx.Where(f => !f[0].StartsWith("gray", StringComparison.Ordinal))
            .Select(f => Image(Convert.FromBase64String(f[1]), 61, 47, "JPXDecode", null, 0)).ToList()));
        var jbig2 = Fixtures(resources, "jbig2");
        Save("image-jbig2-generic.pdf", () => Jbig2Page(jbig2.Where(f => !f[0].Contains("symbol") && !f[0].Contains("halftone"))));
        Save("image-jbig2-symbol.pdf", () => Jbig2Page(jbig2.Where(f => f[0].Contains("symbol"))));
        Save("image-jbig2-halftone.pdf", () => Jbig2Page(jbig2.Where(f => f[0].Contains("halftone"))));
        var ccitt = Fixtures(resources, "ccitt");
        var reference = ccitt.Single(f => f[0] == "reference");
        int faxWidth = int.Parse(reference[1]), faxHeight = int.Parse(reference[2]);
        Save("image-ccitt.pdf", () => ImagePage(ccitt.Where(f => f[0] != "reference").Select(f =>
        {
            var image = Image(Convert.FromBase64String(f[2]), faxWidth, faxHeight, "CCITTFaxDecode", "DeviceGray", 1);
            image[PdfName.DecodeParms] = new PdfDictionary
            {
                [PdfName.Get("K")] = new PdfNumber(int.Parse(f[1])),
                [PdfName.Get("Columns")] = new PdfNumber(faxWidth),
                [PdfName.Get("Rows")] = new PdfNumber(faxHeight),
            };
            return image;
        }).ToList()));
        Save("language.ps", () => File.ReadAllBytes(Path.Combine(resources, "postscript", "language.ps")));
        Save("page.ps", () => System.Text.Encoding.ASCII.GetBytes(PostScriptPage()));
    }

    /// <summary>A page with text, paths, an image and pdfmark annotations (a link and a script).</summary>
    private static string PostScriptPage()
    {
        string pixels = string.Concat(Enumerable.Range(0, 64).Select(i => (i * 37 & 0xFF).ToString("X2")));
        return $$"""
            %!PS-Adobe-3.0
            %%BoundingBox: 0 0 612 792
            %%Pages: 1
            %%Page: 1 1
            /Helvetica findfont 18 scalefont setfont
            72 700 moveto (Seed page for the PostScript converter) show
            0.2 0.4 0.8 setrgbcolor 72 600 200 50 rectfill
            newpath 300 600 moveto 400 650 450 550 500 600 curveto 4 setlinewidth stroke
            gsave 400 400 translate 30 rotate 0 0 60 0 360 arc closepath 0 setgray fill grestore
            gsave 72 300 translate 80 80 scale 8 8 8 [8 0 0 -8 0 8] {<{{pixels}}>} image grestore
            [ /Rect [72 695 400 720] /Action << /Subtype /URI /URI (https://example.com) >> /Subtype /Link /ANN pdfmark
            [ /Rect [72 595 272 650] /Action << /S /JavaScript /JS (app.alert(1)) >> /Subtype /Link /ANN pdfmark
            /Times-Roman findfont 12 scalefont setfont
            72 230 moveto (Lines of text: 0123456789 abcdefghijklmnopqrstuvwxyz) show
            1 1 10 { /i exch def 72 220 i 12 mul sub moveto (Row ) show i 10 string cvs show } for
            showpage
            %%EOF

            """;
    }

    private static List<string[]> Fixtures(string resources, string name) =>
        File.ReadAllLines(Path.Combine(resources, name + "-fixtures.txt"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).ToList();

    private static PdfStream Image(byte[] data, int width, int height, string filter, string? colorSpace, int bits)
    {
        var image = new PdfStream(data, compress: false);
        image[PdfName.Type] = PdfName.XObject;
        image[PdfName.Subtype] = PdfName.Get("Image");
        image.Set(PdfName.Get("Width"), width);
        image.Set(PdfName.Get("Height"), height);
        if (colorSpace != null) image[PdfName.ColorSpace] = PdfName.Get(colorSpace);
        if (bits > 0) image.Set(PdfName.BitsPerComponent, bits);
        image[PdfName.Filter] = PdfName.Get(filter);
        return image;
    }

    /// <summary>A page with the images in a grid.</summary>
    private static byte[] ImagePage(IReadOnlyList<PdfStream> images, PdfDocument? doc = null)
    {
        doc ??= PdfDocument.Create();
        var page = doc.AddPage(PageSize.A4);
        var xobjects = new PdfDictionary();
        var content = new System.Text.StringBuilder();
        const int columns = 4, cell = 130;
        for (int i = 0; i < images.Count; i++)
        {
            xobjects[PdfName.Get("Im" + i)] = doc.AddObject(images[i]);
            int x = 30 + i % columns * (cell + 8), y = 800 - (i / columns + 1) * (cell + 8);
            content.Append($"q {cell} 0 0 {cell} {x} {y} cm /Im{i} Do Q\n");
        }
        page.Resources[PdfName.XObject] = xobjects;
        using (var canvas = page.GetCanvas()) canvas.WriteRaw(content.ToString());
        return doc.ToArray();
    }

    private static byte[] Jbig2Page(IEnumerable<string[]> fixtures)
    {
        var doc = PdfDocument.Create();
        var images = new List<PdfStream>();
        foreach (var f in fixtures)
        {
            // files with a region of unknown length cannot be split this simply; they are left out
            if (Embed(Convert.FromBase64String(f[1])) is not { } parts) continue;
            var (data, globals) = parts;
            bool annexH = f[0] == "annex-h";
            var image = Image(data, annexH ? 64 : 399, annexH ? 56 : 400, "JBIG2Decode", "DeviceGray", 1);
            if (globals.Length > 0)
                image[PdfName.DecodeParms] = new PdfDictionary { [PdfName.Get("JBIG2Globals")] = doc.AddObject(new PdfStream(globals, compress: false)) };
            images.Add(image);
        }
        return ImagePage(images, doc);
    }

    /// <summary>Splits a stand-alone JBIG2 file into the embedded stream of page 1 and the global segments (page 0).</summary>
    private static (byte[] Page, byte[] Globals)? Embed(byte[] file)
    {
        int p = 9 + ((file[8] & 2) == 0 ? 4 : 0);
        var page = new MemoryStream();
        var globals = new MemoryStream();
        while (p < file.Length)
        {
            int start = p;
            uint number = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(p));
            int flags = file[p + 4], type = flags & 0x3F;
            p += 5;
            int count = file[p] >> 5;
            p += 1 + count * (number <= 256 ? 1 : number <= 65536 ? 2 : 4);
            int association = (flags & 0x40) != 0 ? (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(p)) : file[p];
            p += (flags & 0x40) != 0 ? 4 : 1;
            uint length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(p));
            if (length > file.Length - p - 4) return null;
            p += 4 + (int)length;
            if (type == 51) break; // end of file
            (association == 0 ? globals : page).Write(file, start, p - start);
        }
        return (page.ToArray(), globals.ToArray());
    }

    private static PdfDocument Layout(bool tagged)
    {
        var doc = PdfDocument.Create();
        if (tagged) doc.EnableTagging();
        using (var layout = new LayoutDocument(doc, PageSize.A4, new Thickness(60, 70, 60, 70)))
        {
            layout.Header = ctx => ctx.Canvas.DrawText("Annual Report", PdfStandardFont.HelveticaOblique, 8, ctx.ContentArea.Left, ctx.PageArea.Top - 40);
            layout.Footer = ctx => ctx.Canvas.DrawText($"Page {ctx.PageNumber} of {ctx.TotalPages}", PdfStandardFont.Helvetica, 8, 280, 35);
            for (int section = 1; section <= 2; section++)
            {
                layout.Add(new Paragraph($"{section} Results of part {section}", PdfStandardFont.HelveticaBold, 16).AsHeading(1).SetSpacing(12, 6));
                layout.Add(new Paragraph(Body + " " + Body, PdfStandardFont.TimesRoman, 11).SetSpacing(0, 8));
                var list = new ListElement(section == 2 ? ListStyle.Decimal : ListStyle.Bullet) { Font = PdfStandardFont.TimesRoman, FontSize = 11 };
                list.AddItems("A first point of the list.", "A second point that is long enough to break onto a second line of the list item, because it goes on.", "A third point.");
                layout.Add(list);
                var table = new Table(2, 1, 1) { BorderWidth = 0.5, HeaderBackground = PdfColor.LightGray };
                table.AddHeaderCell("Item"); table.AddHeaderCell("Quantity"); table.AddHeaderCell("Amount");
                for (int row = 0; row < 4; row++) { table.AddCell($"Article {row}"); table.AddCell($"{row + 2}"); table.AddCell($"{(row + 1) * 12},50"); }
                table.AddCell(new Cell("Total", colSpan: 2)); table.AddCell("125,00");
                layout.Add(table);
                layout.Add(new Paragraph(Body, PdfStandardFont.TimesRoman, 11).SetSpacing(8, 8));
                if (section == 1) layout.Add(new PageBreak());
            }
        }
        var first = doc.GetPage(1);
        doc.Outlines.AddChild("Part 1", first).AddChild("Details", first, 500);
        doc.Outlines.AddChild("Part 2", doc.GetPage(doc.PageCount));
        return doc;
    }

    private static byte[] Annotations()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(PageSize.A4);
        using (var c = page.GetCanvas())
        {
            for (int i = 0; i < 6; i++) c.DrawText("Read the documentation for details and the remark that is marked here.", PdfStandardFont.Helvetica, 11, 72, 700 - 16 * i);
            c.DrawLine(72, 698, 200, 698, PdfColor.Black, 0.6);
        }
        page.AddLink(new PdfRectangle(72, 695, 200, 712), "https://example.com/docs");
        page.AddLink(new PdfRectangle(72, 679, 200, 696), page, 400);
        page.AddTextMarkup(TextMarkupType.Highlight, new[] { new PdfRectangle(72, 663, 180, 678) });
        page.AddTextMarkup(TextMarkupType.StrikeOut, new[] { new PdfRectangle(190, 663, 260, 678) });
        page.AddTextMarkup(TextMarkupType.Underline, new[] { new PdfRectangle(72, 647, 180, 662) });
        page.AddLineAnnotation(100, 500, 300, 520, PdfColor.Red, 2);
        page.AddRectangleAnnotation(new PdfRectangle(320, 480, 420, 540), PdfColor.Blue);
        page.AddEllipseAnnotation(new PdfRectangle(430, 480, 530, 540), PdfColor.Green);
        page.AddTextNote(60, 560, "A note");
        page.AddStamp(new PdfRectangle(100, 380, 260, 430), "APPROVED");
        page.AddFreeText(new PdfRectangle(300, 380, 520, 430), "Free text on the page");
        page.AddInk(new[] { new[] { (100.0, 300.0), (150.0, 340.0), (200.0, 300.0), (250.0, 340.0) }.AsEnumerable() });
        page.AddFileAttachmentAnnotation(60, 260, "note.txt", "hello"u8.ToArray());
        doc.AddAttachment("data.xml", "<a>1</a>"u8.ToArray(), "text/xml", "An attachment");
        // active content for RemoveActiveContent: a script when the document opens, an action that starts a program
        doc.Catalog[PdfName.Get("OpenAction")] = new PdfDictionary
        {
            [PdfName.Get("S")] = PdfName.Get("JavaScript"), [PdfName.Get("JS")] = new PdfString("app.alert(1)"),
        };
        var launch = page.AddLink(new PdfRectangle(300, 695, 400, 712), "https://example.com/launch");
        launch.Dictionary[PdfName.Get("A")] = new PdfDictionary
        {
            [PdfName.Get("S")] = PdfName.Get("Launch"), [PdfName.Get("F")] = new PdfString("calc.exe"),
        };
        return doc.ToArray();
    }

    private static byte[] Forms()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(PageSize.A4);
        using (var c = page.GetCanvas()) c.DrawText("Application form", PdfStandardFont.HelveticaBold, 16, 72, 760);
        var form = doc.GetOrCreateForm();
        form.AddTextField(page, "name", new PdfRectangle(72, 700, 300, 720), "Anna Example");
        form.AddTextField(page, "remarks", new PdfRectangle(72, 600, 300, 680), "Line one\nLine two", multiline: true);
        form.AddCheckBox(page, "agree", new PdfRectangle(72, 570, 86, 584), true);
        form.AddComboBox(page, "country", new PdfRectangle(72, 530, 220, 550), new[] { "Austria", "Germany", "Switzerland" }, "Austria");
        form.AddListBox(page, "language", new PdfRectangle(72, 450, 220, 510), new[] { "German", "English", "French" }, "English");
        form.AddRadioGroup(page, "plan", new[] { ("basic", new PdfRectangle(72, 410, 86, 424)), ("pro", new PdfRectangle(100, 410, 114, 424)) }, "pro");
        form.AddPushButton(page, "send", new PdfRectangle(72, 360, 160, 384), caption: "Send");
        form.AddSignatureField(page, "signature", new PdfRectangle(72, 260, 300, 330));
        return doc.ToArray();
    }

    private static byte[] Vector()
    {
        var doc = PdfDocument.Create();
        var stamp = new PdfFormXObject(doc, new PdfRectangle(0, 0, 100, 20));
        using (var c = stamp.GetCanvas()) { c.DrawLine(0, 10, 100, 10, PdfColor.Red, 2); c.DrawText("STAMP", PdfStandardFont.HelveticaBold, 10, 5, 5); }
        using (var c = doc.AddPage(new PdfRectangle(0, 0, 600, 800)).GetCanvas())
        {
            c.SetFillColor(PdfColor.Rgb(1, 0, 0)).Rectangle(50, 600, 100, 50).Fill();
            c.SaveState().Transform(2, 0, 0, 2, 200, 100).SetStrokeColor(PdfColor.Cmyk(0, 0, 0, 1)).SetLineWidth(1.5).SetLineCap(LineCap.Round)
                .SetLineJoin(LineJoin.Bevel).SetDashPattern(3, 2).MoveTo(0, 0).CurveTo(0, 100, 100, 100, 100, 0).Stroke().RestoreState();
            c.SetOpacity(0.5).SetFillColor(PdfColor.Gray(0.5)).SetStrokeColor(PdfColor.Blue).MoveTo(400, 400).LineTo(500, 400).LineTo(450, 480)
                .ClosePath().FillAndStroke(evenOdd: true);
            c.SaveState().Rectangle(100, 100, 200, 200).Clip();
            c.Rectangle(0, 0, 600, 800).Fill();
            c.RestoreState();
            c.DrawXObject(stamp, 300, 300, width: 200, height: 40);
            for (int i = 0; i <= 4; i++)
            {
                c.DrawLine(50, 560 - 20 * i, 350, 560 - 20 * i, PdfColor.Black, 0.5);
                c.DrawLine(50 + 75 * i, 480, 50 + 75 * i, 560, PdfColor.Black, 0.5);
            }
            for (int r = 0; r < 4; r++)
                for (int k = 0; k < 4; k++) c.DrawText($"R{r}C{k}", PdfStandardFont.Helvetica, 9, 55 + 75 * k, 546 - 20 * r);
        }
        return doc.ToArray();
    }

    /// <summary>
    /// A page of nested content: forms that draw each other, graphics states and marked content saved deeper than the
    /// readers keep, a Type 3 glyph that paints paths, a long dash pattern and TJ array, inline images and a stamp whose
    /// appearance draws images – the limits of the paths, images, nesting and operands within a few mutations.
    /// </summary>
    private static byte[] Nesting()
    {
        static string Repeat(string s, int count) => string.Concat(Enumerable.Repeat(s, count));
        var doc = PdfDocument.Create();
        var page = doc.AddPage(PageSize.A4);
        var draft = doc.AddLayer("Draft", visible: false);
        var gray = new byte[8 * 8];
        for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(i * 4);
        var image = PdfImage.FromPixels(8, 8, gray, 1);

        // forms four levels deep, each drawing the next twice (a mutant that makes a form draw itself then takes at most
        // 2^16 draws, the depth the readers go to, instead of running into their time limits)
        var form = new PdfFormXObject(doc, new PdfRectangle(0, 0, 100, 100));
        using (var c = form.GetCanvas())
        {
            c.Rectangle(0, 0, 40, 0.5).Fill();
            c.MoveTo(0, 5).CurveTo(10, 15, 20, 15, 30, 5).Stroke();
            c.DrawImage(image, 50, 0, 10, 10);
            c.DrawText("x", PdfStandardFont.Helvetica, 6, 70, 2);
        }
        for (int level = 1; level < 4; level++)
        {
            var outer = new PdfFormXObject(doc, new PdfRectangle(0, 0, 100, 100));
            using (var c = outer.GetCanvas())
                for (int i = 0; i < 2; i++) c.DrawXObject(form, 0, i * 12);
            form = outer;
        }

        // a Type 3 font whose glyph (d0) paints two paths
        var procedure = new PdfStream(System.Text.Encoding.ASCII.GetBytes("1000 0 d0 0 0 400 400 re f 500 500 m 900 500 l 700 900 l f"));
        var type3 = new PdfDictionary
        {
            [PdfName.Type] = PdfName.Font,
            [PdfName.Subtype] = PdfName.Get("Type3"),
            [PdfName.Get("FontBBox")] = PdfArray.FromNumbers(0, 0, 1000, 1000),
            [PdfName.Get("FontMatrix")] = PdfArray.FromNumbers(0.001, 0, 0, 0.001, 0, 0),
            [PdfName.Get("CharProcs")] = new PdfDictionary { [PdfName.Get("a")] = doc.AddObject(procedure) },
            [PdfName.Get("Encoding")] = new PdfDictionary { [PdfName.Get("Differences")] = new PdfArray(new PdfNumber(97), PdfName.Get("a")) },
            [PdfName.Get("FirstChar")] = new PdfNumber(97),
            [PdfName.Get("LastChar")] = new PdfNumber(97),
            [PdfName.Get("Widths")] = PdfArray.FromNumbers(1000),
        };

        using (var c = page.GetCanvas())
        {
            c.DrawText("Nested content", PdfStandardFont.Helvetica, 12, 72, 780);
            c.DrawXObject(form, 72, 600);
            // graphics states saved 300 times and restored 40 times (as some generators do), more than the 256 the
            // readers keep, and marked content 300 deep
            c.WriteRaw(Repeat("q ", 300) + "1 0 0 rg 72 520 50 20 re f " + Repeat("Q ", 40));
            c.BeginLayer(draft);
            c.WriteRaw(Repeat("/A BMC ", 300));
            c.DrawText("Hidden", PdfStandardFont.Helvetica, 12, 72, 500);
            c.WriteRaw(Repeat("EMC ", 300));
            c.EndLayer();
            c.SetDashPattern(Enumerable.Repeat(1.0, 1000).ToArray()).MoveTo(72, 470).LineTo(520, 470).Stroke();
            c.WriteRaw("BT /T3 12 Tf 72 440 Td [" + Repeat("(a) -100 ", 500) + "] TJ ET");
            c.WriteRaw("q 20 0 0 20 72 380 cm BI /W 2 /H 2 /BPC 8 /CS /G ID ABCD EI Q");
            c.WriteRaw("q 20 0 0 20 100 380 cm BI /W 2 /H 2 /BPC 8 /CS /G ID DCBA EI Q");
        }
        var fonts = page.Resources.GetDictionary(PdfName.Font) ?? new PdfDictionary();
        fonts[PdfName.Get("T3")] = doc.AddObject(type3);
        page.Resources[PdfName.Font] = fonts;

        // a stamp whose appearance draws the forms
        page.AddAnnotation(new PdfDictionary
        {
            [PdfName.Type] = PdfName.Get("Annot"),
            [PdfName.Subtype] = PdfName.Get("Stamp"),
            [PdfName.Rect] = PdfArray.FromNumbers(300, 300, 500, 500),
            [PdfName.AP] = new PdfDictionary { [PdfName.N] = form.Reference },
        });
        return doc.ToArray();
    }

    private static byte[] Images()
    {
        var doc = PdfDocument.Create();
        var rgb = new byte[32 * 32 * 3];
        var alpha = new byte[32 * 32];
        for (int i = 0; i < 32 * 32; i++) { rgb[3 * i] = (byte)(i * 7); rgb[3 * i + 1] = (byte)(i * 3); rgb[3 * i + 2] = (byte)(255 - i); alpha[i] = (byte)(i % 256); }
        var gray = new byte[16 * 16];
        for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(i * 5);
        using (var c = doc.AddPage(PageSize.A4).GetCanvas())
        {
            c.DrawImage(PdfImage.FromPixels(32, 32, rgb, 3, alpha), 72, 600, 160, 160);
            c.DrawImage(PdfImage.FromPixels(32, 32, rgb, 3), 260, 600, 160, 160);
            c.DrawImage(PdfImage.FromPixels(16, 16, gray, 1), 72, 400, 120, 120);
            c.DrawText("Three images", PdfStandardFont.Helvetica, 11, 72, 380);
        }
        return doc.ToArray();
    }

    private static byte[] Layers()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var notes = doc.AddLayer("Notes");
        var draft = doc.AddLayer("Draft", visible: false);
        using (var canvas = page.GetCanvas())
        {
            canvas.BeginText().SetFont(PdfStandardFont.Helvetica, 12).MoveText(72, 700);
            canvas.ShowText("Visible ");
            canvas.Layer(draft, c => c.ShowText("HIDDEN "));
            canvas.ShowText("end").EndText();
            canvas.Layer(notes, c => c.DrawText("A note", PdfStandardFont.Helvetica, 12, 72, 650));
            canvas.Layer(draft, c => c.DrawRectangle(50, 50, 20, 20, fill: PdfColor.Black));
        }
        return doc.ToArray();
    }

    private static byte[] TrueType()
    {
        var doc = PdfDocument.Create();
        var font = PdfTrueTypeFont.FromBytes(TestFont.Create());
        var page = doc.AddPage(PageSize.A4);
        using (var c = page.GetCanvas())
        {
            c.DrawText("THE QUICK BROWN FOX 0123456789", font, 14, 72, 700);
            c.DrawText("jumps over the lazy dog", font, 11, 72, 670);
        }
        var form = doc.GetOrCreateForm();
        form.AppearanceFont = font;
        form.AddTextField(page, "code", new PdfRectangle(72, 600, 300, 620), "ABC 123");
        return doc.ToArray();
    }
}
