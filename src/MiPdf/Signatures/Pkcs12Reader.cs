using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;

namespace MiPdf.Signatures;

/// <summary>
/// Reads PKCS#12 files (RFC 7292) in managed code, for Mono: Mono cannot import the PBES2 files of OpenSSL 3 and of
/// current Windows, and X509CertificateLoader of Microsoft.Bcl.Cryptography loads no PKCS#12 file there. Reads password
/// integrity (an HMAC keyed with the key derivation of PKCS#12), plain and encrypted bags with PBES2 (PBKDF2 with
/// HMAC-SHA-1, -256, -384 or -512; AES-CBC or 3DES-CBC) or the password-based encryption of PKCS#12 (SHA-1 with 3DES or
/// RC2), within the limits of .NET (Pkcs12LoaderLimits.Defaults). Compiled for every target, so that the tests compare
/// it with the loader of .NET.
/// </summary>
internal static class Pkcs12Reader
{
    public const int MacIterationLimit = 300_000;
    public const int IndividualKdfIterationLimit = 300_000;
    public const int TotalKdfIterationLimit = 1_000_000;
    public const int MaxCertificates = 200;
    public const int MaxKeys = 200;

    private const string OidData = "1.2.840.113549.1.7.1";
    private const string OidEncryptedData = "1.2.840.113549.1.7.6";
    private const string OidKeyBag = "1.2.840.113549.1.12.10.1.1";
    private const string OidShroudedKeyBag = "1.2.840.113549.1.12.10.1.2";
    private const string OidCertBag = "1.2.840.113549.1.12.10.1.3";
    private const string OidSafeContentsBag = "1.2.840.113549.1.12.10.1.6";
    private const string OidX509Certificate = "1.2.840.113549.1.9.22.1";
    private const string OidLocalKeyId = "1.2.840.113549.1.9.21";
    private const string OidPbes2 = "1.2.840.113549.1.5.13";
    private const string OidPbkdf2 = "1.2.840.113549.1.5.12";
    private const int MaxNesting = 8;

    private static readonly Asn1Tag Explicit0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

    /// <summary>A certificate (DER) or a private key (PKCS#8 PrivateKeyInfo) with its localKeyId attribute.</summary>
    public readonly record struct Bag(byte[] Value, byte[]? LocalKeyId);

    /// <summary>The certificates and private keys of a PKCS#12 file, in the order of the file.</summary>
    public sealed class Contents
    {
        public List<Bag> Certificates { get; } = new();

        public List<Bag> Keys { get; } = new();
    }

    /// <summary>The password as the key derivation of PKCS#12 takes it (a BMPString) and as PBES2 takes it (UTF-8).</summary>
    private readonly record struct Password(byte[] Bmp, byte[] Utf8);

    /// <summary>Reads the certificates and private keys of a PKCS#12 file.</summary>
    /// <exception cref="CryptographicException">
    /// The file is damaged or uses what the reader does not read, the password is wrong, or a limit is exceeded.
    /// </exception>
    public static Contents Read(byte[] pfx, string? password)
    {
        try
        {
            return ReadCore(pfx, password);
        }
        catch (AsnContentException ex)
        {
            throw new CryptographicException("The PKCS#12 file is damaged: " + ex.Message, ex);
        }
    }

    private static Contents ReadCore(byte[] pfx, string? password)
    {
        var reader = new AsnReader(pfx, AsnEncodingRules.BER);
        var pfxSequence = reader.ReadSequence();
        if (!pfxSequence.TryReadInt32(out int version) || version != 3) throw new CryptographicException("Unsupported PKCS#12 version.");
        var authSafe = pfxSequence.ReadSequence();
        if (authSafe.ReadObjectIdentifier() != OidData)
            throw new CryptographicException("PKCS#12 files with public-key integrity are not supported.");
        byte[] authenticatedSafe = authSafe.ReadSequence(Explicit0).ReadOctetString();

        // an empty password and none differ for the key derivation of PKCS#12 (a BMPString of only its terminator, or no
        // bytes at all), and programs write either: both are tried, as .NET does
        var candidates = string.IsNullOrEmpty(password)
            ? new List<Password> { new([0, 0], []), new([], []) }
            : new List<Password> { new([.. Encoding.BigEndianUnicode.GetBytes(password), 0, 0], Encoding.UTF8.GetBytes(password)) };
        if (pfxSequence.HasData)
            candidates = [CheckMac(pfxSequence.ReadSequence(), authenticatedSafe, candidates)];

        var contents = new Contents();
        int kdfIterations = 0;
        var safes = new AsnReader(authenticatedSafe, AsnEncodingRules.BER).ReadSequence();
        while (safes.HasData)
        {
            var contentInfo = safes.ReadSequence();
            string type = contentInfo.ReadObjectIdentifier();
            var content = contentInfo.ReadSequence(Explicit0);
            byte[] safeContents;
            if (type == OidData)
            {
                safeContents = content.ReadOctetString();
            }
            else if (type == OidEncryptedData)
            {
                var encryptedData = content.ReadSequence();
                encryptedData.ReadInteger();
                var encryptedContentInfo = encryptedData.ReadSequence();
                encryptedContentInfo.ReadObjectIdentifier();
                var algorithm = encryptedContentInfo.ReadEncodedValue();
                byte[] encrypted = encryptedContentInfo.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
                safeContents = Decrypt(algorithm, encrypted, ref candidates, ref kdfIterations);
            }
            else
            {
                throw new CryptographicException("PKCS#12 files with contents encrypted for a certificate are not supported.");
            }
            ReadSafeContents(safeContents, contents, ref candidates, ref kdfIterations, 0);
        }
        return contents;
    }

