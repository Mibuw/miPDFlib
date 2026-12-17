using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Forms;
using MiPdf.IO;
using MiPdf.Objects;

namespace MiPdf.Signatures;

/// <summary>Result of verifying one signature.</summary>
public sealed class SignatureValidationResult
{
    /// <summary>Fully qualified name of the signature field.</summary>
    public required string FieldName { get; init; }

    /// <summary>"ETSI.CAdES.detached", "adbe.pkcs7.detached", "ETSI.RFC3161", ...</summary>
    public required string SubFilter { get; init; }

    /// <summary>True for a document time-stamp (/SubFilter ETSI.RFC3161) rather than a signature.</summary>
    public bool IsDocumentTimestamp => SubFilter == "ETSI.RFC3161";

    /// <summary>
    /// The overall result: <see cref="SignatureVerdict.Passed"/> only if every check passed – the signature is intact,
    /// the document was not changed afterwards in a way the signature does not permit, the certificate chain leads to a
    /// trusted certificate, no certificate was revoked or had expired, the revocation status is known and no weak
    /// algorithm is used. <see cref="SignatureVerdict.Failed"/> if the signature is proven invalid,
    /// <see cref="SignatureVerdict.Indeterminate"/> otherwise; <see cref="VerdictReason"/> says why. It follows the
    /// validation of ETSI EN 319 102-1 (see the guide for the differences): this is what to check before relying on a
    /// signature, rather than <see cref="IsIntegrityValid"/> alone.
    /// </summary>
    public SignatureVerdict Verdict { get; internal set; }

    /// <summary>Why the signature did not pass (<see cref="Verdict"/>); <see cref="SignatureVerdictReason.None"/> if it passed.</summary>
    public SignatureVerdictReason VerdictReason { get; internal set; }

    /// <summary>
    /// The signed bytes are unchanged and the cryptographic signature is valid. Also false if a time-stamp of the
    /// signature is invalid; <see cref="Verdict"/> does not use such a time-stamp, but does not fail the signature
    /// because of it (ETSI EN 319 102-1, 5.5.4).
    /// </summary>
    public bool IsIntegrityValid { get; init; }

    /// <summary>Why the signature itself could not be verified; null if it is intact.</summary>
    internal SignatureFailure? Failure { get; init; }

    /// <summary>Why the certificate chain is not trusted (<see cref="IsCertificateTrusted"/>); null if it is or was not checked.</summary>
    internal SignatureVerdictReason? ChainProblem { get; set; }

    /// <summary>The chain check also checked the revocation status (<see cref="SignatureValidationOptions.RevocationMode"/>).</summary>
    internal bool RevocationChecked { get; set; }

    /// <summary>The signature covers the complete file (no later incremental updates).</summary>
    public bool CoversWholeDocument { get; init; }

    /// <summary>Number of bytes covered (= length of the signed revision).</summary>
    public long SignedRevisionLength { get; init; }

    /// <summary>The certificate of the signer (for document time-stamps: of the time-stamping authority); null if it could not be determined.</summary>
    public X509Certificate2? SignerCertificate { get; init; }

    /// <summary>The /Name of the signature dictionary, otherwise the common name of the <see cref="SignerCertificate"/>.</summary>
    public string? SignerName { get; init; }

    /// <summary>
    /// Claimed signing time (/M or CMS signing-time). It is a statement of the signer and is not used to check the
    /// certificate (see <see cref="ValidationTime"/>).
    /// </summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>
    /// Time from a cryptographically verified signature or document time-stamp. Whether its authority is trusted is
    /// checked with <see cref="SignatureValidationOptions.CheckCertificateChain"/> (<see cref="IsTimestampTrusted"/>).
    /// </summary>
    public DateTimeOffset? TimestampTime { get; init; }

    /// <summary>True if a verified time-stamp is present (<see cref="TimestampTime"/> is set).</summary>
    public bool HasTimestamp => TimestampTime.HasValue;

    /// <summary>
    /// Result of building the certificate chain at <see cref="ValidationTime"/> (null if not checked). For document
    /// time-stamps: the chain of the time-stamping authority, which must be meant for time-stamping.
    /// </summary>
    public bool? IsCertificateTrusted { get => _trusted; init => _trusted = value; }

    private bool? _trusted;

    /// <summary>
    /// True if the time-stamp (<see cref="TimestampTime"/>) comes from a trusted time-stamping authority: its
    /// certificate chains to the trust anchors at <see cref="ValidationTime"/> and is meant for time-stamping. Only a
    /// trusted time-stamp proves when the signature was made, and counts for <see cref="Level"/>. Null if there is no
    /// time-stamp or the chain is not checked.
    /// </summary>
    public bool? IsTimestampTrusted { get; internal set; }

    /// <summary>
    /// Time of a verified content time-stamp: a time-stamp of the signed content that the signer included before signing
    /// (signed attribute content-time-stamp). The content existed at that time, so the signature was made after it. A
    /// content time-stamp of a trusted authority (<see cref="IsContentTimestampTrusted"/>) after the revocation or
    /// expiry of the signer certificate proves that the signature was made afterwards: it fails (<see cref="Verdict"/>).
    /// </summary>
    public DateTimeOffset? ContentTimestampTime { get; init; }

    /// <summary>
    /// True if the content time-stamp (<see cref="ContentTimestampTime"/>) comes from a trusted time-stamping authority:
    /// its certificate chains to the trust anchors at <see cref="ValidationTime"/> and is meant for time-stamping. Null if
    /// there is no content time-stamp or the chain is not checked.
    /// </summary>
    public bool? IsContentTimestampTrusted { get; internal set; }

    /// <summary>
    /// The time the signature provably existed (<see cref="ValidationTime"/>) lies before its content time-stamp
    /// (<see cref="ContentTimestampTime"/>): the time-stamps contradict each other.
    /// </summary>
    internal bool TimestampOrderFailure { get; set; }

    /// <summary>When the signer certificate was revoked, as far as the revocation data that were checked say.</summary>
    internal DateTimeOffset? SignerRevokedAt { get; set; }

    /// <summary>The authority of the content time-stamp and the certificates of its token.</summary>
    internal X509Certificate2? ContentTimestampSigner { get; init; }

    internal X509Certificate2Collection? ContentTimestampCertificates { get; init; }

    /// <summary>
    /// The time at which the certificate chain was checked (null if not checked): the time of a trusted time-stamp
    /// that proves the signature existed then – its own time-stamp or a later document time-stamp – otherwise the time
    /// of validation. The claimed <see cref="SigningTime"/> is never used: a certificate that has expired since is
    /// trusted only if a trusted time-stamp proves that the signature is older.
    /// </summary>
    public DateTimeOffset? ValidationTime { get; internal set; }

    /// <summary>The /Reason entry of the signature dictionary, or null.</summary>
    public string? Reason { get; init; }

    /// <summary>The /Location entry of the signature dictionary, or null.</summary>
    public string? Location { get; init; }

    /// <summary>DocMDP level of a certification signature, null for approval signatures.</summary>
    public CertificationLevel? CertificationLevel { get; init; }

    /// <summary>Form fields locked by this signature (FieldMDP), null if it locks none.</summary>
    public PdfFieldLock? FieldLock { get; init; }

