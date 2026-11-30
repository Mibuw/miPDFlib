namespace MiPdf.Text;

/// <summary>
/// Text taken from a document for XML output. Strings of a PDF may hold characters XML 1.0 does not allow – control
/// characters from a font's mapping, lone surrogates – and an XML writer rejects them with an exception.
/// </summary>
internal static class XmlText
{
    /// <summary>
    /// The text with every character XML 1.0 does not allow replaced by U+FFFD (the text itself if it has none).
    /// Allowed are tab, line feed, carriage return, U+0020 to U+D7FF, U+E000 to U+FFFD and surrogate pairs.
    /// </summary>
    public static string Clean(string text)
    {
        int bad = FirstInvalid(text, 0);
        if (bad < 0) return text;
        var chars = text.ToCharArray();
        while (bad >= 0)
        {
            chars[bad] = '�';
            bad = FirstInvalid(text, bad + 1);
        }
        return new string(chars);
    }

    private static int FirstInvalid(string text, int start)
    {
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c >= 0x20 && c < 0xD800 || c is '\t' or '\n' or '\r' || c >= 0xE000 && c <= 0xFFFD) continue;
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }
            return i;
        }
        return -1;
    }
}
