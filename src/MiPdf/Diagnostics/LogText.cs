using System.Text;

namespace MiPdf;

/// <summary>
/// Makes text for messages safe to log: messages carry names and texts from documents, which may contain line breaks
/// and other control characters (a PDF name can contain any byte). Control characters, line and paragraph separators
/// and the characters that change the direction of text are written as <c>\uXXXX</c>, so that a document cannot start
/// a new log entry or reorder one.
/// </summary>
internal static class LogText
{
    public static string Escape(string text)
    {
        if (text == null || !text.Any(NeedsEscape)) return text!;
        var result = new StringBuilder(text.Length + 16);
        foreach (char c in text)
        {
            if (NeedsEscape(c)) result.Append("\\u").Append(((int)c).ToString("X4"));
            else result.Append(c);
        }
        return result.ToString();
    }

    public static IReadOnlyList<string> Escape(IEnumerable<string> texts) => texts.Select(Escape).ToList();

    // control characters; line and paragraph separator; Arabic letter mark, left-to-right and right-to-left mark;
    // embeddings, overrides and isolates of the bidirectional algorithm
    public static bool NeedsEscape(char c) => char.IsControl(c) || (int)c is 0x2028 or 0x2029 or 0x061C or 0x200E or 0x200F
        or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069);
}
