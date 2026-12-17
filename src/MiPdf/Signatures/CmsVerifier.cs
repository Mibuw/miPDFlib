using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// Verifies a detached CMS signature against the digest of the signed data, so the signed byte ranges never have to be
/// copied into one array (<see cref="SignerInfo.CheckSignature(bool)"/> needs the content in one piece): the message
/// digest attribute is compared with the digest, then the signature value over the signed attributes is checked with
/// the public key of the signer certificate.
/// </summary>
internal static class CmsVerifier
{
    private const string OidContentType = "1.2.840.113549.1.9.3";
    private const string OidMessageDigest = "1.2.840.113549.1.9.4";
    private const string RsaEncryption = "1.2.840.113549.1.1.1";

    private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

    /// <summary>Maps a digest algorithm OID to its name, or null if it is not supported.</summary>
    public static HashAlgorithmName? DigestName(string? oid) => oid switch
    {
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        _ => null,
    };

    /// <summary>
    /// Verifies the first SignerInfo of <paramref name="cms"/> (decoded from <paramref name="encoded"/>) for detached
    /// content; <paramref name="digest"/> returns the digest of the content for an algorithm.
    /// </summary>
    /// <exception cref="CryptographicException">The signature does not match the data or cannot be verified.</exception>
    public static void Verify(SignedCms cms, byte[] encoded, Func<HashAlgorithmName, byte[]> digest)
    {
        var signerInfo = ReadFirstSignerInfo(encoded);
        if (DigestName(signerInfo.DigestAlgorithm) == null)
            throw new SignatureCheckException(SignatureFailure.Unsupported, $"Unsupported digest algorithm {signerInfo.DigestAlgorithm}.");
        var certificate = cms.SignerInfos[0].Certificate
            ?? throw new SignatureCheckException(SignatureFailure.NoSignerCertificate, "The signer certificate is not included.");
        Verify(signerInfo, cms.ContentInfo.ContentType.Value, certificate, digest);
    }

    /// <summary>
    /// Verifies <paramref name="signerInfo"/> with the certificate of its signer: the message digest attribute against
    /// the digest of the content (<paramref name="digest"/> returns it for an algorithm), the content type attribute
    /// against <paramref name="contentType"/>, and the signature value.
    /// </summary>
    /// <exception cref="CryptographicException">The signature does not match the data or cannot be verified.</exception>
    internal static void Verify(SignerInfoFields signerInfo, string? contentType, X509Certificate2 certificate, Func<HashAlgorithmName, byte[]> digest)
    {
        try
        {
            VerifyCore(signerInfo, contentType, certificate, digest);
        }
        catch (Exception ex) when (ex is AsnContentException or OverflowException)
        {
            // values that are not what they must be (a message digest that is no OCTET STRING, a salt length beyond int):
            // a format failure, as when the signature cannot be read at all
            throw new SignatureCheckException(SignatureFailure.Format, "Invalid SignerInfo: " + ex.Message);
        }
    }

