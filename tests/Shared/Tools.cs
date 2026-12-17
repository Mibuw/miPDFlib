// Shared by the tools of tests/ (MiPdf.Conformance, MiPdf.EInvoice), which also run on Mono as net48 builds. In the
// namespace MiPdf.Tests, so that CertificateRequest is that of tests/MiPdf.Tests/TestCertificateRequest.cs on .NET
// Framework (Mono has none), as in the tests.
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Tests;

internal static class Tools
{
    /// <summary>
    /// A self-signed certificate with an RSA key of 2048 bits. On Mono, RSA.Create(int) makes keys of 1024 bits, and
    /// CopyWithPrivateKey drops a key one of whose parameters has a leading zero byte (as in TestRsa of MiPdf.Tests):
    /// such keys are made again there.
    /// </summary>
    public static X509Certificate2 SelfSigned(string subject)
    {
        using var key = Key();
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        static RSA Key()
        {
            if (Type.GetType("Mono.Runtime") == null) return RSA.Create(2048);
            while (true)
            {
                var key = new RSACryptoServiceProvider(2048);
                var p = key.ExportParameters(true);
                if (!new[] { p.D, p.P, p.Q, p.DP, p.DQ, p.InverseQ }.Any(v => v!.Length > 1 && v[0] == 0 && v[1] < 0x80)) return key;
                key.Dispose();
            }
        }
    }

    /// <summary>A self-signed certificate with an ECDSA key on P-256 (not on Mono, which has no ECDSA).</summary>
    public static X509Certificate2 SelfSignedEcdsa(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    /// <summary>The certificate in PEM, with a line break at the end.</summary>
    public static string Pem(X509Certificate2 certificate)
    {
        string base64 = Convert.ToBase64String(certificate.RawData);
        var lines = Enumerable.Range(0, (base64.Length + 63) / 64).Select(i => base64.Substring(64 * i, Math.Min(64, base64.Length - 64 * i)));
        return "-----BEGIN CERTIFICATE-----\n" + string.Join("\n", lines) + "\n-----END CERTIFICATE-----\n";
    }
}
