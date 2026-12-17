using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace MiPdf.Tests;

internal static class TestHelpers
{
    private static readonly double TimeScale =
        double.TryParse(Environment.GetEnvironmentVariable("MIPDF_TEST_TIME_SCALE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var scale) && scale >= 1 ? scale : 1;

    /// <summary>
    /// The time limit of a test: <paramref name="seconds"/> times the variable MIPDF_TEST_TIME_SCALE (1 if not set), which
    /// the coverage run of CI sets, as instrumented code runs several times slower.
    /// </summary>
    public static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds * TimeScale);

    /// <summary>
    /// The names of enum values, to compare sequences of them: Mono enumerates an array of an enum through the
    /// non-generic interface as integers, and xunit then finds its elements unequal to the values of the enum.
    /// </summary>
    public static string[] Names<T>(IEnumerable<T> values) where T : struct, Enum => values.Select(v => v.ToString()).ToArray();

    /// <summary>
    /// The layer of a signature appearance that holds its content: the appearance stream (/AP /N) paints the form
    /// /FRM, which paints the forms /n0 (empty) and /n2.
    /// </summary>
    public static MiPdf.Objects.PdfStream SignatureContentLayer(MiPdf.Objects.PdfDictionary widget)
    {
        var xobject = MiPdf.Objects.PdfName.XObject;
        var resources = MiPdf.Objects.PdfName.Resources;
        var normal = widget.GetDictionary(MiPdf.Objects.PdfName.AP)!.GetStream(MiPdf.Objects.PdfName.N)!;
        var layers = normal.GetDictionary(resources)!.GetDictionary(xobject)!.GetStream(MiPdf.Objects.PdfName.Get("FRM"))!;
        return layers.GetDictionary(resources)!.GetDictionary(xobject)!.GetStream(MiPdf.Objects.PdfName.Get("n2"))!;
    }

    /// <summary>A TrueType font available on the current platform (Windows or typical Linux CI images).</summary>
    public static string? FindSystemFont()
    {
        // MIPDF_TEST_FONT overrides the system font (e.g. to run the tests with the font of the Linux CI image)
        if (Environment.GetEnvironmentVariable("MIPDF_TEST_FONT") is { Length: > 0 } overridden && File.Exists(overridden)) return overridden;
        string[] candidates =
        {
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf",
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// A system font with glyphs for the Indic scripts (Nirmala UI on Windows, Noto Sans Devanagari on Linux), or null;
    /// MIPDF_INDIC_TEST_FONT overrides it ("path" or "path#collection index").
    /// </summary>
    public static (string Path, int Index)? FindIndicFont()
    {
        if (Environment.GetEnvironmentVariable("MIPDF_INDIC_TEST_FONT") is { Length: > 0 } overridden)
        {
            int hash = overridden.LastIndexOf('#');
            var file = hash > 0 ? overridden[..hash] : overridden;
            if (File.Exists(file)) return (file, hash > 0 ? int.Parse(overridden[(hash + 1)..]) : 0);
        }
        string[] candidates =
        {
            @"C:\Windows\Fonts\Nirmala.ttc",
            "/usr/share/fonts/truetype/noto/NotoSansDevanagari-Regular.ttf",
            "/usr/share/fonts/opentype/noto/NotoSansDevanagari-Regular.ttf",
        };
        return candidates.FirstOrDefault(File.Exists) is { } path ? (path, 0) : null;
    }

    /// <summary>Encodes a minimal non-interlaced PNG (color type 6 = RGBA or 2 = RGB, 8 bit).</summary>
    public static byte[] CreatePng(int width, int height, byte[] pixels, bool alpha)
    {
        int channels = alpha ? 4 : 3;
        using var raw = new MemoryStream();
        for (int y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none
            raw.Write(pixels, y * width * channels, width * channels);
        }
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) raw.WriteTo(zs);

        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = (byte)(alpha ? 6 : 2);
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", z.ToArray());
        WriteChunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32([.. typeBytes, .. data]));
        s.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>Minimal JPEG header (SOI + SOF0) sufficient for dimension parsing.</summary>
    public static byte[] CreateJpegHeader(int width, int height, int components) => new byte[]
    {
        0xFF, 0xD8,
        0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components,
        1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1,
        0xFF, 0xD9,
    };
}

/// <summary>The platform the tests run on.</summary>
internal static class TestPlatform
{
    /// <summary>Mono: no ECDSA, no RSASSA-PSS, no CertificateRequest.</summary>
    public static bool IsMono { get; } = Type.GetType("Mono.Runtime") != null;
}

#if NETFRAMEWORK
/// <summary>Aes.DecryptEcb of .NET for the tests on .NET Framework, which read the /Perms block with it.</summary>
internal static class AesExtensions
{
    public static byte[] DecryptEcb(this Aes aes, byte[] ciphertext, PaddingMode paddingMode)
    {
        aes.Mode = CipherMode.ECB;
        aes.Padding = paddingMode;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
    }
}
#endif

/// <summary>
/// RSA keys of the size asked for. On Mono, RSA.Create(int) makes keys of 1024 bits whatever the size, and
/// CopyWithPrivateKey gives a certificate without the key, without an error, if a parameter of the key has a leading
/// zero byte (about one key in 60): Mono writes it as an INTEGER that is not minimal, which its BoringSSL refuses.
/// Such keys are made again there.
/// </summary>
internal static class TestRsa
{
    public static RSA Create(int keySizeInBits)
    {
        if (!TestPlatform.IsMono) return RSA.Create(keySizeInBits);
        while (true)
        {
            var key = new RSACryptoServiceProvider(keySizeInBits);
            var p = key.ExportParameters(true);
            if (!new[] { p.D, p.P, p.Q, p.DP, p.DQ, p.InverseQ }.Any(v => v!.Length > 1 && v[0] == 0 && v[1] < 0x80)) return key;
            key.Dispose();
        }
    }
}

/// <summary>Runs a test except on Mono, whose cryptography lacks what the test needs.</summary>
public sealed class NotOnMonoFactAttribute : FactAttribute
{
    public NotOnMonoFactAttribute(string reason)
    {
        if (TestPlatform.IsMono) Skip = reason;
    }
}

/// <summary>Runs a test only on Mono, for what only Mono lacks.</summary>
public sealed class OnlyOnMonoFactAttribute : FactAttribute
{
    public OnlyOnMonoFactAttribute()
    {
        if (!TestPlatform.IsMono) Skip = "only Mono lacks it";
    }
}

/// <summary>Runs a theory except on Mono, whose cryptography lacks what the test needs.</summary>
public sealed class NotOnMonoTheoryAttribute : TheoryAttribute
{
    public NotOnMonoTheoryAttribute(string reason)
    {
        if (TestPlatform.IsMono) Skip = reason;
    }
}
