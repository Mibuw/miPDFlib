// netstandard2.0: the polyfills only the renderer needs. The compiler attributes and most BCL polyfills come from
// MiPdf (internal, visible through InternalsVisibleTo).
#if NETSTANDARD2_0
#pragma warning disable CS1591
using System.Runtime.InteropServices;

namespace System.IO
{
    internal enum MatchCasing { PlatformDefault, CaseSensitive, CaseInsensitive }

    internal sealed class EnumerationOptions
    {
        public bool RecurseSubdirectories { get; set; }
        public MatchCasing MatchCasing { get; set; }
        public bool IgnoreInaccessible { get; set; } = true;
        public int MaxRecursionDepth { get; set; } = int.MaxValue;
    }
}

namespace System.Runtime.InteropServices
{
    internal static class CollectionsMarshal
    {
        /// <summary>COPIES the list (netstandard2.0 cannot reach the backing array): read-only use only.</summary>
        public static Span<T> AsSpan<T>(List<T>? list) => list == null ? default : list.ToArray();
    }
}

namespace MiPdf.Rendering
{
    internal static class RenderingPolyfills
    {
        extension(Directory)
        {
            /// <summary>
            /// Real code, as .NET: directories breadth-first up to MaxRecursionDepth, names matched with * and ?
            /// (MatchType.Simple) in the casing MatchCasing asks for. An error of the directory asked for is thrown at
            /// once, of a subdirectory skipped (with IgnoreInaccessible, else only one that is gone); a denied access
            /// is skipped with IgnoreInaccessible.
            /// </summary>
            public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions options)
            {
                if (path is null) throw new ArgumentNullException(nameof(path));
                if (searchPattern is null) throw new ArgumentNullException(nameof(searchPattern));
                if (options is null) throw new ArgumentNullException(nameof(options));
                bool ignoreCase = options.MatchCasing == MatchCasing.CaseInsensitive || (options.MatchCasing == MatchCasing.PlatformDefault &&
                    (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)));
                return Walk(List(path, 0, options, root: true), searchPattern, ignoreCase, options);
            }
        }

        private static IEnumerable<string> Walk((string[] Files, string[] Subdirectories, int Depth)? root, string searchPattern,
            bool ignoreCase, EnumerationOptions options)
        {
            var pending = new Queue<(string Directory, int Depth)>();
            for (var listing = root; ; )
            {
                if (listing is { } found)
                {
                    foreach (var file in found.Files)
                        if (Matches(Path.GetFileName(file), searchPattern, ignoreCase)) yield return file;
                    foreach (var subdirectory in found.Subdirectories) pending.Enqueue((subdirectory, found.Depth + 1));
                }
                if (pending.Count == 0) yield break;
                var (directory, depth) = pending.Dequeue();
                listing = List(directory, depth, options, root: false);
            }
        }

        private static (string[] Files, string[] Subdirectories, int Depth)? List(string directory, int depth, EnumerationOptions options, bool root)
        {
            try
            {
                return (Directory.GetFiles(directory),
                    options.RecurseSubdirectories && depth < options.MaxRecursionDepth ? Directory.GetDirectories(directory) : Array.Empty<string>(), depth);
            }
            catch (UnauthorizedAccessException) when (options.IgnoreInaccessible)
            {
                return null;
            }
            catch (IOException ex) when (!root && (options.IgnoreInaccessible || ex is DirectoryNotFoundException))
            {
                return null;
            }
        }

        /// <summary>* is any number of characters, ? one character (no 8.3 or DOS rules).</summary>
        internal static bool Matches(string name, string pattern, bool ignoreCase)
        {
            int n = 0, p = 0, star = -1, resume = 0;
            while (n < name.Length)
            {
                if (p < pattern.Length && pattern[p] == '*') { star = p++; resume = n; }
                else if (p < pattern.Length && (pattern[p] == '?' || Same(pattern[p], name[n], ignoreCase))) { p++; n++; }
                else if (star >= 0) { p = star + 1; n = ++resume; }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        private static bool Same(char a, char b, bool ignoreCase) =>
            a == b || (ignoreCase && char.ToUpperInvariant(a) == char.ToUpperInvariant(b));
    }
}
#endif
