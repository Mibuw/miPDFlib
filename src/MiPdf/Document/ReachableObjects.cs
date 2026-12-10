using MiPdf.Objects;

namespace MiPdf;

/// <summary>The objects a document consists of: those reachable from the trailer and the pages.</summary>
internal static class ReachableObjects
{
    /// <summary>
    /// Every dictionary (streams included) reachable from the trailer and the pages, each once, without recursion
    /// (actions and other chains can be deep). The caller may change a dictionary before the walk goes on: what it
    /// removes from it is not visited.
    /// </summary>
    public static IEnumerable<PdfDictionary> Dictionaries(PdfDocument document)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        pending.Push(document.Trailer);
        // the page tree of a new document is written when it is saved: its pages are not reachable from the trailer yet
        foreach (var page in document.Pages) pending.Push(page.Dictionary);
        while (pending.Count > 0)
        {
            var item = pending.Pop();
            if (item is PdfReference reference) item = reference.Resolve();
            if (!visited.Add(item)) continue;
            if (item is PdfDictionary dictionary)
            {
                yield return dictionary;
                foreach (var (_, value) in dictionary) pending.Push(value);
            }
            else if (item is PdfArray array)
                foreach (var value in array) pending.Push(value);
        }
    }
}
