using System.Globalization;
using System.Numerics;
using System.Text;
using MiPdf.IO;

namespace MiPdf.Tests.Core;

/// <summary>
/// The reading of decimal numbers of the netstandard2.0 build (.NET Framework's double.Parse is off in the last bit
/// for some numbers of 17 and more digits): compared with .NET's double.Parse on .NET, and on every target with
/// numbers whose double is known - the midpoints between neighbouring doubles go to the even one.
/// </summary>
public class RealNumberTests
{
    private static double Read(string text)
    {
        Assert.True(RealNumbers.TryParseDecimal(text, NumberStyles.Float, out double value), text);
        return value;
    }

    private static void AssertBits(double expected, double actual, string text) =>
        Assert.True(BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
            $"{text}: {actual:R}, expected {expected:R}");

    [Theory]
    [InlineData("0.1", 0x3FB999999999999AL)]
    [InlineData("1e23", 0x44B52D02C7E14AF6L)]                       // 10^23 is no double: the one below is nearer
    [InlineData("9007199254740993", 0x4340000000000000L)]           // 2^53 + 1: between 2^53 and 2^53 + 2, to the even one
    [InlineData("9007199254740995", 0x4340000000000002L)]           // 2^53 + 3: to 2^53 + 4
    [InlineData("4.9406564584124654e-324", 0x0000000000000001L)]    // the smallest double
    [InlineData("2.4703282292062327e-324", 0x0000000000000000L)]    // below half of it
    [InlineData("2.4703282292062328e-324", 0x0000000000000001L)]    // above half of it
    [InlineData("2.2250738585072011e-308", 0x000FFFFFFFFFFFFFL)]    // the largest subnormal double
    [InlineData("2.2250738585072012e-308", 0x0010000000000000L)]    // the smallest normal one
    [InlineData("1.7976931348623157e308", 0x7FEFFFFFFFFFFFFFL)]     // the largest double
    [InlineData("1.7976931348623158e308", 0x7FEFFFFFFFFFFFFFL)]
    [InlineData("1.7976931348623159e308", 0x7FF0000000000000L)]     // beyond half a step above it: infinity
    [InlineData("1e400", 0x7FF0000000000000L)]
    [InlineData("-1e400", unchecked((long)0xFFF0000000000000UL))]
    [InlineData("1e-400", 0x0000000000000000L)]
    [InlineData("-1e-400", unchecked((long)0x8000000000000000UL))]  // -0
    [InlineData("-0", unchecked((long)0x8000000000000000UL))]
    [InlineData("  +12.5e+0  ", 0x4029000000000000L)]
    [InlineData("0.000e99999999999", 0x0000000000000000L)]
    [InlineData("1e99999999999", 0x7FF0000000000000L)]
    public void KnownNumbersAreTheirDoubles(string text, long bits)
    {
        AssertBits(BitConverter.Int64BitsToDouble(bits), Read(text), text);
#if NET
        AssertBits(BitConverter.Int64BitsToDouble(bits), double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), text);
#endif
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("-")]
    [InlineData("1e")]
    [InlineData("1e+")]
    [InlineData("e5")]
    [InlineData("1.2.3")]
    [InlineData("Infinity")]
    [InlineData("NaN")]
    [InlineData("0x10")]
    public void OtherTextIsLeftToDoubleTryParse(string text) =>
        Assert.Null(RealNumbers.TryParseDecimal(text, NumberStyles.Float, out _));

    [Fact]
    public void LongNumbersAreReadExactly()
    {
        AssertBits(0, Read("0." + new string('0', 1000) + "1"), "1e-1001");
        AssertBits(double.PositiveInfinity, Read("1" + new string('0', 400)), "1e400");
        // the digits beyond those kept still count: just above 1 + 2^-53, the midpoint between 1 and the next double
        string midpoint = "1.00000000000000011102230246251565404236316680908203125";
        AssertBits(1, Read(midpoint), midpoint);
        AssertBits(BitConverter.Int64BitsToDouble(0x3FF0000000000001L), Read(midpoint + new string('0', 1000) + "1"), "above it");
    }

    /// <summary>Numbers that .NET Framework's double.Parse reads as the double next to the nearest one.</summary>
    [Theory]
    [InlineData("427334061178951712.8601523235475453")]
    [InlineData("90530680226266024.00790094")]
    [InlineData("1.9737290237908405878")]
    [InlineData("5517552358918.139162080071042")]
    [InlineData("8591194247035.59033669")]
    [InlineData("9.7005035434278328365302810")]
    [InlineData(".143845001204669767749584")]
    public void TheLexerReadsLongRealsExactly(string text)
    {
        var lexer = new PdfLexer(Encoding.ASCII.GetBytes(text));
        Assert.True(lexer.Next());
        AssertBits(Read(text), lexer.RealValue, text);
#if NET
        AssertBits(double.Parse(text, CultureInfo.InvariantCulture), lexer.RealValue, text);
#endif
    }

    private static (BigInteger M, int E) Parts(double x)
    {
        long bits = BitConverter.DoubleToInt64Bits(x);
        int exponent = (int)((bits >> 52) & 0x7FF);
        long fraction = bits & 0xFFFFFFFFFFFFFL;
        return exponent == 0 ? (fraction, -1074) : (fraction | (1L << 52), exponent - 1075);
    }

    /// <summary>The exact decimal number halfway between a double and the next.</summary>
    private static string Midpoint(double x, double next)
    {
        var (mx, ex) = Parts(x);
        var (mn, en) = Parts(next);
        int low = Math.Min(ex, en);
        var sum = (mx << (ex - low)) + (mn << (en - low)); // the midpoint is sum · 2^(low - 1)
        int k = low - 1;
        if (k >= 0) return (sum << k).ToString(CultureInfo.InvariantCulture);
        // sum · 2^k = sum · 5^-k / 10^-k
        string digits = (sum * BigInteger.Pow(5, -k)).ToString(CultureInfo.InvariantCulture).PadLeft(-k + 1, '0');
        return digits.Substring(0, digits.Length + k) + "." + digits.Substring(digits.Length + k);
    }

    [Fact]
    public void MidpointsGoToTheEvenDouble()
    {
        var random = new Random(767);
        for (int n = 0; n < 2000; n++)
        {
            // a finite positive double of any exponent, normal or subnormal, below the largest one
            long bits = ((long)random.Next(0, 2047) << 52) | ((long)random.Next() << 21) | (long)random.Next(0, 1 << 21);
            if (bits >= 0x7FEFFFFFFFFFFFFFL) continue;
            double x = BitConverter.Int64BitsToDouble(bits), next = BitConverter.Int64BitsToDouble(bits + 1);
            string midpoint = Midpoint(x, next);
            double even = (bits & 1) == 0 ? x : next;
            AssertBits(even, Read(midpoint), midpoint);
            // a little below and above it: the nearer double (a midpoint with a point ends in 5; one without is 2 or more
            // above the double below it)
            bool point = midpoint.IndexOf('.') >= 0;
            string below = point
                ? midpoint.Substring(0, midpoint.Length - 1) + "4"
                : (BigInteger.Parse(midpoint, CultureInfo.InvariantCulture) - 1).ToString(CultureInfo.InvariantCulture) + ".9";
            string above = midpoint + (point ? "000001" : ".000001");
            AssertBits(x, Read(below), below);
            AssertBits(next, Read(above), above);
#if NET
            AssertBits(even, double.Parse(midpoint, CultureInfo.InvariantCulture), midpoint);
#endif
        }
    }

