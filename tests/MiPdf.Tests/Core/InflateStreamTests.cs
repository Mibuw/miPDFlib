using System.IO.Compression;
using System.Text;
using MiPdf.Filters;

namespace MiPdf.Tests.Core;

/// <summary>
/// InflateStream decodes zlib and deflate data on netstandard2.0 (.NET Framework, Mono). On .NET it is compared with
/// ZLibStream and DeflateStream, which use the zlib library: the same bytes in each Read and the same errors, for valid,
/// truncated and damaged data. The other tests run on every platform.
/// </summary>
public class InflateStreamTests
{
    private static byte[] Text(int length)
    {
        var text = new StringBuilder();
        for (int i = 0; text.Length < length; i++) text.Append($"BT /F1 12 Tf 10 {i % 700} Td (Line {i}) Tj ET\n");
        return Encoding.ASCII.GetBytes(text.ToString(0, length));
    }

    private static byte[] Random(int length, int seed, int alphabet = 256)
    {
        var random = new Random(seed);
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)random.Next(alphabet);
        return data;
    }

    private static readonly Dictionary<string, byte[]> Samples = new()
    {
        ["empty"] = [],
        ["one byte"] = [42],
        ["short text"] = Encoding.ASCII.GetBytes("Hello, hello, hello PDF"),
        ["text"] = Text(5000),
        ["random"] = Random(3000, 1),
        ["small alphabet"] = Random(4000, 2, 5),
        ["long text"] = Text(120_000),
        ["long random"] = Random(70_000, 3),
    };

    private static byte[] Zlib(byte[] data, CompressionLevel level)
    {
        // .NET writes nothing at all when nothing was written: the zlib data of no bytes instead
        if (data.Length == 0) return [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01];
        var output = new MemoryStream();
        using (var z = new ZLibStream(output, level, leaveOpen: true)) z.Write(data, 0, data.Length);
        return output.ToArray();
    }

    /// <summary>Reads to the end; the sizes of the Reads, the bytes, and whether the data were damaged.</summary>
    private static (List<int> Reads, byte[] Data, bool Damaged) ReadAll(Stream stream, int bufferSize)
    {
        var reads = new List<int>();
        var output = new MemoryStream();
        var buffer = new byte[bufferSize];
        try
        {
            using (stream)
            {
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    reads.Add(n);
                    output.Write(buffer, 0, n);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return (reads, output.ToArray(), true);
        }
        return (reads, output.ToArray(), false);
    }

    /// <summary>A stream that returns at most a few bytes per Read (as the input of a PostScript filter may).</summary>
    private sealed class TrickleStream(byte[] data, int piece) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, piece));
    }

    [Fact]
    public void DecodesWhatThePlatformCompressed()
    {
        foreach (var (name, data) in Samples)
            foreach (var level in new[] { CompressionLevel.Optimal, CompressionLevel.Fastest, CompressionLevel.NoCompression })
            {
                var compressed = Zlib(data, level);
                var zlib = ReadAll(new InflateStream(new MemoryStream(compressed), zlib: true), 16384);
                Assert.False(zlib.Damaged, name);
                Assert.Equal(data, zlib.Data);
                var raw = ReadAll(new InflateStream(new MemoryStream(compressed, 2, compressed.Length - 2), zlib: false), 1000);
                Assert.False(raw.Damaged, name);
                Assert.Equal(data, raw.Data);
            }
    }

    [Fact]
    public void AWrongChecksumIsDamage()
    {
        var data = Text(3000);
        var compressed = Zlib(data, CompressionLevel.Optimal);
        compressed[^1] ^= 1;
        var result = ReadAll(new InflateStream(new MemoryStream(compressed), zlib: true), 16384);
        Assert.True(result.Damaged);
        Assert.Empty(result.Data); // the output of the Read that found the error is lost, as in .NET
        // raw deflate data have no checksum
        Assert.Equal(data, ReadAll(new InflateStream(new MemoryStream(compressed, 2, compressed.Length - 2), zlib: false), 16384).Data);
    }

    [Fact]
    public void DataThatEndEarlyEndTheStream()
    {
        var data = Text(20_000);
        var compressed = Zlib(data, CompressionLevel.Optimal);
        foreach (int length in new[] { 0, 1, 2, 3, compressed.Length / 2, compressed.Length - 4, compressed.Length - 2 })
        {
            var result = ReadAll(new InflateStream(new MemoryStream(compressed, 0, length), zlib: true), 16384);
            Assert.False(result.Damaged);
            Assert.Equal(data.AsSpan(0, result.Data.Length).ToArray(), result.Data);
            if (length >= compressed.Length - 4) Assert.Equal(data, result.Data); // only the checksum is missing
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x78, 0x9D }, "incorrect header check")]
    [InlineData(new byte[] { 0x79, 0x18 }, "unknown compression method")]
    [InlineData(new byte[] { 0x88, 0x1C }, "invalid window size")]
    [InlineData(new byte[] { 0x78, 0xBB, 0, 0, 0, 1 }, "a preset dictionary is needed")]
    [InlineData(new byte[] { 0x78, 0x9C, 0x07 }, "invalid block type")]
    [InlineData(new byte[] { 0x78, 0x9C, 0x01, 0x05, 0x00, 0xFA, 0xFE }, "invalid stored block lengths")]
    [InlineData(new byte[] { 0x78, 0x9C, 0x03, 0x02 }, "invalid distance too far back")] // fixed codes: length 3 at distance 1 first
    public void DamagedDataAreReported(byte[] data, string reason)
    {
        using var stream = new InflateStream(new MemoryStream(data), zlib: true);
        var error = Assert.Throws<InvalidDataException>(() => stream.Read(new byte[100], 0, 100));
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void AHeaderAloneIsNoData()
    {
        var result = ReadAll(new InflateStream(new MemoryStream([0x78, 0x9C]), zlib: true), 100);
        Assert.False(result.Damaged);
        Assert.Empty(result.Data);
    }

#if NET
    public static TheoryData<string, CompressionLevel> Compressed()
    {
        var data = new TheoryData<string, CompressionLevel>();
        foreach (var name in Samples.Keys)
            foreach (var level in new[] { CompressionLevel.Optimal, CompressionLevel.Fastest, CompressionLevel.NoCompression, CompressionLevel.SmallestSize })
                data.Add(name, level);
        return data;
    }

    /// <summary>The variants of the compressed data: whole, cut, damaged in places, with data after the end.</summary>
    private static IEnumerable<(string Name, byte[] Data)> Variants(byte[] compressed)
    {
        yield return ("whole", compressed);
        yield return ("trailing data", [.. compressed, 1, 2, 3, 4, 5]);
        int step = Math.Max(1, compressed.Length / 60);
        var lengths = Enumerable.Range(0, compressed.Length / step + 1).Select(i => i * step)
            .Concat(Enumerable.Range(Math.Max(0, compressed.Length - 8), Math.Min(8, compressed.Length)));
        foreach (int length in lengths.Distinct())
            yield return ($"cut at {length}", compressed.AsSpan(0, length).ToArray());
        var random = new Random(compressed.Length);
        for (int i = 0; i < 120; i++)
        {
            var damaged = (byte[])compressed.Clone();
            int position = random.Next(compressed.Length);
            int kind = random.Next(4);
            if (kind == 0) damaged[position] ^= (byte)(1 << random.Next(8));
            else if (kind == 1) damaged[position] ^= 0xFF;
            else if (kind == 2) damaged[position] = (byte)random.Next(256);
            else for (int j = position; j < Math.Min(compressed.Length, position + 8); j++) damaged[j] = (byte)random.Next(256);
            yield return ($"damaged ({kind}) at {position}{(damaged.Length <= 40 ? " " + Convert.ToHexString(damaged) : "")}", damaged);
        }
    }

    [Theory]
    [MemberData(nameof(Compressed))]
    public void ReadsAsTheZlibLibraryOfDotNet(string sample, CompressionLevel level)
    {
        var data = Samples[sample];
        var compressed = Zlib(data, level);
        var bufferSizes = data.Length < 10_000 ? new[] { 1, 7, 300, 16384 } : new[] { 1000, 16384 };
        foreach (var (name, variant) in Variants(compressed))
            foreach (int bufferSize in bufferSizes)
            {
                Compare($"{name}, Read({bufferSize}), zlib", bufferSize,
                    () => new ZLibStream(new MemoryStream(variant), CompressionMode.Decompress),
                    () => new InflateStream(new MemoryStream(variant), zlib: true));
                if (variant.Length < 2) continue;
                Compare($"{name}, Read({bufferSize}), deflate", bufferSize,
                    () => new DeflateStream(new MemoryStream(variant, 2, variant.Length - 2), CompressionMode.Decompress),
                    () => new InflateStream(new MemoryStream(variant, 2, variant.Length - 2), zlib: false));
            }
        // input that comes in small pieces
        foreach (int piece in new[] { 1, 3, 100 })
            Compare($"pieces of {piece}", 4096,
                () => new ZLibStream(new TrickleStream(compressed, piece), CompressionMode.Decompress),
                () => new InflateStream(new TrickleStream(compressed, piece), zlib: true));
    }

    private static string Describe(List<int> reads) =>
        $"{reads.Count} Reads, {reads.Sum()} bytes [{string.Join(", ", reads.Take(5))}{(reads.Count > 5 ? ", ..." : "")}]";

    private static void Compare(string what, int bufferSize, Func<Stream> dotNet, Func<Stream> inflater)
    {
        var expected = ReadAll(dotNet(), bufferSize);
        var actual = ReadAll(inflater(), bufferSize);
        Assert.True(expected.Damaged == actual.Damaged, $"{what}: damaged {expected.Damaged} in .NET, {actual.Damaged} here");
#if NET9_0_OR_GREATER
        // .NET 9 and later use zlib-ng on every platform: the same Reads
        Assert.True(expected.Reads.SequenceEqual(actual.Reads),
            $"{what}: {Describe(expected.Reads)} in .NET, {Describe(actual.Reads)} here");
        Assert.True(expected.Data.AsSpan().SequenceEqual(actual.Data), $"{what}: other bytes");
#else
        // .NET 8 uses other zlib versions (Intel's on Windows, the system's on Linux), which decode ahead and so may find
        // damage a Read earlier: the same bytes for undamaged data, else the bytes of one begin the bytes of the other
        if (!expected.Damaged) Assert.True(expected.Data.AsSpan().SequenceEqual(actual.Data), $"{what}: other bytes");
        else
        {
            int common = Math.Min(expected.Data.Length, actual.Data.Length);
            Assert.True(expected.Data.AsSpan(0, common).SequenceEqual(actual.Data.AsSpan(0, common)), $"{what}: other bytes");
        }
#endif
    }
#endif
}
