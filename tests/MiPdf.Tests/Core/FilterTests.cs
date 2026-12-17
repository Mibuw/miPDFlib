using System.IO.Compression;
using System.Text;
using MiPdf.Filters;
using MiPdf.Objects;

namespace MiPdf.Tests.Core;

public class FilterTests
{
    [Fact]
    public void FlateRoundTrip()
    {
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Hello PDF ", 500)));
        var encoded = FlateFilter.Encode(data);
        Assert.True(encoded.Length < data.Length);
        Assert.Equal(data, FlateFilter.Decode(encoded));
    }

    [Fact]
    public void FlateToleratesTruncatedData()
    {
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 2000).Select(i => i.ToString())));
        var encoded = FlateFilter.Encode(data);
        var truncated = encoded.AsSpan()[..(encoded.Length / 2)].ToArray();
        var decoded = FlateFilter.Decode(truncated);
        Assert.True(decoded.Length > 0);
        Assert.Equal(data.AsSpan()[..decoded.Length].ToArray(), decoded);
    }

    private static byte[] Deflate(byte[] data)
    {
        var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data);
        return output.ToArray();
    }

    [Fact]
    public void FlateReadsDeflateDataWithoutTheZlibHeader()
    {
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("raw deflate ", 50)));
        var raw = Deflate(data);
        Assert.NotEqual(8, raw[0] & 0x0F); // does not look like a zlib header
        Assert.Equal(data, FlateFilter.Decode(raw));
    }

    [Fact]
    public void FlateReadsTheDeflateDataAfterAZlibHeaderThatCannotBeDecoded()
    {
        // 78 BB: a valid zlib header that asks for a preset dictionary (FDICT), which PDF does not have
        Assert.Equal(0, 0x78BB % 31);
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("preset dictionary ", 50)));
        Assert.Equal(data, FlateFilter.Decode([0x78, 0xBB, .. Deflate(data)]));
    }

    [Fact]
    public void Ascii85Decode() =>
        Assert.Equal("Man is distinguished", Encoding.ASCII.GetString(Ascii85Filter.Decode(Encoding.ASCII.GetBytes("9jqo^BlbD-BleB1DJ+*+F(f,q~>"))));

    [Fact]
    public void Ascii85DecodesZAndPartialGroups()
    {
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Ascii85Filter.Decode(Encoding.ASCII.GetBytes("z~>")));
        Assert.Equal("Man", Encoding.ASCII.GetString(Ascii85Filter.Decode(Encoding.ASCII.GetBytes("9jqo~>"))));
    }

    [Theory]
    [InlineData("<~9jqo^BlbD-BleB1DJ+*+F(f,q~>", "Man is distinguished")]
    [InlineData("<~", "")]
    [InlineData("", "")]
    [InlineData("9jqo^", "Man ")] // no end marker
    [InlineData("9j q\no\r^\tB\flbD\0-BleB1DJ+*+F(f,q~>", "Man is distinguished")] // white space
    [InlineData("9j\u0001qo{^v|}", "Man ")] // invalid characters
    [InlineData("9jqzo^", "Man ")] // z within a group is invalid
    [InlineData("9jqo^z9jqo^", "Man \0\0\0\0Man ")]
    [InlineData("9j~>", "M")]
    [InlineData("9jq~>", "Ma")]
    [InlineData("9jqo^9~>", "Man ")] // a single character is not a group
    [InlineData("9jqo^~>9jqo^", "Man ")] // nothing after the end marker
    public void Ascii85DecodesEdgeCases(string encoded, string expected) =>
        Assert.Equal(expected, Encoding.Latin1.GetString(Ascii85Filter.Decode(Encoding.Latin1.GetBytes(encoded))));

    [Theory]
    [InlineData("!!!!u", new byte[] { 0, 0, 0, 0x54 })] // the smallest and the largest digit
    [InlineData("s8W-!", new byte[] { 0xFF, 0xFF, 0xFF, 0xFF })]
    public void Ascii85DecodesTheWholeRangeOfDigits(string encoded, byte[] expected) =>
        Assert.Equal(expected, Ascii85Filter.Decode(Encoding.ASCII.GetBytes(encoded)));

    [Fact]
    public void AsciiHexDecode() =>
        Assert.Equal(new byte[] { 0xAB, 0xCD, 0xE0 }, AsciiHexFilter.Decode(Encoding.ASCII.GetBytes("ab c\nD e>")));

    [Theory]
    [InlineData("41>42", new byte[] { 0x41 })] // nothing after the end marker
    [InlineData("0>", new byte[] { 0x00 })] // an odd digit, even if 0
    [InlineData("4", new byte[] { 0x40 })]
    [InlineData("4g1z>", new byte[] { 0x41 })] // invalid characters
    [InlineData("", new byte[0])]
    public void AsciiHexDecodesEdgeCases(string encoded, byte[] expected) =>
        Assert.Equal(expected, AsciiHexFilter.Decode(Encoding.ASCII.GetBytes(encoded)));

    [Fact]
    public void AsciiHexEncodeWritesTheEndMarker() =>
        Assert.Equal("41FF00>", Encoding.ASCII.GetString(AsciiHexFilter.Encode([0x41, 0xFF, 0x00])));

    [Fact]
    public void LzwDecodeSpecExample()
    {
        // ISO 32000-2, 7.4.4.2 example: "-----A---B"
        var encoded = new byte[] { 0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01 };
        Assert.Equal("-----A---B", Encoding.ASCII.GetString(LzwFilter.Decode(encoded)));
    }

    /// <summary>Packs codes of <paramref name="length"/> bits, most significant bit first, padded with 0 bits.</summary>
    private static byte[] Pack(int length, params int[] codes)
    {
        var bits = string.Concat(codes.Select(c => Convert.ToString(c, 2).PadLeft(length, '0')));
        bits = bits.PadRight((bits.Length + 7) / 8 * 8, '0');
        return Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
    }

    /// <summary>
    /// LZW encoding (ISO 32000-2, 7.4.4.2). The code length grows to 10, 11 and 12 bits after the table entry 511, 1023
    /// and 2047 has been made, one code later with <paramref name="earlyChange"/> 0. The decoder makes a table entry for
    /// every code but the first after a clear-table code, also for the last code before the end-of-data code, whose
    /// length counts that entry. The standard asks for a clear-table code at the start (<paramref name="clearFirst"/>)
    /// and when the table is full (<paramref name="clearWhenFull"/>); without it, miPDFlib reads on with the full table
    /// (Ghostscript stops there). With clear-table codes when the table is full, Ghostscript reads the data of this
    /// encoder as an image pixel for pixel, with either <c>/EarlyChange</c>, with and without the first clear-table
    /// code and the end-of-data code.
    /// </summary>
    /// <param name="full">The number of codes written with a full table.</param>
    private static byte[] LzwEncode(byte[] data, out int full, int earlyChange = 1, bool clearFirst = true,
        bool clearWhenFull = true, bool endOfData = true)
    {
        var bits = new StringBuilder();
        var table = new Dictionary<(int Prefix, byte Next), int>();
        int entries = 258; // the entries of the decoder's table
        bool first = true;
        int fullCodes = 0;
        void Write(int code)
        {
            int n = entries + earlyChange;
            int length = n >= 2048 ? 12 : n >= 1024 ? 11 : n >= 512 ? 10 : 9;
            bits.Append(Convert.ToString(code, 2).PadLeft(length, '0'));
            if (code == 256)
            {
                table.Clear();
                entries = 258;
                first = true;
            }
            else if (first) first = false;
            else entries = Math.Min(entries + 1, 4096);
        }
        if (clearFirst) Write(256);
        int w = -1;
        foreach (byte c in data)
        {
            if (w < 0) w = c;
            else if (table.TryGetValue((w, c), out int code)) w = code;
            else
            {
                Write(w);
                if (258 + table.Count < 4096) table[(w, c)] = 258 + table.Count;
                else
                {
                    fullCodes++;
                    if (clearWhenFull) Write(256);
                }
                w = c;
            }
        }
        if (w >= 0) Write(w);
        if (endOfData) Write(257);
        full = fullCodes;
        var s = bits.ToString().PadRight((bits.Length + 7) / 8 * 8, '0');
        return Enumerable.Range(0, s.Length / 8).Select(i => Convert.ToByte(s.Substring(i * 8, 8), 2)).ToArray();
    }

    /// <summary>Repetitive and random bytes: long table entries, codes of every length and a table that gets full.</summary>
    private static byte[] LzwData(int length)
    {
        var random = new Random(7);
        return Enumerable.Range(0, length).Select(_ => (byte)(random.Next(4) == 0 ? random.Next(256) : 'a' + random.Next(3))).ToArray();
    }

    public static IEnumerable<object[]> LzwVariants() =>
        from earlyChange in new[] { 0, 1 }
        from clearFirst in new[] { true, false }
        from clearWhenFull in new[] { true, false }
        from endOfData in new[] { true, false }
        select new object[] { earlyChange, clearFirst, clearWhenFull, endOfData };

    [Theory]
    [MemberData(nameof(LzwVariants))]
    public void LzwDecodesCodesOfEveryLength(int earlyChange, bool clearFirst, bool clearWhenFull, bool endOfData)
    {
        var data = LzwData(40_000);
        var encoded = LzwEncode(data, out int full, earlyChange, clearFirst, clearWhenFull, endOfData);
        Assert.True(full > 2);
        Assert.Equal(data, LzwFilter.Decode(encoded, earlyChange));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("aaaaaaaaaaaaaaaaaaaa")] // codes for the entry that is just being made
    [InlineData("-----A---B")]
    [InlineData("TOBEORNOTTOBEORTOBEORNOT")]
    public void LzwDecodesShortData(string text)
    {
        var data = Encoding.ASCII.GetBytes(text);
        Assert.Equal(data, LzwFilter.Decode(LzwEncode(data, out _)));
        Assert.Equal(data, LzwFilter.Decode(LzwEncode(data, out _, earlyChange: 0), 0));
    }

    [Fact]
    public void LzwDecodesTheLastCodeAtTheEndOfTheData()
    {
        // eight 9-bit codes without end-of-data code fill exactly nine bytes
        var encoded = Pack(9, 45, 45, 45, 45, 45, 45, 45, 45);
        Assert.Equal(9, encoded.Length);
        Assert.Equal("--------", Encoding.ASCII.GetString(LzwFilter.Decode(encoded)));
    }

    [Theory]
    [InlineData(new[] { 258 }, "")] // the first code refers to an entry that is not there yet
    [InlineData(new[] { 256, 258 }, "")]
    [InlineData(new[] { 65, 300, 66 }, "A")] // a code beyond the next entry
    [InlineData(new[] { 65, 66, 257, 67 }, "AB")] // nothing after the end-of-data code
    public void LzwStopsAtInvalidCodes(int[] codes, string expected) =>
        Assert.Equal(expected, Encoding.ASCII.GetString(LzwFilter.Decode(Pack(9, codes))));

    [Theory]
    [InlineData("LZWDecode", 0)]
    [InlineData("LZW", 1)]
    public void LzwDecodeParametersSetTheEarlyChange(string filter, int earlyChange)
    {
        var data = LzwData(5_000);
        var parms = new PdfDictionary();
        parms.Set(PdfName.EarlyChange, earlyChange);
        Assert.Equal(data, StreamFilters.DecodeOne(LzwEncode(data, out _, earlyChange), PdfName.Get(filter), parms));
    }

    [Fact]
    public void RunLengthDecode()
    {
        var encoded = new byte[] { 2, (byte)'a', (byte)'b', (byte)'c', 254, (byte)'x', 128 };
        Assert.Equal("abcxxx", Encoding.ASCII.GetString(RunLengthFilter.Decode(encoded)));
    }

    [Theory]
    [InlineData(new byte[] { 0, (byte)'a', 128, 1, (byte)'b', (byte)'c' }, "a")] // nothing after the end-of-data byte
    [InlineData(new byte[] { 0, (byte)'a' }, "a")] // no end-of-data byte
    [InlineData(new byte[] { 5, (byte)'a', (byte)'b' }, "ab")] // a literal run that is cut off
    [InlineData(new byte[] { 0, (byte)'a', 255 }, "a")] // a repeated run without its byte
    [InlineData(new byte[] { 255, (byte)'y' }, "yy")]
    public void RunLengthDecodesEdgeCases(byte[] encoded, string expected) =>
        Assert.Equal(expected, Encoding.ASCII.GetString(RunLengthFilter.Decode(encoded)));

    [Fact]
    public void RunLengthDecodesTheLongestRuns()
    {
        var literal = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
        Assert.Equal([.. literal, .. Enumerable.Repeat((byte)'x', 128)], RunLengthFilter.Decode([127, .. literal, 129, (byte)'x']));
    }

    [Theory]
    [InlineData("FlateDecode")]
    [InlineData("LZWDecode")]
    [InlineData("RunLengthDecode")]
    public void DecodedDataIsLimited(string filter)
    {
        var data = new byte[40 * 128];
        byte[] encoded = filter switch
        {
            "FlateDecode" => FlateFilter.Encode(data),
            "LZWDecode" => LzwEncode(data, out _),
            _ => [.. Enumerable.Range(0, 40).SelectMany(_ => new byte[] { 129, 0 })],
        };
        Assert.Equal(data.Length, StreamFilters.DecodeOne(encoded, PdfName.Get(filter), null).Length);
        using (PdfLimits.Use(PdfLimits.Default with { MaxDecodedStreamSize = 1_000 }))
            Assert.Throws<PdfException>(() => StreamFilters.DecodeOne(encoded, PdfName.Get(filter), null));
    }

    [Fact]
    public void TheNumberOfFiltersIsLimited()
    {
        var dict = new PdfDictionary { [PdfName.Filter] = new PdfArray(PdfName.ASCIIHexDecode, PdfName.ASCIIHexDecode, PdfName.ASCIIHexDecode) };
        var data = AsciiHexFilter.Encode(AsciiHexFilter.Encode("A"u8.ToArray()));
        using (PdfLimits.Use(PdfLimits.Default with { MaxFiltersPerStream = 2 }))
            Assert.Throws<PdfException>(() => StreamFilters.Decode(AsciiHexFilter.Encode(data), dict, out _));
        using (PdfLimits.Use(PdfLimits.Default with { MaxFiltersPerStream = 3 }))
            Assert.Equal("A"u8.ToArray(), StreamFilters.Decode(AsciiHexFilter.Encode(data), dict, out _));
    }

    private static PdfDictionary Parms(int predictor, int colors = 1, int bitsPerComponent = 8, int columns = 1)
    {
        var parms = new PdfDictionary();
        parms.Set(PdfName.Predictor, predictor);
        parms.Set(PdfName.Colors, colors);
        parms.Set(PdfName.BitsPerComponent, bitsPerComponent);
        parms.Set(PdfName.Columns, columns);
        return parms;
    }

    [Fact]
    public void PngUpPredictor()
    {
        // two rows of 3 bytes; second row uses "Up" filter
        var raw = new byte[] { 0, 1, 2, 3, 2, 1, 1, 1 };
        var parms = new PdfDictionary();
        parms.Set(PdfName.Predictor, 12);
        parms.Set(PdfName.Columns, 3);
        Assert.Equal(new byte[] { 1, 2, 3, 2, 3, 4 }, Predictor.Apply(raw, parms));
    }

    /// <summary>The Paeth predictor of the PNG specification, 9.4.</summary>
    [Theory]
    [InlineData(20, 10, 10, 20)] // a is nearest
    [InlineData(10, 20, 10, 20)] // b is nearest
    [InlineData(5, 15, 10, 10)] // c is nearest
    [InlineData(12, 0, 8, 0)] // b and c are equally near: b
    [InlineData(0, 12, 8, 0)] // a and c are equally near: a
    [InlineData(100, 200, 250, 100)]
    [InlineData(255, 0, 255, 0)]
    public void PaethPredictsTheNearestNeighbor(int a, int b, int c, int expected) =>
        Assert.Equal(expected, Predictor.Paeth(a, b, c));

    /// <summary>PNG filtering (PNG specification, 9.2), with filter type <c>types[r % types.Length]</c> for row r.</summary>
    private static byte[] PngEncode(byte[] data, int rowLength, int bytesPerPixel, int[] types)
    {
        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            if (pa <= pb && pa <= pc) return a;
            return pb <= pc ? b : c;
        }
        var output = new List<byte>();
        var prior = new byte[rowLength];
        for (int r = 0; r * rowLength < data.Length; r++)
        {
            var row = data.AsSpan(r * rowLength, rowLength);
            int type = types[r % types.Length];
            output.Add((byte)type);
            for (int i = 0; i < rowLength; i++)
            {
                int a = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0, b = prior[i], c = i >= bytesPerPixel ? prior[i - bytesPerPixel] : 0;
                int predicted = type switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => 0 };
                output.Add((byte)(row[i] - predicted));
            }
            row.CopyTo(prior);
        }
        return output.ToArray();
    }

    [Theory]
    [InlineData(1, 8, 7)]
    [InlineData(3, 8, 5)]
    [InlineData(3, 16, 4)] // 6 bytes per pixel
    [InlineData(3, 4, 5)] // 2 bytes per pixel
    [InlineData(1, 1, 13)] // 1 byte per pixel
    public void PngPredictorsAreReversed(int colors, int bitsPerComponent, int columns)
    {
        int rowLength = (colors * bitsPerComponent * columns + 7) / 8;
        int bytesPerPixel = (colors * bitsPerComponent + 7) / 8; // rounded up (PNG specification, 9.2)
        var data = new byte[12 * rowLength];
        new Random(colors * 100 + bitsPerComponent).NextBytes(data);
        var encoded = PngEncode(data, rowLength, bytesPerPixel, [4, 3, 2, 1, 0, 1, 2, 3, 4, 3, 1, 4]);
        Assert.Equal(data, Predictor.Apply(encoded, Parms(15, colors, bitsPerComponent, columns)));
    }

    /// <summary>
    /// TIFF predictor 2 (TIFF 6.0, section 14): every sample but the first <paramref name="colors"/> of a row replaced by
    /// its difference to the sample of the same component before it. Rows are whole bytes; the bits after the last
    /// sample of a row and a partial row at the end stay as they are. Ghostscript reads the data of this encoder as an
    /// image pixel for pixel, with 1 and 3 colors of 1, 2, 4, 8 and 16 bits.
    /// </summary>
    private static byte[] TiffEncode(byte[] data, int colors, int bitsPerComponent, int columns)
    {
        int rowLength = (colors * bitsPerComponent * columns + 7) / 8, count = colors * columns, mask = (1 << bitsPerComponent) - 1;
        var output = (byte[])data.Clone();
        for (int start = 0; start + rowLength <= data.Length; start += rowLength)
        {
            string bits = string.Concat(data.Skip(start).Take(rowLength).Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));
            var samples = Enumerable.Range(0, count).Select(s => Convert.ToInt32(bits.Substring(s * bitsPerComponent, bitsPerComponent), 2)).ToArray();
            var differences = samples.Select((v, s) => s < colors ? v : (v - samples[s - colors]) & mask);
            string encoded = string.Concat(differences.Select(d => Convert.ToString(d, 2).PadLeft(bitsPerComponent, '0'))) + bits[(count * bitsPerComponent)..];
            for (int i = 0; i < rowLength; i++) output[start + i] = Convert.ToByte(encoded.Substring(i * 8, 8), 2);
        }
        return output;
    }

    [Theory]
    [InlineData(1, 8, 7)]
    [InlineData(3, 8, 5)]
    [InlineData(2, 16, 5)]
    [InlineData(1, 16, 3)]
    [InlineData(1, 1, 13)] // the bits after the last sample stay as they are
    [InlineData(3, 1, 11)]
    [InlineData(1, 2, 9)]
    [InlineData(4, 2, 3)]
    [InlineData(1, 4, 3)]
    [InlineData(3, 4, 5)]
    public void TiffPredictorIsReversed(int colors, int bitsPerComponent, int columns)
    {
        int rowLength = (colors * bitsPerComponent * columns + 7) / 8;
        var data = new byte[6 * rowLength + rowLength - 1]; // and a partial row
        new Random(colors * 100 + bitsPerComponent).NextBytes(data);
        var encoded = TiffEncode(data, colors, bitsPerComponent, columns);
        Assert.NotEqual(data, encoded);
        Assert.Equal(data, Predictor.Apply(encoded, Parms(2, colors, bitsPerComponent, columns)));
    }

    [Theory]
    [InlineData(1, 8, new byte[] { 0b11001000 }, new byte[] { 0b10001111 })] // a single row of 1-bit samples
    [InlineData(16, 2, new byte[] { 0x01, 0xFF, 0xFF, 0x02 }, new byte[] { 0x01, 0xFF, 0x01, 0x01 })] // with a carry
    public void TiffPredictorAddsTheSamples(int bitsPerComponent, int columns, byte[] encoded, byte[] expected) =>
        Assert.Equal(expected, Predictor.Apply(encoded, Parms(2, 1, bitsPerComponent, columns)));

    [Fact]
    public void PredictorsLeaveTheDataAsItIsWithoutPredictionOrWithInconsistentParameters()
    {
        byte[] data = [1, 2, 3, 4, 5, 6];
        Assert.Equal(data, Predictor.Apply(data, null));
        Assert.Equal(data, Predictor.Apply(data, new PdfDictionary()));
        Assert.Equal(data, Predictor.Apply(data, Parms(1, 1, 8, 2)));
        Assert.Equal(data, Predictor.Apply(data, Parms(2, 1, 8, 7))); // shorter than a row
        Assert.Equal(data, Predictor.Apply(data, Parms(12, 1, 8, 7)));
    }

    [Theory]
    [InlineData("DecodeParms")]
    [InlineData("DP")]
    public void DecodeParametersBelongToTheFilterAtTheSameIndex(string key)
    {
        var data = new byte[3 * 4];
        new Random(3).NextBytes(data);
        var encoded = AsciiHexFilter.Encode(FlateFilter.Encode(PngEncode(data, 4, 1, [1, 2, 4])));
        var dict = new PdfDictionary
        {
            [PdfName.Filter] = new PdfArray(PdfName.ASCIIHexDecode, PdfName.FlateDecode),
            [PdfName.Get(key)] = new PdfArray(PdfNull.Instance, Parms(12, 1, 8, 4)),
        };
        Assert.Equal(data, StreamFilters.Decode(encoded, dict, out var remaining));
        Assert.Null(remaining);
    }

    [Fact]
    public void StreamWithFilterChain()
    {
        var data = Encoding.ASCII.GetBytes("filter chain test");
        var flate = FlateFilter.Encode(data);
        var hex = AsciiHexFilter.Encode(flate);
        var stream = new PdfStream();
        stream[PdfName.Filter] = new PdfArray(PdfName.ASCIIHexDecode, PdfName.FlateDecode);
        stream.SetRawBytes(hex);
        Assert.Equal(data, stream.GetBytes());
    }
}
