using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>A certificate of a <see cref="CertificateChain"/> with its status.</summary>
internal sealed record CertificateChainElement(X509Certificate2 Certificate, X509ChainStatus[] Status);

/// <summary>
/// A certificate chain as <see cref="X509Chain"/> reports it: the certificates from the end-entity certificate up to
/// the root, each with its status, and the status of the whole chain. On .NET it comes from <see cref="X509Chain"/>,
/// on netstandard2.0 from <see cref="ChainBuilder"/>.
/// </summary>
internal sealed class CertificateChain : IDisposable
{
    private readonly X509Chain? _chain;

    public CertificateChain(IReadOnlyList<CertificateChainElement> elements, X509ChainStatus[] status, X509Chain? chain = null)
    {
        Elements = elements;
        Status = status;
        _chain = chain;
    }

    public IReadOnlyList<CertificateChainElement> Elements { get; }

    public X509ChainStatus[] Status { get; }

    /// <summary>True if neither the chain nor one of its certificates has an error.</summary>
    public bool IsValid => Status.Length == 0 && Elements.All(e => e.Status.Length == 0);

    /// <summary>The chain that <paramref name="chain"/> has built (it is disposed with this one).</summary>
    public static CertificateChain From(X509Chain chain) =>
        new(chain.ChainElements.Cast<X509ChainElement>().Select(e => new CertificateChainElement(e.Certificate, e.ChainElementStatus)).ToList(),
            chain.ChainStatus, chain);

    public void Dispose() => _chain?.Dispose();
}

/// <summary>
/// Builds and checks certificate chains without the chain engine of the operating system, for netstandard2.0: on .NET
/// Framework that engine downloads missing issuers and revocation data from the URLs in the certificates, which come
/// from the document (it has no switch against it), and neither it nor Mono has custom trust anchors. Like
/// <see cref="X509Chain"/> with downloads disabled, the builder uses only the certificates it is given and the
/// certificate stores of the system. It checks the path as RFC 5280 (6.1) describes it – signatures, validity
/// periods, basic constraints and path lengths, key usage, extended key usage (the application policy), name
/// constraints and critical extensions – and reports what it finds with the status flags of <see cref="X509Chain"/>.
/// </summary>
internal static class ChainBuilder
{
    private const int MaxDepth = 16;
    private const int MaxCandidates = 256;

    private const string OidKeyUsage = "2.5.29.15";
    private const string OidBasicConstraints = "2.5.29.19";
    private const string OidExtendedKeyUsage = "2.5.29.37";
    private const string OidAnyExtendedKeyUsage = "2.5.29.37.0";
    private const string OidNameConstraints = "2.5.29.30";
    private const string OidSubjectAltName = "2.5.29.17";
    private const string OidSubjectKeyIdentifier = "2.5.29.14";
    private const string OidAuthorityKeyIdentifier = "2.5.29.35";
    private const string OidEmailAddress = "1.2.840.113549.1.9.1";

    /// <summary>The extensions whose meaning the builder knows (RFC 5280, 4.2), so they may be critical.</summary>
    private static readonly HashSet<string> KnownExtensions = new(StringComparer.Ordinal)
    {
        OidKeyUsage, OidBasicConstraints, OidExtendedKeyUsage, OidNameConstraints, OidSubjectAltName, OidSubjectKeyIdentifier,
        OidAuthorityKeyIdentifier,
        "2.5.29.18", // issuer alternative name
        "2.5.29.9", // subject directory attributes
        "2.5.29.31", // CRL distribution points
        "2.5.29.46", // freshest CRL
        "2.5.29.32", // certificate policies
        "2.5.29.33", // policy mappings
        "2.5.29.36", // policy constraints
        "2.5.29.54", // inhibit anyPolicy
        "1.3.6.1.5.5.7.1.1", // authority information access
        "1.3.6.1.5.5.7.1.11", // subject information access
        "1.3.6.1.5.5.7.48.1.5", // id-pkix-ocsp-nocheck
    };

