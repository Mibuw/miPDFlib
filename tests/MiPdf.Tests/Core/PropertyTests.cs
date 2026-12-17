using System.Text;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using MiPdf.Filters;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;
using static MiPdf.Tests.Manipulation.DocumentTextRedactionTests;

namespace MiPdf.Tests.Core;

/// <summary>
/// Property-based tests (FsCheck): each property is checked with generated inputs - a few hundred per run, new ones
/// every run. A failure names the input (shrunk where FsCheck knows how) and the seed that generates it again. They
/// complement the mutation fuzzer (tests/MiPdf.Fuzz), which works on whole documents.
/// </summary>
public class PropertyTests
{
    // ---- generators ----

    /// <summary>Pieces of text: mostly ASCII, with control characters, Latin-1, the characters PDFDocEncoding adds,
    /// other scripts, characters outside the BMP and halves of surrogate pairs.</summary>
    private static readonly Gen<string> TextPiece = Gen.Frequency(
        (6, Gen.Choose(0x20, 0x7E).Select(Character)),
        (1, Gen.Choose(0x00, 0x1F).Select(Character)),
        (2, Gen.Choose(0x7F, 0xFF).Select(Character)),
        (2, Gen.Elements(0x2022, 0x2020, 0x2026, 0x2013, 0x2014, 0x201C, 0x20AC, 0x0152, 0x0161, 0x017D, 0x02DC, 0xFB01).Select(Character)),
        (2, Gen.Choose(0x0370, 0x9FFF).Select(Character)),
        (1, Gen.Choose(0xD800, 0xDFFF).Select(Character)),
        (1, Gen.Choose(0xE000, 0xFFFF).Select(Character)),
        (1, Gen.Elements("\U0001F600", "\U0001D11E", "\U00020000")));

    internal static readonly Gen<string> Texts = TextPiece.ListOf().Select(string.Concat);

    private static readonly Gen<byte[]> Bytes = Gen.Choose(0, 255).Select(b => (byte)b).ArrayOf();

    private static readonly Gen<PdfObject> Leaves = Gen.OneOf(
        Gen.Constant<PdfObject>(PdfNull.Instance),
        Gen.Elements<PdfObject>(PdfBoolean.True, PdfBoolean.False),
        ArbMap.Default.GeneratorFor<long>().Select(n => (PdfObject)new PdfNumber(n)),
        ArbMap.Default.GeneratorFor<double>().Where(double.IsFinite).Select(d => (PdfObject)new PdfNumber(d)),
        Texts.Select(t => (PdfObject)PdfName.Get(t)),
        Gen.Zip(Bytes, ArbMap.Default.GeneratorFor<bool>(), (b, hex) => (PdfObject)new PdfString(b, hex)),
        Gen.Zip(Gen.Choose(1, 100000), Gen.Choose(0, 65535), (n, g) => (PdfObject)new PdfReference(n, g, null)));

    private static readonly Gen<PdfObject> Objects = Gen.Sized(size => ObjectTree(Math.Min(size, 24)));

    /// <summary>Tokens of the file structure: what opening a document has to cope with.</summary>
    private static readonly string[] FileTokens =
    [
        "obj", "endobj", "stream", "endstream", "xref", "trailer", "startxref", "R", "<<", ">>", "[", "]", "(", ")",
        "<", ">", "{", "}", "\\", "#", "%", "%%EOF", "\n", "\r", " ", "f", "n", "true", "null", "0", "1", "2", "3", "-1",
        "65535", "99999999999", "0.5", "0000000000 65535 f", "1 0 obj", "2 0 obj", "3 0 obj", "4 0 obj", "1 0 R",
        "2 0 R", "3 0 R", "4 0 R", "/Type", "/Catalog", "/Pages", "/Page", "/Kids", "/Count", "/Root", "/Parent",
        "/Contents", "/Resources", "/MediaBox", "/Length", "/Filter", "/FlateDecode", "/DecodeParms", "/Predictor",
        "/Size", "/Prev", "/XRefStm", "/XRef", "/W", "/Index", "/ObjStm", "/N", "/First", "/Encrypt", "/Info",
    ];

