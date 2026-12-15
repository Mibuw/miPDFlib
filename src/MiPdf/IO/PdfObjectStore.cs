using MiPdf.Objects;

namespace MiPdf.IO;

internal enum XrefEntryType
{
    Free,
    InUse,
    Compressed,
}

internal sealed class XrefEntry
{
    public XrefEntryType Type;
    public long Offset;          // InUse: file offset
    public int Generation;
    public int StreamNumber;     // Compressed: object stream number
    public int StreamIndex;      // Compressed: index within object stream
    public int Section;          // index of the xref section (0 = newest)
}

/// <summary>Decrypts strings and streams of objects read from an encrypted file.</summary>
internal interface IObjectDecryptor
{
    byte[] DecryptString(byte[] data, int objectNumber, int generation);

    byte[] DecryptStream(byte[] data, int objectNumber, int generation, PdfStream stream);
}

/// <summary>
/// Holds all indirect objects of a document: lazily loaded objects from the original file and
/// objects added or replaced in memory. Implements reference resolution.
/// </summary>
internal sealed partial class PdfObjectStore : IPdfObjectResolver, IDisposable
{
    private const int InitialWindow = 4096; // most objects are smaller; larger ones grow the window
    private const int MaxWindow = int.MaxValue - 1024;

    private readonly PdfFileData _file;

    /// <summary>The data the store was opened with, which <see cref="Dispose"/> closes (<see cref="_file"/> may be a part of it).</summary>
    private readonly PdfFileData _opened = PdfFileData.Empty;
    private readonly Dictionary<int, XrefEntry> _xref = new();
    private readonly Dictionary<int, PdfObject> _objects = new();
    private readonly Dictionary<int, int> _generations = new();
    private readonly Dictionary<(int, int), PdfReference> _references = new();
    private readonly Dictionary<PdfObject, PdfReference> _objectToReference = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _added = new();
    private readonly HashSet<int> _deleted = new();
    private readonly HashSet<int> _loading = new();
    // objects with more elements than PdfLimits.MaxObjectElements, with the limit they exceeded: not parsed again
    private readonly Dictionary<int, long> _tooLarge = new();
    private int _nextNumber = 1;
    private bool _repaired;

    /// <summary>Creates an empty store for a new document.</summary>
    public PdfObjectStore()
    {
        _file = PdfFileData.Empty;
        Trailer = new PdfDictionary();
    }

    /// <summary>Opens an existing file (in memory or read on demand).</summary>
    public PdfObjectStore(PdfFileData file)
    {
        _file = _opened = file;
        Trailer = new PdfDictionary();
        HeaderOffset = FindHeader(out var version);
        Version = version;
        if (HeaderOffset > 0 && XrefIsRelativeToHeader())
        {
            // data before %PDF- is not part of the PDF (e.g. print job control data, PDF 2.0 7.5.2) and all
            // offsets count from the header: continue with the PDF data only
            _file = file.Slice(HeaderOffset, file.Length - HeaderOffset);
            HeaderOffset = 0;
        }
        try
        {
            ReadXref();
            // encrypted files: objects can only be validated once the decryptor is known
            if (Trailer.ContainsKey(PdfName.Encrypt))
            {
                if (Trailer[PdfName.Root] is not PdfReference) throw new PdfParseException("Missing document catalog");
            }
            else if (Trailer.Get(PdfName.Root) is not PdfDictionary) throw new PdfParseException("Missing document catalog");
        }
        catch (Exception ex) when (ex is PdfParseException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidCastException)
        {
            Repair();
        }
    }

    /// <summary>The data of the original file (without data before the header if offsets count from the header).</summary>
    public PdfFileData File => _file;

    public bool IsFromFile => _file.Length > 0;

    /// <summary>Closes the file of documents that are read on demand (also when only the data after a preamble is read).</summary>
    public void Dispose() => _opened.Dispose();

    public int HeaderOffset { get; }

    /// <summary>Header version, e.g. "1.7".</summary>
    public string Version { get; } = "1.7";

    /// <summary>Offset of the last xref section in the original file (for incremental updates).</summary>
    public long LastXrefOffset { get; private set; } = -1;

