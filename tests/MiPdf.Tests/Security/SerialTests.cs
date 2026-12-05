namespace MiPdf.Tests.Security;

/// <summary>
/// Tests that measure time against a bound or need much memory run one after the other, after all other tests: in
/// parallel with the others, a test that measures time is slowed down by them on a small build machine, and a test that
/// needs much memory slows them down.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialTests
{
    public const string Name = "Serial";
}
