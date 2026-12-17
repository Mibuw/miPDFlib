using System.Diagnostics;
using System.Text.RegularExpressions;
using MiPdf.Text.Shaping;

namespace MiPdf.Tests.Text;

/// <summary>
/// The automaton that reads the syllable grammar of the Indic shaper in linear time, compared with .NET's Regex (with
/// RegexOptions.NonBacktracking on .NET; the backtracking engine of .NET Framework only for short texts).
/// </summary>
public class PatternAutomatonTests
{
#if NET
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const int RandomLength = 48;
#else
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private const int RandomLength = 12;
#endif

    private static Regex[] AsRegex(IEnumerable<string> patterns) => patterns.Select(p => new Regex("^(?:" + p + ")$", Options)).ToArray();

    /// <summary>Every text over the letters up to the length.</summary>
    private static IEnumerable<string> All(string letters, int length)
    {
        IEnumerable<string> texts = new[] { "" };
        for (int i = 0; i < length; i++)
        {
            texts = texts.SelectMany(t => letters.Select(c => t + c)).ToList();
            foreach (var text in texts) yield return text;
        }
    }

    /// <summary>
    /// The automaton with room for every set of states, and with room for one (it works out the others for each
    /// character).
    /// </summary>
    private static PatternAutomaton[] Automata(IReadOnlyList<string> patterns) =>
        new[] { new PatternAutomaton(patterns), new PatternAutomaton(patterns, maxStates: 1) };

    private static void SameAsRegex(IReadOnlyList<string> patterns, IEnumerable<string> texts)
    {
        var automata = Automata(patterns);
        var regexes = AsRegex(patterns);
        foreach (var text in texts)
            for (int p = 0; p < patterns.Count; p++)
                foreach (var automaton in automata)
                    Assert.True(regexes[p].IsMatch(text) == automaton.IsMatch(p, text.AsSpan()), $"'{patterns[p]}' on '{text}'");
    }

    [Theory]
    [InlineData("a")]
    [InlineData("ab|c")]
    [InlineData("(?:ab)*c?")]
    [InlineData("a+b")]
    [InlineData("[xy]+z*")]
    [InlineData("(?:a|)b")]
    [InlineData("(?:)")]
    [InlineData("")]
    [InlineData("(?:a?)*b")]
    [InlineData("(?:a*)+")]
    [InlineData("a??b*?")]
    [InlineData("(?:x|y(?:z|ab*)+)?c")]
    public void ExpressionsMatchAsRegexMatchesThem(string pattern) => SameAsRegex(new[] { pattern }, All("abcxyz", 5));

    [Theory]
    [InlineData("(a)")]
    [InlineData("a{2}")]
    [InlineData("[^a]")]
    [InlineData("[a-z]")]
    [InlineData("[]")]
    [InlineData("[ab")]
    [InlineData(".")]
    [InlineData("\\d")]
    [InlineData("a)")]
    [InlineData("(?:a")]
    [InlineData("^a$")]
    [InlineData("*a")]
    public void OtherSyntaxIsRejected(string pattern) => Assert.Throws<ArgumentException>(() => new PatternAutomaton(new[] { pattern }));

    /// <summary>The letters of the syllable grammar and one it does not use.</summary>
    private static string SyllableLetters() =>
        new string(IndicShaper.SyllablePatterns().SelectMany(p => p).Where(char.IsLetter).Distinct().OrderBy(c => c).ToArray()) + "x";

