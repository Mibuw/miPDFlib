using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.Fonts;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Security;

namespace MiPdf.Tests.Security;

/// <summary>
/// Damaged encryption dictionaries: each entry of the dictionary of a real encrypted document is removed or replaced in
/// turn (also the entries of its crypt filters, the trailer's /ID and /Encrypt). Opening then succeeds or fails with
/// <see cref="PdfException"/>, and a document that opens reads, saves and opens again with no other exception.
/// </summary>
public sealed class BrokenEncryptionTests : IDisposable
{
    private const string Content = "Secret content";

    private readonly X509Certificate2 _certificate = CreateCertificate();

    public void Dispose() => _certificate.Dispose();

    private static X509Certificate2 CreateCertificate()
    {
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=Recipient", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private byte[] Encrypted(PdfEncryptionAlgorithm algorithm, bool forCertificate)
    {
        var doc = PdfDocument.Create();
        doc.Info.Title = "Secret title";
        using (var c = doc.AddPage().GetCanvas()) c.DrawText(Content, PdfStandardFont.Helvetica, 12, 72, 700);
        var options = forCertificate
            ? new PdfEncryptionOptions { Algorithm = algorithm }
            : new PdfEncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = algorithm };
        if (forCertificate) options.Recipients.Add(X509CertificateLoader.LoadCertificate(_certificate.RawData));
        doc.Encrypt(options);
        return doc.ToArray();
    }

    /// <summary>
    /// The ways a document is opened: with each password or with the certificate (without them, opening fails before the
    /// dictionary is read; the trailer test opens without password too).
    /// </summary>
    private IEnumerable<(string Name, PdfOpenOptions Options)> Openings(bool forCertificate) => forCertificate
        ? [("certificate", new PdfOpenOptions { Certificate = _certificate })]
        : [("user password", new PdfOpenOptions { Password = "user" }), ("owner password", new PdfOpenOptions { Password = "owner" })];

    /// <summary>Replacements of a value: removed, other types, other numbers, names and strings, and damaged versions of it.</summary>
    private static IEnumerable<(string Label, PdfObject? Value)> Replacements(PdfObject? original)
    {
        yield return ("removed", null);
        foreach (long n in new long[] { 0, -1, 1, 2, 3, 4, 5, 6, 7, 99, int.MaxValue, int.MinValue, long.MaxValue })
            yield return (n.ToString(System.Globalization.CultureInfo.InvariantCulture), new PdfNumber(n));
        yield return ("2.5", new PdfNumber(2.5));
        foreach (var name in new[] { "Standard", "Adobe.PubSec", "Identity", "StdCF", "DefaultCryptFilter", "AESV2", "AESV3", "V2", "None", "Bogus" })
            yield return ("/" + name, PdfName.Get(name));
        var random = new Random(7);
        foreach (int length in new[] { 0, 1, 5, 15, 16, 31, 32, 33, 47, 48, 127 })
        {
            var bytes = new byte[length];
            random.NextBytes(bytes);
            yield return ($"a string of {length} bytes", new PdfString(bytes, hex: true));
        }
        yield return ("true", PdfBoolean.True);
        yield return ("null", PdfNull.Instance);
        yield return ("[]", new PdfArray());
        yield return ("[1 2]", new PdfArray(new PdfNumber(1), new PdfNumber(2)));
        yield return ("<<>>", new PdfDictionary());

        if (original is PdfString s)
            foreach (var (label, bytes) in Damaged(s.Bytes)) yield return (label, new PdfString(bytes, hex: true));
        if (original is PdfArray array && array.Count > 0 && array[0] is PdfString first)
        {
            foreach (var (label, bytes) in Damaged(first.Bytes))
                yield return ($"[{label}]", new PdfArray(new PdfString(bytes, hex: true)));
            yield return ("the entry and one of 64 random bytes", new PdfArray(first, new PdfString(RandomNumberGenerator.GetBytes(64), hex: true)));
            yield return ("the entry as a number", new PdfArray(new PdfNumber(first.Bytes.Length)));
        }
    }

    private static IEnumerable<(string Label, byte[] Bytes)> Damaged(byte[] bytes)
    {
        yield return ("one byte shorter", bytes.AsSpan()[..Math.Max(0, bytes.Length - 1)].ToArray());
        yield return ("half", bytes.AsSpan()[..(bytes.Length / 2)].ToArray());
        yield return ("one byte longer", [.. bytes, 0x5A]);
        if (bytes.Length == 0) yield break;
        var first = (byte[])bytes.Clone();
        first[0] ^= 0xFF;
        yield return ("the first byte changed", first);
        var last = (byte[])bytes.Clone();
        last[^1] ^= 0xFF;
        yield return ("the last byte changed", last);
    }

