#if NET
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.Signatures;
using Managed = MiPdf.Polyfills.Rfc3161;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// The RFC 3161 types of the netstandard2.0 build (src/MiPdf/Polyfills/Rfc3161.cs, compiled on .NET in a namespace of
/// their own) read, check, request and accept time-stamp tokens as those of .NET do: for each case the tests run the
/// same calls on both and compare what they return.
/// </summary>
public class TimestampParityTests
{
    private const string OidTstInfo = "1.2.840.113549.1.9.16.1.4";
    private const string OidData = "1.2.840.113549.1.7.1";
    private const string OidSigningCertificate = "1.2.840.113549.1.9.16.2.12";
    private const string OidSha1 = "1.3.14.3.2.26";
    private const string OidSha256 = "2.16.840.1.101.3.4.2.1";
    private const string OidSha384 = "2.16.840.1.101.3.4.2.2";
    private const string OidSha512 = "2.16.840.1.101.3.4.2.3";
    private const string OidTimeStamping = "1.3.6.1.5.5.7.3.8";
    private const string OidServerAuth = "1.3.6.1.5.5.7.3.1";

    private static readonly DateTimeOffset Now = new DateTimeOffset(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
    private static readonly byte[] Data = Encoding.UTF8.GetBytes("time-stamped data");
    private static readonly byte[] Hash = SHA256.HashData(Data);

    private static readonly Lazy<Pki> Keys = new(() => new Pki());

    /// <summary>A CA, time-stamping authorities with all kinds of certificates, and an unrelated certificate.</summary>
    private sealed class Pki
    {
        public readonly X509Certificate2 Ca;
        private readonly ECDsa _caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public readonly X509Certificate2 Tsa;
        public readonly X509Certificate2 TsaNonCritical;
        public readonly X509Certificate2 TsaWithoutUsage;
        public readonly X509Certificate2 TsaForServers;
        public readonly X509Certificate2 TsaForBoth;
        public readonly X509Certificate2 TsaExpired;
        public readonly X509Certificate2 TsaRsa;
        public readonly X509Certificate2 Other;

        public Pki()
        {
            var caRequest = new CertificateRequest("CN=Time CA", _caKey, HashAlgorithmName.SHA256);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            Ca = caRequest.CreateSelfSigned(Now.AddYears(-5), Now.AddYears(5));
            Tsa = Issue("CN=TSA", [OidTimeStamping], critical: true);
            TsaNonCritical = Issue("CN=TSA non-critical", [OidTimeStamping], critical: false);
            TsaWithoutUsage = Issue("CN=TSA without usage", null, critical: true);
            TsaForServers = Issue("CN=TSA for servers", [OidServerAuth], critical: true);
            TsaForBoth = Issue("CN=TSA for both", [OidTimeStamping, OidServerAuth], critical: true);
            TsaExpired = Issue("CN=TSA expired", [OidTimeStamping], critical: true, Now.AddYears(-3), Now.AddYears(-1));
            TsaRsa = Issue("CN=TSA RSA", [OidTimeStamping], critical: true, rsa: true);
            Other = Issue("CN=Other", [OidTimeStamping], critical: true);
        }

        private X509Certificate2 Issue(string name, string[]? usages, bool critical, DateTimeOffset? from = null, DateTimeOffset? to = null, bool rsa = false)
        {
            using var ecdsa = rsa ? null : ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var rsaKey = rsa ? TestRsa.Create(2048) : null;
            var request = rsa ? new CertificateRequest(name, rsaKey!, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                : new CertificateRequest(name, ecdsa!, HashAlgorithmName.SHA256);
            if (usages != null)
            {
                var oids = new OidCollection();
                foreach (var usage in usages) oids.Add(new Oid(usage));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical));
            }
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            var serial = RandomNumberGenerator.GetBytes(8);
            serial[0] = (byte)(serial[0] & 0x7F | 0x01);
            using var issued = request.Create(Ca.SubjectName, X509SignatureGenerator.CreateForECDsa(_caKey), from ?? Now.AddYears(-1), to ?? Now.AddYears(1), serial);
            return rsa ? issued.CopyWithPrivateKey(rsaKey!) : issued.CopyWithPrivateKey(ecdsa!);
        }
    }

    // ----- building tokens -----

    /// <summary>
    /// An optional value: null stays null. A null array converted to <see cref="ReadOnlyMemory{T}"/>? is an empty value,
    /// also as the result of a conditional expression whose type is the array.
    /// </summary>
    private static ReadOnlyMemory<byte>? Optional(byte[]? bytes)
    {
        if (bytes == null) return null;
        return bytes;
    }

