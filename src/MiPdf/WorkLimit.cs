using System.Diagnostics;

namespace MiPdf;

/// <summary>
/// The time limit and the cancellation of an operation that can take long (rendering a page). The operation enters
/// the limit for its thread, and the loops that do the work – in the renderer and in the image decoders – report
/// their progress with <see cref="Check"/>. Work is counted in rough units of a microsecond, so that the clock is
/// read only now and then and a check costs next to nothing.
/// </summary>
internal sealed class WorkLimit : IDisposable
{
    /// <summary>The work after which the clock and the cancellation are looked at.</summary>
    private const int WorkPerLook = 256;

    [ThreadStatic]
    private static WorkLimit? t_current;

    private readonly WorkLimit? _outer;
    private readonly long _end; // a Stopwatch time stamp; long.MaxValue without a time limit
    private readonly CancellationToken _cancellation;
    private int _work;

    private WorkLimit(WorkLimit? outer, TimeSpan? timeLimit, CancellationToken cancellation)
    {
        _outer = outer;
        _cancellation = cancellation;
        _end = long.MaxValue;
        if (timeLimit is { } time)
        {
            double ticks = time.TotalSeconds * Stopwatch.Frequency;
            long now = Stopwatch.GetTimestamp();
            if (ticks < long.MaxValue - now) _end = now + (long)ticks;
        }
        // a limit entered within another one does not outlast it
        if (outer != null && outer._end <= _end)
        {
            _end = outer._end;
            EndsWithOuter = true;
        }
    }

    /// <summary>
    /// True if the time limit is that of an outer limit (this one was entered with a later or no time limit): the time
    /// running out is then for the operation that entered the outer limit to report.
    /// </summary>
    public bool EndsWithOuter { get; }

    /// <summary>
    /// Starts the limit for the work of the current thread until the returned object is disposed; null (nothing to
    /// dispose) if there is neither a time limit nor a token that can be cancelled.
    /// </summary>
    public static WorkLimit? Enter(TimeSpan? timeLimit, CancellationToken cancellation)
    {
        if (timeLimit == null && !cancellation.CanBeCanceled) return null;
        return t_current = new WorkLimit(t_current, timeLimit, cancellation);
    }

    public void Dispose()
    {
        if (ReferenceEquals(t_current, this)) t_current = _outer;
    }

    /// <summary>
    /// Reports work done or about to be done (one unit is roughly a microsecond). Throws a
    /// <see cref="TimeLimitException"/> when the time is up and an <see cref="OperationCanceledException"/> when the
    /// operation was cancelled; without a limit on this thread it does nothing.
    /// </summary>
    public static void Check(int work = 1)
    {
        var limit = t_current;
        if (limit != null && (limit._work += work) >= WorkPerLook) limit.Look();
    }

    /// <summary>Looks at the clock and the cancellation at once: before a step that takes long in one piece.</summary>
    public static void CheckNow() => t_current?.Look();

    private void Look()
    {
        _work = 0;
        for (var limit = this; limit != null; limit = limit._outer) limit._cancellation.ThrowIfCancellationRequested();
        if (Stopwatch.GetTimestamp() > _end) throw new TimeLimitException();
    }

    /// <summary>
    /// The time limit was reached. It is an <see cref="OperationCanceledException"/> so that it passes the places
    /// that turn the exceptions of damaged data into warnings; the operation that entered the limit catches it and
    /// reports it in its own words.
    /// </summary>
    internal sealed class TimeLimitException : OperationCanceledException
    {
        public TimeLimitException() : base("The time limit was reached.") { }
    }
}
