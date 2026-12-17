using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.PostScript;
using MiPdf.Rendering;

namespace MiPdf.Tests.Core;

/// <summary>
/// The members of .NET that the libraries call and netstandard2.0 lacks. On .NET 8 and 10 these tests run against .NET
/// itself, on .NET Framework and Mono against the polyfills of the netstandard2.0 build (src/*/Polyfills): the same
/// expectations for both, so a polyfill that behaves otherwise than .NET fails here.
/// </summary>
public class BclParityTests
{
    private static readonly byte[] Abc = Encoding.ASCII.GetBytes("abc");

    [Fact]
    public void BitOperationsCountShiftAndRotate()
    {
        var random = new Random(1);
        var values = new List<uint> { 0, 1, 2, 3, 0x80000000, 0xFFFFFFFF, 0x7FFFFFFF, 0x10000 };
        for (int i = 0; i < 2000; i++) values.Add((uint)random.Next() ^ ((uint)random.Next() << 1));
        foreach (uint v in values)
        {
            int ones = 0, trailing = 0, leading = 0;
            for (int bit = 0; bit < 32; bit++) ones += (int)(v >> bit) & 1;
            while (trailing < 32 && ((v >> trailing) & 1) == 0) trailing++;
            while (leading < 32 && ((v << leading) & 0x80000000u) == 0) leading++;
            Assert.Equal(ones, BitOperations.PopCount(v));
            Assert.Equal(trailing, BitOperations.TrailingZeroCount(v));
            Assert.Equal(leading, BitOperations.LeadingZeroCount(v));
            Assert.Equal(v == 0 ? 0 : 31 - leading, BitOperations.Log2(v));
            foreach (int offset in new[] { 0, 1, 7, 31, 32, 33, -1 })
            {
                int s = offset & 31;
                Assert.Equal(s == 0 ? v : (v << s) | (v >> (32 - s)), BitOperations.RotateLeft(v, offset));
            }
        }
    }

    [Fact]
    public void ReferenceEqualityComparerComparesReferences()
    {
        string a = new('x', 3), b = new('x', 3);
        var comparer = ReferenceEqualityComparer.Instance;
        Assert.False(comparer.Equals(a, b));
        Assert.True(comparer.Equals(a, a));
        Assert.True(comparer.Equals(null, null));
        Assert.Equal(RuntimeHelpers.GetHashCode(a), comparer.GetHashCode(a));
        Assert.Equal(0, comparer.GetHashCode(null));
        Assert.Equal(2, new HashSet<object>(comparer) { a, b }.Count);
    }

