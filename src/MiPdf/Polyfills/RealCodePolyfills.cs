// netstandard2.0: replacements that need code of their own, not just a forwarding call - zlib streams, positional
// reads of files and ECDSA signatures in DER. The tests run them on .NET Framework 4.8, which uses this build.
#if NETSTANDARD2_0
#pragma warning disable CS1591

using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Microsoft.Win32.SafeHandles;

namespace System.IO.Compression
{
    /// <summary>
    /// zlib (RFC 1950): compresses with the DeflateStream of the platform and the Adler-32 checksum, decompresses with
    /// <see cref="MiPdf.Filters.InflateStream"/>, which checks the data as the ZLibStream of .NET 6+.
    /// </summary>
    internal sealed class ZLibStream : Stream
    {
        private readonly Stream _base;
        private readonly Stream _inner;
        private readonly bool _compress;
        private readonly bool _leaveOpen;
        private uint _a = 1, _b;
        private bool _disposed;

        public ZLibStream(Stream stream, CompressionLevel level, bool leaveOpen = false)
        {
            _base = stream ?? throw new ArgumentNullException(nameof(stream));
            _compress = true;
            _leaveOpen = leaveOpen;
            _base.WriteByte(0x78);
            _base.WriteByte(level == CompressionLevel.Optimal ? (byte)0x9C : (byte)0x01);
            _inner = new DeflateStream(stream, level, leaveOpen: true);
        }

        public ZLibStream(Stream stream, CompressionMode mode, bool leaveOpen = false)
        {
            _base = stream ?? throw new ArgumentNullException(nameof(stream));
            _compress = mode == CompressionMode.Compress;
            _leaveOpen = leaveOpen;
            if (_compress)
            {
                _base.WriteByte(0x78);
                _base.WriteByte(0x9C);
                _inner = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true);
            }
            else _inner = new MiPdf.Filters.InflateStream(stream, zlib: true, leaveOpen: true);
        }

        // as the ZLibStream of .NET: false once disposed, and InvalidOperationException for the other direction
        public override bool CanRead => !_disposed && !_compress;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed && _compress;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Flush()
        {
            ThrowIfDisposed();
            _inner.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            if (_compress) throw new InvalidOperationException("Reading from the compression stream is not supported.");
            return _inner.Read(buffer, offset, count);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            if (!_compress) throw new InvalidOperationException("Writing to the compression stream is not supported.");
            _inner.Write(buffer, offset, count);
            // Adler-32 (RFC 1950): 5552 bytes are the most before the sums can overflow 32 bits (as in zlib)
            for (int i = offset, end = offset + count; i < end;)
            {
                for (int stop = Math.Min(end, i + 5552); i < stop; i++)
                {
                    _a += buffer[i];
                    _b += _a;
                }
                _a %= 65521;
                _b %= 65521;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ZLibStream));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _inner.Dispose();
                if (_compress)
                {
                    var trailer = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(trailer, (_b << 16) | _a);
                    _base.Write(trailer, 0, 4);
                }
                if (!_leaveOpen) _base.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

namespace System.IO
{
    /// <summary>
    /// Positional reads (RandomAccess, .NET 6) emulated with one FileStream per handle and a lock: no parallel reads.
    /// </summary>
    internal static class RandomAccess
    {
        private static readonly ConditionalWeakTable<SafeFileHandle, FileStream> Streams = new();

        internal static void Register(SafeFileHandle handle, FileStream stream) => Streams.Add(handle, stream);

        public static long GetLength(SafeFileHandle handle) => Stream(handle).Length;

        public static int Read(SafeFileHandle handle, Span<byte> buffer, long fileOffset)
        {
            var stream = Stream(handle);
            var array = new byte[buffer.Length];
            int n;
            lock (stream)
            {
                stream.Position = fileOffset;
                n = stream.Read(array, 0, array.Length);
            }
            array.AsSpan(0, n).CopyTo(buffer);
            return n;
        }

        private static FileStream Stream(SafeFileHandle handle) =>
            Streams.TryGetValue(handle, out var stream) ? stream : throw new ObjectDisposedException(nameof(SafeFileHandle));
    }
}

namespace MiPdf
{
    internal static class FilePolyfill
    {
        extension(File)
        {
            public static SafeFileHandle OpenHandle(string path, FileMode mode, FileAccess access, FileShare share)
            {
                var stream = new FileStream(path, mode, access, share, 4096, FileOptions.RandomAccess);
                RandomAccess.Register(stream.SafeFileHandle, stream);
                return stream.SafeFileHandle;
            }
        }
    }
}

namespace System.Security.Cryptography
{
    internal enum DSASignatureFormat
    {
        IeeeP1363FixedFieldConcatenation,
        Rfc3279DerSequence,
    }
}

namespace MiPdf
{
    using System.Security.Cryptography;

    internal static class EcdsaFormatPolyfill
    {
        public static bool VerifyHash(this ECDsa ecdsa, byte[] hash, byte[] signature, DSASignatureFormat format) =>
            ecdsa.VerifyHash(hash, format == DSASignatureFormat.Rfc3279DerSequence ? DerToP1363(signature, ecdsa.KeySize) : signature);

        private static byte[] DerToP1363(byte[] der, int keySize) => MiPdf.Signatures.ManagedSignatures.DerToP1363(der, (keySize + 7) / 8);
    }
}
#endif
