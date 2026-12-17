using System.Globalization;
using System.Numerics;
using System.Text;

namespace MiPdf.IO;

/// <summary>
/// Decimal numbers as the nearest double, as .NET reads them since .NET Core 3.0 (IEEE 754: rounded to the nearest
/// double, ties to the even one; beyond the range of doubles infinity, below it zero). The double.Parse of .NET
/// Framework is off in the last bit for some numbers of 17 and more digits and fails for numbers beyond the range, so
/// the netstandard2.0 build reads decimal numbers itself. The reading is compiled for every target, so that the tests
/// compare it with .NET's.
/// </summary>
internal static class RealNumbers
{
    /// <summary>Significant digits that are kept: more than the 767 that can decide the rounding.</summary>
    private const int MaxDigits = 800;

    private static readonly double[] PowersOfTen =
        [1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22];

    private static readonly BigInteger TwoTo53 = BigInteger.One << 53, TwoTo54 = BigInteger.One << 54;

    /// <summary>double.TryParse with the invariant culture, with the results of .NET on every target.</summary>
    public static bool TryParse(string s, NumberStyles style, out double value)
    {
#if NETSTANDARD2_0
        if (TryParseDecimal(s, style, out value) is { } parsed) return parsed;
#endif
        return double.TryParse(s, style, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>double.Parse with the invariant culture, with the results of .NET on every target.</summary>
    public static double Parse(string s, NumberStyles style) =>
        TryParse(s, style, out double value) ? value : throw new FormatException($"'{s}' is not a number.");

    /// <summary>
    /// True and the nearest double if <paramref name="s"/> is a decimal number that <paramref name="style"/> allows
    /// (white space around it, a sign, digits with a point, an exponent); null for other text, such as "Infinity", which
    /// double.TryParse reads or refuses.
    /// </summary>
    internal static bool? TryParseDecimal(string s, NumberStyles style, out double value)
    {
        value = 0;
        int i = 0, end = s.Length;
        if ((style & NumberStyles.AllowLeadingWhite) != 0) while (i < end && IsWhite(s[i])) i++;
        if ((style & NumberStyles.AllowTrailingWhite) != 0) while (end > i && IsWhite(s[end - 1])) end--;
        bool negative = false;
        if ((style & NumberStyles.AllowLeadingSign) != 0 && i < end && s[i] is '+' or '-') negative = s[i++] == '-';

        // the number is digits · 10^scale; digits beyond MaxDigits are dropped, and a 1 stands for them if one is not 0
        var digits = new StringBuilder();
        int scale = 0, mantissaDigits = 0;
        bool point = false, dropped = false;
        for (; i < end; i++)
        {
            char c = s[i];
            if (c == '.' && !point && (style & NumberStyles.AllowDecimalPoint) != 0)
            {
                point = true;
                continue;
            }
            if (c < '0' || c > '9') break;
            mantissaDigits++;
            if (digits.Length == 0 && c == '0')
            {
                if (point) scale--;
            }
            else if (digits.Length < MaxDigits)
            {
                digits.Append(c);
                if (point) scale--;
            }
            else
            {
                if (c != '0') dropped = true;
                if (!point) scale++;
            }
        }
        if (mantissaDigits == 0) return null;

        long exponent = 0;
        if (i < end && s[i] is 'e' or 'E' && (style & NumberStyles.AllowExponent) != 0)
        {
            i++;
            bool negativeExponent = false;
            if (i < end && s[i] is '+' or '-') negativeExponent = s[i++] == '-';
            int exponentStart = i;
            for (; i < end && s[i] >= '0' && s[i] <= '9'; i++)
                exponent = Math.Min(exponent * 10 + (s[i] - '0'), 1_000_000); // far beyond any double
            if (i == exponentStart) return null;
            if (negativeExponent) exponent = -exponent;
        }
        if (i < end) return null;

        if (dropped)
        {
            digits.Append('1');
            scale--;
        }
        double magnitude = Nearest(digits.ToString(), exponent + scale);
        value = negative ? -magnitude : magnitude;
        return true;
    }

    private static bool IsWhite(char c) => c == ' ' || (c >= '\t' && c <= '\r');

    /// <summary>The double nearest to digits · 10^exponent (digits without leading zeros).</summary>
    private static double Nearest(string digits, long exponent)
    {
        if (digits.Length == 0) return 0;
        long magnitude = digits.Length + exponent; // the number is below 10^magnitude and at least a tenth of it
        if (magnitude > 310) return double.PositiveInfinity;
        if (magnitude < -324) return 0; // below half the smallest double (2^-1075)
        int power = (int)exponent;
        // 15 digits are a double exactly, and so is 10^22: one multiplication or division rounds correctly
        if (digits.Length <= 15 && Math.Abs(power) < PowersOfTen.Length)
        {
            double d = long.Parse(digits, CultureInfo.InvariantCulture);
            return power >= 0 ? d * PowersOfTen[power] : d / PowersOfTen[-power];
        }
        var numerator = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        var denominator = BigInteger.One;
        if (power >= 0) numerator *= BigInteger.Pow(10, power);
        else denominator = BigInteger.Pow(10, -power);
        return Nearest(numerator, denominator);
    }

    /// <summary>The double nearest to <paramref name="numerator"/> / <paramref name="denominator"/> (both positive).</summary>
    private static double Nearest(BigInteger numerator, BigInteger denominator)
    {
        // q = floor(n · 2^t / d) with 54 bits: the 53 of a double and one to round with; the rest says whether more follows
        int t = 54 - (BitLength(numerator) - BitLength(denominator));
        var q = Quotient(numerator, denominator, t, out bool rest);
        while (q >= TwoTo54) q = Quotient(numerator, denominator, --t, out rest);
        while (q < TwoTo53) q = Quotient(numerator, denominator, ++t, out rest);
        int exponent = 53 - t; // the number is at least 2^exponent and below twice that
        if (exponent > 1023) return double.PositiveInfinity;
        bool subnormal = exponent < -1022;
        // below 2^-1022 the last bit of a double is 2^-1074
        if (subnormal) q = Quotient(numerator, denominator, 1075, out rest);
        long m = (long)(q >> 1);
        if (!q.IsEven && (rest || (m & 1) == 1)) m++;
        // a subnormal double is its last bits; rounded up to 2^52, they are the smallest normal double
        if (subnormal) return BitConverter.Int64BitsToDouble(m);
        if (m == 1L << 53)
        {
            m >>= 1;
            if (++exponent > 1023) return double.PositiveInfinity;
        }
        return BitConverter.Int64BitsToDouble(((long)(exponent + 1023) << 52) | (m & ((1L << 52) - 1)));
    }

    private static BigInteger Quotient(BigInteger numerator, BigInteger denominator, int t, out bool rest)
    {
        if (t >= 0) numerator <<= t;
        else denominator <<= -t;
        var q = BigInteger.DivRem(numerator, denominator, out var remainder);
        rest = !remainder.IsZero;
        return q;
    }

    private static int BitLength(BigInteger value)
    {
        byte[] bytes = value.ToByteArray(); // little-endian, a 0 at the end if the top bit would be set
        int top = bytes.Length - 1;
        while (top > 0 && bytes[top] == 0) top--;
        int bits = 0;
        for (int b = bytes[top]; b != 0; b >>= 1) bits++;
        return top * 8 + bits;
    }
}
