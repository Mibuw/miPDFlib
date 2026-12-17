#if NETSTANDARD2_0
using IReadOnlySetOfInt = System.Collections.Generic.ISet<int>; // IReadOnlySet<T> is .NET 5+
#else
using IReadOnlySetOfInt = System.Collections.Generic.IReadOnlySet<int>;
#endif
using MiPdf.Objects;

namespace MiPdf.Redaction;

/// <summary>
/// Redacts the logical structure (tags): structure elements carry texts of their content – the alternate text
/// (<c>/Alt</c>), the replacement text (<c>/ActualText</c>) and the expansion of an abbreviation (<c>/E</c>) – and refer
/// to annotations and images by object references, which would keep removed objects in the file.
/// </summary>
internal static class StructureRedactor
{
    private const int MaxVisits = 1_000_000;

    private static readonly PdfName[] ContentTexts = { PdfName.Get("Alt"), PdfName.ActualText, PdfName.Get("E") };
    private static readonly PdfName[] AllTexts = { PdfName.Get("Alt"), PdfName.ActualText, PdfName.Get("E"), PdfName.Get("T") };

    /// <summary>
    /// Removes the texts of the structure elements whose content was redacted – the marked content
    /// <paramref name="content"/> (structure key and MCID) and the objects with the <c>/StructParent</c> keys
    /// <paramref name="objects"/> – and of the elements around them; removes object references to
    /// <paramref name="removed"/>; and, if <paramref name="matches"/> is given, every text of an element that matches.
    /// </summary>
    public static void Redact(PdfDocument document, IReadOnlyCollection<(int Key, int Mcid)> content, IReadOnlyCollection<int> objects,
        IReadOnlySetOfInt removed, Func<string, bool>? matches, RedactionResult result)
    {
        if (content.Count == 0 && objects.Count == 0 && removed.Count == 0 && matches == null) return;
        if (document.Catalog.GetDictionary(PdfName.Get("StructTreeRoot")) is not { } root) return;

        // the elements of the redacted content, from the parent tree
        var targets = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if ((content.Count > 0 || objects.Count > 0) && root.GetDictionary(PdfName.Get("ParentTree")) is { } tree)
        {
            var entries = new Dictionary<int, PdfObject>();
            ReadNumberTree(tree, entries, 0);
            foreach (var (key, mcid) in content)
                if (entries.TryGetValue(key, out var value) && value.Resolve() is PdfArray array && mcid < array.Count
                    && array[mcid].Resolve() is PdfDictionary element)
                    targets.Add(element);
            foreach (var key in objects)
                if (entries.TryGetValue(key, out var value) && value.Resolve() is PdfDictionary element)
                    targets.Add(element);
        }
        // and the elements around them: a replacement text of a paragraph or a section covers its content too
        foreach (var element in targets.ToList())
        {
            var parent = element.GetDictionary(PdfName.P);
            for (int depth = 0; parent != null && depth < 64 && !ReferenceEquals(parent, root) && targets.Add(parent); depth++)
                parent = parent.GetDictionary(PdfName.P);
        }
        foreach (var element in targets)
            foreach (var key in ContentTexts)
                if (element.Remove(key)) result.StructureTextsRemoved++;

        if (removed.Count == 0 && matches == null) return;
        var pending = new Stack<PdfDictionary>();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { root };
        // elements whose last child was a reference to a removed object
        var emptied = new List<PdfDictionary>();
        pending.Push(root);
        for (int visits = 0; pending.Count > 0 && visits < MaxVisits; visits++)
        {
            var node = pending.Pop();
            if (matches != null && !ReferenceEquals(node, root))
                foreach (var key in AllTexts)
                    if (node.GetText(key) is { } text && matches(text) && node.Remove(key)) result.StructureTextsRemoved++;
            switch (node.Get(PdfName.K))
            {
                case PdfArray kids:
                    bool any = false;
                    for (int i = kids.Count - 1; i >= 0; i--)
                    {
                        if (RefersToRemoved(kids[i], removed))
                        {
                            kids.RemoveAt(i);
                            any = true;
                        }
                        else if (kids[i].Resolve() is PdfDictionary kid && IsElement(kid) && visited.Add(kid)) pending.Push(kid);
                    }
                    if (any && kids.Count == 0) emptied.Add(node);
                    break;
                case PdfDictionary kid:
                    if (RefersToRemoved(kid, removed))
                    {
                        node.Remove(PdfName.K);
                        emptied.Add(node);
                    }
                    else if (IsElement(kid) && visited.Add(kid)) pending.Push(kid);
                    break;
            }
        }
        // an element without content (a Form element without its widget is not allowed by PDF/UA) goes too, and so
        // does a parent that is left empty by that
        foreach (var element in emptied) RemoveEmpty(element, root);
    }

    /// <summary>Removes an element that has no children from its parent, and the parents left empty by that.</summary>
    private static void RemoveEmpty(PdfDictionary element, PdfDictionary root)
    {
        for (int depth = 0; depth < 64 && !ReferenceEquals(element, root); depth++)
        {
            if (element.Get(PdfName.K) is PdfArray { Count: > 0 } || element.Get(PdfName.K) is PdfDictionary or PdfNumber) return;
            if (element.GetDictionary(PdfName.P) is not { } parent) return;
            switch (parent.Get(PdfName.K))
            {
                case PdfArray kids:
                    for (int i = kids.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(kids[i].Resolve(), element)) kids.RemoveAt(i);
                    break;
                case PdfDictionary only when ReferenceEquals(only, element):
                    parent.Remove(PdfName.K);
                    break;
                default:
                    return;
            }
            element = parent;
        }
    }

    /// <summary>An object reference (<c>/Type /OBJR</c>) to a removed annotation or image.</summary>
    private static bool RefersToRemoved(PdfObject item, IReadOnlySetOfInt removed) =>
        removed.Count > 0 && item.Resolve() is PdfDictionary d && d.GetName(PdfName.Type)?.Value == "OBJR"
        && d[PdfName.Get("Obj")] is PdfReference r && removed.Contains(r.ObjectNumber);

    /// <summary>A structure element, not a marked-content or object reference.</summary>
    private static bool IsElement(PdfDictionary d) => d.GetName(PdfName.Type)?.Value is not ("OBJR" or "MCR");

    private static void ReadNumberTree(PdfDictionary node, Dictionary<int, PdfObject> result, int depth)
    {
        if (depth > 32) return;
        if (node.GetArray(PdfName.Get("Nums")) is { } nums)
            for (int i = 0; i + 1 < nums.Count; i += 2)
                if (nums[i].Resolve() is PdfNumber key) result[key.IntValue] = nums[i + 1];
        if (node.GetArray(PdfName.Kids) is { } kids)
            foreach (var kid in kids)
                if (kid.Resolve() is PdfDictionary d) ReadNumberTree(d, result, depth + 1);
    }
}