    /// <summary>
    /// Locked fields (<see cref="FieldLock"/>) whose value was changed or that were removed after signing. Validators
    /// such as Adobe Acrobat treat such a signature as invalid even though <see cref="IsIntegrityValid"/> is true.
    /// </summary>
    public IReadOnlyList<string> ModifiedLockedFields { get; internal set; } = Array.Empty<string>();

    /// <summary>
    /// The changes made in the incremental updates after this signature (empty if it covers the whole document), each
    /// with its kind and whether it is permitted by the certification level (DocMDP) – see
    /// <see cref="DocumentChange.IsPermitted"/>. The signed bytes stay intact (<see cref="IsIntegrityValid"/>); this
    /// tells whether the later changes are acceptable.
    /// </summary>
    public IReadOnlyList<DocumentChange> ChangesAfterSigning { get; internal set; } = Array.Empty<DocumentChange>();

    /// <summary>
    /// True if a change after signing is not permitted (<see cref="ChangesAfterSigning"/>) or a locked field was
    /// modified (<see cref="ModifiedLockedFields"/>). Validators such as Adobe Acrobat and EU DSS then report the
    /// signature as invalid or the document as modified.
    /// </summary>
    public bool HasDisallowedChanges => ModifiedLockedFields.Count > 0 || ChangesAfterSigning.Any(c => !c.IsPermitted);

    /// <summary>
    /// The digest algorithm of the signature, e.g. "SHA-256" (for a document time-stamp: of the time-stamped digest);
    /// null if the signature could not be read.
    /// </summary>
    public string? DigestAlgorithm { get; init; }

    /// <summary>
    /// The signature algorithm: "RSA", "RSASSA-PSS", "ECDSA", "DSA", "Ed25519", the post-quantum "ML-DSA-44", "ML-DSA-65",
    /// "ML-DSA-87" or an SLH-DSA parameter set such as "SLH-DSA-SHA2-128s", ...; null if the signature could not be read.
    /// </summary>
    public string? SignatureAlgorithm { get; init; }

    /// <summary>
    /// The size in bits of the public key of the <see cref="SignerCertificate"/>; null if unknown and for ML-DSA and
    /// SLH-DSA, whose parameter set is part of <see cref="SignatureAlgorithm"/>.
    /// </summary>
    public int? KeySize { get; init; }

    /// <summary>
    /// True if the signature or its time-stamp uses RSA, DSA, ECDSA or EdDSA: a cryptographically relevant quantum
    /// computer could break these algorithms (Shor's algorithm), and then forge such a signature. The signature keeps
    /// its value if a document time-stamp with a post-quantum algorithm covers it before
    /// (<see cref="IsProtectedByQuantumSafeTimestamp"/>). False for ML-DSA and SLH-DSA (FIPS 204 and 205).
    /// </summary>
    public bool HasQuantumVulnerableAlgorithm { get; init; }

    /// <summary>
    /// True if a later, intact document time-stamp with a post-quantum algorithm (ML-DSA or SLH-DSA) covers this
    /// signature – with <see cref="SignatureValidationOptions.CheckCertificateChain"/>, only one of a trusted authority.
    /// It proves that the signature existed before quantum computers could forge it, like the archive time-stamps of
    /// PAdES B-LTA preserve signatures whose algorithms become weak.
    /// </summary>
    public bool IsProtectedByQuantumSafeTimestamp { get; internal set; }

    /// <summary>
    /// True if the signature or its time-stamp uses an algorithm that is no longer secure for signatures: the digest
    /// SHA-1 or MD5, an RSA or DSA key under 2048 bits, or an elliptic curve key under 256 bits (ETSI TS 119 312,
    /// BSI TR-02102-1). <see cref="Errors"/> says which. The signature can still be intact
    /// (<see cref="IsIntegrityValid"/>), but a forger may have been able to make it.
    /// </summary>
    public bool HasWeakAlgorithm { get; init; }

    /// <summary>
    /// Problems found during verification (invalid byte range, digest mismatch, invalid time-stamp, untrusted chain,
    /// weak algorithms, ...).
    /// </summary>
    public IReadOnlyList<string> Errors { get => _errors; init => _errors = LogText.Escape(value); }

    private IReadOnlyList<string> _errors = Array.Empty<string>();

    internal void AddErrors(IEnumerable<string> errors) => _errors = _errors.Concat(LogText.Escape(errors)).ToList();

    /// <summary>
    /// What the validation accepted but other validators may judge differently; it changes neither
    /// <see cref="IsIntegrityValid"/> nor <see cref="Verdict"/>. A time-stamp token whose content is not in an OCTET
    /// STRING (encoded as PKCS #7 did, as SignedCms of .NET Framework still writes it, instead of as RFC 5652 requires)
    /// is used, as .NET reads it, but other validators, such as EU DSS, leave such a time-stamp out and see a lower
    /// PAdES level. Empty if there is nothing to note.
    /// </summary>
    public IReadOnlyList<string> Warnings { get => _warnings; init => _warnings = LogText.Escape(value); }

    private IReadOnlyList<string> _warnings = Array.Empty<string>();

    internal void SetTrusted(bool trusted) => _trusted = trusted;

    /// <summary>The authority of the signature time-stamp and the certificates of the time-stamp token.</summary>
    internal X509Certificate2? TimestampSigner { get; init; }

    internal X509Certificate2Collection? TimestampCertificates { get; init; }

    /// <summary>The signature dictionary (/V), e.g. to read application-specific entries.</summary>
    public PdfDictionary? SignatureDictionary { get; init; }

    /// <summary>Returns a text entry of the signature dictionary (e.g. a custom "/Biometrics" entry), or null.</summary>
    public string? GetSignatureDictionaryText(string key) => SignatureDictionary?.GetText(PdfName.Get(key));

    /// <summary>The DER-encoded signature container (CMS SignedData or time-stamp token).</summary>
    public byte[]? Cms { get; init; }

    /// <summary>Certificates embedded in the signature container.</summary>
    public IReadOnlyList<X509Certificate2> Certificates { get; init; } = Array.Empty<X509Certificate2>();

    /// <summary>
    /// PAdES level, derived from the time-stamp, the Document Security Store and later document time-stamps
    /// (null for document time-stamps).
    /// </summary>
    public PadesLevel? Level { get; internal set; }

    /// <summary>
    /// Revocation status of the signer's certificate chain at the time of signing, evaluated from the OCSP responses
    /// and CRLs stored in the document (DSS) or in the signature (adbe-revocationInfoArchival); null if the document
    /// contains no revocation data. For document time-stamps this is the chain of the time-stamping authority. The
    /// time of signing is the verified signature time-stamp, otherwise the earliest later document time-stamp,
    /// otherwise the time of validation – the claimed signing time is not trusted. Details per certificate:
    /// <see cref="RevocationDetails"/>.
    /// </summary>
    public RevocationStatus? Revocation { get; internal set; }

    /// <summary>Revocation status per certificate of the chain (signer first; roots are not checked).</summary>
    public IReadOnlyList<CertificateRevocation> RevocationDetails { get; internal set; } = Array.Empty<CertificateRevocation>();

    /// <summary>Returns the DER value of a signed CMS attribute (e.g. biometric data), or null.</summary>
    public byte[]? GetSignedAttribute(string oid) => Cms == null || IsDocumentTimestamp ? null : CmsUtil.GetSignedAttribute(Cms, oid);

