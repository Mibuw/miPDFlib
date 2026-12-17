using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Layout;
using MiPdf.PdfA;
using MiPdf.Objects;
using MiPdf.Redaction;
using MiPdf.Signatures;

namespace MiPdf.Tests.Manipulation;

/// <summary>Text redaction outside the pages: bookmarks, metadata, page labels, layers, attachments, signatures.</summary>
public class DocumentTextRedactionTests
{
    /// <summary>
    /// True if the text is anywhere in the file: in its bytes, in a string of any object (hex strings and UTF-16
    /// included) or in the decoded data of any stream (Latin-1, UTF-8, UTF-16, or percent-encoded UTF-8 as in a URI).
    /// </summary>
    internal static bool Contains(byte[] pdf, string text)
    {
        string percent = string.Concat(Encoding.UTF8.GetBytes(text).Select(b => b is > 0x20 and < 0x7F ? ((char)b).ToString() : $"%{b:X2}"));
        var patterns = new[] { Encoding.Latin1.GetBytes(text), Encoding.UTF8.GetBytes(text), Encoding.BigEndianUnicode.GetBytes(text), Encoding.ASCII.GetBytes(percent) };
        bool In(byte[] data) => patterns.Any(p => data.AsSpan().IndexOf(p) >= 0);
        if (In(pdf)) return true;
        var doc = PdfDocument.Open(pdf);
        var pending = new Stack<PdfObject>();
        foreach (var number in doc.GetObjectNumbers())
            if (doc.GetObject(number) is { } o) pending.Push(o);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case PdfString s:
                    if (In(s.Bytes) || PdfString.DecodeText(s.Bytes).Contains(text, StringComparison.Ordinal)) return true;
                    break;
                case PdfStream stream:
                    try
                    {
                        if (In(stream.GetBytes())) return true;
                    }
                    catch (PdfException)
                    {
                    }
                    foreach (var (_, value) in stream) pending.Push(value);
                    break;
                case PdfDictionary dictionary:
                    foreach (var (_, value) in dictionary) pending.Push(value);
                    break;
                case PdfArray array:
                    foreach (var value in array) pending.Push(value);
                    break;
            }
        }
        return false;
    }

    private const string Xmp = """
        <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:xmp="http://ns.adobe.com/xap/1.0/"
          xmlns:pdf="http://ns.adobe.com/pdf/1.3/" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/" pdf:Keywords="Mustermann, Vertrag">
        <!-- erstellt für Mustermann -->
        <pdfaid:part>2</pdfaid:part><pdfaid:conformance>B</pdfaid:conformance>
        <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Vertrag mit Max Mustermann</rdf:li></rdf:Alt></dc:title>
        <dc:creator><rdf:Seq><rdf:li>Max Mustermann</rdf:li></rdf:Seq></dc:creator>
        <xmp:CreateDate>2024-05-01T10:00:00+02:00</xmp:CreateDate>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        <?xpacket end="w"?>
        """;

    private static byte[] CreateDocument()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var c = page.GetCanvas()) c.DrawText("Vertrag zwischen Max Mustermann und uns", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.Info.Title = "Vertrag mit Max Mustermann";
        doc.Info.Author = "Max Mustermann";
        doc.Info.Subject = "Kunde\nMustermann";
        doc.Info.Set(PdfName.Get("Kunde"), "Mustermann");
        doc.Info.CreationDate = new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.FromHours(2));
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes(Xmp));
        // XMP metadata of a page, as some applications write it
        var pageXmp = new PdfStream(Encoding.UTF8.GetBytes(Xmp.Replace("Vertrag mit", "Seite von", StringComparison.Ordinal)), compress: true);
        page.Dictionary[PdfName.Metadata] = doc.AddObject(pageXmp);

        var bookmark = doc.Outlines.AddChild("Brief an Max Mustermann", page);
        var link = doc.Outlines.AddChild("Profil", page);
        link.Dictionary[PdfName.Get("A")] = new PdfDictionary { [PdfName.S] = PdfName.Get("URI"), [PdfName.URI] = new PdfString("https://example.com/Mustermann") };
        bookmark.AddChild("Anhang", page);
        doc.PageLabels.Add(1, PdfPageLabelStyle.Decimal, "Mustermann-");
        doc.AddLayer("Notizen Mustermann");
        page.AddLink(new PdfRectangle(400, 100, 500, 120), "https://example.com/Mustermann");
        page.AddLink(new PdfRectangle(400, 140, 500, 160), "https://example.com/andere");
        return doc.ToArray();
    }

    [Fact]
    public void TextOutsideThePagesIsReplaced()
    {
        var doc = PdfDocument.Open(CreateDocument());
        var result = doc.RedactText("Mustermann");
        Assert.Equal(10, result.GlyphsRemoved);
        Assert.Equal(1, result.AnnotationsRemoved); // the link to the address with the name
        // bookmark title and link, 4 entries of the document information, in the XMP packet of the page the title,
        // creator, keywords and the comment, in that of the document also the subject (saving copied it there from
        // the document information, as PDF/A requires), page label, layer name
        Assert.Equal(2 + 4 + 4 + 5 + 1 + 1, result.DocumentTextsRedacted);
        var saved = doc.ToArray();
        Assert.False(Contains(saved, "Mustermann"));

        var reopened = PdfDocument.Open(saved);
        Assert.Equal("Vertrag mit Max ", reopened.Info.Title);
        Assert.Equal("Max ", reopened.Info.Author);
        Assert.Equal("Kunde\n", reopened.Info.Subject);
        Assert.Null(reopened.Info.Get(PdfName.Get("Kunde"))); // nothing left of it
        Assert.Equal("Brief an Max ", reopened.Outlines.Children[0].Title);
        Assert.Equal("Anhang", reopened.Outlines.Children[0].Children[0].Title);
        Assert.False(reopened.Outlines.Children[1].Dictionary.ContainsKey(PdfName.Get("A")));
        Assert.Equal("-1", reopened.GetPageLabel(1));
        Assert.Equal("Notizen ", reopened.Layers[0].Name);
        Assert.Single(reopened.GetPage(1).Annotations);
        var xmp = Encoding.UTF8.GetString(reopened.GetXmpMetadata()!);
        Assert.Contains("Vertrag mit Max </rdf:li>", xmp);
        Assert.Contains("pdf:Keywords=\", Vertrag\"", xmp);
        Assert.Equal(2, reopened.GetPdfAIdentification()!.Part);
    }

    [Fact]
    public void TextInPercentEncodedAddressesIsFound()
    {
        // a URI is 7-bit ASCII: "ü" and the space are written as %C3%BC and %20 (a random test found the name left in a
        // link of the page)
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var c = page.GetCanvas()) c.DrawText(Kept, PdfStandardFont.Helvetica, 12, 72, 700);
        page.AddLink(new PdfRectangle(400, 100, 500, 120), "https://example.com/Jürgen Müller");
        doc.Outlines.AddChild("Profil", page).Dictionary[PdfName.Get("A")] =
            new PdfDictionary { [PdfName.S] = PdfName.Get("URI"), [PdfName.URI] = new PdfString("mailto:J%C3%BCrgen%20M%C3%BCller@example.com") };
        var opened = PdfDocument.Open(doc.ToArray());
        Assert.True(Contains(opened.ToArray(), "Jürgen Müller"));

        var result = opened.RedactText("Jürgen Müller");
        Assert.Equal((1, 1), (result.AnnotationsRemoved, result.DocumentTextsRedacted));
        var saved = opened.ToArray();
        Assert.False(Contains(saved, "Jürgen Müller"));
        Assert.Contains(Kept, PdfDocument.Open(saved).GetPage(1).ExtractText());
    }

    private const string Kept = "Stays on the page";

    [Fact]
    public void ThePatternIsReplacedWithTheOverlayTextAndDatesStayDates()
    {
        // the document is PDF/A-2b: the overlay text on the page must be in an embedded font
        var fontPath = TestHelpers.FindSystemFont();
        if (fontPath == null) return;
        var doc = PdfDocument.Open(CreateDocument());
        // a replacement like "$1" is text, not a reference to a group
        var result = doc.RedactText(new Regex(@"Muster\w+|20\d\d|^Kunde$"),
            new RedactionOptions { OverlayText = "[$1]", OverlayFont = PdfTrueTypeFont.FromFile(fontPath) });
        Assert.Empty(result.Warnings);
        var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal("Vertrag mit Max [$1]", reopened.Info.Title);
        Assert.Equal("[$1]\n[$1]", reopened.Info.Subject); // matched per line, as on the pages
        // a date that contains a match is removed: changed, it would no longer be a date
        Assert.Null(reopened.Info.CreationDate);
        var xmp = Encoding.UTF8.GetString(reopened.GetXmpMetadata()!);
        Assert.DoesNotContain("CreateDate", xmp);
        Assert.DoesNotContain("2024", xmp);
        // the identification of PDF/A stays as it is
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp);
    }

    [Fact]
    public void AttachmentsWhoseNameOrDescriptionContainsTheTextAreRemoved()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        doc.AddAttachment("Mustermann.txt", Encoding.ASCII.GetBytes("LEBENSLAUF-1"), "text/plain");
        doc.AddAttachment("daten.csv", Encoding.ASCII.GetBytes("DATEN-2"), "text/csv", description: "Daten von Max Mustermann");
        doc.AddAttachment("bleibt.txt", Encoding.ASCII.GetBytes("BLEIBT-3"), "text/plain");
        page.AddFileAttachmentAnnotation(100, 700, "Notiz Mustermann.txt", Encoding.ASCII.GetBytes("NOTIZ-4"));
        page.AddFileAttachmentAnnotation(100, 600, "anderes.txt", Encoding.ASCII.GetBytes("ANDERES-5"));
        // an associated file of the page (PDF 2.0)
        var spec = new PdfDictionary(PdfName.Get("Filespec"));
        spec.SetText(PdfName.Get("UF"), "Seite Mustermann.xml");
        spec[PdfName.Get("EF")] = new PdfDictionary { [PdfName.F] = doc.AddObject(new PdfStream(Encoding.ASCII.GetBytes("SEITE-6"))) };
        page.Dictionary[PdfName.Get("AF")] = new PdfArray(doc.AddObject(spec));

        var reopened = PdfDocument.Open(doc.ToArray());
        var result = reopened.RedactText("Mustermann");
        Assert.Equal(3, result.AttachmentsRemoved);
        Assert.Equal(1, result.AnnotationsRemoved);
        // the content of the remaining files is not searched
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("anderes.txt", warning);
        Assert.Contains("bleibt.txt", warning);

        var saved = reopened.ToArray();
        foreach (var gone in new[] { "LEBENSLAUF-1", "DATEN-2", "NOTIZ-4", "SEITE-6", "Mustermann" }) Assert.False(Contains(saved, gone), gone);
        Assert.True(Contains(saved, "BLEIBT-3"));
        Assert.True(Contains(saved, "ANDERES-5"));
        Assert.Equal("bleibt.txt", Assert.Single(PdfDocument.Open(saved).Attachments).FileName);
    }

    [Fact]
    public void ASignatureNamingTheSignerIsRemoved()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        using var key = TestRsa.Create(2048);
        using var certificate = new CertificateRequest("CN=Max Mustermann", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var signed = PdfSigner.Sign(doc.ToArray(), certificate, new PdfSignatureOptions { FieldName = "Signatur", Reason = "Freigabe", Certification = CertificationLevel.FormFilling });

        var reopened = PdfDocument.Open(signed);
        var result = reopened.RedactText("Mustermann");
        Assert.Equal(1, result.AnnotationsRemoved);
        Assert.Empty(reopened.GetForm()!.Fields);
        // the certification (DocMDP) referred to the signature
        Assert.Null(reopened.Catalog.GetDictionary(PdfName.Get("Perms")));
        // the name was in the signature dictionary and in the certificate
        Assert.False(Contains(reopened.ToArray(), "Mustermann"));
    }

    [Fact]
    public void AnXfaFormWithTheTextIsRemovedAndJavaScriptIsReported()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        doc.GetOrCreateForm().AddTextField(page, "name", new PdfRectangle(100, 700, 300, 720), "anderer Wert");
        var acroForm = doc.Catalog.GetDictionary(PdfName.Get("AcroForm"))!;
        acroForm[PdfName.Get("XFA")] = doc.AddObject(new PdfStream(Encoding.UTF8.GetBytes("<xfa:datasets><name>Max Mustermann</name></xfa:datasets>")));
        doc.Catalog[PdfName.Get("OpenAction")] = new PdfDictionary { [PdfName.S] = PdfName.Get("JavaScript"), [PdfName.Get("JS")] = new PdfString("app.alert(1)") };

        var reopened = PdfDocument.Open(doc.ToArray());
        var result = reopened.RedactText("Mustermann");
        Assert.Equal(1, result.DocumentTextsRedacted);
        Assert.Contains(result.Warnings, w => w.Contains("JavaScript", StringComparison.Ordinal));
        var saved = PdfDocument.Open(reopened.ToArray());
        Assert.False(saved.Catalog.GetDictionary(PdfName.Get("AcroForm"))!.ContainsKey(PdfName.Get("XFA")));
        Assert.Equal("anderer Wert", saved.GetForm()!.Fields.Single().Value); // the AcroForm field stays
    }

    [Fact]
    public void MetadataThatCannotBeReadIsRemovedIfItContainsTheText()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes("<x:xmpmeta><kaputt>Max Mustermann"));
        var reopened = PdfDocument.Open(doc.ToArray());
        var result = reopened.RedactText("Mustermann");
        Assert.Equal(1, result.DocumentTextsRedacted);
        Assert.Contains(result.Warnings, w => w.Contains("could not be read", StringComparison.Ordinal));
        Assert.Null(PdfDocument.Open(reopened.ToArray()).GetXmpMetadata());
    }

    [Fact]
    public void InATaggedDocumentTheBoxesAreArtifactsAndEmptiedElementsGo()
    {
        var fontPath = TestHelpers.FindSystemFont();
        if (fontPath == null) return;
        var font = PdfTrueTypeFont.FromFile(fontPath);
        var doc = PdfDocument.Create();
        doc.Info.Title = "Tagged";
        doc.Language = "de-AT";
        doc.UAConformance = PdfUAConformance.PdfUA1;
        using (var layout = new LayoutDocument(doc)) layout.Add(new Paragraph("Kunde Max Mustermann, Wien", font, 12));
        var form = doc.GetOrCreateForm();
        form.AppearanceFont = font;
        form.AddTextField(doc.GetPage(1), "name", new PdfRectangle(72, 200, 272, 220), "Max Mustermann").ToolTip = "Name";

        var reopened = PdfDocument.Open(doc.ToArray());
        var result = reopened.RedactText("Mustermann", options: new RedactionOptions { OverlayText = "X", OverlayFont = font });
        Assert.Equal(1, result.AnnotationsRemoved);
        var saved = PdfDocument.Open(reopened.ToArray());
        Assert.Contains("/Artifact BMC", Encoding.Latin1.GetString(saved.GetPage(1).GetContentBytes()));
        // the Form element of the removed field would be empty: PDF/UA does not allow it
        var types = new List<string>();
        var pending = new Stack<PdfObject>();
        pending.Push(saved.Catalog.GetDictionary(PdfName.Get("StructTreeRoot"))!);
        while (pending.Count > 0)
            switch (pending.Pop().Resolve())
            {
                case PdfDictionary element when element.GetName(PdfName.Type)?.Value is not ("OBJR" or "MCR"):
                    if (element.GetName(PdfName.S) is { } type) types.Add(type.Value);
                    if (element.Get(PdfName.K) is { } kids) pending.Push(kids);
                    break;
                case PdfArray array:
                    foreach (var item in array) pending.Push(item);
                    break;
            }
        Assert.Contains("P", types);
        Assert.DoesNotContain("Form", types);
        Assert.Empty(saved.CheckPdfUA());
    }

    [Fact]
    public void RedactingAPageRemovesItsThumbnailAndThePrivateDataOfApplications()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var form = new PdfFormXObject(doc, new PdfRectangle(0, 0, 200, 50));
        using (var c = form.GetCanvas()) c.DrawText("Max Mustermann", PdfStandardFont.Helvetica, 12, 0, 10);
        form.Stream[PdfName.Get("PieceInfo")] = new PdfDictionary { [PdfName.Get("Illustrator")] = new PdfDictionary { [PdfName.Get("Private")] = new PdfString("ORIGINAL-FORM") } };
        form.Stream[PdfName.Metadata] = doc.AddObject(new PdfStream(Encoding.UTF8.GetBytes("<x:xmpmeta>METADATA-FORM</x:xmpmeta>")));
        using (var c = page.GetCanvas()) c.DrawXObject(form, 72, 700);
        page.Dictionary[PdfName.Get("PieceInfo")] = new PdfDictionary { [PdfName.Get("Illustrator")] = new PdfDictionary { [PdfName.Get("Private")] = new PdfString("ORIGINAL-PAGE") } };
        page.Dictionary[PdfName.Get("Thumb")] = doc.AddObject(new PdfStream(Encoding.ASCII.GetBytes("THUMBNAIL-PAGE")));
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes(Xmp.Replace("Mustermann", "Muster", StringComparison.Ordinal).Replace("</rdf:Description>",
            "<xmp:Thumbnails><rdf:Alt><rdf:li>THUMBNAIL-XMP</rdf:li></rdf:Alt></xmp:Thumbnails></rdf:Description>", StringComparison.Ordinal)));

        var reopened = PdfDocument.Open(doc.ToArray());
        reopened.GetPage(1).Redact(new[] { new PdfRectangle(60, 690, 300, 730) });
        var saved = reopened.ToArray();
        foreach (var gone in new[] { "Mustermann", "ORIGINAL-FORM", "METADATA-FORM", "ORIGINAL-PAGE", "THUMBNAIL-PAGE", "THUMBNAIL-XMP" })
            Assert.False(Contains(saved, gone), gone);
    }
}
