using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// A signer whose private key is not available as <see cref="X509Certificate2"/> private key, e.g. an HSM,
/// a smart card middleware, a cloud signing service or a remote key vault. Only the hash is sent to the signer (for
/// ML-DSA keys, which sign the data itself, the signed attributes of the CMS signature).
/// </summary>
/// <remarks>
/// On .NET Framework and Mono (the netstandard2.0 build) interfaces have no default implementations: a class that
/// implements this interface must implement all its members there. Derive from <see cref="ExternalSigner"/> to
/// implement only <see cref="Certificate"/>, <see cref="CertificateChain"/> and
/// <see cref="SignHash(byte[], HashAlgorithmName)"/> on every platform.
/// </remarks>
public interface IExternalSigner
{
    /// <summary>The signer certificate (public part).</summary>
    X509Certificate2 Certificate { get; }

    /// <summary>Intermediate certificates to embed (may be empty).</summary>
    IReadOnlyList<X509Certificate2> CertificateChain { get; }

    /// <summary>
    /// Signs a hash. RSA keys must return a PKCS#1 v1.5 signature; EC keys must return the signature in
    /// IEEE P1363 format (r || s).
    /// </summary>
    byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm);

    /// <summary>
    /// Signs a hash with an RSA key and the given padding (PKCS#1 v1.5 or PSS with a salt as long as the hash).
    /// The default implementation supports PKCS#1 v1.5 only; implement this method to support RSASSA-PSS.
    /// </summary>
#if NETSTANDARD2_0
    byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding);
#else
    byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
        ExternalSigner.DefaultSignHash(this, hash, hashAlgorithm, padding);
#endif

    /// <summary>
    /// Signs the data itself rather than a hash, as post-quantum signatures do: for a certificate with an ML-DSA key,
    /// miPDFlib passes the DER-encoded signed attributes and expects the ML-DSA signature over them (FIPS 204 ML-DSA
    /// with an empty context, as RFC 9882 specifies for CMS). The default implementation throws
    /// <see cref="NotSupportedException"/>; implement this method to sign with ML-DSA, e.g. with an HSM or a signing
    /// service. Signing with ML-DSA is experimental: the PDF specification does not include ML-DSA yet.
    /// </summary>
#if NETSTANDARD2_0
    byte[] SignData(byte[] data);
#else
    byte[] SignData(byte[] data) => throw ExternalSigner.NoDataSigning(this);
#endif
}

/// <summary>
/// A base class for an <see cref="IExternalSigner"/> that implements only <see cref="Certificate"/>,
/// <see cref="CertificateChain"/> and <see cref="SignHash(byte[], HashAlgorithmName)"/>; the other members behave as
/// the default implementations of the interface. Use it for signers that are to work on .NET Framework and Mono too,
/// where interfaces have no default implementations.
/// </summary>
public abstract class ExternalSigner : IExternalSigner
{
    /// <inheritdoc/>
    public abstract X509Certificate2 Certificate { get; }

    /// <inheritdoc/>
    public abstract IReadOnlyList<X509Certificate2> CertificateChain { get; }

    /// <inheritdoc/>
    public abstract byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm);

    /// <summary>
    /// Signs a hash with an RSA key and the given padding (PKCS#1 v1.5 or PSS with a salt as long as the hash).
    /// This implementation supports PKCS#1 v1.5 only; override this method to support RSASSA-PSS.
    /// </summary>
    public virtual byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
        DefaultSignHash(this, hash, hashAlgorithm, padding);

    /// <summary>
    /// Signs the data itself rather than a hash, as ML-DSA keys need (see <see cref="IExternalSigner.SignData"/>). This
    /// implementation throws <see cref="NotSupportedException"/>; override this method to sign with ML-DSA.
    /// </summary>
    public virtual byte[] SignData(byte[] data) => throw NoDataSigning(this);

    internal static byte[] DefaultSignHash(IExternalSigner signer, byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
        padding == RSASignaturePadding.Pkcs1
            ? signer.SignHash(hash, hashAlgorithm)
            : throw new NotSupportedException($"{signer.GetType().Name} does not support RSASSA-PSS; implement SignHash(hash, hashAlgorithm, padding).");

    internal static NotSupportedException NoDataSigning(IExternalSigner signer) =>
        new($"{signer.GetType().Name} does not sign data, which ML-DSA keys need; implement SignData(data).");
}

/// <summary>An <see cref="IExternalSigner"/> backed by a local certificate with private key.</summary>
public sealed class CertificateSigner : IExternalSigner
{
#if NET10_0_OR_GREATER
    private readonly MLDsa? _mlDsaKey;
#endif
    private readonly RSA? _rsaKey; // a key of a PKCS#12 file read by Pkcs12Reader (Mono), not attached to the certificate