    /// <summary>Tokens of content streams: what reading the text of a page has to cope with.</summary>
    private static readonly string[] ContentTokens =
    [
        "BT", "ET", "/F1", "/F2", "Tf", "Td", "TD", "Tm", "T*", "Tj", "TJ", "'", "\"", "Tc", "Tw", "Tz", "TL", "Ts",
        "Tr", "(Hello)", "(", ")", "\\", "<48656C6C6F>", "<", ">", "[", "]", "<<", ">>", "q", "Q", "cm", "0", "1", "12",
        "-3.5", "1000000", "-99999999999", ".", "re", "m", "l", "c", "h", "f", "S", "W", "n", "Do", "/Im1", "gs", "/GS1",
        "BI", "/W", "/H", "/BPC", "/CS", "/G", "/F", "/AHx", "ID", "EI", "BDC", "BMC", "EMC", "/Span",
        "<< /ActualText (x) >>", "d0", "d1", "sh", "rg", "RG", "k", "cs", "scn", "/Pattern", "%comment\n", "\n", " ",
        "\r", "{", "}", "true", "null",
    ];

    /// <summary>Letters and digits of WinAnsiEncoding, which the standard fonts show: the texts to redact or hide.</summary>
    private static readonly Gen<string> Secrets = Gen.Choose(8, 16)
        .SelectMany(n => Gen.Elements("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyzäöüÄÖÜßéèçñ0123456789".ToCharArray()).ArrayOf(n))
        .Select(letters => new string(letters));

    /// <summary>Text around a secret, without letters and digits, so that what is left of it cannot form the secret again.</summary>
    private static readonly Gen<string> Surroundings = Gen.Choose(0, 8)
        .SelectMany(n => Gen.Elements(" -.,:;()/+_".ToCharArray()).ArrayOf(n))
        .Select(characters => new string(characters));

    /// <summary>A secret, the text around it and the places it is put (a bit for each place of the document).</summary>
    private static readonly Gen<(string Secret, string Text, int Places)> PlacedSecrets =
        Gen.Zip(Gen.Zip(Secrets, Gen.Choose(1, (1 << 14) - 1)), Gen.Zip(Surroundings, Surroundings),
            (secret, around) => (secret.Item1, around.Item1 + secret.Item1 + around.Item2, secret.Item2));

    /// <summary>Names of the entries that text redaction and the removal of hidden information look at.</summary>
    private static readonly string[] DocumentKeys =
    [
        "Type", "Title", "First", "Last", "Next", "Prev", "Parent", "Count", "A", "S", "URI", "D", "Dest", "Nums", "Names",
        "Kids", "Limits", "EF", "F", "UF", "Desc", "EmbeddedFiles", "JavaScript", "JS", "OCGs", "ON", "OFF", "Order",
        "Name", "Subtype", "Rect", "Contents", "FT", "T", "V", "Fields", "XFA", "Popup", "AP", "N", "OC", "P", "Prefix",
        "St", "Metadata", "PieceInfo", "Private", "Thumb", "AF", "FS", "Annots", "Author", "Subj", "RC", "Perms",
        "DocMDP", "Reference", "Reason", "Location", "ContactInfo", "M", "CropBox", "MediaBox", "BBox", "Resources",
        "XObject", "Properties", "K", "Pg", "Alt", "ActualText", "E", "StructTreeRoot", "ParentTree", "Usage", "Intent",
        "Filespec", "OCG", "OCMD", "Outlines", "Widget", "Link", "Text", "FileAttachment", "Stamp", "Form", "Image",
    ];

    private static readonly string[] CatalogKeys =
    [
        "Outlines", "PageLabels", "OCProperties", "Names", "Metadata", "AcroForm", "OpenAction", "AA", "Perms", "AF",
        "PieceInfo", "StructTreeRoot", "Dests", "URI", "Lang",
    ];

    private static readonly string[] PageKeys = ["Annots", "PieceInfo", "Thumb", "Metadata", "CropBox", "AF", "AA", "StructParents", "Rotate", "Group"];

