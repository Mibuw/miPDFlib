using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;

namespace MiPdf;

public sealed partial class PdfDocument
{
    private StandardSecurityHandler? _security;
    private bool _encryptionChanged;

    /// <summary>True if the document is (or will be saved) encrypted.</summary>
    public bool IsEncrypted => Trailer.ContainsKey(PdfName.Encrypt);

    /// <summary>
    /// True if the document was opened with the owner password (or is not encrypted). Without owner
    /// access the <see cref="Permissions"/> should be respected.
    /// </summary>
    public bool IsOwnerAccess => _security?.IsOwnerAccess ?? true;

    /// <summary>
    /// Allows changing or removing the encryption of a document that was opened with the user password only.
    /// The document's permissions are then not enforced by miPDFlib – the caller is responsible for respecting them
    /// (e.g. when the application itself created the document). Default false.
    /// </summary>
    public bool IgnorePermissions { get; set; }

    /// <summary>The permissions granted to users of an encrypted document (all permissions if not encrypted).</summary>
    public PdfPermissions Permissions => _security == null ? PdfPermissions.All : (PdfPermissions)_security.Permissions & PdfPermissions.All;

    /// <summary>
    /// Encryption revision of an encrypted document (2–6), 0 if not encrypted; for documents encrypted for certificates
    /// the version of the encryption (/V: 4 or 5).
    /// </summary>
    public int EncryptionRevision => _security?.Revision ?? 0;

    /// <summary>The password the document was opened with (needed to reopen earlier revisions, e.g. of signed documents).</summary>
    internal string? OpenPassword { get; private set; }

    /// <summary>The certificate the document was opened with (documents encrypted for certificates).</summary>
    internal X509Certificate2? OpenCertificate { get; private set; }

    /// <summary>
    /// True if only the embedded files of the document are encrypted, with a password or for certificates that it was
    /// opened without (crypt filter /EFF with /AuthEvent /EFOpen, as written with
    /// <see cref="PdfEncryptionOptions.EncryptEmbeddedFilesOnly"/>): its pages and the rest of its content can be read
    /// and changed, but not the data of its embedded files. <see cref="PdfAttachment.GetData"/> then throws a
    /// <see cref="PdfPasswordException"/>, and so does a complete save; an incremental save works as long as the embedded
    /// files are not changed. Open the document with the password (or the certificate) to read them.
    /// </summary>
    public bool EmbeddedFilesNeedPassword => _security is { HasKey: false };

    /// <summary>True if the document is encrypted for the certificates of its recipients rather than with passwords.</summary>
    public bool IsCertificateEncrypted => Trailer.GetDictionary(PdfName.Encrypt) is { } encrypt && PublicKeySecurity.IsPublicKey(encrypt);

    private void InitSecurity(string? password, X509Certificate2? certificate)
    {
        OpenPassword = password;
        OpenCertificate = certificate;
        if (!IsEncrypted) return;
        var encryptRef = Trailer[PdfName.Encrypt] as PdfReference;
        if (encryptRef != null) Store.EncryptObjectNumber = encryptRef.ObjectNumber;
        var encrypt = Trailer.GetDictionary(PdfName.Encrypt) ?? throw new PdfException("Invalid /Encrypt entry.");
        _security = PublicKeySecurity.IsPublicKey(encrypt)
            ? PublicKeySecurity.Open(encrypt, certificate)
            : StandardSecurityHandler.Open(encrypt, Trailer.GetArray(PdfName.ID), password);
        Store.Decryptor = _security;
        if (_security.EncryptsEmbeddedFilesApart) FindEmbeddedFiles(_security);
    }

    /// <summary>
    /// Embedded files encrypted apart (/EFF) are told by /Type /EmbeddedFile, which is optional: the embedded file
    /// streams of the EmbeddedFiles name tree are taken as such without it too. Only the references are read: the
    /// streams are read later, with these numbers known.
    /// </summary>
    private void FindEmbeddedFiles(StandardSecurityHandler security)
    {
        foreach (var (_, value) in NameTree.Read(EmbeddedFilesTree()))
            if (value.Resolve() is PdfDictionary spec && spec.GetDictionary(PdfName.Get("EF")) is { } ef)
                foreach (var (_, stream) in ef)
                    if (stream is PdfReference r) security.EmbeddedFileNumbers.Add(r.ObjectNumber);
    }

    /// <summary>
    /// Encrypts the document when it is saved next, with passwords or for the certificates in
    /// <see cref="PdfEncryptionOptions.Recipients"/>. Requires a full save (not incremental).
    /// </summary>
    public void Encrypt(PdfEncryptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!IsOwnerAccess && !IgnorePermissions) throw new PdfException("Changing the encryption requires the owner password (or IgnorePermissions).");
        if (Trailer.GetArray(PdfName.ID) is not { Count: >= 1 } id || id.GetString(0) == null)
        {
            var fresh = new PdfString(RandomNumberGenerator.GetBytes(16), hex: true);
            Trailer[PdfName.ID] = new PdfArray(fresh, fresh);
            id = Trailer.GetArray(PdfName.ID)!;
        }
        if (options.Recipients.Count > 0 && (options.UserPassword.Length > 0 || options.OwnerPassword.Length > 0))
            throw new ArgumentException("Use either passwords or recipient certificates, not both.", nameof(options));
        if (options.EncryptEmbeddedFilesOnly && options.Recipients.Count == 0 && options.UserPassword.Length == 0)
            throw new ArgumentException("EncryptEmbeddedFilesOnly requires a user password: without one, the embedded files open without a password.", nameof(options));
        var (handler, dict) = options.Recipients.Count > 0
            ? PublicKeySecurity.Create(options)
            : StandardSecurityHandler.Create(options, id.GetString(0)!.Bytes);
        Trailer[PdfName.Encrypt] = AddObject(dict);
        _security = handler;
        _encryptionChanged = true;
        // the version that introduced the encryption: AES-256 2.0, AES-128 and /EFF 1.6, crypt filters (certificates,
        // RC4 that leaves the metadata unencrypted) 1.5, RC4 with a 128-bit key 1.4
        string required = options.Algorithm switch
        {
            PdfEncryptionAlgorithm.Aes256 => "2.0",
            _ when options.Algorithm == PdfEncryptionAlgorithm.Aes128 || options.EncryptEmbeddedFilesOnly => "1.6",
            _ => options.Recipients.Count > 0 || !options.EncryptMetadata ? "1.5" : "1.4",
        };
        if (string.CompareOrdinal(Version, required) < 0) Version = required;
    }

    /// <summary>Removes the encryption; the document is saved unencrypted. Requires owner access.</summary>
    public void RemoveEncryption()
    {
        if (!IsEncrypted) return;
        if (!IsOwnerAccess && !IgnorePermissions) throw new PdfException("Removing the encryption requires the owner password (or IgnorePermissions).");
        Trailer.Remove(PdfName.Encrypt);
        _security = null;
        _encryptionChanged = true;
    }

    private IObjectEncryptor? CreateEncryptor(PdfSaveOptions options)
    {
        if (options.Incremental && _encryptionChanged)
            throw new PdfException("Encryption settings were changed; the document must be saved completely (Incremental = false).");
        return IsEncrypted ? _security : null;
    }
}
