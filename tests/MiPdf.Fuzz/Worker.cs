using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using MiPdf.Content;
using MiPdf.Invoicing;
using MiPdf.IO;
using MiPdf.PdfA;
using MiPdf.PostScript;
using MiPdf.Rendering;
using MiPdf.Signatures;
using MiPdf.Text;

namespace MiPdf.Fuzz;

/// <summary>
/// Runs the operations on the mutants of one worker. Every step is announced with "@ id operation" before it starts,
/// so that the runner knows where a crash or a hang happened; findings are printed as "! id KIND key | detail".
/// </summary>
internal static class Worker
{
    private const int SlowMilliseconds = 10_000;
    private const long ManyBytes = 3L << 30;
    private static readonly HashSet<string> Reported = new();
    private static long _id;
    private static bool _verbose;

    public static int Run(long first, long count, int stride, int offset, long resume)
    {
        var seeds = Seeds.List();
        int total = 0, opened = 0;
        for (long id = resume; id < first + count; id++)
        {
            if ((id - first) % stride != offset) continue;
            _id = id;
            Console.WriteLine($"@ {id} mutate");
            var mutant = Mutator.ForId(seeds, id, out string seed, out _);
            total++;
            if (Exercise(mutant, seed.EndsWith(".ps", StringComparison.Ordinal))) opened++;
            if (total == 50)
            {
                Console.WriteLine($"# stats {total} {opened}");
                total = opened = 0;
            }
        }
        Console.WriteLine($"# stats {total} {opened}");
        Console.WriteLine("# done");
        return 0;
    }

    public static void Repro(string file)
    {
        _verbose = true;
        var data = File.ReadAllBytes(file);
        Exercise(data, file.EndsWith(".ps", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".eps", StringComparison.OrdinalIgnoreCase) || data.AsSpan().StartsWith("%!"u8));
    }

    private static bool Exercise(byte[] data, bool postScript)
    {
        if (!postScript) return Operations(data);
        byte[]? pdf = null;
        Step("postscript", () =>
        {
            // the seeds need far fewer operations; more would only let a mutated loop count draw millions of lines, which
            // makes the converted pages larger but tests nothing new
            using var converted = PostScriptConverter.ToPdf(data, new PostScriptOptions
            {
                MaxOperations = 2_000_000, MaxMemory = 512L << 20, Timeout = TimeSpan.FromSeconds(20), IgnoreErrors = true,
            });
            pdf = converted.ToArray();
        });
        return pdf != null && Operations(pdf);
    }

    private static bool Step(string operation, Action action)
    {
        Console.WriteLine($"@ {_id} {operation}");
        var clock = Stopwatch.StartNew();
        long allocated = Allocated();
        bool ok = false;
        try
        {
            action();
            ok = true;
        }
        catch (PdfException ex)
        {
            if (_verbose) Console.WriteLine($"   PdfException: {ex.Message}");
        }
        catch (Exception ex)
        {
            var own = new StackTrace(ex, true).GetFrames()
                .FirstOrDefault(f => f.GetMethod()?.DeclaringType?.FullName?.StartsWith("MiPdf.", StringComparison.Ordinal) == true
                                     && f.GetMethod()?.DeclaringType?.Namespace != typeof(Worker).Namespace);
            string where = own?.GetMethod() is { DeclaringType: { } type } method
                ? $"{Clean(type.Name)}.{method.Name}:{own.GetFileLineNumber()}"
                : "?";
            Report("EXCEPTION", $"{operation} {ex.GetType().Name} {where}", Clean(ex.Message));
            if (_verbose) Console.WriteLine(ex);
        }
        long ms = clock.ElapsedMilliseconds, bytes = Allocated() - allocated;
        if (ms > SlowMilliseconds) Report("SLOW", operation, $"{ms} ms");
        if (bytes > ManyBytes) Report("MEMORY", operation, $"{bytes >> 20} MB allocated");
        if (_verbose) Console.WriteLine($"   {operation}: {(ok ? "ok" : "PdfException")}, {ms} ms, {bytes >> 20} MB");
        return ok;

        static string Clean(string s)
        {
            s = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            return s.Length > 120 ? s.Substring(0, 120) : s;
        }
    }