    [Fact]
    public void FixedTimeEqualsComparesLengthAndContent()
    {
        Assert.True(CryptographicOperations.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }));
        Assert.False(CryptographicOperations.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 4 }));
        Assert.False(CryptographicOperations.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2 }));
        Assert.False(CryptographicOperations.FixedTimeEquals(new byte[] { 0x00 }, new byte[] { 0x80 }));
        Assert.True(CryptographicOperations.FixedTimeEquals(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void RunesAndUnpairedSurrogates()
    {
        var runes = "a\U0001F600\uD800b\uDC00".EnumerateRunes().ToList();
        Assert.Equal(new[] { 'a', 0x1F600, 0xFFFD, 'b', 0xFFFD }, runes.Select(r => r.Value));
        Assert.Equal(new[] { 1, 2, 1, 1, 1 }, runes.Select(r => r.Utf16SequenceLength));
        Assert.Equal("\U0001F600", runes[1].ToString());
        Assert.Equal(new Rune(0x1F600), runes[1]);
        Assert.True(runes[1].Equals((object)new Rune(0x1F600)));
        Assert.False(runes[1].Equals("x"));
        Assert.Equal(0x1F600, runes[1].GetHashCode());
        Assert.Empty("".EnumerateRunes());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rune(0xD800));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rune(0x110000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rune(-1));
    }

    [Fact]
    public void Latin1EncodesEachCharacterInOneByte()
    {
        var latin1 = Encoding.Latin1;
        Assert.Equal(28591, latin1.CodePage);
        Assert.Equal("iso-8859-1", latin1.WebName);
        Assert.Equal(new byte[] { 0x41, 0xE4, 0xFF, 0x41, 0x3F }, latin1.GetBytes("AäÿĀ€"));
        var all = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        string text = latin1.GetString(all);
        Assert.Equal(new string(all.Select(b => (char)b).ToArray()), text);
        Assert.Equal(all, latin1.GetBytes(text));
        Assert.Equal(256, latin1.GetByteCount(text));
        Assert.Equal(256, latin1.GetCharCount(all));
        // a character outside Latin-1 is its best fit or a question mark, each half of a pair of surrogates too
        Assert.Equal("-\"Ll.?", latin1.GetString(latin1.GetBytes("\u2013\u201C\u0141\u0142\u2026\u20AC")));
        Assert.Equal(new byte[] { 0x61, 0x3F, 0x3F, 0x62 }, latin1.GetBytes("a\U0001F600b"));
        Assert.Equal(4, latin1.GetByteCount("a\U0001F600b"));
        Assert.Equal(new byte[] { 0x3F, 0x3F }, latin1.GetBytes("\uDC00\uD800"));
        // every UTF-16 code unit, as .NET 8 and 10 encode them
        var units = new string(Enumerable.Range(0, 0x10000).Select(i => (char)i).ToArray());
        var encoded = latin1.GetBytes(units);
        Assert.Equal(0x10000, encoded.Length);
        Assert.Equal("392022EB20655EE51EB3236F435CBFE51EF75DAB727D81E5622F33E2E76BEFEA", Convert.ToHexString(SHA256.HashData(encoded)));
        Assert.Equal(6, latin1.GetMaxByteCount(5));
        Assert.Equal(5, latin1.GetMaxCharCount(5));
        Assert.Equal("charCount", Assert.Throws<ArgumentOutOfRangeException>(() => latin1.GetMaxByteCount(-1)).ParamName);
        Assert.Equal("byteCount", Assert.Throws<ArgumentOutOfRangeException>(() => latin1.GetMaxCharCount(-1)).ParamName);
    }

    [Fact]
    public void ClampAndIsFinite()
    {
        Assert.Equal(5, Math.Clamp(7, 0, 5));
        Assert.Equal(0, Math.Clamp(-1, 0, 5));
        Assert.Equal(3, Math.Clamp(3, 0, 5));
        Assert.Equal(5u, Math.Clamp(7u, 0u, 5u));
        Assert.Equal(-5L, Math.Clamp(-7L, -5L, 5L));
        Assert.Equal((byte)5, Math.Clamp((byte)7, (byte)0, (byte)5));
        Assert.Equal(1f, Math.Clamp(2f, 0f, 1f));
        Assert.Equal(0.5, Math.Clamp(0.5, 0.0, 1.0));
        Assert.True(double.IsNaN(Math.Clamp(double.NaN, 0.0, 1.0)));
        Assert.True(float.IsNaN(Math.Clamp(float.NaN, 0f, 1f)));
        Assert.Equal(1.0, Math.Clamp(2.0, double.NaN, 1.0)); // a NaN bound does not throw
        // as .NET: min greater than max throws
        Assert.Throws<ArgumentException>(() => Math.Clamp(1, 2, 1));
        Assert.Throws<ArgumentException>(() => Math.Clamp(1u, 2u, 1u));
        Assert.Throws<ArgumentException>(() => Math.Clamp(1L, 2L, 1L));
        Assert.Throws<ArgumentException>(() => Math.Clamp((byte)1, (byte)2, (byte)1));
        Assert.Throws<ArgumentException>(() => Math.Clamp(1f, 2f, 1f));
        Assert.Throws<ArgumentException>(() => Math.Clamp(1.0, 2.0, 1.0));

        Assert.True(double.IsFinite(double.MaxValue));
        Assert.False(double.IsFinite(double.NaN));
        Assert.False(double.IsFinite(double.NegativeInfinity));
        Assert.True(float.IsFinite(float.Epsilon));
        Assert.False(float.IsFinite(float.PositiveInfinity));
        Assert.False(float.IsFinite(float.NaN));
    }

    [Fact]
    public void ThrowHelpersNameTheArgument()
    {
        object? missing = null;
        string? none = null, empty = "", blank = " \t";
        int small = 1;
        Assert.Equal("missing", Assert.Throws<ArgumentNullException>(() => ArgumentNullException.ThrowIfNull(missing)).ParamName);
        ArgumentNullException.ThrowIfNull("x");
        Assert.Equal("none", Assert.Throws<ArgumentNullException>(() => ArgumentException.ThrowIfNullOrEmpty(none)).ParamName);
        Assert.Equal("empty", Assert.Throws<ArgumentException>(() => ArgumentException.ThrowIfNullOrEmpty(empty)).ParamName);
        ArgumentException.ThrowIfNullOrEmpty(" ");
        Assert.Equal("none", Assert.Throws<ArgumentNullException>(() => ArgumentException.ThrowIfNullOrWhiteSpace(none)).ParamName);
        Assert.Equal("blank", Assert.Throws<ArgumentException>(() => ArgumentException.ThrowIfNullOrWhiteSpace(blank)).ParamName);
        ArgumentException.ThrowIfNullOrWhiteSpace("a");
        var range = Assert.Throws<ArgumentOutOfRangeException>(() => ArgumentOutOfRangeException.ThrowIfLessThan(small, 2));
        Assert.Equal("small", range.ParamName);
        Assert.Equal(1, range.ActualValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(2, 2);
    }

    [Fact]
    public void AsciiCharacterClasses()
    {
        for (int i = 0; i <= 0xFFFF; i++)
        {
            char c = (char)i;
            bool digit = c is >= '0' and <= '9', letter = c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');
            Assert.Equal(digit, char.IsAsciiDigit(c));
            Assert.Equal(letter, char.IsAsciiLetter(c));
            Assert.Equal(digit || letter, char.IsAsciiLetterOrDigit(c));
        }
    }

    [Fact]
    public void IntegersFromSpans()
    {
        Assert.Equal(-42, int.Parse("-42".AsSpan(), CultureInfo.InvariantCulture));
        Assert.Equal(42, int.Parse(" 42 ".AsSpan()));
        Assert.Throws<FormatException>(() => int.Parse("4x".AsSpan(), CultureInfo.InvariantCulture));
        Assert.Throws<OverflowException>(() => int.Parse("2147483648".AsSpan(), CultureInfo.InvariantCulture));
        Assert.True(int.TryParse("123".AsSpan(), out int value) && value == 123);
        Assert.False(int.TryParse("".AsSpan(), out _));
        Assert.True(int.TryParse("ff".AsSpan(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value) && value == 255);
        Assert.False(int.TryParse("-1".AsSpan(), NumberStyles.None, CultureInfo.InvariantCulture, out _));
        Assert.True(int.TryParse("-17"u8, out value) && value == -17);
        Assert.True(int.TryParse("2147483647"u8, out value) && value == int.MaxValue);
        Assert.False(int.TryParse("1.5"u8, out _));
        Assert.False(int.TryParse("99999999999"u8, out _));
        Assert.False(int.TryParse(ReadOnlySpan<byte>.Empty, out _));
    }

    [Fact]
    public void JoinHexAndHashes()
    {
        Assert.Equal("a,b,", string.Join(',', (IEnumerable<string?>)new List<string?> { "a", "b", null }));
        Assert.Equal("a;b", string.Join(';', "a", "b"));
        Assert.Equal("", string.Join(',', Array.Empty<string>()));

        Assert.Equal("00FF10AB", Convert.ToHexString(new byte[] { 0, 255, 16, 171 }));
        Assert.Equal("FF10", Convert.ToHexString(new byte[] { 0, 255, 16, 171 }, 1, 2));
        Assert.Equal("AB", Convert.ToHexString(new ReadOnlySpan<byte>(new byte[] { 171 })));
        Assert.Equal("", Convert.ToHexString(Array.Empty<byte>()));
        Assert.Equal(new byte[] { 0, 255, 16, 171 }, Convert.FromHexString("00ff10AB"));
        Assert.Equal(new byte[] { 0xAB }, Convert.FromHexString("ab".AsSpan()));
        Assert.Empty(Convert.FromHexString(""));
        foreach (var bad in new[] { "abc", "zz", " a", "+a", "a-" })
            Assert.Throws<FormatException>(() => Convert.FromHexString(bad));
        Assert.Throws<ArgumentNullException>(() => Convert.FromHexString((string)null!));
        Assert.Throws<ArgumentNullException>(() => Convert.ToHexString((byte[])null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => Convert.ToHexString(new byte[2], 1, 2));

        Assert.Equal("900150983CD24FB0D6963F7D28E17F72", Convert.ToHexString(MD5.HashData(Abc)));
        Assert.Equal("900150983CD24FB0D6963F7D28E17F72", Convert.ToHexString(MD5.HashData(Abc.AsSpan())));
        Assert.Equal("A9993E364706816ABA3E25717850C26C9CD0D89D", Convert.ToHexString(SHA1.HashData(Abc)));
        Assert.Equal("A9993E364706816ABA3E25717850C26C9CD0D89D", Convert.ToHexString(SHA1.HashData(Abc.AsSpan())));
        const string sha256 = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(Abc)));
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(Abc.AsSpan())));
        var destination = new byte[40];
        Assert.Equal(32, SHA256.HashData(Abc, destination));
        Assert.Equal(sha256, Convert.ToHexString(destination, 0, 32));
        Assert.Throws<ArgumentException>(() => SHA256.HashData(Abc, new byte[31]));
        const string sha384 = "CB00753F45A35E8BB5A03D699AC65007272C32AB0EDED1631A8B605A43FF5BED8086072BA1E7CC2358BAECA134C825A7";
        Assert.Equal(sha384, Convert.ToHexString(SHA384.HashData(Abc)));
        Assert.Equal(sha384, Convert.ToHexString(SHA384.HashData(Abc.AsSpan())));
        const string sha512 = "DDAF35A193617ABACC417349AE20413112E6FA4E89A97EA20A9EEEE64B55D39A2192992A274FC1A836BA3C23A3FEEBBD454D4423643CE80E2A9AC94FA54CA49F";
        Assert.Equal(sha512, Convert.ToHexString(SHA512.HashData(Abc)));
        Assert.Equal(sha512, Convert.ToHexString(SHA512.HashData(Abc.AsSpan())));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("ab"u8);
        hash.AppendData(new byte[] { (byte)'c' }.AsSpan());
        Assert.Equal(sha256, Convert.ToHexString(hash.GetHashAndReset()));
    }

    [Fact]
    public void RandomBytesArraysAndEnums()
    {
        var a = RandomNumberGenerator.GetBytes(32);
        Assert.Equal(32, a.Length);
        Assert.NotEqual(a, RandomNumberGenerator.GetBytes(32));
        Assert.Empty(RandomNumberGenerator.GetBytes(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RandomNumberGenerator.GetBytes(-1));
        var filled = new byte[64];
        RandomNumberGenerator.Fill(filled);
        Assert.Contains(filled, b => b != 0);

        Assert.Equal(0x7FFFFFC7, Array.MaxLength);
        var array = new int[5];
        Array.Fill(array, 7);
        Assert.Equal(new[] { 7, 7, 7, 7, 7 }, array);
        Array.Fill(array, 1, 1, 2);
        Assert.Equal(new[] { 7, 1, 1, 7, 7 }, array);
        Array.Fill(array, 2, 5, 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => Array.Fill(array, 1, 4, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Array.Fill(array, 1, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Array.Fill(array, 1, 6, 0));
        Assert.Throws<ArgumentNullException>(() => Array.Fill((int[])null!, 1));
        Assert.Throws<ArgumentNullException>(() => Array.Fill((int[])null!, 1, 0, 0));
        Array.Clear(array);
        Assert.Equal(new int[5], array);
        Assert.Throws<ArgumentNullException>(() => Array.Clear(null!));

        Assert.True(Enum.IsDefined(DayOfWeek.Friday));
        Assert.False(Enum.IsDefined((DayOfWeek)7));
        Assert.Equal(DayOfWeek.Monday, Enum.Parse<DayOfWeek>("Monday"));
        Assert.Equal(DayOfWeek.Monday, Enum.Parse<DayOfWeek>("1"));
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden, Enum.Parse<FileAttributes>("ReadOnly, Hidden"));
        Assert.Throws<ArgumentException>(() => Enum.Parse<DayOfWeek>("monday"));

        Assert.Equal(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), OperatingSystem.IsWindows());
        Assert.Equal(RuntimeInformation.IsOSPlatform(OSPlatform.OSX), OperatingSystem.IsMacOS());
        Assert.False(OperatingSystem.IsBrowser());
    }

    [Fact]
    public void DictionariesStacksQueuesAndSets()
    {
        var (key, value) = new KeyValuePair<string, int>("a", 1);
        Assert.Equal(("a", 1), (key, value));
        var dictionary = new Dictionary<string, int>();
        Assert.True(dictionary.TryAdd("a", 1));
        Assert.False(dictionary.TryAdd("a", 2));
        Assert.Equal(1, dictionary["a"]);
        Assert.Throws<ArgumentNullException>(() => dictionary.TryAdd(null!, 3));
        Assert.Equal(1, dictionary.GetValueOrDefault("a"));
        Assert.Equal(0, dictionary.GetValueOrDefault("b"));
        Assert.True(dictionary.Remove("a", out int removed));
        Assert.Equal(1, removed);
        Assert.False(dictionary.Remove("a", out removed));
        Assert.Equal(0, removed);

        var stack = new Stack<int>();
        Assert.False(stack.TryPop(out _));
        stack.Push(5);
        Assert.True(stack.TryPop(out int popped));
        Assert.Equal(5, popped);
        var queue = new Queue<string>();
        Assert.False(queue.TryDequeue(out var nothing));
        Assert.Null(nothing);
        queue.Enqueue("x");
        Assert.True(queue.TryDequeue(out var first));
        Assert.Equal("x", first);

        var set = new[] { 1, 2, 2, 3 }.ToHashSet();
        Assert.Equal(new[] { 1, 2, 3 }, set.OrderBy(x => x));
    }

    [Fact]
    public void LinqAsInDotNet()
    {
        // the first of equal elements; an empty source gives null, or throws for a value type
        var words = new[] { "bb", "a", "ccc", "dd", "e", "fff" };
        Assert.Equal("ccc", words.MaxBy(w => w.Length));
        Assert.Equal("a", words.MinBy(w => w.Length));
        Assert.Null(Array.Empty<string>().MaxBy(w => w.Length));
        Assert.Null(Array.Empty<string>().MinBy(w => w.Length));
        Assert.Throws<InvalidOperationException>(() => Array.Empty<int>().MaxBy(x => x));
        Assert.Throws<InvalidOperationException>(() => Array.Empty<int>().MinBy(x => x));
        Assert.Throws<ArgumentNullException>(() => ((string[])null!).MaxBy(w => w.Length));
        // null keys count only if all keys are null
        var items = new (string Name, string? Key)[] { ("x", null), ("y", "b"), ("z", "a"), ("w", null) };
        Assert.Equal("z", items.MinBy(i => i.Key).Name);
        Assert.Equal("y", items.MaxBy(i => i.Key).Name);
        var unkeyed = new (string Name, string? Key)[] { ("p", null), ("q", null) };
        Assert.Equal("p", unkeyed.MinBy(i => i.Key).Name);
        Assert.Equal("p", unkeyed.MaxBy(i => i.Key).Name);
        int?[] numbers = { null, 3, 1, null };
        Assert.Equal(1, numbers.MinBy(x => x));
        Assert.Equal(3, numbers.MaxBy(x => x));
        Assert.Null(new int?[] { null }.MinBy(x => x));

        Assert.Equal(new[] { (1, "a"), (2, "b") }, new[] { 1, 2, 3 }.Zip(new[] { "a", "b" }));
        Assert.Equal(5, new[] { 1, 2 }.FirstOrDefault(x => x > 3, 5));
        Assert.Equal(2, new[] { 1, 2 }.FirstOrDefault(x => x > 1, 5));
        Assert.Equal(9, Array.Empty<int>().FirstOrDefault(9));
        Assert.Equal(1, new[] { 1 }.FirstOrDefault(9));
    }

    [Fact]
    public void StringsAsInDotNet()
    {
        Assert.True("abc".Contains('b'));
        Assert.False("abc".Contains('d'));
        Assert.True("ABC".Contains("bc", StringComparison.OrdinalIgnoreCase));
        Assert.False("ABC".Contains("bc", StringComparison.Ordinal));
        Assert.True("ABC".Contains('b', StringComparison.OrdinalIgnoreCase));
        Assert.True("abc".StartsWith('a'));
        Assert.False("".StartsWith('a'));
        Assert.True("abc".EndsWith('c'));
        Assert.False("".EndsWith('c'));
        Assert.Equal(new[] { "a", "", "b" }, "a,,b".Split(',', StringSplitOptions.None));
        Assert.Equal(new[] { "a", "b" }, "a,,b".Split(',', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(new[] { "a", "b,c" }, "a,b,c".Split(',', 2));
        Assert.Equal(new[] { "a", "b,c" }, "a,b,c".Split(',', 2, StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal("x-y-z", "x--y--z".Replace("--", "-", StringComparison.Ordinal));
        Assert.Equal("a-b-", "aXbx".Replace("x", "-", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("ac", "abc".Replace("b", null, StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => "abc".Replace("", "x", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentException>(() => "abc".Replace("", "x", StringComparison.Ordinal));
        Assert.Throws<ArgumentNullException>(() => "abc".Replace(null!, "x", StringComparison.Ordinal));

        Assert.Equal("abc".GetHashCode(StringComparison.OrdinalIgnoreCase), "ABC".GetHashCode(StringComparison.OrdinalIgnoreCase));
        Assert.Equal(StringComparer.Ordinal.GetHashCode("abc"), "abc".GetHashCode(StringComparison.Ordinal));
        Assert.Equal(StringComparer.InvariantCultureIgnoreCase.GetHashCode("abc"), "ABC".GetHashCode(StringComparison.InvariantCultureIgnoreCase));
        Assert.Equal(StringComparer.InvariantCulture.GetHashCode("abc"), "abc".GetHashCode(StringComparison.InvariantCulture));
        Assert.Equal(StringComparer.CurrentCulture.GetHashCode("abc"), "abc".GetHashCode(StringComparison.CurrentCulture));
        Assert.Equal(StringComparer.CurrentCultureIgnoreCase.GetHashCode("abc"), "ABC".GetHashCode(StringComparison.CurrentCultureIgnoreCase));
        Assert.Equal("comparisonType", Assert.Throws<ArgumentException>(() => "abc".GetHashCode((StringComparison)99)).ParamName);
    }

    [Fact]
    public void SpansEncodingsAndStreams()
    {
        Assert.Equal(2, "aa-b".AsSpan().IndexOfAnyExceptInRange('a', 'b'));
        Assert.Equal(-1, "abc".AsSpan().IndexOfAnyExceptInRange('a', 'z'));
        Assert.Equal(1, new byte[] { 0, 1, 0 }.AsSpan().IndexOfAnyExcept((byte)0));
        Assert.Equal(-1, ((ReadOnlySpan<byte>)new byte[] { 0, 0 }).IndexOfAnyExcept((byte)0));
        var sorted = new[] { 3, 1, 2, 5, 4 };
        sorted.AsSpan(1, 3).Sort(Comparer<int>.Default);
        Assert.Equal(new[] { 3, 1, 2, 5, 4 }, sorted);
        sorted.AsSpan().Sort(Comparer<int>.Default);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, sorted);

        var utf8 = Encoding.UTF8;
        var bytes = new byte[] { 0xC3, 0xA4, 0x62 };
        Assert.Equal("äb", utf8.GetString(bytes.AsSpan()));
        Assert.Equal(3, utf8.GetByteCount("äb".AsSpan()));
        var buffer = new byte[4];
        Assert.Equal(3, utf8.GetBytes("äb".AsSpan(), buffer));
        Assert.Equal(new byte[] { 0xC3, 0xA4, 0x62, 0 }, buffer);
        Assert.Throws<ArgumentException>(() => utf8.GetBytes("äb".AsSpan(), new byte[2]));

        var output = new MemoryStream();
        output.Write(new byte[] { 1, 2, 3 }.AsSpan(1));
        output.Write(ReadOnlySpan<byte>.Empty);
        Assert.Equal(new byte[] { 2, 3 }, output.ToArray());
        var trickle = new TrickleStream(new byte[] { 1, 2, 3, 4, 5 });
        var read = new byte[6];
        trickle.ReadExactly(read, 1, 4);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4, 0 }, read);
        trickle.ReadExactly(read, 0, 0);
        Assert.Throws<EndOfStreamException>(() => trickle.ReadExactly(read, 0, 2));
        var span = new byte[2];
        new TrickleStream(new byte[] { 7, 8, 9 }).ReadExactly(span.AsSpan());
        Assert.Equal(new byte[] { 7, 8 }, span);
        Assert.Throws<EndOfStreamException>(() => new TrickleStream(new byte[] { 7 }).ReadExactly(span.AsSpan()));

        var h1 = new HashCode();
        h1.AddBytes(new byte[] { 1, 2, 3 });
        var h2 = new HashCode();
        h2.AddBytes(new byte[] { 1, 2, 3 });
        Assert.Equal(h1.ToHashCode(), h2.ToHashCode());

        var list = new List<int> { 1, 2, 3 };
        Assert.Equal(new[] { 1, 2, 3 }, CollectionsMarshal.AsSpan(list).ToArray());
        Assert.True(CollectionsMarshal.AsSpan((List<int>?)null).IsEmpty);

        var table = new ConditionalWeakTable<object, string>();
        var owner = new object();
        table.AddOrUpdate(owner, "a");
        table.AddOrUpdate(owner, "b");
        Assert.True(table.TryGetValue(owner, out var stored));
        Assert.Equal("b", stored);
    }

    /// <summary>Returns at most one byte for each Read: ReadExactly must read on.</summary>
    private sealed class TrickleStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));
#if !NETFRAMEWORK
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1)]);
#endif
    }

    [Fact]
    public void MathFRoundsAsDotNet()
    {
        Assert.Equal(2f, MathF.Ceiling(1.5f));
        Assert.Equal(-1f, MathF.Ceiling(-1.5f));
        Assert.Equal(float.NegativeInfinity, 1 / MathF.Ceiling(-0.5f)); // -0
        Assert.Equal(-2f, MathF.Floor(-1.5f));
        Assert.Equal(0f, MathF.Floor(0.5f));
        Assert.Equal(-1f, MathF.Truncate(-1.5f));
        Assert.Equal(float.NegativeInfinity, 1 / MathF.Truncate(-0.5f)); // -0
        Assert.Equal(float.NegativeInfinity, 1 / MathF.Truncate(-0f));
        Assert.Equal(float.PositiveInfinity, 1 / MathF.Truncate(0.5f));
        Assert.Equal(float.NegativeInfinity, 1 / MathF.Floor(-0f));
        Assert.Equal(float.NegativeInfinity, 1 / MathF.Ceiling(-0f));
        Assert.True(float.IsNaN(MathF.Truncate(float.NaN)));
        Assert.Equal(float.NegativeInfinity, MathF.Truncate(float.NegativeInfinity));
        Assert.Equal(16777216f, MathF.Floor(16777217f));
        Assert.True(float.IsNaN(MathF.Floor(float.NaN)));
        Assert.Equal(float.NegativeInfinity, MathF.Ceiling(float.NegativeInfinity));
        Assert.Equal(float.MaxValue, MathF.Truncate(float.MaxValue));
    }

    [Fact]
    public void AesOneShotsWithTheVectorsOfNistSp80038A()
    {
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
        var iv = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var plain = Convert.FromHexString("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51");
        const string cbc = "7649ABAC8119B246CEE98E9B12E9197D5086CB9B507219EE95DB113A917678B2";
        var (mode, padding, ivBefore) = (aes.Mode, aes.Padding, aes.IV);
        Assert.Equal(cbc, Convert.ToHexString(aes.EncryptCbc(plain, iv, PaddingMode.None)));
        Assert.Equal(cbc, Convert.ToHexString(aes.EncryptCbc(plain.AsSpan(), iv.AsSpan(), PaddingMode.None)));
        Assert.Equal(plain, aes.DecryptCbc(Convert.FromHexString(cbc).AsSpan(), iv.AsSpan(), PaddingMode.None));
        Assert.Equal("3AD77BB40D7A3660A89ECAF32466EF97F5D3D58503B9699DE785895A96FDBAAF",
            Convert.ToHexString(aes.EncryptEcb(plain, PaddingMode.None)));
        var padded = aes.EncryptCbc(plain, iv);
        Assert.Equal(48, padded.Length);
        Assert.Equal(plain, aes.DecryptCbc(padded.AsSpan(), iv.AsSpan()));
        Assert.ThrowsAny<CryptographicException>(() => aes.DecryptCbc(padded.AsSpan(0, 16), iv.AsSpan(), PaddingMode.PKCS7));

        // the checks of .NET, in its order: the IV, then the length of the input
        Assert.Equal("iv", Assert.Throws<ArgumentException>(() => aes.EncryptCbc(plain.AsSpan(0, 15), iv.AsSpan(0, 8), PaddingMode.None)).ParamName);
        Assert.Equal("iv", Assert.Throws<ArgumentException>(() => aes.DecryptCbc(plain.AsSpan(0, 15), iv.AsSpan(0, 8), PaddingMode.None)).ParamName);
        Assert.Equal("plaintextLength", Assert.Throws<ArgumentException>(() => aes.EncryptCbc(plain.AsSpan(0, 15), iv.AsSpan(), PaddingMode.None)).ParamName);
        Assert.Equal("plaintextLength", Assert.Throws<ArgumentException>(() => aes.EncryptEcb(plain.AsSpan(0, 15).ToArray(), PaddingMode.None)).ParamName);
        Assert.Equal(16, aes.EncryptEcb(plain.AsSpan(0, 15).ToArray(), PaddingMode.PKCS7).Length);
        foreach (var p in new[] { PaddingMode.PKCS7, PaddingMode.None })
            Assert.Equal("The input data is not a complete block.", Assert.Throws<CryptographicException>(() => aes.DecryptCbc(padded.AsSpan(0, 15), iv.AsSpan(), p)).Message);
        // the padding of no data: CryptographicException, but on .NET 8 IndexOutOfRangeException (the libraries do not
        // ask for it, see EncryptionTests.AesDataOfLessThanOneBlockIsEmpty)
#if NET8_0
        Assert.Throws<IndexOutOfRangeException>(() => aes.DecryptCbc(ReadOnlySpan<byte>.Empty, iv.AsSpan(), PaddingMode.PKCS7));
#else
        Assert.Throws<CryptographicException>(() => aes.DecryptCbc(ReadOnlySpan<byte>.Empty, iv.AsSpan(), PaddingMode.PKCS7));
#endif
        Assert.Empty(aes.DecryptCbc(ReadOnlySpan<byte>.Empty, iv.AsSpan(), PaddingMode.None));
        Assert.Empty(aes.EncryptCbc(Array.Empty<byte>(), iv, PaddingMode.None));
        var empty = aes.EncryptCbc(Array.Empty<byte>(), iv);
        Assert.Equal(16, empty.Length);
        Assert.Empty(aes.DecryptCbc(empty.AsSpan(), iv.AsSpan()));
        // the one-shots leave the object as it was
        Assert.Equal((mode, padding), (aes.Mode, aes.Padding));
        Assert.Equal(ivBefore, aes.IV);
    }

    [Fact]
    public void ZLibStreamWritesAndChecksTheAdlerChecksum()
    {
        var random = new Random(7);
        var data = new byte[100_000]; // the first half random, the second half repetitive
        for (int i = 0; i < 50_000; i++) data[i] = (byte)random.Next(256);
        for (int i = 50_000; i < data.Length; i++) data[i] = (byte)"miPDFlib zlib "[i % 14];
        var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data, 0, 3);
            zlib.Write(data, 3, data.Length - 3);
        }
        var bytes = compressed.ToArray();
        Assert.Equal(0x78, bytes[0]);
        Assert.Equal(0, ((bytes[0] << 8) | bytes[1]) % 31); // FCHECK (RFC 1950)
        uint a = 1, b = 0;
        foreach (byte x in data)
        {
            a = (a + x) % 65521;
            b = (b + a) % 65521;
        }
        Assert.Equal((b << 16) | a, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(bytes.Length - 4)));
        Assert.Equal(data, Decompress(bytes));

        foreach (var mode in new[] { CompressionMode.Compress })
        {
            var other = new MemoryStream();
            using (var zlib = new ZLibStream(other, mode, leaveOpen: true)) zlib.Write(Abc, 0, 3);
            Assert.Equal(Abc, Decompress(other.ToArray()));
        }

        // disposing again writes nothing
        var twice = new MemoryStream();
        var stream = new ZLibStream(twice, CompressionLevel.Fastest, leaveOpen: true);
        stream.Write(Abc, 0, 3);
        stream.Dispose();
        long length = twice.Length;
        stream.Dispose();
        Assert.Equal(length, twice.Length);
        Assert.Equal(Abc, Decompress(twice.ToArray()));

        // a wrong checksum
        bytes[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => Decompress(bytes));

        // what a zlib stream can do, open and disposed
        foreach (bool compress in new[] { true, false })
        {
            var zlib = compress
                ? new ZLibStream(new MemoryStream(), CompressionLevel.Optimal)
                : new ZLibStream(new MemoryStream(twice.ToArray()), CompressionMode.Decompress);
            Assert.Equal(!compress, zlib.CanRead);
            Assert.Equal(compress, zlib.CanWrite);
            Assert.False(zlib.CanSeek);
            Assert.Throws<NotSupportedException>(() => zlib.Length);
            Assert.Throws<NotSupportedException>(() => zlib.Position);
            Assert.Throws<NotSupportedException>(() => zlib.Position = 0);
            Assert.Throws<NotSupportedException>(() => zlib.Seek(0, SeekOrigin.Begin));
            Assert.Throws<NotSupportedException>(() => zlib.SetLength(0));
            if (compress) Assert.Throws<InvalidOperationException>(() => zlib.Read(new byte[4], 0, 4));
            else Assert.Throws<InvalidOperationException>(() => zlib.Write(Abc, 0, 3));
            zlib.Flush();
            zlib.Dispose();
            Assert.False(zlib.CanRead);
            Assert.False(zlib.CanWrite);
            Assert.False(zlib.CanSeek);
            Assert.Throws<ObjectDisposedException>(() => zlib.Read(new byte[4], 0, 4));
            Assert.Throws<ObjectDisposedException>(() => zlib.Write(Abc, 0, 3));
            Assert.Throws<ObjectDisposedException>(() => zlib.Flush());
        }
    }

    private static byte[] Decompress(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    [Fact]
    public void PositionalReadsOfAFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Enumerable.Range(0, 100).Select(i => (byte)i).ToArray());
            var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (handle)
            {
                Assert.Equal(100, RandomAccess.GetLength(handle));
                var buffer = new byte[10];
                Assert.Equal(10, RandomAccess.Read(handle, buffer, 50));
                Assert.Equal(50, buffer[0]);
                Assert.Equal(5, RandomAccess.Read(handle, buffer, 95));
                Assert.Equal(99, buffer[4]);
                Assert.Equal(0, RandomAccess.Read(handle, buffer, 100));
                Assert.Equal(0, RandomAccess.Read(handle, buffer, 1000));
                Assert.Throws<ArgumentOutOfRangeException>(() => RandomAccess.Read(handle, buffer, -1));
                Parallel.For(0, 100, i =>
                {
                    var one = new byte[1];
                    Assert.Equal(1, RandomAccess.Read(handle, one, i));
                    Assert.Equal(i, one[0]);
                });
            }
            Assert.Throws<ObjectDisposedException>(() => RandomAccess.Read(handle, new byte[1], 0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FilesAreFoundBreadthFirstInTheCasingAsked()
    {
        var root = Directory.CreateTempSubdirectory("mipdf-enumerate-").FullName;
        try
        {
            string File(params string[] parts)
            {
                string path = Path.Combine(new[] { root }.Concat(parts).ToArray());
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllText(path, "");
                return path;
            }
            string shallow = File("a", "Font.TTF");
            File("b", "b2", "font.ttf");
            File("b", "b2", "b3", "b4", "edge.ttf");
            File("b", "b2", "b3", "b4", "b5", "deep.ttf");
            File("b", "other.ttfx");
            var options = new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
            List<string> Names(string pattern) =>
                Directory.EnumerateFiles(root, pattern, options).Select(p => Path.GetFileName(p)!).OrderBy(n => n, StringComparer.Ordinal).ToList();

            Assert.Equal(shallow, Directory.EnumerateFiles(root, "font.ttf", options).First());
            Assert.Equal(new[] { "Font.TTF", "font.ttf" }, Names("font.ttf"));
            Assert.Equal(new[] { "Font.TTF", "edge.ttf", "font.ttf" }, Names("*.ttf")); // no 8.3 rules: not .ttfx
            Assert.Equal(new[] { "Font.TTF", "font.ttf" }, Names("?ont.ttf"));
            Assert.Equal(new[] { "other.ttfx" }, Names("*x"));
            Assert.Equal(new[] { "Font.TTF", "edge.ttf", "font.ttf", "other.ttfx" }, Names("*")); // b5 is too deep
            options.MaxRecursionDepth = 5;
            Assert.Equal(new[] { "Font.TTF", "deep.ttf", "edge.ttf", "font.ttf" }, Names("*.TTF"));
            options.MatchCasing = MatchCasing.CaseSensitive;
            Assert.Equal(new[] { "font.ttf" }, Names("font.ttf"));
            Assert.Equal(new[] { "Font.TTF" }, Names("*.TTF"));
            options.RecurseSubdirectories = false;
            Assert.Empty(Names("*"));
            // a directory that is not there: at once, not when enumerated
            Assert.Throws<DirectoryNotFoundException>(() => Directory.EnumerateFiles(Path.Combine(root, "missing"), "*", options));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DnsAndConnections()
    {
        Assert.Equal(IPAddress.Loopback, Assert.Single(await Dns.GetHostAddressesAsync("127.0.0.1", CancellationToken.None)));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Dns.GetHostAddressesAsync("localhost", cancelled.Token));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                await socket.ConnectAsync(new[] { IPAddress.Loopback }, port, CancellationToken.None);
                Assert.True(socket.Connected);
            }
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await socket.ConnectAsync(new[] { IPAddress.Loopback }, port, cancelled.Token));

        }
        finally
        {
            listener.Stop();
        }

        // a synchronous request and its content as a stream (a listener of its own: the one above has a connection left)
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        try
        {
            int port = ((IPEndPoint)server.LocalEndpoint).Port;
            var served = Task.Run(() =>
            {
                using var client = server.AcceptTcpClient();
                var stream = client.GetStream();
                var request = new StringBuilder();
                while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    int b = stream.ReadByte();
                    if (b < 0) break;
                    request.Append((char)b);
                }
                var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello");
                stream.Write(response, 0, response.Length);
                return request.ToString();
            });
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using (var response = http.Send(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/parity")))
            using (var reader = new StreamReader(response.Content.ReadAsStream()))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("hello", reader.ReadToEnd());
            }
            Assert.StartsWith("GET /parity HTTP/1.1", await served);
            Assert.ThrowsAny<OperationCanceledException>(() => http.Send(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/"), HttpCompletionOption.ResponseContentRead, cancelled.Token));
        }
        finally
        {
            server.Stop();
        }
    }

    [Fact]
    public void CertificateSerialNumberAndAuthorityInformationAccess()
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Parity", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), new byte[] { 0x00, 0x8F, 0x01, 0x02 });
        Assert.Equal("008F0102", certificate.SerialNumber);
        Assert.Equal(new byte[] { 0x00, 0x8F, 0x01, 0x02 }, certificate.SerialNumberBytes.ToArray()); // big-endian, as stored

        var aia = new X509AuthorityInformationAccessExtension(new[] { "http://ocsp.example" }, new[] { "http://ca.example/a.cer", "http://ca.example/b.cer" });
        Assert.Equal("1.3.6.1.5.5.7.1.1", aia.Oid!.Value);
        Assert.False(aia.Critical);
        Assert.Equal(new[] { "http://ocsp.example" }, aia.EnumerateOcspUris());
        Assert.Equal(new[] { "http://ca.example/a.cer", "http://ca.example/b.cer" }, aia.EnumerateCAIssuersUris());
        Assert.Empty(aia.EnumerateUris("1.2.3.4"));
        var copy = new X509AuthorityInformationAccessExtension(aia.RawData, critical: true);
        Assert.True(copy.Critical);
        Assert.Equal(aia.EnumerateCAIssuersUris(), copy.EnumerateCAIssuersUris());
        // a location that is no URI (a directory name, [4]) is skipped
        var other = Convert.FromHexString("301C" + "301A" + "06082B06010505073002" + "A40E" + "300C310A30080603550403" + "0C0178");
        Assert.Empty(new X509AuthorityInformationAccessExtension(other).EnumerateCAIssuersUris());
        Assert.ThrowsAny<CryptographicException>(() => new X509AuthorityInformationAccessExtension(new byte[] { 0x30, 0x03, 0x01 }));
        Assert.ThrowsAny<CryptographicException>(() => new X509AuthorityInformationAccessExtension(new byte[] { 0x30, 0x00, 0x00 }));
    }

    [NotOnMonoFact("Mono has no ECDSA")]
    public void EcdsaVerifiesSignaturesInDer()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var hash = SHA256.HashData(Abc);
        var der = key.SignHash(hash, DSASignatureFormat.Rfc3279DerSequence);
        var p1363 = key.SignHash(hash);
        Assert.True(key.VerifyHash(hash, der, DSASignatureFormat.Rfc3279DerSequence));
        Assert.True(key.VerifyHash(hash, p1363, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.False(key.VerifyHash(hash, p1363, DSASignatureFormat.Rfc3279DerSequence)); // no DER
        der[^1] ^= 1;
        Assert.False(key.VerifyHash(hash, der, DSASignatureFormat.Rfc3279DerSequence));
    }
}
