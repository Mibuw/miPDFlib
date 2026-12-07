using System.Text;
using FsCheck;
using FsCheck.Fluent;
using MiPdf.Filters;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;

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

    private static readonly Gen<string> Texts = TextPiece.ListOf().Select(string.Concat);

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

    // ---- helpers ----

    /// <summary>
    /// Checks the property with <paramref name="maxTest"/> inputs that grow up to <paramref name="endSize"/> (about the
    /// length of the lists); a run that takes more than a minute counts as a hang.
    /// </summary>
    private static async Task Verify(Property property, int maxTest = 200, int endSize = 100)
    {
        var config = Config.QuickThrowOnFailure.WithMaxTest(maxTest).WithEndSize(endSize);
        var run = Task.Run(() => Check.One(config, property));
        if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromMinutes(1))) != run)
            Assert.Fail($"The property did not finish within a minute ({maxTest} inputs).");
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

    private static byte[] Serialize(PdfObject obj)
    {
        using var ms = new MemoryStream();
        new PdfObjectSerializer().Write(obj, new PdfOutput(ms));
        return ms.ToArray();
    }

    private static PdfObject? Parse(byte[] data) => new PdfObjectParser(new PdfLexer(data)).ParseObject();

    /// <summary>A one-page document whose content stream has the given data and dictionary entries.</summary>
    private static byte[] OnePage(string streamEntries, byte[] content)
    {
        string?[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            null,
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];
        using var ms = new MemoryStream();
        void Write(string text) => ms.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.7\n");
        var offsets = new long[objects.Length];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets[i] = ms.Position;
            Write($"{i + 1} 0 obj\n");
            if (objects[i] is { } text) Write(text);
            else
            {
                Write($"<< /Length {content.Length}{streamEntries} >>\nstream\n");
                ms.Write(content);
                Write("\nendstream");
            }
            Write("\nendobj\n");
        }
        long xref = ms.Position;
        Write($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