    private static readonly string[] ResourceKeys = ["XObject", "Properties", "ExtGState", "Pattern", "Shading"];

    /// <summary>Leaves of the objects put into documents: names of entries, texts with matches, references to the objects of the document.</summary>
    private static readonly Gen<PdfObject> DocumentLeaves = Gen.Frequency(
        (3, Gen.Elements(DocumentKeys).Select(name => (PdfObject)PdfName.Get(name))),
        (3, Gen.Zip(Gen.Elements("Secret", "12345", "Secret 12345", "x", "", "D:20240501", "https://example.com/12345", "app.alert(12345)"), Texts,
            (match, text) => (PdfObject)new PdfString(match + text))),
        (2, Gen.Choose(1, 8).Select(n => (PdfObject)new PdfReference(n, 0, null))),
        (2, Gen.Choose(-2, 1000).Select(n => (PdfObject)new PdfNumber(n))),
        (1, Gen.Elements<PdfObject>(PdfBoolean.True, PdfBoolean.False, PdfNull.Instance)),
        (1, Leaves));

    // ---- properties ----

    [Fact]
    public Task TextStringsDecodeToTheEncodedText() =>
        Verify(Prop.ForAll(Arb.From(Texts), text =>
            Assert.Equal(PdfString.WellFormed(text), PdfString.DecodeText(PdfString.EncodeText(text)))));

    [Fact]
    public Task StringsAreReadBackByteForByte() =>
        Verify(Prop.ForAll(Arb.From(Gen.Zip(Bytes, ArbMap.Default.GeneratorFor<bool>())), input =>
        {
            var (bytes, hex) = input;
            var parsed = Assert.IsType<PdfString>(Parse(Serialize(new PdfString(bytes, hex))));
            Assert.Equal(bytes, parsed.Bytes);
        }));

    [Fact]
    public Task IntegersAreReadBackExactly() =>
        Verify(Prop.ForAll(ArbMap.Default.ArbFor<long>(), value =>
        {
            var parsed = Assert.IsType<PdfNumber>(Parse(Serialize(new PdfNumber(value))));
            Assert.True(parsed.IsInteger);
            Assert.Equal(value, parsed.LongValue);
        }));

    [Fact]
    public Task RealsAreReadBackToSixDecimals() =>
        Verify(Prop.ForAll(ArbMap.Default.ArbFor<double>().Filter(double.IsFinite), value =>
        {
            // 6 fractional digits, and up to 15 significant digits of a double that has no more to give
            var parsed = Assert.IsType<PdfNumber>(Parse(Serialize(new PdfNumber(value))));
            double tolerance = Math.Max(1e-6, Math.Abs(value) * 1e-14);
            Assert.InRange(parsed.Value - value, -tolerance, tolerance);
        }));

    [Fact]
    public Task RealsAreReadAsTheNearestDouble()
    {
        // up to 20 digits before and 25 after the point: also more than a double holds and more than 10^22 divides exactly
        var digits = Gen.Choose(0, 9).Select(d => (char)('0' + d)).ArrayOf().Select(d => new string(d));
        var reals = Gen.Zip(Gen.Zip(Gen.Elements("", "-", "+"), digits.Where(d => d.Length <= 20)), digits.Where(d => d.Length <= 25),
            (whole, fraction) => whole.Item1 + whole.Item2 + "." + fraction);
        return Verify(Prop.ForAll(Arb.From(reals), text =>
        {
            var parsed = Assert.IsType<PdfNumber>(Parse(Encoding.ASCII.GetBytes(text)));
            // exactly, not within a tolerance (as .NET reads the text: .NET Framework's double.Parse is off for some)
            double expected = text.Trim('+', '-') == "." ? 0 : RealNumbers.Parse(text, System.Globalization.NumberStyles.Float);
            Assert.True(expected == parsed.Value, $"{text}: {parsed.Value:R}, expected {expected:R}");
        }), maxTest: 500, endSize: 30);
    }

