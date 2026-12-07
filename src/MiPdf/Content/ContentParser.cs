using MiPdf.IO;
using MiPdf.Objects;

namespace MiPdf.Content;

/// <summary>An operator with its operands from a content stream.</summary>
public sealed class ContentOperation
{
    internal ContentOperation(string op, PdfObject[] operands)
    {
        Operator = op;
        Operands = operands;
    }

    /// <summary>The operator, e.g. "Tj", "re" or "cm".</summary>
    public string Operator { get; }

    /// <summary>The operands preceding the operator, in stream order.</summary>
    public IReadOnlyList<PdfObject> Operands { get; }

    /// <summary>For inline images (operator "BI"): the image dictionary and data.</summary>
    public PdfStream? InlineImage { get; internal set; }

    /// <summary>Returns the operation in content stream syntax: operands followed by the operator.</summary>
    public override string ToString() => string.Join(' ', Operands.Select(o => o.ToString())) + " " + Operator;
}

/// <summary>Parses content streams into operations (ISO 32000-2, 7.8.2).</summary>
public static class ContentParser
{
    /// <summary>
    /// Parses decoded content stream bytes into operations. The sequence is evaluated lazily. Malformed syntax is read
    /// tolerantly, as viewers do (unknown tokens become operators, unterminated strings, arrays and dictionaries end at
    /// the end of the data). Operands that cannot be parsed at all (nested deeper than the parser allows) end the
    /// sequence there, or throw a <see cref="PdfParseException"/> if <paramref name="strict"/> is true. So does an
    /// operation with more than 100,000 operands, the elements of their arrays and dictionaries counted (ordinary
    /// content has some hundred at most): a few bytes of compressed content could otherwise make it take gigabytes.
    /// </summary>
    public static IEnumerable<ContentOperation> Parse(byte[] content, bool strict = false)
    {
        var lexer = new PdfLexer(content);
        var parser = new PdfObjectParser(lexer) { AllowReferences = false, MaxObjects = ContentLimits.MaxOperationObjects };
        // the operands are gathered in one list and handed out as an array of their number
        var operands = new List<PdfObject>(8);
        while (lexer.Next())
        {
            PdfObject? operand;
            ContentOperation? operation = null;
            try
            {
                if (lexer.Kind == TokenKind.Keyword)
                {
                    string op = lexer.Text;
                    if (op is "true" or "false" or "null")
                    {
                        operands.Add(parser.ParseCurrent(0)!);
                        continue;
                    }
                    operation = new ContentOperation(op, operands.Count == 0 ? Array.Empty<PdfObject>() : operands.ToArray());
                    operands.Clear();
                    if (op == "BI") operation.InlineImage = ReadInlineImage(lexer, parser);
                    parser.ResetCount();
                    operand = null;
                }
                else if (lexer.Kind is TokenKind.ArrayEnd or TokenKind.DictEnd or TokenKind.BraceOpen or TokenKind.BraceClose) continue;
                else operand = parser.ParseCurrent(0);
            }
            catch (PdfParseException ex) when (!strict)
            {
                DiagnosticContext.Warning(PdfDiagnosticCode.ContentDamaged, parser.LimitReached
                    ? "A content stream has an operation with more than " + ContentLimits.MaxOperationObjects.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) +
                      " operands (with the elements of their arrays and dictionaries); the rest of it is ignored."
                    : $"A content stream has a syntax error ({ex.Message}); the rest of it is ignored.");
                yield break;
            }
            if (operation != null) yield return operation;
            else if (operand != null) operands.Add(operand);
        }
    }

    /// <summary>Reads "key value ... ID data EI" after the BI operator.</summary>
    private static PdfStream ReadInlineImage(PdfLexer lexer, PdfObjectParser parser)
    {
        var dict = new PdfDictionary();
        while (lexer.Next())
        {
            if (lexer.Kind == TokenKind.Keyword && lexer.Text == "ID") break;
            if (lexer.Kind != TokenKind.Name) continue;
            var key = PdfName.FromDocument(lexer.Text);
            var value = parser.ParseObject();
            if (value != null) dict[key] = value;
        }
        var data = lexer.Data;
        int start = lexer.Position;
        if (start < lexer.End && PdfLexer.IsWhitespace(data[start])) start++;
        int end = start;
        // search "EI" surrounded by whitespace (the data itself may contain these bytes)
        int p = start;
        while (true)
        {
            int idx = lexer.IndexOf("EI"u8, p);
            if (idx < 0)
            {
                end = lexer.End;
                lexer.Position = lexer.End;
                break;
            }
            bool before = idx > start && PdfLexer.IsWhitespace(data[idx - 1]);
            bool after = idx + 2 >= lexer.End || PdfLexer.IsWhitespace(data[idx + 2]) || PdfLexer.IsDelimiter(data[idx + 2]);
            if (before && after)
            {
                end = idx - 1;
                lexer.Position = idx + 2;
                break;
            }
            p = idx + 2;
        }
        return new PdfStream(dict, data.AsSpan(start, Math.Max(0, end - start)).ToArray());
    }
}
