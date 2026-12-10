using System.Text;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.Redaction;
using MiPdf.Rendering;
using static MiPdf.Tests.Manipulation.DocumentTextRedactionTests;

namespace MiPdf.Tests.Manipulation;

public class HiddenInformationTests
{
    private const string Xmp = """
        <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:xmp="http://ns.adobe.com/xap/1.0/"
          xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/" xmlns:stEvt="http://ns.adobe.com/xap/1.0/sType/ResourceEvent#"
          xmlns:pdf="http://ns.adobe.com/pdf/1.3/" xmp:CreatorTool="WORD-PROCESSOR" xmpMM:DocumentID="uuid:DOCUMENT-ID">
        <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Bericht</rdf:li></rdf:Alt></dc:title>
        <dc:creator><rdf:Seq><rdf:li>AUTHOR-NAME</rdf:li></rdf:Seq></dc:creator>
        <xmp:CreateDate>2024-05-01T10:00:00+02:00</xmp:CreateDate>
        <xmpMM:History><rdf:Seq><rdf:li stEvt:action="saved" stEvt:softwareAgent="EDITING-HISTORY"/></rdf:Seq></xmpMM:History>
        <xmp:Thumbnails><rdf:Alt><rdf:li>THUMBNAIL-XMP</rdf:li></rdf:Alt></xmp:Thumbnails>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        <?xpacket end="w"?>
        """;

