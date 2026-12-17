using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// The public keys of certificates for the signature checks. The kind of key comes from the algorithm of the
/// certificate's key, not from asking for each kind of key (Mono throws for a key of another kind). The checks use the
/// cryptography of the platform; in the netstandard2.0 build <see cref="ManagedSignatures"/> verifies where the
/// platform lacks the algorithm (Mono has no RSASSA-PSS and no ECDSA).
/// </summary>
internal static class PublicKeys
{
    public const string OidRsa = "1.2.840.113549.1.1.1";
    public const string OidEc = "1.2.840.10045.2.1";
    public const string OidDsa = "1.2.840.10040.4.1";

    private const X509KeyUsageFlags SigningUsages =
        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation | X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign;

    /// <summary>Whether the certificate has an RSA key (rsaEncryption), as GetRSAPublicKey reads it.</summary>
    public static bool IsRsa(X509Certificate2 certificate) => certificate.PublicKey.Oid.Value == OidRsa;

    /// <summary>
    /// Whether the certificate has an EC key that may sign, as GetECDsaPublicKey decides: not if its key usage allows
    /// key agreement and none of the usages of signatures.
    /// </summary>
    /// <exception cref="CryptographicException">The key usage extension cannot be read.</exception>
    public static bool IsEcdsa(X509Certificate2 certificate)
    {
        if (certificate.PublicKey.Oid.Value != OidEc) return false;
        foreach (var extension in certificate.Extensions)
        {
            if (extension.Oid?.Value != "2.5.29.15") continue;
            var usages = (extension as X509KeyUsageExtension ?? new X509KeyUsageExtension(extension, extension.Critical)).KeyUsages;
            return (usages & X509KeyUsageFlags.KeyAgreement) == 0 || (usages & SigningUsages) != 0;
        }
        return true;
    }

    /// <summary>The size in bits of the EC key of a certificate: of its curve; null where it cannot be told.</summary>
    public static int? EcKeySize(X509Certificate2 certificate)
    {
        if (certificate.PublicKey.Oid.Value != OidEc) return null;
        if (ManagedSignatures.EcKeySize(ManagedSignatures.NamedCurve(certificate)) is { } bits) return bits;
        try
        {
            using var ec = PlatformKey(certificate);
            return ec?.KeySize;
        }
        catch (Exception ex) when (Lacks(ex) || ex is AsnContentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Verifies an RSA signature of <paramref name="hash"/>: PKCS#1 v1.5, or RSASSA-PSS with MGF1 of the same hash and a
    /// salt as long as the hash. Null if the certificate has no RSA key.
    /// </summary>
    /// <exception cref="CryptographicException">The key or the signature cannot be read.</exception>
    public static bool? VerifyRsa(X509Certificate2 certificate, byte[] hash, byte[] signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
    {
        if (!IsRsa(certificate)) return null;
        using var rsa = certificate.GetRSAPublicKey();
        if (rsa == null) return null;
#if NETSTANDARD2_0
        if (padding == RSASignaturePadding.Pss)
        {
            try
            {
                return rsa.VerifyHash(hash, signature, hashAlgorithm, padding);
            }
            catch (CryptographicException) when (ManagedSignatures.RsaPublicKey(certificate.PublicKey.EncodedKeyValue.RawData) is { } key)
            {
                // Mono's RSA has no RSASSA-PSS
                return ManagedSignatures.VerifyRsaPss(key.Modulus, key.Exponent, hash, hashAlgorithm, signature);
            }
        }
#endif
        return rsa.VerifyHash(hash, signature, hashAlgorithm, padding);
    }

    /// <summary>
    /// Verifies an ECDSA signature (DER, RFC 3279) of <paramref name="hash"/>. Null if the certificate has no EC key that
    /// may sign; <paramref name="anyKeyUsage"/> takes its EC key whatever its key usage says.
    /// </summary>
    /// <exception cref="CryptographicException">The key or its curve cannot be read.</exception>
    public static bool? VerifyEcdsa(X509Certificate2 certificate, byte[] hash, byte[] signature, bool anyKeyUsage = false)
    {
        if (certificate.PublicKey.Oid.Value != OidEc || !anyKeyUsage && !IsEcdsa(certificate)) return null;
        ECDsa? ec;
#if NETSTANDARD2_0
        try
        {
            ec = anyKeyUsage ? PlatformKey(certificate) : certificate.GetECDsaPublicKey();
        }
        catch (Exception ex) when (Lacks(ex) || ex is CryptographicException && ManagedSignatures.EcKeySize(ManagedSignatures.NamedCurve(certificate)) != null)
        {
            // Mono has no ECDSA, other platforms may lack a curve
            return VerifyManaged(certificate, hash, signature) ?? throw new CryptographicException("The curve of the EC key is not supported.", ex);
        }
#else
        ec = anyKeyUsage ? PlatformKey(certificate) : certificate.GetECDsaPublicKey();
#endif
        using (ec)
            return ec?.VerifyHash(hash, signature, DSASignatureFormat.Rfc3279DerSequence);
    }

    /// <summary>Verifies with the managed code; null if the curve is not one of it.</summary>
    internal static bool? VerifyManaged(X509Certificate2 certificate, byte[] hash, byte[] signature)
    {
        if (ManagedSignatures.NamedCurve(certificate) is not { } curve || ManagedSignatures.EcKeySize(curve) is not { } bits) return null;
        var p1363 = ManagedSignatures.DerToP1363(signature, (bits + 7) / 8);
        return ManagedSignatures.VerifyEcdsa(curve, certificate.PublicKey.EncodedKeyValue.RawData, hash, p1363);
    }

    /// <summary>The ECDSA key of the platform, whatever the key usage says.</summary>
    private static ECDsa? PlatformKey(X509Certificate2 certificate)
    {
#if NETSTANDARD2_0
        // a named curve and an uncompressed point (RFC 5480, 2.1.1 and 2.2)
        string curve = new AsnReader(certificate.PublicKey.EncodedParameters.RawData, AsnEncodingRules.DER).ReadObjectIdentifier();
        byte[] point = certificate.PublicKey.EncodedKeyValue.RawData;
        if (point.Length < 3 || point[0] != 0x04 || point.Length % 2 == 0) return null;
        int size = (point.Length - 1) / 2;
        return ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.CreateFromValue(curve),
            Q = new ECPoint { X = point.AsSpan(1, size).ToArray(), Y = point.AsSpan(1 + size, size).ToArray() },
        });
#else
        return certificate.PublicKey.GetECDsaPublicKey();
#endif
    }

    /// <summary>Whether the code runs on Mono.</summary>
    public static bool OnMono { get; } = Type.GetType("Mono.Runtime") != null;

    /// <summary>Whether an exception says that the platform lacks the algorithm.</summary>
    internal static bool Lacks(Exception ex) => ex is NotImplementedException or PlatformNotSupportedException or NotSupportedException;
}