    /// <summary>Creates a signer for a certificate with an RSA or ECDSA private key.</summary>
    /// <param name="certificate">The signer certificate including its private key.</param>
    /// <param name="chain">Intermediate certificates to embed in the signature (optional).</param>
    /// <exception cref="ArgumentException">The certificate has no private key.</exception>
    public CertificateSigner(X509Certificate2 certificate, IEnumerable<X509Certificate2>? chain = null)
    {
        if (!certificate.HasPrivateKey) throw new ArgumentException("The certificate has no private key.", nameof(certificate));
        Certificate = certificate;
        CertificateChain = chain?.ToList() ?? new List<X509Certificate2>();
    }

    private CertificateSigner(X509Certificate2 certificate, RSA key, IEnumerable<X509Certificate2> chain)
    {
        Certificate = certificate;
        CertificateChain = chain.ToList();
        _rsaKey = key;
    }

#if NET10_0_OR_GREATER
    /// <summary>
    /// Creates a signer for a certificate with an ML-DSA key (post-quantum, FIPS 204). Experimental: the PDF
    /// specification does not include ML-DSA yet, and Adobe Acrobat and most validators do not verify such signatures.
    /// The signature is a CMS signature as RFC 9882 specifies, with SHA-512 as digest algorithm.
    /// </summary>
    /// <param name="certificate">The signer certificate; its public key must be the one of <paramref name="privateKey"/>.</param>
    /// <param name="privateKey">The ML-DSA private key. It stays owned by the caller, who disposes it after signing.</param>
    /// <param name="chain">Intermediate certificates to embed in the signature (optional).</param>
    /// <exception cref="ArgumentException">The certificate does not have the public key of <paramref name="privateKey"/>.</exception>
    [System.Diagnostics.CodeAnalysis.Experimental(SignatureAlgorithms.ExperimentalMLDsa,
        UrlFormat = "https://mibuw.github.io/miPDFlib/docs/guide/signatures.html#post-quantum-cryptography")]
    public CertificateSigner(X509Certificate2 certificate, MLDsa privateKey, IEnumerable<X509Certificate2>? chain = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(privateKey);
        if (certificate.PublicKey.Oid.Value != SignatureAlgorithms.MLDsaOid(privateKey.Algorithm)
            || !privateKey.ExportMLDsaPublicKey().AsSpan().SequenceEqual(certificate.PublicKey.EncodedKeyValue.RawData))
            throw new ArgumentException("The certificate does not have the public key of the ML-DSA key.", nameof(certificate));
        Certificate = certificate;
        CertificateChain = chain?.ToList() ?? new List<X509Certificate2>();
        _mlDsaKey = privateKey;
    }
#endif