    [Fact]
    public void MetadataIsRemovedExceptTheTitleAndTheDates()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var c = page.GetCanvas()) c.DrawText("Inhalt", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.Info.Title = "Bericht";
        doc.Info.Author = "AUTHOR-NAME";
        doc.Info.Creator = "WORD-PROCESSOR";
        doc.Info.Keywords = "KEYWORDS";
        doc.Info.Set(PdfName.Get("Company"), "COMPANY-NAME");
        doc.Info.CreationDate = new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.FromHours(2));
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes(Xmp));
        page.Dictionary[PdfName.Metadata] = doc.AddObject(new PdfStream(Encoding.UTF8.GetBytes(Xmp.Replace("AUTHOR-NAME", "PAGE-AUTHOR", StringComparison.Ordinal))));
        var image = PdfImage.FromPixels(2, 2, new byte[12], 3);
        using (var c = page.GetCanvas()) c.DrawImage(image, 72, 500, 20, 20);

        var reopened = PdfDocument.Open(doc.ToArray());
        var removed = reopened.RemoveHiddenInformation();
        Assert.Equal(new[] { "XMP metadata", "XMP metadata of objects", "document information", "thumbnails" }, removed);
        var saved = reopened.ToArray();
        foreach (var gone in new[] { "AUTHOR-NAME", "PAGE-AUTHOR", "WORD-PROCESSOR", "KEYWORDS", "COMPANY-NAME", "DOCUMENT-ID", "EDITING-HISTORY", "THUMBNAIL-XMP" })
            Assert.False(Contains(saved, gone), gone);

        var result = PdfDocument.Open(saved);
        Assert.Equal("Bericht", result.Info.Title);
        Assert.Equal(2024, result.Info.CreationDate!.Value.Year);
        var xmp = Encoding.UTF8.GetString(result.GetXmpMetadata()!);
        Assert.Contains("Bericht", xmp);
        Assert.Contains("<xmp:CreateDate>2024-05-01T10:00:00+02:00</xmp:CreateDate>", xmp);
        Assert.Null(result.GetPage(1).Dictionary.Get(PdfName.Metadata));
    }

    [Fact]
    public void TheIdentificationOfStandardsStays()
    {
        var doc = PdfDocument.Create();
        doc.Conformance = PdfAConformance.PdfA3B;
        doc.Info.Title = "Rechnung";
        doc.Info.Author = "AUTHOR-NAME";
        var page = doc.AddPage();
        var font = PdfTrueTypeFont.FromFile(TestHelpers.FindSystemFont() ?? throw new InvalidOperationException("no font"));
        using (var c = page.GetCanvas()) c.DrawText("Rechnung", font, 12, 72, 700);
        MiPdf.Invoicing.FacturX.Attach(doc, Encoding.UTF8.GetBytes("<rsm:CrossIndustryInvoice xmlns:rsm=\"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100\"/>"), MiPdf.Invoicing.FacturXProfile.EN16931);
        var pdf = doc.ToArray();

        // with the invoice the Factur-X identification stays, without it it goes
        var keep = PdfDocument.Open(pdf);
        keep.RemoveHiddenInformation(new HiddenInformationOptions { RemoveAttachments = false });
        var kept = PdfDocument.Open(keep.ToArray());
        Assert.Equal(new PdfAIdentification(3, "B"), kept.GetPdfAIdentification());
        Assert.Contains(MiPdf.Invoicing.FacturX.NamespaceUri, Encoding.UTF8.GetString(kept.GetXmpMetadata()!));
        Assert.Equal("Rechnung", kept.Info.Title);
        Assert.Null(kept.Info.Author);
        Assert.Empty(PdfAChecker.Check(kept, PdfAConformance.PdfA3B));

        var all = PdfDocument.Open(pdf);
        Assert.Contains("embedded files", all.RemoveHiddenInformation());
        var cleaned = PdfDocument.Open(all.ToArray());
        Assert.Empty(cleaned.Attachments);
        Assert.Equal(new PdfAIdentification(3, "B"), cleaned.GetPdfAIdentification());
        Assert.DoesNotContain(MiPdf.Invoicing.FacturX.NamespaceUri, Encoding.UTF8.GetString(cleaned.GetXmpMetadata()!));
        Assert.Empty(PdfAChecker.Check(cleaned, PdfAConformance.PdfA3B));
    }

    [Fact]
    public void PdfA4fWithoutItsEmbeddedFilesBecomesPdfA4()
    {
        var doc = PdfDocument.Create();
        doc.Conformance = PdfAConformance.PdfA4F;
        doc.Info.Title = "Daten";
        doc.AddPage();
        doc.AddAttachment("daten.csv", Encoding.UTF8.GetBytes("a,b\n1,2\n"), "text/csv", relationship: AttachmentRelationship.Data);
        var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal(new PdfAIdentification(4, "F"), reopened.GetPdfAIdentification());
        reopened.RemoveHiddenInformation();
        Assert.Equal(new PdfAIdentification(4, ""), PdfDocument.Open(reopened.ToArray()).GetPdfAIdentification());
    }

    [Fact]
    public void TheContentOfHiddenLayersAndHiddenAnnotationsIsRemoved()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var draft = doc.AddLayer("Entwurf", visible: false);
        var final = doc.AddLayer("Final");
        var form = new PdfFormXObject(doc, new PdfRectangle(0, 0, 100, 20));
        using (var c = form.GetCanvas()) c.DrawText("FORM-HIDDEN", PdfStandardFont.Helvetica, 10, 0, 5);
        using (var c = page.GetCanvas())
        {
            c.BeginLayer(draft);
            c.DrawText("TEXT-HIDDEN", PdfStandardFont.Helvetica, 12, 72, 700);
            c.DrawImage(PdfImage.FromPixels(2, 2, Enumerable.Repeat((byte)50, 12).ToArray(), 3), 72, 500, 50, 50);
            c.SetFillColor(PdfColor.Red).Rectangle(200, 500, 50, 50).Fill();
            c.DrawXObject(form, 72, 650);
            c.EndLayer();
            c.BeginLayer(final);
            c.DrawText("Sichtbar", PdfStandardFont.Helvetica, 12, 72, 680);
            c.EndLayer();
            c.DrawText("Ohne Ebene", PdfStandardFont.Helvetica, 12, 72, 660);
        }
        page.AddStamp(new PdfRectangle(300, 600, 500, 650), "STAMP-HIDDEN").Layer = draft;
        page.AddTextNote(300, 300, "NOTE-HIDDEN").Dictionary.Set(PdfName.F, 2);
        page.AddTextNote(300, 200, "Sichtbare Notiz");
        var acroForm = doc.GetOrCreateForm();
        acroForm.AddTextField(page, "geheim", new PdfRectangle(300, 100, 450, 120), "FIELD-HIDDEN").Widgets.Single().IsHidden = true;
        acroForm.AddTextField(page, "offen", new PdfRectangle(300, 140, 450, 160), "Offen");

        var original = PdfDocument.Open(doc.ToArray());
        var before = PdfRenderer.Render(original.GetPage(1)).Rgba;
        var position = original.GetPage(1).FindText("Sichtbar").Single();
        var removed = original.RemoveHiddenInformation();
        Assert.Contains("hidden layers", removed);
        Assert.Contains("hidden annotations", removed);
        var saved = original.ToArray();
        foreach (var gone in new[] { "TEXT-HIDDEN", "FORM-HIDDEN", "STAMP-HIDDEN", "NOTE-HIDDEN", "FIELD-HIDDEN" })
            Assert.False(Contains(saved, gone), gone);

        var result = PdfDocument.Open(saved);
        var resultPage = result.GetPage(1);
        // the page looks as it did, the visible text is where it was
        Assert.True(PdfRenderer.Render(resultPage).Rgba.AsSpan().SequenceEqual(before));
        Assert.Equal(position.Left, resultPage.FindText("Sichtbar").Single().Left, 3);
        Assert.Contains("Ohne Ebene", resultPage.ExtractText());
        Assert.Equal("offen", Assert.Single(result.GetForm()!.Fields).FullName);
        Assert.Equal(2, resultPage.Annotations.Count); // the visible note and the visible field
        Assert.Empty(resultPage.Resources!.GetDictionary(PdfName.XObject)?.Keys ?? Enumerable.Empty<PdfName>());
    }

    [Fact]
    public void ContentOutsideTheCropBoxIsRemoved()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 600, 800));
        page.CropBox = new PdfRectangle(100, 100, 500, 700);
        var outsideImage = PdfImage.FromPixels(2, 2, Enumerable.Repeat((byte)10, 12).ToArray(), 3);
        var edgeImage = PdfImage.FromPixels(2, 2, Enumerable.Repeat((byte)90, 12).ToArray(), 3);
        using (var c = page.GetCanvas())
        {
            c.DrawText("OUTSIDE", PdfStandardFont.Helvetica, 12, 10, 400);
            c.DrawText("Innen", PdfStandardFont.Helvetica, 12, 150, 400);
            c.DrawText("Rand", PdfStandardFont.Helvetica, 12, 95, 300); // across the edge: stays
            c.DrawImage(outsideImage, 10, 600, 50, 50);
            c.DrawImage(edgeImage, 80, 200, 50, 50);
            c.SetFillColor(PdfColor.Blue).Rectangle(20, 100, 30, 30).Fill();
        }
        page.AddLink(new PdfRectangle(10, 750, 60, 770), "https://example.com/outside");
        page.AddLink(new PdfRectangle(150, 600, 200, 620), "https://example.com/inside");

        var original = PdfDocument.Open(doc.ToArray());
        var before = PdfRenderer.Render(original.GetPage(1)).Rgba;
        var edge = original.GetPage(1).Resources!.GetDictionary(PdfName.XObject)!.Keys.Select(k => original.GetPage(1).Resources!.GetDictionary(PdfName.XObject)![k])
            .OfType<PdfReference>().Select(r => r.ObjectNumber).ToList();
        Assert.Equal(new[] { "cropped content" }, original.RemoveHiddenInformation(new HiddenInformationOptions { RemoveMetadata = false }));
        var saved = original.ToArray();
        Assert.False(Contains(saved, "OUTSIDE"));

        var result = PdfDocument.Open(saved).GetPage(1);
        Assert.True(PdfRenderer.Render(result).Rgba.AsSpan().SequenceEqual(before));
        var text = result.ExtractText();
        Assert.Contains("Innen", text);
        Assert.Contains("Rand", text);
        // the image outside is gone, the one across the edge is kept as it was
        var images = result.Resources!.GetDictionary(PdfName.XObject)!;
        Assert.Single(images.Keys);
        Assert.Equal("https://example.com/inside", Assert.Single(result.Annotations).Dictionary.GetDictionary(PdfName.Get("A"))!.GetText(PdfName.URI));
        Assert.Equal(90, images.GetStream(images.Keys.Single())!.GetBytes()[0]);
    }

    [Fact]
    public void PrivateDataThumbnailsAndEmbeddedFilesAreRemoved()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        page.Dictionary[PdfName.Get("PieceInfo")] = new PdfDictionary { [PdfName.Get("Illustrator")] = new PdfDictionary { [PdfName.Get("Private")] = new PdfString("ORIGINAL-PAGE") } };
        page.Dictionary[PdfName.Get("Thumb")] = doc.AddObject(new PdfStream(Encoding.ASCII.GetBytes("THUMBNAIL-PAGE")));
        doc.Catalog[PdfName.Get("PieceInfo")] = new PdfDictionary { [PdfName.Get("Tool")] = new PdfDictionary { [PdfName.Get("Private")] = new PdfString("ORIGINAL-DOCUMENT") } };
        doc.AddAttachment("anlage.txt", Encoding.ASCII.GetBytes("ATTACHMENT-1"));
        // a file attachment annotation with a pop-up, which refers to it
        var annotation = page.AddFileAttachmentAnnotation(100, 700, "notiz.txt", Encoding.ASCII.GetBytes("ATTACHMENT-2"));
        var popup = page.AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = PdfName.Get("Popup"),
            [PdfName.Rect] = PdfArray.FromRectangle(new PdfRectangle(120, 600, 300, 700)),
            [PdfName.Parent] = doc.GetReference(annotation.Dictionary)!,
        });
        annotation.Dictionary[PdfName.Get("Popup")] = doc.GetReference(popup.Dictionary)!;

        var reopened = PdfDocument.Open(doc.ToArray());
        var removed = reopened.RemoveHiddenInformation(new HiddenInformationOptions { RemoveMetadata = false });
        Assert.Equal(new[] { "FileAttachment annotation", "embedded files", "private application data", "thumbnails" }, removed);
        var saved = reopened.ToArray();
        foreach (var gone in new[] { "ORIGINAL-PAGE", "THUMBNAIL-PAGE", "ORIGINAL-DOCUMENT", "ATTACHMENT-1", "ATTACHMENT-2" })
            Assert.False(Contains(saved, gone), gone);
        Assert.Empty(PdfDocument.Open(saved).GetPage(1).Annotations);
    }

    [Fact]
    public void TextRedactionRemovesTextInHiddenLayersWithoutABox()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var draft = doc.AddLayer("Entwurf", visible: false);
        using (var c = page.GetCanvas())
        {
            c.DrawText("Mustermann", PdfStandardFont.Helvetica, 12, 72, 700);
            c.BeginLayer(draft);
            c.DrawText("Mustermann", PdfStandardFont.Helvetica, 12, 72, 600);
            c.DrawText("Mustermann", PdfStandardFont.Helvetica, 12, 72, 500);
            c.EndLayer();
            c.DrawText("Mustermann", PdfStandardFont.Helvetica, 12, 72, 502); // visible text over the hidden one
        }
        var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal(40, reopened.RedactText("Mustermann").GlyphsRemoved);
        var saved = reopened.ToArray();
        Assert.False(Contains(saved, "Mustermann"));

        // boxes where the text could be seen, none where only the hidden layer had it: it would show where that was
        var result = PdfDocument.Open(saved).GetPage(1);
        var image = PdfRenderer.Render(result, new PdfRenderOptions { Dpi = 72 });
        bool Black(double y) => image.Rgba[(((int)(result.Height - y) * image.Width) + 100) * 4] < 64;
        Assert.True(Black(704));
        Assert.False(Black(604));
        Assert.True(Black(505));
    }

    [Fact]
    public void PrivateDataAndThumbnailsOfAPageWithHiddenContentAreReported()
    {
        // removing the hidden layer rewrites the page, which drops its private data and thumbnail on the way
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var draft = doc.AddLayer("Entwurf", visible: false);
        using (var c = page.GetCanvas())
        {
            c.BeginLayer(draft);
            c.DrawText("TEXT-HIDDEN", PdfStandardFont.Helvetica, 12, 72, 700);
            c.EndLayer();
        }
        page.Dictionary[PdfName.Get("PieceInfo")] = new PdfDictionary { [PdfName.Get("Editor")] = new PdfDictionary { [PdfName.Get("Private")] = new PdfString("ORIGINAL-PAGE") } };
        page.Dictionary[PdfName.Get("Thumb")] = doc.AddObject(new PdfStream(Encoding.ASCII.GetBytes("THUMBNAIL-PAGE")));

        var reopened = PdfDocument.Open(doc.ToArray());
        var removed = reopened.RemoveHiddenInformation(new HiddenInformationOptions { RemoveMetadata = false });
        Assert.Equal(new[] { "hidden layers", "private application data", "thumbnails" }, removed);
        var saved = reopened.ToArray();
        foreach (var gone in new[] { "TEXT-HIDDEN", "ORIGINAL-PAGE", "THUMBNAIL-PAGE" }) Assert.False(Contains(saved, gone), gone);
    }

    [Fact]
    public void RemovingActiveContentWithEmbeddedFilesRemovesThePopUpsOfFileAttachments()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var annotation = page.AddFileAttachmentAnnotation(100, 700, "notiz.txt", Encoding.ASCII.GetBytes("ATTACHMENT-2"));
        var popup = page.AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = PdfName.Get("Popup"),
            [PdfName.Rect] = PdfArray.FromRectangle(new PdfRectangle(120, 600, 300, 700)),
            [PdfName.Parent] = doc.GetReference(annotation.Dictionary)!,
        });
        annotation.Dictionary[PdfName.Get("Popup")] = doc.GetReference(popup.Dictionary)!;
        var reopened = PdfDocument.Open(doc.ToArray());
        reopened.RemoveActiveContent(removeEmbeddedFiles: true);
        Assert.False(Contains(reopened.ToArray(), "ATTACHMENT-2"));
    }

    [Fact]
    public void TheDocumentMustBeSavedCompletely()
    {
        var doc = PdfDocument.Open(CreateSimple());
        Assert.Equal(new[] { "document information" }, doc.RemoveHiddenInformation()); // the producer
        Assert.Throws<PdfException>(() => doc.ToArray(new PdfSaveOptions { Incremental = true }));
    }

    [Fact]
    public void NothingIsRemovedWhenEverythingIsSwitchedOff()
    {
        var doc = PdfDocument.Open(CreateSimple(withMetadata: true));
        var options = new HiddenInformationOptions
        {
            RemoveMetadata = false, RemoveAttachments = false, RemoveActiveContent = false, RemoveHiddenContent = false,
            RemoveCroppedContent = false, RemovePrivateData = false, RemoveThumbnails = false,
        };
        Assert.Empty(doc.RemoveHiddenInformation(options));
        var saved = PdfDocument.Open(doc.ToArray());
        Assert.Equal("AUTHOR-NAME", saved.Info.Author);
        Assert.Contains("THUMBNAIL-XMP", Encoding.UTF8.GetString(saved.GetXmpMetadata()!));
    }

    private static byte[] CreateSimple(bool withMetadata = false)
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var c = page.GetCanvas()) c.DrawText("Inhalt", PdfStandardFont.Helvetica, 12, 72, 700);
        if (withMetadata)
        {
            doc.Info.Author = "AUTHOR-NAME";
            doc.AddAttachment("anlage.txt", Encoding.ASCII.GetBytes("ATTACHMENT-1"));
            doc.SetXmpMetadata(Encoding.UTF8.GetBytes(Xmp));
        }
        return doc.ToArray(new PdfSaveOptions { UpdateProducer = false });
    }
}