    /// <summary>Checks the MAC (RFC 7292, 5) and returns the password that verifies it.</summary>
    private static Password CheckMac(AsnReader macData, byte[] authenticatedSafe, List<Password> candidates)
    {
        var digestInfo = macData.ReadSequence();
        string oid = digestInfo.ReadSequence().ReadObjectIdentifier();
        byte[] mac = digestInfo.ReadOctetString();
        byte[] salt = macData.ReadOctetString();
        int iterations = macData.HasData ? ReadCount(macData) : 1;
        if (iterations > MacIterationLimit)
            throw new CryptographicException($"The MAC of the PKCS#12 file takes {iterations} iterations, more than {MacIterationLimit}.");
        var hash = CmsVerifier.DigestName(oid) ?? throw new CryptographicException($"Unsupported MAC algorithm {oid} in the PKCS#12 file.");
        foreach (var password in candidates)
        {
            byte[] key = Pkcs12Kdf(hash, 3, password.Bmp, salt, iterations, HashLength(hash));
            using var hmac = Hmac(hash, key);
            if (CryptographicOperations.FixedTimeEquals(hmac.ComputeHash(authenticatedSafe), mac)) return password;
        }
        throw new CryptographicException("The password of the PKCS#12 file is wrong, or the file is damaged.");
    }

    private static void ReadSafeContents(byte[] safeContents, Contents contents, ref List<Password> candidates, ref int kdfIterations, int depth)
    {
        if (depth > MaxNesting) throw new CryptographicException("The bags of the PKCS#12 file are nested too deeply.");
        var bags = new AsnReader(safeContents, AsnEncodingRules.BER).ReadSequence();
        while (bags.HasData)
        {
            var bag = bags.ReadSequence();
            string type = bag.ReadObjectIdentifier();
            var value = bag.ReadSequence(Explicit0);
            byte[]? localKeyId = null;
            if (bag.HasData)
            {
                var attributes = bag.ReadSetOf(skipSortOrderValidation: true);
                while (attributes.HasData)
                {
                    var attribute = attributes.ReadSequence();
                    string oid = attribute.ReadObjectIdentifier();
                    var values = attribute.ReadSetOf(skipSortOrderValidation: true);
                    if (oid == OidLocalKeyId && values.HasData) localKeyId = values.ReadOctetString();
                }
            }
            switch (type)
            {
                case OidKeyBag:
                    AddKey(contents, value.ReadEncodedValue().ToArray(), localKeyId);
                    break;
                case OidShroudedKeyBag:
                    var encryptedKey = value.ReadSequence();
                    var algorithm = encryptedKey.ReadEncodedValue();
                    byte[] encrypted = encryptedKey.ReadOctetString();
                    AddKey(contents, Decrypt(algorithm, encrypted, ref candidates, ref kdfIterations), localKeyId);
                    break;
                case OidCertBag:
                    var certBag = value.ReadSequence();
                    if (certBag.ReadObjectIdentifier() != OidX509Certificate) break;
                    contents.Certificates.Add(new Bag(certBag.ReadSequence(Explicit0).ReadOctetString(), localKeyId));
                    if (contents.Certificates.Count > MaxCertificates)
                        throw new CryptographicException($"The PKCS#12 file has more than {MaxCertificates} certificates.");
                    break;
                case OidSafeContentsBag:
                    ReadSafeContents(value.ReadEncodedValue().ToArray(), contents, ref candidates, ref kdfIterations, depth + 1);
                    break;
                    // CRLs, secrets and bags of other kinds are of no use for signing
            }
        }
    }

