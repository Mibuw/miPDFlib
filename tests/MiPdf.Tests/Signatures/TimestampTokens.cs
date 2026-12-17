using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>The content of the time-stamp tokens of the tests, and tokens encoded as PKCS #7 did.</summary>
internal static class TimestampTokens
{
    public const string OidTstInfo = "1.2.840.113549.1.9.16.1.4";

    private const string OidSha256 = "2.16.840.1.101.3.4.2.1";

    /// <summary>
    /// The content of a time-stamp token for SignedCms. SignedCms of .NET Framework (CryptoAPI) writes a content of
    /// another type than id-data as PKCS #7 did: as it is, without the OCTET STRING that RFC 5652 requires, and other
    /// validators leave such a token out. Given the OCTET STRING, it writes the token as .NET and Mono do, with the
    /// same message digest: PKCS #7 digests the content octets of the content, here the TSTInfo.
    /// </summary>
    public static ContentInfo Content(byte[] tstInfo)
    {
#if NETFRAMEWORK
        if (!TestPlatform.IsMono)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            writer.WriteOctetString(tstInfo);
            return new ContentInfo(new Oid(OidTstInfo), writer.Encode());
        }
#endif
        return new ContentInfo(new Oid(OidTstInfo), tstInfo);
    }

    /// <summary>
    /// A time-stamp token encoded as PKCS #7 did and as SignedCms of .NET Framework writes it: SignedData version 1,
    /// the TSTInfo itself in eContent, without the OCTET STRING, and the message digest over its content octets
    /// (PKCS #7, 9.3). Signed with the RSA key of <paramref name="authority"/>, SHA-256 and a signing-certificate-v2
    /// attribute. (CryptoAPI reads a SignedData of version 3 as CMS: with such a content it cannot read it.)
    /// </summary>
    public static byte[] Pkcs7(byte[] tstInfo, X509Certificate2 authority)
    {
        AsnDecoder.ReadEncodedValue(tstInfo, AsnEncodingRules.DER, out int offset, out int length, out _);
        byte[] digest;
        using (var sha = SHA256.Create()) digest = sha.ComputeHash(tstInfo, offset, length);

        void Attributes(AsnWriter w)
        {
            using (w.PushSequence())
            {
                w.WriteObjectIdentifier("1.2.840.113549.1.9.3");                 // content type
                using (w.PushSetOf()) w.WriteObjectIdentifier(OidTstInfo);
            }
            using (w.PushSequence())
            {
                w.WriteObjectIdentifier("1.2.840.113549.1.9.4");                 // message digest
                using (w.PushSetOf()) w.WriteOctetString(digest);
            }
            using (w.PushSequence())
            {
                w.WriteObjectIdentifier(CmsBuilder.OidSigningCertificateV2);
                using (w.PushSetOf()) w.WriteEncodedValue(CmsBuilder.SigningCertificateV2(authority));
            }
        }

        // the signature covers the attributes as SET OF; in the SignerInfo they are [0] IMPLICIT
        var signed = new AsnWriter(AsnEncodingRules.DER);
        using (signed.PushSetOf()) Attributes(signed);
        byte[] signature;
        using (var key = authority.GetRSAPrivateKey()!) signature = key.SignData(signed.Encode(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())                                            // ContentInfo
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            using (writer.PushSequence())                                        // SignedData
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(OidSha256);
                    writer.WriteNull();
                }
                using (writer.PushSequence())                                    // EncapsulatedContentInfo
                {
                    writer.WriteObjectIdentifier(OidTstInfo);
                    using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                        writer.WriteEncodedValue(tstInfo);                       // no OCTET STRING
                }
                using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true))) writer.WriteEncodedValue(authority.RawData);
                using (writer.PushSetOf())
                using (writer.PushSequence())                                    // SignerInfo
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())                                // issuer and serial number
                    {
                        writer.WriteEncodedValue(authority.IssuerName.RawData);
                        writer.WriteInteger(new BigInteger(authority.GetSerialNumber()));
                    }
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(OidSha256);
                        writer.WriteNull();
                    }
                    using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true))) Attributes(writer);
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("1.2.840.113549.1.1.1");
                        writer.WriteNull();
                    }
                    writer.WriteOctetString(signature);
                }
            }
        }
        return writer.Encode();
    }
}
