using System.Buffers.Binary;
using System.Text;

namespace MiPdf.Tests.PdfX;

/// <summary>
/// Synthetic ICC v2 output profiles for the tests: a simple CMYK printer (CMYK to Lab through a naive RGB model and
/// back) and an RGB printer. Valid profiles, but no characterization of a real printing condition.
/// </summary>
internal static class TestProfiles
{
    public static byte[] Cmyk { get; } = Build(cmyk: true);

    public static byte[] Rgb { get; } = Build(cmyk: false);

    private static byte[] Build(bool cmyk)
    {
        int channels = cmyk ? 4 : 3;
        var toLab = Lut(channels, 3, cmyk ? 5 : 9, labInput: false, labOutput: true, device => Lab(cmyk ? CmykToRgb(device) : device));
        var fromLab = Lut(3, channels, 9, labInput: true, labOutput: false, lab => { var rgb = LabToRgb(lab); return cmyk ? RgbToCmyk(rgb) : rgb; });
        var gamut = Lut(3, 1, 2, labInput: true, labOutput: false, _ => new[] { 0.0 });
        var tags = new List<(string Signature, byte[] Data)>
        {
            ("desc", Description(cmyk ? "miPDFlib test CMYK printer" : "miPDFlib test RGB printer")),
            ("cprt", Text("No copyright, use freely")),
            ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
            ("A2B0", toLab),
            ("B2A0", fromLab),
            ("gamt", gamut),
        };
        // the other rendering intents share the tables of the perceptual intent
        var shared = new[] { ("A2B1", "A2B0"), ("A2B2", "A2B0"), ("B2A1", "B2A0"), ("B2A2", "B2A0") };
        int tagCount = tags.Count + shared.Length;
        int offset = 128 + 4 + 12 * tagCount;
        using var data = new MemoryStream();
        var table = new List<(string Signature, int Offset, int Length)>();
        foreach (var (signature, bytes) in tags)
        {
            table.Add((signature, offset + (int)data.Length, bytes.Length));
            data.Write(bytes);
            while (data.Length % 4 != 0) data.WriteByte(0);
        }
        foreach (var (signature, source) in shared)
        {
            var entry = table.Single(t => t.Signature == source);
            table.Add((signature, entry.Offset, entry.Length));
        }

        int size = offset + (int)data.Length;
        var profile = new byte[size];
        var span = profile.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, (uint)size);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], 0x02100000);
        Ascii("prtr").CopyTo(span[12..]);
        Ascii(cmyk ? "CMYK" : "RGB ").CopyTo(span[16..]);
        Ascii("Lab ").CopyTo(span[20..]);
        BinaryPrimitives.WriteUInt16BigEndian(span[24..], 2026);
        BinaryPrimitives.WriteUInt16BigEndian(span[26..], 12);
        BinaryPrimitives.WriteUInt16BigEndian(span[28..], 9);
        Ascii("acsp").CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32BigEndian(span[68..], S15(0.9642));
        BinaryPrimitives.WriteInt32BigEndian(span[72..], S15(1.0));
        BinaryPrimitives.WriteInt32BigEndian(span[76..], S15(0.8249));
        BinaryPrimitives.WriteUInt32BigEndian(span[128..], (uint)tagCount);
        for (int i = 0; i < table.Count; i++)
        {
            var (signature, o, length) = table[i];
            Ascii(signature).CopyTo(span[(132 + 12 * i)..]);
            BinaryPrimitives.WriteUInt32BigEndian(span[(136 + 12 * i)..], (uint)o);
            BinaryPrimitives.WriteUInt32BigEndian(span[(140 + 12 * i)..], (uint)length);
        }
        data.ToArray().CopyTo(profile, offset);
        return profile;
    }

    /// <summary>
    /// A lut8Type table with identity matrix, input and output curves and a CLUT of <paramref name="grid"/> points
    /// per input channel. Lab values are encoded as L* 0..100 → 0..255 and a*, b* + 128.
    /// </summary>
    private static byte[] Lut(int inputs, int outputs, int grid, bool labInput, bool labOutput, Func<double[], double[]> function)
    {
        int points = (int)Math.Pow(grid, inputs);
        var b = new byte[48 + 256 * inputs + points * outputs + 256 * outputs];
        Ascii("mft1").CopyTo(b, 0);
        b[8] = (byte)inputs;
        b[9] = (byte)outputs;
        b[10] = (byte)grid;
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(12 + 16 * i), S15(1.0)); // identity matrix
        int pos = 48;
        for (int c = 0; c < inputs; c++, pos += 256)
            for (int i = 0; i < 256; i++) b[pos + i] = (byte)i;
        var index = new int[inputs];
        for (int p = 0; p < points; p++)
        {
            int rest = p;
            for (int c = inputs - 1; c >= 0; c--)
            {
                index[c] = rest % grid;
                rest /= grid;
            }
            var input = index.Select(v => (double)v / (grid - 1)).ToArray();
            if (labInput) input = new[] { input[0] * 100, input[1] * 255 - 128, input[2] * 255 - 128 };
            var output = function(input);
            for (int c = 0; c < outputs; c++)
            {
                double value = !labOutput ? output[c] : c == 0 ? output[0] / 100 : (output[c] + 128) / 255;
                b[pos++] = (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
            }
        }
        for (int c = 0; c < outputs; c++, pos += 256)
            for (int i = 0; i < 256; i++) b[pos + i] = (byte)i;
        return b;
    }

    private static double[] CmykToRgb(double[] cmyk) =>
        new[] { (1 - cmyk[0]) * (1 - cmyk[3]), (1 - cmyk[1]) * (1 - cmyk[3]), (1 - cmyk[2]) * (1 - cmyk[3]) };

    private static double[] RgbToCmyk(double[] rgb)
    {
        double k = 1 - rgb.Max();
        if (k >= 1) return new[] { 0.0, 0, 0, 1 };
        return new[] { (1 - rgb[0] - k) / (1 - k), (1 - rgb[1] - k) / (1 - k), (1 - rgb[2] - k) / (1 - k), k };
    }

    private static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static double Gamma(double v) => v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;

    // sRGB primaries adapted to D50 (the profile connection space)
    private static double[] Lab(double[] rgb)
    {
        double r = Linear(rgb[0]), g = Linear(rgb[1]), b = Linear(rgb[2]);
        double x = 0.4361 * r + 0.3851 * g + 0.1431 * b, y = 0.2225 * r + 0.7169 * g + 0.0606 * b, z = 0.0139 * r + 0.0971 * g + 0.7141 * b;
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;
        double fx = F(x / 0.9642), fy = F(y), fz = F(z / 0.8249);
        return new[] { 116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz) };
    }

    private static double[] LabToRgb(double[] lab)
    {
        double fy = (lab[0] + 16) / 116, fx = fy + lab[1] / 500, fz = fy - lab[2] / 200;
        static double Inverse(double f) => f * f * f > 216.0 / 24389 ? f * f * f : (116 * f - 16) / (24389.0 / 27);
        double x = Inverse(fx) * 0.9642, y = Inverse(fy), z = Inverse(fz) * 0.8249;
        double r = 3.1339 * x - 1.6169 * y - 0.4906 * z, g = -0.9788 * x + 1.9161 * y + 0.0335 * z, b = 0.0719 * x - 0.2290 * y + 1.4052 * z;
        return new[] { Gamma(Math.Clamp(r, 0, 1)), Gamma(Math.Clamp(g, 0, 1)), Gamma(Math.Clamp(b, 0, 1)) };
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    private static int S15(double v) => (int)Math.Round(v * 65536);

    private static byte[] Xyz(double x, double y, double z)
    {
        var b = new byte[20];
        Ascii("XYZ ").CopyTo(b, 0);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8), S15(x));
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(12), S15(y));
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), S15(z));
        return b;
    }

    private static byte[] Text(string text)
    {
        var b = new byte[8 + text.Length + 1];
        Ascii("text").CopyTo(b, 0);
        Ascii(text).CopyTo(b, 8);
        return b;
    }

    private static byte[] Description(string text)
    {
        var b = new byte[12 + text.Length + 1 + 4 + 4 + 2 + 1 + 67];
        Ascii("desc").CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), (uint)(text.Length + 1));
        Ascii(text).CopyTo(b, 12);
        return b;
    }
}