    /// <summary>
    /// Builds the chain of <paramref name="certificate"/> at <paramref name="time"/> from <paramref name="extra"/>
    /// and the trust anchors: <paramref name="customTrust"/> if it is given (as <see cref="X509ChainTrustMode"/>
    /// CustomRootTrust), else the root stores of the system. <paramref name="applicationPolicy"/> is an extended key
    /// usage the chain must allow; with <see cref="X509RevocationMode.Offline"/>, the revocation status of the
    /// certificates below the root is unknown, as it is for an operating system that has cached nothing.
    /// </summary>
    public static CertificateChain Build(X509Certificate2 certificate, IEnumerable<X509Certificate2> extra, X509Certificate2Collection? customTrust,
        DateTimeOffset time, string? applicationPolicy, X509RevocationMode revocationMode)
    {
        var anchors = new List<X509Certificate2>();
        var pool = new List<X509Certificate2>();
        var distrusted = new List<X509Certificate2>();
        if (customTrust is { Count: > 0 })
            anchors.AddRange(customTrust.Cast<X509Certificate2>());
        else
        {
            anchors.AddRange(StoreCertificates(StoreName.Root));
            pool.AddRange(StoreCertificates(StoreName.CertificateAuthority));
        }
        distrusted.AddRange(StoreCertificates(StoreName.Disallowed));
        pool.InsertRange(0, extra);
        pool.AddRange(anchors);

        var context = new Context(Distinct(pool), anchors, distrusted, time.UtcDateTime, applicationPolicy, revocationMode);
        var (path, repeated) = context.FindBestPath(certificate);
        return context.Evaluate(path, repeated);
    }

