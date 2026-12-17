using System.Globalization;
using System.Text;

namespace MiPdf.Text;

/// <summary>
/// Text taken from a document for XML output. Strings of a PDF may hold characters XML 1.0 does not allow – control
/// characters from a font's mapping, lone surrogates – and an XML writer rejects them with an exception.
/// </summary>
internal static class XmlText
{
    /// <summary>
    /// Text for HTML as WebUtility.HtmlEncode of .NET writes it: the five markup characters as entities, U+00A0 to
    /// U+00FF and the characters beyond the BMP as numeric references, lone surrogates as U+FFFD, the rest as it is.
    /// Mono's WebUtility writes more characters as references; the output is to be the same everywhere.
    /// </summary>
    public static string Html(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '<': sb.Append("&lt;"); continue;
                case '>': sb.Append("&gt;"); continue;
                case '"': sb.Append("&quot;"); continue;
                case '\'': sb.Append("&#39;"); continue;
                case '&': sb.Append("&amp;"); continue;
            }
            if (c >= 160 && c < 256)
                sb.Append("&#").Append(((int)c).ToString(CultureInfo.InvariantCulture)).Append(';');
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                sb.Append("&#").Append(char.ConvertToUtf32(c, text[++i]).ToString(CultureInfo.InvariantCulture)).Append(';');
            else
                sb.Append(char.IsSurrogate(c) ? '\uFFFD' : c);
        }
        return sb.ToString();
    }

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