    private static void AddKey(Contents contents, byte[] privateKeyInfo, byte[]? localKeyId)
    {
        // a PrivateKeyInfo (RFC 5208) or OneAsymmetricKey (RFC 5958): a SEQUENCE that starts with its version
        var key = new AsnReader(privateKeyInfo, AsnEncodingRules.BER).ReadSequence();
        key.ReadInteger();
        key.ReadSequence();
        contents.Keys.Add(new Bag(privateKeyInfo, localKeyId));
        if (contents.Keys.Count > MaxKeys) throw new CryptographicException($"The PKCS#12 file has more than {MaxKeys} keys.");
    }

    /// <summary>
    /// Decrypts with a password-based scheme. Without a MAC to tell the password, the candidates are tried, and the one
    /// that decrypts is kept for the other bags.
    /// </summary>
    private static byte[] Decrypt(ReadOnlyMemory<byte> algorithmIdentifier, byte[] encrypted, ref List<Password> candidates, ref int kdfIterations)
    {
        var algorithm = new AsnReader(algorithmIdentifier, AsnEncodingRules.BER).ReadSequence();
        string oid = algorithm.ReadObjectIdentifier();
        var parameters = algorithm.ReadSequence();
        Func<Password, byte[]> decrypt;
        int iterations;
        if (oid == OidPbes2)
        {
            var kdf = parameters.ReadSequence();
            if (kdf.ReadObjectIdentifier() != OidPbkdf2) throw new CryptographicException("Unsupported key derivation in the PKCS#12 file.");
            var kdfParameters = kdf.ReadSequence();
            byte[] salt = kdfParameters.ReadOctetString();
            iterations = ReadCount(kdfParameters);
            int? keyLength = kdfParameters.HasData && kdfParameters.PeekTag().HasSameClassAndValue(Asn1Tag.Integer) ? ReadCount(kdfParameters) : null;
            var prf = HashAlgorithmName.SHA1;
            if (kdfParameters.HasData)
            {
                string prfOid = kdfParameters.ReadSequence().ReadObjectIdentifier();
                prf = prfOid switch
                {
                    "1.2.840.113549.2.7" => HashAlgorithmName.SHA1,
                    "1.2.840.113549.2.9" => HashAlgorithmName.SHA256,
                    "1.2.840.113549.2.10" => HashAlgorithmName.SHA384,
                    "1.2.840.113549.2.11" => HashAlgorithmName.SHA512,
                    _ => throw new CryptographicException($"Unsupported PBKDF2 function {prfOid} in the PKCS#12 file."),
                };
            }
            var scheme = parameters.ReadSequence();
            string cipher = scheme.ReadObjectIdentifier();
            byte[] iv = scheme.ReadOctetString();
            int keySize = cipher switch
            {
                "2.16.840.1.101.3.4.1.2" => 16,
                "2.16.840.1.101.3.4.1.22" => 24,
                "2.16.840.1.101.3.4.1.42" => 32,
                "1.2.840.113549.3.7" => 24,
                _ => throw new CryptographicException($"Unsupported cipher {cipher} in the PKCS#12 file."),
            };
            if (keyLength is { } length && length != keySize) throw new CryptographicException("The key length of the PKCS#12 file does not fit its cipher.");
            decrypt = password => Cbc(cipher == "1.2.840.113549.3.7" ? TripleDES.Create() : Aes.Create(),
                Pbkdf2(prf, password.Utf8, salt, iterations, keySize), iv, encrypted);
        }
        else
        {
            // pbeWithSHAAnd3-KeyTripleDES-CBC, -2-KeyTripleDES-CBC, -128BitRC2-CBC, -40BitRC2-CBC (RFC 7292, C)
            int keySize = oid switch
            {
                "1.2.840.113549.1.12.1.3" => 24,
                "1.2.840.113549.1.12.1.4" => 16,
                "1.2.840.113549.1.12.1.5" => 16,
                "1.2.840.113549.1.12.1.6" => 5,
                _ => throw new CryptographicException($"Unsupported encryption {oid} in the PKCS#12 file."),
            };
            bool rc2 = oid is "1.2.840.113549.1.12.1.5" or "1.2.840.113549.1.12.1.6";
            byte[] salt = parameters.ReadOctetString();
            iterations = ReadCount(parameters);
            decrypt = password =>
            {
                byte[] key = Pkcs12Kdf(HashAlgorithmName.SHA1, 1, password.Bmp, salt, iterations, keySize);
                byte[] iv = Pkcs12Kdf(HashAlgorithmName.SHA1, 2, password.Bmp, salt, iterations, 8);
                return Cbc(rc2 ? RC2.Create() : TripleDES.Create(), key, iv, encrypted);
            };
        }
        if (iterations > IndividualKdfIterationLimit)
            throw new CryptographicException($"A key of the PKCS#12 file takes {iterations} iterations, more than {IndividualKdfIterationLimit}.");

        CryptographicException? failure = null;
        foreach (var password in candidates)
        {
            kdfIterations += iterations;
            if (kdfIterations > TotalKdfIterationLimit)
                throw new CryptographicException($"The keys of the PKCS#12 file take more than {TotalKdfIterationLimit} iterations.");
            try
            {
                byte[] plain = decrypt(password);
                candidates = [password];
                return plain;
            }
            catch (CryptographicException ex)
            {
                failure = ex;
            }
        }
        throw new CryptographicException("The password of the PKCS#12 file is wrong, or the file is damaged.", failure);
    }