    /// <summary>Returns the DER value of an unsigned CMS attribute, or null.</summary>
    public byte[]? GetUnsignedAttribute(string oid) => Cms == null || IsDocumentTimestamp ? null : CmsUtil.GetUnsignedAttribute(Cms, oid);

    /// <summary>
    /// Returns a one-line summary (field, verdict and its reason, signer, coverage, time-stamp, errors and warnings),
    /// for logging; control characters from the document are written as <c>\uXXXX</c>.
    /// </summary>
    public override string ToString() => LogText.Escape(
        $"{FieldName}: {Verdict.ToString().ToUpperInvariant()}{(VerdictReason == SignatureVerdictReason.None ? "" : $" ({VerdictReason})")}" +
        $", signer={SignerName}, whole document={CoversWholeDocument}" +
        (HasTimestamp ? $", timestamp={TimestampTime:O}" : "") + (Errors.Count > 0 ? " – " + string.Join("; ", Errors) : "") +
        (Warnings.Count > 0 ? " – warnings: " + string.Join("; ", Warnings) : ""));
}

/// <summary>Options for <see cref="PdfSignatureValidator"/>.</summary>
public sealed class SignatureValidationOptions
{
    /// <summary>Build and check the certificate chain against the system trust store.</summary>
    public bool CheckCertificateChain { get; set; }

    /// <summary>
    /// Revocation checking of the certificate chain (default: none). <see cref="X509RevocationMode.Online"/> fetches
    /// OCSP responses and CRLs – and issuer certificates that the document lacks – through
    /// <see cref="RevocationSource"/>, which by default reaches public internet addresses only: the URLs come from the
    /// certificates of the document; where no responder answers, the validation data stored in the document count (a
    /// revocation they show, and a good status if they cover the time of validation).
    /// <see cref="X509RevocationMode.Offline"/> uses what the operating system has cached. The operating system itself
    /// never downloads anything for a certificate of a document.
    /// </summary>
    public X509RevocationMode RevocationMode { get; set; } = X509RevocationMode.NoCheck;

    /// <summary>
    /// Where <see cref="X509RevocationMode.Online"/> fetches OCSP responses, CRLs and missing issuer certificates.
    /// Default: an <see cref="HttpRevocationSource"/> that connects to public internet addresses only; set one with
    /// <see cref="HttpRevocationSource.AllowPrivateNetworks"/> or <see cref="HttpRevocationSource.AllowedHosts"/> for an
    /// internal CA.
    /// </summary>
    public IRevocationSource? RevocationSource { get; set; }

    /// <summary>
    /// Trusted certificates (custom trust store; the system store is then not used). Besides root certificates, these
    /// can be CA certificates that are not self-signed, such as the trust anchors of EU trusted lists.
    /// </summary>
    public X509Certificate2Collection TrustedRoots { get; } = new();
}

/// <summary>Verifies the digital signatures of a document.</summary>
public static class PdfSignatureValidator
{
    /// <summary>
    /// Verifies all signatures and document time-stamps of a PDF file. Returns one result per signed signature field
    /// (unsigned fields are skipped); the list is empty if the document has no signatures.
    /// </summary>
    /// <param name="pdf">The complete PDF file.</param>
    /// <param name="options">Validation options (default: no certificate chain check).</param>
    /// <param name="password">Password for encrypted documents.</param>
    public static IReadOnlyList<SignatureValidationResult> Validate(byte[] pdf, SignatureValidationOptions? options = null, string? password = null)
    {
        using var document = PdfDocument.Open(pdf, password);
        return Validate(document, options, password);
    }

    /// <summary>
    /// Verifies all signatures and document time-stamps of a PDF file. The file is read on demand and the signed byte
    /// ranges are hashed from it, so files of any size (also larger than 2 GB) are validated with little memory.
    /// </summary>
    /// <param name="path">The PDF file.</param>
    /// <param name="options">Validation options (default: no certificate chain check).</param>
    /// <param name="password">Password for encrypted documents.</param>
    public static IReadOnlyList<SignatureValidationResult> Validate(string path, SignatureValidationOptions? options = null, string? password = null)
    {
        using var document = PdfDocument.Open(path, new PdfOpenOptions { Password = password, ReadFromFile = true });
        return Validate(document, options, password);
    }

    /// <summary>
    /// Verifies all signatures and document time-stamps of an opened document against the file it was opened from
    /// (unsaved changes are not considered). Returns one result per signed signature field.
    /// </summary>
    public static IReadOnlyList<SignatureValidationResult> Validate(PdfDocument document, SignatureValidationOptions? options = null) =>
        Validate(document, options, document.OpenPassword);

    private static IReadOnlyList<SignatureValidationResult> Validate(PdfDocument document, SignatureValidationOptions? options, string? password)
    {
        try
        {
            return ValidateAll(document, options, password);
        }
        catch (Exception ex) when (PdfException.IsUnexpectedInputError(ex))
        {
            throw new PdfException("Signature validation failed (damaged document): " + ex.Message, ex);
        }
    }

    private static IReadOnlyList<SignatureValidationResult> ValidateAll(PdfDocument document, SignatureValidationOptions? options, string? password)
    {
        options ??= new SignatureValidationOptions();
        var results = new List<SignatureValidationResult>();
        var form = document.GetForm();
        if (form == null) return results;
        var file = document.Store.File;
        foreach (var field in form.Fields.OfType<PdfSignatureField>())
        {
            if (field.SignatureDictionary is not { } sig) continue;
            try
            {
                results.Add(Verify(field.FullName, sig, file));
            }
            catch (Exception ex) when (PdfException.IsUnexpectedInputError(ex) || ex is PdfException)
            {
                // a signature whose data cannot be read is invalid; the others are still evaluated
                results.Add(new SignatureValidationResult
                {
                    FieldName = field.FullName,
                    SubFilter = sig.GetName(PdfName.SubFilter)?.Value ?? "",
                    Errors = new List<string> { "The signature cannot be evaluated (damaged data): " + ex.Message },
                    Failure = SignatureFailure.Format,
                });
            }
        }
        AnalyzeChanges(results, file, password, document.OpenCertificate);
        var dss = document.Catalog.GetDictionary(PdfName.Get("DSS"));
        var dssCerts = new List<X509Certificate2>();
        foreach (var der in DssStreams(dss, "Certs"))
        {
            try
            {
                dssCerts.Add(CmsBuilder.LoadCertificate(der));
            }
            catch (CryptographicException)
            {
                // unreadable certificates are ignored
            }
        }
        var stored = StoredRevocationData(dss, results);
        if (options.CheckCertificateChain) CheckTrust(results, dssCerts, stored, options);

        bool validationData = dss?.GetArray(PdfName.Get("OCSPs")) is { Count: > 0 } || dss?.GetArray(PdfName.Get("CRLs")) is { Count: > 0 };
        foreach (var result in results.Where(r => !r.IsDocumentTimestamp))
        {
            bool laterTimestamp = LaterTimestamps(results, result, options).Any();
            result.Level = validationData && laterTimestamp ? PadesLevel.BLTA
                : validationData ? PadesLevel.BLT
                : OwnTimestamp(result, options) != null || laterTimestamp ? PadesLevel.BT
                : PadesLevel.BB;
        }
        foreach (var result in results)
            result.IsProtectedByQuantumSafeTimestamp = LaterTimestamps(results, result, options)
                .Any(r => SignatureAlgorithms.IsPostQuantum(r.SignatureAlgorithm) && !r.HasQuantumVulnerableAlgorithm);
        EvaluateRevocation(dssCerts, results, stored, options);
        foreach (var result in results) (result.Verdict, result.VerdictReason) = SignatureVerdictRules.Decide(result, options);
        return results;
    }