    /// <summary>True if the newest xref section of the original file is an xref stream.</summary>
    public bool UsesXrefStreams { get; private set; }

    public bool WasRepaired => _repaired;

    public PdfDictionary Trailer { get; private set; }

    /// <summary>Setting the decryptor discards all cached objects so they are re-read decrypted.</summary>
    public IObjectDecryptor? Decryptor
    {
        get => _decryptor;
        set
        {
            _decryptor = value;
            _objects.Clear();
            _objectToReference.Clear();
            ClearObjectStreams();
            // a repaired encrypted file: its object streams can be read now
            if (_repaired && value != null) CompleteRepair();
        }
    }

    private IObjectDecryptor? _decryptor;

    /// <summary>Object number of the encryption dictionary (its strings are not encrypted).</summary>
    public int EncryptObjectNumber { get; set; } = -1;

    /// <summary>Highest object number in use + 1.</summary>
    public int Size => _nextNumber;

    public PdfReference GetReference(int number, int generation)
    {
        if (!_references.TryGetValue((number, generation), out var r))
        {
            r = new PdfReference(number, generation, this);
            _references[(number, generation)] = r;
        }
        return r;
    }

    public PdfObject? ResolveReference(PdfReference reference)
    {
        if (!ReferenceEquals(reference.Resolver, this)) return reference.Resolver?.ResolveReference(reference);
        return GetObject(reference.ObjectNumber);
    }

    /// <summary>Returns the object with the given number, loading it from the file if needed.</summary>
    public PdfObject? GetObject(int number)
    {
        if (_objects.TryGetValue(number, out var obj)) return obj;
        if (_deleted.Contains(number) || !_xref.TryGetValue(number, out var entry) || entry.Type == XrefEntryType.Free)
            return null;
        if (IsTooLarge(number)) return null;
        if (!_loading.Add(number)) return null; // circular /Length or object stream reference
        try
        {
            obj = LoadObject(number, entry, counted: true);
            // an object too large is where the cross-reference table says: no reason to look for it
            if (obj == null && !_repaired && !_tooLarge.ContainsKey(number))
            {
                // the repair may need this very object (the catalog it looks for): it is not being loaded meanwhile
                _loading.Remove(number);
                try
                {
                    Repair();
                }
                finally
                {
                    _loading.Add(number);
                }
                if (_objects.TryGetValue(number, out var loaded)) return loaded;
                if (_xref.TryGetValue(number, out var repaired))
                {
                    entry = repaired;
                    obj = LoadObject(number, entry, counted: true);
                }
            }
        }
        finally
        {
            _loading.Remove(number);
        }
        if (obj != null)
        {
            _objects[number] = obj;
            _generations[number] = entry.Type == XrefEntryType.InUse ? entry.Generation : 0;
            _objectToReference[obj] = GetReference(number, _generations[number]);
        }
        return obj;
    }

    /// <summary>Returns the indirect reference of an object owned by this store, if any.</summary>
    public PdfReference? GetReferenceOf(PdfObject obj) =>
        obj is PdfReference r ? r : _objectToReference.TryGetValue(obj, out var reference) ? reference : null;

    /// <summary>Adds a new indirect object and returns its reference. Returns the existing reference if already indirect.</summary>
    public PdfReference Add(PdfObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (obj is PdfReference r) return r;
        if (_objectToReference.TryGetValue(obj, out var existing)) return existing;
        int number = _nextNumber++;
        _objects[number] = obj;
        _generations[number] = 0;
        _added.Add(number);
        var reference = GetReference(number, 0);
        _objectToReference[obj] = reference;
        return reference;
    }

    /// <summary>Reserves an object number without storing an object (e.g. for an xref stream).</summary>
    public int AllocateNumber() => _nextNumber++;

    /// <summary>Replaces the object with the given number.</summary>
    public void Replace(int number, PdfObject obj)
    {
        if (_objects.TryGetValue(number, out var old)) _objectToReference.Remove(old);
        _objects[number] = obj;
        _deleted.Remove(number);
        if (!_generations.ContainsKey(number))
            _generations[number] = _xref.TryGetValue(number, out var e) && e.Type == XrefEntryType.InUse ? e.Generation : 0;
        if (!_xref.ContainsKey(number)) _added.Add(number);
        _objectToReference[obj] = GetReference(number, _generations[number]);
        if (number >= _nextNumber) _nextNumber = number + 1;
    }