#if NET
    /// <summary>Random decimal numbers: signs, up to 25 digits before and 30 after the point, exponents, long numbers.</summary>
    private static string RandomNumber(Random random)
    {
        var text = new StringBuilder();
        if (random.Next(20) == 0) text.Append(' ');
        text.Append(random.Next(3) switch { 0 => "", 1 => "-", _ => "+" });
        void Digits(int count)
        {
            for (int i = 0; i < count; i++) text.Append((char)('0' + random.Next(10)));
        }
        Digits(random.Next(50) == 0 ? random.Next(700, 1000) : random.Next(0, 26));
        if (random.Next(4) != 0)
        {
            text.Append('.');
            Digits(random.Next(50) == 0 ? random.Next(700, 1000) : random.Next(0, 31));
        }
        if (random.Next(3) == 0)
            text.Append(random.Next(2) == 0 ? 'e' : 'E').Append(random.Next(3) switch { 0 => "", 1 => "-", _ => "+" })
                .Append(random.Next(4) == 0 ? random.Next(290, 345) : random.Next(0, 400));
        if (random.Next(20) == 0) text.Append(' ');
        return text.ToString();
    }

    [Fact]
    public void NumbersAreReadAsDotNetReadsThem()
    {
        var random = new Random(3000);
        for (int n = 0; n < 200_000; n++)
        {
            string text = RandomNumber(random);
            bool expected = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double dotNet);
            bool? read = RealNumbers.TryParseDecimal(text, NumberStyles.Float, out double value);
            if (read == null)
            {
                Assert.False(expected, $"'{text}' is read by .NET");
                continue;
            }
            Assert.True(expected == read, $"'{text}': {read}, .NET {expected}");
            AssertBits(dotNet, value, text);
        }
    }

    [Theory]
    [InlineData(NumberStyles.AllowDecimalPoint, "-1.5")]
    [InlineData(NumberStyles.AllowDecimalPoint, " 1.5")]
    [InlineData(NumberStyles.AllowDecimalPoint, "1e5")]
    [InlineData(NumberStyles.AllowLeadingSign, "1.5")]
    [InlineData(NumberStyles.AllowExponent, "-1e5")]
    public void OnlyWhatTheStyleAllowsIsRead(NumberStyles style, string text)
    {
        Assert.False(double.TryParse(text, style, CultureInfo.InvariantCulture, out _));
        Assert.Null(RealNumbers.TryParseDecimal(text, style, out _));
    }
#endif
}
