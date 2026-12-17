using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// The names of digest and signature algorithms, the key size of a certificate, and whether they are too weak for
/// signatures: SHA-1 and MD5, RSA and DSA keys under 2048 bits, elliptic curve keys under 256 bits – below what ETSI
/// TS 119 312 and BSI TR-02102-1 still accept. Also which algorithms a quantum computer can break, and the
/// verification of post-quantum signatures (ML-DSA, with .NET 10 on platforms that support it).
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
        // FIPS 204 and 205 (RFC 9881, RFC 9882, RFC 9814)
        "2.16.840.1.101.3.4.3.17" => ("ML-DSA-44", null),
        "2.16.840.1.101.3.4.3.18" => ("ML-DSA-65", null),
        "2.16.840.1.101.3.4.3.19" => ("ML-DSA-87", null),
        "2.16.840.1.101.3.4.3.32" => ("HashML-DSA-44", "SHA-512"),
        "2.16.840.1.101.3.4.3.33" => ("HashML-DSA-65", "SHA-512"),
        "2.16.840.1.101.3.4.3.34" => ("HashML-DSA-87", "SHA-512"),
        "2.16.840.1.101.3.4.3.20" => ("SLH-DSA-SHA2-128s", null),
        "2.16.840.1.101.3.4.3.21" => ("SLH-DSA-SHA2-128f", null),
        "2.16.840.1.101.3.4.3.22" => ("SLH-DSA-SHA2-192s", null),
        "2.16.840.1.101.3.4.3.23" => ("SLH-DSA-SHA2-192f", null),
        "2.16.840.1.101.3.4.3.24" => ("SLH-DSA-SHA2-256s", null),
        "2.16.840.1.101.3.4.3.25" => ("SLH-DSA-SHA2-256f", null),
        "2.16.840.1.101.3.4.3.26" => ("SLH-DSA-SHAKE-128s", null),
        "2.16.840.1.101.3.4.3.27" => ("SLH-DSA-SHAKE-128f", null),
        "2.16.840.1.101.3.4.3.28" => ("SLH-DSA-SHAKE-192s", null),
        "2.16.840.1.101.3.4.3.29" => ("SLH-DSA-SHAKE-192f", null),
        "2.16.840.1.101.3.4.3.30" => ("SLH-DSA-SHAKE-256s", null),
        "2.16.840.1.101.3.4.3.31" => ("SLH-DSA-SHAKE-256f", null),
        _ => (oid ?? "", null),
    };

    /// <summary>
    /// True for the signature algorithms that a cryptographically relevant quantum computer can break with Shor's
    /// algorithm: RSA, DSA, ECDSA and EdDSA.
    /// </summary>
    public static bool IsQuantumVulnerable(string? name) => name is "RSA" or "RSASSA-PSS" or "DSA" or "ECDSA" or "Ed25519" or "Ed448";

    /// <summary>True for the post-quantum signature algorithms ML-DSA (FIPS 204) and SLH-DSA (FIPS 205).</summary>
    public static bool IsPostQuantum(string? name) =>
        name != null && (name.StartsWith("ML-DSA-", StringComparison.Ordinal) || name.StartsWith("HashML-DSA-", StringComparison.Ordinal)
            || name.StartsWith("SLH-DSA-", StringComparison.Ordinal));

    /// <summary>Why a post-quantum signature cannot be verified here, or null if it can.</summary>
    public static string? PostQuantumUnsupported(string? oid)
    {
        string name = SignatureName(oid).Name;
        if (!IsPostQuantum(name)) return null;
#if NET10_0_OR_GREATER
        if (MLDsaParameters(oid) != null)
            return MLDsa.IsSupported ? null
                : $"{name} signatures cannot be verified on this platform: it needs Windows with post-quantum cryptography (CNG) or Linux with OpenSSL 3.5 or later.";
        return $"{name} signatures cannot be verified yet (supported: ML-DSA).";
#else
        return $"{name} signatures can only be verified with the .NET 10 build of miPDFlib.";
#endif
    }

    /// <summary>The diagnostic ID of the experimental API for signing with ML-DSA.</summary>
    public const string ExperimentalMLDsa = "MIPDF001";

    /// <summary>The OID of the ML-DSA key of a certificate (RFC 9881: the OID of the signature algorithm), null for other keys.</summary>
    public static string? MLDsaOid(X509Certificate2 certificate) =>
        certificate.PublicKey.Oid.Value is "2.16.840.1.101.3.4.3.17" or "2.16.840.1.101.3.4.3.18" or "2.16.840.1.101.3.4.3.19"
            ? certificate.PublicKey.Oid.Value : null;

    /// <summary>The size of an ML-DSA signature in bytes (FIPS 204), 0 for other algorithms.</summary>
    public static int MLDsaSignatureSize(string? oid) => oid switch
    {
        "2.16.840.1.101.3.4.3.17" => 2420,
        "2.16.840.1.101.3.4.3.18" => 3309,
        "2.16.840.1.101.3.4.3.19" => 4627,
        _ => 0,
    };