    private static byte[] Cbc(SymmetricAlgorithm cipher, byte[] key, byte[] iv, byte[] data)
    {
        using (cipher)
        {
            // padded data is one block at least (no data is "decrypted" to nothing by some transforms, not by others)
            if (data.Length == 0 || data.Length % (cipher.BlockSize / 8) != 0)
                throw new CryptographicException("The encrypted data of the PKCS#12 file is no whole number of blocks.");
            cipher.Mode = CipherMode.CBC;
            cipher.Padding = PaddingMode.PKCS7;
            cipher.Key = key;
            if (cipher is RC2 rc2) rc2.EffectiveKeySize = 8 * key.Length;
            cipher.IV = iv;
            using var decryptor = cipher.CreateDecryptor();
            return decryptor.TransformFinalBlock(data, 0, data.Length);
        }
    }

    /// <summary>PBKDF2 (RFC 8018, 5.2) with HMAC of <paramref name="prf"/>.</summary>
    internal static byte[] Pbkdf2(HashAlgorithmName prf, byte[] password, byte[] salt, int iterations, int length)
    {
        using var hmac = Hmac(prf, password);
        int hashLength = HashLength(prf);
        var result = new byte[length];
        var block = new byte[salt.Length + 4];
        salt.CopyTo(block, 0);
        for (int index = 1, offset = 0; offset < length; index++, offset += hashLength)
        {
            block[salt.Length] = (byte)(index >> 24);
            block[salt.Length + 1] = (byte)(index >> 16);
            block[salt.Length + 2] = (byte)(index >> 8);
            block[salt.Length + 3] = (byte)index;
            byte[] u = hmac.ComputeHash(block);
            byte[] t = (byte[])u.Clone();
            for (int i = 1; i < iterations; i++)
            {
                u = hmac.ComputeHash(u);
                for (int k = 0; k < t.Length; k++) t[k] ^= u[k];
            }
            Array.Copy(t, 0, result, offset, Math.Min(hashLength, length - offset));
        }
        return result;
    }

    /// <summary>
    /// The key derivation of PKCS#12 (RFC 7292, B.2): <paramref name="id"/> 1 for keys, 2 for initialization vectors,
    /// 3 for MAC keys; <paramref name="password"/> as a BMPString with its terminator.
    /// </summary>
    internal static byte[] Pkcs12Kdf(HashAlgorithmName hashAlgorithm, byte id, byte[] password, byte[] salt, int iterations, int length)
    {
        int u = HashLength(hashAlgorithm);
        int v = u > 32 ? 128 : 64;
        byte[] input = [.. Fill(salt, v), .. Fill(password, v)];
        byte[] diversifier = Enumerable.Repeat(id, v).ToArray();
        var result = new byte[length];
        using var hash = CreateHash(hashAlgorithm);
        for (int offset = 0; ; offset += u)
        {
            byte[] a = hash.ComputeHash([.. diversifier, .. input]);
            for (int i = 1; i < iterations; i++) a = hash.ComputeHash(a);
            Array.Copy(a, 0, result, offset, Math.Min(u, length - offset));
            if (offset + u >= length) return result;
            // each block of v bytes of the input plus B + 1, where B is A repeated to v bytes
            byte[] b = Fill(a, v);
            for (int block = 0; block < input.Length; block += v)
            {
                int carry = 1;
                for (int k = v - 1; k >= 0; k--)
                {
                    int sum = input[block + k] + b[k] + carry;
                    input[block + k] = (byte)sum;
                    carry = sum >> 8;
                }
            }
        }
    }

