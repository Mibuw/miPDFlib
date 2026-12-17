// netstandard2.0: the RFC 3161 time-stamp types, which System.Security.Cryptography.Pkcs has for netstandard2.1 and
// .NET only. Same names and members as there, so the code that uses them is the same on every target framework.
// The .NET builds compile them too, in a namespace of their own, so the tests can compare them with those of .NET.
using System.Diagnostics.CodeAnalysis;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Signatures;

#if NETSTANDARD2_0
namespace System.Security.Cryptography.Pkcs
#else
namespace MiPdf.Polyfills.Rfc3161
#endif
{
    internal static class Optional
    {
        /// <summary>
        /// An optional value that is null without the array: a null array converted to ReadOnlyMemory&lt;byte&gt;? is
        /// an empty value, not null (also as the result of a conditional expression whose type is the array).
        /// </summary>
        public static ReadOnlyMemory<byte>? Of(byte[]? bytes)
        {
            if (bytes == null) return null;
            return bytes;
        }
    }

    internal static class GeneralNames
    {
        private static Asn1Tag Context(int tag, bool constructed = false) => new(TagClass.ContextSpecific, tag, constructed);

        /// <summary>Checks a GeneralName (RFC 5280, 4.2.1.6) as .NET decodes it, with the rules of DER.</summary>
        /// <exception cref="AsnContentException">It is not one.</exception>
        public static void Check(ReadOnlyMemory<byte> encoded)
        {
            var reader = new AsnReader(encoded, AsnEncodingRules.DER);
            var tag = reader.PeekTag();
            if (tag.TagClass != TagClass.ContextSpecific) throw new AsnContentException("The GeneralName has an unknown tag.");
            switch (tag.TagValue)
            {
                case 0: // otherName
                    var other = reader.ReadSequence(Context(0));
                    other.ReadObjectIdentifier();
                    var value = other.ReadSequence(Context(0, constructed: true));
                    value.ReadEncodedValue();
                    value.ThrowIfNotEmpty();
                    other.ThrowIfNotEmpty();
                    break;
                case 1: // rfc822Name
                case 2: // dNSName
                case 6: // uniformResourceIdentifier
                    reader.ReadCharacterString(UniversalTagNumber.IA5String, Context(tag.TagValue));
                    break;
                case 3: // x400Address
                    reader.ReadEncodedValue();
                    break;
                case 4: // directoryName
                    var name = reader.ReadSequence(Context(4, constructed: true));
                    name.ReadEncodedValue();
                    name.ThrowIfNotEmpty();
                    break;
                case 5: // ediPartyName
                    var party = reader.ReadSequence(Context(5));
                    if (party.HasData && party.PeekTag().HasSameClassAndValue(Context(0)))
                        DirectoryString(party.ReadSequence(Context(0, constructed: true)));
                    DirectoryString(party.ReadSequence(Context(1, constructed: true)));
                    party.ThrowIfNotEmpty();
                    break;
                case 7: // iPAddress
                    reader.ReadOctetString(Context(7));
                    break;
                case 8: // registeredID
                    reader.ReadObjectIdentifier(Context(8));
                    break;
                default:
                    throw new AsnContentException("The GeneralName has an unknown tag.");
            }
            reader.ThrowIfNotEmpty();
        }

        private static void DirectoryString(AsnReader reader)
        {
            var tag = reader.PeekTag();
            if (tag.TagClass != TagClass.Universal) throw new AsnContentException("The DirectoryString has an unknown tag.");
            switch ((UniversalTagNumber)tag.TagValue)
            {
                case UniversalTagNumber.PrintableString:
                case UniversalTagNumber.UTF8String:
                case UniversalTagNumber.BMPString:
                    reader.ReadCharacterString((UniversalTagNumber)tag.TagValue);
                    break;
                case UniversalTagNumber.T61String:
                case UniversalTagNumber.UniversalString:
                    reader.ReadEncodedValue();
                    break;
                default:
                    throw new AsnContentException("The DirectoryString has an unknown tag.");
            }
            reader.ThrowIfNotEmpty();
        }
    }

    /// <summary>The TSTInfo of a time-stamp token (RFC 3161, 2.4.2).</summary>
    internal sealed class Rfc3161TimestampTokenInfo
    {
        private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0);
        private static readonly Asn1Tag Context1 = new(TagClass.ContextSpecific, 1);
        private static readonly Asn1Tag Explicit0 = new(TagClass.ContextSpecific, 0, isConstructed: true);
        private static readonly Asn1Tag Implicit1 = new(TagClass.ContextSpecific, 1, isConstructed: true);

        private readonly byte[] _messageHash;
        private readonly byte[] _serialNumber;
        private readonly byte[]? _nonce;
        private readonly byte[]? _tsaName;
        private readonly X509ExtensionCollection? _extensions;
        private readonly byte[] _encoded;

        public Rfc3161TimestampTokenInfo(Oid policyId, Oid hashAlgorithmId, ReadOnlyMemory<byte> messageHash, ReadOnlyMemory<byte> serialNumber,
            DateTimeOffset timestamp, long? accuracyInMicroseconds = null, bool isOrdering = false, ReadOnlyMemory<byte>? nonce = null,
            ReadOnlyMemory<byte>? timestampAuthorityName = null, X509ExtensionCollection? extensions = null)
        {
            if (accuracyInMicroseconds < 0) throw new ArgumentOutOfRangeException(nameof(accuracyInMicroseconds));
            PolicyId = policyId ?? throw new ArgumentNullException(nameof(policyId));
            HashAlgorithmId = hashAlgorithmId ?? throw new ArgumentNullException(nameof(hashAlgorithmId));
            _messageHash = messageHash.ToArray();
            _serialNumber = serialNumber.ToArray();
            Timestamp = timestamp.ToUniversalTime();
            AccuracyInMicroseconds = accuracyInMicroseconds;
            IsOrdering = isOrdering;
            _nonce = nonce?.ToArray();
            _tsaName = timestampAuthorityName?.ToArray();
            _extensions = extensions;
            // as in .NET: the values must be encodable (an integer in its shortest form, a GeneralName)
            if (_tsaName != null)
            {
                try
                {
                    GeneralNames.Check(_tsaName);
                }
                catch (AsnContentException ex)
                {
                    throw new CryptographicException("ASN1 corrupted data.", ex);
                }
            }
            _encoded = EncodeFields();
        }

        private Rfc3161TimestampTokenInfo(int version, Oid policyId, Oid hashAlgorithmId, byte[] messageHash, byte[] serialNumber, DateTimeOffset timestamp,
            long? accuracy, bool ordering, byte[]? nonce, byte[]? tsaName, X509ExtensionCollection? extensions, byte[] encoded)
        {
            Version = version;
            _encoded = encoded;
            PolicyId = policyId;
            HashAlgorithmId = hashAlgorithmId;
            _messageHash = messageHash;
            _serialNumber = serialNumber;
            Timestamp = timestamp;
            AccuracyInMicroseconds = accuracy;
            IsOrdering = ordering;
            _nonce = nonce;
            _tsaName = tsaName;
            _extensions = extensions;
        }

        public int Version { get; } = 1;
        public Oid PolicyId { get; }
        public Oid HashAlgorithmId { get; }
        public DateTimeOffset Timestamp { get; }
        public long? AccuracyInMicroseconds { get; }
        public bool IsOrdering { get; }
        public bool HasExtensions => _extensions is { Count: > 0 };

        public ReadOnlyMemory<byte> GetMessageHash() => _messageHash;
        public ReadOnlyMemory<byte> GetSerialNumber() => _serialNumber;
        public ReadOnlyMemory<byte>? GetNonce() => Optional.Of(_nonce);
        public ReadOnlyMemory<byte>? GetTimestampAuthorityName() => Optional.Of(_tsaName);

        public X509ExtensionCollection GetExtensions()
        {
            var copy = new X509ExtensionCollection();
            if (_extensions != null)
                foreach (var extension in _extensions) copy.Add(new X509Extension(extension.Oid!, extension.RawData, extension.Critical));
            return copy;
        }

        /// <summary>The encoding: as .NET does, the decoded one for a decoded TSTInfo.</summary>
        public byte[] Encode() => (byte[])_encoded.Clone();

        private byte[] EncodeFields()
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                writer.WriteObjectIdentifier(PolicyId.Value!);
                using (writer.PushSequence())
                {
                    // as in .NET: with NULL parameters
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(HashAlgorithmId.Value!);
                        writer.WriteNull();
                    }
                    writer.WriteOctetString(_messageHash);
                }
                writer.WriteInteger(_serialNumber);
                writer.WriteGeneralizedTime(Timestamp, omitFractionalSeconds: false);
                if (AccuracyInMicroseconds is { } accuracy)
                    using (writer.PushSequence())
                    {
                        // as .NET: the seconds must fit an int (OverflowException otherwise)
                        int seconds = checked((int)(accuracy / 1_000_000)), millis = (int)(accuracy / 1000 % 1000), micros = (int)(accuracy % 1000);
                        if (seconds != 0) writer.WriteInteger(seconds);
                        if (millis != 0) writer.WriteInteger(millis, Context0);
                        if (micros != 0) writer.WriteInteger(micros, Context1);
                    }
                if (IsOrdering) writer.WriteBoolean(true);
                if (_nonce != null) writer.WriteInteger(_nonce);
                if (_tsaName != null)
                    using (writer.PushSequence(Explicit0)) writer.WriteEncodedValue(_tsaName);
                if (HasExtensions)
                    using (writer.PushSequence(Implicit1))
                        foreach (var extension in _extensions!)
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(extension.Oid!.Value!);
                                if (extension.Critical) writer.WriteBoolean(true);
                                writer.WriteOctetString(extension.RawData);
                            }
            }
            return writer.Encode();
        }

        public bool TryEncode(Span<byte> destination, out int bytesWritten)
        {
            bytesWritten = 0;
            if (_encoded.Length > destination.Length) return false;
            _encoded.CopyTo(destination);
            bytesWritten = _encoded.Length;
            return true;
        }

        public static bool TryDecode(ReadOnlyMemory<byte> encodedBytes, [NotNullWhen(true)] out Rfc3161TimestampTokenInfo? timestampTokenInfo,
            out int bytesConsumed)
        {
            timestampTokenInfo = null;
            bytesConsumed = 0;
            try
            {
                var outer = new AsnReader(encodedBytes, AsnEncodingRules.DER);
                var encoded = outer.PeekEncodedValue();
                var reader = outer.ReadSequence();
                // as .NET: any version that fits an int (which version the caller accepts is up to it)
                if (!reader.TryReadInt32(out int version)) return false;
                var policy = new Oid(reader.ReadObjectIdentifier());
                var imprint = reader.ReadSequence();
                var algorithm = imprint.ReadSequence();
                var hashAlgorithm = new Oid(algorithm.ReadObjectIdentifier());
                if (algorithm.HasData) algorithm.ReadEncodedValue(); // parameters (NULL or absent)
                algorithm.ThrowIfNotEmpty();
                byte[] messageHash = imprint.ReadOctetString();
                imprint.ThrowIfNotEmpty();
                byte[] serialNumber = reader.ReadIntegerBytes().ToArray();
                var genTime = reader.ReadGeneralizedTime();

                long? accuracy = null;
                if (reader.HasData && reader.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
                {
                    var acc = reader.ReadSequence();
                    // as .NET: each value must fit an int, seconds must not be negative, millis and micros are 1..999 (RFC 3161)
                    int? seconds = ReadInt32(acc, Asn1Tag.Integer), millis = ReadInt32(acc, Context0), micros = ReadInt32(acc, Context1);
                    acc.ThrowIfNotEmpty();
                    if (seconds < 0 || millis is < 1 or > 999 || micros is < 1 or > 999) return false;
                    accuracy = (seconds ?? 0) * 1_000_000L + (millis ?? 0) * 1000L + (micros ?? 0);
                }
                bool ordering = reader.HasData && reader.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && reader.ReadBoolean();
                byte[]? nonce = reader.HasData && reader.PeekTag().HasSameClassAndValue(Asn1Tag.Integer) ? reader.ReadIntegerBytes().ToArray() : null;
                byte[]? tsaName = null;
                if (reader.HasData && reader.PeekTag().HasSameClassAndValue(Explicit0))
                {
                    var name = reader.ReadSequence(Explicit0);
                    tsaName = name.ReadEncodedValue().ToArray();
                    name.ThrowIfNotEmpty();
                    GeneralNames.Check(tsaName);
                }
                X509ExtensionCollection? extensions = null;
                if (reader.HasData && reader.PeekTag().HasSameClassAndValue(Implicit1))
                {
                    extensions = new X509ExtensionCollection();
                    var list = reader.ReadSequence(Implicit1);
                    while (list.HasData)
                    {
                        var extension = list.ReadSequence();
                        string oid = extension.ReadObjectIdentifier();
                        bool critical = extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && extension.ReadBoolean();
                        extensions.Add(new X509Extension(oid, extension.ReadOctetString(), critical));
                        extension.ThrowIfNotEmpty();
                    }
                }
                reader.ThrowIfNotEmpty();

                timestampTokenInfo = new Rfc3161TimestampTokenInfo(version, policy, hashAlgorithm, messageHash, serialNumber, genTime, accuracy, ordering,
                    nonce, tsaName, extensions, encoded.ToArray());
                bytesConsumed = encoded.Length;
                return true;
            }
            catch (Exception ex) when (ex is AsnContentException or CryptographicException or OverflowException)
            {
                return false;
            }
        }

        /// <summary>The optional integer with this tag; one that does not fit an int is invalid.</summary>
        private static int? ReadInt32(AsnReader reader, Asn1Tag tag)
        {
            if (!reader.HasData || !reader.PeekTag().HasSameClassAndValue(tag)) return null;
            if (!reader.TryReadInt32(out int value, tag)) throw new AsnContentException();
            return value;
        }
    }

    /// <summary>
    /// An RFC 3161 time-stamp token (2.4.2): a CMS SignedData of a TSTInfo, signed by the time-stamping authority. It
    /// is read and checked as .NET does: exactly one signer, a signing-certificate(-v2) attribute that identifies the
    /// certificate of the authority, which is valid at the time of the stamp, has the critical extended key usage
    /// timeStamping and verifies the signature (with <see cref="CmsVerifier"/>, so RSA, RSASSA-PSS, ECDSA and ML-DSA
    /// work on every platform). The SignedCms of the platform is only what <see cref="AsSignedCms"/> returns.
    /// </summary>
    internal sealed class Rfc3161TimestampToken
    {
        private const string OidSignedData = "1.2.840.113549.1.7.2";
        private const string OidTstInfo = "1.2.840.113549.1.9.16.1.4";
        private const string OidSigningCertificate = "1.2.840.113549.1.9.16.2.12";
        private const string OidTimeStamping = "1.3.6.1.5.5.7.3.8";
        private const string OidExtendedKeyUsage = "2.5.29.37";
        private const string OidSha256 = "2.16.840.1.101.3.4.2.1";

        private static readonly Asn1Tag Explicit0 = new(TagClass.ContextSpecific, 0, isConstructed: true);
        private static readonly Asn1Tag Implicit1 = new(TagClass.ContextSpecific, 1, isConstructed: true);
        private static readonly Asn1Tag DirectoryName = new(TagClass.ContextSpecific, 4, isConstructed: true);
        private static readonly Asn1Tag KeyIdentifier = new(TagClass.ContextSpecific, 0);

        private readonly SignedCms _cms;
        private readonly SignerInfoFields _signerInfo;
        private readonly byte[] _signedContent;
        private readonly EssCertId? _certId;
        private readonly EssCertId? _certIdV2;
        private readonly X509Certificate2? _signerCertificate;

        private Rfc3161TimestampToken(SignedCms cms, SignerInfoFields signerInfo, byte[] signedContent, Rfc3161TimestampTokenInfo tokenInfo,
            EssCertId? certId, EssCertId? certIdV2, X509Certificate2? signerCertificate)
        {
            _cms = cms;
            _signerInfo = signerInfo;
            _signedContent = signedContent;
            TokenInfo = tokenInfo;
            _certId = certId;
            _certIdV2 = certIdV2;
            _signerCertificate = signerCertificate;
        }

        public Rfc3161TimestampTokenInfo TokenInfo { get; }

        public SignedCms AsSignedCms() => _cms;

        public static bool TryDecode(ReadOnlyMemory<byte> encodedBytes, [NotNullWhen(true)] out Rfc3161TimestampToken? token, out int bytesConsumed)
        {
            token = null;
            bytesConsumed = 0;
            try
            {
                var outer = new AsnReader(encodedBytes, AsnEncodingRules.BER);
                var encoded = outer.ReadEncodedValue();
                var contentInfo = new AsnReader(encoded, AsnEncodingRules.BER).ReadSequence();
                if (contentInfo.ReadObjectIdentifier() != OidSignedData) return false;
                var signedData = contentInfo.ReadSequence(Explicit0).ReadSequence();
                signedData.ReadInteger(); // version
                signedData.ReadSetOf(skipSortOrderValidation: true); // digestAlgorithms
                var encapsulated = signedData.ReadSequence();
                if (encapsulated.ReadObjectIdentifier() != OidTstInfo || !encapsulated.HasData) return false;
                var (content, signedContent) = ReadContent(encapsulated.ReadSequence(Explicit0));
                var certificates = new List<X509Certificate2>();
                if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    var set = signedData.ReadSetOf(skipSortOrderValidation: true, expectedTag: Explicit0);
                    while (set.HasData)
                    {
                        bool certificate = set.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence);
                        var value = set.ReadEncodedValue();
                        if (certificate) certificates.Add(X509CertificateLoader.LoadCertificate(value.ToArray())); // not the attribute certificates
                    }
                }
                if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(Implicit1)) signedData.ReadEncodedValue(); // crls
                var signerInfos = signedData.ReadSetOf(skipSortOrderValidation: true);
                // RFC 3161: the token contains only the signature of the authority
                if (!signerInfos.HasData) return false;
                var signerInfo = CmsVerifier.ReadSignerInfo(signerInfos.ReadEncodedValue());
                if (signerInfos.HasData) return false;
                signedData.ThrowIfNotEmpty();

                // as .NET reads the SignerInfo: all signed attributes and the name of the issuer must decode
                CheckAttributes(signerInfo.SignedAttributes);
                var sid = ReadSignerIdentifier(signerInfo.SignerIdentifier);
                if (!TryGetCertIds(signerInfo, out var certId, out var certIdV2)) return false;
                var signerCertificate = certificates.FirstOrDefault(c => Matches(sid, c));
                // without the certificate, the identifiers of the signer must still agree
                if (signerCertificate == null && sid.IssuerName != null &&
                    (certId?.IssuerSerial is { } serial && !IssuerSerialMatches(serial, sid.IssuerName, sid.Serial!)
                     || certIdV2?.IssuerSerial is { } serial2 && !IssuerSerialMatches(serial2, sid.IssuerName, sid.Serial!)))
                    return false;

                if (!Rfc3161TimestampTokenInfo.TryDecode(content, out var tokenInfo, out _)) return false;
                var cms = new SignedCms();
                cms.Decode(encoded.ToArray());
                var decoded = new Rfc3161TimestampToken(cms, signerInfo, signedContent, tokenInfo, certId, certIdV2, signerCertificate);
                if (signerCertificate != null && !decoded.CheckCertificate(signerCertificate)) return false;
                token = decoded;
                bytesConsumed = encoded.Length;
                return true;
            }
            catch (Exception ex) when (ex is AsnContentException or CryptographicException or ArgumentException)
            {
                return false;
            }
        }

        public bool VerifySignatureForHash(ReadOnlySpan<byte> hash, Oid hashAlgorithmId, [NotNullWhen(true)] out X509Certificate2? signerCertificate,
            X509Certificate2Collection? extraCandidates = null)
        {
            if (hashAlgorithmId == null) throw new ArgumentNullException(nameof(hashAlgorithmId));
            signerCertificate = null;
            var certificate = GetSignerCertificate(extraCandidates);
            if (certificate == null || !VerifyHash(hash, hashAlgorithmId.Value)) return false;
            signerCertificate = certificate;
            return true;
        }

        public bool VerifySignatureForData(ReadOnlySpan<byte> data, [NotNullWhen(true)] out X509Certificate2? signerCertificate,
            X509Certificate2Collection? extraCandidates = null)
        {
            signerCertificate = null;
            var certificate = GetSignerCertificate(extraCandidates);
            if (certificate == null) return false;
            var algorithm = CmsVerifier.DigestName(TokenInfo.HashAlgorithmId.Value)
                ?? throw new CryptographicException($"Unsupported digest algorithm {TokenInfo.HashAlgorithmId.Value}.");
            if (!VerifyHash(CmsBuilder.Hash(algorithm, data), TokenInfo.HashAlgorithmId.Value)) return false;
            signerCertificate = certificate;
            return true;
        }

        /// <summary>Whether the token time-stamps this hash with this algorithm.</summary>
        internal bool VerifyHash(ReadOnlySpan<byte> hash, string? hashAlgorithmId) =>
            hash.SequenceEqual(TokenInfo.GetMessageHash().Span) && hashAlgorithmId == TokenInfo.HashAlgorithmId.Value;

        /// <summary>
        /// The certificate of the authority if the token contains it and it checks out, otherwise the first of the
        /// candidates that does (as in .NET, on each call: a candidate found is not remembered).
        /// </summary>
        private X509Certificate2? GetSignerCertificate(X509Certificate2Collection? extraCandidates)
        {
            if (_signerCertificate != null) return CheckCertificate(_signerCertificate) ? _signerCertificate : null;
            return extraCandidates?.Cast<X509Certificate2>().FirstOrDefault(CheckCertificate);
        }

        /// <summary>
        /// Whether <paramref name="certificate"/> is the one the signing-certificate attributes name, was valid at the
        /// time of the stamp, is reserved for time-stamping (RFC 3161, 2.3: one extended key usage extension, critical,
        /// with id-kp-timeStamping) and verifies the signature.
        /// </summary>
        private bool CheckCertificate(X509Certificate2 certificate)
        {
            if (_certId is { } v1 && !CertMatches(certificate, v1) || _certIdV2 is { } v2 && !CertMatches(certificate, v2)) return false;
            var time = TokenInfo.Timestamp.UtcDateTime;
            if (certificate.NotAfter.ToUniversalTime() < time || certificate.NotBefore.ToUniversalTime() > time) return false;
            var usages = certificate.Extensions.Cast<X509Extension>().Where(e => e.Oid?.Value == OidExtendedKeyUsage).ToList();
            if (usages.Count != 1 || !usages[0].Critical) return false;
            var eku = new X509EnhancedKeyUsageExtension(usages[0], usages[0].Critical);
            if (!eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == OidTimeStamping)) return false;
            try
            {
                CmsVerifier.Verify(_signerInfo, OidTstInfo, certificate, algorithm => CmsBuilder.Hash(algorithm, _signedContent));
                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        /// <summary>
        /// The content (eContent): in CMS an OCTET STRING with the TSTInfo, over whose octets the digest is computed;
        /// in PKCS#7 (RFC 2315, 9.3) the TSTInfo itself, over whose contents octets (without tag and length) it is.
        /// </summary>
        private static (byte[] Content, byte[] SignedContent) ReadContent(AsnReader eContent)
        {
            if (eContent.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString))
            {
                var octets = eContent.ReadOctetString();
                eContent.ThrowIfNotEmpty();
                return (octets, octets);
            }
            var value = eContent.ReadEncodedValue();
            eContent.ThrowIfNotEmpty();
            AsnDecoder.ReadEncodedValue(value.Span, AsnEncodingRules.BER, out int contentOffset, out int contentLength, out _);
            return (value.ToArray(), value.Slice(contentOffset, contentLength).ToArray());
        }

        /// <summary>The signed attributes as .NET decodes them (BER): a SET OF Attribute, each an OID and a SET OF values.</summary>
        /// <exception cref="AsnContentException">They do not decode.</exception>
        private static void CheckAttributes(byte[]? signedAttributes)
        {
            if (signedAttributes == null) return;
            var reader = new AsnReader(signedAttributes, AsnEncodingRules.BER);
            var attributes = reader.ReadSetOf(skipSortOrderValidation: true, expectedTag: Explicit0);
            reader.ThrowIfNotEmpty();
            while (attributes.HasData)
            {
                var attribute = attributes.ReadSequence();
                attribute.ReadObjectIdentifier();
                var values = attribute.ReadSetOf(skipSortOrderValidation: true);
                while (values.HasData) values.ReadEncodedValue();
                attribute.ThrowIfNotEmpty();
            }
        }

        /// <summary>The ESSCertID of the signing-certificate attribute and the ESSCertIDv2 of the signing-certificate-v2 attribute (RFC 5035).</summary>
        private static bool TryGetCertIds(SignerInfoFields signerInfo, out EssCertId? certId, out EssCertId? certIdV2)
        {
            certId = certIdV2 = null;
            if (signerInfo.SignedAttributes == null) return false;
            var attributes = new AsnReader(signerInfo.SignedAttributes, AsnEncodingRules.BER).ReadSetOf(skipSortOrderValidation: true, expectedTag: Explicit0);
            while (attributes.HasData)
            {
                var attribute = attributes.ReadSequence();
                string oid = attribute.ReadObjectIdentifier();
                bool v2 = oid == CmsBuilder.OidSigningCertificateV2;
                if (!v2 && oid != OidSigningCertificate) continue;
                var values = attribute.ReadSetOf(skipSortOrderValidation: true);
                while (values.HasData)
                {
                    // each attribute once; its first ESSCertID identifies the signing certificate
                    if ((v2 ? certIdV2 : certId) != null) return false;
                    var certs = values.ReadSequence().ReadSequence();
                    if (!certs.HasData) return false;
                    var id = ReadEssCertId(certs.ReadSequence(), v2);
                    if (v2) certIdV2 = id;
                    else certId = id;
                }
            }
            return certId != null || certIdV2 != null;
        }

        private static EssCertId ReadEssCertId(AsnReader reader, bool v2)
        {
            string algorithm = "1.3.14.3.2.26";
            if (v2)
            {
                algorithm = OidSha256;
                if (reader.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)) algorithm = reader.ReadSequence().ReadObjectIdentifier();
            }
            byte[] hash = reader.ReadOctetString();
            IssuerSerial? issuerSerial = null;
            if (reader.HasData)
            {
                var serial = reader.ReadSequence();
                var names = serial.ReadSequence();
                var issuers = new List<byte[]?>();
                while (names.HasData)
                {
                    // as in .NET: each a GeneralName, and only a directory name can match
                    var generalName = names.ReadEncodedValue();
                    GeneralNames.Check(generalName);
                    if (!generalName.Span.IsEmpty && generalName.Span[0] == 0xA4)
                    {
                        var name = new AsnReader(generalName, AsnEncodingRules.DER).ReadSequence(DirectoryName);
                        issuers.Add(name.ReadEncodedValue().ToArray());
                    }
                    else issuers.Add(null);
                }
                issuerSerial = new IssuerSerial(issuers, serial.ReadIntegerBytes().ToArray());
                serial.ThrowIfNotEmpty();
            }
            reader.ThrowIfNotEmpty();
            return new EssCertId(algorithm, hash, issuerSerial);
        }

        private static bool CertMatches(X509Certificate2 certificate, EssCertId id)
        {
            if (CmsVerifier.DigestName(id.HashAlgorithm) is not { } algorithm) return false;
            if (!CmsBuilder.Hash(algorithm, certificate.RawData).AsSpan().SequenceEqual(id.Hash)) return false;
            return id.IssuerSerial is not { } serial || IssuerSerialMatches(serial, certificate.IssuerName.Name, SerialNumber(certificate));
        }

        /// <summary>
        /// As in .NET: the issuer is exactly one directory name, which reads as <paramref name="issuerName"/>, and the
        /// serial numbers are equal.
        /// </summary>
        private static bool IssuerSerialMatches(IssuerSerial issuerSerial, string issuerName, byte[] serialNumber)
        {
            if (issuerSerial.Issuers.Count != 1 || issuerSerial.Issuers[0] is not { } name) return false;
            try
            {
                return new X500DistinguishedName(name).Name == issuerName && issuerSerial.SerialNumber.AsSpan().SequenceEqual(serialNumber);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        /// <summary>
        /// The name of the issuer (as <see cref="X500DistinguishedName.Name"/>, which .NET compares) and the serial number
        /// (DER content, big-endian), or the subject key identifier, of the sid of a SignerInfo.
        /// </summary>
        /// <exception cref="CryptographicException">The name of the issuer does not decode.</exception>
        private static (string? IssuerName, byte[]? Serial, byte[]? KeyId) ReadSignerIdentifier(ReadOnlyMemory<byte> sid)
        {
            var reader = new AsnReader(sid, AsnEncodingRules.BER);
            if (reader.PeekTag().HasSameClassAndValue(KeyIdentifier)) return (null, null, reader.ReadOctetString(KeyIdentifier));
            var issuerAndSerial = reader.ReadSequence();
            var issuer = issuerAndSerial.ReadEncodedValue().ToArray();
            var serial = issuerAndSerial.ReadIntegerBytes().ToArray();
            issuerAndSerial.ThrowIfNotEmpty();
            return (new X500DistinguishedName(issuer).Name, serial, null);
        }

        /// <summary>Whether <paramref name="certificate"/> is the one the sid names, as .NET finds the certificate of a signer.</summary>
        private static bool Matches((string? IssuerName, byte[]? Serial, byte[]? KeyId) sid, X509Certificate2 certificate)
        {
            if (sid.KeyId != null) return SubjectKeyIdentifier(certificate).AsSpan().SequenceEqual(sid.KeyId);
            return sid.Serial!.AsSpan().SequenceEqual(SerialNumber(certificate)) && sid.IssuerName == certificate.IssuerName.Name;
        }

        /// <summary>The serial number as its DER content (big-endian).</summary>
        private static byte[] SerialNumber(X509Certificate2 certificate)
        {
            var serial = certificate.GetSerialNumber(); // little-endian
            Array.Reverse(serial);
            return serial;
        }

        /// <summary>The subject key identifier: the extension, or else the SHA-1 of the public key (RFC 5280, 4.2.1.2), as Windows does.</summary>
        private static byte[] SubjectKeyIdentifier(X509Certificate2 certificate)
        {
            foreach (X509Extension extension in certificate.Extensions)
                if (extension.Oid?.Value == "2.5.29.14")
                    return new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadOctetString();
            return CmsBuilder.Hash(HashAlgorithmName.SHA1, certificate.PublicKey.EncodedKeyValue.RawData);
        }

        private readonly record struct EssCertId(string HashAlgorithm, byte[] Hash, IssuerSerial? IssuerSerial);

        private sealed record IssuerSerial(List<byte[]?> Issuers, byte[] SerialNumber);
    }

    /// <summary>An RFC 3161 time-stamp request (2.4.1) and the checks of the response (2.4.2), as in .NET.</summary>
    internal sealed class Rfc3161TimestampRequest
    {
        private static readonly Asn1Tag Implicit0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

        private readonly byte[] _encoded;
        private readonly byte[] _hash;
        private readonly byte[]? _nonce;

        private Rfc3161TimestampRequest(byte[] encoded, byte[] hash, Oid hashAlgorithmId, Oid? policyId, byte[]? nonce, bool requestSignerCertificate,
            bool hasExtensions)
        {
            _encoded = encoded;
            _hash = hash;
            HashAlgorithmId = hashAlgorithmId;
            RequestedPolicyId = policyId;
            _nonce = nonce;
            RequestSignerCertificate = requestSignerCertificate;
            HasExtensions = hasExtensions;
        }

        public int Version => 1;
        public Oid HashAlgorithmId { get; }
        public Oid? RequestedPolicyId { get; }
        public bool RequestSignerCertificate { get; }
        public bool HasExtensions { get; }

        public ReadOnlyMemory<byte> GetMessageHash() => _hash;
        public ReadOnlyMemory<byte>? GetNonce() => Optional.Of(_nonce);

        public static Rfc3161TimestampRequest CreateFromHash(ReadOnlyMemory<byte> hash, HashAlgorithmName hashAlgorithm, Oid? requestedPolicyId = null,
            ReadOnlyMemory<byte>? nonce = null, bool requestSignerCertificates = false, X509ExtensionCollection? extensions = null)
        {
            string oid = hashAlgorithm.Name switch
            {
                "MD5" => "1.2.840.113549.2.5",
                "SHA1" => "1.3.14.3.2.26",
                "SHA256" => "2.16.840.1.101.3.4.2.1",
                "SHA384" => "2.16.840.1.101.3.4.2.2",
                "SHA512" => "2.16.840.1.101.3.4.2.3",
                "SHA3-256" => "2.16.840.1.101.3.4.2.8",
                "SHA3-384" => "2.16.840.1.101.3.4.2.9",
                "SHA3-512" => "2.16.840.1.101.3.4.2.10",
                _ => throw new CryptographicException($"'{hashAlgorithm.Name}' is not a known hash algorithm."),
            };
            return CreateFromHash(hash, new Oid(oid), requestedPolicyId, nonce, requestSignerCertificates, extensions);
        }

        public static Rfc3161TimestampRequest CreateFromHash(ReadOnlyMemory<byte> hash, Oid hashAlgorithmId, Oid? requestedPolicyId = null,
            ReadOnlyMemory<byte>? nonce = null, bool requestSignerCertificates = false, X509ExtensionCollection? extensions = null)
        {
            if (hashAlgorithmId?.Value == null) throw new ArgumentNullException(nameof(hashAlgorithmId));
            byte[]? normalized = nonce is { } n ? NormalizeNonce(n.Span) : null;
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSequence())
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(hashAlgorithmId.Value);
                        writer.WriteNull();
                    }
                    writer.WriteOctetString(hash.Span);
                }
                if (requestedPolicyId?.Value is { } policy) writer.WriteObjectIdentifier(policy);
                if (normalized != null) writer.WriteInteger(normalized);
                if (requestSignerCertificates) writer.WriteBoolean(true);
                // as in .NET: given extensions are written, even none
                if (extensions != null)
                    using (writer.PushSequence(Implicit0))
                        foreach (var extension in extensions)
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier(extension.Oid!.Value!);
                                if (extension.Critical) writer.WriteBoolean(true);
                                writer.WriteOctetString(extension.RawData);
                            }
            }
            return new Rfc3161TimestampRequest(writer.Encode(), hash.ToArray(), hashAlgorithmId, requestedPolicyId, normalized, requestSignerCertificates,
                extensions is { Count: > 0 });
        }

        /// <summary>As in .NET: the nonce as a positive INTEGER in its shortest form.</summary>
        private static byte[] NormalizeNonce(ReadOnlySpan<byte> nonce)
        {
            if (nonce.Length == 0 || nonce[0] >= 0x80)
            {
                var positive = new byte[nonce.Length + 1];
                nonce.CopyTo(positive.AsSpan(1));
                return positive;
            }
            int start = 0;
            while (start < nonce.Length && nonce[start] == 0) start++;
            if (start == nonce.Length || nonce[start] >= 0x80) start--;
            return nonce.Slice(start).ToArray();
        }

        public byte[] Encode() => (byte[])_encoded.Clone();

        public bool TryEncode(Span<byte> destination, out int bytesWritten)
        {
            bytesWritten = 0;
            if (_encoded.Length > destination.Length) return false;
            _encoded.CopyTo(destination);
            bytesWritten = _encoded.Length;
            return true;
        }

        /// <summary>
        /// Reads a TimeStampResp (DER): the request must have been granted, and the token must time-stamp the hash of
        /// the request, carry its nonce, and contain the certificate of the authority exactly if it was requested.
        /// </summary>
        /// <exception cref="CryptographicException">The response is malformed, a rejection, or does not match the request.</exception>
        public Rfc3161TimestampToken ProcessResponse(ReadOnlyMemory<byte> responseBytes, out int bytesConsumed)
        {
            int status;
            ReadOnlyMemory<byte>? encodedToken = null;
            try
            {
                var outer = new AsnReader(responseBytes, AsnEncodingRules.DER);
                bytesConsumed = outer.PeekEncodedValue().Length;
                var response = outer.ReadSequence();
                var statusInfo = response.ReadSequence();
                if (!statusInfo.TryReadInt32(out status)) throw new CryptographicException("The time-stamp response has an invalid status.");
                while (statusInfo.HasData) statusInfo.ReadEncodedValue(); // statusString, failInfo
                if (response.HasData) encodedToken = response.ReadEncodedValue();
                response.ThrowIfNotEmpty();
            }
            catch (AsnContentException ex)
            {
                throw new CryptographicException("The time-stamp response is not valid DER.", ex);
            }
            // PKIStatus granted (0) or grantedWithMods (1)
            if (status is not (0 or 1)) throw new CryptographicException($"The time-stamp request was rejected (status {status}).");
            if (encodedToken is not { } tokenBytes || !Rfc3161TimestampToken.TryDecode(tokenBytes, out var token, out _))
                throw new CryptographicException("The time-stamp response contains no valid time-stamp token.");
            if (!token.VerifyHash(_hash, HashAlgorithmId.Value)) throw new CryptographicException("The time-stamp token does not time-stamp the requested hash.");
            if (token.TokenInfo.Version != 1) throw new CryptographicException("The time-stamp token has an unknown version.");
            // as in .NET: a requested nonce must come back (RFC 3161, 2.4.2); one that was not requested does not matter
            if (_nonce != null && (token.TokenInfo.GetNonce() is not { } nonce || !nonce.Span.SequenceEqual(_nonce)))
                throw new CryptographicException("The nonce of the time-stamp token does not match the request.");
            var cms = token.AsSignedCms();
            if (RequestSignerCertificate ? cms.SignerInfos[0].Certificate == null : cms.Certificates.Count != 0)
                throw new CryptographicException(RequestSignerCertificate
                    ? "The time-stamp token does not contain the certificate of the authority, which was requested."
                    : "The time-stamp token contains certificates, which were not requested.");
            return token;
        }
    }
}
