// APIs of .NET that the tests use and .NET Framework 4.8 lacks. The tests run on .NET Framework with the
// netstandard2.0 build of the libraries; the polyfills of the libraries (src/MiPdf/Polyfills) are visible here too.
#if NETFRAMEWORK
// imported here, not declared in MiPdf.Tests: so the extensions are looked up after those of MiPdf, and a test calls
// the polyfill of the library wherever one fits (BclParityTests)
global using NetFrameworkTestPolyfills;
using MiPdf;
using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace System.Security.Cryptography.X509Certificates
{
    /// <summary>Builds CRLs (RFC 5280) as the .NET class does, for the revocation tests.</summary>
    internal sealed class CertificateRevocationListBuilder
    {
        private readonly List<(byte[] Serial, DateTimeOffset Time)> _entries = new();

        public void AddEntry(X509Certificate2 certificate, DateTimeOffset? revocationTime = null) =>
            AddEntry(Enumerable.Reverse(certificate.GetSerialNumber()).ToArray(), revocationTime);

        public void AddEntry(byte[] serialNumber, DateTimeOffset? revocationTime = null) =>
            _entries.Add((serialNumber, revocationTime ?? DateTimeOffset.UtcNow));

        public byte[] Build(X509Certificate2 issuerCertificate, BigInteger crlNumber, DateTimeOffset nextUpdate,
            HashAlgorithmName hashAlgorithm, RSASignaturePadding? rsaSignaturePadding = null, DateTimeOffset? thisUpdate = null)
        {
            using var rsa = issuerCertificate.GetRSAPrivateKey();
            using var ecdsa = rsa == null ? issuerCertificate.GetECDsaPrivateKey() : null;
            if (rsa == null && ecdsa == null) throw new ArgumentException("The issuer certificate has no RSA or ECDSA private key.");
            string algorithm = rsa != null
                ? hashAlgorithm.Name switch { "SHA256" => "1.2.840.113549.1.1.11", "SHA384" => "1.2.840.113549.1.1.12", "SHA512" => "1.2.840.113549.1.1.13", _ => throw new NotSupportedException(hashAlgorithm.Name) }
                : hashAlgorithm.Name switch { "SHA256" => "1.2.840.10045.4.3.2", "SHA384" => "1.2.840.10045.4.3.3", "SHA512" => "1.2.840.10045.4.3.4", _ => throw new NotSupportedException(hashAlgorithm.Name) };

            var tbs = new AsnWriter(AsnEncodingRules.DER);
            using (tbs.PushSequence())
            {
                tbs.WriteInteger(1); // v2
                WriteAlgorithm(tbs, algorithm, rsa != null);
                tbs.WriteEncodedValue(issuerCertificate.SubjectName.RawData);
                WriteTime(tbs, thisUpdate ?? DateTimeOffset.UtcNow);
                WriteTime(tbs, nextUpdate);
                if (_entries.Count > 0)
                    using (tbs.PushSequence())
                        foreach (var (serial, time) in _entries)
                            using (tbs.PushSequence())
                            {
                                tbs.WriteIntegerUnsigned(serial);
                                WriteTime(tbs, time);
                            }
                using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                using (tbs.PushSequence())
                {
                    var ski = issuerCertificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault();
                    if (ski != null)
                        using (tbs.PushSequence())
                        {
                            tbs.WriteObjectIdentifier("2.5.29.35");
                            var aki = new AsnWriter(AsnEncodingRules.DER);
                            using (aki.PushSequence()) aki.WriteOctetString(Convert.FromHexString(ski.SubjectKeyIdentifier!), new Asn1Tag(TagClass.ContextSpecific, 0));
                            tbs.WriteOctetString(aki.Encode());
                        }
                    using (tbs.PushSequence())
                    {
                        tbs.WriteObjectIdentifier("2.5.29.20");
                        var number = new AsnWriter(AsnEncodingRules.DER);
                        number.WriteInteger(crlNumber);
                        tbs.WriteOctetString(number.Encode());
                    }
                }
            }
            byte[] toBeSigned = tbs.Encode();
            byte[] signature = rsa != null
                ? rsa.SignData(toBeSigned, hashAlgorithm, rsaSignaturePadding ?? RSASignaturePadding.Pkcs1)
                : P1363ToDer(ecdsa!.SignData(toBeSigned, hashAlgorithm));

            var crl = new AsnWriter(AsnEncodingRules.DER);
            using (crl.PushSequence())
            {
                crl.WriteEncodedValue(toBeSigned);
                WriteAlgorithm(crl, algorithm, rsa != null);
                crl.WriteBitString(signature);
            }
            return crl.Encode();
        }

        public static X509Extension BuildCrlDistributionPointExtension(IEnumerable<string> uris, bool critical = false)
        {
            var w = new AsnWriter(AsnEncodingRules.DER);
            using (w.PushSequence())
            using (w.PushSequence())
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))  // distributionPoint
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))  // fullName
                foreach (var uri in uris)
                    w.WriteCharacterString(UniversalTagNumber.IA5String, uri, new Asn1Tag(TagClass.ContextSpecific, 6));
            return new X509Extension("2.5.29.31", w.Encode(), critical);
        }

        private static void WriteAlgorithm(AsnWriter w, string oid, bool withNull)
        {
            using (w.PushSequence())
            {
                w.WriteObjectIdentifier(oid);
                if (withNull) w.WriteNull();
            }
        }

        private static void WriteTime(AsnWriter w, DateTimeOffset time)
        {
            time = time.ToUniversalTime();
            if (time.Year is >= 1950 and < 2050) w.WriteUtcTime(time);
            else w.WriteGeneralizedTime(time, omitFractionalSeconds: true);
        }

        internal static byte[] P1363ToDer(byte[] signature)
        {
            int half = signature.Length / 2;
            var w = new AsnWriter(AsnEncodingRules.DER);
            using (w.PushSequence())
            {
                w.WriteIntegerUnsigned(TrimLeadingZeros(signature.AsSpan(0, half)));
                w.WriteIntegerUnsigned(TrimLeadingZeros(signature.AsSpan(half)));
            }
            return w.Encode();
        }

        private static ReadOnlySpan<byte> TrimLeadingZeros(ReadOnlySpan<byte> value)
        {
            int i = 0;
            while (i < value.Length - 1 && value[i] == 0) i++;
            return value.Slice(i);
        }
    }
}