    public void Delete(int number)
    {
        if (_objects.Remove(number, out var old)) _objectToReference.Remove(old);
        _deleted.Add(number);
        _added.Remove(number);
    }

    public int GetGeneration(int number) =>
        _generations.TryGetValue(number, out var g) ? g :
        _xref.TryGetValue(number, out var e) && e.Type == XrefEntryType.InUse ? e.Generation : 0;

    /// <summary>All object numbers that exist (in the file or in memory) and are not deleted.</summary>
    public IEnumerable<int> GetObjectNumbers()
    {
        var numbers = new SortedSet<int>(_objects.Keys);
        foreach (var (n, e) in _xref)
            if (e.Type != XrefEntryType.Free) numbers.Add(n);
        numbers.ExceptWith(_deleted);
        return numbers;
    }

    public IReadOnlyCollection<int> LoadedObjectNumbers => _objects.Keys;

    public bool IsAdded(int number) => _added.Contains(number);

    public IReadOnlyCollection<int> DeletedObjectNumbers => _deleted;

    public bool ExistsInFile(int number) => _xref.TryGetValue(number, out var e) && e.Type != XrefEntryType.Free;

    /// <summary>The cross-reference entries of the objects in the original file; after a repair as the scan found them.</summary>
    public IEnumerable<(int Number, XrefEntry Entry)> FileEntries() =>
        _xref.Where(kv => kv.Value.Type != XrefEntryType.Free).Select(kv => (kv.Key, kv.Value));

    /// <summary>
    /// True if <paramref name="number"/> has the same cross-reference entry in both stores, i.e. the object was not
    /// redefined or deleted in between (used to find the changes made after a signature: <paramref name="other"/>
    /// is the signed revision of the same file).
    /// </summary>
    public bool HasSameEntry(int number, PdfObjectStore other)
    {
        if (!_xref.TryGetValue(number, out var a) || !other._xref.TryGetValue(number, out var b) || a.Type != b.Type) return false;
        switch (a.Type)
        {
            case XrefEntryType.InUse:
                return a.Offset == b.Offset && a.Generation == b.Generation;
            case XrefEntryType.Compressed:
                return a.StreamNumber == b.StreamNumber && a.StreamIndex == b.StreamIndex
                    && _xref.TryGetValue(a.StreamNumber, out var sa) && other._xref.TryGetValue(a.StreamNumber, out var sb)
                    && sa.Type == XrefEntryType.InUse && sb.Type == XrefEntryType.InUse && sa.Offset == sb.Offset;
            default:
                return false;
        }
    }

    /// <summary>
    /// Loads a fresh copy of an object from the original file (used for change detection). It is not counted for
    /// <see cref="PdfLimits.MaxDocumentElements"/>: it is a copy of an object read before, and it is not kept.
    /// </summary>
    public PdfObject? LoadOriginal(int number)
    {
        if (!_xref.TryGetValue(number, out var entry) || entry.Type == XrefEntryType.Free || IsTooLarge(number)) return null;
        return LoadObject(number, entry, counted: false);
    }

    /// <summary>True if the object was found to have more elements than <see cref="PdfLimits.MaxObjectElements"/> allows now.</summary>
    private bool IsTooLarge(int number) =>
        _tooLarge.TryGetValue(number, out long limit) && PdfLimits.Current.MaxObjectElements <= limit;

    /// <summary>The objects made by the parser for the objects read (<see cref="PdfLimits.MaxDocumentElements"/>).</summary>
    private long _elementsRead;

    /// <summary>The elements the objects read from the document may have together.</summary>
    private long MaxDocumentElements()
    {
        var limits = PdfLimits.Current;
        if (limits.MaxDocumentElements is { } max) return max;
        long perObject = Math.Max(0, limits.MaxObjectElements);
        return perObject > long.MaxValue - _file.Length ? long.MaxValue : perObject + _file.Length;
    }

