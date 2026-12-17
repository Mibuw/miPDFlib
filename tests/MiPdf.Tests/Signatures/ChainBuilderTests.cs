using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// The chain builder of the netstandard2.0 build (ChainBuilder) decides as X509Chain does, which the .NET builds use: for
/// each case the tests build the chain both ways, with the settings of the validator, and compare whether it is trusted,
/// its path and its status. X509Chain is the reference on Windows (whose chain engine .NET Framework uses); elsewhere
/// the tests compare the decisions only, as the chain engines of other systems report some problems differently.
/// On .NET Framework, where there is no reference, the decisions are checked against the expected ones.
/// </summary>
public class ChainBuilderTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private const string OidTimeStamping = "1.3.6.1.5.5.7.3.8";

    /// <summary>A certificate and its key.</summary>
    private sealed record Issued(X509Certificate2 Certificate, ECDsa Key);

    private static Issued Create(string subject, Issued? issuer, bool ca = false, int? pathLength = null, bool basicConstraints = true,
        DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null, Action<CertificateRequest>? extensions = null,
        ECDsa? signingKey = null, bool keyIdentifiers = true)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        if (basicConstraints)
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, pathLength.HasValue, pathLength ?? 0, true));
        var subjectKeyId = new X509SubjectKeyIdentifierExtension(request.PublicKey, false);
        if (keyIdentifiers) request.CertificateExtensions.Add(subjectKeyId);
        if (keyIdentifiers && issuer != null)
            request.CertificateExtensions.Add(AuthorityKeyId(issuer.Certificate));
        extensions?.Invoke(request);
        var from = notBefore ?? Now.AddYears(-1);
        var to = notAfter ?? Now.AddYears(1);
        var serial = RandomNumberGenerator.GetBytes(8);
        serial[0] &= 0x7F;
        var certificate = issuer == null && signingKey == null
            ? request.CreateSelfSigned(from, to)
            : request.Create(issuer?.Certificate.SubjectName ?? new X500DistinguishedName(subject),
                X509SignatureGenerator.CreateForECDsa(signingKey ?? issuer!.Key), from, to, serial);
        // the public part only, as in a document
        return new Issued(X509CertificateLoader.LoadCertificate(certificate.RawData), key);
    }

    private static Issued Root(string name = "CN=Root") => Create(name, null, ca: true);

    private static Issued Ca(string name, Issued issuer, int? pathLength = null, Action<CertificateRequest>? extensions = null,
        DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null) =>
        Create(name, issuer, ca: true, pathLength: pathLength, extensions: extensions, notBefore: notBefore, notAfter: notAfter);

    private static Issued Leaf(Issued issuer, string name = "CN=Leaf", Action<CertificateRequest>? extensions = null,
        DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null) =>
        Create(name, issuer, extensions: extensions, notBefore: notBefore, notAfter: notAfter);

    private static Action<CertificateRequest> Usage(params string[] usages) => request =>
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection().AddAll(usages), true));

    /// <summary>
    /// A case: the certificate, the other certificates of the document, the trust anchors and the settings;
    /// <see cref="OnLinux"/> says how X509Chain on Linux, which uses OpenSSL, decides otherwise than on Windows.
    /// </summary>
    public sealed record Case(string Name, X509Certificate2 Certificate, X509Certificate2[] Extra, X509Certificate2[] Anchors,
        DateTimeOffset Time, string? Policy = null, X509RevocationMode Revocation = X509RevocationMode.NoCheck, bool Trusted = false,
        string? OnLinux = null)
    {
        public override string ToString() => Name;
    }

    private static Case Trusted(string name, Issued leaf, Issued[] extra, Issued[] anchors, string? policy = null,
        X509RevocationMode revocation = X509RevocationMode.NoCheck, DateTimeOffset? time = null) =>
        new(name, leaf.Certificate, [.. extra.Select(e => e.Certificate)], [.. anchors.Select(a => a.Certificate)], time ?? Now, policy, revocation, true);

    private static Case Untrusted(string name, Issued leaf, Issued[] extra, Issued[] anchors, string? policy = null,
        X509RevocationMode revocation = X509RevocationMode.NoCheck, DateTimeOffset? time = null) =>
        Trusted(name, leaf, extra, anchors, policy, revocation, time) with { Trusted = false };

    public static TheoryData<Case> Cases()
    {
        var data = new TheoryData<Case>();
        var root = Root();
        var ca = Ca("CN=Intermediate", root);
        var leaf = Leaf(ca);
        data.Add(Trusted("root, intermediate, leaf", leaf, [ca], [root]));
        data.Add(Trusted("leaf of the root", Leaf(root), [], [root]));
        data.Add(Untrusted("intermediate missing", leaf, [], [root]));
        data.Add(Untrusted("other root", leaf, [ca, root], [Root("CN=Other root")]));
        data.Add(Trusted("intermediate as anchor", leaf, [ca], [ca]));
        data.Add(Trusted("intermediate as anchor, root in the document", leaf, [ca, root], [ca]));
        data.Add(Untrusted("leaf expired", Leaf(ca, notBefore: Now.AddYears(-2), notAfter: Now.AddDays(-1)), [ca], [root]));
        data.Add(Untrusted("leaf not yet valid", Leaf(ca, notBefore: Now.AddDays(1), notAfter: Now.AddYears(1)), [ca], [root]));
        data.Add(Trusted("leaf checked at a time it was valid", Leaf(ca, notBefore: Now.AddYears(-2), notAfter: Now.AddDays(-1)), [ca], [root],
            time: Now.AddDays(-10)));
        var expiredCa = Ca("CN=Expired CA", root, notBefore: Now.AddYears(-3), notAfter: Now.AddDays(-1));
        data.Add(Untrusted("intermediate expired", Leaf(expiredCa), [expiredCa], [root]));
        var oldRoot = Create("CN=Old root", null, ca: true, notBefore: Now.AddYears(-3), notAfter: Now.AddDays(-1));
        data.Add(Untrusted("root expired", Leaf(oldRoot), [], [oldRoot]));

        // the signature does not verify: an issuer of the same name and key identifier, but another key
        var impostor = Create("CN=Leaf", ca, signingKey: ECDsa.Create(ECCurve.NamedCurves.nistP256));
        data.Add(Untrusted("wrong signature", impostor, [ca], [root]));

        // basic constraints and key usage of the issuers
        var notCa = Create("CN=Not a CA", root, ca: false);
        data.Add(Untrusted("issuer is no CA", Leaf(notCa), [notCa], [root]));
        var noConstraints = Create("CN=No constraints", root, basicConstraints: false);
        data.Add(Untrusted("issuer without basic constraints", Leaf(noConstraints), [noConstraints], [root]));
        var limited = Ca("CN=Path length 0", root, pathLength: 0);
        var below = Ca("CN=Below", limited);
        data.Add(Untrusted("path length exceeded", Leaf(below), [limited, below], [root]));
        data.Add(Trusted("path length kept", Leaf(limited), [limited], [root]));
        var signOnly = Ca("CN=Sign only", root, extensions: r => r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true)));
        data.Add(Untrusted("issuer key usage without keyCertSign", Leaf(signOnly), [signOnly], [root]));
        var certSign = Ca("CN=Cert sign", root, extensions: r => r.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true)));
        data.Add(Trusted("issuer key usage with keyCertSign", Leaf(certSign), [certSign], [root]));
        // an ECDSA key for key agreement too: the public key is read without regard to the key usage
        var agreeing = Ca("CN=Cert sign and agreement", root, extensions: r => r.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.KeyAgreement, true)));
        data.Add(Trusted("issuer key usage with keyCertSign and keyAgreement", Leaf(agreeing), [agreeing], [root]));

        // extended key usage (the time-stamping policy of the validator)
        var tsa = Leaf(ca, "CN=TSA", Usage(OidTimeStamping));
        data.Add(Trusted("time-stamping usage", tsa, [ca], [root], OidTimeStamping));
        data.Add(Untrusted("other usage", Leaf(ca, "CN=Code", Usage("1.3.6.1.5.5.7.3.3")), [ca], [root], OidTimeStamping));
        data.Add(Trusted("no usage restriction", leaf, [ca], [root], OidTimeStamping));
        var serverCa = Ca("CN=Server CA", root, extensions: Usage("1.3.6.1.5.5.7.3.1"));
        data.Add(Untrusted("intermediate restricted to another usage", Leaf(serverCa, "CN=TSA", Usage(OidTimeStamping)), [serverCa], [root], OidTimeStamping));
        data.Add(Trusted("other usage without a policy", Leaf(ca, "CN=Code", Usage("1.3.6.1.5.5.7.3.3")), [ca], [root]));

        // critical extensions
        data.Add(Untrusted("unknown critical extension", Leaf(ca, extensions: r => r.CertificateExtensions.Add(
            new X509Extension("1.2.3.4.5.6.7", [0x05, 0x00], true))), [ca], [root]));
        data.Add(Trusted("unknown extension, not critical", Leaf(ca, extensions: r => r.CertificateExtensions.Add(
            new X509Extension("1.2.3.4.5.6.7", [0x05, 0x00], false))), [ca], [root]));

        // name constraints
        var dnsCa = Ca("CN=DNS CA", root, extensions: r => r.CertificateExtensions.Add(NameConstraints(permittedDns: "example.com")));
        data.Add(Trusted("name within the permitted names", Leaf(dnsCa, extensions: AltName("www.example.com")), [dnsCa], [root]));
        data.Add(Untrusted("name outside the permitted names", Leaf(dnsCa, extensions: AltName("www.other.org")), [dnsCa], [root]));
        var excludingCa = Ca("CN=Excluding CA", root, extensions: r => r.CertificateExtensions.Add(NameConstraints(excludedDns: "internal.example")));
        data.Add(Untrusted("excluded name", Leaf(excludingCa, extensions: AltName("host.internal.example")), [excludingCa], [root]));
        data.Add(Trusted("name not excluded", Leaf(excludingCa, extensions: AltName("host.example")), [excludingCa], [root]));
        var directoryCa = Ca("CN=Directory CA, O=Example", root, extensions: r => r.CertificateExtensions.Add(DirectoryConstraint("O=Example")));
        data.Add(Trusted("subject within the permitted directory", Leaf(directoryCa, "CN=Leaf, O=Example"), [directoryCa], [root]));
        data.Add(Untrusted("subject outside the permitted directory", Leaf(directoryCa, "CN=Leaf, O=Other"), [directoryCa], [root]));
        var lowerCa = Ca("CN=Lower CA, O=Other", directoryCa);
        data.Add(Untrusted("intermediate outside the permitted directory", Leaf(lowerCa, "CN=Leaf, O=Example"), [directoryCa, lowerCa], [root]));

        // extensions that cannot be decoded
        X509Extension Broken(string oid, bool critical, params byte[] value) => new(oid, value, critical);
        var brokenConstraints = Create("CN=Broken constraints", root, basicConstraints: false,
            extensions: r => r.CertificateExtensions.Add(Broken("2.5.29.19", true, 0x30, 0x03, 0x01, 0x01)));
        data.Add(Untrusted("issuer with broken basic constraints", Leaf(brokenConstraints), [brokenConstraints], [root]));
        var brokenUsage = Ca("CN=Broken usage", root, extensions: r => r.CertificateExtensions.Add(Broken("2.5.29.15", true, 0x03, 0x05, 0x00)));
        data.Add(Untrusted("issuer with broken key usage", Leaf(brokenUsage), [brokenUsage], [root]));
        var brokenNames = Ca("CN=Broken names", root, extensions: r => r.CertificateExtensions.Add(Broken("2.5.29.30", true, 0x30, 0x02, 0xA0, 0x05)));
        data.Add(Untrusted("issuer with broken name constraints", Leaf(brokenNames), [brokenNames], [root]));
        data.Add(Untrusted("broken extended key usage", Leaf(ca, extensions: r => r.CertificateExtensions.Add(Broken("2.5.29.37", false, 0x30, 0x02, 0x06, 0x05))),
            [ca], [root], OidTimeStamping) with { OnLinux = "throws CryptographicException (ASN1 corrupted data)" });
        data.Add(Untrusted("broken extended key usage without a policy", Leaf(ca, extensions: r => r.CertificateExtensions.Add(
            Broken("2.5.29.37", false, 0x30, 0x02, 0x06, 0x05))), [ca], [root]));
        data.Add(Trusted("broken alternative names", Leaf(ca, extensions: r => r.CertificateExtensions.Add(
            Broken("2.5.29.17", false, 0x30, 0x02, 0x82, 0x05))), [ca], [root]) with { OnLinux = "finds no issuer of the leaf (PartialChain)" });
        data.Add(Untrusted("broken alternative names below name constraints", Leaf(dnsCa, extensions: r => r.CertificateExtensions.Add(
            Broken("2.5.29.17", false, 0x30, 0x02, 0x82, 0x05))), [dnsCa], [root]));

        // revocation not checked online: nothing is cached
        var selfSignedLeaf = Create("CN=Self-signed leaf", null);
        data.Add(Untrusted("offline revocation", leaf, [ca], [root], revocation: X509RevocationMode.Offline));
        data.Add(Untrusted("offline revocation, leaf of the root", Leaf(root), [], [root], revocation: X509RevocationMode.Offline));
        // addresses of revocation data, which are not fetched (the .invalid domain does not resolve)
        var crlCa = Ca("CN=CRL CA", root, extensions: CrlDistributionPoint("http://crl.invalid/root.crl"));
        data.Add(Untrusted("offline revocation, distribution points", Leaf(crlCa, extensions: CrlDistributionPoint("http://crl.invalid/ca.crl")),
            [crlCa], [root], revocation: X509RevocationMode.Offline));
        data.Add(Untrusted("offline revocation, OCSP responder", Leaf(ca, extensions: OcspResponder("http://ocsp.invalid")),
            [ca], [root], revocation: X509RevocationMode.Offline));
        data.Add(Untrusted("offline revocation, intermediate as anchor", leaf, [ca], [ca], revocation: X509RevocationMode.Offline)
            with { OnLinux = "trusts the leaf without its revocation status" });
        data.Add(Untrusted("offline revocation, intermediate missing", leaf, [], [root], revocation: X509RevocationMode.Offline));
        data.Add(Untrusted("offline revocation, other root", leaf, [ca, root], [Root("CN=Other root")], revocation: X509RevocationMode.Offline));
        data.Add(Trusted("offline revocation, self-signed and trusted", selfSignedLeaf, [], [selfSignedLeaf], revocation: X509RevocationMode.Offline));
        data.Add(Trusted("distribution points without a revocation check", Leaf(crlCa, extensions: CrlDistributionPoint("http://crl.invalid/ca.crl")),
            [crlCa], [root]));

        // self-signed end entities
        var selfSigned = Create("CN=Self-signed", null);
        data.Add(Trusted("self-signed and trusted", selfSigned, [], [selfSigned]));
        data.Add(Untrusted("self-signed, not trusted", selfSigned, [], [root]));

        // a new key of the CA, both under the same name: the key identifiers tell which one issued
        var oldCa = Ca("CN=Rollover CA", root);
        var newCa = Ca("CN=Rollover CA", root);
        data.Add(Trusted("key rollover, new key", Leaf(newCa), [oldCa, newCa], [root]));
        data.Add(Trusted("key rollover, old key", Leaf(oldCa), [newCa, oldCa], [root]));
        // a CA certificate renewed with the same key: one has expired
        var renewedRoot = Root("CN=Renewed root");
        var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var expiredCopy = CaWithKey("CN=Renewed CA", renewedRoot, caKey, Now.AddYears(-3), Now.AddDays(-1));
        var validCopy = CaWithKey("CN=Renewed CA", renewedRoot, caKey, Now.AddDays(-2), Now.AddYears(2));
        data.Add(Trusted("renewed intermediate", Leaf(validCopy), [expiredCopy, validCopy], [renewedRoot]));
        data.Add(Trusted("renewed intermediate, expired copy first", Leaf(expiredCopy), [expiredCopy, validCopy], [renewedRoot]));

        // without key identifiers the names and signatures tell the issuer
        var twinRoot = Create("CN=Twin root", null, ca: true, keyIdentifiers: false);
        var twin1 = Create("CN=Twin CA", twinRoot, ca: true, keyIdentifiers: false);
        var twin2 = Create("CN=Twin CA", twinRoot, ca: true, keyIdentifiers: false);
        data.Add(Trusted("issuers of the same name without key identifiers", Create("CN=Leaf", twin2, keyIdentifiers: false), [twin1, twin2], [twinRoot])
            with { OnLinux = "takes the CA of the name that did not issue the leaf (NotSignatureValid)" });

        // two CAs that certify each other, below no trust anchor: the search ends
        var loopA = Create("CN=Loop A", null, ca: true);
        var loopB = Ca("CN=Loop B", loopA);
        var loopA2 = CaWithKey("CN=Loop A", loopB, loopA.Key, Now.AddYears(-1), Now.AddYears(1));
        data.Add(Untrusted("certification loop", Leaf(loopB), [loopB, loopA2], [root]));
        data.Add(Trusted("certification loop with a trusted root", Leaf(loopB), [loopB, loopA2, loopA], [loopA]));
        return data;
    }

    private static Issued CaWithKey(string name, Issued issuer, ECDsa key, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(AuthorityKeyId(issuer.Certificate));
        var serial = RandomNumberGenerator.GetBytes(8);
        serial[0] &= 0x7F;
        using var certificate = request.Create(issuer.Certificate.SubjectName, X509SignatureGenerator.CreateForECDsa(issuer.Key), notBefore, notAfter, serial);
        return new Issued(X509CertificateLoader.LoadCertificate(certificate.RawData), key);
    }

    /// <summary>The authority key identifier of the certificates that <paramref name="issuer"/> issues.</summary>
    private static X509Extension AuthorityKeyId(X509Certificate2 issuer)
    {
        var keyId = issuer.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single().SubjectKeyIdentifier!;
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
            writer.WriteOctetString(Convert.FromHexString(keyId), new Asn1Tag(TagClass.ContextSpecific, 0));
        return new X509Extension("2.5.29.35", writer.Encode(), false);
    }

    private static X509Extension DirectoryConstraint(string permitted)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        using (writer.PushSequence())
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
            writer.WriteEncodedValue(new X500DistinguishedName(permitted).RawData);
        return new X509Extension("2.5.29.30", writer.Encode(), true);
    }

    private static Action<CertificateRequest> CrlDistributionPoint(string uri) => request =>
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([uri]));

    private static Action<CertificateRequest> OcspResponder(string uri) => request =>
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1");
            writer.WriteCharacterString(UniversalTagNumber.IA5String, uri, new Asn1Tag(TagClass.ContextSpecific, 6));
        }
        request.CertificateExtensions.Add(new X509Extension("1.3.6.1.5.5.7.1.1", writer.Encode(), false));
    };

    private static Action<CertificateRequest> AltName(string dns) => request =>
    {
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(dns);
        request.CertificateExtensions.Add(names.Build());
    };

    private static X509Extension NameConstraints(string? permittedDns = null, string? excludedDns = null)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            void Subtrees(int tag, string dns)
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, tag)))
                using (writer.PushSequence())
                    writer.WriteCharacterString(UniversalTagNumber.IA5String, dns, new Asn1Tag(TagClass.ContextSpecific, 2));
            }
            if (permittedDns != null) Subtrees(0, permittedDns);
            if (excludedDns != null) Subtrees(1, excludedDns);
        }
        return new X509Extension("2.5.29.30", writer.Encode(), true);
    }

    /// <summary>
    /// What the validator takes from a chain: whether it is trusted, and the certificates with their status up to the
    /// first trust anchor (the part above it is not evaluated), with the status of the chain if it reaches no anchor.
    /// </summary>
    private sealed record Outcome(bool Trusted, string[] Elements, X509ChainStatusFlags Chain)
    {
        public static Outcome Of(CertificateChain chain, Case test)
        {
            static X509ChainStatusFlags Flags(X509ChainStatus[] status) =>
                status.Aggregate(X509ChainStatusFlags.NoError, (a, s) => a | s.Status);
            var elements = new List<string>();
            bool anchored = false;
            foreach (var element in chain.Elements)
            {
                elements.Add($"{element.Certificate.Subject} {element.Certificate.Thumbprint[..8]}: {Flags(element.Status)}");
                if (anchored = test.Anchors.Any(a => a.RawData.AsSpan().SequenceEqual(element.Certificate.RawData))) break;
            }
            return new(chain.IsValid || PdfSignatureValidator.EndsAtTrustAnchor(chain, new X509Certificate2Collection(test.Anchors)),
                [.. elements], anchored ? X509ChainStatusFlags.NoError : Flags(chain.Status));
        }

        public bool SameAs(Outcome other) => Trusted == other.Trusted && Chain == other.Chain && Elements.SequenceEqual(other.Elements);

        public override string ToString() => $"trusted {Trusted}, chain {Chain}, [{string.Join(" <- ", Elements)}]";
    }

    private static CertificateChain WithBuilder(Case test) =>
        ChainBuilder.Build(test.Certificate, test.Extra, new X509Certificate2Collection(test.Anchors), test.Time, test.Policy, test.Revocation);

    [NotOnMonoTheory("Mono has no ECDSA for the certificates of the cases")]
    [MemberData(nameof(Cases))]
    public void DecidesAsExpected(Case test)
    {
        using var chain = WithBuilder(test);
        var outcome = Outcome.Of(chain, test);
        Assert.True(test.Trusted == outcome.Trusted, $"{test.Name}: {outcome}");
    }

