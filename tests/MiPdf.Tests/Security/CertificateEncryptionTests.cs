using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;

namespace MiPdf.Tests.Security;

public sealed class CertificateEncryptionTests : IDisposable
{
    private readonly X509Certificate2 _alice = CreateCertificate("CN=Alice");
    private readonly X509Certificate2 _bob = CreateCertificate("CN=Bob");
    private readonly X509Certificate2 _eve = CreateCertificate("CN=Eve");

    private static X509Certificate2 CreateCertificate(string subject)
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    public void Dispose()
    {
        _alice.Dispose();
        _bob.Dispose();
        _eve.Dispose();
    }

    private byte[] CreateEncrypted(PdfEncryptionAlgorithm algorithm, PdfPermissions permissions = PdfPermissions.All, bool encryptMetadata = true)
    {
        // PDF 1.4, so that encrypting raises the version
        var doc = PdfDocument.Create();
        doc.Version = "1.4";
        doc.Info.Title = "Secret title";
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Secret content", PdfStandardFont.Helvetica, 12, 72, 700);
        // the recipients' certificates without private keys, as they would come from a directory
        var options = new PdfEncryptionOptions { Algorithm = algorithm, Permissions = permissions, EncryptMetadata = encryptMetadata };
        options.Recipients.Add(X509CertificateLoader.LoadCertificate(_alice.RawData));
        options.Recipients.Add(X509CertificateLoader.LoadCertificate(_bob.RawData));
        doc.Encrypt(options);
        // whoever encrypts the document keeps every permission
        Assert.True(doc.IsOwnerAccess);
        return doc.ToArray();
    }

    private static PdfDictionary DefaultCryptFilter(PdfDictionary encrypt) =>
        encrypt.GetDictionary(PdfName.CF)!.GetDictionary(PdfName.Get("DefaultCryptFilter"))!;

    /// <summary>
    /// Every recipient opens the document. The encryption dictionary (ISO 32000-2, 7.6.5) has /SubFilter
    /// /adbe.pkcs7.s5 and the crypt filter /DefaultCryptFilter, which asks for the certificate when the document is
    /// opened; the key length is given in bits; the version is that of the crypt filters (1.5), of AES-128 (1.6) or of
    /// AES-256 (2.0).
    /// </summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, 5, "2.0", "AESV3", 256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, 4, "1.6", "AESV2", 128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, 4, "1.5", "V2", 128)]
    public void EveryRecipientCanOpenTheDocument(PdfEncryptionAlgorithm algorithm, int version, string pdfVersion, string cfm, int bits)
    {
        var bytes = CreateEncrypted(algorithm);
        Assert.DoesNotContain("Secret", Encoding.Latin1.GetString(bytes));
        Assert.Contains("/Adobe.PubSec", Encoding.Latin1.GetString(bytes));

        foreach (var certificate in new[] { _alice, _bob })
        {
            using var doc = PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = certificate });
            Assert.True(doc.IsEncrypted);
            Assert.True(doc.IsCertificateEncrypted);
            Assert.True(doc.IsOwnerAccess);
            Assert.Equal(version, doc.EncryptionRevision);
            Assert.Equal(pdfVersion, doc.Version);
            Assert.Equal("Secret title", doc.Info.Title);
            Assert.Equal("Secret content", doc.GetPage(1).ExtractText());