    private string TooManyDocumentElements() =>
        $"The objects read from the document have more than {MaxDocumentElements().ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} elements together (PdfLimits.MaxDocumentElements).";

    /// <summary>
    /// A parser for an indirect object: at most <see cref="PdfLimits.MaxObjectElements"/> elements, and if the object is
    /// <paramref name="counted"/> for <see cref="PdfLimits.MaxDocumentElements"/>, at most what the document may still
    /// read.
    /// </summary>
    private PdfObjectParser ObjectParser(PdfLexer lexer, bool counted = false)
    {
        long perObject = Math.Max(0, PdfLimits.Current.MaxObjectElements);
        // the parser counts the object itself too
        long max = perObject < long.MaxValue ? perObject + 1 : perObject;
        if (counted)
        {
            long left = MaxDocumentElements() - _elementsRead;
            if (left <= 0) throw new PdfException(TooManyDocumentElements());
            max = Math.Min(max, left);
        }
        return new PdfObjectParser(lexer, GetReference) { MaxObjects = max };
    }

    /// <summary>
    /// Parses the next object: an object with too many elements raises <see cref="ObjectTooLargeException"/>, one with
    /// more than the document may still read a <see cref="PdfException"/>.
    /// </summary>
    private PdfObject? ParseObject(PdfObjectParser parser)
    {
        try
        {
            return parser.ParseObject();
        }
        catch (PdfParseException) when (parser.LimitReached)
        {
            long perObject = Math.Max(0, PdfLimits.Current.MaxObjectElements);
            if (parser.MaxObjects > perObject) throw new ObjectTooLargeException(perObject);
            // what the document may still read was the lower limit: nothing more is read within these limits
            _elementsRead += parser.MaxObjects;
            throw new PdfException(TooManyDocumentElements());
        }
    }

    /// <summary>An object with more elements than <see cref="PdfLimits.MaxObjectElements"/>.</summary>
    private sealed class ObjectTooLargeException(long limit)
        : PdfParseException($"More than {limit.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} elements (PdfLimits.MaxObjectElements)")
    {
        public long Limit { get; } = limit;
    }

    /// <summary>Receives problems tolerated while reading (set by the document).</summary>
    internal DiagnosticSink? Diagnostics { get; set; }

    /// <summary>Loads an object; <paramref name="counted"/>: its elements count for <see cref="PdfLimits.MaxDocumentElements"/>.</summary>
    private PdfObject? LoadObject(int number, XrefEntry entry, bool counted)
    {
        try
        {
            var obj = entry.Type switch
            {
                XrefEntryType.InUse => ReadIndirectObjectAt(entry.Offset, number, decrypt: true, counted)?.Object,
                XrefEntryType.Compressed => ReadFromObjectStream(number, entry, counted),
                _ => null,
            };
            if (obj == null && entry.Type is XrefEntryType.InUse or XrefEntryType.Compressed)
                Diagnostics?.Report(PdfDiagnosticSeverity.Warning, PdfDiagnosticCode.ObjectUnreadable,
                    $"Object {number} is not where the cross-reference table says; it is treated as null.", objectNumber: number);
            return obj;
        }
        catch (ObjectTooLargeException ex)
        {
            _tooLarge[number] = ex.Limit;
            if (counted) _elementsRead += ex.Limit + 1;
            Diagnostics?.Report(PdfDiagnosticSeverity.Warning, PdfDiagnosticCode.ObjectUnreadable,
                $"Object {number} has more than {ex.Limit.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} elements (PdfLimits.MaxObjectElements); it is treated as null.",
                objectNumber: number);
            return null;
        }
        catch (Exception ex) when (ex is PdfParseException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            Diagnostics?.Report(PdfDiagnosticSeverity.Warning, PdfDiagnosticCode.ObjectUnreadable,
                $"Object {number} cannot be read ({ex.Message}); it is treated as null.", objectNumber: number);
            return null;
        }
    }

    private sealed record IndirectObject(int Number, int Generation, PdfObject Object, long EndPosition);

    private sealed record ParsedHeader(int Number, int Generation, PdfObject Object, long AfterObject, long StreamStart, long Objects);

