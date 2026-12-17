// netstandard2.0: BCL members that .NET 5-8 added and netstandard2.0 lacks, written as C# 14 extension members, so
// that the code that calls them is the same on every target framework. Internal; MiPdf.Rendering, MiPdf.PostScript
// and MiPdf.Tests see them through InternalsVisibleTo.
#if NETSTANDARD2_0
#pragma warning disable CS1591

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace System.Collections.Generic
{
    internal sealed class ReferenceEqualityComparer : IEqualityComparer<object?>, System.Collections.IEqualityComparer
    {
        private ReferenceEqualityComparer() { }
        public static ReferenceEqualityComparer Instance { get; } = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object? obj) => RuntimeHelpers.GetHashCode(obj!);
    }
}

namespace System.Numerics
{
    internal static class BitOperations
    {
        public static int PopCount(uint value)
        {
            value -= (value >> 1) & 0x55555555u;
            value = (value & 0x33333333u) + ((value >> 2) & 0x33333333u);
            return (int)((((value + (value >> 4)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24);
        }

        public static int PopCount(ulong value) => PopCount((uint)value) + PopCount((uint)(value >> 32));

        public static int TrailingZeroCount(uint value)
        {
            if (value == 0) return 32;
            int n = 0;
            while ((value & 1) == 0) { value >>= 1; n++; }
            return n;
        }

        public static int TrailingZeroCount(int value) => TrailingZeroCount((uint)value);

        public static int LeadingZeroCount(uint value)
        {
            if (value == 0) return 32;
            int n = 0;
            while ((value & 0x80000000u) == 0) { value <<= 1; n++; }
            return n;
        }

        public static int Log2(uint value) => 31 - LeadingZeroCount(value | 1);
        public static uint RotateLeft(uint value, int offset) => (value << offset) | (value >> (32 - offset));
        public static uint RotateRight(uint value, int offset) => (value >> offset) | (value << (32 - offset));
        public static bool IsPow2(int value) => value > 0 && (value & (value - 1)) == 0;
        public static uint RoundUpToPowerOf2(uint value)
        {
            --value;
            value |= value >> 1; value |= value >> 2; value |= value >> 4; value |= value >> 8; value |= value >> 16;
            return value + 1;
        }
    }
}

namespace System.Security.Cryptography
{
    internal static class CryptographicOperations
    {
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        {
            if (left.Length != right.Length) return false;
            int diff = 0;
            for (int i = 0; i < left.Length; i++) diff |= left[i] - right[i];
            return diff == 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static void ZeroMemory(Span<byte> buffer) => buffer.Clear();
    }
}

namespace System.Text
{
    /// <summary>Minimal System.Text.Rune (.NET Core 3.0+): what miPDFlib uses.</summary>
    internal readonly struct Rune : IEquatable<Rune>
    {
        public Rune(int value) => Value = value;
        public int Value { get; }
        public int Utf16SequenceLength => Value >= 0x10000 ? 2 : 1;
        public static Rune GetRuneAt(string input, int index)
        {
            char c = input[index];
            if (char.IsHighSurrogate(c) && index + 1 < input.Length && char.IsLowSurrogate(input[index + 1]))
                return new Rune(char.ConvertToUtf32(c, input[index + 1]));
            return new Rune(char.IsSurrogate(c) ? 0xFFFD : c);
        }
        public static bool IsValid(int value) => (uint)value <= 0x10FFFF && (value < 0xD800 || value > 0xDFFF);
        public override string ToString() => char.ConvertFromUtf32(Value);
        public bool Equals(Rune other) => Value == other.Value;
        public override bool Equals(object? obj) => obj is Rune other && Equals(other);
        public override int GetHashCode() => Value;
    }
}

namespace MiPdf
{
    internal sealed class Latin1Encoding : Encoding
    {
        public static readonly Latin1Encoding Instance = new();
        private Latin1Encoding() : base(28591) { }
        public override string WebName => "iso-8859-1";
        public override int GetByteCount(char[] chars, int index, int count) => count;
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
        {
            for (int i = 0; i < charCount; i++)
            {
                char c = chars[charIndex + i];
                bytes[byteIndex + i] = c <= 'ÿ' ? (byte)c : (byte)'?';
            }
            return charCount;
        }
        public override int GetCharCount(byte[] bytes, int index, int count) => count;
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            for (int i = 0; i < byteCount; i++) chars[charIndex + i] = (char)bytes[byteIndex + i];
            return byteCount;
        }
        public override int GetMaxByteCount(int charCount) => charCount;
        public override int GetMaxCharCount(int byteCount) => byteCount;
    }

    internal static class RuneExtensions
    {
        public static IEnumerable<System.Text.Rune> EnumerateRunes(this string text)
        {
            for (int i = 0; i < text.Length;)
            {
                var rune = System.Text.Rune.GetRuneAt(text, i);
                yield return rune;
                i += rune.Utf16SequenceLength;
            }
        }
    }

    internal static class BclStatics
    {
        extension(Math)
        {
            public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
            public static uint Clamp(uint value, uint min, uint max) => value < min ? min : value > max ? max : value;
            public static long Clamp(long value, long min, long max) => value < min ? min : value > max ? max : value;
            public static byte Clamp(byte value, byte min, byte max) => value < min ? min : value > max ? max : value;
            public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
            public static double Clamp(double value, double min, double max) => value < min ? min : value > max ? max : value;
            public static double Log2(double value) => Math.Log(value, 2);
            public static double Cbrt(double value) => value < 0 ? -Math.Pow(-value, 1.0 / 3) : Math.Pow(value, 1.0 / 3);
        }

        extension(ArgumentNullException)
        {
            public static void ThrowIfNull([NotNull] object? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
            {
                if (argument is null) throw new ArgumentNullException(paramName);
            }
        }

        extension(ArgumentException)
        {
            public static void ThrowIfNullOrEmpty([NotNull] string? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
            {
                if (argument is null) throw new ArgumentNullException(paramName);
                if (argument.Length == 0) throw new ArgumentException("The value cannot be an empty string.", paramName);
            }

            public static void ThrowIfNullOrWhiteSpace([NotNull] string? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
            {
                if (argument is null) throw new ArgumentNullException(paramName);
                if (string.IsNullOrWhiteSpace(argument)) throw new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.", paramName);
            }
        }

        extension(ArgumentOutOfRangeException)
        {
            public static void ThrowIfLessThan<T>(T value, T other, [CallerArgumentExpression(nameof(value))] string? paramName = null) where T : IComparable<T>
            {
                if (value.CompareTo(other) < 0) throw new ArgumentOutOfRangeException(paramName, value, $"'{paramName}' must be greater than or equal to '{other}'.");
            }

            public static void ThrowIfNegative(int value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
            {
                if (value < 0) throw new ArgumentOutOfRangeException(paramName, value, $"'{paramName}' must be a non-negative value.");
            }
        }

        extension(double)
        {
            public static bool IsFinite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);
        }

        extension(float)
        {
            public static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        }

        extension(char)
        {
            public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
            public static bool IsAsciiLetter(char c) => (uint)((c | 0x20) - 'a') <= 'z' - 'a';
            public static bool IsAsciiLetterOrDigit(char c) => char.IsAsciiLetter(c) || char.IsAsciiDigit(c);
            public static bool IsAsciiHexDigit(char c) => char.IsAsciiDigit(c) || (uint)((c | 0x20) - 'a') <= 'f' - 'a';
            public static bool IsAsciiLetterUpper(char c) => c is >= 'A' and <= 'Z';
            public static bool IsAsciiLetterLower(char c) => c is >= 'a' and <= 'z';
            public static bool IsAscii(char c) => c <= '\u007F';
        }

        extension(int)
        {
            public static int Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => int.Parse(s.ToString(), NumberStyles.Integer, provider);
            public static int Parse(ReadOnlySpan<char> s) => int.Parse(s.ToString(), NumberStyles.Integer, CultureInfo.CurrentCulture);
            public static bool TryParse(ReadOnlySpan<char> s, out int result) => int.TryParse(s.ToString(), out result);
            public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider, out int result) => int.TryParse(s.ToString(), style, provider, out result);
            public static bool TryParse(ReadOnlySpan<byte> utf8, out int result) => int.TryParse(Encoding.ASCII.GetString(utf8.ToArray()), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
        }

        extension(string)
        {
            public static string Join(char separator, IEnumerable<string?> values) => string.Join(separator.ToString(), values);
            public static string Join(char separator, params string?[] values) => string.Join(separator.ToString(), values);
            public static string Join<T>(char separator, IEnumerable<T> values) => string.Join(separator.ToString(), values);
        }

        extension(Encoding)
        {
            public static Encoding Latin1 => Latin1Encoding.Instance;
        }

        extension(Convert)
        {
            public static string ToHexString(byte[] bytes) => ToHex(bytes);
            public static string ToHexString(ReadOnlySpan<byte> bytes) => ToHex(bytes);
            public static string ToHexString(byte[] bytes, int offset, int length) => ToHex(bytes.AsSpan(offset, length));
            public static byte[] FromHexString(string s) => FromHex(s.AsSpan());
            public static byte[] FromHexString(ReadOnlySpan<char> s) => FromHex(s);
        }

        private static string ToHex(ReadOnlySpan<byte> bytes)
        {
            const string digits = "0123456789ABCDEF";
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[2 * i] = digits[bytes[i] >> 4];
                chars[2 * i + 1] = digits[bytes[i] & 0xF];
            }
            return new string(chars);
        }

        private static byte[] FromHex(ReadOnlySpan<char> s)
        {
            if (s.Length % 2 != 0) throw new FormatException("The input is not a valid hex string as its length is not a multiple of 2.");
            var result = new byte[s.Length / 2];
            for (int i = 0; i < result.Length; i++)
                result[i] = byte.Parse(s.Slice(2 * i, 2).ToString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return result;
        }

        internal static byte[] Hash(HashAlgorithm algorithm, ReadOnlySpan<byte> data)
        {
            using (algorithm) return algorithm.ComputeHash(data.ToArray());
        }

        internal static int Hash(HashAlgorithm algorithm, ReadOnlySpan<byte> data, Span<byte> destination)
        {
            var hash = Hash(algorithm, data);
            hash.CopyTo(destination);
            return hash.Length;
        }

        extension(MD5)
        {
            public static byte[] HashData(byte[] data) => Hash(MD5.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => Hash(MD5.Create(), data);
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => Hash(MD5.Create(), data, destination);
        }

    }

    internal static class SHA1Polyfill
    {
        extension(SHA1)
        {
            public static byte[] HashData(byte[] data) => BclStatics.Hash(SHA1.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => BclStatics.Hash(SHA1.Create(), data);
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => BclStatics.Hash(SHA1.Create(), data, destination);
        }

    }

    internal static class SHA256Polyfill
    {
        extension(SHA256)
        {
            public static byte[] HashData(byte[] data) => BclStatics.Hash(SHA256.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => BclStatics.Hash(SHA256.Create(), data);
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => BclStatics.Hash(SHA256.Create(), data, destination);
        }

    }

    internal static class SHA384Polyfill
    {
        extension(SHA384)
        {
            public static byte[] HashData(byte[] data) => BclStatics.Hash(SHA384.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => BclStatics.Hash(SHA384.Create(), data);
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => BclStatics.Hash(SHA384.Create(), data, destination);
        }

    }

    internal static class SHA512Polyfill
    {
        extension(SHA512)
        {
            public static byte[] HashData(byte[] data) => BclStatics.Hash(SHA512.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => BclStatics.Hash(SHA512.Create(), data);
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => BclStatics.Hash(SHA512.Create(), data, destination);
        }

    }

    internal static partial class BclStatics2
    {
        extension(RandomNumberGenerator)
        {
            public static byte[] GetBytes(int count)
            {
                var bytes = new byte[count];
                using var rng = RandomNumberGenerator.Create();
                rng.GetBytes(bytes);
                return bytes;
            }

            public static void Fill(Span<byte> data)
            {
                var bytes = RandomNumberGenerator.GetBytes(data.Length);
                bytes.CopyTo(data);
            }
        }

        extension(Array)
        {
            public static int MaxLength => 0x7FFFFFC7;
            public static void Fill<T>(T[] array, T value) { for (int i = 0; i < array.Length; i++) array[i] = value; }
            public static void Fill<T>(T[] array, T value, int startIndex, int count) { for (int i = startIndex; i < startIndex + count; i++) array[i] = value; }
            public static void Clear(Array array) => Array.Clear(array, 0, array.Length);
        }

        extension(Enum)
        {
            public static bool IsDefined<TEnum>(TEnum value) where TEnum : struct, Enum => Enum.IsDefined(typeof(TEnum), value);
        }

        extension(OperatingSystem)
        {
            public static bool IsWindows() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            public static bool IsMacOS() => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
            public static bool IsLinux() => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
            public static bool IsBrowser() => RuntimeInformation.IsOSPlatform(OSPlatform.Create("BROWSER"));
        }

        extension(System.Net.Dns)
        {
            // at once, on the calling thread: .NET Framework resolves for GetHostAddressesAsync on the thread pool, where
            // a busy pool lets the request wait until it times out (the library sends its requests synchronously)
            public static Task<System.Net.IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress, CancellationToken cancellationToken)
            {
                if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<System.Net.IPAddress[]>(cancellationToken);
                try
                {
                    return Task.FromResult(System.Net.Dns.GetHostAddresses(hostNameOrAddress));
                }
                catch (Exception ex)
                {
                    return Task.FromException<System.Net.IPAddress[]>(ex);
                }
            }
        }

        extension(CharUnicodeInfo)
        {
            public static UnicodeCategory GetUnicodeCategory(int codePoint) => CharUnicodeInfo.GetUnicodeCategory(char.ConvertFromUtf32(codePoint), 0);
        }
    }

    internal static class BclInstance
    {
        // --- collections
        public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
        {
            key = pair.Key;
            value = pair.Value;
        }

        public static bool TryAdd<TKey, TValue>(this IDictionary<TKey, TValue> dictionary, TKey key, TValue value)
        {
            if (dictionary.ContainsKey(key)) return false;
            dictionary.Add(key, value);
            return true;
        }

        public static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, [MaybeNullWhen(false)] out TValue value) where TKey : notnull
        {
            if (!dictionary.TryGetValue(key, out value)) return false;
            dictionary.Remove(key);
            return true;
        }

        public static TValue? GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key) where TKey : notnull =>
            dictionary.TryGetValue(key, out var value) ? value : default;

        public static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, TValue defaultValue) where TKey : notnull =>
            dictionary.TryGetValue(key, out var value) ? value : defaultValue;

        public static TValue? GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> dictionary, TKey key) =>
            dictionary.TryGetValue(key, out var value) ? value : default;

        public static bool TryPop<T>(this Stack<T> stack, [MaybeNullWhen(false)] out T result)
        {
            if (stack.Count == 0) { result = default; return false; }
            result = stack.Pop();
            return true;
        }

        public static bool TryPeek<T>(this Stack<T> stack, [MaybeNullWhen(false)] out T result)
        {
            if (stack.Count == 0) { result = default; return false; }
            result = stack.Peek();
            return true;
        }

        public static bool TryDequeue<T>(this Queue<T> queue, [MaybeNullWhen(false)] out T result)
        {
            if (queue.Count == 0) { result = default; return false; }
            result = queue.Dequeue();
            return true;
        }

        public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source) => new(source);
        public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source, IEqualityComparer<T>? comparer) => new(source, comparer);

        public static TSource? MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) => By(source, keySelector, 1);
        public static TSource? MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) => By(source, keySelector, -1);

        private static TSource? By<TSource, TKey>(IEnumerable<TSource> source, Func<TSource, TKey> keySelector, int sign)
        {
            var comparer = Comparer<TKey>.Default;
            using var e = source.GetEnumerator();
            if (!e.MoveNext()) return default;
            var best = e.Current;
            var bestKey = keySelector(best);
            while (e.MoveNext())
            {
                var key = keySelector(e.Current);
                if (sign * comparer.Compare(key, bestKey) > 0) { best = e.Current; bestKey = key; }
            }
            return best;
        }

        public static IEnumerable<(TFirst First, TSecond Second)> Zip<TFirst, TSecond>(this IEnumerable<TFirst> first, IEnumerable<TSecond> second) =>
            first.Zip(second, (a, b) => (a, b));

        public static TSource FirstOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate, TSource defaultValue)
        {
            foreach (var item in source) if (predicate(item)) return item;
            return defaultValue;
        }

        public static TSource FirstOrDefault<TSource>(this IEnumerable<TSource> source, TSource defaultValue)
        {
            foreach (var item in source) return item;
            return defaultValue;
        }

        public static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> source) => source.OrderBy(x => x);
        public static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> source, IComparer<T>? comparer) => source.OrderBy(x => x, comparer);
        public static IOrderedEnumerable<T> OrderDescending<T>(this IEnumerable<T> source) => source.OrderByDescending(x => x);
        public static IOrderedEnumerable<T> OrderDescending<T>(this IEnumerable<T> source, IComparer<T>? comparer) => source.OrderByDescending(x => x, comparer);