    private static void VerifyCore(SignerInfoFields signerInfo, string? contentType, X509Certificate2 certificate, Func<HashAlgorithmName, byte[]> digest)
    {
        var digestAlgorithm = DigestName(signerInfo.DigestAlgorithm)
            ?? throw new SignatureCheckException(SignatureFailure.Unsupported, $"Unsupported digest algorithm {signerInfo.DigestAlgorithm}.");
        var documentDigest = digest(digestAlgorithm);

        byte[] signedHash;
        byte[]? signedAttributes = null;
        if (signerInfo.SignedAttributes == null)
        {
            // no signed attributes: the signature is over the digest of the content itself
            if (SignatureAlgorithms.IsPostQuantum(SignatureAlgorithms.SignatureName(signerInfo.SignatureAlgorithmOid).Name))
                throw new SignatureCheckException(SignatureFailure.Unsupported, "Post-quantum signatures without signed attributes are not supported.");
            signedHash = documentDigest;
        }
        else
        {
            var messageDigest = SingleAttribute(signerInfo.SignedAttributes, OidMessageDigest)
                ?? throw new SignatureCheckException(SignatureFailure.Format, "The message digest attribute is missing.");
            var expected = new AsnReader(messageDigest, AsnEncodingRules.BER).ReadOctetString();
            if (!CryptographicOperations.FixedTimeEquals(expected, documentDigest))
                throw new CryptographicException("The message digest does not match the signed data.");
            if (SingleAttribute(signerInfo.SignedAttributes, OidContentType) is { } type &&
                new AsnReader(type, AsnEncodingRules.BER).ReadObjectIdentifier() != contentType)
                throw new CryptographicException("The content type attribute does not match the content.");
            // the signature covers the DER encoding of the attributes with the SET OF tag instead of [0]
            signedAttributes = (byte[])signerInfo.SignedAttributes.Clone();
            signedAttributes[0] = 0x31;
            signedHash = CmsBuilder.Hash(digestAlgorithm, signedAttributes);
        }

        if (!VerifySignatureValue(certificate, signerInfo.SignatureAlgorithm, digestAlgorithm, signedHash, signedAttributes, signerInfo.Signature))
            throw new CryptographicException("The signature value is invalid.");
    }

    /// <summary>The value of a signed attribute (DER of its only value), or null if there is none.</summary>
    /// <exception cref="SignatureCheckException">The attribute occurs more than once or has not exactly one value.</exception>
    private static byte[]? SingleAttribute(byte[] signedAttributes, string oid)
    {
        byte[]? value = null;
        try
        {
            var attributes = new AsnReader(signedAttributes, AsnEncodingRules.BER).ReadSetOf(skipSortOrderValidation: true, expectedTag: Context0);
            while (attributes.HasData)
            {
                var attribute = attributes.ReadSequence();
                if (attribute.ReadObjectIdentifier() != oid) continue;
                var values = attribute.ReadSetOf(skipSortOrderValidation: true);
                byte[]? first = values.HasData ? values.ReadEncodedValue().ToArray() : null;
                if (value != null || first == null || values.HasData)
                    throw new SignatureCheckException(SignatureFailure.Format, $"The attribute {oid} must occur exactly once.");
                value = first;
            }
        }
        catch (AsnContentException ex)
        {
            throw new CryptographicException("Invalid signed attributes: " + ex.Message, ex);
        }
        return value;
    }