    private static List<byte[]> DssStreams(PdfDictionary? dss, string key) => dss?.GetArray(PdfName.Get(key))?.Select(o => o.Resolve())
        .OfType<PdfStream>().Take(EmbeddedRevocation.MaxItems).Select(s => s.GetBytes()).ToList() ?? new List<byte[]>();

    /// <summary>
    /// The valid document time-stamps after <paramref name="result"/>, which prove that it existed at their time – with
    /// the chain check, only those from a trusted authority.
    /// </summary>
    private static IEnumerable<SignatureValidationResult> LaterTimestamps(List<SignatureValidationResult> results, SignatureValidationResult result,
        SignatureValidationOptions options) =>
        results.Where(r => r.IsDocumentTimestamp && r.IsIntegrityValid && r.TimestampTime != null && r.SignedRevisionLength > result.SignedRevisionLength
            && (!options.CheckCertificateChain || r.IsCertificateTrusted == true));

    /// <summary>The time of the result's own time-stamp – with the chain check, only if its authority is trusted.</summary>
    private static DateTimeOffset? OwnTimestamp(SignatureValidationResult result, SignatureValidationOptions options) =>
        !options.CheckCertificateChain || result.IsTimestampTrusted == true ? result.TimestampTime : null;

    /// <summary>The OCSP responses and CRLs stored for a signature.</summary>
    private sealed record StoredRevocation(List<EmbeddedRevocation.Ocsp> Ocsps, List<EmbeddedRevocation.Crl> Crls)
    {
        public static readonly StoredRevocation None = new(new(), new());
    }

    /// <summary>
    /// The validation data stored for each signature: those in the DSS of the document, and for a signature also those
    /// in its signed attributes (adbe-revocationInfoArchival).
    /// </summary>
    private static Dictionary<SignatureValidationResult, StoredRevocation> StoredRevocationData(PdfDictionary? dss, List<SignatureValidationResult> results)
    {
        var dssOcsps = DssStreams(dss, "OCSPs").Select(EmbeddedRevocation.ParseOcsp).OfType<EmbeddedRevocation.Ocsp>().ToList();
        var dssCrls = DssStreams(dss, "CRLs").Select(EmbeddedRevocation.ParseCrl).OfType<EmbeddedRevocation.Crl>().ToList();
        var stored = new Dictionary<SignatureValidationResult, StoredRevocation>();
        foreach (var result in results.Where(r => r.SignerCertificate != null))
        {
            var ocsps = new List<EmbeddedRevocation.Ocsp>(dssOcsps);
            var crls = new List<EmbeddedRevocation.Crl>(dssCrls);
            if (result.GetSignedAttribute(EmbeddedRevocation.OidRevocationInfoArchival) is { } archival)
            {
                var crlData = new List<byte[]>();
                var ocspData = new List<byte[]>();
                EmbeddedRevocation.ParseRevocationInfoArchival(archival, crlData, ocspData);
                ocsps.AddRange(ocspData.Select(EmbeddedRevocation.ParseOcsp).OfType<EmbeddedRevocation.Ocsp>());
                crls.AddRange(crlData.Select(EmbeddedRevocation.ParseCrl).OfType<EmbeddedRevocation.Crl>());
            }
            stored[result] = new StoredRevocation(ocsps, crls);
        }
        return stored;
    }

    /// <summary>Sets <see cref="SignatureValidationResult.Revocation"/> from the stored validation data.</summary>
    private static void EvaluateRevocation(List<X509Certificate2> dssCerts, List<SignatureValidationResult> results,
        Dictionary<SignatureValidationResult, StoredRevocation> stored, SignatureValidationOptions options)
    {
        foreach (var result in results.Where(r => r.SignerCertificate != null))
        {
            var (ocsps, crls) = stored[result];
            if (ocsps.Count == 0 && crls.Count == 0) continue;
            var pool = result.Certificates.Concat(dssCerts).Concat(ocsps.SelectMany(o => o.Certificates))
                .Concat(options.TrustedRoots.Cast<X509Certificate2>()).ToList();
            var time = OwnTimestamp(result, options)
                ?? LaterTimestamps(results, result, options).Select(r => r.TimestampTime).Min()
                ?? DateTimeOffset.UtcNow;
            var (status, details) = EmbeddedRevocation.Evaluate(result.SignerCertificate!, pool, options.TrustedRoots.Cast<X509Certificate2>().ToList(), ocsps, crls, time);
            result.Revocation = status;
            result.RevocationDetails = details;
            if (RevocationTimeOf(result.SignerCertificate!, details) is { } revoked && !(result.SignerRevokedAt <= revoked))
                result.SignerRevokedAt = revoked;
        }
    }

    /// <summary>
    /// When <paramref name="certificate"/> was revoked according to <paramref name="details"/> – also a revocation after
    /// the time they were evaluated at; null if they show none.
    /// </summary>
    private static DateTimeOffset? RevocationTimeOf(X509Certificate2 certificate, IEnumerable<CertificateRevocation> details) =>
        details.FirstOrDefault(d => d.Certificate.RawData.AsSpan().SequenceEqual(certificate.RawData))?.RevocationTime;

