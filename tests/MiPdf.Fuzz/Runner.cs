using System.Diagnostics;

namespace MiPdf.Fuzz;

/// <summary>
/// Runs the mutants in worker processes and watches them: a worker that ends without finishing crashed (a stack
/// overflow, for example), one that prints nothing for <see cref="HangSeconds"/> hangs. Either way the worker is
/// started again after the mutant it was working on.
/// </summary>
internal static class Runner
{
    private const int HangSeconds = 90;

    /// <summary>Kinds of findings that fail the run; SLOW and MEMORY are reported only.</summary>
    private static readonly string[] Failing = { "CRASH", "HANG", "EXCEPTION" };

    private sealed class Process
    {
        public System.Diagnostics.Process? Handle;
        public Thread[] Readers = Array.Empty<Thread>();
        public int Offset;
        public long Next;
        public DateTime Last = DateTime.UtcNow;
        public string LastLine = "";
        public long LastId = -1;
        public bool Done;
    }

    public static int Run(long first, long count, int workers, string findings, bool summaryOnly)
    {
        if (count <= 0 || workers <= 0) throw new ArgumentException("count and workers must be positive.");
        workers = (int)Math.Min(workers, count);
        Directory.CreateDirectory(findings);
        var seeds = Seeds.List();
        var found = new Dictionary<string, (int Count, long Id, string Detail)>();
        var gate = new object();
        long total = 0, opened = 0;
        var clock = Stopwatch.StartNew();
        var processes = Enumerable.Range(0, workers).Select(i => new Process { Offset = i, Next = first }).ToList();

        // the first mutant of every kind of finding is saved
        void Note(string key, long id, string detail)
        {
            bool first;
            lock (gate)
            {
                first = !found.TryGetValue(key, out var f);
                found[key] = first ? (1, id, detail) : (f.Count + 1, f.Id, f.Detail);
            }
            if (first) Save(seeds, id, findings, key.Split(' ')[0].ToLowerInvariant());
        }

        void Start(Process w)
        {
            var info = WorkerProcess("work", "--first", first.ToString(), "--count", count.ToString(), "--stride", workers.ToString(),
                "--offset", w.Offset.ToString(), "--resume", w.Next.ToString());
            info.RedirectStandardOutput = info.RedirectStandardError = true;
            info.UseShellExecute = false;
            // 2 GB: running out of memory is an exception, not a dead machine
            info.Environment["DOTNET_GCHeapHardLimit"] = "0x80000000";
            info.Environment["DOTNET_gcServer"] = "0";
            info.Environment["MONO_GC_PARAMS"] = "max-heap-size=2g";
            var p = System.Diagnostics.Process.Start(info)!;
            w.Handle = p;
            w.Last = DateTime.UtcNow;
            w.Done = false;
            w.Readers = new[] { Reader(p.StandardOutput, Output), Reader(p.StandardError, Error) };

            void Output(string line)
            {
                w.Last = DateTime.UtcNow;
                if (line.StartsWith("@ ", StringComparison.Ordinal))
                {
                    w.LastLine = line;
                    if (long.TryParse(line.Split(' ')[1], out long id)) w.LastId = id;
                }
                else if (line.StartsWith("! ", StringComparison.Ordinal))
                {
                    // ! id KIND key | detail
                    var parts = line.Split(new[] { ' ' }, 4);
                    string rest = parts.Length > 3 ? parts[3] : "";
                    int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
                    Note(parts[2] + " " + (bar >= 0 ? rest.Substring(0, bar) : rest), long.Parse(parts[1]), bar >= 0 ? rest.Substring(bar + 3) : "");
                }
                else if (line.StartsWith("# stats ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ');
                    lock (gate) { total += long.Parse(parts[2]); opened += long.Parse(parts[3]); }
                }
                else if (line == "# done") w.Done = true;
            }

            void Error(string line)
            {
                if (line.IndexOf("overflow", StringComparison.OrdinalIgnoreCase) >= 0) w.LastLine += " [stack overflow]";
            }
        }

        // the worker has ended: its last lines are read before the runner looks at them
        void Ended(Process w)
        {
            w.Handle!.WaitForExit();
            foreach (var reader in w.Readers) reader.Join(TimeSpan.FromSeconds(30));
        }

        void Restart(Process w, string kind)
        {
            if (w.LastId < w.Next)
            {
                // nothing was started: the worker itself does not run
                Note($"{kind} worker", w.Next, w.LastLine);
                w.Handle = null;
                return;
            }
            Note($"{kind} {Operation(w.LastLine)}", w.LastId, w.LastLine);
            w.Next = w.LastId + 1;
            if (w.Next >= first + count) w.Handle = null; else Start(w);
        }

        foreach (var w in processes) Start(w);
        while (processes.Any(w => w.Handle != null))
        {
            Thread.Sleep(500);
            foreach (var w in processes.Where(w => w.Handle != null))
            {
                var p = w.Handle!;
                if (p.HasExited)
                {
                    Ended(w);
                    if (w.Done) { w.Handle = null; continue; }
                    Restart(w, "CRASH");
                }
                else if ((DateTime.UtcNow - w.Last).TotalSeconds > HangSeconds)
                {
                    try { p.Kill(); } catch (InvalidOperationException) { } // ended meanwhile
                    Ended(w);
                    Restart(w, "HANG");
                }
            }
        }

        int Count(string kind) => found.Where(f => f.Key.StartsWith(kind + " ", StringComparison.Ordinal)).Sum(f => f.Value.Count);
        int failing = Failing.Sum(Count);
        Console.WriteLine($"Mutants {first} to {first + count - 1}: {total} run, {100.0 * opened / Math.Max(1, total):F0} % could be opened, " +
                          $"{clock.Elapsed.TotalMinutes:F1} min.");
        Console.WriteLine($"Findings: {Count("CRASH")} crashes, {Count("HANG")} hangs, {Count("EXCEPTION")} unexpected exceptions; " +
                          $"reported only: {Count("SLOW")} slow operations, {Count("MEMORY")} with much memory.");
        if (summaryOnly)
        {
            // the log of a public CI run names no mutant and no place in the code: the documents that crash the library
            // would be ready-made attacks until the fix is released
            if (failing > 0)
                Console.WriteLine($"Reproduce with the same commit: {ThisProgram} run --first {first} --count {count}");
        }
        else
        {
            foreach (var (key, f) in found.OrderByDescending(f => f.Value.Count))
                Console.WriteLine($"{f.Count,6}  {key}   [mutant {f.Id}] {f.Detail}");
            if (found.Count > 0) Console.WriteLine($"Mutants with findings: {findings}");
        }
        return failing > 0 ? 1 : 0;
    }

    /// <summary>
    /// Reads the lines of a stream of a worker on a thread of its own until the worker ends. Not with
    /// BeginOutputReadLine: Mono reads those streams on thread-pool threads that wait for data, and with more streams
    /// than threads the output of some workers was never read; they stopped when the pipe was full and were reported
    /// as hangs.
    /// </summary>
    private static Thread Reader(StreamReader stream, Action<string> line)
    {
        var thread = new Thread(() =>
        {
            try
            {
                for (string? l; (l = stream.ReadLine()) != null;) line(l);
            }
            catch (IOException)
            {
            }
        }) { IsBackground = true };
        thread.Start();
        return thread;
    }

    /// <summary>
    /// This program again with the arguments: the executable (.NET Framework), or the runtime with this assembly
    /// (dotnet, Mono).
    /// </summary>
    private static ProcessStartInfo WorkerProcess(params string[] arguments)
    {
        string assembly = typeof(Runner).Assembly.Location;
#if NETFRAMEWORK
        string host = System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName;
        bool viaHost = Type.GetType("Mono.Runtime") != null;
#else
        string host = Environment.ProcessPath!;
        bool viaHost = Path.GetFileNameWithoutExtension(host) == "dotnet";
#endif
        var all = viaHost ? new[] { assembly }.Concat(arguments) : arguments;
        // the arguments are numbers and words, the path of the assembly may have spaces
        return new ProcessStartInfo(viaHost ? host : assembly, string.Join(" ", all.Select(a => a.IndexOf(' ') >= 0 ? $"\"{a}\"" : a)));
    }

#if NETFRAMEWORK
    private const string ThisProgram = "dotnet build tests/MiPdf.Fuzz -c Release -f net48, then " +
        "[mono] tests/MiPdf.Fuzz/bin/Release/net48/MiPdf.Fuzz.exe";
#else
    private const string ThisProgram = "dotnet run --project tests/MiPdf.Fuzz -c Release -f net8.0 --";
#endif

    private static string Operation(string line)
    {
        var parts = line.Split(' ');
        return parts.Length > 2 ? parts[2] : "?";
    }

    private static void Save(IReadOnlyList<string> seeds, long id, string findings, string kind)
    {
        try { File.WriteAllBytes(Path.Combine(findings, $"{id}-{kind}.{Mutator.Extension(seeds, id)}"), Mutator.ForId(seeds, id, out _, out _)); }
        catch (IOException) { }
    }
}
