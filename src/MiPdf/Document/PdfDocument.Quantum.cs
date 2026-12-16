using System.Security.Cryptography.X509Certificates;
using MiPdf.Objects;
using MiPdf.Security;
using MiPdf.Signatures;
using Cipher = MiPdf.Security.StandardSecurityHandler.Cipher;

namespace MiPdf;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Lists the cryptography of the document that a cryptographically relevant quantum computer could break – a first
    /// step of a migration to post-quantum cryptography (inventory). Empty if nothing is affected:
    /// <list type="bullet">
    /// <item>signatures and document time-stamps with RSA, DSA, ECDSA or EdDSA, also in their time-stamps, that no later
    /// document time-stamp with ML-DSA or SLH-DSA covers
    /// (<see cref="SignatureValidationResult.HasQuantumVulnerableAlgorithm"/>,
    /// <see cref="SignatureValidationResult.IsProtectedByQuantumSafeTimestamp"/>);</item>
    /// <item>encryption for certificates (RSA key transport, ECDH key agreement): a copy of the file can be decrypted
    /// once the key can be broken ("harvest now, decrypt later");</item>
    /// <item>encryption with AES-128, whose effective key length a quantum computer halves, and with RC4, which is
    /// insecure already. Password encryption with AES-256 is not affected.</item>
    /// </list>
    /// Signatures are those of the file the document was opened from, the encryption is the one it is saved with.
    /// </summary>
    /// <param name="options">Validation options for the signatures; with
    /// <see cref="SignatureValidationOptions.CheckCertificateChain"/>, only time-stamps of trusted authorities protect.</param>
    public IReadOnlyList<string> CheckQuantumSafety(SignatureValidationOptions? options = null)
    {
        var findings = new List<string>();
        foreach (var result in PdfSignatureValidator.Validate(this, options))
        {
            if (!result.HasQuantumVulnerableAlgorithm || result.IsProtectedByQuantumSafeTimestamp) continue;
            string what = result.IsDocumentTimestamp ? "Document time-stamp" : "Signature";
            string uses = SignatureAlgorithms.IsQuantumVulnerable(result.SignatureAlgorithm)
                ? $"uses {result.SignatureAlgorithm}"
                : $"has a time-stamp with {KeyAlgorithm(result.TimestampSigner) ?? "a quantum-vulnerable algorithm"}";
            findings.Add($"{what} '{result.FieldName}' {uses}, which a quantum computer could break to forge it; a later document " +
                "time-stamp with ML-DSA or SLH-DSA preserves it (as PAdES B-LTA does).");
        }

        if (IsEncrypted && _security != null)
        {
            if (IsCertificateEncrypted && Trailer.GetDictionary(PdfName.Encrypt) is { } encrypt && PublicKeySecurity.RecipientKeyKinds(encrypt) is { Count: > 0 } kinds)
                findings.Add($"The document is encrypted for certificates with {string.Join(" and ", kinds)}: a quantum computer could " +
                    "recover the file key from a copy of the file and decrypt it later (\"harvest now, decrypt later\"). Encryption with a " +
                    "password and AES-256 is not affected.");
            var filters = _security.Filters;
            var ciphers = new[] { filters.Streams, filters.Strings, filters.EmbeddedFiles };
            if (ciphers.Contains(Cipher.Rc4))
                findings.Add("The document is encrypted with RC4, which is insecure even without a quantum computer; use AES-256.");
            else if (ciphers.Contains(Cipher.Aes128))
                findings.Add("The document is encrypted with AES-128: a quantum computer halves its effective key length (Grover's " +
                    "algorithm); AES-256 is recommended for long-term confidentiality.");
        }
        return findings;
    }

    private static string? KeyAlgorithm(X509Certificate2? certificate) => certificate?.PublicKey.Oid.Value switch
    {
        "1.2.840.113549.1.1.1" or "1.2.840.113549.1.1.10" => "RSA",
        "1.2.840.10045.2.1" => "ECDSA",
        "1.2.840.10040.4.1" => "DSA",
        "1.3.101.112" => "Ed25519",
        "1.3.101.113" => "Ed448",
        _ => null,
    };
}
