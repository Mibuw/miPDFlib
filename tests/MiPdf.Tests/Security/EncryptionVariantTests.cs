using System.Text;
using MiPdf.Objects;
using MiPdf.Security;

namespace MiPdf.Tests.Security;

/// <summary>
/// Encryption dictionaries as other writers make them: the encrypted files of the regression corpus, written without
/// miPDFlib, with entries of their encryption dictionary changed in an incremental update; and test vectors of the
/// password hash of revision 6.
/// </summary>
public class EncryptionVariantTests
{
    private static byte[] Corpus(string file) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Corpus", "encryption", file + ".pdf"));

    /// <summary>The file with its encryption dictionary changed by <paramref name="change"/>.</summary>
    private static byte[] Changed(byte[] pdf, string password, Action<PdfDictionary> change)
    {
        var (encrypt, trailer) = BrokenEncryptionTests.ReadEncryption(pdf, new PdfOpenOptions { Password = password });
        change(encrypt);
        return BrokenEncryptionTests.WithEncryption(pdf, trailer, encrypt);
    }

    /// <summary>
    /// The key length of an RC4 crypt filter of revision 4 is the /Length of the crypt filter. The standard security
    /// handler gives it in bytes (5 for 40 bits, 16 for 128 bits), but the standard gives 128 and 256 for AES, so values
    /// from 40 on are bits. Without it, /Length of the encryption dictionary counts, else 128 bits. Streams take the key
    /// length of /StmF, and if they are not encrypted, strings that of /StrF.
    /// </summary>
    [Theory]
    [InlineData("rc4-40-crypt-filter", "RC4 40 crypt filter", "length in bits", true, true)]
    [InlineData("rc4-40-crypt-filter", "RC4 40 crypt filter", "length in the encryption dictionary", true, true)]
    [InlineData("rc4-40-crypt-filter", "RC4 40 crypt filter", "strings not encrypted", false, true)]
    [InlineData("rc4-40-crypt-filter", "RC4 40 crypt filter", "streams not encrypted", true, false)]
    [InlineData("rc4-crypt-filter", "RC4 crypt filter", "length in bits", true, true)]
    [InlineData("rc4-crypt-filter", "RC4 crypt filter", "no length", true, true)]
    public void Rc4CryptFiltersGiveTheKeyLength(string file, string text, string change, bool readsStrings, bool readsStreams)
    {
        var pdf = Changed(Corpus(file), "owner", encrypt =>
        {
            var filter = encrypt.GetDictionary(PdfName.CF)!.GetDictionary(PdfName.Get("StdCF"))!;
            int bytes = filter.GetInt(PdfName.Length);
            switch (change)
            {
                case "length in bits":
                    filter.Set(PdfName.Length, 8 * bytes);
                    break;
                case "length in the encryption dictionary":
                    filter.Remove(PdfName.Length);
                    encrypt.Set(PdfName.Length, 8 * bytes);
                    break;
                case "no length":
                    filter.Remove(PdfName.Length);
                    break;
                case "strings not encrypted":
                    encrypt[PdfName.StrF] = PdfName.Get("Identity");
                    break;
                case "streams not encrypted":
                    encrypt[PdfName.StmF] = PdfName.Get("Identity");
                    break;
            }
        });
        foreach (var password in new[] { "user", "owner" })
        {
            using var doc = PdfDocument.Open(pdf, password);
            Assert.Equal(password == "owner", doc.IsOwnerAccess);
            // the strings or streams that are encrypted although the dictionary says they are not are not read
            if (readsStrings) Assert.Equal("Encrypted title", doc.Info.Title);
            if (readsStreams) Assert.Equal(text, doc.GetPage(1).ExtractText());
        }
    }

