# Platforms

miPDFlib is managed code only. Each package – miPDFlib, miPDFlib.Rendering and miPDFlib.PostScript – is built for
.NET 10, .NET 8 and .NET Standard 2.0, and NuGet picks the build that fits the project:

| Project | Build | Tested in CI |
|---|---|---|
| .NET 10 and later | net10.0 | Linux and Windows |
| .NET 8 and 9 | net8.0 | Linux and Windows |
| .NET Framework 4.7.2 and later | netstandard2.0 | .NET Framework 4.8 on Windows |

Other platforms of .NET Standard 2.0 use the netstandard2.0 build as well; they are not tested.

## .NET Framework

The netstandard2.0 build has the features of the .NET 8 build: creating, reading and changing documents, forms,
text extraction, redaction, PDF/A, PDF/UA and e-invoices, rendering, PostScript, signatures with time-stamps,
validation and LTV, and encryption with passwords and certificates. Where .NET Framework lacks what miPDFlib uses on
.NET, the build brings its own managed implementation – RFC 3161 time-stamps, the certificate chains of validation,
zlib streams, HTTP requests with checked redirects – and the tests compare each of them with the one of .NET. The
unit tests run on .NET Framework 4.8 too, except those that compare with .NET or need .NET 10 (see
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
- **Dependencies:** the build uses Microsoft packages for what .NET has built in – System.Memory,
  Microsoft.Bcl.Memory, Microsoft.Bcl.HashCode, Microsoft.Bcl.Cryptography, System.Formats.Asn1 and
  System.Security.Cryptography.Pkcs.
- **Documents read from a file** (`ReadFromFile`) are read through one file stream: reads from several threads wait
  for each other, where .NET reads in parallel.
