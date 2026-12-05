using MiPdf.Objects;

namespace MiPdf.PostScript;

/// <summary>
/// Removes the active content that pdfmark operators can put into a converted document (unless
/// <see cref="PostScriptOptions.AllowActiveContent"/>): actions other than going to a place in the document, a web
/// link, a named action (such as the next page) or an article thread – wherever they are, also as additional actions
/// and in chains of actions –, document-level JavaScript, XFA forms, and multimedia and 3D annotations.
/// </summary>
internal static class ActiveContent
{
    private static readonly HashSet<string> AllowedActions = ["GoTo", "URI", "Named", "Thread"];
    private static readonly HashSet<string> MediaAnnotations = ["Screen", "Movie", "Sound", "RichMedia", "3D"];

    private static readonly PdfName A = PdfName.Get("A"), AA = PdfName.Get("AA"), OpenAction = PdfName.Get("OpenAction"),
        Next = PdfName.Get("Next"), S = PdfName.Get("S"), JavaScript = PdfName.Get("JavaScript"), Xfa = PdfName.Get("XFA");

    /// <summary>Removes the active content of the document and reports what was removed as a diagnostic.</summary>
    public static void Remove(PdfDocument document)
    {
        var removed = new SortedSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        pending.Push(document.Trailer);
        // the page tree of a new document is written when it is saved: its pages are not reachable from the trailer yet
        foreach (var page in document.Pages) pending.Push(page.Dictionary);
        // every object reachable from the trailer and the pages, without recursion (pdfmark can chain named objects)
        while (pending.Count > 0)
        {
            var item = pending.Pop();
            if (item is PdfReference reference) item = reference.Resolve();
            if (!visited.Add(item)) continue;
            if (item is PdfDictionary dictionary)
            {
                Clean(dictionary, removed);
                foreach (var (_, value) in dictionary) pending.Push(value);
            }
            else if (item is PdfArray array)
                foreach (var value in array) pending.Push(value);
        }
        if (removed.Count == 0) return;
        using (DiagnosticContext.Enter(document))
            DiagnosticContext.Information(PdfDiagnosticCode.ActiveContentRemoved,
                $"Active content the PostScript program created with pdfmark was removed ({string.Join(", ", removed)}); " +
                "set PostScriptOptions.AllowActiveContent to keep it.");
    }

    private static void Clean(PdfDictionary dictionary, SortedSet<string> removed)
    {
        foreach (var key in new[] { A, OpenAction })
            if (Forbidden(dictionary.Get(key)) is { } kind)
            {
                dictionary.Remove(key);
                removed.Add(kind);
            }
        // the actions that follow an action: one or an array of them
        if (Forbidden(dictionary.Get(Next)) is { } next)
        {
            dictionary.Remove(Next);
            removed.Add(next);
        }
        else if (dictionary.Get(Next) is PdfArray chain)
            RemoveFrom(chain, Forbidden, removed);
        // additional actions: run by events (opening a page, entering a field, ..) rather than by a click
        if (dictionary.Get(AA) is PdfDictionary triggers)
        {
            foreach (var trigger in triggers.Keys.ToList())
                if (Forbidden(triggers.Get(trigger)) is { } kind)
                {
                    triggers.Remove(trigger);
                    removed.Add(kind);
                }
            if (!triggers.Keys.Any()) dictionary.Remove(AA);
        }
        // document-level JavaScript (the name tree in /Names of the catalog) and XFA forms, which can carry scripts
        if (dictionary.Get(JavaScript) is PdfDictionary)
        {
            dictionary.Remove(JavaScript);
            removed.Add("JavaScript");
        }
        if (dictionary.ContainsKey(Xfa))
        {
            dictionary.Remove(Xfa);
            removed.Add("XFA");
        }
        if (dictionary.Get(PdfName.Annots) is PdfArray annotations)
            RemoveFrom(annotations, o => o is PdfDictionary annotation && annotation.GetName(PdfName.Subtype)?.Value is { } subtype
                && MediaAnnotations.Contains(subtype) ? subtype + " annotation" : null, removed);
    }

    /// <summary>The kind of an action that is not allowed; null for an allowed action or something else.</summary>
    private static string? Forbidden(PdfObject? value) =>
        value is PdfDictionary action && action.GetName(S)?.Value is { } kind && !AllowedActions.Contains(kind) ? kind : null;

    private static void RemoveFrom(PdfArray array, Func<PdfObject?, string?> forbidden, SortedSet<string> removed)
    {
        for (int i = array.Count - 1; i >= 0; i--)
            if (forbidden(array.Get(i)) is { } kind)
            {
                array.RemoveAt(i);
                removed.Add(kind);
            }
    }
}
