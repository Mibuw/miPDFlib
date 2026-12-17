using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// The managed PKCS#12 reader (Pkcs12Reader), with which CertificateSigner.FromPfx reads files on Mono: files of
/// OpenSSL in the formats in use (PBES2 with AES or 3DES, the PBE of PKCS#12 with 3DES or RC2, without encryption or
/// MAC), compared with the loader of .NET; the key derivations compared with OpenSSL and .NET; the limits of .NET.
/// </summary>
public class Pkcs12ReaderTests
{
    private const string Password = "pässwörd ü";
    private static readonly Asn1Tag Explicit0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

    private static readonly Dictionary<string, (string Password, byte[] Pfx)> Fixtures =
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Resources", "pkcs12-fixtures.txt"), Encoding.UTF8)
            .Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)).Select(l => l.Split('\t'))
            .ToDictionary(p => p[0], p => (p[1], Convert.FromBase64String(p[2])));

    // RC2 of .NET on Linux is that of OpenSSL, which has RC2 only in its legacy provider
    private static bool HasRc2 => TestPlatform.IsMono || RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public static TheoryData<string> Readable =>
        [.. Fixtures.Keys.Where(n => n != "many-iterations" && (n != "legacy-rc2" || HasRc2))];

    [Fact]
    public void TheFirstFixtureHasAPasswordBeyondAscii() => Assert.Equal(Password, Fixtures["openssl3"].Password);

    [Theory]
    [MemberData(nameof(Readable))]
    public void FilesOfOpenSslAreRead(string name)
    {
        var (password, pfx) = Fixtures[name];
        var contents = Pkcs12Reader.Read(pfx, password);
        string leaf = name == "ec" ? "CN=PKCS12 ec signer" : "CN=PKCS12 rsa signer";
        Assert.Equal(new[] { "CN=PKCS12 Test CA", leaf }, contents.Certificates.Select(c => X509CertificateLoader.LoadCertificate(c.Value).Subject).OrderBy(s => s, StringComparer.Ordinal));
        var key = Assert.Single(contents.Keys).Value;
        if (name == "ec")
        {
            Assert.Equal(PublicKeys.OidEc, Pkcs12Reader.KeyAlgorithm(key));
            Assert.Null(Pkcs12Reader.RsaPrivateKey(key));
            if (TestPlatform.IsMono) Assert.Throws<PlatformNotSupportedException>(() => CertificateSigner.FromPkcs12Contents(contents));
            return;
        }
        var signer = CertificateSigner.FromPkcs12Contents(contents);
        Assert.Equal(leaf, signer.Certificate.Subject);
        Assert.Equal("CN=PKCS12 Test CA", Assert.Single(signer.CertificateChain).Subject);
        var hash = CmsBuilder.Hash(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(name));
        var signature = signer.SignHash(hash, HashAlgorithmName.SHA256);
        Assert.True(PublicKeys.VerifyRsa(signer.Certificate, hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    /// <summary>
    /// Certificates from documents and services: on Mono the constructor of X509Certificate2 reads them, which would
    /// also read a PKCS#12 file, so only the shape of a certificate passes there.
    /// </summary>
    [Fact]
    public void CertificatesAreLoadedButNoPkcs12Files()
    {
        var (password, pfx) = Fixtures["openssl3"];
        var certificate = Pkcs12Reader.Read(pfx, password).Certificates.Select(c => c.Value).Single(c => CmsBuilder.LoadCertificate(c).Subject == "CN=PKCS12 rsa signer");
        Assert.True(CmsBuilder.HasTheShapeOfACertificate(certificate));
        Assert.False(CmsBuilder.HasTheShapeOfACertificate(pfx));
        Assert.False(CmsBuilder.HasTheShapeOfACertificate([.. certificate, 0]));
        Assert.False(CmsBuilder.HasTheShapeOfACertificate(certificate.AsSpan(0, certificate.Length - 1).ToArray()));
        Assert.False(CmsBuilder.HasTheShapeOfACertificate([0x30, 0x00]));
        Assert.ThrowsAny<CryptographicException>(() => CmsBuilder.LoadCertificate(pfx));
    }

    [NotOnMonoTheory("X509CertificateLoader loads no PKCS#12 file on Mono")]
    [MemberData(nameof(Readable))]
    public void FilesAreReadAsDotNetReadsThem(string name)
    {
        var (password, pfx) = Fixtures[name];
        var contents = Pkcs12Reader.Read(pfx, password);
        var collection = X509CertificateLoader.LoadPkcs12Collection(pfx, password, X509KeyStorageFlags.EphemeralKeySet);
        Assert.Equal(collection.Cast<X509Certificate2>().Select(c => Convert.ToBase64String(c.RawData)).OrderBy(c => c, StringComparer.Ordinal),
            contents.Certificates.Select(c => Convert.ToBase64String(c.Value)).OrderBy(c => c, StringComparer.Ordinal));
        var withKey = Assert.Single(collection.Cast<X509Certificate2>(), c => c.HasPrivateKey);
        var key = Assert.Single(contents.Keys).Value;
        if (name == "ec")
        {
#if !NETFRAMEWORK
            using var ours = ECDsa.Create();
            ours.ImportPkcs8PrivateKey(key, out _);
            using var dotNet = withKey.GetECDsaPrivateKey()!;
            Assert.Equal(dotNet.ExportParameters(false).Q.X, ours.ExportParameters(false).Q.X);
#endif
            return;
        }
        // the same key: the same PKCS#1 v1.5 signature
        using var dotNetKey = withKey.GetRSAPrivateKey()!;
        using var ourKey = RSA.Create();
        ourKey.ImportParameters(Pkcs12Reader.RsaPrivateKey(key)!.Value);
        var hash = CmsBuilder.Hash(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(name));
        Assert.Equal(dotNetKey.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            ourKey.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Theory]
    [InlineData("openssl3")]
    [InlineData("pbe-3des-sha1")]
    [InlineData("ec")]
    public void FromPfxSignsWithTheKeyOfTheFile(string name)
    {
        var (password, pfx) = Fixtures[name];
        string path = Path.Combine(Path.GetTempPath(), $"mipdf-{Guid.NewGuid():N}.p12");
        File.WriteAllBytes(path, pfx);
        try
        {
            if (name == "ec" && TestPlatform.IsMono)
            {
                Assert.Throws<PlatformNotSupportedException>(() => CertificateSigner.FromPfx(path, password));
                return;
            }
            var signer = CertificateSigner.FromPfx(path, password);
            Assert.Equal("CN=PKCS12 Test CA", Assert.Single(signer.CertificateChain).Subject);
            var hash = CmsBuilder.Hash(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(name));
            var signature = signer.SignHash(hash, HashAlgorithmName.SHA256);
            bool? valid = name == "ec"
                ? PublicKeys.VerifyEcdsa(signer.Certificate, hash, EcdsaDer(signature))
                : PublicKeys.VerifyRsa(signer.Certificate, hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            Assert.True(valid);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("openssl3", "pässwörd")]
    [InlineData("pbes2-3des", "Secret")]
    [InlineData("pbe-3des-sha1", "")]
    [InlineData("empty-password", "x")]
    public void WrongPasswordsFail(string name, string password)
    {
        var pfx = Fixtures[name].Pfx;
        Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(pfx, password));
        if (!TestPlatform.IsMono) Assert.ThrowsAny<CryptographicException>(() => X509CertificateLoader.LoadPkcs12Collection(pfx, password));
    }

    [Fact]
    public void AnEmptyPasswordIsAlsoNone()
    {
        var pfx = Fixtures["empty-password"].Pfx;
        Assert.Single(Pkcs12Reader.Read(pfx, "").Keys);
        Assert.Single(Pkcs12Reader.Read(pfx, null).Keys);
        Assert.Single(Pkcs12Reader.Read(Fixtures["no-mac"].Pfx, null).Keys);
    }

    [Fact]
    public void TooManyIterationsAreRefusedAsByDotNet()
    {
        var (password, pfx) = Fixtures["many-iterations"];
        Assert.Contains("iterations", Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(pfx, password)).Message);
        if (!TestPlatform.IsMono) Assert.ThrowsAny<CryptographicException>(() => X509CertificateLoader.LoadPkcs12Collection(pfx, password));
    }

    [Fact]
    public void TheLimitsOfDotNetApply()
    {
        var certificate = Bag("1.2.840.113549.1.12.10.1.3", CertBag([0x30, 0x00]));
        var key = Bag("1.2.840.113549.1.12.10.1.1", PrivateKeyInfo());
        Assert.Equal(200, Pkcs12Reader.Read(Pfx(SafeContents(Enumerable.Repeat(certificate, 200))), null).Certificates.Count);
        Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(Pfx(SafeContents(Enumerable.Repeat(certificate, 201))), null));
        Assert.Equal(200, Pkcs12Reader.Read(Pfx(SafeContents(Enumerable.Repeat(key, 200))), null).Keys.Count);
        Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(Pfx(SafeContents(Enumerable.Repeat(key, 201))), null));
        // bags in bags: eight levels, not nine
        byte[] Nested(int depth)
        {
            var contents = SafeContents([certificate]);
            for (int i = 0; i < depth; i++) contents = SafeContents([Bag("1.2.840.113549.1.12.10.1.6", contents)]);
            return Pfx(contents);
        }
        Assert.Single(Pkcs12Reader.Read(Nested(8), null).Certificates);
        Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(Nested(9), null));
        // damaged files
        Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read([0x30, 0x03, 0x02, 0x01, 0x03], null));
        Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(Fixtures["openssl3"].Pfx.AsSpan(0, 100).ToArray(), Password));
    }

    /// <summary>
    /// A shrouded key whose encrypted data is no whole number of blocks, or is empty, fails with CryptographicException
    /// on every target framework (.NET 8 throws IndexOutOfRangeException for the padding of no data).
    /// </summary>
    [Theory]
    [InlineData("1.2.840.113549.1.12.1.3", 0)]
    [InlineData("1.2.840.113549.1.12.1.3", 7)]
    [InlineData("1.2.840.113549.1.12.1.3", 9)]
    [InlineData("2.16.840.1.101.3.4.1.2", 0)]
    [InlineData("2.16.840.1.101.3.4.1.2", 15)]
    [InlineData("2.16.840.1.101.3.4.1.2", 17)]
    public void EncryptedDataOfNoWholeBlockFails(string cipher, int length)
    {
        var algorithm = new AsnWriter(AsnEncodingRules.DER);
        using (algorithm.PushSequence())
        {
            if (cipher.StartsWith("1.2.840.113549.1.12.1.", StringComparison.Ordinal))
            {
                algorithm.WriteObjectIdentifier(cipher);
                using (algorithm.PushSequence())
                {
                    algorithm.WriteOctetString(new byte[8]);
                    algorithm.WriteInteger(1);
                }
            }
            else
            {
                algorithm.WriteObjectIdentifier("1.2.840.113549.1.5.13"); // PBES2
                using (algorithm.PushSequence())
                {
                    using (algorithm.PushSequence())
                    {
                        algorithm.WriteObjectIdentifier("1.2.840.113549.1.5.12"); // PBKDF2
                        using (algorithm.PushSequence())
                        {
                            algorithm.WriteOctetString(new byte[8]);
                            algorithm.WriteInteger(1);
                        }
                    }
                    using (algorithm.PushSequence())
                    {
                        algorithm.WriteObjectIdentifier(cipher);
                        algorithm.WriteOctetString(new byte[16]);
                    }
                }
            }
        }
        var shrouded = new AsnWriter(AsnEncodingRules.DER);
        using (shrouded.PushSequence())
        {
            shrouded.WriteEncodedValue(algorithm.Encode());
            shrouded.WriteOctetString(new byte[length]);
        }
        var pfx = Pfx(SafeContents([Bag("1.2.840.113549.1.12.10.1.2", shrouded.Encode())]));
        var failure = Assert.ThrowsAny<CryptographicException>(() => Pkcs12Reader.Read(pfx, "x"));
        Assert.Equal("The password of the PKCS#12 file is wrong, or the file is damaged.", failure.Message); // decrypted
        Assert.IsAssignableFrom<CryptographicException>(failure.InnerException);
    }

    [Theory]
    [InlineData("SHA1", 1, "smeg", "0A58CF64530D823F", 1, "8AAAE6297B6CB04642AB5B077851284EB7128F1A2A7FBCA3")]
    [InlineData("SHA1", 2, "smeg", "0A58CF64530D823F", 1, "79993DFE048D3B76")]
    [InlineData("SHA1", 3, "queeg", "1682C0FC5B3F7EC5", 1000, "022DB40D747DA404972B3144296BA4B80A96B1F3")]
    [InlineData("SHA256", 1, Password, "00112233445566778899AABBCCDDEEFF", 2048, "DFFCB0B62AC1DC59734EC6F802D716EBA1F23F6B6D3F580A542B0AE78EC40EC0")]
    [InlineData("SHA384", 1, "secret", "0102030405060708", 3, "6ABC98A235D7F9755421D04AA9E1C0552E4545B554363A2976394CAAB6AC26A2427D5EACAA43B2A908761A3C158C201DAFFC5A467ED2A9E9C5E62FF2724CB09E59CA2F5679AED138347781E27A859C9351AAF14C93BA3BA756CE860C26A22FD6AFA22435")]
    [InlineData("SHA512", 3, "secret", "A1A2A3A4A5A6A7A8A9AAABACADAEAFB0B1", 100, "14771F1E321B20F70000E74892B6CA61CF63DB96AE428956D3A601B6E04547BC511C95A1FC3FE8B6450650104046D7D710FAA64870BBA53F59954381744D02D6")]
    [InlineData("SHA256", 2, "", "0102030405060708", 5, "A5B670F7EF4AE0E0E37499C353BD138A")]
    [InlineData("SHA256", 2, null, "0102030405060708", 5, "DB0765414F66B6566C66FF0341FBC9FC")]
    public void KeysAreDerivedAsOpenSslDerivesThem(string hash, int id, string? password, string salt, int iterations, string expected)
    {
        // the vectors: openssl kdf ... PKCS12KDF (OpenSSL 3.5) with the password as a BMPString
        byte[] bmp = password == null ? [] : [.. Encoding.BigEndianUnicode.GetBytes(password), 0, 0];
        var key = Pkcs12Reader.Pkcs12Kdf(new HashAlgorithmName(hash), (byte)id, bmp, Hex(salt), iterations, expected.Length / 2);
        Assert.Equal(expected, BitConverter.ToString(key).Replace("-", ""));
    }

    [Theory]
    [InlineData("SHA1")]
    [InlineData("SHA256")]
    [InlineData("SHA384")]
    [InlineData("SHA512")]
    public void Pbkdf2AgreesWithDotNet(string hash)
    {
        var name = new HashAlgorithmName(hash);
        byte[] password = Encoding.UTF8.GetBytes(Password), salt = [1, 2, 3, 4, 5, 6, 7, 8];
        foreach (var (iterations, length) in new[] { (1, 20), (2, 32), (1000, 64), (2048, 100) })
        {
#if NETFRAMEWORK
            using var derive = new Rfc2898DeriveBytes(password, salt, iterations, name);
            byte[] expected = derive.GetBytes(length);
#else
            byte[] expected = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, name, length);
#endif
            Assert.Equal(expected, Pkcs12Reader.Pbkdf2(name, password, salt, iterations, length));
        }
    }

    private static byte[] EcdsaDer(byte[] p1363)
    {
        int half = p1363.Length / 2;
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteIntegerUnsigned(Minimal(p1363.AsSpan(0, half)));
            writer.WriteIntegerUnsigned(Minimal(p1363.AsSpan(half)));
        }
        return writer.Encode();

        static ReadOnlySpan<byte> Minimal(ReadOnlySpan<byte> value)
        {
            while (value.Length > 1 && value[0] == 0) value = value.Slice(1);
            return value;
        }
    }

    private static byte[] Pfx(byte[] safeContents)
    {
        var safes = new AsnWriter(AsnEncodingRules.DER);
        using (safes.PushSequence())
        using (safes.PushSequence())
        {
            safes.WriteObjectIdentifier("1.2.840.113549.1.7.1");
            using (safes.PushSequence(Explicit0)) safes.WriteOctetString(safeContents);
        }
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(3);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                using (writer.PushSequence(Explicit0)) writer.WriteOctetString(safes.Encode());
            }
        }
        return writer.Encode();
    }

    private static byte[] SafeContents(IEnumerable<byte[]> bags)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
            foreach (var bag in bags) writer.WriteEncodedValue(bag);
        return writer.Encode();
    }

    private static byte[] Bag(string type, byte[] value)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(type);
            using (writer.PushSequence(Explicit0)) writer.WriteEncodedValue(value);
        }
        return writer.Encode();
    }

    private static byte[] CertBag(byte[] certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.9.22.1");
            using (writer.PushSequence(Explicit0)) writer.WriteOctetString(certificate);
        }
        return writer.Encode();
    }

    private static byte[] PrivateKeyInfo()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(0);
            using (writer.PushSequence()) writer.WriteObjectIdentifier("1.2.840.113549.1.1.1");
            writer.WriteOctetString([0x30, 0x00]);
        }
        return writer.Encode();
    }

    private static byte[] Hex(string hex) => Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(2 * i, 2), 16)).ToArray();
}