    [Fact]
    public Task ObjectsReadBackAreWrittenTheSameWay() =>
        Verify(Prop.ForAll(Arb.From(Objects), obj =>
        {
            var written = Serialize(obj);
            var parsed = Parse(written);
            Assert.NotNull(parsed);
            Assert.Equal(Encoding.Latin1.GetString(written), Encoding.Latin1.GetString(Serialize(parsed)));
        }));

    [Fact]
    public Task FilterEncodingIsUndoneByDecoding() =>
        Verify(Prop.ForAll(Arb.From(Bytes), data =>
        {
            Assert.Equal(data, FlateFilter.Decode(FlateFilter.Encode(data)));
            Assert.Equal(data, AsciiHexFilter.Decode(AsciiHexFilter.Encode(data)));
        }));

    [Fact]
    public Task DocumentInformationSurvivesSaving() =>
        Verify(Prop.ForAll(Arb.From(Texts.Where(t => t.Length > 0)), title =>
        {
            var doc = PdfDocument.Create();
            doc.AddPage();
            doc.Info.Title = title;
            using var reopened = PdfDocument.Open(doc.ToArray());
            Assert.Equal(PdfString.WellFormed(title), reopened.Info.Title);
        }), maxTest: 100);

    [Fact]
    public Task EncryptedDocumentsOpenWithTheirPasswordsOnly()
    {
        // letters of several scripts that Unicode normalization leaves as they are, at most 40 characters: the
        // password and the wrong one (one character longer) stay below the 127 bytes AES-256 passwords are cut to
        var piece = Gen.Frequency(
            (6, Gen.Choose(0x21, 0x7E).Select(Character)),
            (2, Gen.Choose(0xC0, 0xFF).Where(c => c is not (0xD7 or 0xF7)).Select(Character)),
            (2, Gen.Choose(0x3B1, 0x3C9).Select(Character)),
            (2, Gen.Choose(0x4E00, 0x4FFF).Select(Character)),
            (1, Gen.Elements("\U0001F600", "\U0001D11E")));
        var passwords = piece.NonEmptyListOf().Select(string.Concat).Where(p => p.Length <= 40);
        return Verify(Prop.ForAll(Arb.From(passwords), password =>
        {
            var doc = PdfDocument.Create();
            doc.AddPage();
            doc.Info.Title = "secret";
            doc.Encrypt(new PdfEncryptionOptions { UserPassword = password, OwnerPassword = password + "#" });
            var bytes = doc.ToArray();
            using (var user = PdfDocument.Open(bytes, password)) Assert.Equal("secret", user.Info.Title);
            using (var owner = PdfDocument.Open(bytes, password + "#")) Assert.Equal("secret", owner.Info.Title);
            Assert.ThrowsAny<PdfException>(() => PdfDocument.Open(bytes, password + "!"));
        }), maxTest: 50);
    }

    [Fact]
    public Task OpeningAnyBytesThrowsOnlyPdfExceptions()
    {
        var endings = Gen.Elements("", "\ntrailer\n<< /Root 1 0 R /Size 5 >>\nstartxref\n0\n%%EOF\n",
            "\nxref\n0 1\n0000000000 65535 f \ntrailer\n<< /Root 1 0 R >>\nstartxref\n9\n%%EOF\n");
        var documents = Gen.Zip(Tokens(FileTokens), endings,
            (tokens, ending) => Encoding.Latin1.GetBytes("%PDF-1.7\n" + string.Join(" ", tokens) + ending));
        return Verify(Prop.ForAll(Arb.From(documents), data =>
        {
            try
            {
                using var doc = PdfDocument.Open(data);
                foreach (var page in doc.Pages.Take(3)) page.ExtractText();
            }
            catch (PdfException)
            {
            }
        }), maxTest: 300, endSize: 400);
    }