    private static SignatureValidationResult Verify(string fieldName, PdfDictionary sig, PdfFileData file)
    {
        var errors = new List<string>();
        string subFilter = sig.GetName(PdfName.SubFilter)?.Value ?? "";
        var br = sig.GetArray(PdfName.ByteRange)?.Select(o => (o.Resolve() as PdfNumber)?.LongValue ?? -1).ToArray();
        var contents = CmsBuilder.TrimDer(sig.GetString(PdfName.Contents)?.Bytes ?? Array.Empty<byte>());
        DateTimeOffset? claimed = PdfDate.Parse(sig.GetText(PdfName.M));
        CertificationLevel? certification = null;
        PdfFieldLock? fieldLock = null;
        if (sig.GetArray(PdfName.Get("Reference")) is { } refs)
            foreach (var r in refs.Select(o => o.Resolve()).OfType<PdfDictionary>())
                switch (r.GetName(PdfName.Get("TransformMethod"))?.Value)
                {
                    case "DocMDP":
                        certification = (CertificationLevel)(r.GetDictionary(PdfName.Get("TransformParams"))?.GetInt(PdfName.P, 2) ?? 2);
                        break;
                    case "FieldMDP":
                        fieldLock = PdfFieldLock.FromDictionary(r.GetDictionary(PdfName.Get("TransformParams")));
                        break;
                }

        if (br == null || br.Length != 4 || br.Any(v => v < 0) || br[0] != 0 || br[1] > br[2] || br[2] + br[3] > file.Length)
        {
            errors.Add("Invalid /ByteRange.");
            return new SignatureValidationResult { FieldName = fieldName, SubFilter = subFilter, Errors = errors, SigningTime = claimed, Failure = SignatureFailure.Format };
        }
        // the signed data are the two ranges; they are hashed in place (or read in blocks), without copying them
        byte[] Digest(HashAlgorithmName algorithm)
        {
            using var hash = IncrementalHash.CreateHash(algorithm);
            file.AppendTo(hash, 0, br[1]);
            file.AppendTo(hash, br[2], br[3]);
            return hash.GetHashAndReset();
        }
        // the excluded range must be exactly the /Contents hex string
        bool byteRangeExact = sig.GetString(PdfName.Contents) is { } contentsString && br[2] - br[1] == contentsString.Bytes.Length * 2 + 2
            && file.ReadByte(br[1]) == '<' && file.ReadByte(br[2] - 1) == '>';
        if (!byteRangeExact) errors.Add("The byte range does not exclude exactly the signature contents.");
        bool coversWhole = br[2] + br[3] == file.Length || IsOnlyTrailingWhitespace(file, br[2] + br[3]);

        bool integrity = false, quantumVulnerable = false;
        var weak = new List<string>();
        var warnings = new List<string>();
        string? digestName = null, signatureName = null;
        (string Kind, int Bits)? key = null;
        X509Certificate2? signer = null, timestampSigner = null, contentTimestampSigner = null;
        X509Certificate2Collection? timestampCertificates = null, contentTimestampCertificates = null;
        DateTimeOffset? signingTime = claimed, timestamp = null, contentTimestamp = null;
        var embedded = new List<X509Certificate2>();
        SignatureFailure? failure = null;
        bool parsed = false;
        try
        {
            if (subFilter == "ETSI.RFC3161")
            {
                if (!Rfc3161TimestampToken.TryDecode(contents, out var token, out _)) throw new CryptographicException("Invalid time-stamp token.");
                parsed = true;
                if (!CmsVerifier.HasOctetStringContent(contents)) warnings.Add(NotRfc5652("document"));
                digestName = SignatureAlgorithms.DigestName(token.TokenInfo.HashAlgorithmId.Value);
                var tokenSigner = token.AsSignedCms().SignerInfos.Count > 0 ? token.AsSignedCms().SignerInfos[0] : null;
                var tokenFields = tokenSigner == null ? null : CmsVerifier.ReadFirstSignerInfo(contents);
                signatureName = tokenFields == null ? null : SignatureAlgorithms.SignatureName(tokenFields.SignatureAlgorithmOid).Name;
                key = SignatureAlgorithms.Key(tokenSigner?.Certificate);
                weak.AddRange(SignatureAlgorithms.Weaknesses("The document time-stamp", "time-stamping authority",
                    tokenFields == null ? [digestName] : [digestName, .. SignatureAlgorithms.Digests(tokenFields)], key));
                quantumVulnerable = SignatureAlgorithms.IsQuantumVulnerable(signatureName);
                if (SignatureAlgorithms.PostQuantumUnsupported(tokenFields?.SignatureAlgorithmOid) is { } reason)
                    throw new SignatureCheckException(SignatureFailure.Unsupported, reason);
                var hashAlgorithm = CmsVerifier.DigestName(token.TokenInfo.HashAlgorithmId.Value)
                    ?? throw new SignatureCheckException(SignatureFailure.Unsupported, $"Unsupported digest algorithm {token.TokenInfo.HashAlgorithmId.Value}.");
                integrity = token.VerifySignatureForHash(Digest(hashAlgorithm), token.TokenInfo.HashAlgorithmId, out signer);
                embedded.AddRange(token.AsSignedCms().Certificates.Cast<X509Certificate2>());
                timestamp = token.TokenInfo.Timestamp;
                if (!integrity) errors.Add("The time-stamp does not match the document.");
            }
            else
            {
                var cms = new SignedCms();
                cms.Decode(contents);
                parsed = true;
                var signerInfo = cms.SignerInfos[0];
                var fields = CmsVerifier.ReadFirstSignerInfo(contents);
                signer = signerInfo.Certificate;
                embedded.AddRange(cms.Certificates.Cast<X509Certificate2>());
                // adbe.pkcs7.sha1 signs the SHA-1 digest of the document, whatever the signer info says
                digestName = subFilter == "adbe.pkcs7.sha1" ? "SHA-1" : SignatureAlgorithms.DigestName(signerInfo.DigestAlgorithm.Value);
                signatureName = SignatureAlgorithms.SignatureName(fields.SignatureAlgorithmOid).Name;
                key = SignatureAlgorithms.Key(signer);
                weak.AddRange(SignatureAlgorithms.Weaknesses("The signature", "signer", [digestName, .. SignatureAlgorithms.Digests(fields)], key));
                quantumVulnerable = SignatureAlgorithms.IsQuantumVulnerable(signatureName);
                if (subFilter == "adbe.pkcs7.sha1")
                {
                    // the SHA-1 digest of the document is the signed content
                    if (!cms.ContentInfo.Content.AsSpan().SequenceEqual(Digest(HashAlgorithmName.SHA1))) errors.Add("Document digest mismatch.");
                    if (signer == null) throw new SignatureCheckException(SignatureFailure.NoSignerCertificate, "The signer certificate is not included.");
                    signerInfo.CheckSignature(verifySignatureOnly: true);
                }
                else CmsVerifier.Verify(cms, contents, Digest); // message digest and signature value
                integrity = errors.Count == 0;
                foreach (var attr in signerInfo.SignedAttributes)
                    if (attr.Oid.Value == "1.2.840.113549.1.9.5" && attr.Values.Count > 0)
                        signingTime ??= new Pkcs9SigningTime(attr.Values[0].RawData).SigningTime;
                // content time-stamps: the signed content existed at their time (the latest one proves the most)
                foreach (var attr in signerInfo.SignedAttributes)
                {
                    if (attr.Oid.Value != CmsBuilder.OidContentTimestamp || attr.Values.Count == 0 || subFilter == "adbe.pkcs7.sha1") continue;
                    if (!Rfc3161TimestampToken.TryDecode(attr.Values[0].RawData, out var token, out _) || token.AsSignedCms().SignerInfos.Count == 0)
                    {
                        errors.Add("The content time-stamp cannot be read.");
                        continue;
                    }
                    if (SignatureAlgorithms.PostQuantumUnsupported(CmsVerifier.ReadFirstSignerInfo(attr.Values[0].RawData).SignatureAlgorithmOid) is { } reason)
                    {
                        errors.Add("The content time-stamp cannot be verified: " + reason);
                        continue;
                    }
                    if (CmsVerifier.DigestName(token.TokenInfo.HashAlgorithmId.Value) is not { } algorithm
                        || !token.VerifySignatureForHash(Digest(algorithm), token.TokenInfo.HashAlgorithmId, out var authority))
                    {
                        errors.Add("The content time-stamp does not match the signed content.");
                        continue;
                    }
                    if (!CmsVerifier.HasOctetStringContent(attr.Values[0].RawData)) warnings.Add(NotRfc5652("content"));
                    if (contentTimestamp != null && token.TokenInfo.Timestamp <= contentTimestamp) continue;
                    contentTimestamp = token.TokenInfo.Timestamp;
                    contentTimestampSigner = authority;
                    contentTimestampCertificates = token.AsSignedCms().Certificates;
                }
                Rfc3161TimestampToken? stamp = null;
                SignerInfoFields? stampFields = null;
                foreach (var attr in signerInfo.UnsignedAttributes)
                {
                    if (attr.Oid.Value != CmsBuilder.OidTimestampToken || attr.Values.Count == 0) continue;
                    if (Rfc3161TimestampToken.TryDecode(attr.Values[0].RawData, out var decoded, out _) && decoded.AsSignedCms().SignerInfos.Count > 0
                        && SignatureAlgorithms.PostQuantumUnsupported(CmsVerifier.ReadFirstSignerInfo(attr.Values[0].RawData).SignatureAlgorithmOid) is { } reason)
                    {
                        errors.Add("The signature time-stamp cannot be verified: " + reason);
                        continue;
                    }
                    // the token time-stamps the signature value (what VerifySignatureForSignerInfo checks)
                    if (Rfc3161TimestampToken.TryDecode(attr.Values[0].RawData, out var token, out _) &&
                        token.VerifySignatureForData(fields.Signature, out var authority))
                    {
                        if (!CmsVerifier.HasOctetStringContent(attr.Values[0].RawData)) warnings.Add(NotRfc5652("signature"));
                        // the earliest time-stamp; its authority is checked with the certificate chain
                        if (timestamp != null && token.TokenInfo.Timestamp >= timestamp) continue;
                        timestamp = token.TokenInfo.Timestamp;
                        timestampSigner = authority;
                        timestampCertificates = token.AsSignedCms().Certificates;
                        stamp = token;
                        stampFields = CmsVerifier.ReadFirstSignerInfo(attr.Values[0].RawData);
                    }
                    else errors.Add("The signature time-stamp is invalid.");
                }
                if (stamp != null && stampFields != null)
                {
                    weak.AddRange(SignatureAlgorithms.Weaknesses("The signature time-stamp", "time-stamping authority",
                        [SignatureAlgorithms.DigestName(stamp.TokenInfo.HashAlgorithmId.Value), .. SignatureAlgorithms.Digests(stampFields)],
                        SignatureAlgorithms.Key(timestampSigner)));
                    quantumVulnerable |= SignatureAlgorithms.IsQuantumVulnerable(SignatureAlgorithms.SignatureName(stampFields.SignatureAlgorithmOid).Name);
                }
            }
        }
        catch (CryptographicException ex)
        {
            integrity = false;
            errors.Add("Signature verification failed: " + ex.Message);
            failure = ex is SignatureCheckException check ? check.Failure : parsed ? SignatureFailure.Integrity : SignatureFailure.Format;
        }
        // problems of a signature time-stamp are not failures of the signature: it is only not used as proof of time
        if (!byteRangeExact) failure = SignatureFailure.Format;
        else if (!integrity) failure ??= SignatureFailure.Integrity;

        return new SignatureValidationResult
        {
            FieldName = fieldName,
            SubFilter = subFilter,
            IsIntegrityValid = integrity && errors.Count == 0,
            CoversWholeDocument = coversWhole,
            SignedRevisionLength = br[2] + br[3],
            SignerCertificate = signer,
            SignerName = sig.GetText(PdfName.Name) ?? signer?.GetNameInfo(X509NameType.SimpleName, false),
            SigningTime = signingTime,
            TimestampTime = timestamp,
            TimestampSigner = timestampSigner,
            TimestampCertificates = timestampCertificates,
            ContentTimestampTime = contentTimestamp,
            ContentTimestampSigner = contentTimestampSigner,
            ContentTimestampCertificates = contentTimestampCertificates,
            Reason = sig.GetText(PdfName.Get("Reason")),
            Location = sig.GetText(PdfName.Get("Location")),
            CertificationLevel = certification,
            FieldLock = fieldLock,
            Errors = errors.Concat(weak).ToList(),
            Warnings = warnings,
            DigestAlgorithm = digestName,
            SignatureAlgorithm = signatureName,
            KeySize = key?.Bits,
            HasWeakAlgorithm = weak.Count > 0,
            HasQuantumVulnerableAlgorithm = quantumVulnerable,
            Cms = contents,
            Certificates = embedded,
            SignatureDictionary = sig,
            Failure = failure,
        };
    }