    /// <summary>
    /// Loads a PKCS#12 (.pfx/.p12) file and uses the first certificate with a private key; the other certificates form
    /// the chain. On Mono the file is read by miPDFlib (Mono cannot import the AES-encrypted files of OpenSSL 3 and
    /// current Windows), and only RSA keys can sign there.
    /// </summary>
    /// <exception cref="CryptographicException">The file cannot be read with the password.</exception>
    /// <exception cref="PlatformNotSupportedException">On Mono: the key is an EC key (Mono has no ECDSA).</exception>
    public static CertificateSigner FromPfx(string path, string? password)
    {
#if NETSTANDARD2_0
        // Mono imports no PBES2 file, and X509CertificateLoader of Microsoft.Bcl.Cryptography no file at all there
        if (PublicKeys.OnMono) return FromPkcs12Contents(Pkcs12Reader.Read(File.ReadAllBytes(path), password));
        // X509CertificateLoader of Microsoft.Bcl.Cryptography; netstandard2.0 lacks EphemeralKeySet (0x20, .NET Framework 4.7.2+)
        var collection = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, (X509KeyStorageFlags)0x20);
#elif NET9_0_OR_GREATER
        var collection = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
#else
        var collection = new X509Certificate2Collection();
        collection.Import(path, password, X509KeyStorageFlags.EphemeralKeySet);
#endif
        var signer = collection.Cast<X509Certificate2>().FirstOrDefault(c => c.HasPrivateKey) ?? throw new PdfException("The PKCS#12 file contains no private key.");
        return new CertificateSigner(signer, collection.Cast<X509Certificate2>().Where(c => !ReferenceEquals(c, signer)));
    }

    /// <summary>
    /// A signer of the contents of a PKCS#12 file that Pkcs12Reader read: the first certificate that has a key, paired by
    /// the localKeyId attribute or else by the public key.
    /// </summary>
    internal static CertificateSigner FromPkcs12Contents(Pkcs12Reader.Contents contents)
    {
        var certificates = contents.Certificates.Select(c => CmsBuilder.LoadCertificate(c.Value)).ToList();
        for (int i = 0; i < certificates.Count; i++)
        {
            var certificate = certificates[i];
            var localKeyId = contents.Certificates[i].LocalKeyId;
            var key = contents.Keys.FirstOrDefault(k => localKeyId != null && k.LocalKeyId != null && k.LocalKeyId.AsSpan().SequenceEqual(localKeyId)).Value
                ?? contents.Keys.FirstOrDefault(k => IsKeyOf(k.Value, certificate)).Value;
            if (key == null) continue;
            var others = certificates.Where((_, j) => j != i);
            if (Pkcs12Reader.RsaPrivateKey(key) is { } parameters && PublicKeys.IsRsa(certificate))
            {
                var rsa = RSA.Create();
                rsa.ImportParameters(parameters);
                return new CertificateSigner(certificate, rsa, others);
            }
            if (Pkcs12Reader.KeyAlgorithm(key) == PublicKeys.OidEc && PublicKeys.OnMono)
                throw new PlatformNotSupportedException("Mono has no ECDSA: sign with an IExternalSigner, such as an HSM or a signing service.");
            throw new PdfException("The key of the PKCS#12 file is no RSA key; on this platform the file is read only for RSA keys.");
        }
        throw new PdfException("The PKCS#12 file contains no private key.");

        static bool IsKeyOf(byte[] privateKeyInfo, X509Certificate2 certificate) =>
            Pkcs12Reader.RsaPrivateKey(privateKeyInfo) is { } key && PublicKeys.IsRsa(certificate)
            && ManagedSignatures.RsaPublicKey(certificate.PublicKey.EncodedKeyValue.RawData) is { } publicKey
            && publicKey.Modulus.AsSpan().SequenceEqual(key.Modulus) && publicKey.Exponent.AsSpan().SequenceEqual(key.Exponent);
    }

    /// <inheritdoc/>
    public X509Certificate2 Certificate { get; }

    /// <inheritdoc/>
    public IReadOnlyList<X509Certificate2> CertificateChain { get; }

    /// <summary>Signs a hash with the private key: PKCS#1 v1.5 for RSA keys, IEEE P1363 (r || s) for EC keys.</summary>
    /// <exception cref="PdfException">The key is neither RSA nor ECDSA.</exception>
    public byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm) => SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);

    /// <summary>
    /// Signs a hash with the given RSA padding (PKCS#1 v1.5 or PSS). EC keys have no padding: for them the argument is
    /// ignored and the signature is IEEE P1363 (r || s), as by <see cref="SignHash(byte[], HashAlgorithmName)"/>.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">
    /// The platform cannot sign with the key: Mono has no ECDSA, and its RSA keys, like CryptoAPI keys of .NET
    /// Framework, make no RSASSA-PSS signatures.
    /// </exception>
    public byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
    {
        // by the algorithm of the key: Mono throws when asked for a key of another kind
        if (PublicKeys.IsRsa(Certificate))
        {
            if (_rsaKey != null) return SignRsa(_rsaKey);
            using var rsa = Certificate.GetRSAPrivateKey();
            if (rsa != null) return SignRsa(rsa);
        }
        else if (Certificate.PublicKey.Oid.Value == PublicKeys.OidEc)
        {
            ECDsa? ec;
            try
            {
                ec = Certificate.GetECDsaPrivateKey();
            }
            catch (Exception ex) when (PublicKeys.Lacks(ex))
            {
                throw new PlatformNotSupportedException("This platform has no ECDSA (Mono has none): sign with an IExternalSigner, "
                    + "such as an HSM or a signing service.", ex);
            }
            using (ec)
                if (ec != null) return ec.SignHash(hash);
        }
        throw new PdfException("Unsupported key type (supported: RSA, ECDSA).");

        byte[] SignRsa(RSA rsa)
        {
            try
            {
                return rsa.SignHash(hash, hashAlgorithm, padding);
            }
            catch (CryptographicException ex) when (padding == RSASignaturePadding.Pss && (rsa is RSACryptoServiceProvider || PublicKeys.OnMono))
            {
                throw new PlatformNotSupportedException("This RSA key cannot make RSASSA-PSS signatures (keys of Mono and CryptoAPI "
                    + "keys cannot); sign with PKCS#1 v1.5 or with an IExternalSigner.", ex);
            }
        }
    }

    /// <summary>Signs data with the ML-DSA key passed to the constructor (FIPS 204, empty context).</summary>
    /// <exception cref="PdfException">The signer has no ML-DSA key.</exception>
    public byte[] SignData(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
#if NET10_0_OR_GREATER
        if (_mlDsaKey != null) return _mlDsaKey.SignData(data);
        if (SignatureAlgorithms.MLDsaOid(Certificate) != null)
            throw new PdfException("Pass the ML-DSA private key to the constructor CertificateSigner(certificate, privateKey, chain).");
#else
        if (SignatureAlgorithms.MLDsaOid(Certificate) != null)
            throw new PdfException("ML-DSA signatures can only be made with the .NET 10 build of miPDFlib.");
#endif
        throw new PdfException("Only ML-DSA keys sign data; RSA and ECDSA keys sign a hash.");
    }
}