    /// <summary>
    /// False if the content of a CMS SignedData is not in an OCTET STRING, as RFC 5652 (5.2) requires: PKCS #7 put a
    /// content of another type than id-data there as it is, and SignedCms of .NET Framework (CryptoAPI) still writes
    /// it so. .NET reads both, but other validators do not take such a time-stamp token. True without content, and if
    /// the container cannot be read (other checks report that).
    /// </summary>
    internal static bool HasOctetStringContent(ReadOnlyMemory<byte> encoded)
    {
        try
        {
            var contentInfo = new AsnReader(encoded, AsnEncodingRules.BER).ReadSequence();
            contentInfo.ReadObjectIdentifier();
            var signedData = contentInfo.ReadSequence(Context0).ReadSequence();
            signedData.ReadEncodedValue();                                       // version
            signedData.ReadEncodedValue();                                       // digestAlgorithms
            var encapsulated = signedData.ReadSequence();
            encapsulated.ReadObjectIdentifier();
            if (!encapsulated.HasData) return true;                              // detached
            // primitive or, in BER, constructed
            return encapsulated.ReadSequence(Context0).PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString);
        }
        catch (AsnContentException)
        {
            return true;
        }
    }

    /// <summary>The fields of the first SignerInfo of a CMS SignedData (zero padding after it is ignored).</summary>
    /// <exception cref="CryptographicException">The CMS or the SignerInfo is malformed.</exception>
    internal static SignerInfoFields ReadFirstSignerInfo(byte[] encoded)
    {
        try
        {
            return ReadSignerInfo(CmsUtil.ReadFirstSignerInfo(encoded, out _, out _));
        }
        catch (PdfException ex)
        {
            throw new CryptographicException("Invalid SignerInfo: " + ex.Message, ex);
        }
    }

    /// <summary>The fields of a SignerInfo (RFC 5652, 5.3) from its encoding.</summary>
    /// <exception cref="CryptographicException">The SignerInfo is malformed.</exception>
    internal static SignerInfoFields ReadSignerInfo(ReadOnlyMemory<byte> encoded)
    {
        try
        {
            var signerInfo = new AsnReader(encoded, AsnEncodingRules.BER).ReadSequence();
            signerInfo.ReadEncodedValue(); // version
            var sid = signerInfo.ReadEncodedValue();
            var digestAlgorithm = signerInfo.ReadSequence().ReadObjectIdentifier();
            byte[]? attributes = null;
            if (signerInfo.PeekTag().HasSameClassAndValue(Context0)) attributes = signerInfo.ReadEncodedValue().ToArray();
            var algorithm = signerInfo.ReadEncodedValue();
            var algorithmOid = new AsnReader(algorithm, AsnEncodingRules.BER).ReadSequence().ReadObjectIdentifier();
            var signature = signerInfo.ReadOctetString();
            ReadOnlyMemory<byte>? unsignedAttributes = signerInfo.HasData ? signerInfo.ReadEncodedValue() : null;
            return new SignerInfoFields(sid, digestAlgorithm, attributes, algorithm, algorithmOid, signature, unsignedAttributes);
        }
        catch (AsnContentException ex)
        {
            throw new CryptographicException("Invalid SignerInfo: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Verifies the signature value: RSA and ECDSA sign the hash of the signed attributes, ML-DSA signs the attributes
    /// themselves (<paramref name="signedData"/>, RFC 9882).
    /// </summary>
    private static bool VerifySignatureValue(X509Certificate2 certificate, ReadOnlyMemory<byte> algorithmIdentifier, HashAlgorithmName digestAlgorithm,
        byte[] hash, byte[]? signedData, byte[] signature)
    {
        var algorithm = new AsnReader(algorithmIdentifier, AsnEncodingRules.BER).ReadSequence();
        string oid = algorithm.ReadObjectIdentifier();
        if (signedData != null && SignatureAlgorithms.VerifyPostQuantum(certificate, oid, signedData, signature) is { } postQuantum)
            return postQuantum;
        if (PublicKeys.IsRsa(certificate))
        {
            if (oid == CmsUtil.OidRsaPss)
            {
                CheckPssParameters(algorithm, digestAlgorithm);
                return PublicKeys.VerifyRsa(certificate, hash, signature, digestAlgorithm, RSASignaturePadding.Pss) ?? throw UnsupportedKey();
            }
            // rsaEncryption: the digest algorithm of the SignerInfo applies
            if (oid != RsaEncryption && RsaDigest(oid) != digestAlgorithm)
                throw new CryptographicException($"Unsupported signature algorithm {oid} with {digestAlgorithm.Name}.");
            return PublicKeys.VerifyRsa(certificate, hash, signature, digestAlgorithm, RSASignaturePadding.Pkcs1) ?? throw UnsupportedKey();
        }
        if (PublicKeys.IsEcdsa(certificate))
        {
            // ecdsa-with-SHA2 and id-ecPublicKey: the digest algorithm of the SignerInfo applies
            if (oid is not ("1.2.840.10045.4.3" or "1.2.840.10045.2.1") && EcdsaDigest(oid) != digestAlgorithm)
                throw new CryptographicException($"Unsupported signature algorithm {oid} with {digestAlgorithm.Name}.");
            return PublicKeys.VerifyEcdsa(certificate, hash, signature) ?? throw UnsupportedKey();
        }
        throw UnsupportedKey();

        static CryptographicException UnsupportedKey() => new("Unsupported key type (supported: RSA, ECDSA, ML-DSA).");
    }

    /// <summary>The digest implied by an RSA PKCS#1 v1.5 signature algorithm (sha*WithRSAEncryption).</summary>
    private static HashAlgorithmName? RsaDigest(string oid) => oid switch
    {
        "1.2.840.113549.1.1.11" => HashAlgorithmName.SHA256,
        "1.2.840.113549.1.1.12" => HashAlgorithmName.SHA384,
        "1.2.840.113549.1.1.13" => HashAlgorithmName.SHA512,
        "1.2.840.113549.1.1.5" => HashAlgorithmName.SHA1,
        _ => null,
    };

    /// <summary>The digest implied by an ECDSA signature algorithm (ecdsa-with-SHA*).</summary>
    private static HashAlgorithmName? EcdsaDigest(string oid) => oid switch
    {
        "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
        "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
        "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
        "1.2.840.10045.4.1" => HashAlgorithmName.SHA1,
        _ => null,
    };

    /// <summary>RSASSA-PSS parameters must use the digest algorithm for the hash and MGF1, with a salt as long as the hash.</summary>
    private static void CheckPssParameters(AsnReader algorithm, HashAlgorithmName digestAlgorithm)
    {
        // defaults (RFC 4055): SHA-1, MGF1 with SHA-1, salt length 20
        string hash = "1.3.14.3.2.26", mgfHash = "1.3.14.3.2.26";
        int saltLength = 20;
        if (algorithm.HasData)
        {
            var parameters = algorithm.ReadSequence();
            var explicit0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            var explicit1 = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);
            var explicit2 = new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true);
            if (parameters.HasData && parameters.PeekTag().HasSameClassAndValue(explicit0))
                hash = parameters.ReadSequence(explicit0).ReadSequence().ReadObjectIdentifier();
            if (parameters.HasData && parameters.PeekTag().HasSameClassAndValue(explicit1))
            {
                var mgf = parameters.ReadSequence(explicit1).ReadSequence();
                mgf.ReadObjectIdentifier(); // MGF1
                mgfHash = mgf.ReadSequence().ReadObjectIdentifier();
            }
            if (parameters.HasData && parameters.PeekTag().HasSameClassAndValue(explicit2))
                saltLength = (int)parameters.ReadSequence(explicit2).ReadInteger();
        }
        int expectedSalt = digestAlgorithm.Name switch { "SHA1" => 20, "SHA384" => 48, "SHA512" => 64, _ => 32 };
        if (DigestName(hash) != digestAlgorithm || DigestName(mgfHash) != digestAlgorithm || saltLength != expectedSalt)
            throw new CryptographicException("Unsupported RSASSA-PSS parameters.");
    }
}

/// <summary>The fields of a SignerInfo (RFC 5652, 5.3), read from its encoding.</summary>
/// <param name="SignerIdentifier">The sid: an IssuerAndSerialNumber or a [0] SubjectKeyIdentifier (encoded).</param>
/// <param name="DigestAlgorithm">The OID of the digest algorithm.</param>
/// <param name="SignedAttributes">The signed attributes as encoded ([0] SET OF Attribute), or null.</param>
/// <param name="SignatureAlgorithm">The signature algorithm (encoded AlgorithmIdentifier).</param>
/// <param name="SignatureAlgorithmOid">The OID of the signature algorithm.</param>
/// <param name="Signature">The signature value.</param>
/// <param name="UnsignedAttributes">The unsigned attributes as encoded ([1] SET OF Attribute), or null.</param>
internal sealed record SignerInfoFields(ReadOnlyMemory<byte> SignerIdentifier, string DigestAlgorithm, byte[]? SignedAttributes,
    ReadOnlyMemory<byte> SignatureAlgorithm, string SignatureAlgorithmOid, byte[] Signature, ReadOnlyMemory<byte>? UnsignedAttributes);