            var encrypt = doc.Trailer.GetDictionary(PdfName.Encrypt)!;
            var filter = DefaultCryptFilter(encrypt);
            Assert.Equal(("adbe.pkcs7.s5", "DefaultCryptFilter", "DefaultCryptFilter"),
                (encrypt.GetName(PdfName.SubFilter)?.Value, encrypt.GetName(PdfName.StmF)?.Value, encrypt.GetName(PdfName.StrF)?.Value));
            Assert.Equal((cfm, "DocOpen"), (filter.GetName(PdfName.CFM)?.Value, filter.GetName(PdfName.Get("AuthEvent"))?.Value));
            Assert.Equal((bits, bits), (encrypt.GetInt(PdfName.Length), filter.GetInt(PdfName.Length)));
            Assert.True(encrypt.GetBool(PdfName.EncryptMetadata, true));
        }
    }

    [Fact]
    public void OthersCannotOpenTheDocument()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes256);
        var withoutCertificate = Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes));
        Assert.Contains("encrypted for certificates", withoutCertificate.Message);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = _eve }));
        // a certificate without its private key cannot decrypt
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = X509CertificateLoader.LoadCertificate(_alice.RawData) }));
    }

    /// <summary>
    /// An entry is for a certificate if both its issuer and its serial number are those of the certificate: a
    /// certificate of the same issuer with another serial number, or of another issuer with the same serial number, is
    /// told that the document is not encrypted for it (no decryption with its key is tried, which would report a key
    /// that cannot decrypt).
    /// </summary>
    [Fact]
    public void ARecipientIsKnownByItsIssuerAndSerialNumber()
    {
        byte[] serial = { 0x31, 0x41, 0x59, 0x26 };
        using var carol = IssuedCertificate("CN=Carol", "CN=Carol's CA", serial);
        using var sameIssuer = IssuedCertificate("CN=Carol", "CN=Carol's CA", new byte[] { 0x27, 0x18, 0x28 });
        using var sameSerial = IssuedCertificate("CN=Carol", "CN=Another CA", serial);
        Assert.Equal(carol.Issuer, sameIssuer.Issuer);
        Assert.Equal(carol.SerialNumber, sameSerial.SerialNumber);

        var doc = PdfDocument.Create();
        doc.AddPage();
        var options = new PdfEncryptionOptions { Algorithm = PdfEncryptionAlgorithm.Aes256 };
        options.Recipients.Add(X509CertificateLoader.LoadCertificate(carol.RawData));
        doc.Encrypt(options);
        var bytes = doc.ToArray();

        using (var opened = PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = carol }))
            Assert.Equal(1, opened.PageCount);
        foreach (var other in new[] { sameIssuer, sameSerial })
        {
            var error = Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = other }));
            Assert.Equal("The document is not encrypted for this certificate.", error.Message);
        }
    }

    /// <summary>
    /// A certificate with an RSA key, of this issuer and serial number (signed with its own key: only the names matter
    /// here).
    /// </summary>
    private static X509Certificate2 IssuedCertificate(string subject, string issuer, byte[] serial)
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, true));
        using var issued = request.Create(new X500DistinguishedName(issuer), X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), serial);
        return issued.CopyWithPrivateKey(key);
    }

    /// <summary>
    /// The content for the recipients holds the 20-byte seed and the 4 bytes of the permissions: an entry for the
    /// certificate whose content is shorter is refused, not read past its end.
    /// </summary>
    [Fact]
    public void AnEntryWithoutThePermissionsIsRefused()
    {
        var seed = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();
        var encrypt = PublicKeyEncryption(new PdfArray(new PdfString(Entry(seed, _alice), hex: true)));
        Assert.Throws<PdfPasswordException>(() => PublicKeySecurity.Open(encrypt, _alice));
    }

    /// <summary>
    /// An encryption dictionary without /Recipients is reported as such, and names no kind of key for the quantum
    /// safety report.
    /// </summary>
    [Fact]
    public void AnEncryptionDictionaryWithoutRecipients()
    {
        var encrypt = PublicKeyEncryption(null);
        var error = Assert.Throws<PdfException>(() => PublicKeySecurity.Open(encrypt, _alice));
        Assert.Equal("Encryption dictionary without /Recipients.", error.Message);
        Assert.Empty(PublicKeySecurity.RecipientKeyKinds(encrypt));
    }

    /// <summary>
    /// With crypt filters (/V 4 and 5) the /Recipients of the crypt filter count, as for opening the document, not an
    /// entry a writer left in the encryption dictionary (here one that is no CMS at all).
    /// </summary>
    [Fact]
    public void WithCryptFiltersTheRecipientsOfTheCryptFilterGiveTheKindsOfKey()
    {
        var content = new byte[24];
        var encrypt = PublicKeyEncryption(new PdfArray(new PdfString(Entry(content, _alice), hex: true)));
        encrypt[PdfName.Get("Recipients")] = new PdfArray(new PdfString(new byte[] { 0x30, 0x03, 0x02, 0x01, 0x00 }, hex: true));
        Assert.Equal(new[] { "RSA" }, PublicKeySecurity.RecipientKeyKinds(encrypt));
    }

    /// <summary>
    /// Other writers may address an entry by the subject key identifier of the certificate instead of its issuer and
    /// serial number: the certificate with that identifier opens it; one with another identifier, or without one, is
    /// told that the document is not encrypted for it.
    /// </summary>
    [Fact]
    public void AnEntryAddressedByTheSubjectKeyIdentifier()
    {
        using var dana = CertificateWithKeyIdentifier("CN=Dana");
        using var otherIdentifier = CertificateWithKeyIdentifier("CN=Dana");
        var cms = new EnvelopedCms(new ContentInfo(new byte[24]));
        cms.Encrypt(new CmsRecipient(SubjectIdentifierType.SubjectKeyIdentifier, X509CertificateLoader.LoadCertificate(dana.RawData)));
        var encrypt = PublicKeyEncryption(new PdfArray(new PdfString(cms.Encode(), hex: true)));

        Assert.NotNull(PublicKeySecurity.Open(encrypt, dana));
        Assert.Empty(_eve.Extensions.OfType<X509SubjectKeyIdentifierExtension>());
        foreach (var other in new[] { otherIdentifier, _eve })
        {
            var error = Assert.Throws<PdfPasswordException>(() => PublicKeySecurity.Open(encrypt, other));
            Assert.Equal("The document is not encrypted for this certificate.", error.Message);
        }
    }

    private static X509Certificate2 CertificateWithKeyIdentifier(string subject)
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    /// <summary>A /Recipients entry: the content enveloped for the certificate, its key transported with RSA.</summary>
    private static byte[] Entry(byte[] content, X509Certificate2 certificate)
    {
        var cms = new EnvelopedCms(new ContentInfo(content));
        cms.Encrypt(new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, X509CertificateLoader.LoadCertificate(certificate.RawData)));
        return cms.Encode();
    }

    /// <summary>An encryption dictionary of certificate encryption with AES-256 whose crypt filter has these /Recipients (none if null).</summary>
    private static PdfDictionary PublicKeyEncryption(PdfObject? recipients)
    {
        var filter = new PdfDictionary { [PdfName.CFM] = PdfName.Get("AESV3"), [PdfName.Length] = new PdfNumber(256) };
        if (recipients != null) filter[PdfName.Get("Recipients")] = recipients;
        return new PdfDictionary
        {
            [PdfName.Filter] = PdfName.Get("Adobe.PubSec"),
            [PdfName.SubFilter] = PdfName.Get("adbe.pkcs7.s5"),
            [PdfName.V] = new PdfNumber(5),
            [PdfName.CF] = new PdfDictionary { [PdfName.Get("DefaultCryptFilter")] = filter },
            [PdfName.StmF] = PdfName.Get("DefaultCryptFilter"),
            [PdfName.StrF] = PdfName.Get("DefaultCryptFilter"),
        };
    }

    [Fact]
    public void PermissionsApplyToTheRecipients()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes256, PdfPermissions.Print | PdfPermissions.CopyContents);
        using var doc = PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = _bob });
        Assert.Equal(PdfPermissions.Print | PdfPermissions.CopyContents, doc.Permissions);
        Assert.False(doc.IsOwnerAccess);
        Assert.Throws<PdfException>(() => doc.RemoveEncryption());
    }

    [Fact]
    public void UnencryptedMetadataAndIncrementalUpdates()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes128, encryptMetadata: false);
        byte[] updated;
        using (var doc = PdfDocument.Open(bytes, new PdfOpenOptions { Certificate = _alice }))
        {
            // the crypt filter says it for the recipients, the encryption dictionary for readers that look there
            var encrypt = doc.Trailer.GetDictionary(PdfName.Encrypt)!;
            Assert.False(encrypt.GetBool(PdfName.EncryptMetadata, true));
            Assert.False(DefaultCryptFilter(encrypt).GetBool(PdfName.EncryptMetadata, true));
            using (var c = doc.AddPage().GetCanvas()) c.DrawText("Second page", PdfStandardFont.Helvetica, 12, 72, 700);
            updated = doc.ToArray(new PdfSaveOptions { Incremental = true });
        }
        Assert.Equal(bytes, updated.AsSpan(0, bytes.Length).ToArray());
        using var reopened = PdfDocument.Open(updated, new PdfOpenOptions { Certificate = _bob });
        Assert.Equal("Second page", reopened.GetPage(2).ExtractText());
        Assert.Equal("Secret content", reopened.GetPage(1).ExtractText());
    }

    [Theory]
    [InlineData("user", "")]
    [InlineData("", "owner")]
    public void PasswordsAndRecipientsCannotBeCombined(string user, string owner)
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        var options = new PdfEncryptionOptions { UserPassword = user, OwnerPassword = owner };
        options.Recipients.Add(_alice);
        Assert.Contains("not both", Assert.Throws<ArgumentException>(() => doc.Encrypt(options)).Message);
    }

    /// <summary>
    /// The recipients and the key are those of the crypt filter of the streams, else of the strings: here the
    /// encryption dictionary says that the streams are not encrypted, the strings are read with the key of /StrF.
    /// </summary>
    [Fact]
    public void WithoutEncryptedStreamsTheStringsGiveTheKey()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes256);
        var (encrypt, trailer) = BrokenEncryptionTests.ReadEncryption(bytes, new PdfOpenOptions { Certificate = _alice });
        encrypt[PdfName.StmF] = PdfName.Identity;
        using var doc = PdfDocument.Open(BrokenEncryptionTests.WithEncryption(bytes, trailer, encrypt), new PdfOpenOptions { Certificate = _alice });
        Assert.Equal("Secret title", doc.Info.Title);
    }

    /// <summary>
    /// The older form of certificate encryption (/V 2, /SubFilter /adbe.pkcs7.s4, ISO 32000-2, 7.6.5): /Recipients is
    /// in the encryption dictionary, the key length in its /Length. A document encrypted with an RC4 crypt filter of 128
    /// bits has the same file key in that form. A single /Recipients string, not in an array, is read as well.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecipientsInTheEncryptionDictionary(bool single)
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Rc4_128);
        var (encrypt, trailer) = BrokenEncryptionTests.ReadEncryption(bytes, new PdfOpenOptions { Certificate = _alice });
        var recipients = DefaultCryptFilter(encrypt).GetArray(PdfName.Get("Recipients"))!;
        foreach (var key in new[] { PdfName.CF, PdfName.StmF, PdfName.StrF }) encrypt.Remove(key);
        encrypt[PdfName.SubFilter] = PdfName.Get("adbe.pkcs7.s4");
        encrypt.Set(PdfName.V, 2);
        encrypt[PdfName.Get("Recipients")] = single ? recipients[0] : recipients;

        using var doc = PdfDocument.Open(BrokenEncryptionTests.WithEncryption(bytes, trailer, encrypt), new PdfOpenOptions { Certificate = _bob });
        Assert.Equal("Secret title", doc.Info.Title);
        Assert.Equal("Secret content", doc.GetPage(1).ExtractText());
        Assert.Contains(doc.CheckQuantumSafety(), finding => finding.Contains("encrypted for certificates with RSA: ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The quantum safety report says how the file key is encrypted for the recipients, each kind once (Alice and Bob
    /// both have RSA keys), with the crypt filters of AES-256 and of AES-128.
    /// </summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    public void TheQuantumSafetyReportNamesEachKindOfKeyOnce(PdfEncryptionAlgorithm algorithm)
    {
        using var doc = PdfDocument.Open(CreateEncrypted(algorithm), new PdfOpenOptions { Certificate = _alice });
        Assert.Contains(doc.CheckQuantumSafety(), finding => finding.Contains("encrypted for certificates with RSA: ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The file key of certificate encryption (ISO 32000-2, 7.6.5.3), computed here as the standard says: SHA-1
    /// (SHA-256 for AES-256) of the 20-byte seed in the content for the recipients, of all /Recipients entries in their
    /// order and, if the metadata is not encrypted, of four bytes 0xFF; its first n bytes, n from /Length of the crypt
    /// filter (in bits, or by some writers in bytes), for /V 2 (/SubFilter /adbe.pkcs7.s4, /Recipients in the encryption
    /// dictionary) from /Length of the encryption dictionary. Alice's entry lies between two for Eve. The handler reads
    /// a string encrypted with that key (Algorithm 1, or 1.A for AES-256).
    /// </summary>
    [Theory]
    [InlineData("AESV3", 5, 256, 32, true)]
    [InlineData("AESV3", 5, 256, 32, false)]
    [InlineData("AESV2", 4, 128, 16, true)]
    [InlineData("V2", 4, 128, 16, false)]
    [InlineData("V2", 4, 16, 16, true)]
    [InlineData("V2", 4, 40, 5, true)]
    [InlineData("V2", 4, 5, 5, true)]
    [InlineData("V2", 2, 128, 16, true)]
    [InlineData("V2", 2, 40, 5, true)]
    public void TheFileKeyIsDerivedAsTheStandardSays(string cfm, int v, int length, int keyBytes, bool encryptMetadata)
    {
        var seed = RandomNumberGenerator.GetBytes(20);
        var content = new byte[24];
        seed.CopyTo(content, 0);
        BinaryPrimitives.WriteInt32BigEndian(content.AsSpan(20), unchecked((int)0xFFFFF0C0) | (int)PdfPermissions.All);
        byte[] EntryFor(X509Certificate2 certificate)
        {
            var cms = new EnvelopedCms(new ContentInfo(content));
            cms.Encrypt(new CmsRecipient(X509CertificateLoader.LoadCertificate(certificate.RawData)));
            return cms.Encode();
        }
        var entries = new[] { EntryFor(_eve), EntryFor(_alice), EntryFor(_eve) };

        using var hash = IncrementalHash.CreateHash(cfm == "AESV3" ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(seed);
        foreach (var entry in entries) hash.AppendData(entry);
        if (!encryptMetadata) hash.AppendData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
        var key = hash.GetHashAndReset().AsSpan()[..keyBytes].ToArray();

        var recipients = new PdfArray(entries.Select(entry => (PdfObject)new PdfString(entry, hex: true)).ToArray());
        var encrypt = new PdfDictionary { [PdfName.Filter] = PdfName.Get("Adobe.PubSec"), [PdfName.V] = new PdfNumber(v) };
        if (v < 4)
        {
            encrypt[PdfName.SubFilter] = PdfName.Get("adbe.pkcs7.s4");
            encrypt[PdfName.Length] = new PdfNumber(length);
            encrypt[PdfName.Get("Recipients")] = recipients;
        }
        else
        {
            var filter = new PdfDictionary
            {
                [PdfName.CFM] = PdfName.Get(cfm),
                [PdfName.Length] = new PdfNumber(length),
                [PdfName.Get("Recipients")] = recipients,
            };
            if (!encryptMetadata) filter.Set(PdfName.EncryptMetadata, false);
            encrypt[PdfName.SubFilter] = PdfName.Get("adbe.pkcs7.s5");
            encrypt[PdfName.CF] = new PdfDictionary { [PdfName.Get("DefaultCryptFilter")] = filter };
            encrypt[PdfName.StmF] = PdfName.Get("DefaultCryptFilter");
            encrypt[PdfName.StrF] = PdfName.Get("DefaultCryptFilter");
        }

        var text = Encoding.ASCII.GetBytes("Secret string");
        var handler = PublicKeySecurity.Open(encrypt, _alice);
        Assert.Equal(text, handler.DecryptString(EncryptedWith(key, cfm, text, 7, 0), 7, 0));
    }

    /// <summary>Algorithm 1 (ISO 32000-2, 7.6.3.2) for RC4 and AES-128, Algorithm 1.A for AES-256.</summary>
    private static byte[] EncryptedWith(byte[] fileKey, string cfm, byte[] data, int number, int generation)
    {
        var key = fileKey;
        if (cfm != "AESV3")
        {
            // the low 3 bytes of the object number and 2 of the generation, for AES with "sAlT"
            byte[] input = [.. fileKey, (byte)number, (byte)(number >> 8), (byte)(number >> 16), (byte)generation, (byte)(generation >> 8)];
            if (cfm == "AESV2") input = [.. input, .. "sAlT"u8];
            key = MD5.HashData(input).AsSpan()[..Math.Min(fileKey.Length + 5, 16)].ToArray();
        }
        if (cfm == "V2") return Rc4.Apply(key, data);
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = RandomNumberGenerator.GetBytes(16);
        return [.. iv, .. aes.EncryptCbc(data, iv, PaddingMode.PKCS7)];
    }

    /// <summary>A certificate for an EC key that may be used for key agreement, with its key, as from a PKCS #12 file.</summary>
    private static X509Certificate2 CreateEcCertificate(string subject, out ECParameters publicKey)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyAgreement, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        publicKey = key.ExportParameters(false);
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12, "secret"), "secret");
    }

    /// <summary>
    /// An enveloped-data (RFC 5652, 6.1) of the content for an EC key by key agreement as RFC 5753 describes it, which
    /// .NET does not write: an ephemeral key of the originator, ECDH with the key of the recipient, the KDF of ANSI X9.63
    /// with SHA-256 and the content-encryption key wrapped with AES-256 (RFC 3394); the content in AES-256-CBC.
    /// </summary>
    private static byte[] KeyAgreementEntry(byte[] content, X509Certificate2 recipient, ECParameters recipientKey)
    {
        const string KeyWrap = "2.16.840.1.101.3.4.1.45";
        var cek = RandomNumberGenerator.GetBytes(32);
        var iv = RandomNumberGenerator.GetBytes(16);
        byte[] encryptedContent;
        using (var aes = Aes.Create())
        {
            aes.Key = cek;
            encryptedContent = aes.EncryptCbc(content, iv, PaddingMode.PKCS7);
        }

        // ECC-CMS-SharedInfo: the key-wrap algorithm and the length of its key in bits
        var sharedInfo = new AsnWriter(AsnEncodingRules.DER);
        using (sharedInfo.PushSequence())
        {
            using (sharedInfo.PushSequence()) sharedInfo.WriteObjectIdentifier(KeyWrap);
            using (sharedInfo.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, true))) sharedInfo.WriteOctetString(new byte[] { 0, 0, 1, 0 });
        }
        using var ephemeral = ECDiffieHellman.Create(recipientKey.Curve);
        using var recipientPublic = ECDiffieHellman.Create(recipientKey);
        var kek = ephemeral.DeriveKeyFromHash(recipientPublic.PublicKey, HashAlgorithmName.SHA256, null, [0, 0, 0, 1, .. sharedInfo.Encode()]);
        var point = ephemeral.ExportParameters(false).Q;

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.3");
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(2);
                using (writer.PushSetOf())
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                {
                    writer.WriteInteger(3);
                    // originator [0]: the originatorKey [1], the ephemeral public key
                    using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                    using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                    {
                        using (writer.PushSequence()) writer.WriteObjectIdentifier("1.2.840.10045.2.1");
                        writer.WriteBitString([0x04, .. point.X!, .. point.Y!]);
                    }
                    // dhSinglePass-stdDH-sha256kdf-scheme with AES-256 key wrap
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("1.3.132.1.11.1");
                        using (writer.PushSequence()) writer.WriteObjectIdentifier(KeyWrap);
                    }
                    using (writer.PushSequence())
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteEncodedValue(recipient.IssuerName.RawData);
                            writer.WriteInteger(Convert.FromHexString(recipient.SerialNumber));
                        }
                        writer.WriteOctetString(AesKeyWrap(kek, cek));
                    }
                }
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("2.16.840.1.101.3.4.1.42");
                        writer.WriteOctetString(iv);
                    }
                    writer.WriteOctetString(encryptedContent, new Asn1Tag(TagClass.ContextSpecific, 0));
                }
            }
        }
        return writer.Encode();
    }

    /// <summary>The AES key wrap of RFC 3394.</summary>
    private static byte[] AesKeyWrap(byte[] kek, byte[] key)
    {
        int n = key.Length / 8;
        var a = new byte[] { 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6 };
        var r = Enumerable.Range(0, n).Select(i => key.AsSpan(8 * i, 8).ToArray()).ToArray();
        using var aes = Aes.Create();
        aes.Key = kek;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var encryptor = aes.CreateEncryptor();
        for (int j = 0; j < 6; j++)
            for (int i = 0; i < n; i++)
            {
                var b = encryptor.TransformFinalBlock([.. a, .. r[i]], 0, 16);
                long t = (long)n * j + i + 1;
                for (int k = 0; k < 8; k++) a[k] = (byte)(b[k] ^ (byte)(t >> (8 * (7 - k))));
                r[i] = b.AsSpan(8, 8).ToArray();
            }
        return [.. a, .. r.SelectMany(x => x)];
    }

    /// <summary>
    /// Other writers encrypt for EC keys by ECDH key agreement (RFC 5753), which miPDFlib does not write. The kinds of
    /// keys are read without a private key, and Alice's RSA key opens the document. Whether an EC key decrypts its
    /// entry depends on the platform: .NET decrypts it with the ECDH key of the certificate in its managed CMS, the CMS
    /// of Windows did not for these keys. The document then opens with the right file key, or PdfPasswordException
    /// says that the key cannot decrypt it - no other exception (.NET 8 threw ArgumentException for an EC key from a
    /// PKCS #12 file, which Windows keeps as ECDSA key). On .NET, Dave's ECDH key may be used for key agreement only.
    /// </summary>
    [NotOnMonoFact("Mono has no elliptic curves")]
    public void EcKeysOpenTheDocumentWhereThePlatformDecryptsTheirEntries()
    {
        var seed = RandomNumberGenerator.GetBytes(20);
        var content = new byte[24];
        seed.CopyTo(content, 0);
        BinaryPrimitives.WriteInt32BigEndian(content.AsSpan(20), unchecked((int)0xFFFFF0C0) | (int)PdfPermissions.All);
        using var carol = CreateEcCertificate("CN=Carol", out var carolKey);
        var ecRecipients = new List<(X509Certificate2 Certificate, ECParameters Key)> { (carol, carolKey) };
#if NET
        using var daveKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=Dave"), new PublicKey(daveKey), HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyAgreement, true));
        using var davePublic = request.Create(new X500DistinguishedName("CN=Dave's CA"), X509SignatureGenerator.CreateForECDsa(issuerKey),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 7 });
        using var dave = davePublic.CopyWithPrivateKey(daveKey);
        ecRecipients.Add((dave, daveKey.ExportParameters(false)));
