# Platforms

miPDFlib is managed code only. Each package – miPDFlib, miPDFlib.Rendering and miPDFlib.PostScript – is built for
.NET 10, .NET 8 and – from 1.11.0 – .NET Standard 2.0, and NuGet picks the build that fits the project:

| Project | Build | Tested in CI |
|---|---|---|
| .NET 10 and later | net10.0 | Linux and Windows |
| .NET 8 and 9 | net8.0 | Linux and Windows |
| .NET Framework 4.7.2 and later | netstandard2.0 | .NET Framework 4.8 on Windows |
| Mono 6.12 | netstandard2.0 | Mono 6.12 on Linux |

Other platforms of .NET Standard 2.0 use the netstandard2.0 build as well; they are not tested.

## .NET Framework

The netstandard2.0 build has the features of the .NET 8 build: creating, reading and changing documents, forms,
text extraction, redaction, PDF/A, PDF/UA and e-invoices, rendering, PostScript, signatures with time-stamps,
validation and LTV, and encryption with passwords and certificates. Where .NET Framework lacks what miPDFlib uses on
.NET, the build brings its own managed implementation – RFC 3161 time-stamps, the certificate chains of validation,
zlib streams, HTTP requests with checked redirects – and the tests compare each of them with the one of .NET. The
smaller members of .NET that .NET Standard 2.0 lacks are replaced by code that the tests hold to the same
expectations as .NET itself. The unit tests run on .NET Framework 4.8 too, except those that compare with .NET or need .NET 10 (see
[How miPDFlib is tested](../TESTING.md#unit-tests)).

What to know:

- **C# 9 or later.** Options are set with `init` accessors, which C# 7.3, the default language version of .NET
  Framework projects, cannot set. Set `<LangVersion>9.0</LangVersion>` or later (`latest`) in the project file.
- **External signers** derive from `ExternalSigner`: interfaces have no default implementations on .NET Framework,
  so a class that implements `IExternalSigner` directly must implement all its members there (see
  [Signatures](signatures.md#hsm-smart-cards-cloud-signing--iexternalsigner)).
- **ML-DSA** signatures are verified by the .NET 10 build only; the netstandard2.0 build reports them as not
  verifiable (`AlgorithmNotSupported`), as the .NET 8 build does. External signers sign with ML-DSA on .NET Framework
  too (`SignData`).
- **Revocation from the cache of Windows:** miPDFlib builds the certificate chain itself, because the chain of .NET
  Framework cannot use trust anchors of its own. With `X509RevocationMode.Offline` it finds no revocation data that
  Windows has cached, and the revocation status stays unknown. Online checking and the validation data in the
  document work as on .NET.
- **RSASSA-PSS and SignedCms:** `PdfSignatureValidator` verifies RSASSA-PSS signatures on every Windows. SignedCms of
  .NET Framework is the CryptoAPI of Windows, which on Windows Server 2022 and 2025 rejects every CMS signature with
  RSASSA-PSS – also those that SignedCms of .NET makes, and which CNG and .NET verify there. Windows 11 accepts them.
- **Dependencies:** the build uses Microsoft packages for what .NET has built in – System.Memory,
  Microsoft.Bcl.Memory, Microsoft.Bcl.HashCode, Microsoft.Bcl.Cryptography, System.Formats.Asn1 and
  System.Security.Cryptography.Pkcs.
- **Unicode:** text shaping, line breaking and the analysis of text use the Unicode 16.0 data of miPDFlib on every
  build, not that of the runtime (Unicode 8.0 on .NET Framework), so they give the same results everywhere.
- **Documents read from a file** (`ReadFromFile`) are read through one file stream: reads from several threads wait
  for each other, where .NET reads in parallel.

## Mono

Mono runs the netstandard2.0 build with everything said above for .NET Framework. The unit tests run on Mono 6.12 on
Linux in CI, except those that sign with ECDSA or RSASSA-PSS. The cryptography of Mono has neither, and no elliptic
curves at all:

- **Verifying** ECDSA signatures (P-256, P-384, P-521, brainpoolP256r1, brainpoolP384r1 and brainpoolP512r1) and RSASSA-PSS
  signatures works: where the platform cannot verify them, miPDFlib does it with code of its own. Only public keys
  are involved. The tests check that code with signatures of OpenSSL and compare it with .NET.
- **Signing** with an ECDSA key or with RSASSA-PSS (`RsaPadding = RSASignaturePadding.Pss`) throws
  `PlatformNotSupportedException`. Sign with RSA and PKCS#1 v1.5, or with an `ExternalSigner` that signs elsewhere, such
  as an HSM, a smart card or a signing service.
- **PKCS #12 files:** Mono cannot read files encrypted with PBES2, the format of OpenSSL 3 and of current Windows. On
  Mono, `CertificateSigner.FromPfx` reads the file itself: PBES2 with AES or 3DES and the older PKCS #12 encryption
  with 3DES or RC2, with the limits of .NET for iterations, certificates and keys. Mono has no ECDSA, so only files
  with an RSA key can sign there.
- **Certificate encryption** works with RSA certificates. Documents encrypted for EC keys (ECDH key agreement) cannot
  be opened.
- **RSA keys of your own:** on Mono, `RSA.Create(2048)` makes a key of 1024 bits, so use
  `new RSACryptoServiceProvider(2048)`. On Linux, `CopyWithPrivateKey` returns a certificate without the private key
  for about one RSA key in 60, and raises no error: Mono writes such a key in a form that its native TLS library
  refuses. Check `HasPrivateKey` afterwards. `CertificateSigner.FromPfx` is not affected, because it keeps the key of
  the file itself.
