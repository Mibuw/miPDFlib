// netstandard2.0: the authority information access extension (RFC 5280, 4.2.2.1), which .NET has from .NET 7 on.
#if NETSTANDARD2_0
using System.Formats.Asn1;

namespace System.Security.Cryptography.X509Certificates
{
    /// <summary>Authority information access (1.3.6.1.5.5.7.1.1): where the OCSP responder and the issuer certificate are.</summary>
    internal sealed class X509AuthorityInformationAccessExtension : X509Extension
    {
        private const string ExtensionOid = "1.3.6.1.5.5.7.1.1";
        private const string OcspOid = "1.3.6.1.5.5.7.48.1";
        private const string CaIssuersOid = "1.3.6.1.5.5.7.48.2";
        private static readonly Asn1Tag UriTag = new(TagClass.ContextSpecific, 6);

        public X509AuthorityInformationAccessExtension(byte[] rawData, bool critical = false)
            : base(ExtensionOid, rawData, critical)
        {
            _ = Read(rawData); // as in .NET: the constructor rejects data that is not a valid extension value
        }

        public X509AuthorityInformationAccessExtension(IEnumerable<string>? ocspUris, IEnumerable<string>? caIssuersUris, bool critical = false)
            : base(ExtensionOid, Encode(ocspUris, caIssuersUris), critical)
        {
        }

        public IEnumerable<string> EnumerateOcspUris() => EnumerateUris(OcspOid);

        public IEnumerable<string> EnumerateCAIssuersUris() => EnumerateUris(CaIssuersOid);

        public IEnumerable<string> EnumerateUris(string accessMethodOid) =>
            Read(RawData).Where(d => d.Method == accessMethodOid && d.Uri != null).Select(d => d.Uri!).ToList();

        private static List<(string Method, string? Uri)> Read(byte[] rawData)
        {
            try
            {
                var result = new List<(string, string?)>();
                var reader = new AsnReader(rawData, AsnEncodingRules.DER);
                var descriptions = reader.ReadSequence();
                reader.ThrowIfNotEmpty();
                while (descriptions.HasData)
                {
                    var description = descriptions.ReadSequence();
                    string method = description.ReadObjectIdentifier();
                    // accessLocation is a GeneralName; only uniformResourceIdentifier [6] names a location here
                    string? uri = description.PeekTag().HasSameClassAndValue(UriTag)
                        ? description.ReadCharacterString(UniversalTagNumber.IA5String, UriTag)
                        : null;
                    if (uri == null) description.ReadEncodedValue();
                    description.ThrowIfNotEmpty();
                    result.Add((method, uri));
                }
                return result;
            }
            catch (AsnContentException ex)
            {
                throw new CryptographicException("Invalid authority information access extension.", ex);
            }
        }

        private static byte[] Encode(IEnumerable<string>? ocspUris, IEnumerable<string>? caIssuersUris)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                foreach (var (method, uris) in new[] { (OcspOid, ocspUris), (CaIssuersOid, caIssuersUris) })
                    foreach (var uri in uris ?? Array.Empty<string>())
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier(method);
                            writer.WriteCharacterString(UniversalTagNumber.IA5String, uri, UriTag);
                        }
            }
            return writer.Encode();
        }
    }
}
#endif