    /// <summary><paramref name="value"/> repeated to a multiple of <paramref name="v"/> bytes (none if it is empty).</summary>
    private static byte[] Fill(byte[] value, int v)
    {
        if (value.Length == 0) return [];
        var filled = new byte[(value.Length + v - 1) / v * v];
        for (int i = 0; i < filled.Length; i++) filled[i] = value[i % value.Length];
        return filled;
    }

    private static int ReadCount(AsnReader reader)
    {
        if (!reader.TryReadInt32(out int count) || count < 1) throw new CryptographicException("Invalid iteration count or length in the PKCS#12 file.");
        return count;
    }

    private static int HashLength(HashAlgorithmName name) => name.Name switch
    {
        "SHA1" => 20,
        "SHA256" => 32,
        "SHA384" => 48,
        "SHA512" => 64,
        _ => throw new CryptographicException($"Unsupported hash {name.Name} in the PKCS#12 file."),
    };

    private static HashAlgorithm CreateHash(HashAlgorithmName name) => name.Name switch
    {
        "SHA1" => SHA1.Create(),
        "SHA256" => SHA256.Create(),
        "SHA384" => SHA384.Create(),
        "SHA512" => SHA512.Create(),
        _ => throw new CryptographicException($"Unsupported hash {name.Name} in the PKCS#12 file."),
    };

    private static HMAC Hmac(HashAlgorithmName name, byte[] key) => name.Name switch
    {
        "SHA1" => new HMACSHA1(key),
        "SHA256" => new HMACSHA256(key),
        "SHA384" => new HMACSHA384(key),
        "SHA512" => new HMACSHA512(key),
        _ => throw new CryptographicException($"Unsupported hash {name.Name} in the PKCS#12 file."),
    };

    /// <summary>
    /// The RSA key of a PrivateKeyInfo (RSAPrivateKey, RFC 8017, A.1.2) as .NET imports it: D as long as the modulus,
    /// the values of the primes half as long; null if it is no RSA key.
    /// </summary>
    /// <exception cref="CryptographicException">The key is damaged.</exception>
    public static RSAParameters? RsaPrivateKey(byte[] privateKeyInfo)
    {
        try
        {
            var info = new AsnReader(privateKeyInfo, AsnEncodingRules.BER).ReadSequence();
            info.ReadInteger();
            if (info.ReadSequence().ReadObjectIdentifier() != PublicKeys.OidRsa) return null;
            var key = new AsnReader(info.ReadOctetString(), AsnEncodingRules.BER).ReadSequence();
            if (!key.TryReadInt32(out int version) || version != 0) throw new CryptographicException("Unsupported RSA private key (multi-prime).");
            byte[] Next() => Unsigned(key.ReadIntegerBytes().Span);
            byte[] modulus = Next(), exponent = Next(), d = Next(), p = Next(), q = Next(), dp = Next(), dq = Next(), inverseQ = Next();
            int half = (modulus.Length + 1) / 2;
            return new RSAParameters
            {
                Modulus = modulus,
                Exponent = exponent,
                D = Padded(d, modulus.Length),
                P = Padded(p, half),
                Q = Padded(q, half),
                DP = Padded(dp, half),
                DQ = Padded(dq, half),
                InverseQ = Padded(inverseQ, half),
            };
        }
        catch (AsnContentException ex)
        {
            throw new CryptographicException("The RSA key of the PKCS#12 file is damaged: " + ex.Message, ex);
        }

        static byte[] Unsigned(ReadOnlySpan<byte> integer)
        {
            if (integer.Length > 0 && integer[0] >= 0x80) throw new CryptographicException("The RSA key of the PKCS#12 file is damaged.");
            while (integer.Length > 1 && integer[0] == 0) integer = integer.Slice(1);
            return integer.ToArray();
        }

        static byte[] Padded(byte[] value, int length)
        {
            if (value.Length > length) throw new CryptographicException("The RSA key of the PKCS#12 file is damaged.");
            var padded = new byte[length];
            value.CopyTo(padded, length - value.Length);
            return padded;
        }
    }

    /// <summary>The OID of the algorithm of a PrivateKeyInfo.</summary>
    /// <exception cref="CryptographicException">The key is damaged.</exception>
    public static string KeyAlgorithm(byte[] privateKeyInfo)
    {
        try
        {
            var info = new AsnReader(privateKeyInfo, AsnEncodingRules.BER).ReadSequence();
            info.ReadInteger();
            return info.ReadSequence().ReadObjectIdentifier();
        }
        catch (AsnContentException ex)
        {
            throw new CryptographicException("A key of the PKCS#12 file is damaged: " + ex.Message, ex);
        }
    }
}