    /// <summary>The bytes allocated so far; 0 on Mono, which does not count them (MEMORY is then not reported).</summary>
    private static long Allocated()
    {
#if NETFRAMEWORK
        if (Type.GetType("Mono.Runtime") != null) return 0;
        AppDomain.MonitoringIsEnabled = true;
        return AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
#else
        return GC.GetTotalAllocatedBytes();
#endif
    }

    private static void Report(string kind, string key, string detail)
    {
        if (_verbose || Reported.Add(kind + key)) Console.WriteLine($"! {_id} {kind} {key} | {detail}");
    }

    /// <summary>All operations on a PDF; true if it could be opened.</summary>
    private static bool Operations(byte[] data)
    {
        PdfDocument? opened = null;
        if (!Step("open", () => opened = PdfDocument.Open(data)) || opened == null) return false;
        using var doc = opened;
        int pageCount = 0;
        Step("pagecount", () => pageCount = doc.PageCount);
        var pages = new List<PdfPage>();
        Step("pages", () =>
        {
            foreach (int n in new[] { 1, 2, pageCount }.Where(n => n >= 1 && n <= pageCount).Distinct()) pages.Add(doc.GetPage(n));
        });
        Step("info", () =>
        {
            _ = doc.Info; _ = doc.Version; _ = doc.GetXmpMetadata(); _ = doc.Language; _ = doc.IsTagged; _ = doc.Conformance;
            _ = doc.UAConformance; _ = doc.PageLabels; _ = doc.PageLayout; _ = doc.PageMode; _ = doc.ViewerPreferences;
            _ = doc.Permissions;
            if (pageCount > 0) _ = doc.GetPageLabel(1);
            foreach (var layer in doc.Layers) { _ = layer.Name; _ = layer.IsVisible; }
            foreach (var diagnostic in doc.Diagnostics) _ = diagnostic.ToString();
        });
        Step("outlines", () =>
        {
            if (!doc.HasOutlines) return;
            int seen = 0;
            void Walk(PdfOutline outline, int depth)
            {
                if (depth > 64 || ++seen > 5000) return;
                _ = outline.Title;
                foreach (var child in outline.Children) Walk(child, depth + 1);
            }
            Walk(doc.Outlines, 0);
        });
        Step("form", () =>
        {
            if (doc.GetForm() is not { } form) return;
            foreach (var field in form.Fields.Take(500)) { _ = field.FullName; _ = field.FieldType; _ = field.Flags; _ = field.ToString(); _ = field.Value; }
            _ = form.GetValues(); _ = form.ExportXfdf(); _ = form.ExportFdf(); _ = form.Xfa; _ = form.NeedAppearances;
        });
        Step("invoice", () => { _ = FacturX.GetInvoiceXml(doc); _ = FacturX.GetProfile(doc); _ = FacturX.CheckConsistency(doc); });
        Step("attachments", () =>
        {
            foreach (var a in doc.Attachments.Take(10))
            {
                _ = a.FileName; _ = a.SafeFileName; _ = a.MimeType; _ = a.Size; _ = a.Description; _ = a.ModificationDate;
                _ = a.Relationship; _ = a.GetData(); _ = a.ToString();
            }
        });
        Step("structure", () =>
        {
            if (!doc.IsTagged) return;
            var root = doc.StructureTree?.Root;
            _ = root?.Type; _ = root?.Title; _ = root?.ActualText; _ = root?.AlternateText; _ = root?.Language;
        });
        foreach (var page in pages)
        {
            Step("boxes", () => { _ = page.MediaBox; _ = page.CropBox; _ = page.Rotation; _ = page.Width; _ = page.Height; _ = page.Annotations.Count; });
            Step("text", () =>
            {
                _ = page.ExtractText();
                _ = page.ExtractText(new TextExtractionOptions { DetectColumns = false, IncludeAnnotations = true, IncludeHiddenLayers = false });
            });
            Step("visibletext", () => _ = page.ExtractText(new TextExtractionOptions { VisibleTextOnly = true }));
            Step("lines", () => _ = PdfTextExtractor.ExtractLines(page));
            Step("letters", () => _ = PdfTextExtractor.ExtractLetters(page));
            Step("find", () => { _ = page.FindText("the"); _ = page.FindText(new Regex(@"\d+[.,]\d\d")); });
            Step("layout", () =>
            {
                var layout = PdfLayoutAnalyzer.Analyze(page);
                var one = new[] { layout };
                _ = PdfLayoutExport.ToMarkdown(one); _ = PdfLayoutExport.ToHocr(one); _ = PdfLayoutExport.ToAlto(one); _ = PdfLayoutExport.ToPageXml(layout);
            });
            Step("paths", () =>
            {
                _ = PdfGraphicsExtractor.ExtractPaths(page, new PathExtractionOptions { IncludeAnnotations = true, IncludeClippingPaths = true });
                _ = PdfGraphicsExtractor.ExtractRules(page);
            });
            Step("images", () =>
            {
                foreach (var image in page.ExtractImages().Take(8)) { _ = image.ToPng(); _ = image.ToFile(out string _); }
            });
            Step("freespace", () => _ = page.FindFreeSpaces(50, 20));
            Step("render", () => _ = PdfRenderer.Render(page, new PdfRenderOptions { Dpi = 30, Timeout = TimeSpan.FromSeconds(20) }));
        }
        if (pageCount is > 0 and <= 12)
            Step("layoutdocument", () => _ = PdfLayoutExport.ToMarkdown(PdfLayoutAnalyzer.Analyze(doc)));
        Step("validate", () =>
        {
            foreach (var result in PdfSignatureValidator.Validate(doc, new SignatureValidationOptions
                     {
                         CheckCertificateChain = true, RevocationMode = X509RevocationMode.NoCheck,
                     }))
                _ = result.ToString();
        });
        Step("pdfa", () => { _ = doc.GetPdfAIdentification(); _ = doc.CheckPdfUA(); _ = doc.CheckPdfA(PdfAConformance.PdfA2B); });
        byte[]? saved = null;
        Step("save", () => saved = doc.ToArray());
        if (saved != null)
            Step("reopen", () =>
            {
                using var again = PdfDocument.Open(saved);
                if (again.PageCount > 0) _ = again.GetPage(1).ExtractText();
            });
        Step("incremental", () => { using var ms = new MemoryStream(); doc.Save(ms, new PdfSaveOptions { Incremental = true }); });
        // on a copy as it was opened: the steps below change the document
        Step("removehidden", () =>
        {
            using var copy = PdfDocument.Open(data);
            copy.RemoveHiddenInformation();
            using var again = PdfDocument.Open(copy.ToArray());
            _ = again.PageCount;
        });
        if (pages.Count > 0)
        {
            Step("import", () => { using var target = PdfDocument.Create(); target.ImportPage(pages[0]); _ = target.ToArray(); });
            Step("flatten", () => pages[0].FlattenAnnotations());
            Step("extractpages", () => { using var part = doc.ExtractPages(new[] { 1 }); _ = part.ToArray(); });
            Step("redact", () => { pages[0].Redact(new[] { new PdfRectangle(100, 100, 300, 400) }); _ = doc.ToArray(); });
            Step("redacttext", () => { doc.RedactText(new Regex("[0-9]{3,}")); _ = doc.ToArray(); });
        }
        Step("removeactivecontent", () => { doc.RemoveActiveContent(removeEmbeddedFiles: true); _ = doc.ToArray(); });
        return true;
    }
}
