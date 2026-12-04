using MiPdf.Objects;

namespace MiPdf;

/// <summary>
/// Deep-copies objects from one document into another. Shared objects (fonts, images) are copied once
/// per importer. References to page objects that are not part of the import are replaced by null so that
/// e.g. link annotations do not drag in the whole source document.
/// </summary>
/// <remarks>
/// An indirect object gets its number in the target when it is first referenced and is copied later, from a queue:
/// references are followed without recursion, so a chain of objects that refer to each other, however long, cannot
/// exhaust the stack. Only direct objects nested in each other are copied recursively; the parser limits their depth.
/// </remarks>
internal sealed class ObjectImporter
{
    private static readonly PdfName StructParents = PdfName.Get("StructParents");
    private static readonly PdfName StructParent = PdfName.Get("StructParent");

    private readonly PdfDocument _target;
    private readonly Dictionary<PdfObject, PdfReference> _copied = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, PdfReference> _pages = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<(PdfObject Source, PdfReference Target)> _pending = new();

    public ObjectImporter(PdfDocument target) => _target = target;

    /// <summary>Registers a source page that is (or will be) imported, so references to it are kept.</summary>
    public void RegisterPage(PdfDictionary sourcePage, PdfReference targetPage) => _pages[sourcePage] = targetPage;

    /// <summary>Copies a page dictionary (without /Parent) including its resources and content.</summary>
    public PdfDictionary ImportPageDictionary(PdfPage source)
    {
        var copy = new PdfDictionary();
        foreach (var (key, value) in source.Dictionary)
        {
            if (key == PdfName.Parent || key == StructParents || key == PdfName.Get("B") || key == PdfName.Get("PieceInfo")) continue;
            copy[key] = Copy(value);
        }
        foreach (var key in PdfPage.InheritableKeys)
        {
            if (copy.ContainsKey(key)) continue;
            var inherited = source.GetInheritable(key);
            if (inherited != null) copy[key] = Copy(inherited);
        }
        if (!copy.ContainsKey(PdfName.MediaBox)) copy[PdfName.MediaBox] = PdfArray.FromRectangle(source.MediaBox);
        CopyPending();
        return copy;
    }

    /// <summary>The target page of a registered source page.</summary>
    public bool TryGetPage(PdfDictionary sourcePage, out PdfReference target) => _pages.TryGetValue(sourcePage, out target!);

    /// <summary>The copy of an indirect source object, if it was imported.</summary>
    public bool TryGetCopy(PdfObject source, out PdfReference target) => _copied.TryGetValue(source, out target!);

    /// <summary>Copies an object and everything it references (objects copied before are not copied again).</summary>
    public PdfObject Import(PdfObject obj)
    {
        var copy = Copy(obj);
        CopyPending();
        return copy;
    }

    /// <summary>Copies a direct object; an indirect object it refers to only gets its number (see <see cref="Reserve"/>).</summary>
    private PdfObject Copy(PdfObject obj)
    {
        switch (obj)
        {
            case PdfReference r:
                return Reserve(r.Resolve());
            case PdfStream s:
                return Reserve(s); // direct streams become indirect
            case PdfDictionary d:
                return CopyDictionary(d);
            case PdfArray a:
                var array = new PdfArray();
                foreach (var item in a) array.Add(Copy(item));
                return array;
            default:
                return obj.Clone();
        }
    }

    /// <summary>The number of the copy of an indirect object; the copy itself is made by <see cref="CopyPending"/>.</summary>
    private PdfObject Reserve(PdfObject target)
    {
        if (target is PdfNull) return PdfNull.Instance;
        if (target is PdfDictionary page && page is not PdfStream && page.IsType(PdfName.Page))
            return _pages.TryGetValue(page, out var mapped) ? mapped : PdfNull.Instance;
        if (_copied.TryGetValue(target, out var existing)) return existing;

        // the number first: the object graph may contain cycles
        var placeholder = _target.AddObject(new PdfDictionary());
        _copied[target] = placeholder;
        _pending.Enqueue((target, placeholder));
        return placeholder;
    }

    /// <summary>Copies the indirect objects that were given a number, and those their copies refer to.</summary>
    private void CopyPending()
    {
        while (_pending.TryDequeue(out var item))
        {
            PdfObject copy = item.Source switch
            {
                PdfStream s => CopyStream(s),
                PdfDictionary d => CopyDictionary(d),
                PdfArray => Copy(item.Source),
                _ => item.Source.Clone(),
            };
            _target.ReplaceObject(item.Target, copy);
        }
    }

    private PdfDictionary CopyDictionary(PdfDictionary d)
    {
        var copy = new PdfDictionary();
        foreach (var (key, value) in d)
        {
            if (key == StructParent) continue; // the structure tree is not copied
            copy[key] = Copy(value);
        }
        return copy;
    }

    private PdfStream CopyStream(PdfStream s)
    {
        var copy = new PdfStream();
        foreach (var (key, value) in s)
        {
            if (key == PdfName.Length || key == StructParents) continue; // marked content in forms is not imported
            copy[key] = Copy(value);
        }
        copy.CopyRawDataFrom(s);
        return copy;
    }
}