    /// <summary>Texts of pieces of syllables, which match more often than texts of random letters.</summary>
    private static IEnumerable<string> SyllableLikeTexts(int count, int maxLength, int seed)
    {
        string[] pieces = { "c", "R", "j", "w", "h", "m", "n", "r", "s", "a", "k", "e", "t", "v", "p", "d", "y", "x",
            "cj", "hc", "jhc", "hjc", "hjnc", "Rh", "wr", "nn", "jm", "wm", "mnh", "ss", "hw", "ww", "jw" };
        var random = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            var text = "";
            int length = random.Next(1, maxLength + 1);
            while (text.Length < length) text += pieces[random.Next(pieces.Length)];
            yield return text.Substring(0, length);
        }
    }

    [Fact]
    public void SyllablesMatchAsRegexMatchesThem()
    {
        var patterns = IndicShaper.SyllablePatterns();
        SameAsRegex(patterns, All(SyllableLetters(), 4));
        SameAsRegex(patterns, SyllableLikeTexts(20000, RandomLength, 4848));
    }

    /// <summary>
    /// The longest match is that of the expressions tried on the text from its full length down, the first expression
    /// on ties, as the shaper did with Regex.
    /// </summary>
    [Fact]
    public void TheLongestMatchIsThatOfTheExpressions()
    {
        var patterns = IndicShaper.SyllablePatterns();
        var automata = Automata(patterns);
        var regexes = AsRegex(patterns);
        int matched = 0;
        foreach (var text in SyllableLikeTexts(5000, RandomLength, 2024))
        {
            (int, int) expected = (0, -1);
            for (int length = text.Length; length >= 1 && expected.Item2 < 0; length--)
                for (int p = 0; p < regexes.Length; p++)
                    if (regexes[p].IsMatch(text.Substring(0, length)))
                    {
                        expected = (length, p);
                        break;
                    }
            foreach (var automaton in automata) Assert.Equal(expected, automaton.LongestMatch(text.AsSpan()));
            if (expected.Item1 > 3) matched++;
        }
        // the texts reach longer syllables of every kind
        Assert.True(matched > 500, $"{matched} texts with a match of more than 3 letters");
    }

    /// <summary>
    /// Threads that read with one automaton at the same time, each starting at another text, so that they find new
    /// sets of states at the same time, get what one thread gets.
    /// </summary>
    [Fact]
    public void ThreadsReadAsOneThreadReads()
    {
        var patterns = IndicShaper.SyllablePatterns();
        var texts = SyllableLikeTexts(4000, 48, 77).ToArray();
        var single = new PatternAutomaton(patterns);
        var expected = texts.Select(t => single.LongestMatch(t.AsSpan())).ToArray();
        const int Threads = 8;
        for (int round = 0; round < 5; round++)
        {
            var shared = new PatternAutomaton(patterns);
            var results = new (int, int)[Threads][];
            var errors = new List<Exception>();
            using var start = new Barrier(Threads);
            var threads = Enumerable.Range(0, Threads).Select(n => new Thread(() =>
            {
                try
                {
                    var result = new (int, int)[texts.Length];
                    start.SignalAndWait();
                    for (int k = 0; k < texts.Length; k++)
                    {
                        int i = (k + n * texts.Length / Threads) % texts.Length;
                        result[i] = shared.LongestMatch(texts[i].AsSpan());
                    }
                    results[n] = result;
                }
                catch (Exception ex)
                {
                    lock (errors) errors.Add(ex);
                }
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            Assert.Empty(errors);
            foreach (var result in results) Assert.Equal(expected, result);
        }
    }

    /// <summary>
    /// Consonant, joiner and virama repeated: a backtracking engine tries exponentially many ways to split them between
    /// the parts of the grammar (.NET Framework took 0.1 s for 48 letters, and the shaper asks up to 240 times per
    /// syllable); the automaton reads them once.
    /// </summary>
    [Fact]
    public void HostileSyllablesAreReadInLinearTime()
    {
        var automaton = new PatternAutomaton(IndicShaper.SyllablePatterns());
        var text = string.Concat(Enumerable.Repeat("cjh", 10000)) + "x";
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < text.Length; i++) automaton.LongestMatch(text.AsSpan(i, Math.Min(48, text.Length - i)));
        Assert.True(watch.Elapsed < TestHelpers.Seconds(5), $"{watch.Elapsed.TotalSeconds:F1} s");
    }
}
