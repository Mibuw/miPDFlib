using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// The overall result of validating a signature or document time-stamp
/// (<see cref="SignatureValidationResult.Verdict"/>), with the main indications of ETSI EN 319 102-1: TOTAL-PASSED,
/// TOTAL-FAILED and INDETERMINATE. <see cref="SignatureValidationResult.VerdictReason"/> says why a signature did not
/// pass.
/// </summary>
public enum SignatureVerdict
{
    /// <summary>
    /// INDETERMINATE: the signature is not known to be invalid, but not every check could be completed – for example,
    /// the certificate chain was not checked or does not lead to a trusted certificate, the revocation status is not
    /// known, or a certificate was revoked or has expired and no trusted time-stamp proves that the signature is older.
    /// Also the value of results that were not created by <see cref="PdfSignatureValidator"/>.
    /// </summary>
    Indeterminate,

    /// <summary>
    /// TOTAL-PASSED: the signature is intact; the document was not changed afterwards in a way the signature does not
    /// permit; the certificate chain leads to a trusted certificate; no certificate of the chain was revoked or had
    /// expired at the time the signature provably existed, and the revocation status of the chain is known; and no
    /// weak algorithm is used.
    /// </summary>
    Passed,

    /// <summary>
    /// TOTAL-FAILED: the signature is invalid – it cannot be read, the signed bytes or the signature value do not match,
    /// the document was changed afterwards in a way the signature does not permit, the signature existed before its
    /// certificate became valid, or a content time-stamp proves that it was made after its certificate was revoked or
    /// had expired.
    /// </summary>
    Failed,
}

/// <summary>
/// Why a signature did not pass (<see cref="SignatureValidationResult.VerdictReason"/>); the corresponding
/// sub-indication of ETSI EN 319 102-1 is named where there is one. The first reason found is reported: a reason that
/// makes the signature fail comes before the others.
/// </summary>
public enum SignatureVerdictReason
{
    /// <summary>The signature passed (or the result was not created by <see cref="PdfSignatureValidator"/>).</summary>
    None,

    /// <summary>
    /// Failed: the signature cannot be read, or its byte range does not cover the file without the signature value
    /// exactly (FORMAT_FAILURE).
    /// </summary>
    FormatFailure,

    /// <summary>
    /// Failed: the signed bytes were changed or the signature value is invalid (HASH_FAILURE, SIG_CRYPTO_FAILURE).
    /// </summary>
    IntegrityFailure,

    /// <summary>
    /// Failed: the document was changed after signing in a way the signature does not permit
    /// (<see cref="SignatureValidationResult.HasDisallowedChanges"/>). Adobe Acrobat reports such a signature as invalid;
    /// ETSI EN 319 102-1 has no sub-indication of its own for it.
    /// </summary>
    DisallowedChanges,

    /// <summary>
    /// Failed: the signature existed before the signer certificate became valid (NOT_YET_VALID). Only with
    /// <see cref="SignatureValidationOptions.CheckCertificateChain"/>.
    /// </summary>
    CertificateNotYetValid,

    /// <summary>
    /// Indeterminate: the signature uses an algorithm that cannot be verified here, for example ML-DSA with the .NET 8
    /// build of miPDFlib.
    /// </summary>
    AlgorithmNotSupported,

    /// <summary>Indeterminate: the signature does not contain its signer certificate (NO_SIGNING_CERTIFICATE_FOUND).</summary>
    SignerCertificateNotFound,

    /// <summary>
    /// Indeterminate: the certificate chain was not checked, because
    /// <see cref="SignatureValidationOptions.CheckCertificateChain"/> is off. Whoever made the certificate is unknown.
    /// </summary>
    ChainNotChecked,

    /// <summary>
    /// Indeterminate: the certificate chain does not lead to a trusted certificate – the system trust store or
    /// <see cref="SignatureValidationOptions.TrustedRoots"/> (NO_CERTIFICATE_CHAIN_FOUND).
    /// </summary>
    CertificateNotTrusted,

    /// <summary>
    /// Indeterminate: the certificate chain is invalid for another reason, for example a certificate that is not meant
    /// for its use, such as a time-stamping authority without the time-stamping purpose
    /// (CERTIFICATE_CHAIN_GENERAL_FAILURE, CHAIN_CONSTRAINTS_FAILURE).
    /// </summary>
    CertificateChainInvalid,

    /// <summary>
    /// Indeterminate: the signer certificate or a CA certificate of its chain was revoked before the time the signature
    /// provably existed – the time of a trusted time-stamp, otherwise the time of validation – so it cannot be shown
    /// that the signature was made before the revocation (REVOKED_NO_POE, REVOKED_CA_NO_POE). Failed if a trusted
    /// content time-stamp (<see cref="SignatureValidationResult.ContentTimestampTime"/>) after the revocation of the
    /// signer certificate proves that the signature was made afterwards (REVOKED).
    /// </summary>
    CertificateRevoked,

    /// <summary>
    /// Indeterminate: a certificate of the chain had expired at the time the signature provably existed – the time of a
    /// trusted time-stamp, otherwise the time of validation (OUT_OF_BOUNDS_NO_POE). Failed if a trusted content
    /// time-stamp (<see cref="SignatureValidationResult.ContentTimestampTime"/>) after the expiry of the signer
    /// certificate proves that the signature was made afterwards (EXPIRED).
    /// </summary>
    CertificateExpired,

