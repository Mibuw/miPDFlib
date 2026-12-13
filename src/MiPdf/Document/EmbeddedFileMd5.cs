using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace MiPdf;

/// <summary>ISO 32000-2, 7.11.4 defines /CheckSum as MD5 of the uncompressed embedded file.</summary>
internal static class EmbeddedFileMd5
{
    // .NET has no MD5 provider in the browser. Use RFC 1321 there only for this file format requirement.
    internal static byte[] Compute(ReadOnlySpan<byte> data) =>
        OperatingSystem.IsBrowser() ? ComputeManaged(data) : MD5.HashData(data);

    // RFC 1321 section 3.4, T[i] = floor(2^32 * abs(sin(i))) for i = 1..64.
    private static ReadOnlySpan<uint> Constants =>
    [
        0xd76aa478, 0xe8c7b756, 0x242070db, 0xc1bdceee, 0xf57c0faf, 0x4787c62a, 0xa8304613, 0xfd469501,
        0x698098d8, 0x8b44f7af, 0xffff5bb1, 0x895cd7be, 0x6b901122, 0xfd987193, 0xa679438e, 0x49b40821,
        0xf61e2562, 0xc040b340, 0x265e5a51, 0xe9b6c7aa, 0xd62f105d, 0x02441453, 0xd8a1e681, 0xe7d3fbc8,
        0x21e1cde6, 0xc33707d6, 0xf4d50d87, 0x455a14ed, 0xa9e3e905, 0xfcefa3f8, 0x676f02d9, 0x8d2a4c8a,
        0xfffa3942, 0x8771f681, 0x6d9d6122, 0xfde5380c, 0xa4beea44, 0x4bdecfa9, 0xf6bb4b60, 0xbebfbc70,
        0x289b7ec6, 0xeaa127fa, 0xd4ef3085, 0x04881d05, 0xd9d4d039, 0xe6db99e5, 0x1fa27cf8, 0xc4ac5665,
        0xf4292244, 0x432aff97, 0xab9423a7, 0xfc93a039, 0x655b59c3, 0x8f0ccc92, 0xffeff47d, 0x85845dd1,
        0x6fa87e4f, 0xfe2ce6e0, 0xa3014314, 0x4e0811a1, 0xf7537e82, 0xbd3af235, 0x2ad7d2bb, 0xeb86d391,
    ];

    private static ReadOnlySpan<byte> Rotations =>
        [7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21];

    internal static byte[] ComputeManaged(ReadOnlySpan<byte> data)
    {
        Span<uint> state = stackalloc uint[] { 0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476 };
        ulong bitLength = (ulong)data.Length * 8;
        while (data.Length >= 64)
        {
            ProcessBlock(data[..64], state);
            data = data[64..];
        }

        // The last block needs a marker byte and the original length in bits.
        Span<byte> tail = stackalloc byte[64];
        tail.Clear();
        data.CopyTo(tail);
        tail[data.Length] = 0x80;
        if (data.Length >= 56)
        {
            ProcessBlock(tail, state);
            tail.Clear();
        }
        BinaryPrimitives.WriteUInt64LittleEndian(tail[56..], bitLength);
        ProcessBlock(tail, state);

        var digest = new byte[16];
        for (int i = 0; i < state.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(digest.AsSpan(4 * i), state[i]);
        return digest;
    }

    private static void ProcessBlock(ReadOnlySpan<byte> block, Span<uint> state)
    {
        Span<uint> words = stackalloc uint[16];
        for (int i = 0; i < words.Length; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(4 * i)..]);

        uint a = state[0], b = state[1], c = state[2], d = state[3];
        unchecked
        {
            for (int i = 0; i < 64; i++)
            {
                (uint f, int index) = (i / 16) switch
                {
                    0 => ((b & c) | (~b & d), i),
                    1 => ((d & b) | (~d & c), (5 * i + 1) % 16),
                    2 => (b ^ c ^ d, (3 * i + 5) % 16),
                    _ => (c ^ (b | ~d), (7 * i) % 16),
                };
                int rotation = Rotations[4 * (i / 16) + i % 4];
                uint sum = a + f + words[index] + Constants[i];
                (a, b, c, d) = (d, b + BitOperations.RotateLeft(sum, rotation), b, c);
            }
            state[0] += a;
            state[1] += b;
            state[2] += c;
            state[3] += d;
        }
    }
}
