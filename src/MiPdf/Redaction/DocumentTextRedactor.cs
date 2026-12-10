using System.Text;
using MiPdf.Objects;
using MiPdf.PdfA;

namespace MiPdf.Redaction;

/// <summary>
/// Redacts the text of a document outside its pages (for <c>RedactText</c>): in bookmark titles, the document
/// information, XMP metadata (of the document and of every object that has some), page labels and layer names the
/// matches are replaced; embedded files whose name or description contains a match are removed, and XFA forms whose
/// data contains one.
/// </summary>
internal static class DocumentTextRedactor
{
    private const int MaxOutlineItems = 1_000_000;

    private static readonly PdfName A = PdfName.Get("A"), Af = PdfName.Get("AF"), Ef = PdfName.Get("EF"), Uf = PdfName.Get("UF"),
        Desc = PdfName.Get("Desc"), Xfa = PdfName.Get("XFA"), Names = PdfName.Get("Names"), EmbeddedFiles = PdfName.Get("EmbeddedFiles"),
        PageLabels = PdfName.Get("PageLabels"), Nums = PdfName.Get("Nums"), Prefix = PdfName.Get("P"),
        OCProperties = PdfName.Get("OCProperties"), OCGs = PdfName.Get("OCGs");

    /// <summary>Redacts the text outside the pages; <paramref name="replace"/> replaces the matches in a text.</summary>
    public static void Redact(PdfDocument document, Func<string, bool> matches, Func<string, string> replace, RedactionResult result)
    {
        RedactOutlines(document, matches, replace, result);
        RedactInfo(document, replace, result);
        RedactPageLabels(document, replace, result);
        RedactLayerNames(document, replace, result);
        var removedFiles = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        RemoveEmbeddedFiles(document, matches, removedFiles);

        // the rest in one walk over the document: XMP metadata wherever it is, associated files, XFA forms
        var metadata = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        var files = new SortedSet<string>(StringComparer.Ordinal);
        bool javaScript = false;
        foreach (var dictionary in ReachableObjects.Dictionaries(document))
        {
            if (dictionary.Get(PdfName.Metadata) is PdfStream xmp && metadata.Add(xmp))
                RedactXmp(document, dictionary, xmp, matches, replace, result);
            if (dictionary.Get(Af) is PdfArray associated)
            {
                for (int i = associated.Count - 1; i >= 0; i--)
                    if (associated.Get(i) is PdfDictionary spec && (removedFiles.Contains(spec) || FileMatches(spec, null, matches)))
                    {
                        associated.RemoveAt(i);
                        removedFiles.Add(spec);
                    }
                if (associated.Count == 0) dictionary.Remove(Af);
            }
            if (dictionary.ContainsKey(Xfa) && XfaMatches(dictionary.Get(Xfa), matches))
            {
                // the data of an XFA form holds the values of its fields; the AcroForm fields stay
                dictionary.Remove(Xfa);
                result.DocumentTextsRedacted++;
            }
            if (dictionary.ContainsKey(Ef) && !removedFiles.Contains(dictionary)) files.Add(FileName(dictionary));
            if (dictionary.GetName(PdfName.S)?.Value == "JavaScript") javaScript = true;
        }
        result.AttachmentsRemoved += removedFiles.Count;

        if (files.Count > 0)
            result.AddWarning("The content of embedded files is not searched: " + string.Join(", ", files)
                + ". Remove them (RemoveAttachment, RemoveHiddenInformation) if they can contain the text.");
        if (javaScript)
            result.AddWarning("JavaScript is not searched. Remove it with RemoveActiveContent or RemoveHiddenInformation if it can contain the text.");
    }

    /// <summary>Bookmark titles; a bookmark whose web or mail link contains a match loses the link.</summary>
    private static void RedactOutlines(PdfDocument document, Func<string, bool> matches, Func<string, string> replace, RedactionResult result)
    {
        if (document.Catalog.GetDictionary(PdfName.Outlines) is not { } root) return;
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { root };
        var pending = new Stack<PdfDictionary>();
        if (root.Get(PdfName.First) is PdfDictionary first) pending.Push(first);
        while (pending.Count > 0 && visited.Count < MaxOutlineItems)
        {
            var item = pending.Pop();
            if (!visited.Add(item)) continue;
            if (item.GetText(PdfName.Title) is { } title && replace(title) is var redacted && redacted != title)
            {
                item.SetText(PdfName.Title, redacted);
                result.DocumentTextsRedacted++;
            }
            if (item.Get(A) is PdfDictionary action && UriMatches(action, matches))
            {
                item.Remove(A);
                result.DocumentTextsRedacted++;
            }
            if (item.Get(PdfName.Next) is PdfDictionary next) pending.Push(next);
            if (item.Get(PdfName.First) is PdfDictionary child) pending.Push(child);
        }
    }

    /// <summary>
    /// The entries of the document information; a date that would change is removed instead (a changed date is no
    /// longer one), and so is an entry that would be empty. The identification of PDF/X stays.
    /// </summary>
    private static void RedactInfo(PdfDocument document, Func<string, string> replace, RedactionResult result)
    {
        if (document.Info.Dictionary is not { } info) return;
        foreach (var key in info.Keys.ToList())
        {
            if (key.Value.StartsWith("GTS_", StringComparison.Ordinal) || info.Get(key)?.Resolve() is not PdfString
                || info.GetText(key) is not { } text || replace(text) is var redacted && redacted == text)
                continue;
            if (string.IsNullOrWhiteSpace(redacted) || PdfDate.Parse(text) != null) info.Remove(key);
            else info.SetText(key, redacted);
            result.DocumentTextsRedacted++;
        }
    }

