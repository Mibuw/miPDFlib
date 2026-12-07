using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using MiPdf.Objects;

namespace MiPdf.Tests.Security;

/// <summary>
/// The limits of the objects read from a document (F-26): <see cref="PdfLimits.MaxObjectElements"/> for one object, and
/// the decoded object streams a document keeps. An object stream of a few kilobytes can hold arrays of millions of
/// elements, each of which takes some 60 bytes in memory, and the decoded streams were kept as long as the document.
/// </summary>
[Collection(SerialTests.Name)]
public class AuditObjectLimitTests
{
    private const long MB = 1024 * 1024;

    private static string Zeros(long count)
    {
        var sb = new StringBuilder((int)(2 * count + 2)).Append('[');
        for (long i = 0; i < count; i++) sb.Append("0 ");
        return sb.Append(']').ToString();
    }

    /// <summary>An object stream: its objects and the spaces after them (to make it large when decoded).</summary>
    private sealed record Stm(IReadOnlyList<string> Objects, long Padding = 0)
    {
        /// <summary>The number of objects the stream claims (/N), if not the true one.</summary>
        public int? N { get; init; }
    }

    /// <summary>
    /// A document of one page whose catalog references, under /Junk, the objects of <paramref name="streams"/> (numbered
    /// from 10 on, in the order <paramref name="order"/> gives, by default all in turn) and then the
    /// <paramref name="regular"/> objects after them; <paramref name="page"/> holds more entries of the page. It has a
    /// cross-reference stream.
    /// </summary>
    private static byte[] Build(IReadOnlyList<Stm> streams, IReadOnlyList<(int Stream, int Index)>? order = null, IReadOnlyList<string>? regular = null, string page = "")
    {
        int next = 10;
        var numbers = streams.Select(s => s.Objects.Select(_ => next++).ToList()).ToList();
        int regularFirst = next;
        next += regular?.Count ?? 0;
        int streamFirst = next;
        next += streams.Count;
        int xrefNumber = next++;
        var junk = (order != null ? order.Select(o => numbers[o.Stream][o.Index]) : numbers.SelectMany(n => n))
            .Concat(Enumerable.Range(regularFirst, regular?.Count ?? 0));

        var ms = new MemoryStream();
        var offsets = new Dictionary<int, long>();
        var compressed = new Dictionary<int, (int Stream, int Index)>();
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        void Obj(int n, string body)
        {
            offsets[n] = ms.Position;
            W($"{n} 0 obj\n{body}\nendobj\n");
        }
        W("%PDF-1.7\n");
        Obj(1, $"<< /Type /Catalog /Pages 2 0 R /Junk [{string.Join(" ", junk.Select(n => n + " 0 R"))}] >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] {page} >>");
        for (int i = 0; i < (regular?.Count ?? 0); i++) Obj(regularFirst + i, regular![i]);
        for (int s = 0; s < streams.Count; s++)
        {
            var header = new StringBuilder();
            var body = new StringBuilder();
            for (int i = 0; i < streams[s].Objects.Count; i++)
            {
                header.Append(numbers[s][i]).Append(' ').Append(body.Length).Append(' ');
                body.Append(streams[s].Objects[i]).Append('\n');
                compressed[numbers[s][i]] = (streamFirst + s, i);
            }
            var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                z.Write(Encoding.Latin1.GetBytes(header.ToString() + body));
                var spaces = new byte[1 << 20];
                Array.Fill(spaces, (byte)' ');
                for (long p = 0; p < streams[s].Padding; p += spaces.Length)
                    z.Write(spaces, 0, (int)Math.Min(spaces.Length, streams[s].Padding - p));
            }
            offsets[streamFirst + s] = ms.Position;
            W($"{streamFirst + s} 0 obj\n<< /Type /ObjStm /N {streams[s].N ?? streams[s].Objects.Count} /First {header.Length} /Filter /FlateDecode /Length {packed.Length} >>\nstream\n");
            ms.Write(packed.GetBuffer(), 0, (int)packed.Length);
            W("\nendstream\nendobj\n");
        }
        long xref = ms.Position;
        var rows = new MemoryStream();
        void Field(uint v)
        {
            rows.WriteByte((byte)(v >> 24));
            rows.WriteByte((byte)(v >> 16));
            rows.WriteByte((byte)(v >> 8));
            rows.WriteByte((byte)v);
        }
        for (int n = 0; n < next; n++)
        {
            if (n == xrefNumber) { rows.WriteByte(1); Field((uint)xref); Field(0); }
            else if (offsets.TryGetValue(n, out long o)) { rows.WriteByte(1); Field((uint)o); Field(0); }
            else if (compressed.TryGetValue(n, out var c)) { rows.WriteByte(2); Field((uint)c.Stream); Field((uint)c.Index); }
            else { rows.WriteByte(0); Field(0); Field(n == 0 ? 65535u : 0); }
        }
        W($"{xrefNumber} 0 obj\n<< /Type /XRef /Size {next} /W [1 4 4] /Root 1 0 R /Length {rows.Length} >>\nstream\n");
        ms.Write(rows.GetBuffer(), 0, (int)rows.Length);
        W($"\nendstream\nendobj\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    private static PdfDocument Open(byte[] pdf, List<PdfDiagnostic>? reported = null) =>
        PdfDocument.Open(pdf, new PdfOpenOptions { OnDiagnostic = d => reported?.Add(d) });

    private static PdfArray Junk(PdfDocument doc) => (PdfArray)doc.Catalog.Get(PdfName.Get("Junk"))!;

    /// <summary>A reference to an object that cannot be read resolves to <see cref="PdfNull"/>.</summary>
    private static void AssertNull(PdfObject? obj) => Assert.True(obj is null or PdfNull, $"{obj?.GetType().Name}");

    /// <summary>The most memory held while <paramref name="work"/> runs (see <see cref="AuditGraphicsLimitTests"/>).</summary>
    private static long PeakHeap(Action work)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long baseline = GC.GetGCMemoryInfo().HeapSizeBytes, peak = baseline;
        using var done = new ManualResetEventSlim();
        var sampler = new Thread(() =>
        {
            while (!done.Wait(1)) peak = Math.Max(peak, GC.GetGCMemoryInfo().HeapSizeBytes);
        });
        sampler.Start();
        try
        {
            work();
        }
        finally
        {
            done.Set();
            sampler.Join();
        }
        return Math.Max(peak, GC.GetGCMemoryInfo().HeapSizeBytes) - baseline;
    }

