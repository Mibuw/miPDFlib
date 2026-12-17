// .NET Framework 4.8 (the netstandard2.0 build of the libraries, run on Mono by fuzz.yml): the few newer members of
// .NET that the fuzzer itself uses.
#if NETFRAMEWORK
namespace MiPdf.Fuzz;

internal static class NetFramework
{
    public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
    {
        key = pair.Key;
        value = pair.Value;
    }

    public static void Write(this Stream stream, ReadOnlySpan<byte> data) => stream.Write(data.ToArray(), 0, data.Length);
}
#endif
