// netstandard2.0: the polyfills only the renderer needs. The compiler attributes and most BCL polyfills come from
// MiPdf (internal, visible through InternalsVisibleTo).
#if NETSTANDARD2_0
#pragma warning disable CS1591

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
            /// <summary>Real code: depth-limited recursion that skips inaccessible directories (MatchCasing is ignored).</summary>
            public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions options)
            {
                var pending = new Stack<(string Directory, int Depth)>();
                pending.Push((path, 0));
                while (pending.Count > 0)
                {
                    var (directory, depth) = pending.Pop();
                    string[] files, subdirectories;
                    try
                    {
                        files = Directory.GetFiles(directory, searchPattern);
                        subdirectories = options.RecurseSubdirectories && depth < options.MaxRecursionDepth ? Directory.GetDirectories(directory) : Array.Empty<string>();
                    }
                    catch (Exception ex) when (options.IgnoreInaccessible && ex is UnauthorizedAccessException or IOException)
                    {
                        continue;
                    }
                    foreach (var file in files) yield return file;
                    foreach (var subdirectory in subdirectories) pending.Push((subdirectory, depth + 1));
                }
            }
        }
    }
}
#endif
