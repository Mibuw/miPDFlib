// netstandard2.0: the polyfills only the PostScript interpreter needs. The compiler attributes and most BCL
// polyfills come from MiPdf (internal, visible through InternalsVisibleTo).
#if NETSTANDARD2_0
#pragma warning disable CS1591

using System.Runtime.CompilerServices;

namespace System
{
    /// <summary>
    /// MathF is netstandard2.1+. Through double, exactly (a float is a double, and a whole float a float again). A
    /// negative number that rounds up to zero gives -0 as in .NET: Math.Ceiling of .NET Framework gives 0 for -0.5.
    /// </summary>
    internal static class MathF
    {
        public static float Ceiling(float x)
        {
            float r = (float)Math.Ceiling(x);
            return r == 0 && x < 0 ? -Math.Abs(r) : r;
        }

        public static float Floor(float x) => (float)Math.Floor(x);
        public static float Truncate(float x) => x < 0 ? Ceiling(x) : Floor(x);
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