    [Fact]
    public Task ReadingTheTextOfAnyPageThrowsOnlyPdfExceptions()
    {
        var operators = Tokens(ContentTokens).Select(tokens => Encoding.Latin1.GetBytes(string.Join(" ", tokens)));
        var filters = new[] { "/FlateDecode", "/LZWDecode", "/ASCII85Decode", "/ASCIIHexDecode", "/RunLengthDecode", "/DCTDecode" };
        var streams = Gen.OneOf(
            operators.Select(content => ("", content)),
            operators.Select(content => (" /Filter /FlateDecode", FlateFilter.Encode(content))),
            operators.Select(content => (" /Filter [/ASCIIHexDecode /FlateDecode]", AsciiHexFilter.Encode(FlateFilter.Encode(content)))),
            Gen.Zip(Gen.Elements(filters), Bytes, (filter, data) => (" /Filter " + filter, data)),
            Gen.Zip(Bytes, Gen.Elements(1, 2, 10, 12, 15), (data, predictor) =>
                ($" /Filter /FlateDecode /DecodeParms << /Predictor {predictor} /Columns 3 /Colors 2 >>", FlateFilter.Encode(data))));
        return Verify(Prop.ForAll(Arb.From(streams), stream =>
        {
            try
            {
                using var doc = PdfDocument.Open(OnePage(stream.Item1, stream.Item2));
                doc.GetPage(1).ExtractText();
            }
            catch (PdfException)
            {
            }
        }), maxTest: 300, endSize: 1000);
    }

    [Fact]
    public Task RedactedTextIsLeftNowhereInTheFile() =>
        Verify(Prop.ForAll(Arb.From(PlacedSecrets), input =>
        {
            var doc = PdfDocument.Open(DocumentWithText(input.Text, input.Places));
            var result = doc.RedactText(input.Secret);
            Assert.True(result.GlyphsRemoved + result.AnnotationsRemoved + result.DocumentTextsRedacted + result.AttachmentsRemoved > 0);
            var saved = doc.ToArray();
            Assert.False(Contains(saved, input.Secret), $"'{input.Secret}' is still in the file (places {input.Places})");
            Assert.Contains(Kept, PdfDocument.Open(saved).GetPage(1).ExtractText());
        }), maxTest: 100);

    [Fact]
    public Task HiddenInformationIsLeftNowhereInTheFile() =>
        Verify(Prop.ForAll(Arb.From(PlacedSecrets), input =>
        {
            var doc = PdfDocument.Open(DocumentWithHiddenText(input.Text, input.Places));
            var removed = doc.RemoveHiddenInformation();
            for (int place = 0; place < HiddenPlaces.Length; place++)
                if ((input.Places & (1 << place)) != 0) Assert.Contains(HiddenPlaces[place], removed);
            var saved = doc.ToArray();
            Assert.False(Contains(saved, input.Secret), $"'{input.Secret}' is still in the file (places {input.Places})");
            Assert.Contains(Kept, PdfDocument.Open(saved).GetPage(1).ExtractText());
        }), maxTest: 100);