    // ------------------------------------------------------------------ elements of one object

    [Fact]
    public void ObjectsHaveAtMostAMillionElementsByDefault() => Assert.Equal(1_000_000, PdfLimits.Default.MaxObjectElements);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnObjectWithMoreElementsThanTheLimitReadsAsNull(bool inObjectStream)
    {
        string[] objects = [Zeros(1_000_000), Zeros(1_000_001)];
        var reported = new List<PdfDiagnostic>();
        // two such objects are more than a small file may read together (MaxDocumentElements)
        using var limits = PdfLimits.Use(PdfLimits.Default with { MaxDocumentElements = long.MaxValue });
        using var doc = Open(inObjectStream ? Build([new Stm(objects)]) : Build([], regular: objects), reported);
        var junk = Junk(doc);

        Assert.Equal(1_000_000, Assert.IsType<PdfArray>(junk.Get(0)).Count);
        AssertNull(junk.Get(1));
        var diagnostic = Assert.Single(reported, d => d.Code == PdfDiagnosticCode.ObjectUnreadable);
        Assert.Equal("Object 11 has more than 1,000,000 elements (PdfLimits.MaxObjectElements); it is treated as null.", diagnostic.Message);
        Assert.Equal(11, diagnostic.ObjectNumber);
        // the object is where the cross-reference stream says: the file is not repaired to look for it (signing a
        // repaired document is refused)
        Assert.False(doc.WasRepaired);
    }

    [Fact]
    public void TheElementsOfNestedArraysAndDictionariesCountTogether()
    {
        // elements: every array element and dictionary value, also within; a reference is one element
        string[] objects =
        [
            "[[0 0] [0 0]]", "[[0 0] [0 0 0]]",
            "<< /A 0 /B [0 0] /C [0] >>", "<< /A 0 /B [0 0] /C [0 0] >>",
            "[1 0 R 2 0 R 3 0 R 1 0 R 2 0 R 3 0 R]", "[1 0 R 2 0 R 3 0 R 1 0 R 2 0 R 3 0 R 1 0 R]",
        ];
        using var doc = Open(Build([new Stm(objects)]));
        var junk = Junk(doc);
        using (PdfLimits.Use(PdfLimits.Default with { MaxObjectElements = 6 }))
        {
            for (int i = 0; i < objects.Length; i += 2)
            {
                Assert.NotNull(junk.Get(i));
                AssertNull(junk.Get(i + 1));
            }
        }
    }

    [Fact]
    public void AnObjectTooLargeIsNotParsedAgainUntilTheLimitIsRaised()
    {
        var reported = new List<PdfDiagnostic>();
        using var doc = Open(Build([new Stm([Zeros(1_000_001)])]), reported);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 200; i++) Assert.Null(doc.GetObject(10));
        clock.Stop();
        // parsing a million elements takes some 50 ms: 200 times took 10 seconds
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
        Assert.Single(reported, d => d.Code == PdfDiagnosticCode.ObjectUnreadable);

