using System.Text;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;

namespace MiPdf.Tests.Security;

public class EncryptionTests
{
    private static byte[] CreateEncrypted(PdfEncryptionAlgorithm algorithm, string user = "user", string owner = "owner",
        PdfPermissions permissions = PdfPermissions.Print, bool objectStreams = false)
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Secret title";
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Secret content", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = user, OwnerPassword = owner, Algorithm = algorithm, Permissions = permissions });
        return doc.ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams });
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes256, true)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, true)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, false)]
    public void RoundTripWithUserAndOwnerPassword(PdfEncryptionAlgorithm algorithm, bool objectStreams)
    {
        var bytes = CreateEncrypted(algorithm, objectStreams: objectStreams);
        Assert.DoesNotContain("Secret", Encoding.Latin1.GetString(bytes));

        var asUser = PdfDocument.Open(bytes, "user");
        Assert.True(asUser.IsEncrypted);
        Assert.False(asUser.IsOwnerAccess);
        Assert.Equal(PdfPermissions.Print, asUser.Permissions);
        Assert.Equal("Secret title", asUser.Info.Title);
        Assert.Equal("Secret content", asUser.GetPage(1).ExtractText());

        var asOwner = PdfDocument.Open(bytes, "owner");
        Assert.True(asOwner.IsOwnerAccess);
        Assert.Equal("Secret content", asOwner.GetPage(1).ExtractText());
    }

    /// <summary>The exception says whether the password is missing or wrong.</summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public void WrongOrMissingPasswordThrows(PdfEncryptionAlgorithm algorithm)
    {
        var bytes = CreateEncrypted(algorithm);
        Assert.Equal("The document is password protected.", Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes)).Message);
        Assert.Equal("Invalid password.", Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, "wrong")).Message);
    }

    /// <summary>Without an owner password the owner password is random: no password gives owner access.</summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public void WithoutAnOwnerPasswordNoPasswordGivesOwnerAccess(PdfEncryptionAlgorithm algorithm)
    {
        var withUserPassword = CreateEncrypted(algorithm, user: "user", owner: "");
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(withUserPassword, ""));
        using (var doc = PdfDocument.Open(withUserPassword, "user")) Assert.False(doc.IsOwnerAccess);

        using var withoutPasswords = PdfDocument.Open(CreateEncrypted(algorithm, user: "", owner: ""));
        Assert.False(withoutPasswords.IsOwnerAccess);
        Assert.Equal(PdfPermissions.Print, withoutPasswords.Permissions);
    }

    /// <summary>The document that encrypts has owner access: it can encrypt again with other passwords.</summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public void TheEncryptingDocumentHasOwnerAccess(PdfEncryptionAlgorithm algorithm)
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Secret content", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm, Permissions = PdfPermissions.None });
        Assert.True(doc.IsOwnerAccess);
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "second", OwnerPassword = "second owner", Algorithm = algorithm });
        var bytes = doc.ToArray();
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, "user"));
        using var reopened = PdfDocument.Open(bytes, "second");
        Assert.Equal("Secret content", reopened.GetPage(1).ExtractText());
    }

    /// <summary>Passwords of AES-256 are cut to 127 bytes of UTF-8 (ISO 32000-2, 7.6.4.3.3, Algorithm 2.A).</summary>
    [Fact]
    public void PasswordsOfAes256AreCutTo127Bytes()
    {
        string user = new('u', 130), owner = new('o', 140);
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes256, user, owner);
        using (var doc = PdfDocument.Open(bytes, user[..127])) Assert.Equal("Secret content", doc.GetPage(1).ExtractText());
        using (var doc = PdfDocument.Open(bytes, owner[..127] + "and more")) Assert.True(doc.IsOwnerAccess);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, user[..126]));
    }

    /// <summary>
    /// A stream whose first filter is /Crypt has the crypt filter its decode parameters name: /Identity, also by default,
    /// leaves it unencrypted, another name gives it the crypt filter of the document.
    /// </summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "Identity", false, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, null, false, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "StdCF", true, true)]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "Identity", true, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "StdCF", false, true)]
    public void StreamsWithACryptFilterAreEncryptedAsItSays(PdfEncryptionAlgorithm algorithm, string? name, bool inArray, bool encrypted)
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        var stream = new PdfStream(Encoding.ASCII.GetBytes("Secret stream data"), compress: false);
        stream[PdfName.Filter] = inArray ? new PdfArray(PdfName.Crypt) : PdfName.Crypt;
        if (name != null)
        {
            var parms = new PdfDictionary { [PdfName.Type] = PdfName.Get("CryptFilterDecodeParms"), [PdfName.Name] = PdfName.Get(name) };
            stream[PdfName.DecodeParms] = inArray ? new PdfArray(parms) : parms;
        }
        doc.Catalog[PdfName.Get("Test")] = doc.AddObject(stream);
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm });
        var bytes = doc.ToArray();
        Assert.Equal(!encrypted, Encoding.Latin1.GetString(bytes).Contains("Secret stream data"));

        using var reopened = PdfDocument.Open(bytes, "user");
        var read = Assert.IsType<PdfStream>(reopened.Catalog.Get(PdfName.Get("Test")));
        Assert.Equal("Secret stream data", Encoding.ASCII.GetString(read.GetBytes()));
    }

    [Fact]
    public void EmptyUserPasswordOpensWithoutPassword()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes128, user: "", permissions: PdfPermissions.Print | PdfPermissions.CopyContents);
        var doc = PdfDocument.Open(bytes);
        Assert.False(doc.IsOwnerAccess);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.CopyContents, doc.Permissions);
        Assert.Contains("requires the owner password", Assert.Throws<PdfException>(() => doc.RemoveEncryption()).Message);
        Assert.Contains("requires the owner password",
            Assert.Throws<PdfException>(() => doc.Encrypt(new PdfEncryptionOptions { UserPassword = "new" })).Message);
    }

    [Fact]
    public void RemoveEncryptionWithOwnerPassword()
    {
        var doc = PdfDocument.Open(CreateEncrypted(PdfEncryptionAlgorithm.Aes256), "owner");
        doc.RemoveEncryption();
        // an incremental update cannot remove the encryption of the objects before it
        Assert.Throws<PdfException>(() => doc.ToArray(new PdfSaveOptions { Incremental = true }));
        var bytes = doc.ToArray();
        Assert.Contains("Secret content", PdfDocument.Open(bytes).GetPage(1).ExtractText());
        Assert.False(PdfDocument.Open(bytes).IsEncrypted);
    }

    /// <summary>
    /// AES data whose padding is not valid, here with its last block (all padding) cut off, is kept as it is
    /// decrypted.
    /// </summary>
    [Fact]
    public void AesDataWithoutValidPaddingIsKept()
    {
        using var doc = PdfDocument.Open(CreateEncrypted(PdfEncryptionAlgorithm.Aes128), "user");
        var handler = StandardSecurityHandler.Open(doc.Trailer.GetDictionary(PdfName.Encrypt)!, doc.Trailer.GetArray(PdfName.ID), "user");
        var plain = Encoding.ASCII.GetBytes("Exactly thirty-two bytes of text");
        var encrypted = handler.EncryptString(plain, 9, 0);
        Assert.Equal(16 + 48, encrypted.Length);
        Assert.Equal(plain, handler.DecryptString(encrypted.AsSpan()[..^16].ToArray(), 9, 0));
    }

    /// <summary>
    /// AES data of an initialization vector and less than one block: nothing (.NET 8 throws IndexOutOfRangeException,
    /// not CryptographicException, when it is asked to remove the padding of no data).
    /// </summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    public void AesDataOfLessThanOneBlockIsEmpty(PdfEncryptionAlgorithm algorithm)
    {
        using var doc = PdfDocument.Open(CreateEncrypted(algorithm), "user");
        var handler = StandardSecurityHandler.Open(doc.Trailer.GetDictionary(PdfName.Encrypt)!, doc.Trailer.GetArray(PdfName.ID), "user");
        foreach (int length in new[] { 1, 15, 16, 17, 31 })
            Assert.Empty(handler.DecryptString(new byte[length], 9, 0));
        // a block without valid padding is kept: the initialization vector and the first block of an encrypted block of
        // zeros, whose last byte 0 is no padding (a block of random bytes ends with valid padding in 1 of 256 cases)
        byte[] zeros = new byte[16];
        Assert.Equal(zeros, handler.DecryptString(handler.EncryptString(zeros, 9, 0).AsSpan(0, 32).ToArray(), 9, 0));
        Assert.Empty(handler.DecryptString(handler.EncryptString([], 9, 0), 9, 0));
    }

    /// <summary>Removing the encryption of a document without one changes nothing: it is still saved incrementally.</summary>
    [Fact]
    public void RemovingNoEncryptionChangesNothing()
    {
        var created = PdfDocument.Create();
        created.AddPage();
        using var doc = PdfDocument.Open(created.ToArray());
        Assert.Equal(PdfPermissions.All, doc.Permissions);
        doc.RemoveEncryption();
        doc.Info.Title = "Changed title";
        Assert.Equal("Changed title", PdfDocument.Open(doc.ToArray(new PdfSaveOptions { Incremental = true })).Info.Title);
        Assert.Throws<ArgumentNullException>(() => doc.Encrypt(null!));
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public void IncrementalUpdateKeepsEncryption(PdfEncryptionAlgorithm algorithm)
    {
        var original = CreateEncrypted(algorithm);
        var doc = PdfDocument.Open(original, "owner");
        doc.Info.Title = "Changed title";
        var updated = doc.ToArray(new PdfSaveOptions { Incremental = true });
        Assert.True(updated.AsSpan(0, original.Length).SequenceEqual(original));
        Assert.DoesNotContain("Changed title", Encoding.Latin1.GetString(updated));
        var reopened = PdfDocument.Open(updated, "user");
        Assert.Equal("Changed title", reopened.Info.Title);
    }

    [Fact]
    public void ChangingEncryptionRequiresFullSave()
    {
        var doc = PdfDocument.Open(CreateEncrypted(PdfEncryptionAlgorithm.Aes128), "owner");
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "new", Algorithm = PdfEncryptionAlgorithm.Aes256 });
        Assert.Contains("saved completely", Assert.Throws<PdfException>(() => doc.ToArray(new PdfSaveOptions { Incremental = true })).Message);
        var bytes = doc.ToArray();
        Assert.Equal("Secret content", PdfDocument.Open(bytes, "new").GetPage(1).ExtractText());
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes, "user"));
    }

    [Fact]
    public void EncryptDictionaryIsNotEncrypted()
    {
        var doc = PdfDocument.Open(CreateEncrypted(PdfEncryptionAlgorithm.Aes256), "user");
        var encrypt = doc.Trailer.GetDictionary(PdfName.Encrypt)!;
        Assert.Equal(6, encrypt.GetInt("R"));
        Assert.Equal(48, encrypt.GetString("U")!.Bytes.Length);
        Assert.Equal(32, encrypt.GetString("UE")!.Bytes.Length);
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, true, 5, 6, 256, "AESV3", 32, "2.0")]
    [InlineData(PdfEncryptionAlgorithm.Aes256, false, 5, 6, 256, "AESV3", 32, "2.0")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, true, 4, 4, 128, "AESV2", 16, "1.6")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, false, 4, 4, 128, "AESV2", 16, "1.6")]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, true, 2, 3, 128, null, 0, "1.4")]
    // revision 3 cannot leave the metadata unencrypted: RC4 in a crypt filter
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, false, 4, 4, 128, "V2", 16, "1.5")]
    public void EncryptionDictionariesAreWrittenAsTheStandardRequires(PdfEncryptionAlgorithm algorithm, bool encryptMetadata,
        int v, int r, int length, string? cfm, int cfLength, string minimumVersion)
    {
        var source = PdfDocument.Create();
        source.Version = "1.3";
        source.AddPage();
        source.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm, EncryptMetadata = encryptMetadata, Permissions = PdfPermissions.Print });
        var bytes = source.ToArray();
        Assert.Equal($"%PDF-{minimumVersion}", Encoding.ASCII.GetString(bytes, 0, 8));

        var encrypt = PdfDocument.Open(bytes, "user").Trailer.GetDictionary(PdfName.Encrypt)!;
        Assert.Equal("Standard", encrypt.GetName(PdfName.Filter)!.Value);
        Assert.Equal(v, encrypt.GetInt(PdfName.V));
        Assert.Equal(r, encrypt.GetInt("R"));
        Assert.Equal(length, encrypt.GetInt(PdfName.Length));
        Assert.Equal(unchecked((int)0xFFFFF0C0) | (int)PdfPermissions.Print, encrypt.GetInt(PdfName.P));
        Assert.Equal(encryptMetadata, encrypt.GetBool(PdfName.EncryptMetadata, true));
        Assert.Equal(!encryptMetadata, encrypt.ContainsKey(PdfName.EncryptMetadata));
        int hashLength = r == 6 ? 48 : 32;
        Assert.Equal(hashLength, encrypt.GetString("O")!.Bytes.Length);
        Assert.Equal(hashLength, encrypt.GetString("U")!.Bytes.Length);
        if (cfm == null)
        {
            Assert.False(encrypt.ContainsKey(PdfName.CF));
            Assert.False(encrypt.ContainsKey(PdfName.StmF));
            return;
        }
        var stdCf = encrypt.GetDictionary(PdfName.CF)!.GetDictionary(PdfName.StdCF)!;
        Assert.Equal(cfm, stdCf.GetName(PdfName.CFM)!.Value);
        Assert.Equal("DocOpen", stdCf.GetName("AuthEvent")!.Value);
        Assert.Equal(cfLength, stdCf.GetInt(PdfName.Length));
        Assert.Equal(PdfName.StdCF, encrypt.GetName(PdfName.StmF));
        Assert.Equal(PdfName.StdCF, encrypt.GetName(PdfName.StrF));
        if (r != 6) return;

        // /Perms: the permissions, encrypted with the file key (ISO 32000-2, Algorithm 10)
        Assert.Equal(32, encrypt.GetString("OE")!.Bytes.Length);
        var u = encrypt.GetString("U")!.Bytes;
        var userKey = StandardSecurityHandler.Hash(6, "user"u8.ToArray(), u.AsSpan(40, 8), ReadOnlySpan<byte>.Empty);
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = userKey;
        aes.Key = aes.DecryptCbc(encrypt.GetString("UE")!.Bytes, new byte[16], System.Security.Cryptography.PaddingMode.None);
        var perms = aes.DecryptEcb(encrypt.GetString(PdfName.Perms)!.Bytes, System.Security.Cryptography.PaddingMode.None);
        Assert.Equal(encrypt.GetInt(PdfName.P), BitConverter.ToInt32(perms, 0));
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, perms.AsSpan()[4..8].ToArray());
        Assert.Equal(encryptMetadata ? (byte)'T' : (byte)'F', perms[8]);
        Assert.Equal("adb", Encoding.ASCII.GetString(perms, 9, 3));
    }

    /// <summary>The metadata is encrypted unless <see cref="PdfEncryptionOptions.EncryptMetadata"/> is false (null: not set).</summary>
    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, null)]
    [InlineData(PdfEncryptionAlgorithm.Aes256, true)]
    [InlineData(PdfEncryptionAlgorithm.Aes256, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, null)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, true)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, false)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, null)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, true)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, false)]
    public void MetadataIsLeftUnencryptedIfAsked(PdfEncryptionAlgorithm algorithm, bool? encryptMetadata)
    {
        var doc = PdfDocument.Create();
        using (var c = doc.AddPage().GetCanvas()) c.DrawText("Secret content", PdfStandardFont.Helvetica, 12, 72, 700);
        doc.Info.Title = "Public title";
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes("<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" +
            "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
            "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Public title</rdf:li></rdf:Alt></dc:title></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>"));
        var options = new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm };
        if (encryptMetadata != null) options.EncryptMetadata = encryptMetadata.Value;
        doc.Encrypt(options);
        var bytes = doc.ToArray();
        var text = Encoding.Latin1.GetString(bytes);
        Assert.Equal(encryptMetadata == false, text.Contains("Public title"));
        Assert.DoesNotContain("Secret", text);

        foreach (var password in new[] { "user", "owner" })
        {
            using var reopened = PdfDocument.Open(bytes, password);
            Assert.Contains("Public title", Encoding.UTF8.GetString(reopened.GetXmpMetadata()!));
            Assert.Equal("Public title", reopened.Info.Title);
            Assert.Equal("Secret content", reopened.GetPage(1).ExtractText());
        }
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256)]
    [InlineData(PdfEncryptionAlgorithm.Aes128)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128)]
    public void StringsInArraysAndDictionariesAreEncrypted(PdfEncryptionAlgorithm algorithm)
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.Catalog[PdfName.Get("Test")] = new PdfArray(new PdfString("Secret in an array"),
            new PdfArray(new PdfString("Secret in a nested array")),
            new PdfDictionary { [PdfName.Get("S")] = new PdfString("Secret in a dictionary in an array") });
        doc.Encrypt(new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm });
        var bytes = doc.ToArray();
        Assert.DoesNotContain("Secret", Encoding.Latin1.GetString(bytes));

        using var reopened = PdfDocument.Open(bytes, "user");
        var test = reopened.Catalog.GetArray(PdfName.Get("Test"))!;
        Assert.Equal("Secret in an array", Assert.IsType<PdfString>(test[0]).Text);
        Assert.Equal("Secret in a nested array", Assert.IsType<PdfString>(Assert.IsType<PdfArray>(test[1])[0]).Text);
        Assert.Equal("Secret in a dictionary in an array", Assert.IsType<PdfDictionary>(test[2]).GetText(PdfName.Get("S")));
    }

    [Fact]
    public void Rc4TestVector() =>
        Assert.Equal(Convert.FromHexString("BBF316E8D940AF0AD3"), Rc4.Apply(Encoding.ASCII.GetBytes("Key"), Encoding.ASCII.GetBytes("Plaintext")));

    [Fact]
    public void UnicodePasswordsWithAes256()
    {
        var bytes = CreateEncrypted(PdfEncryptionAlgorithm.Aes256, user: "Pässwört€", owner: "Владелец");
        Assert.Equal("Secret content", PdfDocument.Open(bytes, "Pässwört€").GetPage(1).ExtractText());
        Assert.True(PdfDocument.Open(bytes, "Владелец").IsOwnerAccess);
    }
}
