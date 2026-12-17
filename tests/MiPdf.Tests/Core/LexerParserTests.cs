using System.Text;
using MiPdf.IO;
using MiPdf.Objects;

namespace MiPdf.Tests.Core;

public class LexerParserTests
{
    private static PdfObject? Parse(string text) =>
        new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes(text))).ParseObject();

    [Theory]
    [InlineData("123", 123d, true)]
    [InlineData("-17", -17d, true)]
    [InlineData("+5", 5d, true)]
    [InlineData("3.25", 3.25, false)]
    [InlineData("-.5", -0.5, false)]
    [InlineData("4.", 4d, false)]
    [InlineData("--5", -5d, true)]
    [InlineData("0.00-5", 0d, false)]
    [InlineData("1.2.3", 1.2, false)]
    public void ParsesNumbers(string text, double expected, bool isInteger)
    {
        var n = Assert.IsType<PdfNumber>(Parse(text));
        Assert.Equal(expected, n.Value, 6);
        Assert.Equal(isInteger, n.IsInteger);
    }

    [Fact]
    public void ParsesLiteralStringWithEscapes()
    {
        var s = Assert.IsType<PdfString>(Parse(@"(a\(b\)c\\d\n\101\0533 (nested) x\
y)"));
        Assert.Equal("a(b)c\\d\nA+3 (nested) xy", Encoding.Latin1.GetString(s.Bytes));
    }

    [Theory]
    [InlineData("(\\n\\r\\t\\b\\f)", "\n\r\t\b\f")]
    [InlineData("(a\rb\r\nc\nd)", "a\nb\nc\nd")] // every end-of-line marker becomes a line feed
    [InlineData("(a\\\r\nb\\\rc\\\nd)", "abcd")] // a backslash before an end of line continues the line
    [InlineData("(\\7\\5x\\12\\8\\777)", "\u0007\u0005x\n8ÿ")] // short octal escapes; an unknown escape is the character; overflow is ignored
    [InlineData("(a\r", "a\n")] // unterminated strings end with the data
    [InlineData("(a\\", "a")]
    [InlineData("(a\\\r", "a")]
    [InlineData("(\\1", "\u0001")]
    [InlineData("(\\12", "\n")]
    public void ReadsLiteralStrings(string text, string expected)
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes(text));
        Assert.True(lexer.Next());
        Assert.Equal(TokenKind.String, lexer.Kind);
        Assert.Equal(expected, Encoding.Latin1.GetString(lexer.Bytes));
    }

    [Fact]
    public void ParsesHexString()
    {
        var s = Assert.IsType<PdfString>(Parse("<48 65 6C6C 6F7>"));
        Assert.Equal(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F, 0x70 }, s.Bytes);
        Assert.True(s.IsHex);
    }

    [Theory]
    [InlineData("<4 8\n6\t1>", new byte[] { 0x48, 0x61 })] // white space between the digits of one byte
    [InlineData("<414", new byte[] { 0x41, 0x40 })] // unterminated, with an odd digit
    public void ReadsHexStrings(string text, byte[] expected)
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes(text));
        Assert.True(lexer.Next());
        Assert.Equal(TokenKind.HexString, lexer.Kind);
        Assert.Equal(expected, lexer.Bytes);
    }

    [Fact]
    public void ParsesNamesWithHexEscapes()
    {
        var n = Assert.IsType<PdfName>(Parse("/A#20B#23"));
        Assert.Equal("A B#", n.Value);
    }

    [Theory]
    [InlineData("/A#4", "A#4")] // an escape cut off by the end of the data is kept as it is
    [InlineData("/A#", "A#")]
    [InlineData("/#C3#A4", "ä")] // UTF-8
    [InlineData("/#E4b", "äb")] // not UTF-8: Latin-1
    [InlineData("/A#80", "A\u0080")]
    [InlineData("/ä", "ä")] // a byte above 127 written as it is
    public void ReadsNames(string text, string expected)
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes(text));
        Assert.True(lexer.Next());
        Assert.Equal(TokenKind.Name, lexer.Kind);
        Assert.Equal(expected, lexer.Text);
    }

    [Fact]
    public void NamesWithUnpairedSurrogatesAreTheNamesTheFileHas()
    {
        // UTF-8 writes an unpaired surrogate as U+FFFD: two keys that differ only there are one key in the file
        Assert.Equal("A\uFFFDB", PdfName.Get("A\uD800B").Value);
        Assert.Equal("\uFFFD\uFFFD", PdfName.Get("/\uDC00\uD800").Value);
        Assert.Equal("/\uFFFD", PdfName.Get("//\uD800").Value); // only one leading slash is removed
        Assert.Same(PdfName.Get("x\uFFFD"), PdfName.Get("x\uDFFF"));
        Assert.Equal("\U0001F600", PdfName.Get("\U0001F600").Value); // a pair stays
        var dict = new PdfDictionary { [PdfName.Get("\uD800")] = new PdfNumber(1), [PdfName.Get("\uDC00")] = new PdfNumber(2) };
        var key = Assert.Single(dict.Keys);
        using var ms = new MemoryStream();
        new PdfObjectSerializer().Write(dict, new PdfOutput(ms));
        var parsed = Assert.IsType<PdfDictionary>(Parse(Encoding.Latin1.GetString(ms.ToArray())));
        Assert.Equal(2, parsed.GetInt(key));
    }

    [Fact]
    public void NameEscapeDoesNotReadPastTheWindow()
    {
        // the lexer of an object stream or content stream sees a window of the data only
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes("/A#41"), 0, 4);
        Assert.True(lexer.Next());
        Assert.Equal("A#4", lexer.Text);
    }

    [Fact]
    public void ReadsBracesStrayParenthesesAndTrailingComments()
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes("{ 1 } ) %comment without end of line"));
        Assert.True(lexer.Next());
        Assert.Equal(TokenKind.BraceOpen, lexer.Kind);
        Assert.True(lexer.Next());
        Assert.Equal(TokenKind.Integer, lexer.Kind);
        Assert.True(lexer.Next());
        Assert.Equal(TokenKind.BraceClose, lexer.Kind);
        Assert.True(lexer.Next());
        Assert.True(lexer.IsKeyword(")"));
        Assert.False(lexer.Next());
        Assert.Equal(TokenKind.Eof, lexer.Kind);
        Assert.True(lexer.HitEnd);
    }

    [Fact]
    public void FindsBytesWithinTheWindowOnly()
    {
        var lexer = new PdfLexer(Encoding.ASCII.GetBytes("EI xEI EI"), 0, 7);
        Assert.Equal(0, lexer.IndexOf("EI"u8, 0));
        Assert.Equal(4, lexer.IndexOf("EI"u8, 1));
        Assert.Equal(-1, lexer.IndexOf("EI"u8, 5)); // the next one lies past the window
        Assert.Equal(-1, lexer.IndexOf("EI"u8, 7));
    }

    [Fact]
    public void ParsesNestedDictionaryWithReferences()
    {
        var d = Assert.IsType<PdfDictionary>(Parse("<< /Type /Page /Kids [1 0 R 2 0 R] /Count 2 /Sub << /X true /Y null >> /N -3.5 >>"));
        Assert.Equal(PdfName.Page, d.GetName(PdfName.Type));
        var kids = Assert.IsType<PdfArray>(d[PdfName.Kids]);
        Assert.Equal(2, kids.Count);
        var r = Assert.IsType<PdfReference>(kids[1]);
        Assert.Equal(2, r.ObjectNumber);
        Assert.Equal(2, d.GetInt(PdfName.Count));
        var sub = d.GetDictionary("Sub")!;
        Assert.True(sub.GetBool("X"));
        Assert.False(sub.ContainsKey("Y")); // null values are treated as absent
        Assert.Equal(-3.5, d.GetDouble(PdfName.N));
    }

    [Fact]
    public void ArrayOfIntegersIsNotMistakenForReferences()
    {
        var a = Assert.IsType<PdfArray>(Parse("[1 2 3 4 R 5]"));
        Assert.Equal(4, a.Count);
        Assert.IsType<PdfNumber>(a[0]);
        Assert.IsType<PdfNumber>(a[1]);
        Assert.IsType<PdfReference>(a[2]);
    }

    [Fact]
    public void SkipsComments()
    {
        var a = Assert.IsType<PdfArray>(Parse("[1 % comment ]\n 2]"));
        Assert.Equal(2, a.Count);
    }

    [Theory]
    [InlineData("[1 2 endobj 7", "[1 2]", "endobj")] // no "]": the array ends before the keyword
    [InlineData("[1 >> 2]", "[1]", null)]
    [InlineData("<< /A 1 endobj /B 2", "<</A 1>>", "endobj")] // no ">>"
    [InlineData("<< /A 1 stream\nxyz", "<</A 1>>", "stream")]
    [InlineData("<< /A endobj /B 2", "<<>>", "endobj")] // a key without value before the keyword
    [InlineData("[<< /A >> 5]", "[<<>> 5]", null)] // a key without value at the end
    [InlineData("<< /A", "<<>>", null)]
    [InlineData("<< 1 /A 2 (x) /B 3 >>", "<</A 2/B 3>>", null)] // values without keys are skipped
    public void MalformedObjectsAreReadAsFarAsTheyGo(string text, string expected, string? next)
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes(text));
        Assert.Equal(expected, new PdfObjectParser(lexer).ParseObject()!.ToString());
        if (next != null)
        {
            // the keyword that ended the object is read next
            Assert.True(lexer.Next());
            Assert.Equal(next, lexer.Text);
        }
    }

    [Fact]
    public void SerializerRoundTrip()
    {
        var dict = new PdfDictionary();
        dict["Name"] = PdfName.Get("With Space");
        dict["Text"] = new PdfString("Grüße (äöü)");
        dict["Unicode"] = new PdfString("日本語");
        dict["Real"] = new PdfNumber(1.0 / 3);
        dict["Arr"] = new PdfArray(new PdfNumber(1), PdfBoolean.True, PdfNull.Instance);
        var text = dict.ToString();
        var parsed = Assert.IsType<PdfDictionary>(Parse(text));
        Assert.Equal("With Space", parsed.GetName("Name")!.Value);
        Assert.Equal("Grüße (äöü)", parsed.GetText("Text"));
        Assert.Equal("日本語", parsed.GetText("Unicode"));
        Assert.Equal(0.333333, parsed.GetDouble("Real"), 6);
    }

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(1e-9, "0")]
    [InlineData(12345678.0, "12345678")]
    [InlineData(1.23456789, "1.234568")]
    [InlineData(1.2345678901234568E+17, "123456789012345680")]
    [InlineData(-1e23, "-99999999999999991611392")]
    public void FormatsRealsWithoutExponent(double value, string expected) =>
        Assert.Equal(expected, PdfNumber.FormatReal(value));

    [Theory]
    [InlineData(double.MaxValue)]
    [InlineData(-double.MaxValue)]
    [InlineData(4e300)]
    public void LargeRealsAreReadBackUnchanged(double value)
    {
        // with 15 significant digits only, the largest ones were read back as infinity and then written as 0
        var parsed = Assert.IsType<PdfNumber>(Parse(PdfNumber.FormatReal(value)));
        Assert.Equal(value, parsed.Value);
    }

    [Fact]
    public void PdfDateRoundTrip()
    {
        var date = new DateTimeOffset(2026, 10, 28, 14, 5, 9, TimeSpan.FromHours(1));
        var s = PdfDate.Format(date);
        Assert.Equal("D:20261028140509+01'00'", s);
        Assert.Equal(date, PdfDate.Parse(s));
        Assert.Equal(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), PdfDate.Parse("D:2020"));
    }
}
