// Certificates for the tests on .NET Framework and Mono, built as CertificateRequest of .NET builds them: Mono lacks
// CertificateRequest, X509SignatureGenerator and SubjectAlternativeNameBuilder. Declared in the namespace MiPdf.Tests,
// they come before the classes of System.Security.Cryptography.X509Certificates in every test (a name is looked up in
// the enclosing namespaces before the using directives of the file), on .NET Framework too, whose tests so check them.
// Only what the tests use.
#if NETFRAMEWORK
using System.Collections.ObjectModel;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Tests;

internal sealed class CertificateRequest
{
    private readonly AsymmetricAlgorithm? _key;
    private readonly RSASignaturePadding? _padding;

    public CertificateRequest(string subjectName, RSA key, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
        : this(new X500DistinguishedName(subjectName), X509SignatureGenerator.CreateForRSA(key, padding).PublicKey, hashAlgorithm)
    {
        _key = key;
        _padding = padding;
    }

    public CertificateRequest(string subjectName, ECDsa key, HashAlgorithmName hashAlgorithm)
        : this(new X500DistinguishedName(subjectName), X509SignatureGenerator.CreateForECDsa(key).PublicKey, hashAlgorithm)
    {
        _key = key;
    }

    public CertificateRequest(X500DistinguishedName subjectName, PublicKey publicKey, HashAlgorithmName hashAlgorithm)
    {
        SubjectName = subjectName;
        PublicKey = publicKey;
        HashAlgorithm = hashAlgorithm;
    }

    public X500DistinguishedName SubjectName { get; }

    public PublicKey PublicKey { get; }

    public HashAlgorithmName HashAlgorithm { get; }

    public Collection<X509Extension> CertificateExtensions { get; } = new();

    /// <summary>A certificate signed with the key of the request, with that key attached.</summary>
    public X509Certificate2 CreateSelfSigned(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        var serial = new byte[8];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(serial);
        var certificate = _key switch
        {
            RSA rsa => Create(SubjectName, X509SignatureGenerator.CreateForRSA(rsa, _padding ?? RSASignaturePadding.Pkcs1), notBefore, notAfter, serial),
            ECDsa ec => Create(SubjectName, X509SignatureGenerator.CreateForECDsa(ec), notBefore, notAfter, serial),
            _ => throw new InvalidOperationException("The request has no private key."),
        };
        using (certificate)
            return _key is RSA r ? certificate.CopyWithPrivateKey(r) : certificate.CopyWithPrivateKey((ECDsa)_key);
    }

    /// <summary>A certificate signed with the private key of <paramref name="issuerCertificate"/>.</summary>
    public X509Certificate2 Create(X509Certificate2 issuerCertificate, DateTimeOffset notBefore, DateTimeOffset notAfter, byte[] serialNumber)
    {
        if (issuerCertificate.PublicKey.Oid.Value == "1.2.840.113549.1.1.1")
        {
            using var rsa = issuerCertificate.GetRSAPrivateKey() ?? throw new ArgumentException("The issuer has no private key.");
            return Create(issuerCertificate.SubjectName, X509SignatureGenerator.CreateForRSA(rsa, _padding ?? RSASignaturePadding.Pkcs1), notBefore, notAfter, serialNumber);
        }
        using var ec = issuerCertificate.GetECDsaPrivateKey() ?? throw new ArgumentException("The issuer has no private key.");
        return Create(issuerCertificate.SubjectName, X509SignatureGenerator.CreateForECDsa(ec), notBefore, notAfter, serialNumber);
    }

    /// <summary>A certificate (RFC 5280, 4.1) signed by <paramref name="generator"/> in the name of <paramref name="issuerName"/>.</summary>
    public X509Certificate2 Create(X500DistinguishedName issuerName, X509SignatureGenerator generator, DateTimeOffset notBefore,
        DateTimeOffset notAfter, byte[] serialNumber)
    {
        if (notAfter < notBefore) throw new ArgumentException("The certificate expires before it becomes valid.");
        byte[] algorithm = generator.GetSignatureAlgorithmIdentifier(HashAlgorithm);
        var tbs = new AsnWriter(AsnEncodingRules.DER);
        using (tbs.PushSequence())
        {
            using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                tbs.WriteInteger(2); // v3
            var serial = serialNumber.AsSpan();
            while (serial.Length > 1 && serial[0] == 0) serial = serial.Slice(1);
            tbs.WriteIntegerUnsigned(serial);
            tbs.WriteEncodedValue(algorithm);
            tbs.WriteEncodedValue(issuerName.RawData);
            using (tbs.PushSequence())
            {
                WriteTime(tbs, notBefore);
                WriteTime(tbs, notAfter);
            }
            tbs.WriteEncodedValue(SubjectName.RawData);
            using (tbs.PushSequence())
            {
                using (tbs.PushSequence())
                {
                    tbs.WriteObjectIdentifier(PublicKey.Oid.Value!);
                    if (PublicKey.EncodedParameters.RawData is { Length: > 0 } parameters) tbs.WriteEncodedValue(parameters);
                }
                tbs.WriteBitString(PublicKey.EncodedKeyValue.RawData);
            }
            if (CertificateExtensions.Count > 0)
            {
                using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 3, isConstructed: true)))
                using (tbs.PushSequence())
                {
                    foreach (var extension in CertificateExtensions)
                    {
                        using (tbs.PushSequence())
                        {
                            tbs.WriteObjectIdentifier(extension.Oid!.Value!);
                            if (extension.Critical) tbs.WriteBoolean(true);
                            tbs.WriteOctetString(extension.RawData);
                        }
                    }
                }
            }
        }
        byte[] toBeSigned = tbs.Encode();
        var certificate = new AsnWriter(AsnEncodingRules.DER);
        using (certificate.PushSequence())
        {
            certificate.WriteEncodedValue(toBeSigned);
            certificate.WriteEncodedValue(algorithm);
            certificate.WriteBitString(generator.SignData(toBeSigned, HashAlgorithm));
        }
        return new X509Certificate2(certificate.Encode());
    }

    /// <summary>UTCTime until 2049, GeneralizedTime after (RFC 5280, 4.1.2.5), to the second.</summary>
    private static void WriteTime(AsnWriter writer, DateTimeOffset time)
    {
        var utc = time.ToUniversalTime();
        utc = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, TimeSpan.Zero);
        if (utc.Year >= 1950 && utc.Year < 2050) writer.WriteUtcTime(utc);
        else writer.WriteGeneralizedTime(utc, omitFractionalSeconds: true);
    }
}