    /// <summary>
    /// Compares the signed revision of each signature that does not cover the whole file with the file as saved:
    /// changes after signing (<see cref="SignatureValidationResult.ChangesAfterSigning"/>) and modified locked fields.
    /// </summary>
    private static void AnalyzeChanges(List<SignatureValidationResult> results, PdfFileData file, string? password, X509Certificate2? certificate)
    {
        // signatures that are intact themselves, also if a time-stamp of theirs is invalid
        var certification = results.FirstOrDefault(r => r.CertificationLevel != null && r.Failure == null)?.CertificationLevel;
        PdfDocument? saved = null;
        foreach (var result in results.Where(r => r.Failure == null && !r.CoversWholeDocument))
        {
            try
            {
                // views of the file, not copies; the file as saved, without unsaved changes of the opened document
                saved ??= PdfDocument.Open(file.Slice(0, file.Length), password, certificate);
                var signed = PdfDocument.Open(file.Slice(0, result.SignedRevisionLength), password, certificate);
                var changes = ChangeAnalyzer.Analyze(signed, saved, certification);
                if (result.FieldLock != null && saved.GetForm() is { } form)
                {
                    result.ModifiedLockedFields = FindModifiedLockedFields(form, signed.GetForm(), result.FieldLock);
                    // changes of locked fields are not permitted, whatever the certification level allows
                    var locked = result.ModifiedLockedFields.Select(name => $"field '{name}':").ToList();
                    changes = changes.Select(c => c.IsPermitted && locked.Any(prefix => c.Description.StartsWith(prefix, StringComparison.Ordinal))
                        ? new DocumentChange(c.Kind, c.Description + " (locked)", isPermitted: false) : c).ToList();
                }
                result.ChangesAfterSigning = changes;
            }
            catch (PdfException)
            {
                result.ChangesAfterSigning = new[]
                {
                    new DocumentChange(DocumentChangeKind.Other, "the signed revision cannot be read", isPermitted: false),
                };
                if (result.FieldLock != null) result.ModifiedLockedFields = new[] { "(the signed revision cannot be read)" };
            }
        }
    }

