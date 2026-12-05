using MiPdf.Objects;

namespace MiPdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Removes the active content of the document: what makes a viewer run code, open other files or send data.
    /// Removed are all actions except going to a place in the document (GoTo), a web or mail link (URI with http,
    /// https, mailto or ftp), the named actions NextPage, PrevPage, FirstPage and LastPage, and article threads –
    /// wherever they are: in links, bookmarks and form fields, the open action, the additional actions of the document,
    /// pages, annotations and fields, and chains of actions. Removed are thus JavaScript, actions that start programs or
    /// open other files (Launch, GoToR, GoToE, links to file: and other addresses), that submit, import or reset form
    /// data, play media or change layers; also document-level JavaScript, XFA forms, and Screen, Movie, Sound,
    /// RichMedia and 3D annotations. Links, bookmarks and fields stay, without the action.
    /// </summary>
    /// <remarks>
    /// Use it on a document from an untrusted source before it is passed on: imported and merged pages keep their
    /// actions. Save the document completely afterwards (not <see cref="IO.PdfSaveOptions.Incremental"/>): an incremental
    /// update keeps the removed content in the earlier revision of the file.
    /// </remarks>
    /// <param name="removeEmbeddedFiles">
    /// Also remove the embedded files: the EmbeddedFiles name tree, associated files (/AF), portfolios and file
    /// attachment annotations. Default false – an electronic invoice (ZUGFeRD, Factur-X) and the attachments of PDF/A-3
    /// are embedded files.
    /// </param>
    /// <returns>
    /// The kinds of content removed, e.g. "JavaScript", "Launch", "URI (file:)", "XFA", "Screen annotation", "embedded
    /// files"; empty if the document had none.
    /// </returns>
    public IReadOnlyList<string> RemoveActiveContent(bool removeEmbeddedFiles = false) => ActiveContent.Remove(this, removeEmbeddedFiles);
}

/// <summary>Finds and removes the active content of a document (<see cref="PdfDocument.RemoveActiveContent"/>).</summary>
internal static class ActiveContent
{
    private static readonly HashSet<string> MediaAnnotations = ["Screen", "Movie", "Sound", "RichMedia", "3D"];
    private static readonly HashSet<string> NamedActions = ["NextPage", "PrevPage", "FirstPage", "LastPage"];
    private static readonly HashSet<string> UriSchemes = new(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto", "ftp" };

    private static readonly PdfName A = PdfName.Get("A"), AA = PdfName.Get("AA"), OpenAction = PdfName.Get("OpenAction"),
        Next = PdfName.Get("Next"), JavaScript = PdfName.Get("JavaScript"), Xfa = PdfName.Get("XFA"), N = PdfName.Get("N"),
        EmbeddedFiles = PdfName.Get("EmbeddedFiles"), Af = PdfName.Get("AF"), Collection = PdfName.Get("Collection");

    public static IReadOnlyList<string> Remove(PdfDocument document, bool removeEmbeddedFiles)
    {
        var removed = new SortedSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        pending.Push(document.Trailer);
        // the page tree of a new document is written when it is saved: its pages are not reachable from the trailer yet
        foreach (var page in document.Pages) pending.Push(page.Dictionary);
        // every object reachable from the trailer and the pages, without recursion (actions can be chained deeply)
        while (pending.Count > 0)
        {
            var item = pending.Pop();
            if (item is PdfReference reference) item = reference.Resolve();
            if (!visited.Add(item)) continue;
            if (item is PdfDictionary dictionary)
            {
                Clean(dictionary, removed, removeEmbeddedFiles);
                foreach (var (_, value) in dictionary) pending.Push(value);
            }
            else if (item is PdfArray array)
                foreach (var value in array) pending.Push(value);
        }
        return removed.ToList();
    }

    private static void Clean(PdfDictionary dictionary, SortedSet<string> removed, bool removeEmbeddedFiles)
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
                && (MediaAnnotations.Contains(subtype) || removeEmbeddedFiles && subtype == "FileAttachment") ? subtype + " annotation" : null, removed);
        if (removeEmbeddedFiles)
            foreach (var key in new[] { EmbeddedFiles, Af, Collection })
                if (dictionary.ContainsKey(key))
                {
                    dictionary.Remove(key);
                    removed.Add("embedded files");
                }
    }

    /// <summary>The kind of an action that is not allowed; null for an allowed action or something else.</summary>
    private static string? Forbidden(PdfObject? value)
    {
        if (value is not PdfDictionary action || action.GetName(PdfName.S)?.Value is not { } kind) return null;
        switch (kind)
        {
            case "GoTo" or "Thread":
                return null;
            case "Named":
                return action.GetName(N)?.Value is { } name && NamedActions.Contains(name) ? null : "Named (" + (action.GetName(N)?.Value ?? "") + ")";
            case "URI":
                // a web or mail address; file: and other schemes open files or programs, a relative one a file nearby
                string uri = action.GetText(PdfName.URI)?.Trim() ?? "";
                int colon = uri.IndexOf(':');
                string scheme = colon > 0 ? uri[..colon] : "";
                return UriSchemes.Contains(scheme) ? null : scheme.Length > 0 && scheme.All(char.IsAsciiLetterOrDigit) ? $"URI ({scheme.ToLowerInvariant()}:)" : "URI (relative)";
            default:
                return kind;
        }
    }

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
