using System.Buffers.Binary;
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
        using var key = RSA.Create(2048);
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
        var key = hash.GetHashAndReset()[..keyBytes];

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
            key = MD5.HashData(input)[..Math.Min(fileKey.Length + 5, 16)];
        }
        if (cfm == "V2") return Rc4.Apply(key, data);
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = RandomNumberGenerator.GetBytes(16);
        return [.. iv, .. aes.EncryptCbc(data, iv, PaddingMode.PKCS7)];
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