    /// <summary>The entries to change: those of the dictionary and of its crypt filters (as paths of names).</summary>
    private static IEnumerable<PdfName[]> Entries(PdfDictionary encrypt)
    {
        foreach (var key in new[] { "Filter", "SubFilter", "V", "R", "Length", "P", "O", "U", "OE", "UE", "Perms",
                     "EncryptMetadata", "CF", "StmF", "StrF", "EFF", "Recipients" })
            yield return [PdfName.Get(key)];
        if (encrypt.GetDictionary(PdfName.CF) is not { } filters) yield break;
        foreach (var filter in filters.Keys.ToList())
        {
            yield return [PdfName.CF, filter];
            foreach (var key in new[] { "Type", "CFM", "Length", "AuthEvent", "Recipients", "EncryptMetadata" })
                yield return [PdfName.CF, filter, PdfName.Get(key)];
        }
    }

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, false)]
    [InlineData(PdfEncryptionAlgorithm.Rc4_128, false)]
    [InlineData(PdfEncryptionAlgorithm.Aes256, true)]
    [InlineData(PdfEncryptionAlgorithm.Aes128, true)]
    public void EveryDamagedEntryOfTheEncryptionDictionaryGivesOnlyPdfException(PdfEncryptionAlgorithm algorithm, bool forCertificate)
    {
        var pdf = Encrypted(algorithm, forCertificate);
        var openings = Openings(forCertificate).ToList();
        var reader = openings[^1].Options; // certificate or owner password
        var (encrypt, trailer) = ReadEncryption(pdf, reader);
        Assert.Equal(Content, OpenAndRead(WithEncryption(pdf, trailer, encrypt), reader)); // the update itself changes nothing

        var damagedDocuments = new List<(string Label, byte[] Pdf)>();
        foreach (var path in Entries(encrypt))
        {
            var original = Navigate(encrypt, path, create: false);
            foreach (var (label, value) in Replacements(original))
            {
                var changed = Clone(encrypt);
                if (Navigate(changed, path.AsSpan()[..^1].ToArray(), create: true) is not PdfDictionary parent) continue;
                parent[path[^1]] = value;
                damagedDocuments.Add(($"/{string.Join("/", path.Select(p => p.Value))} = {label}", WithEncryption(pdf, trailer, changed)));
            }
        }

        // in parallel: the password hash of AES-256 (revision 6) is slow by design
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        int opened = 0, cases = 0;
        Parallel.ForEach(damagedDocuments, damaged =>
        {
            foreach (var (name, options) in openings)
            {
                Interlocked.Increment(ref cases);
                var (open, failure) = Exercise(damaged.Pdf, options);
                if (open) Interlocked.Increment(ref opened);
                if (failure != null) failures.Enqueue($"{damaged.Label}, {name}: {failure}");
            }
        });

        Assert.True(failures.IsEmpty, $"{failures.Count} of {cases}:\n" + string.Join("\n", failures.Order().Take(40)));
        Assert.True(opened > 0, "no damaged document opened"); // the reading after opening was exercised
    }

    [Fact]
    public void ADamagedTrailerOfAnEncryptedDocumentGivesOnlyPdfException()
    {
        var pdf = Encrypted(PdfEncryptionAlgorithm.Aes128, forCertificate: false);
        var options = new PdfOpenOptions { Password = "user" };
        var (encrypt, trailer) = ReadEncryption(pdf, options);
        var cases = new List<(string Label, byte[] Pdf)>
        {
            ("no /ID", WithEncryption(pdf, trailer with { Id = null }, encrypt)),
            ("/ID []", WithEncryption(pdf, trailer with { Id = "[]" }, encrypt)),
            ("/ID [1 2]", WithEncryption(pdf, trailer with { Id = "[1 2]" }, encrypt)),
            ("/ID [<> <>]", WithEncryption(pdf, trailer with { Id = "[<> <>]" }, encrypt)),
            ("/ID (a string)", WithEncryption(pdf, trailer with { Id = "(a string)" }, encrypt)),
            ("/ID of another document", WithEncryption(pdf, trailer with { Id = "[<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>]" }, encrypt)),
            ("/Encrypt to a missing object", WithEncryption(pdf, trailer with { EncryptEntry = "999 0 R" }, encrypt)),
            ("/Encrypt 5", WithEncryption(pdf, trailer with { EncryptEntry = "5" }, encrypt)),
            ("/Encrypt []", WithEncryption(pdf, trailer with { EncryptEntry = "[]" }, encrypt)),
            ("/Encrypt to the catalog", WithEncryption(pdf, trailer with { EncryptEntry = $"{trailer.Root}" }, encrypt)),
            ("/Encrypt to a number", WithEncryption(pdf, trailer, new PdfNumber(1))),
            ("/Encrypt to null", WithEncryption(pdf, trailer, PdfNull.Instance)),
            ("/Encrypt to a stream", WithEncryption(pdf, trailer, StreamWith(encrypt))),
        };

        var failures = new List<string>();
        foreach (var (label, damaged) in cases)
            foreach (var password in new[] { null, "user", "owner" })
                if (Exercise(damaged, new PdfOpenOptions { Password = password }).Failure is { } failure)
                    failures.Add($"{label}, password {password ?? "none"}: {failure}");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>
    /// Opens, reads, saves and opens again; returns whether the document opened and the exception that is not a
    /// <see cref="PdfException"/>, or null.
    /// </summary>
    private static (bool Opened, string? Failure) Exercise(byte[] pdf, PdfOpenOptions options)
    {
        bool opened = false;
        try
        {
            using var doc = PdfDocument.Open(pdf, options);
            opened = true;
            _ = doc.Permissions;
            _ = doc.IsOwnerAccess;
            _ = doc.Info.Title;
            doc.GetPage(1).ExtractText();
            var saved = doc.ToArray();
            using (var again = PdfDocument.Open(saved, options)) again.GetPage(1).ExtractText();
            if (doc.IsOwnerAccess)
            {
                doc.RemoveEncryption();
                using var plain = PdfDocument.Open(doc.ToArray());
                plain.GetPage(1).ExtractText();
            }
            return (opened, null);
        }
        catch (PdfException)
        {
            return (opened, null);
        }
        catch (Exception ex)
        {
            return (opened, $"{ex.GetType().Name}: {ex.Message.Split('\n')[0]} at {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
        }
    }

    private static string OpenAndRead(byte[] pdf, PdfOpenOptions options)
    {
        using var doc = PdfDocument.Open(pdf, options);
        return doc.GetPage(1).ExtractText();
    }

    /// <summary>The trailer entries an incremental update repeats; <see cref="EncryptEntry"/> null refers to the replaced object.</summary>
    internal sealed record Trailer(int Size, string Root, string? Info, string? Id, int EncryptNumber, long PreviousXref, string? EncryptEntry = null);

    internal static (PdfDictionary Encrypt, Trailer Trailer) ReadEncryption(byte[] pdf, PdfOpenOptions options)
    {
        using var doc = PdfDocument.Open(pdf, options);
        var trailer = doc.Trailer;
        static string Reference(PdfObject? o) => o is PdfReference r ? $"{r.ObjectNumber} {r.Generation} R" : throw new InvalidOperationException("no reference");
        var encryptReference = (PdfReference)trailer[PdfName.Encrypt]!;
        string text = Encoding.Latin1.GetString(pdf);
        int at = text.LastIndexOf("startxref", StringComparison.Ordinal);
        long previous = long.Parse(text[(at + 9)..].Trim().Split('\n')[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        var info = trailer[PdfName.Info] is PdfReference ? Reference(trailer[PdfName.Info]) : null;
        var record = new Trailer(trailer.GetInt(PdfName.Size), Reference(trailer[PdfName.Root]), info, Serialize(trailer[PdfName.ID]),
            encryptReference.ObjectNumber, previous);
        return (Clone(trailer.GetDictionary(PdfName.Encrypt)!), record);
    }

    /// <summary>The document with the encryption dictionary replaced by <paramref name="encrypt"/> in an incremental update.</summary>
    internal static byte[] WithEncryption(byte[] pdf, Trailer trailer, PdfObject encrypt)
    {
        var ms = new MemoryStream();
        ms.Write(pdf);
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        W("\n");
        long offset = ms.Position;
        var output = new PdfOutput(ms, ms.Position);
        new PdfObjectSerializer().WriteIndirect(output, trailer.EncryptNumber, 0, encrypt);
        long xref = ms.Position;
        W($"xref\n0 1\n0000000000 65535 f \n{trailer.EncryptNumber} 1\n{offset:D10} 00000 n \n");
        W($"trailer\n<< /Size {trailer.Size} /Root {trailer.Root} ");
        if (trailer.Info != null) W($"/Info {trailer.Info} ");
        W($"/Encrypt {trailer.EncryptEntry ?? $"{trailer.EncryptNumber} 0 R"} ");
        if (trailer.Id != null) W($"/ID {trailer.Id} ");
        W($"/Prev {trailer.PreviousXref} >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    private static string? Serialize(PdfObject? obj)
    {
        if (obj == null) return null;
        var ms = new MemoryStream();
        var output = new PdfOutput(ms);
        new PdfObjectSerializer().Write(obj, output);
        return Encoding.Latin1.GetString(ms.ToArray());
    }

    /// <summary>The value at <paramref name="path"/>; with <paramref name="create"/> missing dictionaries on the way are added.</summary>
    private static PdfObject? Navigate(PdfDictionary root, PdfName[] path, bool create)
    {
        PdfObject? current = root;
        foreach (var key in path)
        {
            if (current is not PdfDictionary d) return null;
            if (d[key] == null && create) d[key] = new PdfDictionary();
            current = d[key];
        }
        return current;
    }

    private static PdfStream StreamWith(PdfDictionary entries)
    {
        var stream = new PdfStream(Encoding.Latin1.GetBytes("BT ET"), compress: false);
        foreach (var (key, value) in entries) stream[key] = Clone(value);
        return stream;
    }

    private static PdfDictionary Clone(PdfDictionary d)
    {
        var copy = new PdfDictionary();
        foreach (var (key, value) in d) copy[key] = Clone(value);
        return copy;
    }

    private static PdfObject Clone(PdfObject o) => o switch
    {
        PdfDictionary d => Clone(d),
        PdfArray a => new PdfArray(a.Select(Clone)),
        _ => o,
    };
}