namespace MiPdf.Tests
{
    // one class per algorithm: static extension members of the same signature cannot share a class
    internal static class Md5TestPolyfill
    {
        extension(MD5)
        {
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => NetFrameworkPolyfills.CopyHash(MD5.HashData(data), destination);
        }
    }

    internal static class Sha384TestPolyfill
    {
        extension(SHA384)
        {
            public static int HashData(ReadOnlySpan<byte> data, Span<byte> destination) => NetFrameworkPolyfills.CopyHash(SHA384.HashData(data), destination);
        }
    }

    internal static class NetFrameworkPolyfills
    {
        internal static int CopyHash(byte[] hash, Span<byte> destination)
        {
            hash.CopyTo(destination);
            return hash.Length;
        }

        extension(Math)
        {
            public static double Cbrt(double value) => value < 0 ? -Math.Pow(-value, 1.0 / 3) : Math.Pow(value, 1.0 / 3);
        }

        public static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> source) => source.OrderBy(x => x);

        public static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> source, IComparer<T>? comparer) => source.OrderBy(x => x, comparer);

        public static string[] Split(this string s, string? separator, StringSplitOptions options = StringSplitOptions.None) =>
            s.Split(new[] { separator ?? "" }, options);

        public static byte[] DecryptCbc(this Aes aes, byte[] ciphertext, byte[] iv, PaddingMode paddingMode = PaddingMode.PKCS7) =>
            aes.DecryptCbc(ciphertext.AsSpan(), iv.AsSpan(), paddingMode);

        extension(System.IO.Compression.CompressionLevel)
        {
            public static System.IO.Compression.CompressionLevel SmallestSize => System.IO.Compression.CompressionLevel.Optimal;
        }

        extension(Path)
        {
            public static string GetRelativePath(string relativeTo, string path)
            {
                string from = Path.GetFullPath(relativeTo).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var relative = new Uri(from).MakeRelativeUri(new Uri(Path.GetFullPath(path)));
                return Uri.UnescapeDataString(relative.ToString()).Replace('/', Path.DirectorySeparatorChar);
            }
        }

        extension(Directory)
        {
            public static DirectoryInfo CreateTempSubdirectory(string? prefix = null) =>
                Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), (prefix ?? "") + Path.GetRandomFileName()));
        }

        extension(Enum)
        {
            public static TEnum[] GetValues<TEnum>() where TEnum : struct, Enum => (TEnum[])Enum.GetValues(typeof(TEnum));
        }

        public static bool IsAssignableTo(this Type type, Type? targetType) => targetType?.IsAssignableFrom(type) ?? false;

        public static StringBuilder Append(this StringBuilder builder, IFormatProvider? provider, FormattableString text) =>
            builder.Append(text.ToString(provider));

        public static byte[] SignHash(this ECDsa key, byte[] hash, DSASignatureFormat format) =>
            format == DSASignatureFormat.Rfc3279DerSequence ? CertificateRevocationListBuilder.P1363ToDer(key.SignHash(hash)) : key.SignHash(hash);
    }
}

namespace NetFrameworkTestPolyfills
{
    internal static class OuterPolyfills
    {
        extension(string)
        {
            public static string Join<T>(char separator, IEnumerable<T> values) => string.Join(separator.ToString(), values);
        }
    }
}
#endif
