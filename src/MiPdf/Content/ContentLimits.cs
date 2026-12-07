namespace MiPdf.Content;

/// <summary>
/// Limits that every reader of content streams keeps, so that the memory a content stream takes stays in proportion
/// to what ordinary documents need: a few bytes of compressed content could otherwise make it hold millions of saved
/// graphics states, marked-content sequences or operands.
/// </summary>
internal static class ContentLimits
{
    /// <summary>
    /// The graphics states saved (<c>q</c>) and the marked-content sequences begun (<c>BMC</c>, <c>BDC</c>) that are
    /// kept at most within one content stream (see <see cref="BoundedStack{T}"/>). Ordinary pages nest some ten deep;
    /// ISO 32000-1, Annex C, names 28 graphics states as the limit of a conforming reader.
    /// </summary>
    public const int MaxNesting = 256;

    /// <summary>
    /// The objects one operation may have: its operands with the elements of their arrays and dictionaries. The rest
    /// of a content stream with an operation that has more is ignored. Ordinary pages have at most some hundred (a long
    /// <c>TJ</c> array).
    /// </summary>
    public const int MaxOperationObjects = 100_000;
}

/// <summary>
/// The graphics states saved by <c>q</c> (or the marked-content sequences begun) in a content stream: a stack that
/// keeps at most <see cref="ContentLimits.MaxNesting"/> items – the bottom one (the outermost level) and the innermost
/// ones. Pushing onto a full stack drops the item just above the bottom one, so that the levels where the content is
/// drawn stay exact, and so do the outermost level and content that saves states without ever restoring them (a common
/// error of generators). A pop that would return a dropped item finds nothing and sets <see cref="Lost"/>: from then on
/// the state may differ from what a viewer without the limit uses, until the bottom item is popped.
/// </summary>
internal sealed class BoundedStack<T>
{
    // from the bottom: the bottom item, the items dropped (only counted), the innermost items (a ring)
    private T _bottom = default!;
    private bool _hasBottom; // false only for an empty stack
    private long _dropped;
    private T[] _ring = Array.Empty<T>();
    private int _first, _ringCount;

    /// <summary>The items kept.</summary>
    public int Count => _ringCount + (_hasBottom ? 1 : 0);

    /// <summary>True once a pop found its item dropped.</summary>
    public bool Lost { get; private set; }

    /// <summary>The item on top (the bottom item stands for dropped items on top); the stack must not be empty.</summary>
    public T Peek() => _ringCount > 0 ? _ring[(_first + _ringCount - 1) % _ring.Length] : _bottom;

    public void Push(T item)
    {
        if (!_hasBottom)
        {
            _bottom = item;
            _hasBottom = true;
            return;
        }
        const int max = ContentLimits.MaxNesting - 1; // in the ring
        if (_ringCount == max)
        {
            _ring[_first] = default!;
            _first = (_first + 1) % max;
            _ringCount--;
            _dropped++;
        }
        else if (_ringCount == _ring.Length)
        {
            // the ring has not been full yet (so it starts at 0): it grows as a list does
            Array.Resize(ref _ring, Math.Min(max, Math.Max(4, _ring.Length * 2)));
        }
        _ring[(_first + _ringCount) % _ring.Length] = item;
        _ringCount++;
    }

    /// <summary>Pops the item on top; false if there is none (and <see cref="Lost"/> if it was dropped).</summary>
    public bool TryPop(out T item)
    {
        if (_ringCount > 0)
        {
            _ringCount--;
            int i = (_first + _ringCount) % _ring.Length;
            item = _ring[i];
            _ring[i] = default!;
            return true;
        }
        item = default!;
        if (_dropped > 0)
        {
            _dropped--;
            Lost = true;
            return false;
        }
        if (!_hasBottom) return false;
        item = _bottom;
        _bottom = default!;
        _hasBottom = false;
        return true;
    }

    /// <summary>The items kept, from the top.</summary>
    public IEnumerable<T> Items()
    {
        for (int i = _ringCount - 1; i >= 0; i--) yield return _ring[(_first + i) % _ring.Length];
        if (_hasBottom) yield return _bottom;
    }
}