    /// <summary>/O and /U longer than the standard says (32 bytes, 48 for AES-256): the bytes after these are ignored.</summary>
    [Theory]
    [InlineData("rc4-40", "", "owner", "RC4 40 bits")]
    [InlineData("rc4-128", "user", "owner", "RC4 128 bits")]
    [InlineData("aes-128", "user", "owner", "AES 128 bits")]
    [InlineData("aes-256-r5", "user", "owner", "AES 256 bits R5")]
    [InlineData("aes-256", "Grüße€", "Owner-ß", "AES 256 bits")]
    public void LongerPasswordEntriesAreCut(string file, string user, string owner, string text)
    {
        var pdf = Changed(Corpus(file), owner, encrypt =>
        {
            foreach (var key in new[] { "O", "U" })
                encrypt[PdfName.Get(key)] = new PdfString([.. encrypt.GetString(PdfName.Get(key))!.Bytes, .. new byte[16]], true);
        });
        foreach (var password in new[] { user, owner })
        {
            using var doc = PdfDocument.Open(pdf, password);
            Assert.Equal(password == owner, doc.IsOwnerAccess);
            Assert.Equal("Encrypted title", doc.Info.Title);
            Assert.Equal(text, doc.GetPage(1).ExtractText());
        }
    }

    /// <summary>Revision 2 has keys of 40 bits (ISO 32000-2, 7.6.4.3.2), whatever /Length says.</summary>
    [Fact]
    public void Revision2HasKeysOf40Bits()
    {
        var pdf = Changed(Corpus("rc4-40"), "owner", encrypt => encrypt.Set(PdfName.Length, 128));
        foreach (var password in new[] { "", "owner" })
        {
            using var doc = PdfDocument.Open(pdf, password);
            Assert.Equal(password == "owner", doc.IsOwnerAccess);
            Assert.Equal("RC4 40 bits", doc.GetPage(1).ExtractText());
        }
    }

    /// <summary>/OE and /UE of AES-256 shorter than 32 bytes: the file key cannot be decrypted, and the message says why.</summary>
    [Theory]
    [InlineData("Owner-ß", "OE")]
    [InlineData("Grüße€", "UE")]
    public void ShortFileKeyEntriesAreReported(string password, string entry)
    {
        var pdf = Changed(Corpus("aes-256"), "Owner-ß", encrypt =>
            encrypt[PdfName.Get(entry)] = new PdfString(encrypt.GetString(PdfName.Get(entry))!.Bytes.AsSpan()[..16].ToArray(), true));
        var error = Assert.ThrowsAny<PdfException>(() => PdfDocument.Open(pdf, password));
        Assert.Contains($"/{entry} has 16 bytes instead of 32", error.Message);
    }

    /// <summary>Security handlers other than the standard one and that of certificates are not supported; the message names them.</summary>
    [Fact]
    public void OtherSecurityHandlersAreReported()
    {
        var pdf = Changed(Corpus("aes-128"), "owner", encrypt => encrypt[PdfName.Filter] = PdfName.Get("OtherSec"));
        Assert.Contains("Unsupported security handler 'OtherSec'", Assert.ThrowsAny<PdfException>(() => PdfDocument.Open(pdf, "user")).Message);
    }

    /// <summary>
    /// Algorithm 2.B (ISO 32000-2, 7.6.4.3.4) ends after round 64 as soon as the last byte of E is at most the round
    /// minus 32: vectors that end at round 64 exactly and at a last byte equal to the round minus 32 (35 in round 67),
    /// for the user password and for the owner password with the 48 bytes of /U; confirmed with pypdf 6.14.2.
    /// </summary>
    [Theory]
    [InlineData("user", "8D550F9237C8B46A", "", "5B604BCD721CEA9C262945C3803E4997F91BA8346617896E0EE192C37BE3D752")]
    [InlineData("user", "3D1EE01EB53A6620", "", "9D3613F582FACD2EF78D2B7B42261A732DD56C2E6BB143AB0089F71C93CDA779")]
    [InlineData("owner", "DAC6FB2140142230",
        "5614948E44AD9A8E10C8C91FA3841F396424F8DB984291F95B18B37FE18C47972BEDCD89ED545D28CD15BBBCD16B7297",
        "FE46320AC7C92B0B8545527D4ACAF43F63ACCF546470EF61066E35990BDEBB86")]
    public void PasswordHashOfRevision6(string password, string salt, string userKey, string expected) =>
        Assert.Equal(Convert.FromHexString(expected),
            StandardSecurityHandler.Hash(6, Encoding.UTF8.GetBytes(password), Convert.FromHexString(salt), Convert.FromHexString(userKey)));
}