    [Fact]
    public Task RedactingAndRemovingHiddenInformationThrowOnlyPdfExceptions()
    {
        var tree = Gen.Sized(size => DocumentTree(Math.Min(size, 16)));
        Gen<string> RandomEntries(string[] keys) => Gen.Choose(0, 6)
            .SelectMany(n => Gen.Zip(Gen.Elements(keys), tree).ListOf(n))
            .Select(entries => string.Concat(entries.Select(e => $" /{e.Item1} {Write(e.Item2)}")));
        var streamData = Gen.OneOf(
            Gen.Constant(Encoding.UTF8.GetBytes(XmpWithCreator("Secret 12345"))),
            Tokens(ContentTokens).Select(tokens => Encoding.Latin1.GetBytes(string.Join(" ", tokens))),
            Bytes);
        var documents =
            from catalog in RandomEntries(CatalogKeys)
            from page in RandomEntries(PageKeys)
            from resources in RandomEntries(ResourceKeys)
            from info in RandomEntries(DocumentKeys.Concat(["Author", "Keywords", "Producer", "CreationDate", "ModDate"]).ToArray())
            from seventh in tree
            from eighth in tree
            from stream in Gen.Elements(true, false)
            from data in streamData
            select Document(
            [
                ($"<< /Type /Catalog /Pages 2 0 R{catalog} >>", null),
                ("<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null),
                ($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >>{resources} >>{page} >>", null),
                ("", Encoding.Latin1.GetBytes("BT /F1 12 Tf 20 200 Td (Secret 12345 stays) Tj ET")),
                ("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", null),
                ($"<<{info} >>", null),
                (Write(seventh), null),
                stream && eighth is PdfDictionary dictionary ? (Entries(dictionary), data) : (Write(eighth), null),
            ], "/Info 6 0 R");
        return Verify(Prop.ForAll(Arb.From(documents), data =>
        {
            Survives(data, doc => doc.RedactText(new Regex("[0-9]{3,}|Secret")));
            Survives(data, doc => doc.RemoveHiddenInformation());
        }), maxTest: 200, endSize: 30);

        static void Survives(byte[] data, Action<PdfDocument> change)
        {
            byte[] saved;
            try
            {
                using var doc = PdfDocument.Open(data);
                change(doc);
                saved = doc.ToArray();
            }
            catch (PdfException)
            {
                return;
            }
            // what was saved opens again
            using var again = PdfDocument.Open(saved);
            try
            {
                foreach (var page in again.Pages.Take(3)) page.ExtractText();
            }
            catch (PdfException)
            {
            }
        }
    }

    // ---- documents for the properties of redaction ----

    /// <summary>Text on the page that neither redaction nor the removal of hidden information may touch.</summary>
    private const string Kept = "Stays on the page";

    /// <summary>A document with the text at the places the bits of <paramref name="places"/> choose.</summary>
    private static byte[] DocumentWithText(string text, int places)
    {
        bool Has(int place) => (places & (1 << place)) != 0;
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var c = page.GetCanvas())
        {
            c.DrawText(Kept, PdfStandardFont.Helvetica, 12, 72, 600);
            if (Has(0)) c.DrawText(text, PdfStandardFont.Helvetica, 12, 72, 700);
        }
        if (Has(1)) doc.Info.Title = text;
        if (Has(2)) doc.Info.Author = text;
        if (Has(3)) doc.Info.Subject = text;
        if (Has(4)) doc.Info.Set(PdfName.Get("Customer"), text);
        if (Has(5)) doc.SetXmpMetadata(Encoding.UTF8.GetBytes(XmpWithCreator(text)));
        if (Has(6)) doc.Outlines.AddChild(text, page);
        if (Has(7))
            doc.Outlines.AddChild("Link", page).Dictionary[PdfName.Get("A")] =
                new PdfDictionary { [PdfName.S] = PdfName.Get("URI"), [PdfName.URI] = new PdfString("https://example.com/" + text) };
        if (Has(8)) doc.PageLabels.Add(1, PdfPageLabelStyle.Decimal, text);
        if (Has(9)) doc.AddLayer(text);
        if (Has(10)) page.AddLink(new PdfRectangle(400, 100, 500, 120), "https://example.com/" + text);
        if (Has(11)) doc.AddAttachment(text + ".txt", "data"u8.ToArray(), "text/plain");
        if (Has(12)) doc.AddAttachment("data.txt", "data"u8.ToArray(), "text/plain", description: text);
        if (Has(13)) page.AddTextNote(300, 300, text);
        return doc.ToArray();
    }

    /// <summary>What <see cref="PdfDocument.RemoveHiddenInformation"/> reports for each place of <see cref="DocumentWithHiddenText"/>.</summary>
    private static readonly string[] HiddenPlaces =
    [
        "document information", "document information", "XMP metadata", "XMP metadata of objects", "embedded files", "embedded files",
        "FileAttachment annotation", "JavaScript", "hidden layers", "hidden annotations", "cropped content", "private application data",
        "thumbnails", "hidden annotations",
    ];

    /// <summary>A document with the text at places that the pages do not show, chosen by the bits of <paramref name="places"/>.</summary>
    private static byte[] DocumentWithHiddenText(string text, int places)
    {
        bool Has(int place) => (places & (1 << place)) != 0;
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 600, 800));
        if (Has(10)) page.CropBox = new PdfRectangle(100, 100, 500, 700);
        var hidden = Has(8) ? doc.AddLayer("Draft", visible: false) : null;
        using (var c = page.GetCanvas())
        {
            c.DrawText(Kept, PdfStandardFont.Helvetica, 12, 150, 400);
            if (Has(10)) c.DrawText(text, PdfStandardFont.Helvetica, 12, 10, 300);
            if (hidden != null)
            {
                c.BeginLayer(hidden);
                c.DrawText(text, PdfStandardFont.Helvetica, 12, 150, 500);
                c.EndLayer();
            }
        }
        if (Has(0)) doc.Info.Author = text;
        if (Has(1)) doc.Info.Set(PdfName.Get("Company"), text);
        if (Has(2)) doc.SetXmpMetadata(Encoding.UTF8.GetBytes(XmpWithCreator(text)));
        if (Has(3)) page.Dictionary[PdfName.Metadata] = doc.AddObject(new PdfStream(Encoding.UTF8.GetBytes(XmpWithCreator(text))));
        if (Has(4) || Has(5)) doc.AddAttachment(Has(5) ? text + ".txt" : "data.txt", Encoding.UTF8.GetBytes(Has(4) ? text : "data"), "text/plain");
        if (Has(6)) page.AddFileAttachmentAnnotation(100, 700, "note.txt", Encoding.UTF8.GetBytes(text));
        if (Has(7))
            doc.Catalog[PdfName.Get("OpenAction")] =
                new PdfDictionary { [PdfName.S] = PdfName.Get("JavaScript"), [PdfName.Get("JS")] = new PdfString("app.alert('" + text + "')") };
        if (Has(9)) page.AddTextNote(300, 300, text).Dictionary.Set(PdfName.F, 2);
        if (Has(11))
            page.Dictionary[PdfName.Get("PieceInfo")] =
                new PdfDictionary { [PdfName.Get("Editor")] = new PdfDictionary { [PdfName.Get("Private")] = new PdfString(text) } };
        if (Has(12)) page.Dictionary[PdfName.Get("Thumb")] = doc.AddObject(new PdfStream(Encoding.UTF8.GetBytes(text)));
        if (Has(13)) doc.GetOrCreateForm().AddTextField(page, "hidden", new PdfRectangle(300, 150, 450, 170), text).Widgets.Single().IsHidden = true;
        return doc.ToArray();
    }

    private static string XmpWithCreator(string creator) => $"""
        <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/">
        <dc:creator><rdf:Seq><rdf:li>{creator}</rdf:li></rdf:Seq></dc:creator>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        <?xpacket end="w"?>
        """;

    // ---- helpers ----

    /// <summary>
    /// Checks the property with <paramref name="maxTest"/> inputs that grow up to <paramref name="endSize"/> (about the
    /// length of the lists); a run that takes more than a minute (times MIPDF_TEST_TIME_SCALE) counts as a hang.
    /// MIPDF_PROPERTY_REPLAY="seed,gamma,size" (as a failure prints it after "Replay directly at failing step with")
    /// checks the failing input again.
    /// </summary>
    internal static async Task Verify(Property property, int maxTest = 200, int endSize = 100)
    {
        var config = Config.QuickThrowOnFailure.WithMaxTest(maxTest).WithEndSize(endSize);
        if (Environment.GetEnvironmentVariable("MIPDF_PROPERTY_REPLAY") is { Length: > 0 } replay)
        {
            var parts = replay.Trim('(', ')', ' ').Split(',').Select(p => ulong.Parse(p.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            config = parts.Length == 3 ? config.WithReplay(parts[0], parts[1], (int)parts[2]).WithMaxTest(1) : config.WithReplay(parts[0], parts[1]);
        }
        var run = Task.Run(() => Check.One(config, property));
        var limit = TestHelpers.Seconds(60);
        if (await Task.WhenAny(run, Task.Delay(limit)) != run)
            Assert.Fail($"The property did not finish within {limit.TotalSeconds:0} seconds ({maxTest} inputs).");
        await run;
    }

    private static string Character(int code) => ((char)code).ToString();

    /// <summary>Lists of tokens from the vocabulary, joined by the properties with spaces.</summary>
    private static Gen<string[]> Tokens(string[] vocabulary) => Gen.Elements(vocabulary).ArrayOf();

    private static Gen<PdfObject> ObjectTree(int size) => size <= 1
        ? Leaves
        : Gen.Frequency(
            (3, Leaves),
            (1, Gen.Choose(0, 4).SelectMany(count => ObjectTree(size / 2).ListOf(count))
                .Select(items => (PdfObject)new PdfArray(items))),
            // without null values: such an entry is the same as no entry (ISO 32000-2, 7.3.7) and is not read back
            (1, Gen.Choose(0, 4).SelectMany(count => Gen.Zip(Texts, ObjectTree(size / 2).Where(v => v is not PdfNull)).ListOf(count))
                .Select(entries =>
                {
                    var dict = new PdfDictionary();
                    foreach (var (key, value) in entries) dict.Set(PdfName.Get(key), value);
                    return (PdfObject)dict;
                })));

    /// <summary>Objects as <see cref="ObjectTree"/> makes them, from the leaves of <see cref="DocumentLeaves"/> and with names of entries as keys.</summary>
    private static Gen<PdfObject> DocumentTree(int size) => size <= 1
        ? DocumentLeaves
        : Gen.Frequency(
            (2, DocumentLeaves),
            (1, Gen.Choose(0, 5).SelectMany(count => DocumentTree(size / 2).ListOf(count))
                .Select(items => (PdfObject)new PdfArray(items))),
            (2, Gen.Choose(0, 5).SelectMany(count => Gen.Zip(Gen.Elements(DocumentKeys), DocumentTree(size / 2)).ListOf(count))
                .Select(entries =>
                {
                    var dict = new PdfDictionary();
                    foreach (var (key, value) in entries) dict.Set(PdfName.Get(key), value);
                    return (PdfObject)dict;
                })));

    private static string Write(PdfObject obj) => Encoding.Latin1.GetString(Serialize(obj));

    private static byte[] Serialize(PdfObject obj)
    {
        using var ms = new MemoryStream();
        new PdfObjectSerializer().Write(obj, new PdfOutput(ms));
        return ms.ToArray();
    }

    private static PdfObject? Parse(byte[] data) => new PdfObjectParser(new PdfLexer(data)).ParseObject();

    /// <summary>A one-page document whose content stream has the given data and dictionary entries.</summary>
    private static byte[] OnePage(string streamEntries, byte[] content) => Document(
    [
        ("<< /Type /Catalog /Pages 2 0 R >>", null),
        ("<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null),
        ("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>", null),
        (streamEntries, content),
        ("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", null),
    ]);

    /// <summary>
    /// A document of the objects 1, 2, ... with a cross-reference table; object 1 is the catalog. An object with data is
    /// a stream whose dictionary has the given entries and its length.
    /// </summary>
    private static byte[] Document(IReadOnlyList<(string Text, byte[]? Data)> objects, string trailerEntries = "")
    {
        using var ms = new MemoryStream();
        void Write(string text) => ms.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.7\n");
        var offsets = new long[objects.Count];
        for (int i = 0; i < objects.Count; i++)
        {
            offsets[i] = ms.Position;
            Write($"{i + 1} 0 obj\n");
            if (objects[i] is (var text, null)) Write(text);
            else
            {
                var (entries, data) = objects[i];
                Write($"<< /Length {data!.Length}{entries} >>\nstream\n");
                ms.Write(data);
                Write("\nendstream");
            }
            Write("\nendobj\n");
        }
        long xref = ms.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailerEntries}>>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    /// <summary>The entries of a dictionary as they are written inside it.</summary>
    private static string Entries(PdfDictionary dictionary)
    {
        var text = new StringBuilder();
        foreach (var (key, value) in dictionary) text.Append(' ').Append(Write(key)).Append(' ').Append(Write(value));
        return text.ToString();
    }
}
