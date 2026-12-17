// netstandard2.0: BCL members that .NET 5-8 added and netstandard2.0 lacks, written as C# 14 extension members, so
// that the code that calls them is the same on every target framework. Internal; MiPdf.Rendering, MiPdf.PostScript
// and MiPdf.Tests see them through InternalsVisibleTo. Only what the libraries call is here (what only the tests call
// is in tests/MiPdf.Tests/NetFrameworkPolyfills.cs); BclParityTests checks each member against .NET.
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


        public static int TrailingZeroCount(uint value)
        {
            if (value == 0) return 32;
            int n = 0;
            while ((value & 1) == 0) { value >>= 1; n++; }
            return n;
        }


        public static int LeadingZeroCount(uint value)
        {
            if (value == 0) return 32;
            int n = 0;
            while ((value & 0x80000000u) == 0) { value <<= 1; n++; }
            return n;
        }

        public static int Log2(uint value) => 31 - LeadingZeroCount(value | 1);
        public static uint RotateLeft(uint value, int offset) => (value << offset) | (value >> (32 - offset));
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
    }
}

namespace System.Text
{
    /// <summary>Minimal System.Text.Rune (.NET Core 3.0+): what miPDFlib uses.</summary>
    internal readonly struct Rune : IEquatable<Rune>
    {
        public Rune(int value)
        {
            if ((uint)value > 0x10FFFF || value is >= 0xD800 and <= 0xDFFF) throw new ArgumentOutOfRangeException(nameof(value));
            Value = value;
        }
        public int Value { get; }
        public int Utf16SequenceLength => Value >= 0x10000 ? 2 : 1;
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
                bytes[byteIndex + i] = c <= 'ÿ' ? (byte)c : BestFit.TryGetValue(c, out byte b) ? b : (byte)'?';
            }
            return charCount;
        }

        // As Encoding.Latin1 of .NET (its EncoderLatin1BestFitFallback): these characters above U+00FF
        // become the byte next to them, every other one (each half of a surrogate pair too) a '?'.
        // Taken from .NET 10; BclParityTests compares the encoding of every UTF-16 code unit.
        private static readonly Dictionary<char, byte> BestFit = Pairs(
                "\u0100\u0041\u0101\u0061\u0102\u0041\u0103\u0061\u0104\u0041\u0105\u0061\u0106\u0043\u0107\u0063" +
                "\u0108\u0043\u0109\u0063\u010A\u0043\u010B\u0063\u010C\u0043\u010D\u0063\u010E\u0044\u010F\u0064" +
                "\u0110\u0044\u0111\u0064\u0112\u0045\u0113\u0065\u0114\u0045\u0115\u0065\u0116\u0045\u0117\u0065" +
                "\u0118\u0045\u0119\u0065\u011A\u0045\u011B\u0065\u011C\u0047\u011D\u0067\u011E\u0047\u011F\u0067" +
                "\u0120\u0047\u0121\u0067\u0122\u0047\u0123\u0067\u0124\u0048\u0125\u0068\u0126\u0048\u0127\u0068" +
                "\u0128\u0049\u0129\u0069\u012A\u0049\u012B\u0069\u012C\u0049\u012D\u0069\u012E\u0049\u012F\u0069" +
                "\u0130\u0049\u0131\u0069\u0134\u004A\u0135\u006A\u0136\u004B\u0137\u006B\u0139\u004C\u013A\u006C" +
                "\u013B\u004C\u013C\u006C\u013D\u004C\u013E\u006C\u0141\u004C\u0142\u006C\u0143\u004E\u0144\u006E" +
                "\u0145\u004E\u0146\u006E\u0147\u004E\u0148\u006E\u014C\u004F\u014D\u006F\u014E\u004F\u014F\u006F" +
                "\u0150\u004F\u0151\u006F\u0152\u004F\u0153\u006F\u0154\u0052\u0155\u0072\u0156\u0052\u0157\u0072" +
                "\u0158\u0052\u0159\u0072\u015A\u0053\u015B\u0073\u015C\u0053\u015D\u0073\u015E\u0053\u015F\u0073" +
                "\u0160\u0053\u0161\u0073\u0162\u0054\u0163\u0074\u0164\u0054\u0165\u0074\u0166\u0054\u0167\u0074" +
                "\u0168\u0055\u0169\u0075\u016A\u0055\u016B\u0075\u016C\u0055\u016D\u0075\u016E\u0055\u016F\u0075" +
                "\u0170\u0055\u0171\u0075\u0172\u0055\u0173\u0075\u0174\u0057\u0175\u0077\u0176\u0059\u0177\u0079" +
                "\u0178\u0059\u0179\u005A\u017A\u007A\u017B\u005A\u017C\u007A\u017D\u005A\u017E\u007A\u0180\u0062" +
                "\u0189\u0044\u0191\u0046\u0192\u0066\u0197\u0049\u019A\u006C\u019F\u004F\u01A0\u004F\u01A1\u006F" +
                "\u01AB\u0074\u01AE\u0054\u01AF\u0055\u01B0\u0075\u01B6\u007A\u01CD\u0041\u01CE\u0061\u01CF\u0049" +
                "\u01D0\u0069\u01D1\u004F\u01D2\u006F\u01D3\u0055\u01D4\u0075\u01D5\u0055\u01D6\u0075\u01D7\u0055" +
                "\u01D8\u0075\u01D9\u0055\u01DA\u0075\u01DB\u0055\u01DC\u0075\u01DE\u0041\u01DF\u0061\u01E4\u0047" +
                "\u01E5\u0067\u01E6\u0047\u01E7\u0067\u01E8\u004B\u01E9\u006B\u01EA\u004F\u01EB\u006F\u01EC\u004F" +
                "\u01ED\u006F\u01F0\u006A\u0261\u0067\u02B9\u0027\u02BA\u0022\u02BC\u0027\u02C4\u005E\u02C6\u005E" +
                "\u02C8\u0027\u02CB\u0060\u02CD\u005F\u02DC\u007E\u0300\u0060\u0302\u005E\u0303\u007E\u030E\u0022" +
                "\u0331\u005F\u0332\u005F\u2000\u0020\u2001\u0020\u2002\u0020\u2003\u0020\u2004\u0020\u2005\u0020" +
                "\u2006\u0020\u2010\u002D\u2011\u002D\u2013\u002D\u2014\u002D\u2018\u0027\u2019\u0027\u201A\u002C" +
                "\u201C\u0022\u201D\u0022\u201E\u0022\u2022\u002E\u2026\u002E\u2032\u0027\u2035\u0060\u2039\u003C" +
                "\u203A\u003E\u2122\u0054\uFF01\u0021\uFF02\u0022\uFF03\u0023\uFF04\u0024\uFF05\u0025\uFF06\u0026" +
                "\uFF07\u0027\uFF08\u0028\uFF09\u0029\uFF0A\u002A\uFF0B\u002B\uFF0C\u002C\uFF0D\u002D\uFF0E\u002E" +
                "\uFF0F\u002F\uFF10\u0030\uFF11\u0031\uFF12\u0032\uFF13\u0033\uFF14\u0034\uFF15\u0035\uFF16\u0036" +
                "\uFF17\u0037\uFF18\u0038\uFF19\u0039\uFF1A\u003A\uFF1B\u003B\uFF1C\u003C\uFF1D\u003D\uFF1E\u003E" +
                "\uFF1F\u003F\uFF20\u0040\uFF21\u0041\uFF22\u0042\uFF23\u0043\uFF24\u0044\uFF25\u0045\uFF26\u0046" +
                "\uFF27\u0047\uFF28\u0048\uFF29\u0049\uFF2A\u004A\uFF2B\u004B\uFF2C\u004C\uFF2D\u004D\uFF2E\u004E" +
                "\uFF2F\u004F\uFF30\u0050\uFF31\u0051\uFF32\u0052\uFF33\u0053\uFF34\u0054\uFF35\u0055\uFF36\u0056" +
                "\uFF37\u0057\uFF38\u0058\uFF39\u0059\uFF3A\u005A\uFF3B\u005B\uFF3C\u005C\uFF3D\u005D\uFF3E\u005E" +
                "\uFF3F\u005F\uFF40\u0060\uFF41\u0061\uFF42\u0062\uFF43\u0063\uFF44\u0064\uFF45\u0065\uFF46\u0066" +
                "\uFF47\u0067\uFF48\u0068\uFF49\u0069\uFF4A\u006A\uFF4B\u006B\uFF4C\u006C\uFF4D\u006D\uFF4E\u006E" +
                "\uFF4F\u006F\uFF50\u0070\uFF51\u0071\uFF52\u0072\uFF53\u0073\uFF54\u0074\uFF55\u0075\uFF56\u0076" +
                "\uFF57\u0077\uFF58\u0078\uFF59\u0079\uFF5A\u007A\uFF5B\u007B\uFF5C\u007C\uFF5D\u007D\uFF5E\u007E");

        private static Dictionary<char, byte> Pairs(string pairs)
        {
            var map = new Dictionary<char, byte>(pairs.Length / 2);
            for (int i = 0; i < pairs.Length; i += 2) map.Add(pairs[i], (byte)pairs[i + 1]);
            return map;
        }

        public override int GetCharCount(byte[] bytes, int index, int count) => count;
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            for (int i = 0; i < byteCount; i++) chars[charIndex + i] = (char)bytes[byteIndex + i];
            return byteCount;
        }
        // as .NET: one byte more for a character the encoder may keep for the next call
        public override int GetMaxByteCount(int charCount) =>
            charCount is < 0 or int.MaxValue ? throw new ArgumentOutOfRangeException(nameof(charCount)) : charCount + 1;
        public override int GetMaxCharCount(int byteCount) => byteCount < 0 ? throw new ArgumentOutOfRangeException(nameof(byteCount)) : byteCount;
    }

    internal static class RuneExtensions
    {
        /// <summary>As string.EnumerateRunes of .NET: an unpaired surrogate is U+FFFD.</summary>
        public static IEnumerable<System.Text.Rune> EnumerateRunes(this string text)
        {
            for (int i = 0; i < text.Length;)
            {
                char c = text[i];
                var rune = char.IsSurrogatePair(text, i) ? new System.Text.Rune(char.ConvertToUtf32(c, text[i + 1]))
                    : new System.Text.Rune(char.IsSurrogate(c) ? 0xFFFD : c);
                yield return rune;
                i += rune.Utf16SequenceLength;
            }
        }
    }

    internal static class BclStatics
    {
        // as .NET: min greater than max throws (a NaN bound does not)
        extension(Math)
        {
            public static int Clamp(int value, int min, int max) => min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value;
            public static uint Clamp(uint value, uint min, uint max) => min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value;
            public static long Clamp(long value, long min, long max) => min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value;
            public static byte Clamp(byte value, byte min, byte max) => min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value;
            public static float Clamp(float value, float min, float max) => min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value;
            public static double Clamp(double value, double min, double max) => min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value;
        }

        private static ArgumentException MinMax(object min, object max) =>
            new(string.Format(CultureInfo.CurrentCulture, "'{0}' cannot be greater than {1}.", min, max));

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
        }

        extension(Encoding)
        {
            public static Encoding Latin1 => Latin1Encoding.Instance;
        }

        extension(Convert)
        {
            public static string ToHexString(byte[] bytes) => ToHex(bytes ?? throw new ArgumentNullException("inArray"));
            public static string ToHexString(ReadOnlySpan<byte> bytes) => ToHex(bytes);
            public static string ToHexString(byte[] bytes, int offset, int length) => ToHex((bytes ?? throw new ArgumentNullException("inArray")).AsSpan(offset, length));
            public static byte[] FromHexString(string s) => FromHex((s ?? throw new ArgumentNullException(nameof(s))).AsSpan());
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
        }

    }

    internal static class SHA1Polyfill
    {
        extension(SHA1)
        {
            public static byte[] HashData(byte[] data) => BclStatics.Hash(SHA1.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => BclStatics.Hash(SHA1.Create(), data);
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
        }

    }

    internal static class SHA512Polyfill
    {
        extension(SHA512)
        {
            public static byte[] HashData(byte[] data) => BclStatics.Hash(SHA512.Create(), data);
            public static byte[] HashData(ReadOnlySpan<byte> data) => BclStatics.Hash(SHA512.Create(), data);
        }

    }

    internal static partial class BclStatics2
    {
        extension(RandomNumberGenerator)
        {
            public static byte[] GetBytes(int count)
            {
                if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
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
            public static void Fill<T>(T[] array, T value)
            {
                if (array is null) throw new ArgumentNullException(nameof(array));
                for (int i = 0; i < array.Length; i++) array[i] = value;
            }

            public static void Fill<T>(T[] array, T value, int startIndex, int count)
            {
                if (array is null) throw new ArgumentNullException(nameof(array));
                if ((uint)startIndex > (uint)array.Length) throw new ArgumentOutOfRangeException(nameof(startIndex));
                if ((uint)count > (uint)(array.Length - startIndex)) throw new ArgumentOutOfRangeException(nameof(count));
                for (int i = startIndex; i < startIndex + count; i++) array[i] = value;
            }

            public static void Clear(Array array) => Array.Clear(array ?? throw new ArgumentNullException(nameof(array)), 0, array.Length);
        }

        extension(Enum)
        {
            public static bool IsDefined<TEnum>(TEnum value) where TEnum : struct, Enum => Enum.IsDefined(typeof(TEnum), value);
        }

        extension(OperatingSystem)
        {
            public static bool IsWindows() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            public static bool IsMacOS() => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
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

        public static bool TryPop<T>(this Stack<T> stack, [MaybeNullWhen(false)] out T result)
        {
            if (stack.Count == 0) { result = default; return false; }
            result = stack.Pop();
            return true;
        }

        public static bool TryDequeue<T>(this Queue<T> queue, [MaybeNullWhen(false)] out T result)
        {
            if (queue.Count == 0) { result = default; return false; }
            result = queue.Dequeue();
            return true;
        }

        public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source) => new(source);

        public static TSource? MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) => By(source, keySelector, 1);
        public static TSource? MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) => By(source, keySelector, -1);

        /// <summary>
        /// As Enumerable.MaxBy and MinBy of .NET: the first of equal elements; elements with a null key count only if
        /// all keys are null (then the first element); an empty source gives null, or for a value type throws.
        /// </summary>
        private static TSource? By<TSource, TKey>(IEnumerable<TSource> source, Func<TSource, TKey> keySelector, int sign)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (keySelector == null) throw new ArgumentNullException(nameof(keySelector));
            var comparer = Comparer<TKey>.Default;
            using var e = source.GetEnumerator();
            if (!e.MoveNext())
                return default(TSource) is null ? default : throw new InvalidOperationException("Sequence contains no elements");
            var best = e.Current;
            var bestKey = keySelector(best);
            if (bestKey is null)
            {
                var first = best;
                do
                {
                    if (!e.MoveNext()) return first;
                    best = e.Current;
                    bestKey = keySelector(best);
                }
                while (bestKey is null);
            }
            while (e.MoveNext())
            {
                var key = keySelector(e.Current);
                if (key is not null && sign * comparer.Compare(key, bestKey) > 0) { best = e.Current; bestKey = key; }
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

        // --- strings
        public static bool Contains(this string s, char value) => s.IndexOf(value) >= 0;
        public static bool Contains(this string s, string value, StringComparison comparison) => s.IndexOf(value, comparison) >= 0;
        public static bool Contains(this string s, char value, StringComparison comparison) => s.IndexOf(value.ToString(), comparison) >= 0;
        public static bool StartsWith(this string s, char value) => s.Length > 0 && s[0] == value;
        public static bool EndsWith(this string s, char value) => s.Length > 0 && s[s.Length - 1] == value;
        public static string[] Split(this string s, char separator, StringSplitOptions options = StringSplitOptions.None) => s.Split(new[] { separator }, options);
        public static string[] Split(this string s, char separator, int count, StringSplitOptions options = StringSplitOptions.None) => s.Split(new[] { separator }, count, options);

        /// <summary>Culture-sensitive comparisons assume that a match is as long as <paramref name="oldValue"/>.</summary>
        public static string Replace(this string s, string oldValue, string? newValue, StringComparison comparison)
        {
            ArgumentException.ThrowIfNullOrEmpty(oldValue);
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
            StringComparison.CurrentCulture => StringComparer.CurrentCulture,
            StringComparison.CurrentCultureIgnoreCase => StringComparer.CurrentCultureIgnoreCase,
            _ => throw new ArgumentException("The string comparison type passed in is currently not supported.", "comparisonType"),
        }).GetHashCode(s);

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

        /// <summary>
        /// netstandard2.0 cannot cancel a connect: closing the socket ends it. A cancellation as the connect completes
        /// also closes the socket, so it counts as a cancellation whatever the connect did.
        /// </summary>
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
            cancellationToken.ThrowIfCancellationRequested();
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

        public static byte[] DecryptCbc(this Aes aes, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> iv, PaddingMode paddingMode = PaddingMode.PKCS7) =>
            Transform(aes, CipherMode.CBC, paddingMode, iv.ToArray(), encrypt: false, ciphertext.ToArray());

        // ECB only for the one block of /Perms, as ISO 32000-2 prescribes (7.6.4.4.8, Algorithm 10)
        public static byte[] EncryptEcb(this Aes aes, byte[] plaintext, PaddingMode paddingMode) =>
            Transform(aes, CipherMode.ECB, paddingMode, null, encrypt: true, plaintext);

        // as the one-shots of .NET: Mode, Padding and IV of the Aes object are as before, and the input and IV
        // are checked as there (the transforms of .NET Framework throw other exceptions, or none)
        private static byte[] Transform(Aes aes, CipherMode mode, PaddingMode padding, byte[]? iv, bool encrypt, byte[] input)
        {
            int block = aes.BlockSize / 8;
            if (iv is not null && iv.Length != block)
                throw new ArgumentException("Specified initialization vector (IV) does not match the block size for this algorithm.", nameof(iv));
            if (encrypt && padding == PaddingMode.None && input.Length % block != 0)
                throw new ArgumentException("The specified plaintext size is not valid for the padding and block size.", "plaintextLength");
            if (!encrypt && input.Length % block != 0)
                throw new CryptographicException("The input data is not a complete block.");
            if (!encrypt && input.Length == 0 && padding is PaddingMode.PKCS7 or PaddingMode.ANSIX923 or PaddingMode.ISO10126)
                throw new CryptographicException("Padding is invalid and cannot be removed.");
            var (oldMode, oldPadding) = (aes.Mode, aes.Padding);
            try
            {
                aes.Mode = mode;
                aes.Padding = padding;
                iv ??= new byte[block]; // ECB: not used
                using var transform = encrypt ? aes.CreateEncryptor(aes.Key, iv) : aes.CreateDecryptor(aes.Key, iv);
                return transform.TransformFinalBlock(input, 0, input.Length);
            }
            finally
            {
                aes.Mode = oldMode;
                aes.Padding = oldPadding;
            }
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

        public static Stream ReadAsStream(this HttpContent content, CancellationToken cancellationToken = default) =>
            content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult();
    }
}
#endif