    private static ReadOnlyMemory<byte>? OptionalHex(string? hex) => Optional(hex == null ? null : Convert.FromHexString(hex));

    private static byte[] Serial()
    {
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = (byte)(serial[0] & 0x7F | 0x01);
        return serial;
    }

    /// <summary>A TSTInfo, encoded by .NET.</summary>
    private static byte[] TstInfo(byte[]? hash = null, string hashOid = OidSha256, DateTimeOffset? time = null, byte[]? nonce = null, bool rich = false,
        byte[]? serial = null) =>
        new Rfc3161TimestampTokenInfo(new Oid("1.2.3.4.5"), new Oid(hashOid), hash ?? Hash, serial ?? Serial(), time ?? Now,
            accuracyInMicroseconds: rich ? 1_234_567 : null, isOrdering: rich, nonce: Optional(nonce),
            timestampAuthorityName: Optional(rich ? AuthorityName() : null), extensions: rich ? Extensions() : null).Encode();

    private static byte[] AuthorityName()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
            writer.WriteEncodedValue(new X500DistinguishedName("CN=Time-stamping authority").RawData);
        return writer.Encode();
    }

    private static X509ExtensionCollection Extensions() => [new X509Extension("1.2.3.4.6", [0x05, 0x00], false)];

    /// <summary>A signing-certificate(-v2) attribute (RFC 2634, RFC 5035) for <paramref name="certificate"/>.</summary>
    private static AsnEncodedData Ess(X509Certificate2 certificate, bool v2, string? hashOid = null, bool issuerSerial = true, bool wrongSerial = false,
        X509Certificate2? hashOf = null, bool twoNames = false)
    {
        string algorithm = hashOid ?? (v2 ? OidSha256 : OidSha1);
        byte[] hash = algorithm switch
        {
            OidSha1 => SHA1.HashData((hashOf ?? certificate).RawData),
            OidSha256 => SHA256.HashData((hashOf ?? certificate).RawData),
            OidSha384 => SHA384.HashData((hashOf ?? certificate).RawData),
            _ => SHA512.HashData((hashOf ?? certificate).RawData),
        };
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            if (v2 && algorithm != OidSha256)
                using (writer.PushSequence()) writer.WriteObjectIdentifier(algorithm);
            writer.WriteOctetString(hash);
            if (issuerSerial)
                using (writer.PushSequence())
                {
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
                            writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        if (twoNames)
                            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
                                writer.WriteEncodedValue(certificate.IssuerName.RawData);
                    }
                    var serial = certificate.SerialNumberBytes.ToArray();
                    if (wrongSerial) serial[^1] ^= 1;
                    writer.WriteInteger(serial);
                }
        }
        return new AsnEncodedData(v2 ? CmsBuilder.OidSigningCertificateV2 : OidSigningCertificate, writer.Encode());
    }

    /// <summary>A time-stamp token: <paramref name="content"/> signed by <paramref name="signer"/> with a signing-certificate-v2 attribute, unless <paramref name="configure"/> changes it.</summary>
    private static byte[] Sign(byte[] content, X509Certificate2 signer, Action<CmsSigner>? configure = null, string contentType = OidTstInfo,
        X509Certificate2? secondSigner = null)
    {
        var cms = new SignedCms(new ContentInfo(new Oid(contentType), content), detached: false);
        CmsSigner Signer(X509Certificate2 certificate)
        {
            var result = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate)
            {
                IncludeOption = X509IncludeOption.EndCertOnly,
                DigestAlgorithm = new Oid(OidSha256),
            };
            result.SignedAttributes.Add(Ess(certificate, v2: true));
            return result;
        }
        var first = Signer(signer);
        configure?.Invoke(first);
        cms.ComputeSignature(first, silent: true);
        if (secondSigner != null) cms.ComputeSignature(Signer(secondSigner), silent: true);
        return cms.Encode();
    }

    private static void Clear(CryptographicAttributeObjectCollection attributes)
    {
        while (attributes.Count > 0) attributes.Remove(attributes[0]);
    }

    private static void Only(CmsSigner signer, params AsnEncodedData[] attributes)
    {
        Clear(signer.SignedAttributes);
        foreach (var attribute in attributes) signer.SignedAttributes.Add(attribute);
    }

    /// <summary>The TSTInfo with version 2 (its first INTEGER, after the SEQUENCE header).</summary>
    private static byte[] Version2(byte[] info)
    {
        int at = info.AsSpan().IndexOf(new byte[] { 0x02, 0x01, 0x01 });
        Assert.InRange(at, 2, 3);
        info[at + 2] = 0x02;
        return info;
    }

    private static byte[] FlipLast(byte[] token)
    {
        token[^1] ^= 0x01;
        return token;
    }

    /// <summary>The token with the first occurrence of <paramref name="pattern"/> changed.</summary>
    private static byte[] Tamper(byte[] token, byte[] pattern)
    {
        int at = token.AsSpan().IndexOf(pattern);
        Assert.True(at >= 0);
        var copy = (byte[])token.Clone();
        copy[at + pattern.Length - 1] ^= 0x01;
        return copy;
    }

    private static readonly Lazy<Dictionary<string, Func<byte[]>>> TokenCases = new(() =>
    {
        var p = Keys.Value;
        var serial = Serial();
        var cases = new Dictionary<string, Func<byte[]>>
        {
            ["valid"] = () => Sign(TstInfo(), p.Tsa),
            ["without certificates"] = () => Sign(TstInfo(), p.Tsa, s => s.IncludeOption = X509IncludeOption.None),
            ["with the CA certificate too"] = () => Sign(TstInfo(), p.Tsa, s => s.Certificates.Add(p.Ca)),
            ["with an unrelated certificate only"] = () => Sign(TstInfo(), p.Tsa, s => { s.IncludeOption = X509IncludeOption.None; s.Certificates.Add(p.Other); }),
            ["signing-certificate v1"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: false))),
            ["signing-certificate v1 and v2"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: false), Ess(p.Tsa, v2: true))),
            ["no signing-certificate attribute"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, new Pkcs9SigningTime(Now.UtcDateTime))),
            ["no signed attributes"] = () => Sign(TstInfo(), p.Tsa, s => Clear(s.SignedAttributes)),
            ["v2 with SHA-512"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: true, OidSha512))),
            ["v2 with SHA-256 named"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, new AsnEncodedData(CmsBuilder.OidSigningCertificateV2,
                CmsBuilder.SigningCertificateV2(p.Tsa)))),
            ["v2 without issuer and serial"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: true, issuerSerial: false))),
            ["v2 with two issuer names"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: true, twoNames: true))),
            ["v2 hash of another certificate"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: true, hashOf: p.Other))),
            ["v2 wrong serial"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: true, wrongSerial: true))),
            ["v2 wrong serial, without certificates"] = () => Sign(TstInfo(), p.Tsa, s =>
            {
                s.IncludeOption = X509IncludeOption.None;
                Only(s, Ess(p.Tsa, v2: true, wrongSerial: true));
            }),
            ["v1 wrong serial, without certificates"] = () => Sign(TstInfo(), p.Tsa, s =>
            {
                s.IncludeOption = X509IncludeOption.None;
                Only(s, Ess(p.Tsa, v2: false, wrongSerial: true));
            }),
            ["v2 twice"] = () => Sign(TstInfo(), p.Tsa, s => Only(s, Ess(p.Tsa, v2: true), Ess(p.Tsa, v2: true, issuerSerial: false))),
            ["signer by key identifier"] = () => Sign(TstInfo(), p.Tsa, s => s.SignerIdentifierType = SubjectIdentifierType.SubjectKeyIdentifier),
            ["signer by key identifier, without certificates"] = () => Sign(TstInfo(), p.Tsa, s =>
            {
                s.SignerIdentifierType = SubjectIdentifierType.SubjectKeyIdentifier;
                s.IncludeOption = X509IncludeOption.None;
            }),
            ["usage not critical"] = () => Sign(TstInfo(), p.TsaNonCritical),
            ["no extended key usage"] = () => Sign(TstInfo(), p.TsaWithoutUsage),
            ["usage for servers"] = () => Sign(TstInfo(), p.TsaForServers),
            ["usage for time-stamping and servers"] = () => Sign(TstInfo(), p.TsaForBoth),
            ["usage not critical, without certificates"] = () => Sign(TstInfo(), p.TsaNonCritical, s => s.IncludeOption = X509IncludeOption.None),
            ["certificate expired at the time"] = () => Sign(TstInfo(), p.TsaExpired),
            ["time before the certificate"] = () => Sign(TstInfo(time: p.Tsa.NotBefore.ToUniversalTime().AddSeconds(-1)), p.Tsa),
            ["time at the end of the certificate"] = () => Sign(TstInfo(time: p.Tsa.NotAfter.ToUniversalTime()), p.Tsa),
            ["time just after the certificate"] = () => Sign(TstInfo(time: p.Tsa.NotAfter.ToUniversalTime().AddMilliseconds(500)), p.Tsa),
            ["two signers"] = () => Sign(TstInfo(), p.Tsa, secondSigner: p.TsaForBoth),
            // the last byte of the token is the last of the signature (there are no unsigned attributes)
            ["wrong signature"] = () => FlipLast(Sign(TstInfo(), p.Tsa)),
            ["wrong signature, without certificates"] = () => FlipLast(Sign(TstInfo(), p.Tsa, s => s.IncludeOption = X509IncludeOption.None)),
            ["wrong RSA signature"] = () => FlipLast(Sign(TstInfo(), p.TsaRsa)),
            ["tampered content"] = () => Tamper(Sign(TstInfo(serial: serial), p.Tsa), serial),
            ["tampered content, without certificates"] = () => Tamper(Sign(TstInfo(serial: serial), p.Tsa, s => s.IncludeOption = X509IncludeOption.None), serial),
            ["content type data"] = () => Sign(TstInfo(), p.Tsa, contentType: OidData),
            ["content not a TSTInfo"] = () => Sign([0x04, 0x01, 0x00], p.Tsa),
            // as SignedCms of .NET Framework writes it
            ["content without the OCTET STRING (PKCS #7)"] = () => TimestampTokens.Pkcs7(TstInfo(), p.TsaRsa),
            ["nonce"] = () => Sign(TstInfo(nonce: [0x01, 0x02, 0x03]), p.Tsa),
            ["nonce with the high bit"] = () => Sign(TstInfo(nonce: [0x00, 0x80, 0x01]), p.Tsa),
            ["accuracy, ordering, authority name and extensions"] = () => Sign(TstInfo(rich: true), p.Tsa),
            ["RSA authority"] = () => Sign(TstInfo(), p.TsaRsa),
            ["digest SHA-512"] = () => Sign(TstInfo(), p.Tsa, s => s.DigestAlgorithm = new Oid(OidSha512)),
            ["imprint SHA-384"] = () => Sign(TstInfo(SHA384.HashData(Data), OidSha384), p.Tsa),
            ["imprint SHA-1"] = () => Sign(TstInfo(SHA1.HashData(Data), OidSha1), p.Tsa),
            ["imprint of an unknown algorithm"] = () => Sign(TstInfo(Hash, "1.2.3.4.7"), p.Tsa),
            ["trailing data"] = () => [.. Sign(TstInfo(), p.Tsa), 0x05, 0x00],
            ["version 2"] = () => Sign(Version2(TstInfo()), p.Tsa),
        };
        return cases;
    });

    public static TheoryData<string> TokenNames() => new(TokenCases.Value.Keys);

    // ----- what each implementation makes of a token -----

    private static string Hex(ReadOnlyMemory<byte>? bytes) => bytes is { } b ? Convert.ToHexString(b.Span) : "-";

    private static string Thumb(X509Certificate2? certificate) => certificate?.Thumbprint[..8] ?? "-";

    private static string Attempt(Func<string> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    /// <summary>The candidate lists, in an order in which a remembered signer certificate would show.</summary>
    private static X509Certificate2[][] Candidates(Pki p) => [[], [p.Tsa], [], [p.Other], [p.Other, p.TsaRsa, p.Tsa], [p.TsaNonCritical]];

    private static (byte[] Hash, Oid Oid) Imprint(string? hashOid) => hashOid switch
    {
        OidSha384 => (SHA384.HashData(Data), new Oid(OidSha384)),
        OidSha1 => (SHA1.HashData(Data), new Oid(OidSha1)),
        null => (Hash, new Oid(OidSha256)),
        _ => (Hash, new Oid(hashOid)),
    };

    private static string WithDotNet(byte[] encoded)
    {
        var p = Keys.Value;
        if (!Rfc3161TimestampToken.TryDecode(encoded, out var token, out int consumed)) return "not decoded";
        var info = token.TokenInfo;
        var text = new StringBuilder($"consumed {consumed}; v{info.Version} {info.PolicyId.Value} {info.HashAlgorithmId.Value} {Hex(info.GetMessageHash())} "
            + $"{Hex(info.GetSerialNumber())} {info.Timestamp:O} {info.AccuracyInMicroseconds} {info.IsOrdering} {Hex(info.GetNonce())} "
            + $"{Hex(info.GetTimestampAuthorityName())} {info.HasExtensions} {info.GetExtensions().Count}");
        var (hash, oid) = Imprint(info.HashAlgorithmId.Value);
        foreach (var extra in Candidates(p))
            text.Append("; hash [" + string.Join(",", extra.Select(Thumb)) + "] " + Attempt(() =>
                token.VerifySignatureForHash(hash, oid, out var signer, extra.Length == 0 ? null : [.. extra]) + " " + Thumb(signer)));
        text.Append("; other hash " + Attempt(() => token.VerifySignatureForHash(SHA256.HashData(hash), oid, out _, [p.Tsa]).ToString()));
        text.Append("; other algorithm " + Attempt(() => token.VerifySignatureForHash(hash, new Oid(OidSha512), out _, [p.Tsa]).ToString()));
        text.Append("; data " + Attempt(() => token.VerifySignatureForData(Data, out var signer, [p.Tsa]) + " " + Thumb(signer)));
        text.Append("; other data " + Attempt(() => token.VerifySignatureForData([.. Data, 0x00], out _, [p.Tsa]).ToString()));
        return text.ToString();
    }

    private static string WithManaged(byte[] encoded)
    {
        var p = Keys.Value;
        if (!Managed.Rfc3161TimestampToken.TryDecode(encoded, out var token, out int consumed)) return "not decoded";
        var info = token.TokenInfo;
        var text = new StringBuilder($"consumed {consumed}; v{info.Version} {info.PolicyId.Value} {info.HashAlgorithmId.Value} {Hex(info.GetMessageHash())} "
            + $"{Hex(info.GetSerialNumber())} {info.Timestamp:O} {info.AccuracyInMicroseconds} {info.IsOrdering} {Hex(info.GetNonce())} "
            + $"{Hex(info.GetTimestampAuthorityName())} {info.HasExtensions} {info.GetExtensions().Count}");
        var (hash, oid) = Imprint(info.HashAlgorithmId.Value);
        foreach (var extra in Candidates(p))
            text.Append("; hash [" + string.Join(",", extra.Select(Thumb)) + "] " + Attempt(() =>
                token.VerifySignatureForHash(hash, oid, out var signer, extra.Length == 0 ? null : [.. extra]) + " " + Thumb(signer)));
        text.Append("; other hash " + Attempt(() => token.VerifySignatureForHash(SHA256.HashData(hash), oid, out _, [p.Tsa]).ToString()));
        text.Append("; other algorithm " + Attempt(() => token.VerifySignatureForHash(hash, new Oid(OidSha512), out _, [p.Tsa]).ToString()));
        text.Append("; data " + Attempt(() => token.VerifySignatureForData(Data, out var signer, [p.Tsa]) + " " + Thumb(signer)));
        text.Append("; other data " + Attempt(() => token.VerifySignatureForData([.. Data, 0x00], out _, [p.Tsa]).ToString()));
        return text.ToString();
    }

    [Theory]
    [MemberData(nameof(TokenNames))]
    public void ReadsAndChecksTokensAsDotNet(string name)
    {
        var token = TokenCases.Value[name]();
        Assert.Equal(WithDotNet(token), WithManaged(token));
    }

    [Fact]
    public void DamagedTokensAreReadAsDotNetReadsThem()
    {
        var p = Keys.Value;
        var random = new Random(3161);
        var differences = new List<string>();
        foreach (var token in new[] { Sign(TstInfo(rich: true), p.Tsa), Sign(TstInfo(nonce: [0x07]), p.Tsa, s => s.IncludeOption = X509IncludeOption.None) })
            for (int i = 0; i < 300; i++)
            {
                var damaged = Mutate(token, random);
                string expected = WithDotNet(damaged), actual = WithManaged(damaged);
                if (expected != actual) differences.Add($"{Convert.ToHexString(damaged)}\n  .NET:    {expected}\n  managed: {actual}");
            }
        Assert.True(differences.Count == 0, $"{differences.Count} differences:\n" + string.Join("\n", differences.Take(5)));
    }

    // ----- TSTInfo -----

    private static string Info(Rfc3161TimestampTokenInfo info, int consumed) =>
        $"consumed {consumed}; v{info.Version} {info.PolicyId.Value} {info.HashAlgorithmId.Value} {Hex(info.GetMessageHash())} {Hex(info.GetSerialNumber())} "
        + $"{info.Timestamp:O} {info.AccuracyInMicroseconds} {info.IsOrdering} {Hex(info.GetNonce())} {Hex(info.GetTimestampAuthorityName())} "
        + $"{info.HasExtensions} {string.Join(",", info.GetExtensions().Select(e => $"{e.Oid!.Value}/{e.Critical}/{Convert.ToHexString(e.RawData)}"))} "
        + Convert.ToHexString(info.Encode());

    private static string Info(Managed.Rfc3161TimestampTokenInfo info, int consumed) =>
        $"consumed {consumed}; v{info.Version} {info.PolicyId.Value} {info.HashAlgorithmId.Value} {Hex(info.GetMessageHash())} {Hex(info.GetSerialNumber())} "
        + $"{info.Timestamp:O} {info.AccuracyInMicroseconds} {info.IsOrdering} {Hex(info.GetNonce())} {Hex(info.GetTimestampAuthorityName())} "
        + $"{info.HasExtensions} {string.Join(",", info.GetExtensions().Select(e => $"{e.Oid!.Value}/{e.Critical}/{Convert.ToHexString(e.RawData)}"))} "
        + Convert.ToHexString(info.Encode());

    private static string DecodeWithDotNet(byte[] encoded) =>
        Attempt(() => Rfc3161TimestampTokenInfo.TryDecode(encoded, out var info, out int consumed) ? Info(info, consumed) : "not decoded");

    private static string DecodeWithManaged(byte[] encoded) =>
        Attempt(() => Managed.Rfc3161TimestampTokenInfo.TryDecode(encoded, out var info, out int consumed) ? Info(info, consumed) : "not decoded");

    /// <summary>
    /// The TSTInfos to decode, by name. The theory gets the name, not the encoding: the encodings hold a random serial
    /// number and the time, so a test runner that finds the cases in one process and runs them in another (Stryker)
    /// would run other cases than it found.
    /// </summary>
    private static readonly Lazy<Dictionary<string, byte[]>> TokenInfos = new(() => new Dictionary<string, byte[]>
    {
        ["plain"] = TstInfo(),
        ["all optional fields"] = TstInfo(rich: true),
        ["nonce with a leading zero"] = TstInfo(nonce: [0x00, 0xFF]),
        ["time in 2049"] = TstInfo(time: new DateTimeOffset(2049, 12, 31, 23, 59, 59, 999, TimeSpan.Zero)),
        ["trailing byte"] = [.. TstInfo(), 0x00],
        ["version 2"] = Version2(TstInfo()),
    });

    public static TheoryData<string> TokenInfoCases() => new(TokenInfos.Value.Keys);

    /// <summary>A TSTInfo with an accuracy of these values (null: absent).</summary>
    private static byte[] WithAccuracy(long? seconds, long? millis, long? micros)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            writer.WriteObjectIdentifier("1.2.3.4.5");
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(OidSha256);
                    writer.WriteNull();
                }
                writer.WriteOctetString(Hash);
            }
            writer.WriteInteger(Serial());
            writer.WriteGeneralizedTime(Now, omitFractionalSeconds: true);
            using (writer.PushSequence())
            {
                if (seconds is { } s) writer.WriteInteger(s);
                if (millis is { } ms) writer.WriteInteger(ms, new Asn1Tag(TagClass.ContextSpecific, 0));
                if (micros is { } us) writer.WriteInteger(us, new Asn1Tag(TagClass.ContextSpecific, 1));
            }
        }
        return writer.Encode();
    }

    public static TheoryData<long?, long?, long?> Accuracies() => new()
    {
        { null, null, null },
        { 0, null, null },
        { int.MaxValue, 999, 999 },
        { int.MaxValue + 1L, null, null },
        { -1, null, null },
        { null, 0, null },
        { null, 1, 1 },
        { null, 1000, null },
        { null, -1, null },
        { null, null, 0 },
        { null, null, 1000 },
        { null, null, -1 },
        { 5, int.MaxValue + 1L, null },
        { int.MinValue, null, null },
        { 0, 0, 0 },
        { 0, 999, 0 },
        { null, null, 999 },
        { 1, null, int.MaxValue + 1L },
    };

    [Theory]
    [MemberData(nameof(Accuracies))]
    public void DecodesAccuraciesAsDotNet(long? seconds, long? millis, long? micros)
    {
        var encoded = WithAccuracy(seconds, millis, micros);
        Assert.Equal(DecodeWithDotNet(encoded), DecodeWithManaged(encoded));
    }

    [Theory]
    [MemberData(nameof(TokenInfoCases))]
    public void DecodesTokenInfosAsDotNet(string name)
    {
        var encoded = TokenInfos.Value[name];
        Assert.Equal(DecodeWithDotNet(encoded), DecodeWithManaged(encoded));
    }

    [Fact]
    public void DamagedTokenInfosAreDecodedAsDotNetDecodesThem()
    {
        var random = new Random(2442);
        var differences = new List<string>();
        foreach (var info in new[] { TstInfo(), TstInfo(rich: true), TstInfo(nonce: [0x80]) })
            for (int i = 0; i < 600; i++)
            {
                var damaged = Mutate(info, random);
                string expected = DecodeWithDotNet(damaged), actual = DecodeWithManaged(damaged);
                if (expected != actual) differences.Add($"{Convert.ToHexString(damaged)}\n  .NET:    {expected}\n  managed: {actual}");
            }
        Assert.True(differences.Count == 0, $"{differences.Count} differences:\n" + string.Join("\n", differences.Take(5)));
    }

    public static TheoryData<long?, bool, string?> TokenInfoValues() => new()
    {
        { null, false, null },
        { null, false, "" },
        { null, false, "00" },
        { null, false, "0000" },
        { null, false, "80" },
        { 0, false, "01" },
        { 999, true, "00FF" },
        { 1000, false, "7F" },
        { 1_000_000, false, null },
        { 123_456_789, true, "0102030405060708090A" },
        { int.MaxValue * 1_000_000L + 999_999, false, null },
        { (int.MaxValue + 1L) * 1_000_000, false, null },
        { long.MaxValue, false, null },
        { -1, false, null },
    };

    [Theory]
    [MemberData(nameof(TokenInfoValues))]
    public void EncodesTokenInfosAsDotNet(long? accuracy, bool ordering, string? nonce)
    {
        var serial = Serial();
        var nonceBytes = OptionalHex(nonce);
        string expected = Attempt(() => Convert.ToHexString(new Rfc3161TimestampTokenInfo(new Oid("1.2.3.4.5"), new Oid(OidSha256), Hash, serial, Now,
            accuracy, ordering, nonceBytes, AuthorityName(), Extensions()).Encode()));
        string actual = Attempt(() => Convert.ToHexString(new Managed.Rfc3161TimestampTokenInfo(new Oid("1.2.3.4.5"), new Oid(OidSha256), Hash, serial, Now,
            accuracy, ordering, nonceBytes, AuthorityName(), Extensions()).Encode()));
        Assert.Equal(expected, actual);
    }

    // ----- requests and responses -----

    public static TheoryData<string, string?, string?, bool> Requests() => new()
    {
        { "SHA256", null, null, false },
        { "SHA256", null, null, true },
        { "SHA256", "", "1.2.3.4.5", true },
        { "SHA1", "00", null, false },
        { "SHA384", "000001", null, true },
        { "SHA512", "80", null, false },
        { "MD5", "0080", null, false },
        { "SHA256", "FF01", null, false },
        { "SHA256", "0000", null, false },
        { "SHA256", "7F00", null, false },
        { "SHA3-256", null, null, false },
        { "SHA3-384", null, null, false },
        { "SHA3-512", null, null, false },
        { "sha256", null, null, false },
        { "", null, null, false },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void RequestsAsDotNet(string algorithm, string? nonce, string? policy, bool certificates)
    {
        var nonceBytes = OptionalHex(nonce);
        var hash = SHA256.HashData(Data);
        var policyId = policy == null ? null : new Oid(policy);
        // extensions: none, or with a nonce some (and an empty collection when there is none either)
        X509ExtensionCollection? extensions = nonce == null ? null : certificates ? Extensions() : [];
        string expected = Attempt(() =>
        {
            var request = Rfc3161TimestampRequest.CreateFromHash(hash, new HashAlgorithmName(algorithm), policyId, nonceBytes, certificates, extensions);
            return $"{Convert.ToHexString(request.Encode())} {Hex(request.GetNonce())} {request.HashAlgorithmId.Value} {request.RequestedPolicyId?.Value} "
                + $"{request.RequestSignerCertificate} {request.HasExtensions} {request.Version}";
        });
        string actual = Attempt(() =>
        {
            var request = Managed.Rfc3161TimestampRequest.CreateFromHash(hash, new HashAlgorithmName(algorithm), policyId, nonceBytes, certificates, extensions);
            return $"{Convert.ToHexString(request.Encode())} {Hex(request.GetNonce())} {request.HashAlgorithmId.Value} {request.RequestedPolicyId?.Value} "
                + $"{request.RequestSignerCertificate} {request.HasExtensions} {request.Version}";
        });
        Assert.Equal(expected, actual);
    }

    /// <summary>A TimeStampResp (RFC 3161, 2.4.2).</summary>
    private static byte[] Response(int status, byte[]? token, bool text = false, bool failure = false)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteInteger(status);
                if (text)
                    using (writer.PushSequence()) writer.WriteCharacterString(UniversalTagNumber.UTF8String, "status text");
                if (failure) writer.WriteBitString([0x80], 7);
            }
            if (token != null) writer.WriteEncodedValue(token);
        }
        return writer.Encode();
    }

    private static readonly Lazy<Dictionary<string, Func<(byte[] Response, byte[]? Nonce, bool Certificates)>>> ResponseCases = new(() =>
    {
        var p = Keys.Value;
        byte[] nonce = [0x01, 0x02];
        byte[] WithCertificate(byte[]? tokenNonce = null, byte[]? hash = null, string hashOid = OidSha256) =>
            Sign(TstInfo(hash, hashOid, nonce: tokenNonce), p.Tsa);
        byte[] WithoutCertificate(byte[]? tokenNonce = null) =>
            Sign(TstInfo(nonce: tokenNonce), p.Tsa, s => s.IncludeOption = X509IncludeOption.None);
        return new Dictionary<string, Func<(byte[], byte[]?, bool)>>
        {
            ["granted"] = () => (Response(0, WithCertificate(nonce)), nonce, true),
            ["granted with modifications"] = () => (Response(1, WithCertificate(nonce), text: true), nonce, true),
            ["granted without nonce"] = () => (Response(0, WithCertificate()), null, true),
            ["granted, certificate not requested"] = () => (Response(0, WithoutCertificate(nonce)), nonce, false),
            ["certificate requested, not sent"] = () => (Response(0, WithoutCertificate(nonce)), nonce, true),
            ["certificate sent, not requested"] = () => (Response(0, WithCertificate(nonce)), nonce, false),
            ["rejected"] = () => (Response(2, null, text: true, failure: true), nonce, true),
            ["rejected with a token"] = () => (Response(2, WithCertificate(nonce)), nonce, true),
            ["waiting"] = () => (Response(3, null), nonce, true),
            ["unknown status"] = () => (Response(6, WithCertificate(nonce)), nonce, true),
            ["granted without a token"] = () => (Response(0, null), nonce, true),
            ["nonce missing"] = () => (Response(0, WithCertificate()), nonce, true),
            ["other nonce"] = () => (Response(0, WithCertificate([0x01, 0x03])), nonce, true),
            ["nonce not requested"] = () => (Response(0, WithCertificate(nonce)), null, true),
            ["nonce with leading zeros in the request"] = () => (Response(0, WithCertificate([0x05])), [0x00, 0x00, 0x05], true),
            ["nonce with the high bit"] = () => (Response(0, WithCertificate([0x00, 0x80])), [0x80], true),
            ["other hash"] = () => (Response(0, WithCertificate(nonce, SHA256.HashData(Hash))), nonce, true),
            ["other hash algorithm"] = () => (Response(0, WithCertificate(nonce, Hash, OidSha512)), nonce, true),
            ["token that is not valid"] = () => (Response(0, Sign(TstInfo(nonce: nonce), p.TsaForServers)), nonce, true),
            ["trailing data"] = () => ([.. Response(0, WithCertificate(nonce)), 0x05, 0x00], nonce, true),
            ["token of version 2"] = () => (Response(0, Sign(Version2(TstInfo(nonce: nonce)), p.Tsa)), nonce, true),
            ["not DER"] = () => ([0x30, 0x80, 0x30, 0x03, 0x02, 0x01, 0x00, 0x00, 0x00], nonce, true),
            ["status not an integer"] = () => ([0x30, 0x05, 0x30, 0x03, 0x04, 0x01, 0x00], nonce, true),
            ["empty"] = () => ([], nonce, true),
        };
    });

    public static TheoryData<string> ResponseNames() => new(ResponseCases.Value.Keys);

    [Theory]
    [MemberData(nameof(ResponseNames))]
    public void AcceptsResponsesAsDotNet(string name)
    {
        var (response, nonce, certificates) = ResponseCases.Value[name]();
        var nonceBytes = Optional(nonce);
        string expected = Attempt(() =>
        {
            var token = Rfc3161TimestampRequest.CreateFromHash(Hash, HashAlgorithmName.SHA256, nonce: nonceBytes, requestSignerCertificates: certificates)
                .ProcessResponse(response, out int consumed);
            return $"consumed {consumed}, serial {Hex(token.TokenInfo.GetSerialNumber())}";
        });
        string actual = Attempt(() =>
        {
            var token = Managed.Rfc3161TimestampRequest.CreateFromHash(Hash, HashAlgorithmName.SHA256, nonce: nonceBytes, requestSignerCertificates: certificates)
                .ProcessResponse(response, out int consumed);
            return $"consumed {consumed}, serial {Hex(token.TokenInfo.GetSerialNumber())}";
        });
        Assert.Equal(expected, actual);
    }

    // ----- damage -----

    /// <summary>Damage of one of four kinds: a changed byte, a cut, an inserted byte, a removed byte.</summary>
    private static byte[] Mutate(byte[] data, Random random)
    {
        var result = new List<byte>(data);
        int at = random.Next(data.Length);
        switch (random.Next(4))
        {
            case 0:
                result[at] ^= (byte)(1 << random.Next(8));
                break;
            case 1:
                result.RemoveRange(at, result.Count - at);
                break;
            case 2:
                result.Insert(at, (byte)random.Next(256));
                break;
            default:
                result.RemoveAt(at);
                break;
        }
        return [.. result];
    }
}
#endif