#if NET10_0_OR_GREATER
    /// <summary>The ML-DSA parameter set of a pure ML-DSA signature algorithm, null for other algorithms.</summary>
    private static MLDsaAlgorithm? MLDsaParameters(string? oid) => oid switch
    {
        "2.16.840.1.101.3.4.3.17" => MLDsaAlgorithm.MLDsa44,
        "2.16.840.1.101.3.4.3.18" => MLDsaAlgorithm.MLDsa65,
        "2.16.840.1.101.3.4.3.19" => MLDsaAlgorithm.MLDsa87,
        _ => null,
    };

    /// <summary>The OID of an ML-DSA parameter set (RFC 9881), null for unknown ones.</summary>
    public static string? MLDsaOid(MLDsaAlgorithm algorithm) =>
        algorithm.Name == MLDsaAlgorithm.MLDsa44.Name ? "2.16.840.1.101.3.4.3.17"
        : algorithm.Name == MLDsaAlgorithm.MLDsa65.Name ? "2.16.840.1.101.3.4.3.18"
        : algorithm.Name == MLDsaAlgorithm.MLDsa87.Name ? "2.16.840.1.101.3.4.3.19"
        : null;
#endif

    /// <summary>
    /// Verifies a post-quantum signature over <paramref name="data"/> (pure ML-DSA with an empty context, RFC 9881 and
    /// RFC 9882) with the public key of <paramref name="signer"/>. Null if <paramref name="oid"/> is not a post-quantum
    /// algorithm.
    /// </summary>
    /// <exception cref="CryptographicException">The algorithm cannot be verified here, or does not match the key.</exception>
    public static bool? VerifyPostQuantum(X509Certificate2 signer, string oid, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (!IsPostQuantum(SignatureName(oid).Name)) return null;
        if (PostQuantumUnsupported(oid) is { } reason) throw new SignatureCheckException(SignatureFailure.Unsupported, reason);
#if NET10_0_OR_GREATER
        // the raw public key (RFC 9881) – the import of certificates and SubjectPublicKeyInfo is still experimental in .NET 10
        if (signer.PublicKey.Oid.Value != oid) throw new CryptographicException("The certificate has no key for this ML-DSA parameter set.");
        using var key = MLDsa.ImportMLDsaPublicKey(MLDsaParameters(oid)!, signer.PublicKey.EncodedKeyValue.RawData);
        return key.VerifyData(data, signature);
#else
        throw new CryptographicException("Post-quantum signatures cannot be verified.");
#endif
    }

    /// <summary>The kind and size in bits of the public key of a certificate; null where it cannot be read.</summary>
    public static (string Kind, int Bits)? Key(X509Certificate2? certificate)
    {
        if (certificate == null) return null;
        try
        {
            // by the algorithm of the key: Mono throws when asked for a key of another kind
            if (PublicKeys.IsRsa(certificate))
                using (var rsa = certificate.GetRSAPublicKey()) return rsa != null ? ("RSA", rsa.KeySize) : null;
            if (PublicKeys.IsEcdsa(certificate)) return PublicKeys.EcKeySize(certificate) is { } bits ? ("EC", bits) : null;
#if NETSTANDARD2_0
            if (certificate.PublicKey.Oid.Value == PublicKeys.OidDsa) return ("DSA", certificate.PublicKey.Key.KeySize);
#else
            using (var dsa = certificate.GetDSAPublicKey()) if (dsa != null) return ("DSA", dsa.KeySize);
#endif
        }
        catch (CryptographicException) { }
        catch (Exception ex) when (PublicKeys.Lacks(ex)) { }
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
    public static IEnumerable<string?> Digests(SignerInfoFields signerInfo) =>
        [DigestName(signerInfo.DigestAlgorithm), SignatureName(signerInfo.SignatureAlgorithmOid).Digest];
}
