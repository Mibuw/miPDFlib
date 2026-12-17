// miPDFlib fuzzer: mutates the seed documents in seeds/ (bytes, stream contents and dictionary entries changed) and
// runs about 40 operations on every mutant, from opening to text extraction, rendering, signature validation, saving
// and redacting. A finding is a crash of the process, an operation that hangs, or an exception other than
// PdfException. A mutant is determined by its number, the seed files and the library source, so a finding can be
// reproduced from the commit and the range of numbers.
//
//   run [--first N] [--count N] [--workers N] [--findings DIR] [--summary-only]
//   repro <file>          all operations on one file, with the exceptions in full
//   mutant <id> <file>    writes the mutant with this number
//   seeds <dir> [--repository DIR]  writes the seed documents (seeds/ holds the committed set); run from the repository root
using MiPdf.Fuzz;

if (args.Length == 0) return Usage();
var options = Arguments.Parse(args.Skip(1));
switch (args[0])
{
    case "run":
        return Runner.Run(
            first: options.Long("first", 0),
            count: options.Long("count", 2000),
            workers: (int)options.Long("workers", Environment.ProcessorCount),
            findings: options.Text("findings") ?? Path.Combine(Path.GetTempPath(), "mipdf-fuzz-findings"),
            summaryOnly: options.Flag("summary-only"));
    case "work":
    {
        long first = options.Long("first", 0);
        return Worker.Run(first, options.Long("count", 0), (int)options.Long("stride", 1), (int)options.Long("offset", 0),
            options.Long("resume", first));
    }
    case "repro" when options.Positional.Count == 1:
        Worker.Repro(options.Positional[0]);
        return 0;
    case "mutant" when options.Positional.Count == 2:
    {
        var data = Mutator.ForId(Seeds.List(), long.Parse(options.Positional[0]), out string seed, out string how);
        File.WriteAllBytes(options.Positional[1], data);
        Console.WriteLine($"{Path.GetFileName(seed)} {how}");
        return 0;
    }
    case "seeds" when options.Positional.Count == 1:
        Seeds.Write(options.Positional[0], options.Text("repository") ?? ".");
        return 0;
    default:
        return Usage();
}

static int Usage()
{
    Console.Error.WriteLine("""
        usage: run [--first N] [--count N] [--workers N] [--findings DIR] [--summary-only]
               repro <file>
               mutant <id> <file>
               seeds <dir> [--repository DIR]
        """);
    return 2;
}

namespace MiPdf.Fuzz
{
    internal sealed class Arguments
    {
        private readonly Dictionary<string, string?> _named = new();

        public List<string> Positional { get; } = new();

        public static Arguments Parse(IEnumerable<string> args)
        {
            var result = new Arguments();
            using var e = args.GetEnumerator();
            while (e.MoveNext())
            {
                if (!e.Current.StartsWith("--", StringComparison.Ordinal)) { result.Positional.Add(e.Current); continue; }
                string name = e.Current.Substring(2);
                result._named[name] = name == "summary-only" ? null : e.MoveNext() ? e.Current : throw new ArgumentException($"--{name} needs a value.");
            }
            return result;
        }

        public long Long(string name, long fallback) => _named.TryGetValue(name, out var v) && v != null ? long.Parse(v) : fallback;

        public string? Text(string name) => _named.TryGetValue(name, out var v) ? v : null;

        public bool Flag(string name) => _named.ContainsKey(name);
    }
}
