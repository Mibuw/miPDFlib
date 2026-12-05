using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// The names of digest and signature algorithms, the key size of a certificate, and whether they are too weak for
/// signatures: SHA-1 and MD5, RSA and DSA keys under 2048 bits, elliptic curve keys under 256 bits – below what ETSI
/// TS 119 312 and BSI TR-02102-1 still accept.
/// </summary>
internal static class SignatureAlgorithms
{
    public const int MinRsaBits = 2048, MinDsaBits = 2048, MinEcBits = 256;

    /// <summary>The name of a digest algorithm ("SHA-256"), or its OID if it is not known.</summary>
    public static string DigestName(string? oid) => oid switch
    {
        "1.3.14.3.2.26" => "SHA-1",
        "2.16.840.1.101.3.4.2.4" => "SHA-224",
        "2.16.840.1.101.3.4.2.1" => "SHA-256",
        "2.16.840.1.101.3.4.2.2" => "SHA-384",
        "2.16.840.1.101.3.4.2.3" => "SHA-512",
        "2.16.840.1.101.3.4.2.8" => "SHA3-256",
        "2.16.840.1.101.3.4.2.9" => "SHA3-384",
        "2.16.840.1.101.3.4.2.10" => "SHA3-512",
        "1.2.840.113549.2.5" => "MD5",
        "1.2.840.113549.2.2" => "MD2",
        _ => oid ?? "",
    };

    /// <summary>The kind of a signature algorithm ("RSA", "ECDSA", ...) and the digest its OID names, if it names one.</summary>
    public static (string Name, string? Digest) SignatureName(string? oid) => oid switch
    {
        "1.2.840.113549.1.1.1" => ("RSA", null),
        "1.2.840.113549.1.1.4" => ("RSA", "MD5"),
        "1.2.840.113549.1.1.5" or "1.3.14.3.2.29" => ("RSA", "SHA-1"),
        "1.2.840.113549.1.1.14" => ("RSA", "SHA-224"),
        "1.2.840.113549.1.1.11" => ("RSA", "SHA-256"),
        "1.2.840.113549.1.1.12" => ("RSA", "SHA-384"),
        "1.2.840.113549.1.1.13" => ("RSA", "SHA-512"),
        "1.2.840.113549.1.1.10" => ("RSASSA-PSS", null),
        "1.2.840.10045.2.1" => ("ECDSA", null),
        "1.2.840.10045.4.1" => ("ECDSA", "SHA-1"),
        "1.2.840.10045.4.3.1" => ("ECDSA", "SHA-224"),
        "1.2.840.10045.4.3.2" => ("ECDSA", "SHA-256"),
        "1.2.840.10045.4.3.3" => ("ECDSA", "SHA-384"),
        "1.2.840.10045.4.3.4" => ("ECDSA", "SHA-512"),
        "1.2.840.10040.4.1" => ("DSA", null),
        "1.2.840.10040.4.3" => ("DSA", "SHA-1"),
        "2.16.840.1.101.3.4.3.2" => ("DSA", "SHA-256"),
        "1.3.101.112" => ("Ed25519", null),
        "1.3.101.113" => ("Ed448", null),
        _ => (oid ?? "", null),
    };

    /// <summary>The kind and size in bits of the public key of a certificate; null where it cannot be read.</summary>
    public static (string Kind, int Bits)? Key(X509Certificate2? certificate)
    {
        if (certificate == null) return null;
        try
        {
            using (var rsa = certificate.GetRSAPublicKey()) if (rsa != null) return ("RSA", rsa.KeySize);
            using (var ec = certificate.GetECDsaPublicKey()) if (ec != null) return ("EC", ec.KeySize);
            using (var dsa = certificate.GetDSAPublicKey()) if (dsa != null) return ("DSA", dsa.KeySize);
        }
        catch (CryptographicException) { }
        catch (PlatformNotSupportedException) { }
        return null;
    }

    private static bool IsWeakDigest(string? name) => name is "SHA-1" or "MD5" or "MD2";

    /// <summary>
    /// Why the algorithms of a signature are too weak (empty if they are not): <paramref name="what"/> names it ("The
    /// signature", "The signature time-stamp"), <paramref name="owner"/> the key's owner ("signer", "time-stamping authority").
    /// </summary>
    public static IEnumerable<string> Weaknesses(string what, string owner, IEnumerable<string?> digests, (string Kind, int Bits)? key)
    {
        foreach (var digest in digests.Where(IsWeakDigest).Distinct())
            yield return $"{what} uses {digest}, which is no longer secure for signatures (ETSI TS 119 312, BSI TR-02102-1).";
        if (key is { } k && k.Bits < (k.Kind == "EC" ? MinEcBits : k.Kind == "DSA" ? MinDsaBits : MinRsaBits))
            yield return $"The {k.Kind} key of the {owner} has {k.Bits} bits, fewer than the {(k.Kind == "EC" ? MinEcBits : MinRsaBits)} that are still " +
                "secure for signatures (ETSI TS 119 312, BSI TR-02102-1).";
    }

    /// <summary>The digests a signer info uses: its digest algorithm and the one its signature algorithm names.</summary>
    public static IEnumerable<string?> Digests(SignerInfo signerInfo) =>
        [DigestName(signerInfo.DigestAlgorithm.Value), SignatureName(signerInfo.SignatureAlgorithm.Value).Digest];
}