#endif
        var forAlice = new EnvelopedCms(new ContentInfo(content));
        forAlice.Encrypt(new CmsRecipient(X509CertificateLoader.LoadCertificate(_alice.RawData)));
        var entries = new[] { forAlice.Encode() }.Concat(ecRecipients.Select(r => KeyAgreementEntry(content, r.Certificate, r.Key))).ToArray();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(seed);
        foreach (var entry in entries) hash.AppendData(entry);
        var key = hash.GetHashAndReset().AsSpan()[..16].ToArray();
        var encrypt = new PdfDictionary
        {
            [PdfName.Filter] = PdfName.Get("Adobe.PubSec"),
            [PdfName.V] = new PdfNumber(2),
            [PdfName.SubFilter] = PdfName.Get("adbe.pkcs7.s4"),
            [PdfName.Length] = new PdfNumber(128),
            [PdfName.Get("Recipients")] = new PdfArray(entries.Select(entry => (PdfObject)new PdfString(entry, hex: true)).ToArray()),
        };
        Assert.Equal(new[] { "RSA", "ECDH" }, PublicKeySecurity.RecipientKeyKinds(encrypt));

        var text = Encoding.ASCII.GetBytes("Secret string");
        var encrypted = EncryptedWith(key, "V2", text, 7, 0);
        Assert.Equal(text, PublicKeySecurity.Open(encrypt, _alice).DecryptString(encrypted, 7, 0));
        foreach (var (certificate, _) in ecRecipients)
        {
            StandardSecurityHandler handler;
            try
            {
                handler = PublicKeySecurity.Open(encrypt, certificate);
            }
            catch (PdfPasswordException ex)
            {
                Assert.Contains("encrypted for this certificate, but its private key cannot decrypt it here", ex.Message);
                continue;
            }
            Assert.Equal(text, handler.DecryptString(encrypted, 7, 0));
        }
    }

    [Fact]
    public void OpenedFromStreamAndFile()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes256);
        using (var doc = PdfDocument.Open(new MemoryStream(bytes), new PdfOpenOptions { Certificate = _alice }))
            Assert.Equal("Secret content", doc.GetPage(1).ExtractText());
        var path = Path.Combine(Path.GetTempPath(), $"mipdf-cert-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, bytes);
            using var doc = PdfDocument.Open(path, new PdfOpenOptions { Certificate = _alice, ReadFromFile = true });
            Assert.Equal("Secret content", doc.GetPage(1).ExtractText());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
