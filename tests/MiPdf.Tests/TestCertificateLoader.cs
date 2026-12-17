// X509CertificateLoader for the tests on .NET Framework and Mono: the one of Microsoft.Bcl.Cryptography calls crypt32
// of Windows, which Mono lacks, so there the constructors of X509Certificate2 read the data. Declared in the namespace
// MiPdf.Tests, it comes before the class of System.Security.Cryptography.X509Certificates in every test, as
// CertificateRequest in TestCertificateRequest.cs. Only what the tests use.
#if NETFRAMEWORK
using System.Security.Cryptography.X509Certificates;
using Bcl = System.Security.Cryptography.X509Certificates.X509CertificateLoader;

namespace MiPdf.Tests;

internal static class X509CertificateLoader
{
    public static X509Certificate2 LoadCertificate(byte[] data) =>
        TestPlatform.IsMono ? new X509Certificate2(data) : Bcl.LoadCertificate(data);

    public static X509Certificate2 LoadPkcs12(byte[] data, string? password, X509KeyStorageFlags keyStorageFlags = X509KeyStorageFlags.DefaultKeySet) =>
        TestPlatform.IsMono ? new X509Certificate2(data, password, keyStorageFlags) : Bcl.LoadPkcs12(data, password, keyStorageFlags);

    public static X509Certificate2Collection LoadPkcs12Collection(byte[] data, string? password, X509KeyStorageFlags keyStorageFlags = X509KeyStorageFlags.DefaultKeySet)
    {
        if (!TestPlatform.IsMono) return Bcl.LoadPkcs12Collection(data, password, keyStorageFlags);
        var collection = new X509Certificate2Collection();
        collection.Import(data, password, keyStorageFlags);
        return collection;
    }
}
#endif