        using (PdfLimits.Use(PdfLimits.Default with { MaxObjectElements = 2_000_000 }))
            Assert.Equal(1_000_001, Assert.IsType<PdfArray>(doc.GetObject(10)).Count);
    }

    [Fact]
    public void AHugeArrayInAnObjectStreamTakesLittleMemory()
    {
        // ten million elements from 20 KB: the array took 640 MB
        var pdf = Build([new Stm([Zeros(10_000_000)])]);
        Assert.True(pdf.Length < 64 * 1024, $"{pdf.Length} bytes");
        PdfObject? read = PdfNull.Instance;
        long held = PeakHeap(() =>
        {
            using var doc = Open(pdf);
            read = Junk(doc).Get(0);
        });
        AssertNull(read);
        Assert.True(held < 192 * MB, $"held {held / MB} MB");
    }

    [Fact]
    public void ATrailerWithTooManyElementsIsLeftOut()
    {
        // the trailer is read with the limit too; the document is then repaired, as for a damaged trailer
        var objects = new Dictionary<int, byte[]>
        {
            [1] = Encoding.Latin1.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            [2] = Encoding.Latin1.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            [3] = Encoding.Latin1.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"),
        };
        var reported = new List<PdfDiagnostic>();
        using var doc = Open(HardeningTests.BuildPdf(objects, "/Junk " + Zeros(1_000_001)), reported);
        Assert.Equal(1, doc.PageCount);
        Assert.Null(doc.Trailer.Get(PdfName.Get("Junk")));
    }

    // ------------------------------------------------------------------ elements of all objects of a document

    [Fact]
    public void TheObjectsOfADocumentHaveAtMostAMillionElementsPlusOnePerByteTogether()
    {
        Assert.Null(PdfLimits.Default.MaxDocumentElements);
        // three arrays of 600,000 elements each, from a few kilobytes: the second is more than the document may read
        var pdf = Build([new Stm([Zeros(600_000), Zeros(600_000), Zeros(600_000)])]);
        using var doc = Open(pdf);
        var junk = Junk(doc);
        Assert.Equal(600_000, Assert.IsType<PdfArray>(junk.Get(0)).Count);
        string budget = (1_000_000 + pdf.Length).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"The objects read from the document have more than {budget} elements together (PdfLimits.MaxDocumentElements).",
            Assert.Throws<PdfException>(() => junk.Get(1)).Message);
        // nothing more is read: not even a small object
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) Assert.Throws<PdfException>(() => junk.Get(2));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");

        // a limit of its own, or none
        foreach (long? max in new long?[] { 2_000_000, long.MaxValue })
        {
            using var limits = PdfLimits.Use(PdfLimits.Default with { MaxDocumentElements = max });
            using var other = Open(pdf);
            for (int i = 0; i < 3; i++) Assert.IsType<PdfArray>(Junk(other).Get(i));
        }
        using (PdfLimits.Use(PdfLimits.Default with { MaxDocumentElements = 1000 }))
        {
            using var small = Open(pdf);
            Assert.Throws<PdfException>(() => Junk(small).Get(0));
        }
    }

    [Fact]
    public void ElementsSplitIntoManyObjectsAreLimitedTooAndTakeLittleMemory()
    {
        // twenty arrays of a million elements, each within the limit of one object, from 40 KB: all of them, 1.2 GB,
        // were kept as long as the document
        var pdf = Build([new Stm(Enumerable.Range(0, 20).Select(_ => Zeros(1_000_000)).ToList())]);
        Assert.True(pdf.Length < 64 * 1024, $"{pdf.Length} bytes");
        int read = 0;
        PdfException? ex = null;
        long held = PeakHeap(() =>
        {
            using var doc = Open(pdf);
            var junk = Junk(doc);
            ex = Record.Exception(() =>
            {
                for (int i = 0; i < junk.Count; i++, read++) junk.Get(i);
            }) as PdfException;
        });
        Assert.NotNull(ex);
        Assert.Equal(1, read);
        Assert.True(held < 320 * MB, $"held {held / MB} MB");
    }

    [Fact]
    public void APageWithFontsOfHugeWidthsArraysIsLimited()
    {
        // twenty fonts with /Widths arrays of a million elements each (in an object stream): reading the text of the
        // page kept all of them
        const int fonts = 20;
        var regular = Enumerable.Range(0, fonts)
            .Select(i => $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 0 /LastChar 999999 /Widths {10 + i} 0 R >>")
            .ToList();
        string content = "BT " + string.Concat(Enumerable.Range(0, fonts).Select(i => $"/F{i} 10 Tf 10 {10 + 5 * i} Td (a) Tj ")) + "ET";
        regular.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        int first = 10 + fonts;
        string resources = string.Concat(Enumerable.Range(0, fonts).Select(i => $"/F{i} {first + i} 0 R "));
        var pdf = Build([new Stm(Enumerable.Range(0, fonts).Select(_ => Zeros(1_000_000)).ToList())], regular: regular,
            page: $"/Resources << /Font << {resources}>> >> /Contents {first + fonts} 0 R");
        Exception? ex = null;
        long held = PeakHeap(() =>
        {
            using var doc = Open(pdf);
            ex = Record.Exception(() => doc.GetPage(1).ExtractText());
        });
        Assert.IsType<PdfException>(ex);
        Assert.True(held < 320 * MB, $"held {held / MB} MB");
    }

    // ------------------------------------------------------------------ decoded object streams

    [Fact]
    public void TheDecodedObjectStreamsADocumentKeepsAreLimited()
    {
        // 30 object streams of 8 MB each, one object in each: all 240 MB were kept as long as the document
        var pdf = Build(Enumerable.Range(0, 30).Select(_ => new Stm(["[1]"], 8 * MB)).ToList());
        long baseline = GC.GetTotalMemory(forceFullCollection: true);
        using var doc = Open(pdf);
        var junk = Junk(doc);
        int read = 0;
        for (int i = 0; i < junk.Count; i++) read += junk.Get(i) is PdfArray ? 1 : 0;
        long held = GC.GetTotalMemory(forceFullCollection: true) - baseline;
        GC.KeepAlive(doc);
        Assert.Equal(30, read);
        // at most 64 MB of decoded streams
        Assert.True(held < 96 * MB, $"held {held / MB} MB");
    }

    [Fact]
    public void ObjectsReadInTurnFromStreamsLargerThanTheCacheStopAtTheDecodingLimit()
    {
        // two object streams of 36 MB, together larger than what is kept: read in turn, each object decodes a stream
        // again; at 16 times 64 MB (the cache, as MaxDecodedStreamSize is lower) decoding stops
        var a = new Stm(Enumerable.Range(0, 50).Select(_ => "[1]").ToList(), 36 * MB);
        var b = new Stm(Enumerable.Range(0, 50).Select(_ => "[2]").ToList(), 36 * MB);
        var inTurn = Enumerable.Range(0, 50).SelectMany(i => new[] { (0, i), (1, i) }).ToList();
        using var limits = PdfLimits.Use(PdfLimits.Default with { MaxDecodedStreamSize = 40 * MB });

        using (var doc = Open(Build([a, b], inTurn)))
        {
            var junk = Junk(doc);
            int read = 0;
            var ex = Assert.Throws<PdfException>(() =>
            {
                for (int i = 0; i < junk.Count; i++, read++) Assert.NotNull(junk.Get(i));
            });
            Assert.Equal("The object streams of the document were decoded to more than 1,073,741,824 bytes; no more of its objects are read from them (PdfLimits.MaxDecodedStreamSize).", ex.Message);
            Assert.InRange(read, 25, 32);
        }

        // read stream by stream, each is decoded once
        using (var doc = Open(Build([a, b])))
        {
            var junk = Junk(doc);
            for (int i = 0; i < junk.Count; i++) Assert.NotNull(junk.Get(i));
        }
    }

    [Fact]
    public void AnObjectStreamThatCannotBeDecodedIsNotDecodedAgainWithinTheSameLimits()
    {
        // 2,000 objects in a stream larger than MaxDecodedStreamSize: each of them decoded it again until the limit
        var pdf = Build([new Stm(Enumerable.Range(0, 2000).Select(_ => "[1]").ToList(), 8 * MB)]);
        using var doc = Open(pdf);
        var junk = Junk(doc);
        using (PdfLimits.Use(PdfLimits.Default with { MaxDecodedStreamSize = 4 * MB }))
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < junk.Count; i++)
            {
                var ex = Assert.Throws<PdfException>(() => junk.Get(i));
                Assert.Equal("Decoded stream exceeds the limit of 4194304 bytes (PdfLimits.MaxDecodedStreamSize).", ex.Message);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated < 64 * MB, $"allocated {allocated / MB} MB");
        }
        // within other limits it is decoded again
        using (PdfLimits.Use(PdfLimits.Default with { MaxDecodedStreamSize = 16 * MB }))
            Assert.IsType<PdfArray>(junk.Get(0));
    }

    [Fact]
    public void TheNumberOfObjectsAStreamClaimsReservesNoMemory()
    {
        // /N comes from the document: lists for millions of objects were made for a stream with one
        long Allocated(int? n)
        {
            using var doc = Open(Build([new Stm(["[1]"], 16 * MB) { N = n }]));
            var junk = Junk(doc);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.IsType<PdfArray>(junk.Get(0));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        long claimed = Allocated(int.MaxValue), actual = Allocated(null);
        Assert.True(claimed - actual < MB, $"{claimed / MB} MB with /N 2147483647, {actual / MB} MB with /N 1");
    }
}
