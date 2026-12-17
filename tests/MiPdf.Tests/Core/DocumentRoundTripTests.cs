using System.Text;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Tests.Security;

namespace MiPdf.Tests.Core;

public class DocumentRoundTripTests
{
    private static PdfDocument CreateSample(int pages = 3)
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Round trip – Prüfung";
        doc.Info.Author = "miPDFlib";
        for (int i = 0; i < pages; i++)
        {
            var page = doc.AddPage(i % 2 == 0 ? PageSize.A4 : PageSize.Landscape(PageSize.A4));
            page.SetContent(Encoding.ASCII.GetBytes($"0 0 1 rg 10 10 {50 + i * 10} 50 re f % page {i + 1}"));
        }
        return doc;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateSaveAndReopen(bool objectStreams)
    {
        var bytes = CreateSample().ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams });
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));

        var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal("Round trip – Prüfung", doc.Info.Title);
        Assert.Equal(PageSize.A4, doc.GetPage(1).MediaBox);
        Assert.Equal(842, doc.GetPage(2).Width);
        Assert.Contains("page 2", Encoding.ASCII.GetString(doc.GetPage(2).GetContentBytes()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResavingPreservesOnlyThePermanentFileIdentifier(bool incremental)
    {
        using var original = CreateSample();
        using var doc = PdfDocument.Open(original.ToArray());
        var ids = doc.Trailer.GetArray(PdfName.ID)!;
        var first = ids.GetString(0)!.Bytes;
        Assert.Equal(16, first.Length);
        Assert.Equal(first, ids.GetString(1)!.Bytes);

        doc.Info.Title = "Revised";
        using var revised = PdfDocument.Open(doc.ToArray(new PdfSaveOptions { Incremental = incremental }));
        var updated = revised.Trailer.GetArray(PdfName.ID)!;
        Assert.Equal(first, updated.GetString(0)!.Bytes);
        Assert.Equal(16, updated.GetString(1)!.Bytes.Length);
        Assert.NotEqual(first, updated.GetString(1)!.Bytes);
    }

    [Fact]
    public void ObjectStreamsProduceSmallerFiles()
    {
        var classic = CreateSample(30).ToArray();
        var compact = CreateSample(30).ToArray(new PdfSaveOptions { UseObjectStreams = true });
        Assert.True(compact.Length < classic.Length, $"{compact.Length} >= {classic.Length}");
    }

    [Fact]
    public void ResaveOfOpenedDocumentKeepsContent()
    {
        var first = CreateSample().ToArray(new PdfSaveOptions { UseObjectStreams = true });
        var second = PdfDocument.Open(first).ToArray();
        var third = PdfDocument.Open(second).ToArray(new PdfSaveOptions { UseObjectStreams = true });
        var doc = PdfDocument.Open(third);
        Assert.Equal(3, doc.PageCount);
        Assert.Contains("page 3", Encoding.ASCII.GetString(doc.GetPage(3).GetContentBytes()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncrementalUpdateAppendsOnlyChanges(bool sourceUsesObjectStreams)
    {
        var original = CreateSample().ToArray(new PdfSaveOptions { UseObjectStreams = sourceUsesObjectStreams });
        var doc = PdfDocument.Open(original);
        doc.Info.Title = "Changed";
        doc.GetPage(1).Rotation = 90;
        var updated = doc.ToArray(new PdfSaveOptions { Incremental = true });

        Assert.True(updated.AsSpan(0, original.Length).SequenceEqual(original), "original bytes must be preserved");
        var appended = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);
        Assert.Contains("/Prev", appended);
        // only the info dictionary and page 1 have changed (+ xref stream object if applicable)
        int objCount = appended.Split(" obj\n").Length - 1;
        Assert.Equal(sourceUsesObjectStreams ? 3 : 2, objCount);

        var reopened = PdfDocument.Open(updated);
        Assert.Equal("Changed", reopened.Info.Title);
        Assert.Equal(90, reopened.GetPage(1).Rotation);
        Assert.Equal(0, reopened.GetPage(2).Rotation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DataBeforeHeaderWithOffsetsRelativeToHeader(bool xrefStreams)
    {
        // PDF 2.0 7.5.2: the PDF data may start later in the file; offsets count from %PDF-
        var pdf = CreateSample().ToArray(new PdfSaveOptions { UseObjectStreams = xrefStreams, Version = "2.0" });
        var preamble = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("# printer control data\r\n", 20)));
        var file = preamble.Concat(pdf).ToArray();

        var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal("2.0", doc.Version);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal("Round trip – Prüfung", doc.Info.Title);

        doc.Info.Title = "changed";
        var updated = PdfDocument.Open(doc.ToArray(new PdfSaveOptions { Incremental = true }));
        Assert.False(updated.WasRepaired);
        Assert.Equal("changed", updated.Info.Title);

        // signing keeps the PDF data byte for byte and drops the foreign preamble
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Preamble", key,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var signed = MiPdf.Signatures.PdfSigner.Sign(file, certificate);
        Assert.True(signed.AsSpan(0, pdf.Length).SequenceEqual(pdf));
        Assert.True(Assert.Single(MiPdf.Signatures.PdfSignatureValidator.Validate(signed)).IsIntegrityValid);
    }

    /// <summary>Damages a saved file: a wrong startxref offset, no cross-reference section at all, or a cut-off end.</summary>
    private static byte[] Damage(byte[] pdf, string damage)
    {
        string text = Encoding.Latin1.GetString(pdf);
        int startxref = text.LastIndexOf("startxref", StringComparison.Ordinal);
        return damage switch
        {
            "wrong-startxref" => Encoding.Latin1.GetBytes(text[..startxref] + "startxref\n17\n%%EOF\n"),
            // the last cross-reference section (table or stream object) and everything after it is gone
            "no-xref" => Encoding.Latin1.GetBytes(text[..XrefStart(text, startxref)] + "%%EOF\n"),
            "truncated" => pdf.AsSpan()[..(startxref - 5)].ToArray(),
            _ => throw new ArgumentException(damage),
        };

        static int XrefStart(string text, int startxref)
        {
            long offset = long.Parse(text[(startxref + 9)..].Trim().Split('\n', '\r')[0]);
            return (int)offset;
        }
    }

    [Theory]
    [InlineData(false, "wrong-startxref")]
    [InlineData(false, "no-xref")]
    [InlineData(false, "truncated")]
    [InlineData(true, "wrong-startxref")]
    [InlineData(true, "no-xref")]
    [InlineData(true, "truncated")]
    public void IncrementalUpdateOfADamagedFileListsAllObjects(bool objectStreams, string damage)
    {
        var original = Damage(CreateSample().ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams }), damage);
        var doc = PdfDocument.Open(original);
        Assert.True(doc.WasRepaired);
        doc.Info.Title = "Changed";
        doc.AddPage(PageSize.A5);
        var updated = doc.ToArray(new PdfSaveOptions { Incremental = true });

        // the damaged original stays as it is; the update does not refer back to its cross-reference data
        Assert.True(updated.AsSpan(0, original.Length).SequenceEqual(original), "original bytes must be preserved");
        var appended = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);
        Assert.DoesNotContain("/Prev", appended);
        // objects in object streams can only be listed in a cross-reference stream
        if (objectStreams)
        {
            Assert.Contains("/XRef", appended);
            Assert.Matches(@"/Index\s*\[\s*0 ", appended); // the only section there is covers the numbers from 0
        }

        var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
        Assert.Equal(4, reopened.PageCount);
        Assert.Equal("Changed", reopened.Info.Title);
        Assert.Contains("page 2", Encoding.ASCII.GetString(reopened.GetPage(2).GetContentBytes()));

        // a further update chains to the complete one as usual
        reopened.GetPage(1).Rotation = 90;
        var again = PdfDocument.Open(reopened.ToArray(new PdfSaveOptions { Incremental = true }));
        Assert.False(again.WasRepaired);
        Assert.Equal(90, again.GetPage(1).Rotation);
        Assert.Equal("Changed", again.Info.Title);
    }

    [Theory]
    [InlineData(false, "wrong-startxref")]
    [InlineData(true, "wrong-startxref")]
    [InlineData(true, "truncated")]
    [InlineData(false, "wrong-object-offset")]
    public void IncrementalUpdateOfADamagedEncryptedFile(bool objectStreams, string damage)
    {
        var doc = CreateSample();
        doc.Catalog[PdfName.Get("Lang")] = new PdfString("de-AT");
        doc.Encrypt(new MiPdf.Security.PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner" });
        var saved = doc.ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams });
        // the objects of an encrypted file in object streams are found once the password is known; a wrong offset in
        // the table is only noticed when the object is read (the repair then runs with the decryptor set)
        var original = damage == "wrong-object-offset" ? WrongOffset(saved) : Damage(saved, damage);
        var opened = PdfDocument.Open(original, "owner");
        Assert.Equal(3, opened.PageCount);
        Assert.True(opened.WasRepaired);
        // the objects the repair read before the password was known (the catalog) are read again decrypted
        Assert.Equal("de-AT", opened.Catalog.GetText(PdfName.Get("Lang")));
        Assert.Equal("Round trip – Prüfung", opened.Info.Title);
        opened.Info.Title = "Changed title";
        var updated = opened.ToArray(new PdfSaveOptions { Incremental = true });
        Assert.True(updated.AsSpan(0, original.Length).SequenceEqual(original));
        Assert.DoesNotContain("Changed title", Encoding.Latin1.GetString(updated));
        var reopened = PdfDocument.Open(updated, "user");
        Assert.False(reopened.WasRepaired);
        Assert.Equal("Changed title", reopened.Info.Title);
        Assert.Equal(3, reopened.PageCount);
        Assert.Contains("page 3", Encoding.ASCII.GetString(reopened.GetPage(3).GetContentBytes()));

        // the table entry of the page tree points into the header
        static byte[] WrongOffset(byte[] pdf)
        {
            string text = Encoding.Latin1.GetString(pdf);
            int pages = text.IndexOf("/Type/Pages", StringComparison.Ordinal);
            int header = text.LastIndexOf(" 0 obj", pages, StringComparison.Ordinal);
            int numberStart = text.LastIndexOf('\n', header) + 1;
            int number = int.Parse(text[numberStart..header]);
            int xref = text.LastIndexOf("\nxref", StringComparison.Ordinal) + 1;
            int firstEntry = text.IndexOf('\n', text.IndexOf('\n', xref) + 1) + 1;  // after "xref" and "0 n"
            int entry = firstEntry + number * 20;
            return Encoding.Latin1.GetBytes(text[..entry] + "0000000009" + text[(entry + 10)..]);
        }
    }

    [Fact]
    public void ObjectsAddedBetweenSavesGetNewNumbers()
    {
        // every save of a file with a cross-reference stream reserves an object number for the stream
        using var doc = PdfDocument.Open(CreateSample().ToArray(new PdfSaveOptions { UseObjectStreams = true }));
        for (int round = 1; round <= 3; round++)
        {
            doc.AddPage(PageSize.A5).SetContent(Encoding.ASCII.GetBytes($"0 g 0 0 10 10 re f % added page {round}"));
            foreach (var incremental in new[] { true, false })
            {
                using var reopened = PdfDocument.Open(doc.ToArray(new PdfSaveOptions { Incremental = incremental }));
                Assert.False(reopened.WasRepaired);
                Assert.Equal(3 + round, reopened.PageCount);
                for (int i = 1; i <= 3; i++) Assert.Contains($"page {i}", Encoding.ASCII.GetString(reopened.GetPage(i).GetContentBytes()));
                for (int i = 1; i <= round; i++)
                    Assert.Contains($"added page {i}", Encoding.ASCII.GetString(reopened.GetPage(3 + i).GetContentBytes()));
            }
        }
    }

    [Fact]
    public void AReplacedMissingObjectIsSaved()
    {
        var file = HardeningTests.BuildPdf(new Dictionary<int, byte[]>
        {
            [1] = Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R /Extra 9 0 R >>"),
            [2] = Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            [3] = Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>"),
        });
        using var doc = PdfDocument.Open(file);
        var reference = Assert.IsType<PdfReference>(doc.Catalog[PdfName.Get("Extra")]);
        Assert.True(reference.Resolve() is null or PdfNull); // a reference to an object that is not there
        doc.ReplaceObject(reference, new PdfDictionary { [PdfName.Get("Found")] = PdfBoolean.True });
        foreach (var incremental in new[] { true, false })
        {
            using var reopened = PdfDocument.Open(doc.ToArray(new PdfSaveOptions { Incremental = incremental }));
            Assert.True(reopened.Catalog.GetDictionary(PdfName.Get("Extra"))?.GetBool(PdfName.Get("Found")));
        }
    }

    [Fact]
    public void IncrementalUpdateWithoutChangesAppendsNothing()
    {
        var original = CreateSample().ToArray();
        var doc = PdfDocument.Open(original);
        _ = doc.GetPage(2).GetContentBytes(); // loading objects is not a modification
        // also in the next second: without changes the modification date is not updated
        Assert.Equal(original, doc.ToArray(new PdfSaveOptions { Incremental = true }));
        using var stream = new MemoryStream();
        doc.Save(stream, new PdfSaveOptions { Incremental = true });
        Assert.Equal(original, stream.ToArray());
    }

    [Fact]
    public void IncrementalUpdateOfADamagedFileWithoutChangesOnlyRepairs()
    {
        var sample = CreateSample();
        sample.Info.Producer = "Other Writer";
        sample.Info.ModificationDate = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var original = Damage(sample.ToArray(new PdfSaveOptions { UpdateModificationDate = false, UpdateProducer = false }), "wrong-startxref");
        var doc = PdfDocument.Open(original);
        Assert.True(doc.WasRepaired);
        var updated = doc.ToArray(new PdfSaveOptions { Incremental = true });

        // the update lists the objects for other readers, and changes nothing: no new date, no producer note
        var appended = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);
        Assert.Contains("xref", appended);
        Assert.DoesNotContain(" obj", appended);
        var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
        Assert.Equal("Other Writer", reopened.Info.Producer);
        Assert.Equal(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero), reopened.Info.ModificationDate);
    }

    [Fact]
    public void PageOperations()
    {
        var doc = PdfDocument.Open(CreateSample(4).ToArray());
        doc.MovePage(3, 0);
        doc.RemovePage(1);
        doc.InsertPage(1, PageSize.A5);
        var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal(4, reopened.PageCount);
        Assert.Contains("page 4", Encoding.ASCII.GetString(reopened.GetPage(1).GetContentBytes()));
        Assert.Equal(PageSize.A5, reopened.GetPage(2).MediaBox);
        Assert.Contains("page 2", Encoding.ASCII.GetString(reopened.GetPage(3).GetContentBytes()));
    }

    [Fact]
    public void InheritedAttributesAreResolved()
    {
        const string pdf = "%PDF-1.4\n" +
            "1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj\n" +
            "2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 200 100]/Rotate 90/Resources<</Font<<>>>>>> endobj\n" +
            "3 0 obj <</Type/Pages/Parent 2 0 R/Kids[4 0 R]/Count 1>> endobj\n" +
            "4 0 obj <</Type/Page/Parent 3 0 R>> endobj\n" +
            "trailer <</Root 1 0 R>>\n%%EOF";
        var doc = PdfDocument.Open(Encoding.ASCII.GetBytes(pdf));
        Assert.True(doc.WasRepaired); // no xref table at all
        var page = doc.GetPage(1);
        Assert.Equal(new PdfRectangle(0, 0, 200, 100), page.MediaBox);
        Assert.Equal(90, page.Rotation);
        Assert.Equal(100, page.Width);

        doc.AddPage(); // forces a page tree rebuild, inherited values must be kept
        var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal(90, reopened.GetPage(1).Rotation);
        Assert.Equal(new PdfRectangle(0, 0, 200, 100), reopened.GetPage(1).MediaBox);
        Assert.Equal(0, reopened.GetPage(2).Rotation);
    }

    [Fact]
    public void RepairsWrongXrefOffsets()
    {
        var bytes = CreateSample().ToArray();
        var text = Encoding.Latin1.GetString(bytes);
        // shift all objects by inserting garbage after the header -> every xref offset is wrong
        int insertAt = text.IndexOf("1 0 obj", StringComparison.Ordinal);
        var broken = text[..insertAt] + "% some garbage inserted by a broken tool\n" + text[insertAt..];
        var doc = PdfDocument.Open(Encoding.Latin1.GetBytes(broken));
        Assert.True(doc.WasRepaired);
        Assert.Equal(3, doc.PageCount);
        Assert.Contains("page 3", Encoding.ASCII.GetString(doc.GetPage(3).GetContentBytes()));
    }

    /// <summary>
    /// Cross-reference tables that the standard allows (several subsections) or that producers write wrongly (no
    /// <c>trailer</c> keyword; a first subsection <c>1 n</c> whose first entry is the free head of object 0) are read
    /// as they are, without looking for the objects in the file.
    /// </summary>
    [Theory]
    [InlineData("subsections")]
    [InlineData("no-trailer-keyword")]
    [InlineData("first-subsection-from-1")]
    public void UnusualXrefTablesAreReadWithoutRepair(string variant)
    {
        var text = Encoding.Latin1.GetString(CreateSample().ToArray());
        var table = System.Text.RegularExpressions.Regex.Match(text, "\nxref\n0 (\\d+)\n");
        Assert.True(table.Success);
        int size = int.Parse(table.Groups[1].Value), entries = table.Index + table.Length;
        Assert.True(size > 4);
        string Entries(int from, int count) => text.Substring(entries + 20 * from, 20 * count);
        int trailer = entries + 20 * size;
        Assert.StartsWith("trailer", text[trailer..]);
        string changed = variant switch
        {
            "subsections" => text[..entries].Replace($"\nxref\n0 {size}\n", "\nxref\n0 1\n") + Entries(0, 1) +
                "1 2\n" + Entries(1, 2) + $"3 {size - 3}\r\n" + Entries(3, size - 3) + text[trailer..],
            "no-trailer-keyword" => text[..trailer] + text[(trailer + "trailer".Length)..].TrimStart(),
            _ => text[..table.Index] + $"\nxref\n1 {size}\n" + text[entries..],
        };
        Assert.NotEqual(text, changed);

        using var doc = PdfDocument.Open(Encoding.Latin1.GetBytes(changed));
        Assert.False(doc.WasRepaired);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal("Round trip – Prüfung", doc.Info.Title);
        Assert.Contains("page 3", Encoding.ASCII.GetString(doc.GetPage(3).GetContentBytes()));
    }

    /// <summary>The repair finds objects by "obj" and reads the object number and generation before it.</summary>
    [Theory]
    [InlineData("12 0 obj", 0, 0, 12, 0)]
    [InlineData(" 12 3 obj", 0, 1, 12, 3)]
    [InlineData("12 \r\n 0 \n obj", 0, 0, 12, 0)]
    [InlineData("/12 0 obj", 0, 1, 12, 0)] // a delimiter before the number
    [InlineData("x12 0 obj", 0, -1, 0, 0)] // a letter before the number
    [InlineData("x12 0 obj", 1, 1, 12, 0)] // what lies before the window is not looked at
    [InlineData("12 0obj", 0, -1, 0, 0)]
    [InlineData("12x0 obj", 0, -1, 0, 0)]
    [InlineData("12 obj", 0, -1, 0, 0)]
    [InlineData("0 0 obj", 0, -1, 0, 0)] // object 0 is never an object
    [InlineData("1234567890 0 obj", 0, 0, 1234567890, 0)]
    [InlineData("00000000012 0 obj", 0, -1, 0, 0)] // more than 10 digits
    [InlineData("9999999999 0 obj", 0, -1, 0, 0)] // too large
    [InlineData("12 12345 obj", 0, 0, 12, 12345)]
    [InlineData("12 000001 obj", 0, -1, 0, 0)] // more than 5 digits
    public void ObjectHeadersAreFoundBeforeObj(string text, int min, int start, int number, int generation)
    {
        var data = Encoding.ASCII.GetBytes(text);
        Assert.Equal(start, PdfObjectStore.ParseObjectHeaderBackwards(data, text.IndexOf("obj", StringComparison.Ordinal), min, out int n, out int g));
        if (start >= 0) Assert.Equal((number, generation), (n, g));
    }

    [Fact]
    public void WrongStreamLengthIsCorrected()
    {
        const string pdf = "%PDF-1.4\n" +
            "1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj\n" +
            "2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1>> endobj\n" +
            "3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 10 10]/Contents 4 0 R>> endobj\n" +
            "4 0 obj <</Length 999>>\nstream\nBT ET\nendstream\nendobj\n" +
            "trailer <</Root 1 0 R>>\n%%EOF";
        var doc = PdfDocument.Open(Encoding.ASCII.GetBytes(pdf));
        Assert.Equal("BT ET", Encoding.ASCII.GetString(doc.GetPage(1).GetContentBytes()));
    }

    [Fact]
    public void DirectStreamsAreWrittenAsIndirectObjects()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        page.Dictionary[PdfName.Contents] = new PdfStream(Encoding.ASCII.GetBytes("q Q")); // direct (invalid) stream
        var reopened = PdfDocument.Open(doc.ToArray());
        Assert.IsType<PdfReference>(reopened.GetPage(1).Dictionary[PdfName.Contents]);
        Assert.Equal("q Q", Encoding.ASCII.GetString(reopened.GetPage(1).GetContentBytes()));
    }

    [Fact]
    public void ForeignReferencesAreRejected()
    {
        var a = PdfDocument.Create();
        var b = PdfDocument.Create();
        var foreign = b.AddObject(new PdfDictionary());
        a.AddPage().Dictionary["Foreign"] = foreign;
        Assert.Throws<PdfException>(() => a.ToArray());
    }
}
