namespace MiPdf.Rendering;

/// <summary>
/// The memory the pixels of one page may take while it is rendered (<see cref="PdfRenderOptions.MemoryLimit"/>): the
/// page itself and the intermediate images – transparency groups, soft masks, clipping masks, pattern cells and layers,
/// shadings and decoded images. Each is reserved before it is allocated and released when it is no longer used, so
/// that what is reserved is an upper bound of what is held at any time.
/// </summary>
internal sealed class MemoryBudget(long limit)
{
    private long _used;

    /// <summary>The most that was reserved at any time (bytes).</summary>
    public long Peak { get; private set; }

    /// <summary>What is reserved now (bytes).</summary>
    public long Used => _used;

    /// <summary>Reserves <paramref name="bytes"/>; false, and nothing reserved, if that would exceed the limit.</summary>
    public bool TryReserve(long bytes)
    {
        if (bytes <= 0) return true;
        if (bytes > limit - _used) return false;
        _used += bytes;
        if (_used > Peak) Peak = _used;
        return true;
    }

    /// <summary>Releases memory reserved before.</summary>
    public void Release(long bytes)
    {
        if (bytes > 0) _used = Math.Max(0, _used - bytes);
    }
}