    /// <summary>The certificates of a store of the current user and of the machine (none where it does not exist).</summary>
    private static IEnumerable<X509Certificate2> StoreCertificates(StoreName name)
    {
        var certificates = new List<X509Certificate2>();
        foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            try
            {
                using var store = new X509Store(name, location);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                certificates.AddRange(store.Certificates.Cast<X509Certificate2>());
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or UnauthorizedAccessException or IOException)
            {
                // a store that does not exist or cannot be read
            }
        }
        return certificates;
    }

    private static List<X509Certificate2> Distinct(IEnumerable<X509Certificate2> certificates)
    {
        var result = new List<X509Certificate2>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var certificate in certificates)
            if (seen.Add(Convert.ToBase64String(certificate.RawData))) result.Add(certificate);
        return result;
    }

    private static bool SameCertificate(X509Certificate2 a, X509Certificate2 b) => a.RawData.AsSpan().SequenceEqual(b.RawData);

    /// <summary>Subject and issuer are the same name (a root, or a CA certificate issued to itself).</summary>
    internal static bool IsSelfIssued(X509Certificate2 certificate) => NamesEqual(certificate.SubjectName, certificate.IssuerName);

    private static bool NamesEqual(X500DistinguishedName a, X500DistinguishedName b) =>
        a.RawData.AsSpan().SequenceEqual(b.RawData) || string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private sealed class Context(List<X509Certificate2> pool, List<X509Certificate2> anchors, List<X509Certificate2> distrusted, DateTime time,
        string? applicationPolicy, X509RevocationMode revocationMode)
    {
        private readonly Dictionary<(string, string), bool> _signatures = new();
        private int _candidates;

        private bool IsAnchor(X509Certificate2 certificate) => anchors.Any(a => SameCertificate(a, certificate));

        /// <summary>Whether <paramref name="issuer"/> signed <paramref name="certificate"/> (cached: chains are tried several times).</summary>
        public bool SignedBy(X509Certificate2 certificate, X509Certificate2 issuer)
        {
            var key = (certificate.Thumbprint, issuer.Thumbprint);
            if (!_signatures.TryGetValue(key, out bool valid))
                _signatures[key] = valid = CertificateSignature.Verify(certificate, issuer, anyKeyUsage: true) == true;
            return valid;
        }

        private bool TimeValid(X509Certificate2 certificate) =>
            certificate.NotBefore.ToUniversalTime() <= time && time <= certificate.NotAfter.ToUniversalTime();

        /// <summary>
        /// The candidates for the issuer of <paramref name="certificate"/>: certificates whose subject is its issuer and
        /// whose key identifier matches its authority key identifier, the most promising first (trust anchors, a
        /// signature that verifies, a valid period).
        /// </summary>
        private IEnumerable<X509Certificate2> Issuers(X509Certificate2 certificate, List<X509Certificate2> path) =>
            pool
                .Where(c => MayHaveIssued(c, certificate) && !path.Any(p => SameCertificate(p, c)))
                .OrderByDescending(c => IsAnchor(c))
                .ThenByDescending(c => SignedBy(certificate, c))
                .ThenByDescending(TimeValid)
                .ThenByDescending(c => c.NotBefore)
                .ToList();

        /// <summary>Whether the subject of <paramref name="issuer"/> is the issuer of <paramref name="certificate"/>, with a matching key identifier.</summary>
        private static bool MayHaveIssued(X509Certificate2 issuer, X509Certificate2 certificate) =>
            NamesEqual(issuer.SubjectName, certificate.IssuerName)
            && (AuthorityKeyIdentifier(certificate) is not { } authorityKeyId || SubjectKeyIdentifier(issuer) is not { } keyId
                || keyId.AsSpan().SequenceEqual(authorityKeyId));

        /// <summary>
        /// The best path: one that ends at a trust anchor before one that does not, then the one with the fewest
        /// problems, then the shortest. The search ends at the first trusted path without problems. If the path ends
        /// because its last issuer is already in it (a loop of CA certificates), that issuer is <c>Repeated</c>.
        /// </summary>
        public (List<X509Certificate2> Path, X509Certificate2? Repeated) FindBestPath(X509Certificate2 certificate)
        {
            List<X509Certificate2>? best = null;
            X509Certificate2? bestRepeated = null;
            (int Untrusted, int Problems, int Length) bestScore = (int.MaxValue, int.MaxValue, int.MaxValue);
            bool perfect = false;
            void Consider(List<X509Certificate2> path, X509Certificate2? repeated = null)
            {
                var (elements, status) = Check(path);
                var untrusted = (status | elements[^1]) & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain);
                var score = (untrusted == 0 ? 0 : 1, elements.Sum(BitCount) + BitCount(status), path.Count);
                if (best != null && score.CompareTo(bestScore) >= 0) return;
                best = new List<X509Certificate2>(path);
                bestRepeated = repeated;
                bestScore = score;
                perfect = score.Item1 == 0 && score.Item2 == 0;
            }
            void Search(List<X509Certificate2> path)
            {
                if (perfect || _candidates++ > MaxCandidates) return;
                var last = path[^1];
                if (IsAnchor(last) || IsSelfIssued(last) && SignedBy(last, last) || path.Count >= MaxDepth)
                {
                    Consider(path);
                    return;
                }
                bool any = false;
                foreach (var issuer in Issuers(last, path))
                {
                    any = true;
                    path.Add(issuer);
                    Search(path);
                    path.RemoveAt(path.Count - 1);
                    if (perfect) return;
                }
                if (!any) Consider(path, path.FirstOrDefault(c => MayHaveIssued(c, last) && SignedBy(last, c)));
            }
            Search(new List<X509Certificate2> { certificate });
            return (best ?? new List<X509Certificate2> { certificate }, bestRepeated);
        }

        private static int BitCount(X509ChainStatusFlags flags)
        {
            int count = 0;
            for (uint v = (uint)flags; v != 0; v &= v - 1) count++;
            return count;
        }

        /// <summary>The chain of <paramref name="path"/>; as <see cref="X509Chain"/> on Windows reports a loop, a <paramref name="repeated"/> issuer ends it again.</summary>
        public CertificateChain Evaluate(List<X509Certificate2> path, X509Certificate2? repeated)
        {
            var (elements, status) = Check(path);
            var chainElements = path.Select((c, i) => new CertificateChainElement(c, ToStatus(elements[i]))).ToList();
            if (repeated != null)
            {
                chainElements.Add(new CertificateChainElement(repeated, ToStatus(X509ChainStatusFlags.Cyclic)));
                status |= X509ChainStatusFlags.Cyclic;
            }
            var all = elements.Aggregate(status, (a, e) => a | e);
            return new CertificateChain(chainElements, ToStatus(all));
        }

        /// <summary>The status of each certificate of <paramref name="path"/> (end entity first) and of the chain as a whole.</summary>
        private (X509ChainStatusFlags[] Elements, X509ChainStatusFlags Chain) Check(List<X509Certificate2> path)
        {
            var flags = new X509ChainStatusFlags[path.Count];
            var chain = X509ChainStatusFlags.NoError;
            int last = path.Count - 1;
            var top = path[last];
            bool anchored = IsAnchor(top);
            bool root = IsSelfIssued(top) && SignedBy(top, top);

            var decoded = path.Select(Decoded.Of).ToArray();
            for (int i = 0; i < path.Count; i++)
            {
                var certificate = path[i];
                flags[i] |= decoded[i].Problems;
                if (!TimeValid(certificate)) flags[i] |= X509ChainStatusFlags.NotTimeValid;
                if (i < last ? !SignedBy(certificate, path[i + 1]) : IsSelfIssued(certificate) && !root && !anchored)
                    flags[i] |= X509ChainStatusFlags.NotSignatureValid;
                // the chain engine of Windows also reports such an extension as invalid
                if (certificate.Extensions.Cast<X509Extension>().Any(e => e.Critical && !KnownExtensions.Contains(e.Oid?.Value ?? "")))
                    flags[i] |= X509ChainStatusFlags.HasNotSupportedCriticalExtension | X509ChainStatusFlags.InvalidExtension;
                if (distrusted.Any(d => SameCertificate(d, certificate))) flags[i] |= X509ChainStatusFlags.ExplicitDistrust;
                if (i > 0) flags[i] |= CheckAuthority(path, decoded, i);
                // the revocation status of all but the root: nothing is cached, nothing is fetched; as the chain engine
                // of Windows reports it, the check is offline where the certificate names a source of revocation data
                // (and everywhere in a chain that does not end at a trusted root)
                if (revocationMode != X509RevocationMode.NoCheck && !(i == last && root))
                    flags[i] |= X509ChainStatusFlags.RevocationStatusUnknown
                        | (!(anchored && root) || NamesRevocationSource(certificate) ? X509ChainStatusFlags.OfflineRevocation : X509ChainStatusFlags.NoError);
            }
            // a certificate may be used only as its issuers allow too: from the root down, one whose extended key usage
            // lacks the application policy makes itself and the certificates below it invalid for that usage
            if (applicationPolicy != null)
            {
                bool restricted = false;
                for (int i = last; i >= 0; i--)
                {
                    if (decoded[i].ExtendedKeyUsages is { } usages && !usages.Contains(applicationPolicy) && !usages.Contains(OidAnyExtendedKeyUsage))
                        restricted = true;
                    if (restricted) flags[i] |= X509ChainStatusFlags.NotValidForUsage;
                }
            }
            for (int i = 1; i < path.Count; i++)
                CheckNameConstraints(path, i, flags);

            if (!anchored)
            {
                if (root) flags[last] |= X509ChainStatusFlags.UntrustedRoot;
                else chain |= X509ChainStatusFlags.PartialChain;
            }
            return (flags, chain);
        }

        /// <summary>
        /// Whether the certificate at <paramref name="index"/> may issue the one below it: a CA certificate (basic
        /// constraints, RFC 5280, 4.2.1.9; an X.509 v1 certificate counts as one), whose path length constraint allows
        /// the CA certificates below it, and whose key usage, if it has one, allows signing certificates.
        /// </summary>
        private static X509ChainStatusFlags CheckAuthority(List<X509Certificate2> path, Decoded[] decoded, int index)
        {
            var flags = X509ChainStatusFlags.NoError;
            var (authority, pathLength) = decoded[index];
            if (authority == null)
            {
                if (path[index].Version >= 3) flags |= X509ChainStatusFlags.InvalidBasicConstraints;
            }
            else if (authority == false) flags |= X509ChainStatusFlags.InvalidBasicConstraints;
            else if (pathLength != null)
            {
                // the CA certificates between it and the end entity, not counting those issued to themselves
                int below = 0;
                for (int i = 1; i < index; i++)
                    if (!IsSelfIssued(path[i])) below++;
                if (below > pathLength) flags |= X509ChainStatusFlags.InvalidBasicConstraints;
            }
            if (decoded[index].KeyUsages is { } usages && (usages & X509KeyUsageFlags.KeyCertSign) == 0)
                flags |= X509ChainStatusFlags.NotValidForUsage;
            return flags;
        }

        /// <summary>
        /// The name constraints of the CA certificate at <paramref name="index"/> (RFC 5280, 4.2.1.10) for the certificates
        /// below it. As the chain engine of Windows does, a violation is reported for the certificate with the constraints.
        /// </summary>
        private static void CheckNameConstraints(List<X509Certificate2> path, int index, X509ChainStatusFlags[] flags)
        {
            if (path[index].Extensions[OidNameConstraints] is not { } extension) return;
            NameConstraints constraints;
            try
            {
                constraints = NameConstraints.Read(extension.RawData);
            }
            catch (Exception ex) when (ex is AsnContentException or CryptographicException)
            {
                flags[index] |= X509ChainStatusFlags.InvalidNameConstraints | X509ChainStatusFlags.InvalidExtension;
                return;
            }
            for (int i = 0; i < index; i++)
            {
                // self-issued CA certificates are not checked, the end entity always is
                if (i > 0 && IsSelfIssued(path[i])) continue;
                flags[index] |= constraints.Check(path[i]);
            }
            // names that cannot be read count against the constraints, and as an invalid extension
            if ((flags[index] & X509ChainStatusFlags.InvalidNameConstraints) != 0) flags[index] |= X509ChainStatusFlags.InvalidExtension;
        }

        /// <summary>Whether the certificate names where its revocation status is published (CRL distribution points, an OCSP responder).</summary>
        private static bool NamesRevocationSource(X509Certificate2 certificate)
        {
            try
            {
                return RevocationInfo.GetCrlUrls(certificate).Count > 0 || RevocationInfo.GetOcspUrls(certificate).Count > 0;
            }
            catch (Exception ex) when (ex is AsnContentException or CryptographicException)
            {
                return false;
            }
        }

        private static X509ChainStatus[] ToStatus(X509ChainStatusFlags flags)
        {
            var result = new List<X509ChainStatus>();
            foreach (X509ChainStatusFlags flag in Enum.GetValues(typeof(X509ChainStatusFlags)))
                if (flag != X509ChainStatusFlags.NoError && (flags & flag) == flag)
                    result.Add(new X509ChainStatus { Status = flag, StatusInformation = Describe(flag) });
            return result.ToArray();
        }
    }

    private static string Describe(X509ChainStatusFlags flag) => flag switch
    {
        X509ChainStatusFlags.NotTimeValid => "A certificate is not valid at the time of validation.",
        X509ChainStatusFlags.NotSignatureValid => "The signature of a certificate is invalid.",
        X509ChainStatusFlags.UntrustedRoot => "The chain ends at a root certificate that is not trusted.",
        X509ChainStatusFlags.PartialChain => "The chain could not be built up to a trust anchor.",
        X509ChainStatusFlags.InvalidBasicConstraints => "A certificate that is not a certification authority, or not for so many levels, issued a certificate.",
        X509ChainStatusFlags.NotValidForUsage => "A certificate is not valid for the requested usage.",
        X509ChainStatusFlags.HasNotSupportedCriticalExtension => "A certificate has a critical extension that is not supported.",
        X509ChainStatusFlags.InvalidExtension => "A certificate has an extension that is invalid or not supported.",
        X509ChainStatusFlags.Cyclic => "The certification authorities of the chain certify each other in a loop.",
        X509ChainStatusFlags.InvalidPolicyConstraints => "The usage constraints of a certificate are invalid.",
        X509ChainStatusFlags.ExplicitDistrust => "A certificate is explicitly distrusted.",
        X509ChainStatusFlags.RevocationStatusUnknown => "The revocation status of a certificate is unknown.",
        X509ChainStatusFlags.OfflineRevocation => "The revocation status could not be checked: revocation data are not fetched.",
        X509ChainStatusFlags.InvalidNameConstraints => "The name constraints of a certification authority are invalid.",
        X509ChainStatusFlags.HasNotSupportedNameConstraint => "A name constraint of a certification authority is of a kind that is not supported.",
        X509ChainStatusFlags.HasNotPermittedNameConstraint => "A name of a certificate is outside the names its certification authority may certify.",
        X509ChainStatusFlags.HasExcludedNameConstraint => "A name of a certificate is one its certification authority must not certify.",
        _ => flag.ToString(),
    };

    /// <summary>
    /// The extensions of a certificate that restrict what it may do: whether it is a CA and for how many levels (null
    /// without basic constraints), its key usages and extended key usages (null without such an extension: it may then
    /// be used for anything), and the <see cref="Problems"/> of those that cannot be decoded. As for the chain engine of
    /// Windows, basic constraints or a key usage that cannot be decoded allow nothing, and extended key usages that cannot
    /// be decoded are invalid policy constraints.
    /// </summary>
    private sealed record Decoded(bool? Authority, int? PathLength, X509KeyUsageFlags? KeyUsages, HashSet<string>? ExtendedKeyUsages,
        X509ChainStatusFlags Problems)
    {
        public void Deconstruct(out bool? authority, out int? pathLength) => (authority, pathLength) = (Authority, PathLength);

        public static Decoded Of(X509Certificate2 certificate)
        {
            var problems = X509ChainStatusFlags.NoError;
            T? Decode<T>(string oid, Func<X509Extension, T> decode, T failed) where T : struct
            {
                if (certificate.Extensions[oid] is not { } extension) return null;
                try
                {
                    return decode(extension);
                }
                catch (CryptographicException)
                {
                    problems |= X509ChainStatusFlags.InvalidExtension;
                    return failed;
                }
            }
            var basic = Decode(OidBasicConstraints, e =>
            {
                var constraints = new X509BasicConstraintsExtension(e, e.Critical);
                return (constraints.CertificateAuthority, constraints.HasPathLengthConstraint ? constraints.PathLengthConstraint : -1);
            }, (false, -1));
            var keyUsages = Decode(OidKeyUsage, e => new X509KeyUsageExtension(e, e.Critical).KeyUsages, X509KeyUsageFlags.None);
            HashSet<string>? extendedKeyUsages = null;
            if (certificate.Extensions[OidExtendedKeyUsage] is { } extended)
            {
                extendedKeyUsages = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    foreach (Oid oid in new X509EnhancedKeyUsageExtension(extended, extended.Critical).EnhancedKeyUsages)
                        if (oid.Value != null) extendedKeyUsages.Add(oid.Value);
                }
                catch (CryptographicException)
                {
                    problems |= X509ChainStatusFlags.InvalidExtension | X509ChainStatusFlags.InvalidPolicyConstraints;
                    extendedKeyUsages = null;
                }
            }
            return new Decoded(basic?.Item1, basic is { Item2: >= 0 } b ? b.Item2 : null, keyUsages, extendedKeyUsages, problems);
        }
    }

    /// <summary>The key identifier of the subject key identifier extension, or null.</summary>
    internal static byte[]? SubjectKeyIdentifier(X509Certificate2 certificate)
    {
        if (certificate.Extensions[OidSubjectKeyIdentifier] is not { } extension) return null;
        try
        {
            return new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadOctetString();
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>The key identifier of the authority key identifier extension, or null.</summary>
    internal static byte[]? AuthorityKeyIdentifier(X509Certificate2 certificate)
    {
        if (certificate.Extensions[OidAuthorityKeyIdentifier] is not { } extension) return null;
        try
        {
            var sequence = new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadSequence();
            var keyId = new Asn1Tag(TagClass.ContextSpecific, 0);
            return sequence.HasData && sequence.PeekTag().HasSameClassAndValue(keyId) ? sequence.ReadOctetString(keyId) : null;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>The names of a certificate a name constraint applies to: its subject, the e-mail addresses in it, and its subject alternative names.</summary>
    private static List<GeneralName> Names(X509Certificate2 certificate)
    {
        var names = new List<GeneralName>();
        if (certificate.SubjectName.RawData.Length > 2)
        {
            names.Add(new GeneralName(GeneralNameKind.Directory, certificate.SubjectName.RawData, null));
            foreach (var email in EmailAddresses(certificate.SubjectName))
                names.Add(new GeneralName(GeneralNameKind.Rfc822, null, email));
        }
        if (certificate.Extensions[OidSubjectAltName] is { } alternative)
        {
            var reader = new AsnReader(alternative.RawData, AsnEncodingRules.BER).ReadSequence();
            while (reader.HasData) names.Add(GeneralName.Read(reader));
        }
        return names;
    }

    /// <summary>The emailAddress attributes of a name (PKCS #9), which RFC 5280 (4.2.1.10) treats as rfc822Name.</summary>
    private static IEnumerable<string> EmailAddresses(X500DistinguishedName name)
    {
        var result = new List<string>();
        try
        {
            var rdns = new AsnReader(name.RawData, AsnEncodingRules.BER).ReadSequence();
            while (rdns.HasData)
            {
                var set = rdns.ReadSetOf(skipSortOrderValidation: true);
                while (set.HasData)
                {
                    var attribute = set.ReadSequence();
                    if (attribute.ReadObjectIdentifier() == OidEmailAddress)
                        result.Add(attribute.ReadCharacterString(UniversalTagNumber.IA5String));
                }
            }
        }
        catch (AsnContentException)
        {
            // a name the certificate parser accepted but this one does not
        }
        return result;
    }

    private enum GeneralNameKind { Other, Rfc822, Dns, Directory, Uri, IpAddress }

    /// <summary>A GeneralName (RFC 5280, 4.2.1.6) of the kinds name constraints are about.</summary>
    private sealed record GeneralName(GeneralNameKind Kind, byte[]? Bytes, string? Text)
    {
        public static GeneralName Read(AsnReader reader)
        {
            var tag = reader.PeekTag();
            if (tag.TagClass != TagClass.ContextSpecific)
            {
                reader.ReadEncodedValue();
                return new GeneralName(GeneralNameKind.Other, null, null);
            }
            switch (tag.TagValue)
            {
                case 1:
                case 2:
                case 6:
                    var text = reader.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, tag.TagValue));
                    return new GeneralName(tag.TagValue == 1 ? GeneralNameKind.Rfc822 : tag.TagValue == 2 ? GeneralNameKind.Dns : GeneralNameKind.Uri, null, text);
                case 4:
                    var name = reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true));
                    var der = name.ReadEncodedValue().ToArray();
                    name.ThrowIfNotEmpty();
                    return new GeneralName(GeneralNameKind.Directory, der, null);
                case 7:
                    return new GeneralName(GeneralNameKind.IpAddress, reader.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 7)), null);
                default:
                    reader.ReadEncodedValue();
                    return new GeneralName(GeneralNameKind.Other, null, null);
            }
        }
    }

    /// <summary>The permitted and excluded subtrees of a name constraints extension.</summary>
    private sealed class NameConstraints
    {
        private readonly List<GeneralName> _permitted = new();
        private readonly List<GeneralName> _excluded = new();
        private bool _unsupported;

        public static NameConstraints Read(byte[] der)
        {
            var result = new NameConstraints();
            var sequence = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
            for (int tag = 0; tag <= 1; tag++)
            {
                var context = new Asn1Tag(TagClass.ContextSpecific, tag, isConstructed: true);
                if (!sequence.HasData || !sequence.PeekTag().HasSameClassAndValue(context)) continue;
                var subtrees = sequence.ReadSequence(context);
                while (subtrees.HasData)
                {
                    var subtree = subtrees.ReadSequence();
                    var name = GeneralName.Read(subtree);
                    // minimum 0 and no maximum (RFC 5280 allows nothing else)
                    if (subtree.HasData) result._unsupported = true;
                    if (name.Kind == GeneralNameKind.Other) result._unsupported = true;
                    else (tag == 0 ? result._permitted : result._excluded).Add(name);
                }
            }
            sequence.ThrowIfNotEmpty();
            return result;
        }

        public X509ChainStatusFlags Check(X509Certificate2 certificate)
        {
            var flags = _unsupported ? X509ChainStatusFlags.HasNotSupportedNameConstraint : X509ChainStatusFlags.NoError;
            List<GeneralName> names;
            try
            {
                names = Names(certificate);
            }
            catch (AsnContentException)
            {
                return flags | X509ChainStatusFlags.InvalidNameConstraints;
            }
            foreach (var name in names)
            {
                if (name.Kind == GeneralNameKind.Other) continue;
                var permitted = _permitted.Where(p => p.Kind == name.Kind).ToList();
                if (permitted.Count > 0 && !permitted.Any(p => Within(name, p))) flags |= X509ChainStatusFlags.HasNotPermittedNameConstraint;
                if (_excluded.Any(e => e.Kind == name.Kind && Within(name, e))) flags |= X509ChainStatusFlags.HasExcludedNameConstraint;
            }
            return flags;
        }

        /// <summary>Whether <paramref name="name"/> is in the subtree of <paramref name="constraint"/> (RFC 5280, 4.2.1.10).</summary>
        private static bool Within(GeneralName name, GeneralName constraint) => name.Kind switch
        {
            GeneralNameKind.Directory => DirectoryWithin(name.Bytes!, constraint.Bytes!),
            GeneralNameKind.Dns => DnsWithin(name.Text!, constraint.Text!),
            GeneralNameKind.Rfc822 => MailboxWithin(name.Text!, constraint.Text!),
            GeneralNameKind.Uri => UriHost(name.Text!) is { } host && !IPAddress.TryParse(host.Trim('[', ']'), out _) && HostWithin(host, constraint.Text!),
            GeneralNameKind.IpAddress => AddressWithin(name.Bytes!, constraint.Bytes!),
            _ => false,
        };

        /// <summary>The relative distinguished names of the constraint are the first ones of the name.</summary>
        private static bool DirectoryWithin(byte[] name, byte[] constraint)
        {
            var names = Rdns(name);
            var constraints = Rdns(constraint);
            if (constraints.Count > names.Count) return false;
            for (int i = 0; i < constraints.Count; i++)
                if (!names[i].AsSpan().SequenceEqual(constraints[i])) return false;
            return true;
        }

        private static List<byte[]> Rdns(byte[] name)
        {
            var result = new List<byte[]>();
            var sequence = new AsnReader(name, AsnEncodingRules.BER).ReadSequence();
            while (sequence.HasData) result.Add(sequence.ReadEncodedValue().ToArray());
            return result;
        }

        /// <summary>The name is the constraint or has labels added on its left ("example.com" covers "www.example.com").</summary>
        private static bool DnsWithin(string name, string constraint)
        {
            if (constraint.Length == 0) return true;
            name = name.TrimEnd('.');
            constraint = constraint.TrimEnd('.');
            if (constraint.StartsWith(".", StringComparison.Ordinal))
                return name.EndsWith(constraint, StringComparison.OrdinalIgnoreCase);
            return string.Equals(name, constraint, StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("." + constraint, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A mailbox ("user@host"), all mailboxes of a host ("host"), or of the hosts of a domain (".domain").</summary>
        private static bool MailboxWithin(string name, string constraint)
        {
            int at = name.LastIndexOf('@');
            if (at < 0) return false;
            if (constraint.Contains("@")) return string.Equals(name, constraint, StringComparison.OrdinalIgnoreCase);
            return HostWithin(name.Substring(at + 1), constraint);
        }

        /// <summary>A host ("host") or the hosts of a domain (".domain").</summary>
        private static bool HostWithin(string host, string constraint) =>
            constraint.StartsWith(".", StringComparison.Ordinal)
                ? host.EndsWith(constraint, StringComparison.OrdinalIgnoreCase)
                : string.Equals(host, constraint, StringComparison.OrdinalIgnoreCase);

        private static string? UriHost(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Host.Length > 0 ? parsed.Host : null;

        /// <summary>An address within the network of the constraint (address and mask, RFC 5280, 4.2.1.10).</summary>
        private static bool AddressWithin(byte[] address, byte[] constraint)
        {
            if (constraint.Length != 2 * address.Length) return false;
            for (int i = 0; i < address.Length; i++)
            {
                byte mask = constraint[address.Length + i];
                if ((address[i] & mask) != (constraint[i] & mask)) return false;
            }
            return true;
        }
    }
}
