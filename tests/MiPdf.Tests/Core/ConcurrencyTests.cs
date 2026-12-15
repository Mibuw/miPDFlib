using System.Security.Cryptography;
using System.Text;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.Rendering;
using MiPdf.Signatures;
using MiPdf.Tests.Signatures;

namespace MiPdf.Tests.Core;

/// <summary>
/// Separate documents used at the same time on many threads give the results they give one after the other: what they
/// share – fonts loaded once, the standard fonts, caches of the library – is safe to use in parallel. One document is
/// not thread-safe and is not used by several threads here.
/// </summary>
public sealed class ConcurrencyTests : IClassFixture<TestPki>
{
    private const int Runs = 24;

    private readonly TestPki _pki;

    public ConcurrencyTests(TestPki pki) => _pki = pki;

    private static readonly ParallelOptions Options = new() { MaxDegreeOfParallelism = Math.Max(4, Environment.ProcessorCount) };

    /// <summary>Three pages: standard fonts, an image and paths; an embedded font; a form field.</summary>
    private static byte[] CreateDocument()
    {
        var doc = PdfDocument.Create();
        var first = doc.AddPage();
        var pixels = Enumerable.Range(0, 16 * 16 * 3).Select(i => (byte)(i * 7)).ToArray();
        using (var c = first.GetCanvas())
        {
            c.DrawText("Standard fonts: Helvetica", PdfStandardFont.Helvetica, 14, 72, 740);
            c.DrawText("and Times Roman", PdfStandardFont.TimesRoman, 12, 72, 720);
            c.DrawRectangle(72, 600, 200, 80, stroke: PdfColor.Rgb(0, 0, 1), fill: PdfColor.Rgb(1, 0.8, 0.2));
            c.DrawImage(PdfImage.FromBytes(TestHelpers.CreatePng(16, 16, pixels, alpha: false)), 300, 600, 64, 64);
        }
        var second = doc.AddPage();
        using (var c = second.GetCanvas())
        {
            PdfFont font = TestHelpers.FindSystemFont() is { } path ? PdfTrueTypeFont.FromFile(path) : PdfStandardFont.Courier;
            c.DrawText("Embedded font: Wave AVATAR office – Grüße", font, 14, 72, 740);
        }
        var third = doc.AddPage();
        doc.GetOrCreateForm().AddTextField(third, "name", new PdfRectangle(72, 700, 300, 720), "Before");
        return doc.ToArray();
    }

    /// <summary>Reads, renders, fills and signs a document; the text of everything it found.</summary>
    private string Work(byte[] pdf)
    {
        var result = new StringBuilder();
        using (var doc = PdfDocument.Open(pdf))
        {
            for (int p = 1; p <= doc.PageCount; p++)
            {
                var page = doc.GetPage(p);
                result.Append(page.ExtractText()).Append(" | ");
                var image = PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 36 });
                result.Append(Convert.ToHexString(SHA256.HashData(image.Rgba))).Append(" | ");
            }
            doc.GetForm()!.SetValue("name", "After");
            using var filled = PdfDocument.Open(doc.ToArray());
            result.Append(filled.GetForm()!.GetValues()["name"]).Append(" | ").Append(filled.GetPage(3).ExtractText()).Append(" | ");
        }
        var signed = PdfSigner.Sign(pdf, _pki.Rsa, new PdfSignatureOptions { SigningTime = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero) });
        var validation = PdfSignatureValidator.Validate(signed).Single();
        return result.Append(validation.IsIntegrityValid).Append(validation.CoversWholeDocument).ToString();
    }

    [Fact]
    public void SeparateDocumentsGiveTheSameResultsInParallel()
    {
        var pdf = CreateDocument();
        var expected = Work(pdf);
        Assert.Contains("Standard fonts: Helvetica", expected);
        Assert.Contains("After", expected);

        var results = new string[Runs];
        Parallel.For(0, Runs, Options, i => results[i] = Work(pdf));

        Assert.All(results, r => Assert.Equal(expected, r));
    }

    [Fact]
    public void AFontLoadedOnceIsUsedByDocumentsInParallel()
    {
        if (TestHelpers.FindSystemFont() is not { } path) return;

        // every run writes a document with its own text: subsets, widths, kerning and shaping (Arabic, Hebrew) of the
        // shared font are used at the same time
        static string Create(PdfTrueTypeFont font, int i)
        {
            var doc = PdfDocument.Create();
            var page = doc.AddPage();
            using (var c = page.GetCanvas())
            {
                c.DrawText($"Document {i}: AVATAR Wave office {new string((char)('A' + i % 26), i % 5 + 1)}", font, 12, 72, 740);
                c.DrawText("مرحبا بالعالم – שלום עולם", font, 12, 72, 720);
            }
            using var saved = PdfDocument.Open(doc.ToArray());
            var rendered = PdfRenderer.Render(saved.GetPage(1), new PdfRenderOptions { Dpi = 36 });
            return saved.GetPage(1).ExtractText() + " | " + Convert.ToHexString(SHA256.HashData(rendered.Rgba));
        }

        var sequential = PdfTrueTypeFont.FromFile(path);
        var expected = Enumerable.Range(0, Runs).Select(i => Create(sequential, i)).ToArray();
        Assert.StartsWith("Document 3: AVATAR Wave office DDDD", expected[3]);

        var shared = PdfTrueTypeFont.FromFile(path); // a fresh font: the parallel runs fill its caches
        var results = new string[Runs];
        Parallel.For(0, Runs, Options, i => results[i] = Create(shared, i));

        Assert.Equal(expected, results);
    }
}
