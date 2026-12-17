// netstandard2.0: the polyfills only the PostScript interpreter needs. The compiler attributes and most BCL
// polyfills come from MiPdf (internal, visible through InternalsVisibleTo).
#if NETSTANDARD2_0
#pragma warning disable CS1591

using System.Runtime.CompilerServices;

namespace System
{
    /// <summary>MathF is netstandard2.1+. Single precision through double: results can differ in the last bit.</summary>
    internal static class MathF
    {
        public static float Ceiling(float x) => (float)Math.Ceiling(x);
        public static float Floor(float x) => (float)Math.Floor(x);
        public static float Truncate(float x) => (float)Math.Truncate(x);
        public static float Round(float x) => (float)Math.Round(x);
        public static float Sqrt(float x) => (float)Math.Sqrt(x);
        public static float Abs(float x) => Math.Abs(x);
    }
}

namespace MiPdf.PostScript
{
    internal static class PostScriptPolyfills
    {
        extension(Enum)
        {
            public static TEnum Parse<TEnum>(string value) where TEnum : struct, Enum => (TEnum)Enum.Parse(typeof(TEnum), value);
        }

        /// <summary>Not atomic, unlike .NET Core 2.0+.</summary>
        public static void AddOrUpdate<TKey, TValue>(this ConditionalWeakTable<TKey, TValue> table, TKey key, TValue value) where TKey : class where TValue : class
        {
            lock (table)
            {
                table.Remove(key);
                table.Add(key, value);
            }
        }
    }
}
#endif