#if NET
    [Theory]
    [MemberData(nameof(Cases))]
    public void DecidesAsX509Chain(Case test)
    {
        using var chain = WithBuilder(test);
        var actual = Outcome.Of(chain, test);
        if (OperatingSystem.IsLinux() && test.OnLinux != null)
        {
            // the builder decides as on Windows (DecidesAsExpected); X509Chain of Linux still decides otherwise
            Outcome? linux;
            try { linux = WithX509Chain(test); }
            catch (CryptographicException) { linux = null; }
            Assert.True(linux == null || linux.Trusted != test.Trusted,
                $"{test.Name}: X509Chain on Linux now decides as on Windows ({linux}); remove OnLinux ({test.OnLinux})");
            return;
        }
        var expected = WithX509Chain(test);
        Assert.True(OperatingSystem.IsWindows() ? expected.SameAs(actual) : expected.Trusted == actual.Trusted,
            $"{test.Name}: X509Chain {expected}; builder {actual}");
    }

    private static Outcome WithX509Chain(Case test)
    {
        using var x509 = new X509Chain();
        var policy = x509.ChainPolicy;
        policy.DisableCertificateDownloads = true;
        policy.RevocationMode = test.Revocation;
        policy.ExtraStore.AddRange(test.Extra);
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.AddRange(test.Anchors);
        if (test.Policy != null) policy.ApplicationPolicy.Add(new Oid(test.Policy));
        policy.VerificationTime = test.Time.LocalDateTime;
        x509.Build(test.Certificate);
        using var reference = CertificateChain.From(x509);
        return Outcome.Of(reference, test);
    }
#endif
}

internal static class OidCollectionExtensions
{
    public static OidCollection AddAll(this OidCollection collection, IEnumerable<string> oids)
    {
        foreach (var oid in oids) collection.Add(new Oid(oid));
        return collection;
    }
}