    /// <summary>The prefixes of page labels.</summary>
    private static void RedactPageLabels(PdfDocument document, Func<string, string> replace, RedactionResult result)
    {
        if (document.Catalog.GetDictionary(PageLabels) is not { } root) return;
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Walk(PdfDictionary node, int depth)
        {
            if (depth > 32 || !visited.Add(node)) return;
            if (node.GetArray(Nums) is { } nums)
                for (int i = 1; i < nums.Count; i += 2)
                    if (nums.Get(i) is PdfDictionary label && label.GetText(Prefix) is { } prefix && replace(prefix) is var redacted && redacted != prefix)
                    {
                        if (redacted.Length == 0) label.Remove(Prefix);
                        else label.SetText(Prefix, redacted);
                        result.DocumentTextsRedacted++;
                    }
            if (node.GetArray(PdfName.Kids) is { } kids)
                foreach (var kid in kids)
                    if (kid.Resolve() is PdfDictionary k) Walk(k, depth + 1);
        }
        Walk(root, 0);
    }

    /// <summary>The names of layers (optional content groups), shown in the layers panel of viewers.</summary>
    private static void RedactLayerNames(PdfDocument document, Func<string, string> replace, RedactionResult result)
    {
        if (document.Catalog.GetDictionary(OCProperties)?.GetArray(OCGs) is not { } groups) return;
        foreach (var item in groups)
            if (item.Resolve() is PdfDictionary group && group.GetText(PdfName.Name) is { } name && replace(name) is var redacted && redacted != name)
            {
                group.SetText(PdfName.Name, redacted);
                result.DocumentTextsRedacted++;
            }
    }

    /// <summary>The embedded files (EmbeddedFiles name tree) whose name, file name or description contains a match.</summary>
    private static void RemoveEmbeddedFiles(PdfDocument document, Func<string, bool> matches, HashSet<PdfDictionary> removed)
    {
        if (document.Catalog.GetDictionary(Names) is not { } names || names.GetDictionary(EmbeddedFiles) is not { } tree) return;
        var entries = NameTree.Read(tree);
        int before = entries.Count;
        entries.RemoveAll(e =>
        {
            if (e.Value.Resolve() is not PdfDictionary spec || !FileMatches(spec, PdfString.DecodeText(e.Key), matches)) return false;
            removed.Add(spec);
            return true;
        });
        if (entries.Count == before) return;
        if (entries.Count == 0) names.Remove(EmbeddedFiles);
        else names[EmbeddedFiles] = NameTree.Write(entries);
    }

    /// <summary>
    /// True if the address of a URI action contains a match, as it is or percent-decoded: a URI is 7-bit ASCII, so an
    /// "ä" or a space in it is written as %C3%A4 or %20.
    /// </summary>
    internal static bool UriMatches(PdfDictionary action, Func<string, bool> matches) =>
        action.GetName(PdfName.S)?.Value == "URI" && action.GetText(PdfName.URI) is { } uri
        && (matches(uri) || Uri.UnescapeDataString(uri) is var decoded && decoded != uri && matches(decoded));

    /// <summary>True if the name, the file names or the description of a file specification contain a match.</summary>
    internal static bool FileMatches(PdfDictionary spec, string? name, Func<string, bool> matches) =>
        name != null && matches(name) || new[] { Uf, PdfName.F, Desc }.Any(key => spec.GetText(key) is { } text && matches(text));

    private static string FileName(PdfDictionary spec) => spec.GetText(Uf) ?? spec.GetText(PdfName.F) ?? "(no name)";

    /// <summary>
    /// The XMP metadata of an object. Metadata that cannot be read and contains a match, or cannot be decoded at all,
    /// is removed.
    /// </summary>
    private static void RedactXmp(PdfDocument document, PdfDictionary owner, PdfStream stream, Func<string, bool> matches,
        Func<string, string> replace, RedactionResult result)
    {
        byte[] data;
        try
        {
            data = stream.GetBytes();
        }
        catch (PdfException)
        {
            owner.Remove(PdfName.Metadata);
            result.DocumentTextsRedacted++;
            result.AddWarning("XMP metadata that could not be decoded was removed.");
            return;
        }
        var updated = XmpMetadata.ReplaceText(data, replace, out int changed, out bool parsed);
        if (!parsed)
        {
            if (!matches(Encoding.UTF8.GetString(data))) return;
            owner.Remove(PdfName.Metadata);
            result.DocumentTextsRedacted++;
            result.AddWarning("XMP metadata that could not be read contained the text and was removed.");
            return;
        }
        if (updated == null) return;
        // the document information is read from the metadata of the document when it has none of its own: a new stream
        if (ReferenceEquals(owner, document.Catalog)) document.SetXmpMetadata(updated);
        else stream.SetBytes(updated, compress: false);
        result.DocumentTextsRedacted += changed;
    }

    /// <summary>True if the packets of an XFA form (one stream or pairs of name and stream) contain a match.</summary>
    private static bool XfaMatches(PdfObject? xfa, Func<string, bool> matches)
    {
        var streams = xfa switch
        {
            PdfStream single => new List<PdfStream> { single },
            PdfArray packets => packets.Select(p => p.Resolve()).OfType<PdfStream>().ToList(),
            _ => new List<PdfStream>(),
        };
        foreach (var stream in streams)
        {
            try
            {
                if (matches(Encoding.UTF8.GetString(stream.GetBytes()))) return true;
            }
            catch (PdfException)
            {
                return true; // cannot be searched: removed, as it may contain the text
            }
        }
        return false;
    }
}