    /// <summary>
    /// Parses at a file offset. Data in memory is parsed in place; data read from a file is parsed in a window that is
    /// enlarged (and the parse repeated) as long as the parse reaches the end of the window before the end of the file.
    /// <paramref name="parse"/> must not change the store: it may run more than once.
    /// </summary>
    private T ParseAt<T>(long offset, Func<PdfLexer, FileWindow, T> parse, int initialWindow = InitialWindow)
    {
        int size = _file.WindowLimit ?? initialWindow;
        while (true)
        {
            var window = _file.GetWindow(offset, size);
            var lexer = new PdfLexer(window.Buffer, window.Start, window.End - window.Start);
            bool canGrow = !window.ReachesEnd && size < MaxWindow;
            try
            {
                var result = parse(lexer, window);
                if (!canGrow || !lexer.HitEnd) return result;
            }
            catch (Exception ex) when (canGrow && lexer.HitEnd && ex is PdfParseException or IndexOutOfRangeException or ArgumentOutOfRangeException)
            {
                // the object continues after the window
            }
            size = (int)Math.Min((long)size * 4, MaxWindow);
        }
    }

    /// <summary>
    /// Reads <c>n g obj ... endobj</c> at the given offset; <paramref name="counted"/>: the elements of the object count
    /// for <see cref="PdfLimits.MaxDocumentElements"/>.
    /// </summary>
    private IndirectObject? ReadIndirectObjectAt(long offset, int expectedNumber, bool decrypt, bool counted = false)
    {
        if (offset < 0 || offset >= _file.Length) return null;
        var parsed = ParseAt(offset, (lexer, window) =>
        {
            if (!lexer.Next() || lexer.Kind != TokenKind.Integer) return null;
            int number = (int)lexer.IntValue;
            if (!lexer.Next() || lexer.Kind != TokenKind.Integer) return null;
            int generation = (int)lexer.IntValue;
            if (!lexer.Next() || !lexer.IsKeyword("obj")) return null;
            if (expectedNumber >= 0 && number != expectedNumber) return null;

            var parser = ObjectParser(lexer, counted);
            var obj = ParseObject(parser) ?? PdfNull.Instance;
            long afterObject = window.Base + lexer.Position;
            long streamStart = lexer.Next() && lexer.IsKeyword("stream") && obj is PdfDictionary ? window.Base + lexer.Position : -1;
            return new ParsedHeader(number, generation, obj, afterObject, streamStart, parser.Count);
        });
        if (parsed == null) return null;
        if (counted) _elementsRead += parsed.Objects;

        var obj = parsed.Object;
        long end = parsed.AfterObject;
        if (parsed.StreamStart >= 0)
        {
            var stream = ReadStreamData((PdfDictionary)obj, parsed.Number, parsed.StreamStart, out end);
            if (decrypt && Decryptor != null && parsed.Number != EncryptObjectNumber && !stream.IsType(PdfName.XRef))
                stream.SetRawBytes(Decryptor.DecryptStream(stream.RawBytes, parsed.Number, parsed.Generation, stream));
            obj = stream;
        }
        if (decrypt && Decryptor != null && parsed.Number != EncryptObjectNumber)
            DecryptStrings(obj, parsed.Number, parsed.Generation);
        return new IndirectObject(parsed.Number, parsed.Generation, obj, end);
    }