    /// <summary>
    /// Indeterminate: the revocation status of the certificate chain is not known (TRY_LATER). The document has no
    /// current revocation data for it – OCSP responses or CRLs that cover the time the signature provably existed –
    /// and <see cref="SignatureValidationOptions.RevocationMode"/> did not obtain it either. Documents without
    /// validation data need <see cref="X509RevocationMode.Online"/> to pass.
    /// </summary>
    RevocationUnknown,

    /// <summary>
    /// Indeterminate: the content time-stamp (<see cref="SignatureValidationResult.ContentTimestampTime"/>) is later
    /// than the trusted time-stamp that proves when the signature existed – the signature cannot be older than the
    /// content it signs (TIMESTAMP_ORDER_FAILURE).
    /// </summary>
    TimestampOrderFailure,

    /// <summary>
    /// Indeterminate: the signature or its time-stamp uses an algorithm that is no longer secure
    /// (<see cref="SignatureValidationResult.HasWeakAlgorithm"/>; CRYPTO_CONSTRAINTS_FAILURE_NO_POE). When the
    /// algorithm became weak is not taken into account.
    /// </summary>
    WeakAlgorithm,
}

/// <summary>Why the signature itself (not its time-stamp) could not be verified.</summary>
internal enum SignatureFailure
{
    Format,
    Integrity,
    Unsupported,
    NoSignerCertificate,
}

/// <summary>A failed signature check that says what kind of failure it is.</summary>
internal sealed class SignatureCheckException(SignatureFailure failure, string message) : CryptographicException(message)
{
    public SignatureFailure Failure { get; } = failure;
}

/// <summary>Derives the verdict of a result from its checks.</summary>
internal static class SignatureVerdictRules
{
    public static (SignatureVerdict Verdict, SignatureVerdictReason Reason) Decide(SignatureValidationResult result, SignatureValidationOptions options)
    {
        const SignatureVerdict failed = SignatureVerdict.Failed, indeterminate = SignatureVerdict.Indeterminate;
        switch (result.Failure)
        {
            case SignatureFailure.Format: return (failed, SignatureVerdictReason.FormatFailure);
            case SignatureFailure.Integrity: return (failed, SignatureVerdictReason.IntegrityFailure);
            case SignatureFailure.Unsupported: return (indeterminate, SignatureVerdictReason.AlgorithmNotSupported);
            case SignatureFailure.NoSignerCertificate: return (indeterminate, SignatureVerdictReason.SignerCertificateNotFound);
        }
        if (result.SignerCertificate is not { } signer) return (indeterminate, SignatureVerdictReason.SignerCertificateNotFound);
        if (result.HasDisallowedChanges) return (failed, SignatureVerdictReason.DisallowedChanges);
        if (result.ChainProblem == SignatureVerdictReason.CertificateNotYetValid) return (failed, SignatureVerdictReason.CertificateNotYetValid);
        // ETSI EN 319 102-1, 5.2.6.4: a trusted content time-stamp after the revocation or the expiry of the signer
        // certificate proves that the signature was made afterwards
        if (result.IsContentTimestampTrusted == true && result.ContentTimestampTime is { } existed)
        {
            if (result.SignerRevokedAt is { } revoked && existed > revoked) return (failed, SignatureVerdictReason.CertificateRevoked);
            if (existed.UtcDateTime > signer.NotAfter.ToUniversalTime()) return (failed, SignatureVerdictReason.CertificateExpired);
        }
        if (result.Revocation == RevocationStatus.Revoked) return (indeterminate, SignatureVerdictReason.CertificateRevoked);
        if (!options.CheckCertificateChain) return (indeterminate, SignatureVerdictReason.ChainNotChecked);
        if (result.ChainProblem is { } problem) return (indeterminate, problem);
        if (result.TimestampOrderFailure) return (indeterminate, SignatureVerdictReason.TimestampOrderFailure);
        if (!IsRevocationKnown(result, signer, options)) return (indeterminate, SignatureVerdictReason.RevocationUnknown);
        if (result.HasWeakAlgorithm) return (indeterminate, SignatureVerdictReason.WeakAlgorithm);
        return (SignatureVerdict.Passed, SignatureVerdictReason.None);
    }

    /// <summary>
    /// The revocation status of the chain is known: checked with the revocation mode, taken from revocation data of the
    /// document that cover the time of validation (ETSI EN 319 102-1, 5.2.5: issued at or after that time, or valid
    /// until after it), or not needed because the signer certificate itself is trusted.
    /// </summary>
    private static bool IsRevocationKnown(SignatureValidationResult result, X509Certificate2 signer, SignatureValidationOptions options) =>
        result.RevocationChecked
        || RevocationInfo.IsSelfSigned(signer)
        || options.TrustedRoots.Cast<X509Certificate2>().Any(anchor => anchor.RawData.AsSpan().SequenceEqual(signer.RawData))
        || result.Revocation == RevocationStatus.Good && result.RevocationDetails.All(d => d.CoversValidationTime);
}