        public static IEnumerable<TSource> DistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            var seen = new HashSet<TKey>();
            foreach (var item in source) if (seen.Add(keySelector(item))) yield return item;
        }

        public static IEnumerable<TSource[]> Chunk<TSource>(this IEnumerable<TSource> source, int size)
        {
            var chunk = new List<TSource>(size);
            foreach (var item in source)
            {
                chunk.Add(item);
                if (chunk.Count == size) { yield return chunk.ToArray(); chunk.Clear(); }
            }
            if (chunk.Count > 0) yield return chunk.ToArray();
        }

        // --- strings
        public static bool Contains(this string s, char value) => s.IndexOf(value) >= 0;
        public static bool Contains(this string s, string value, StringComparison comparison) => s.IndexOf(value, comparison) >= 0;
        public static bool Contains(this string s, char value, StringComparison comparison) => s.IndexOf(value.ToString(), comparison) >= 0;
        public static bool StartsWith(this string s, char value) => s.Length > 0 && s[0] == value;
        public static bool EndsWith(this string s, char value) => s.Length > 0 && s[s.Length - 1] == value;
        public static string[] Split(this string s, char separator, StringSplitOptions options = StringSplitOptions.None) => s.Split(new[] { separator }, options);
        public static string[] Split(this string s, char separator, int count, StringSplitOptions options = StringSplitOptions.None) => s.Split(new[] { separator }, count, options);
        public static string[] Split(this string s, string? separator, StringSplitOptions options = StringSplitOptions.None) => s.Split(new[] { separator ?? "" }, options);
        public static int IndexOf(this string s, char value, StringComparison comparison) => s.IndexOf(value.ToString(), comparison);

        public static string Replace(this string s, string oldValue, string? newValue, StringComparison comparison)
        {
            if (comparison == StringComparison.Ordinal) return s.Replace(oldValue, newValue);
            var sb = new StringBuilder();
            int start = 0, index;
            while ((index = s.IndexOf(oldValue, start, comparison)) >= 0)
            {
                sb.Append(s, start, index - start).Append(newValue);
                start = index + oldValue.Length;
            }
            return sb.Append(s, start, s.Length - start).ToString();
        }

        public static int GetHashCode(this string s, StringComparison comparison) => (comparison switch
        {
            StringComparison.Ordinal => StringComparer.Ordinal,
            StringComparison.OrdinalIgnoreCase => StringComparer.OrdinalIgnoreCase,
            StringComparison.InvariantCulture => StringComparer.InvariantCulture,
            StringComparison.InvariantCultureIgnoreCase => StringComparer.InvariantCultureIgnoreCase,
            StringComparison.CurrentCultureIgnoreCase => StringComparer.CurrentCultureIgnoreCase,
            _ => StringComparer.CurrentCulture,
        }).GetHashCode(s);

        public static StringBuilder Append(this StringBuilder sb, ReadOnlySpan<char> value) => sb.Append(value.ToString());

        public static int IndexOfAnyExceptInRange(this ReadOnlySpan<char> span, char lowInclusive, char highInclusive)
        {
            for (int i = 0; i < span.Length; i++) if (span[i] < lowInclusive || span[i] > highInclusive) return i;
            return -1;
        }

        public static int IndexOfAnyExcept<T>(this Span<T> span, T value) where T : IEquatable<T> => ((ReadOnlySpan<T>)span).IndexOfAnyExcept(value);

        public static int IndexOfAnyExcept<T>(this ReadOnlySpan<T> span, T value) where T : IEquatable<T>
        {
            for (int i = 0; i < span.Length; i++) if (!span[i].Equals(value)) return i; // scalar: .NET 8 vectorizes this
            return -1;
        }

        public static void Sort<T, TComparer>(this Span<T> span, TComparer comparer) where TComparer : IComparer<T>
        {
            var array = span.ToArray(); // allocates: MemoryExtensions.Sort is .NET 5+
            Array.Sort(array, comparer);
            array.CopyTo(span);
        }

        // --- spans on older APIs
        public static string GetString(this Encoding encoding, ReadOnlySpan<byte> bytes) => encoding.GetString(bytes.ToArray());
        public static int GetByteCount(this Encoding encoding, ReadOnlySpan<char> chars) => encoding.GetByteCount(chars.ToArray());

        public static int GetBytes(this Encoding encoding, ReadOnlySpan<char> chars, Span<byte> bytes)
        {
            var result = encoding.GetBytes(chars.ToArray());
            result.CopyTo(bytes);
            return result.Length;
        }

        public static void Write(this Stream stream, ReadOnlySpan<byte> buffer)
        {
            var array = System.Buffers.ArrayPool<byte>.Shared.Rent(buffer.Length);
            try
            {
                buffer.CopyTo(array);
                stream.Write(array, 0, buffer.Length);
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(array); }
        }

        public static int Read(this Stream stream, Span<byte> buffer)
        {
            var array = System.Buffers.ArrayPool<byte>.Shared.Rent(buffer.Length);
            try
            {
                int n = stream.Read(array, 0, buffer.Length);
                array.AsSpan(0, n).CopyTo(buffer);
                return n;
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(array); }
        }

        /// <summary>netstandard2.0 cannot cancel a connect: closing the socket ends it.</summary>
        public static async Task ConnectAsync(this System.Net.Sockets.Socket socket, System.Net.IPAddress[] addresses, int port, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (cancellationToken.Register(socket.Dispose))
            {
                try
                {
                    await System.Net.Sockets.SocketTaskExtensions.ConnectAsync(socket, addresses, port).ConfigureAwait(false);
                }
                catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is not OperationCanceledException)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
            }
        }

        public static void ReadExactly(this Stream stream, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int n = stream.Read(buffer, offset, count);
                if (n <= 0) throw new EndOfStreamException();
                offset += n;
                count -= n;
            }
        }

        public static void ReadExactly(this Stream stream, Span<byte> buffer)
        {
            var array = new byte[buffer.Length];
            stream.ReadExactly(array, 0, array.Length);
            array.CopyTo(buffer);
        }

        public static void AppendData(this IncrementalHash hash, ReadOnlySpan<byte> data) => hash.AppendData(data.ToArray());

        public static bool VerifyData(this RSA rsa, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            rsa.VerifyData(data.ToArray(), signature.ToArray(), hashAlgorithm, padding);

        public static bool VerifyHash(this RSA rsa, ReadOnlySpan<byte> hash, ReadOnlySpan<byte> signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            rsa.VerifyHash(hash.ToArray(), signature.ToArray(), hashAlgorithm, padding);

        public static bool VerifyData(this ECDsa ecdsa, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, HashAlgorithmName hashAlgorithm) =>
            ecdsa.VerifyData(data.ToArray(), signature.ToArray(), hashAlgorithm);

        public static bool VerifyHash(this ECDsa ecdsa, ReadOnlySpan<byte> hash, ReadOnlySpan<byte> signature) =>
            ecdsa.VerifyHash(hash.ToArray(), signature.ToArray());

        extension(ref HashCode hashCode)
        {
            public void AddBytes(ReadOnlySpan<byte> value)
            {
                foreach (byte b in value) hashCode.Add(b);
            }
        }

        // --- AES one-shots (.NET 6)
        public static byte[] EncryptCbc(this Aes aes, byte[] plaintext, byte[] iv, PaddingMode paddingMode = PaddingMode.PKCS7) =>
            Transform(aes, CipherMode.CBC, paddingMode, iv, encrypt: true, plaintext);

        public static byte[] EncryptCbc(this Aes aes, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> iv, PaddingMode paddingMode = PaddingMode.PKCS7) =>
            Transform(aes, CipherMode.CBC, paddingMode, iv.ToArray(), encrypt: true, plaintext.ToArray());

        public static byte[] DecryptCbc(this Aes aes, byte[] ciphertext, byte[] iv, PaddingMode paddingMode = PaddingMode.PKCS7) =>
            Transform(aes, CipherMode.CBC, paddingMode, iv, encrypt: false, ciphertext);

        public static byte[] DecryptCbc(this Aes aes, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> iv, PaddingMode paddingMode = PaddingMode.PKCS7) =>
            Transform(aes, CipherMode.CBC, paddingMode, iv.ToArray(), encrypt: false, ciphertext.ToArray());

        public static byte[] EncryptEcb(this Aes aes, byte[] plaintext, PaddingMode paddingMode) =>
            Transform(aes, CipherMode.ECB, paddingMode, null, encrypt: true, plaintext);

        public static byte[] EncryptEcb(this Aes aes, ReadOnlySpan<byte> plaintext, PaddingMode paddingMode) =>
            Transform(aes, CipherMode.ECB, paddingMode, null, encrypt: true, plaintext.ToArray());

        public static byte[] DecryptEcb(this Aes aes, byte[] ciphertext, PaddingMode paddingMode) =>
            Transform(aes, CipherMode.ECB, paddingMode, null, encrypt: false, ciphertext);

        private static byte[] Transform(Aes aes, CipherMode mode, PaddingMode padding, byte[]? iv, bool encrypt, byte[] input)
        {
            aes.Mode = mode;
            aes.Padding = padding;
            if (iv != null) aes.IV = iv;
            using var transform = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor();
            return transform.TransformFinalBlock(input, 0, input.Length);
        }

        // --- X.509 (.NET 7 SerialNumberBytes is big-endian, as stored in the certificate)
        extension(X509Certificate2 certificate)
        {
            public ReadOnlyMemory<byte> SerialNumberBytes
            {
                get
                {
                    var serial = certificate.GetSerialNumber(); // little-endian
                    Array.Reverse(serial);
                    return serial;
                }
            }
        }

        // --- HTTP: synchronous Send (.NET 5) as sync-over-async
        public static HttpResponseMessage Send(this HttpClient client, HttpRequestMessage request, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead,
            CancellationToken cancellationToken = default) =>
            client.SendAsync(request, option, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();

        public static HttpResponseMessage Send(this HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken) =>
            client.Send(request, HttpCompletionOption.ResponseContentRead, cancellationToken);

        public static Stream ReadAsStream(this HttpContent content, CancellationToken cancellationToken = default) =>
            content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult();
    }
}
#endif