    /// <summary>Compares the locked fields of the signed revision with the current document.</summary>
    private static IReadOnlyList<string> FindModifiedLockedFields(PdfAcroForm current, PdfAcroForm? signed, PdfFieldLock fieldLock)
    {
        var currentFields = current.Fields.Where(f => f is not PdfSignatureField)
            .GroupBy(f => f.FullName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var modified = new List<string>();
        foreach (var before in signed?.Fields ?? Enumerable.Empty<PdfFormField>())
        {
            // signature fields are protected by their own signatures
            if (before is PdfSignatureField || !fieldLock.Locks(before.FullName)) continue;
            if (!currentFields.TryGetValue(before.FullName, out var after) || after.Value != before.Value)
                modified.Add(before.FullName);
        }
        return modified;
    }

    /// <summary>The warning about a time-stamp token encoded as PKCS #7 did (<see cref="CmsVerifier.HasOctetStringContent"/>).</summary>
    private static string NotRfc5652(string kind) =>
        $"The {kind} time-stamp token is encoded as PKCS #7 did, not as RFC 5652 requires (its TSTInfo is not in an OCTET STRING): " +
        "it is used here, but other validators may leave it out.";

    private static bool IsOnlyTrailingWhitespace(PdfFileData file, long from)
    {
        if (file.Length - from > 4096) return false;
        foreach (byte b in file.ReadBytes(from, (int)(file.Length - from)))
            if (!PdfLexer.IsWhitespace(b)) return false;
        return true;
    }

    private const string OidTimeStamping = "1.3.6.1.5.5.7.3.8";

    private static readonly Lazy<HttpRevocationSource> DefaultRevocationSource = new(() => new HttpRevocationSource());

    /// <summary>
    /// Checks the certificate chains of all results (<see cref="SignatureValidationOptions.CheckCertificateChain"/>).
    /// A certificate is checked at the time of validation unless a trusted time-stamp proves that the signature existed
    /// earlier (ETSI EN 319 102-1: proof of existence): its own signature time-stamp, or a later document time-stamp.
    /// The claimed signing time proves nothing. The latest revision comes first, so that the document time-stamps
    /// after a signature are checked before they are used as proof.
    /// </summary>
    private static void CheckTrust(List<SignatureValidationResult> results, List<X509Certificate2> dssCerts,
        Dictionary<SignatureValidationResult, StoredRevocation> stored, SignatureValidationOptions options)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var result in results.OrderByDescending(r => r.SignedRevisionLength))
        {
            if (result.SignerCertificate is not { } signer) continue;
            var data = stored.GetValueOrDefault(result) ?? StoredRevocation.None;
            var errors = new List<string>();
            var proven = LaterTimestamps(results, result, options).Select(r => r.TimestampTime).Min();
            var time = proven ?? now;
            SignatureVerdictReason? problem;
            if (result.IsDocumentTimestamp)
            {
                problem = CheckChain(signer, result.Certificates.Concat(dssCerts), data, options, time, timeStamping: true, proven != null, "Time-stamp authority", errors);
                result.IsTimestampTrusted = problem == null;
            }
            else
            {
                if (result.TimestampTime is { } stamped && result.TimestampSigner is { } authority)
                {
                    var tokenCertificates = result.TimestampCertificates?.Cast<X509Certificate2>() ?? Enumerable.Empty<X509Certificate2>();
                    bool authorityTrusted = CheckChain(authority, tokenCertificates.Concat(dssCerts), data, options, time, timeStamping: true, proven != null,
                        "Signature time-stamp authority", errors) == null;
                    result.IsTimestampTrusted = authorityTrusted;
                    if (!authorityTrusted)
                        errors.Add("The signature time-stamp is not from a trusted time-stamping authority, so it does not prove when the signature was made.");
                    else if (stamped < time)
                    {
                        time = stamped;
                        proven = stamped;
                    }
                }
                if (result.ContentTimestampTime is { } content && result.ContentTimestampSigner is { } contentAuthority)
                {
                    // checked when the signature provably existed: the content time-stamp is part of it
                    var tokenCertificates = result.ContentTimestampCertificates?.Cast<X509Certificate2>() ?? Enumerable.Empty<X509Certificate2>();
                    bool contentTrusted = CheckChain(contentAuthority, tokenCertificates.Concat(dssCerts), data, options, time, timeStamping: true,
                        proven != null, "Content time-stamp authority", errors) == null;
                    result.IsContentTimestampTrusted = contentTrusted;
                    if (!contentTrusted)
                        errors.Add("The content time-stamp is not from a trusted time-stamping authority, so it does not prove when the content existed.");
                    else if (proven is { } existed && content > existed)
                    {
                        result.TimestampOrderFailure = true;
                        errors.Add($"The content time-stamp ({content:u}) is later than the time-stamp that proves when the signature existed ({existed:u}).");
                    }
                }
                var online = new List<CertificateRevocation>();
                problem = CheckChain(signer, result.Certificates.Concat(dssCerts), data, options, time, timeStamping: false, proven != null,
                    "Certificate chain", errors, online);
                result.SignerRevokedAt = RevocationTimeOf(signer, online);
            }
            result.SetTrusted(problem == null);
            result.ChainProblem = problem;
            result.RevocationChecked = problem == null && options.RevocationMode != X509RevocationMode.NoCheck;
            result.ValidationTime = time;
            result.AddErrors(errors);
        }
    }

    /// <summary>
    /// Builds the chain of <paramref name="certificate"/> at <paramref name="time"/> from the certificates of the
    /// document and the trust anchors. The operating system downloads nothing (the URLs in the certificates of a
    /// document are untrusted); with <see cref="X509RevocationMode.Online"/>, missing issuers and the revocation status
    /// are fetched through <see cref="SignatureValidationOptions.RevocationSource"/>, and the <paramref name="stored"/>
    /// validation data count where no responder answers. Returns null if the chain is trusted, otherwise why not.
    /// </summary>
    private static SignatureVerdictReason? CheckChain(X509Certificate2 certificate, IEnumerable<X509Certificate2> extra, StoredRevocation stored,
        SignatureValidationOptions options, DateTimeOffset time, bool timeStamping, bool proven, string what, List<string> errors,
        List<CertificateRevocation>? revocation = null)
    {
        bool online = options.RevocationMode == X509RevocationMode.Online;
        var source = options.RevocationSource ?? DefaultRevocationSource.Value;
        var pool = extra.ToList();
        CertificateChain Build(out bool built)
        {
            var revocationMode = online ? X509RevocationMode.NoCheck : options.RevocationMode;
#if NETSTANDARD2_0
            // .NET Framework and Mono: the chain engine of the system would download from the URLs in the certificates
            var chain = ChainBuilder.Build(certificate, pool, options.TrustedRoots.Count > 0 ? options.TrustedRoots : null, time,
                timeStamping ? OidTimeStamping : null, revocationMode);
            built = chain.IsValid || EndsAtTrustAnchor(chain, options.TrustedRoots);
            return chain;
#else
            var x509 = new X509Chain();
            var policy = x509.ChainPolicy;
            policy.DisableCertificateDownloads = true;
            policy.RevocationMode = revocationMode;
            foreach (var c in pool) policy.ExtraStore.Add(c);
            if (options.TrustedRoots.Count > 0)
            {
                policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                policy.CustomTrustStore.AddRange(options.TrustedRoots);
            }
            if (timeStamping) policy.ApplicationPolicy.Add(new Oid(OidTimeStamping));
            policy.VerificationTime = time.LocalDateTime;
            bool valid = x509.Build(certificate);
            var chain = CertificateChain.From(x509);
            built = valid || EndsAtTrustAnchor(chain, options.TrustedRoots);
            return chain;
#endif
        }

        var chain = Build(out bool ok);
        try
        {
            // issuers the document lacks, fetched with the address checks of the revocation source
            for (int round = 0; !ok && online && round < 4 && chain.Status.Any(s => s.Status == X509ChainStatusFlags.PartialChain); round++)
            {
                var issuers = Fetch(() => source.GetIssuers(chain.Elements[^1].Certificate));
                if (issuers is not { Count: > 0 }) break;
                pool.AddRange(issuers);
                chain.Dispose();
                chain = Build(out ok);
            }
            if (!ok)
            {
                errors.Add($"{what}: " + string.Join(", ", chain.Status.Select(s => s.StatusInformation.Trim())));
                if (!proven && chain.Status.Any(s => s.Status == X509ChainStatusFlags.NotTimeValid))
                    errors.Add($"{what}: the certificates were checked at the time of validation, because no trusted time-stamp proves that the signature is older.");
                return ChainProblem(chain, certificate, time, options.TrustedRoots);
            }
            return online ? CheckRevocationOnline(chain, source, stored, options, time, what, errors, revocation) : null;
        }
        finally
        {
            chain.Dispose();
        }
    }

    /// <summary>
    /// Why a chain that could not be built is not trusted, from the status of its certificates up to a trust anchor
    /// (ETSI EN 319 102-1, 5.2.6: no chain found, revoked, out of the validity period, other failures).
    /// </summary>
    private static SignatureVerdictReason ChainProblem(CertificateChain chain, X509Certificate2 certificate, DateTimeOffset time, X509Certificate2Collection anchors)
    {
        const X509ChainStatusFlags untrusted = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.ExplicitDistrust;
        const X509ChainStatusFlags outOfTime = X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.NotTimeNested;
        const X509ChainStatusFlags revocation = X509ChainStatusFlags.Revoked | X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;
        var flags = X509ChainStatusFlags.NoError;
        bool anchored = false;
        foreach (var element in chain.Elements)
        {
            foreach (var status in element.Status) flags |= status.Status;
            if (anchors.Cast<X509Certificate2>().Any(anchor => anchor.RawData.AsSpan().SequenceEqual(element.Certificate.RawData)))
            {
                anchored = true;
                break;
            }
        }
        // above a trust anchor that is not self-signed the chain may be missing or untrusted: that does not count
        if (anchored) flags &= ~(X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain);
        else foreach (var status in chain.Status) flags |= status.Status;

        if ((flags & untrusted) != 0) return SignatureVerdictReason.CertificateNotTrusted;
        if ((flags & ~(outOfTime | revocation)) != 0) return SignatureVerdictReason.CertificateChainInvalid;
        if ((flags & X509ChainStatusFlags.Revoked) != 0) return SignatureVerdictReason.CertificateRevoked;
        if ((flags & outOfTime) != 0)
            return certificate.NotBefore.ToUniversalTime() > time.UtcDateTime ? SignatureVerdictReason.CertificateNotYetValid : SignatureVerdictReason.CertificateExpired;
        if ((flags & revocation) != 0) return SignatureVerdictReason.RevocationUnknown;
        return SignatureVerdictReason.CertificateChainInvalid;
    }

    /// <summary>
    /// The revocation status of a chain at <paramref name="time"/>, from OCSP responses (or else CRLs) fetched through
    /// <paramref name="source"/>; null if it is good, otherwise (with an error) whether a certificate is revoked or its
    /// status is unknown. Where no responder answers, the <paramref name="stored"/> validation data count as they do
    /// without online checking: a revocation they show, and a good status if they cover the time (ETSI EN 319 102-1,
    /// 5.2.5: issued at or after it, or valid until after it).
    /// </summary>
    private static SignatureVerdictReason? CheckRevocationOnline(CertificateChain chain, IRevocationSource source, StoredRevocation stored,
        SignatureValidationOptions options, DateTimeOffset time, string what, List<string> errors, List<CertificateRevocation>? revocation)
    {
        var certificates = chain.Elements.Select(e => e.Certificate).ToList();
        var anchors = options.TrustedRoots.Cast<X509Certificate2>().ToList();
        var ocsps = new List<EmbeddedRevocation.Ocsp>();
        var crls = new List<EmbeddedRevocation.Crl>();
        for (int i = 0; i + 1 < certificates.Count; i++)
        {
            var certificate = certificates[i];
            if (RevocationInfo.IsSelfSigned(certificate) || anchors.Any(a => a.RawData.AsSpan().SequenceEqual(certificate.RawData))) break;
            var issuer = certificates[i + 1];
            if (Fetch(() => source.GetOcspResponse(certificate, issuer)) is { } response && EmbeddedRevocation.ParseOcsp(response) is { } ocsp)
                ocsps.Add(ocsp);
            else
                foreach (var der in Fetch(() => source.GetCrls(certificate)) ?? Array.Empty<byte[]>())
                    if (EmbeddedRevocation.ParseCrl(der) is { } crl) crls.Add(crl);
        }
        var (status, details) = EmbeddedRevocation.Evaluate(certificates[0], certificates, anchors, ocsps, crls, time);
        bool storedTooOld = false;
        if (status == RevocationStatus.Unknown && (stored.Ocsps.Count > 0 || stored.Crls.Count > 0))
        {
            var (withStored, storedDetails) = EmbeddedRevocation.Evaluate(certificates[0], certificates, anchors,
                ocsps.Concat(stored.Ocsps).ToList(), crls.Concat(stored.Crls).ToList(), time);
            storedTooOld = withStored == RevocationStatus.Good && storedDetails.Any(d => !d.CoversValidationTime);
            if (withStored == RevocationStatus.Revoked || withStored == RevocationStatus.Good && !storedTooOld) (status, details) = (withStored, storedDetails);
            else if (storedTooOld) details = storedDetails;
        }
        revocation?.AddRange(details);
        if (status == RevocationStatus.Good) return null;
        errors.Add(status == RevocationStatus.Revoked
            ? $"{what}: revoked: " + string.Join(", ", details.Where(d => d.Status == RevocationStatus.Revoked).Select(d => $"{d.Certificate.Subject} ({d.RevocationTime:u})"))
            : storedTooOld
            ? $"{what}: the revocation status is unknown (no OCSP response or CRL could be obtained, and the stored ones are not current at the time of validation): "
              + string.Join(", ", details.Where(d => !d.CoversValidationTime).Select(d => d.Certificate.Subject))
            : $"{what}: the revocation status is unknown (no OCSP response or CRL could be obtained and verified): "
              + string.Join(", ", details.Where(d => d.Status == RevocationStatus.Unknown).Select(d => d.Certificate.Subject)));
        return status == RevocationStatus.Revoked ? SignatureVerdictReason.CertificateRevoked : SignatureVerdictReason.RevocationUnknown;
    }

    /// <summary>The result of a request of a revocation source, or null if it failed (unreachable, refused, malformed).</summary>
    private static T? Fetch<T>(Func<T?> request) where T : class
    {
        try
        {
            return request();
        }
        catch (Exception ex) when (ex is PdfException or HttpRequestException or OperationCanceledException or IOException or FormatException
                                       or InvalidOperationException or ArgumentException or CryptographicException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Trust anchors need not be self-signed: EU trusted lists name the issuing CA certificates. The chain is trusted if
    /// it reaches one of <paramref name="anchors"/> and the certificates up to the anchor have no errors (the part
    /// above the anchor, which may be missing or untrusted, is not evaluated).
    /// </summary>
    internal static bool EndsAtTrustAnchor(CertificateChain chain, X509Certificate2Collection anchors)
    {
        foreach (var element in chain.Elements)
        {
            if (element.Status.Any(s => s.Status is not (X509ChainStatusFlags.NoError or X509ChainStatusFlags.PartialChain
                    or X509ChainStatusFlags.UntrustedRoot)))
                return false;
            if (anchors.Cast<X509Certificate2>().Any(anchor => anchor.RawData.AsSpan().SequenceEqual(element.Certificate.RawData)))
                return true;
        }
        return false;
    }

    /// <summary>Returns the document as it was when the given signature was applied (the signed revision).</summary>
    public static byte[] GetSignedRevision(byte[] pdf, SignatureValidationResult signature) =>
        pdf.AsSpan(0, (int)signature.SignedRevisionLength).ToArray();
}
