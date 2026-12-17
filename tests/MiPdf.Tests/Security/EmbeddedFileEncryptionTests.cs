using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MiPdf.Filters;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;

namespace MiPdf.Tests.Security;

/// <summary>
/// Embedded files encrypted apart (/EFF, ISO 32000-2, 7.6.6): written and read by miPDFlib with passwords and for
/// certificates, documents opened without the password that only their embedded files need (/AuthEvent /EFOpen), and
/// streams with a crypt filter of their own. The regression corpus has such a file written without miPDFlib.
/// </summary>
public sealed class EmbeddedFileEncryptionTests : IDisposable
{
    private static readonly byte[] Secret = Encoding.ASCII.GetBytes("The secret attachment, " + string.Concat(Enumerable.Range(0, 40).Select(i => i + " ")));
    private static readonly byte[] Second = Encoding.ASCII.GetBytes("The second attachment");

    private readonly X509Certificate2 _alice = CreateCertificate("CN=Alice");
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
        _eve.Dispose();
    }

    private static PdfDocument Unencrypted()
    {
        // PDF 1.4, so that encrypting raises the version
        var doc = PdfDocument.Create();
        doc.Version = "1.4";
        doc.Info.Title = "Open title";
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Open content", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.AddAttachment("secret.txt", Secret, "text/plain", "The description");
        return doc;
    }

    private static byte[] Save(PdfDocument doc, PdfSaveOptions? options = null)
    {
        using var ms = new MemoryStream();
        doc.Save(ms, options ?? new PdfSaveOptions());
        return ms.ToArray();
    }

    private static PdfEncryptionOptions EmbeddedFilesOnly(PdfEncryptionAlgorithm algorithm) =>
        new() { Algorithm = algorithm, UserPassword = "user", OwnerPassword = "owner", EncryptEmbeddedFilesOnly = true };

    private static byte[] Encrypted(PdfEncryptionAlgorithm algorithm)
    {
        using var doc = Unencrypted();
        doc.Encrypt(EmbeddedFilesOnly(algorithm));
        return Save(doc);
    }

    private static bool Contains(byte[] data, byte[] part) => data.AsSpan().IndexOf(part) >= 0;

    /// <summary>
    /// Only the embedded files are encrypted: the document opens without a password, its pages, strings and the
    /// dictionaries of its embedded files are read, the data of the embedded files needs the user or the owner
    /// password. The encryption dictionary has /StmF and /StrF /Identity and /EFF with /AuthEvent /EFOpen, the version
    /// is that of /EFF (1.6), or of AES-256.
    /// </summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "2.0", 5, 6, "AESV3")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "1.6", 4, 4, "AESV2")]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, "1.6", 4, 4, "V2")]
    public void OnlyTheEmbeddedFilesAreEncrypted(PdfEncryptionAlgorithm algorithm, string version, int v, int r, string cfm)
    {
        var pdf = Encrypted(algorithm);
        // the data of the embedded file is not in the file as written unencrypted (Flate-compressed)
        Assert.True(Contains(Save(Unencrypted()), FlateFilter.Encode(Secret)));
        Assert.False(Contains(pdf, FlateFilter.Encode(Secret)));

        using (var doc = PdfDocument.Open(pdf))
        {
            Assert.True(doc.IsEncrypted);
            Assert.True(doc.EmbeddedFilesNeedPassword);
            Assert.False(doc.IsOwnerAccess);
            Assert.Equal(version, doc.Version);
            Assert.Contains("Open content", doc.GetPage(1).ExtractText());
            Assert.Equal("Open title", doc.Info.Title);
            var attachment = Assert.Single(doc.Attachments);
            Assert.Equal(("secret.txt", "text/plain", "The description", (long?)Secret.Length),
                (attachment.FileName, attachment.MimeType, attachment.Description, attachment.Size));
            var ex = Assert.Throws<PdfPasswordException>(() => attachment.GetData());
            Assert.Equal(PdfStream.EncryptedDataMessage, ex.Message);

            var encrypt = doc.Trailer.GetDictionary(PdfName.Encrypt)!;
            Assert.Equal((v, r), (encrypt.GetInt(PdfName.V), encrypt.GetInt(PdfName.Get("R"))));
            Assert.Equal(("Identity", "Identity", "StdCF"),
                (encrypt.GetName(PdfName.StmF)?.Value, encrypt.GetName(PdfName.StrF)?.Value, encrypt.GetName(PdfName.Get("EFF"))?.Value));
            var filter = encrypt.GetDictionary(PdfName.CF)!.GetDictionary(PdfName.StdCF)!;
            Assert.Equal((cfm, "EFOpen"), (filter.GetName(PdfName.CFM)?.Value, filter.GetName(PdfName.Get("AuthEvent"))?.Value));
        }

        foreach (var (password, owner) in new[] { ("user", false), ("owner", true) })
        {
            using var doc = PdfDocument.Open(pdf, password);
            Assert.False(doc.EmbeddedFilesNeedPassword);
            Assert.Equal(owner, doc.IsOwnerAccess);
            Assert.Equal(Secret, doc.Attachments[0].GetData());
            Assert.Equal("Open title", doc.Info.Title);
        }
        Assert.Equal("Invalid password.", Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(pdf, "wrong")).Message);
    }

    /// <summary>
    /// The encryption dictionary says what is encrypted: without /EFF, embedded files are encrypted as the other streams
    /// (/StmF), here not at all, and the data in the file is taken as it is; the document needs the password when its
    /// streams are encrypted, or when the crypt filter of /EFF asks for it when the document is opened (/AuthEvent
    /// /DocOpen).
    /// </summary>
    [Theory]
    [InlineData("no EFF")]
    [InlineData("streams encrypted")]
    [InlineData("authorization on opening")]
    public void TheEncryptionDictionarySaysWhatIsEncrypted(string change)
    {
        var encrypted = Encrypted(PdfEncryptionAlgorithm.Aes128);
        var (encrypt, trailer) = BrokenEncryptionTests.ReadEncryption(encrypted, new PdfOpenOptions { Password = "user" });
        switch (change)
        {
            case "no EFF":
                encrypt.Remove(PdfName.Get("EFF"));
                break;
            case "streams encrypted":
                encrypt[PdfName.StmF] = PdfName.StdCF;
                break;
            case "authorization on opening":
                encrypt.GetDictionary(PdfName.CF)!.GetDictionary(PdfName.StdCF)![PdfName.Get("AuthEvent")] = PdfName.Get("DocOpen");
                break;
        }
        var pdf = BrokenEncryptionTests.WithEncryption(encrypted, trailer, encrypt);
        Assert.Equal("The document is password protected.", Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(pdf)).Message);
        using var doc = PdfDocument.Open(pdf, "user");
        Assert.False(doc.EmbeddedFilesNeedPassword);
        var raw = doc.Attachments[0].FileSpec.GetDictionary(PdfName.Get("EF"))!.GetStream(PdfName.F)!.RawBytes;
        if (change == "authorization on opening") Assert.Equal(Secret, doc.Attachments[0].GetData());
        else if (change == "no EFF") Assert.NotEqual(FlateFilter.Encode(Secret), raw);
    }

    /// <summary>
    /// For certificates as for passwords: without a certificate the document opens, the embedded files need one of the
    /// recipients. The permissions are in the /Recipients entries: without a certificate none are given.
    /// </summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public void EmbeddedFilesOnlyForCertificates(PdfEncryptionAlgorithm algorithm)
    {
        byte[] pdf;
        using (var source = Unencrypted())
        {
            var options = new PdfEncryptionOptions { Algorithm = algorithm, EncryptEmbeddedFilesOnly = true };
            options.Recipients.Add(X509CertificateLoader.LoadCertificate(_alice.RawData));
            source.Encrypt(options);
            pdf = Save(source);
        }
        Assert.False(Contains(pdf, FlateFilter.Encode(Secret)));

        using (var doc = PdfDocument.Open(pdf))
        {
            Assert.True(doc.IsCertificateEncrypted);
            Assert.True(doc.EmbeddedFilesNeedPassword);
            Assert.Equal(PdfPermissions.None, doc.Permissions);
            Assert.False(doc.IsOwnerAccess);
            Assert.Contains("Open content", doc.GetPage(1).ExtractText());
            Assert.Throws<PdfPasswordException>(() => doc.Attachments[0].GetData());
            var encrypt = doc.Trailer.GetDictionary(PdfName.Encrypt)!;
            Assert.Equal(("Identity", "Identity", "DefaultCryptFilter"),
                (encrypt.GetName(PdfName.StmF)?.Value, encrypt.GetName(PdfName.StrF)?.Value, encrypt.GetName(PdfName.Get("EFF"))?.Value));
            Assert.Equal("EFOpen", encrypt.GetDictionary(PdfName.CF)!.GetDictionary(PdfName.Get("DefaultCryptFilter"))!.GetName(PdfName.Get("AuthEvent"))?.Value);
        }

        using (var doc = PdfDocument.Open(pdf, new PdfOpenOptions { Certificate = _alice }))
        {
            Assert.False(doc.EmbeddedFilesNeedPassword);
            Assert.Equal(PdfPermissions.All, doc.Permissions);
            Assert.True(doc.IsOwnerAccess);
            Assert.Equal(Secret, doc.Attachments[0].GetData());
        }
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(pdf, new PdfOpenOptions { Certificate = _eve }));
        // as a wrong password: a certificate without its private key is not taken as none
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(pdf, new PdfOpenOptions { Certificate = X509CertificateLoader.LoadCertificate(_alice.RawData) }));
    }

    /// <summary>
    /// Without the password the data of the embedded files cannot be decrypted: it cannot be written to a complete save,
    /// to a document without encryption or to another document, and no embedded file can be added. An incremental save
    /// leaves the embedded files as they are.
    /// </summary>
    [Fact]
    public void WithoutThePasswordTheEmbeddedFilesStayAsTheyAre()
    {
        var pdf = Encrypted(PdfEncryptionAlgorithm.Aes128);
        using (var doc = PdfDocument.Open(pdf))
        {
            Assert.Throws<PdfPasswordException>(() => Save(doc));
            doc.Info.Title = "Changed title";
            var updated = Save(doc, new PdfSaveOptions { Incremental = true });
            using var again = PdfDocument.Open(updated, "user");
            Assert.Equal("Changed title", again.Info.Title);
            Assert.Equal(Secret, again.Attachments[0].GetData());
        }

        using (var doc = PdfDocument.Open(pdf))
        {
            doc.AddAttachment("new.txt", Second);
            Assert.Throws<PdfPasswordException>(() => Save(doc, new PdfSaveOptions { Incremental = true }));
        }

        using (var doc = PdfDocument.Open(pdf))
        {
            doc.IgnorePermissions = true;
            doc.RemoveEncryption();
            Assert.Throws<PdfPasswordException>(() => Save(doc));
        }

        using (var doc = PdfDocument.Open(pdf))
        using (var target = PdfDocument.Create())
        {
            var stream = doc.Attachments[0].FileSpec.GetDictionary(PdfName.Get("EF"))!.GetStream(PdfName.F)!;
            Assert.Throws<PdfPasswordException>(() => ((PdfStream)stream.Clone()).GetBytes());
            target.AddPage();
            target.Catalog[PdfName.Get("Copied")] = target.AddObject(target.ImportObject(stream));
            Assert.Throws<PdfPasswordException>(() => Save(target));
        }
    }

    [Fact]
    public void EncryptingOnlyEmbeddedFilesNeedsAUserPassword()
    {
        using var doc = Unencrypted();
        var options = EmbeddedFilesOnly(PdfEncryptionAlgorithm.Aes256);
        options.UserPassword = "";
        Assert.Contains("requires a user password", Assert.Throws<ArgumentException>(() => doc.Encrypt(options)).Message);
    }

    /// <summary>
    /// Without /StmF and /StrF streams and strings are not encrypted (/Identity is their default, ISO 32000-2, Table
    /// 20): the document opens without the password that only its embedded files need.
    /// </summary>
    [Fact]
    public void WithoutStmFAndStrFOnlyTheEmbeddedFilesAreEncrypted()
    {
        var encrypted = Encrypted(PdfEncryptionAlgorithm.Aes128);
        var (encrypt, trailer) = BrokenEncryptionTests.ReadEncryption(encrypted, new PdfOpenOptions { Password = "user" });
        encrypt.Remove(PdfName.StmF);
        encrypt.Remove(PdfName.StrF);
        var pdf = BrokenEncryptionTests.WithEncryption(encrypted, trailer, encrypt);
        using (var doc = PdfDocument.Open(pdf))
        {
            Assert.True(doc.EmbeddedFilesNeedPassword);
            Assert.Equal("Open title", doc.Info.Title);
        }
        using var withPassword = PdfDocument.Open(pdf, "user");
        Assert.Equal(Secret, withPassword.Attachments[0].GetData());
    }

    /// <summary>
    /// /Type is optional in embedded file streams: those of file specifications in the EmbeddedFiles name tree and in
    /// file attachment annotations are given /Type /EmbeddedFile when the document is saved, so that they are encrypted
    /// as embedded files.
    /// </summary>
    [Fact]
    public void EmbeddedFilesWithoutTypeAreEncryptedToo()
    {
        byte[] pdf;
        using (var doc = Unencrypted())
        {
            doc.Attachments[0].FileSpec.GetDictionary(PdfName.Get("EF"))!.GetStream(PdfName.F)!.Remove(PdfName.Type);
            var stream = doc.AddObject(new PdfStream(Second));
            var annotation = new PdfDictionary
            {
                [PdfName.Type] = PdfName.Annot,
                [PdfName.Subtype] = PdfName.Get("FileAttachment"),
                [PdfName.Get("Rect")] = new PdfArray(new PdfNumber(10), new PdfNumber(10), new PdfNumber(30), new PdfNumber(30)),
                [PdfName.Get("FS")] = new PdfDictionary
                {
                    [PdfName.Type] = PdfName.Get("Filespec"),
                    [PdfName.F] = new PdfString("second.txt"),
                    [PdfName.Get("EF")] = new PdfDictionary { [PdfName.F] = stream },
                },
            };
            doc.GetPage(1).Dictionary[PdfName.Annots] = new PdfArray(doc.AddObject(annotation));
            doc.Encrypt(EmbeddedFilesOnly(PdfEncryptionAlgorithm.Aes256));
            pdf = Save(doc);
        }
        Assert.False(Contains(pdf, FlateFilter.Encode(Secret)));
        Assert.False(Contains(pdf, FlateFilter.Encode(Second)));

        static PdfStream SecondFile(PdfDocument doc) =>
            doc.GetPage(1).Dictionary.GetArray(PdfName.Annots)!.GetDictionary(0)!.GetDictionary(PdfName.Get("FS"))!
                .GetDictionary(PdfName.Get("EF"))!.GetStream(PdfName.F)!;

        using (var doc = PdfDocument.Open(pdf))
        {
            Assert.Throws<PdfPasswordException>(() => doc.Attachments[0].GetData());
            Assert.Throws<PdfPasswordException>(() => SecondFile(doc).GetBytes());
            Assert.Equal("EmbeddedFile", SecondFile(doc).GetName(PdfName.Type)?.Value);
        }
        using (var doc = PdfDocument.Open(pdf, "user"))
        {
            Assert.Equal(Secret, doc.Attachments[0].GetData());
            Assert.Equal(Second, SecondFile(doc).GetBytes());
        }
    }

    /// <summary>
    /// A stream with a /Crypt filter is encrypted with the crypt filter of /CF it names, here one with RC4 in a document
    /// encrypted with AES-128 (RC4 keeps the length of the data, AES adds an IV and padding); /Identity and a crypt
    /// filter with /CFM /None leave it as it is; a name that is not in /CF stands for the crypt filter of the streams.
    /// </summary>
    [Theory]
    [InlineData("RC4F", 5)]
    [InlineData("StdCF", 32)]
    [InlineData("Unknown", 32)]
    [InlineData("Identity", 5)]
    [InlineData("NoneF", 5)]
    public void StreamsWithACryptFilterOfTheirOwn(string filter, int length)
    {
        var corpus = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Corpus", "encryption", "aes-128.pdf"));
        var (encrypt, trailer) = BrokenEncryptionTests.ReadEncryption(corpus, new PdfOpenOptions { Password = "user" });
        encrypt.GetDictionary(PdfName.CF)![PdfName.Get("RC4F")] = new PdfDictionary
        {
            [PdfName.CFM] = PdfName.Get("V2"),
            [PdfName.Length] = new PdfNumber(16),
        };
        encrypt.GetDictionary(PdfName.CF)![PdfName.Get("NoneF")] = new PdfDictionary { [PdfName.CFM] = PdfName.Get("None") };
        var pdf = BrokenEncryptionTests.WithEncryption(corpus, trailer, encrypt);

        byte[] updated;
        int number;
        using (var doc = PdfDocument.Open(pdf, "user"))
        {
            var stream = new PdfStream(Encoding.ASCII.GetBytes("12345"), compress: false);
            stream[PdfName.Filter] = new PdfArray(PdfName.Crypt);
            stream[PdfName.DecodeParms] = new PdfArray(new PdfDictionary { [PdfName.Name] = PdfName.Get(filter) });
            var reference = doc.AddObject(stream);
            number = reference.ObjectNumber;
            doc.Catalog[PdfName.Get("Data")] = reference;
            updated = Save(doc, new PdfSaveOptions { Incremental = true });
        }
        var written = Regex.Match(Encoding.Latin1.GetString(updated), $@"(?s)\n{number} 0 obj\n<<.*?/Length (\d+)");
        Assert.Equal(length, int.Parse(written.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(filter is "Identity" or "NoneF", Contains(updated, Encoding.ASCII.GetBytes("stream\n12345")));
        using var again = PdfDocument.Open(updated, "user");
        Assert.Equal("12345", Encoding.ASCII.GetString(((PdfStream)again.GetObject(number)!).GetBytes()));
    }

    /// <summary>The ciphers of embedded files count for the quantum safety of the encryption too.</summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "AES-128")]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, "RC4")]
    public void TheCipherOfEmbeddedFilesCountsForQuantumSafety(PdfEncryptionAlgorithm algorithm, string finding)
    {
        using var doc = PdfDocument.Open(Encrypted(algorithm));
        Assert.Contains(doc.CheckQuantumSafety(), f => f.Contains(finding, StringComparison.Ordinal));
    }
}