internal abstract class X509SignatureGenerator
{
    public PublicKey PublicKey => BuildPublicKey();

    public abstract byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm);

    public abstract byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm);

    protected abstract PublicKey BuildPublicKey();

    public static X509SignatureGenerator CreateForRSA(RSA key, RSASignaturePadding signaturePadding) => new RsaGenerator(key, signaturePadding);

    public static X509SignatureGenerator CreateForECDsa(ECDsa key) => new EcdsaGenerator(key);

    private static string DigestOid(HashAlgorithmName hash) => hash.Name switch
    {
        "SHA1" => "1.3.14.3.2.26",
        "SHA256" => "2.16.840.1.101.3.4.2.1",
        "SHA384" => "2.16.840.1.101.3.4.2.2",
        "SHA512" => "2.16.840.1.101.3.4.2.3",
        _ => throw new ArgumentException($"Unsupported hash {hash.Name}."),
    };

    private sealed class RsaGenerator(RSA key, RSASignaturePadding padding) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                if (padding == RSASignaturePadding.Pss)
                {
                    // RSASSA-PSS-params (RFC 4055): the hash, MGF1 with the hash, a salt as long as the hash
                    writer.WriteObjectIdentifier("1.2.840.113549.1.1.10");
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                        using (writer.PushSequence())
                            writer.WriteObjectIdentifier(DigestOid(hashAlgorithm));
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier("1.2.840.113549.1.1.8");
                            using (writer.PushSequence()) writer.WriteObjectIdentifier(DigestOid(hashAlgorithm));
                        }
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true)))
                            writer.WriteInteger(hashAlgorithm.Name switch { "SHA1" => 20, "SHA384" => 48, "SHA512" => 64, _ => 32 });
                    }
                }
                else
                {
                    writer.WriteObjectIdentifier(hashAlgorithm.Name switch
                    {
                        "SHA1" => "1.2.840.113549.1.1.5",
                        "SHA256" => "1.2.840.113549.1.1.11",
                        "SHA384" => "1.2.840.113549.1.1.12",
                        "SHA512" => "1.2.840.113549.1.1.13",
                        _ => throw new ArgumentException($"Unsupported hash {hashAlgorithm.Name}."),
                    });
                    writer.WriteNull();
                }
            }
            return writer.Encode();
        }

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => key.SignData(data, hashAlgorithm, padding);

        protected override PublicKey BuildPublicKey()
        {
            var parameters = key.ExportParameters(false);
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteIntegerUnsigned(parameters.Modulus);
                writer.WriteIntegerUnsigned(parameters.Exponent);
            }
            return new PublicKey(new Oid("1.2.840.113549.1.1.1"), new AsnEncodedData([0x05, 0x00]), new AsnEncodedData(writer.Encode()));
        }
    }

    private sealed class EcdsaGenerator(ECDsa key) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(hashAlgorithm.Name switch
                {
                    "SHA1" => "1.2.840.10045.4.1",
                    "SHA256" => "1.2.840.10045.4.3.2",
                    "SHA384" => "1.2.840.10045.4.3.3",
                    "SHA512" => "1.2.840.10045.4.3.4",
                    _ => throw new ArgumentException($"Unsupported hash {hashAlgorithm.Name}."),
                });
            }
            return writer.Encode();
        }

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm)
        {
            // IEEE P1363 (r || s) to DER (RFC 3279)
            byte[] signature = key.SignData(data, hashAlgorithm);
            int half = signature.Length / 2;
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteIntegerUnsigned(Minimal(signature.AsSpan(0, half)));
                writer.WriteIntegerUnsigned(Minimal(signature.AsSpan(half)));
            }
            return writer.Encode();
        }

        private static ReadOnlySpan<byte> Minimal(ReadOnlySpan<byte> value)
        {
            while (value.Length > 1 && value[0] == 0) value = value.Slice(1);
            return value;
        }

        protected override PublicKey BuildPublicKey()
        {
            var parameters = key.ExportParameters(false);
            if (!parameters.Curve.IsNamed) throw new ArgumentException("Only named curves are supported.");
            var curve = new AsnWriter(AsnEncodingRules.DER);
            curve.WriteObjectIdentifier(parameters.Curve.Oid.Value ?? Oid.FromFriendlyName(parameters.Curve.Oid.FriendlyName, OidGroup.PublicKeyAlgorithm).Value!);
            return new PublicKey(new Oid("1.2.840.10045.2.1"), new AsnEncodedData(curve.Encode()),
                new AsnEncodedData([0x04, .. parameters.Q.X!, .. parameters.Q.Y!]));
        }
    }
}

internal sealed class SubjectAlternativeNameBuilder
{
    private readonly List<string> _dnsNames = new();

    public void AddDnsName(string dnsName) => _dnsNames.Add(dnsName);

    public X509Extension Build(bool critical = false)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
            foreach (var name in _dnsNames)
                writer.WriteCharacterString(UniversalTagNumber.IA5String, name, new Asn1Tag(TagClass.ContextSpecific, 2));
        return new X509Extension("2.5.29.17", writer.Encode(), critical);
    }
}
#endif