    private PdfStream ReadStreamData(PdfDictionary dict, int number, long position, out long end)
    {
        // the "stream" keyword is followed by CRLF or LF (tolerate a lone CR)
        if (_file.ReadByte(position) == '\r') position++;
        if (_file.ReadByte(position) == '\n') position++;
        long length = -1;
        var lengthObj = dict[PdfName.Length];
        if (lengthObj is PdfNumber n) length = n.LongValue;
        else if (lengthObj is PdfReference r && r.Resolve() is PdfNumber rn) length = rn.LongValue;

        if (length < 0 || position + length > _file.Length || !IsAtEndStream(position + length))
        {
            long idx = _file.IndexOf("endstream"u8, position);
            if (idx < 0) idx = _file.Length;
            long e = idx;
            if (e > position && _file.ReadByte(e - 1) == '\n') e--;
            if (e > position && _file.ReadByte(e - 1) == '\r') e--;
            Diagnostics?.Report(PdfDiagnosticSeverity.Warning, PdfDiagnosticCode.StreamDamaged, length < 0
                ? $"Stream object {number} has no /Length; its data is taken up to endstream ({e - position} bytes)."
                : $"The /Length {length} of stream object {number} does not end at endstream; its data is taken up to endstream ({e - position} bytes).",
                objectNumber: number);
            length = e - position;
        }
        if (length > int.MaxValue) throw new PdfParseException("Stream data larger than 2 GB", position);
        long dataEnd = position + length;
        end = ParseAt(dataEnd, (lexer, window) => lexer.Next() && lexer.IsKeyword("endstream") ? window.Base + lexer.Position : dataEnd, 256);
        // data in memory is shared, data in a file is read when it is needed
        return _file.TryGetMemory(position, (int)length) is { } memory
            ? new PdfStream(dict, memory)
            : new PdfStream(dict, new FileRegion(_file, position, (int)length));
    }

    private bool IsAtEndStream(long position)
    {
        var window = _file.GetWindow(position, 512);
        var rest = window.Buffer.AsSpan(window.Start, window.End - window.Start);
        int p = 0;
        while (p < rest.Length && PdfLexer.IsWhitespace(rest[p])) p++;
        rest = rest[p..];
        return rest.StartsWith("endstream"u8) || rest.StartsWith("endobj"u8);
    }

    private void DecryptStrings(PdfObject obj, int number, int generation)
    {
        switch (obj)
        {
            case PdfString s:
                s.Bytes = Decryptor!.DecryptString(s.Bytes, number, generation);
                break;
            case PdfArray a:
                foreach (var item in a) DecryptStrings(item, number, generation);
                break;
            case PdfDictionary d:
                // signature /Contents are not encrypted (ISO 32000-2, 7.6.2)
                bool isSignature = d.GetName(PdfName.Type) is { } t && (t == PdfName.Sig || t.Value == "DocTimeStamp") && d.ContainsKey(PdfName.ByteRange);
                foreach (var (k, v) in d)
                {
                    if (isSignature && k == PdfName.Contents) continue;
                    DecryptStrings(v, number, generation);
                }
                break;
        }
    }

    private sealed class ObjectStreamIndex
    {
        public required byte[] Data;
        public required int First;
        public required int[] Numbers;
        public required int[] Offsets;
        public long Size => Data.Length + 8L * Numbers.Length;
        public LinkedListNode<int>? Use;
    }

    /// <summary>
    /// The bytes of decoded object streams kept at most. The least recently used are dropped beyond it and decoded again
    /// when one of their objects is read; ordinary documents have some kilobytes to a few megabytes of them.
    /// </summary>
    private const long ObjectStreamCacheSize = 64L << 20;

    /// <summary>
    /// The object streams of a document are decoded to at most this many times <see cref="PdfLimits.MaxDecodedStreamSize"/>
    /// bytes in total, and at least to this many times <see cref="ObjectStreamCacheSize"/>, so that objects read in turn
    /// from object streams larger than the cache do not decode them again and again for hours.
    /// </summary>
    private const int ObjectStreamDecodeFactor = 16;

    private readonly Dictionary<int, ObjectStreamIndex> _objectStreams = new();
    private readonly LinkedList<int> _objectStreamUse = new(); // the least recently used first
    private readonly Dictionary<int, (PdfLimits Limits, string Message)> _objectStreamErrors = new();
    private long _objectStreamBytes;   // kept in _objectStreams
    private long _objectStreamsDecoded; // decoded in total

    private void ClearObjectStreams()
    {
        _objectStreams.Clear();
        _objectStreamUse.Clear();
        _objectStreamErrors.Clear();
        _objectStreamBytes = 0;
    }

    private PdfObject? ReadFromObjectStream(int number, XrefEntry entry, bool counted)
    {
        var index = GetObjectStreamIndex(entry.StreamNumber);
        if (index == null) return null;
        int i = entry.StreamIndex;
        if (i < 0 || i >= index.Numbers.Length || index.Numbers[i] != number)
            i = Array.IndexOf(index.Numbers, number);
        if (i < 0) return null;
        int start = index.First + index.Offsets[i];
        if (start < 0 || start >= index.Data.Length) return null;
        var parser = ObjectParser(new PdfLexer(index.Data, start), counted);
        var obj = ParseObject(parser);
        if (counted) _elementsRead += parser.Count;
        return obj;
    }

    private ObjectStreamIndex? GetObjectStreamIndex(int streamNumber)
    {
        if (_objectStreams.TryGetValue(streamNumber, out var cached))
        {
            _objectStreamUse.Remove(cached.Use!);
            _objectStreamUse.AddLast(cached.Use!);
            return cached;
        }
        var limits = PdfLimits.Current;
        // a stream that could not be decoded within the same limits fails again: not decoded again
        if (_objectStreamErrors.TryGetValue(streamNumber, out var error) && error.Limits == limits) throw new PdfException(error.Message);
        if (GetObject(streamNumber) is not PdfStream stream) return null;
        long maxDecoded = ObjectStreamDecodeFactor * Math.Clamp(limits.MaxDecodedStreamSize, ObjectStreamCacheSize, long.MaxValue / ObjectStreamDecodeFactor);
        if (_objectStreamsDecoded > maxDecoded)
            throw new PdfException($"The object streams of the document were decoded to more than {maxDecoded.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} bytes; no more of its objects are read from them (PdfLimits.MaxDecodedStreamSize).");
        byte[] data;
        try
        {
            data = stream.GetBytes();
        }
        catch (PdfException ex)
        {
            _objectStreamErrors[streamNumber] = (limits, ex.Message);
            throw;
        }
        _objectStreamsDecoded += data.Length;
        int n = stream.GetInt(PdfName.N);
        int first = stream.GetInt(PdfName.First);
        var lexer = new PdfLexer(data, 0, Math.Min(first, data.Length));
        // N comes from the document: the lists grow with the pairs found
        int capacity = Math.Clamp(n, 0, 4096);
        var numbers = new List<int>(capacity);
        var offsets = new List<int>(capacity);
        for (int i = 0; i < n; i++)
        {
            if (!lexer.Next() || lexer.Kind != TokenKind.Integer) break;
            int num = (int)lexer.IntValue;
            if (!lexer.Next() || lexer.Kind != TokenKind.Integer) break;
            numbers.Add(num);
            offsets.Add((int)lexer.IntValue);
        }
        var result = new ObjectStreamIndex { Data = data, First = first, Numbers = numbers.ToArray(), Offsets = offsets.ToArray() };
        // the least recently used streams make room (the new one is kept even if it alone is larger than the cache)
        while (_objectStreamBytes + result.Size > ObjectStreamCacheSize && _objectStreamUse.First is { } oldest)
        {
            _objectStreamUse.RemoveFirst();
            if (_objectStreams.Remove(oldest.Value, out var dropped)) _objectStreamBytes -= dropped.Size;
        }
        // a stream decoded within the decoding of another one (its /Length in an object stream) may be there already
        if (_objectStreams.Remove(streamNumber, out var nested))
        {
            _objectStreamUse.Remove(nested.Use!);
            _objectStreamBytes -= nested.Size;
        }
        result.Use = _objectStreamUse.AddLast(streamNumber);
        _objectStreams[streamNumber] = result;
        _objectStreamBytes += result.Size;
        return result;
    }

    private int FindHeader(out string version)
    {
        version = "1.7";
        var window = _file.GetWindow(0, 1100);
        var head = window.Buffer.AsSpan(window.Start, Math.Min(window.End - window.Start, 1100));
        int idx = head[..Math.Min(head.Length, 1024)].IndexOf("%PDF-"u8);
        if (idx < 0) return 0;
        int p = idx + 5;
        int start = p;
        while (p < head.Length && (char.IsAsciiDigit((char)head[p]) || head[p] == '.')) p++;
        if (p > start) version = System.Text.Encoding.ASCII.GetString(head[start..p]);
        return idx;
    }
}
