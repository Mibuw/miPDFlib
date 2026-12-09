using System.Text.RegularExpressions;
using MiPdf.Graphics;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.PdfX;

namespace MiPdf;

public sealed partial class PdfDocument
{
    private (PdfOutputIntent Intent, bool PdfX, bool PdfA, PdfArray Array)? _appliedOutputIntent;

    /// <summary>
    /// PDF/X conformance to produce (print data exchange, ISO 15930). Requires <see cref="OutputIntent"/>. Saving
    /// writes the identification (GTS_PDFXVersion), the trapping state (<see cref="PdfDocumentInfo.Trapped"/>, false
    /// if not set), the output intent, XMP metadata and a TrimBox for pages that have neither TrimBox nor ArtBox, and
    /// maps RGB colors to sRGB with DefaultRGB where the printing condition is not RGB (PDF/X-3 and PDF/X-4). Use
    /// <see cref="CheckPdfX"/> to find content that violates the standard (e.g. RGB colors in PDF/X-1a, transparency
    /// in PDF/X-1a and PDF/X-3, links on the page). Can be combined with PDF/A-1 to -3 and PDF/UA-1.
    /// </summary>
    public PdfXConformance? XConformance { get; set; }

    /// <summary>
    /// The printing condition the document is prepared for (output intent). Required for <see cref="XConformance"/>;
    /// with <see cref="Conformance"/> it replaces the built-in sRGB output intent (PDF/A and PDF/X then share it).
    /// Written only for PDF/A and PDF/X documents.
    /// </summary>
    public PdfOutputIntent? OutputIntent { get; set; }

    /// <summary>
    /// Reads the PDF/X identification (GTS_PDFXVersion, e.g. "PDF/X-4") from the document information or the XMP
    /// metadata, or null if the document does not claim PDF/X conformance. This is the claim, not a validation.
    /// </summary>
    public string? GetPdfXVersion()
    {
        if (Info.Get(PdfName.Get("GTS_PDFXVersion")) is { Length: > 0 } version) return version.Trim();
        if (GetXmpMetadata() is not { } xmp) return null;
        var match = Regex.Match(System.Text.Encoding.UTF8.GetString(xmp),
            @"GTS_PDFXVersion(?:>\s*([^<]+?)\s*<|\s*=\s*[""']([^""']+)[""'])");
        return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value) : null;
    }

    /// <summary>Checks the document against basic PDF/X rules (see <see cref="PdfXChecker"/>).</summary>
    /// <remarks>
    /// If <see cref="XConformance"/> is set, what saving writes (identification, output intent, page boxes, default
    /// color spaces) is applied first; a setting that saving would reject (e.g. no output intent) is reported first.
    /// </remarks>
    public IReadOnlyList<string> CheckPdfX(PdfXConformance conformance)
    {
        string? rejected = null;
        if (XConformance != null && !IsEncrypted)
        {
            try
            {
                var options = new PdfSaveOptions();
                ApplyAccessibility(options);
                ApplyConformance(options);
            }
            catch (PdfException e)
            {
                rejected = e.Message;
            }
        }
        var issues = PdfXChecker.Check(this, conformance);
        return rejected == null ? issues : issues.Prepend(rejected).ToList();
    }

    /// <summary>Rejects settings PDF/X does not allow before anything is changed.</summary>
    private void CheckPdfXSettings(PdfXConformance pdfx, PdfSaveOptions options)
    {
        string name = pdfx.VersionName();
        if (IsEncrypted) throw new PdfException("PDF/X documents must not be encrypted.");
        if (Conformance?.Part() == 4 || _uaConformance == PdfUAConformance.PdfUA2)
            throw new PdfException($"{name} is based on PDF {pdfx.PdfVersion()} and cannot be combined with PDF/A-4 or PDF/UA-2 (PDF 2.0).");
        if (!pdfx.IsPdfX4() && options.UseObjectStreams)
            throw new PdfException($"{name} (PDF 1.4) does not allow object streams; set UseObjectStreams = false.");
        if (OutputIntent is not { } intent)
        {
            if (FindOutputIntent("GTS_PDFX") == null)
                throw new PdfException($"{name} requires an output intent: set PdfDocument.OutputIntent to the printing condition (ICC profile and identifier).");
            return;
        }
        if (!intent.HasProfile && (pdfx != PdfXConformance.PdfX1A || Conformance != null))
            throw new PdfException(pdfx == PdfXConformance.PdfX1A
                ? "PDF/A requires the ICC profile of the output intent; a registered printing condition without profile is allowed for PDF/X-1a alone."
                : $"{name} requires the ICC profile of the printing condition; a registered printing condition without profile is allowed for PDF/X-1a only.");
        if (intent.HasProfile && intent.DeviceClass != "prtr")
            throw new PdfException($"PDF/X requires an ICC output profile (device class 'prtr'); this is a '{intent.DeviceClass.Trim()}' profile.");
        if (pdfx == PdfXConformance.PdfX1A && intent.Components != 4)
            throw new PdfException("PDF/X-1a requires a CMYK printing condition.");
    }

    private PdfDictionary? FindOutputIntent(string subtype) =>
        Catalog.GetArray(PdfName.Get("OutputIntents"))?.Select(o => o.Resolve()).OfType<PdfDictionary>()
            .FirstOrDefault(d => d.GetName(PdfName.S)?.Value == subtype);

    /// <summary>
    /// Writes the output intents of PDF/X and PDF/A (sharing one profile, as PDF/A requires), the built-in sRGB
    /// intent for PDF/A without <see cref="OutputIntent"/>, and maps device colors to the printing condition.
    /// </summary>
    private void ApplyOutputIntents()
    {
        bool pdfx = XConformance != null, pdfa = Conformance != null;
        if (!pdfx && !pdfa) return;
        if (OutputIntent is { } intent)
        {
            if (!intent.HasProfile && pdfa) throw new PdfException("PDF/A requires the ICC profile of the output intent.");
            if (_appliedOutputIntent is not { } applied || !ReferenceEquals(applied.Intent, intent) || applied.PdfX != pdfx
                || applied.PdfA != pdfa || !ReferenceEquals(Catalog.Get(PdfName.Get("OutputIntents")), applied.Array))
            {
                PdfReference? profile = null;
                if (intent.Profile is { } bytes)
                {
                    var icc = new PdfStream(bytes);
                    icc.Set(PdfName.N, intent.Components);
                    profile = AddObject(icc);
                }
                var array = new PdfArray();
                if (pdfx) array.Add(AddObject(OutputIntentDictionary("GTS_PDFX", intent, profile)));
                if (pdfa) array.Add(AddObject(OutputIntentDictionary("GTS_PDFA1", intent, profile)));
                Catalog[PdfName.Get("OutputIntents")] = array;
                _appliedOutputIntent = (intent, pdfx, pdfa, array);
            }
        }
        else if (pdfx && pdfa && FindOutputIntent("GTS_PDFA1") == null && FindOutputIntent("GTS_PDFX") is { } printing)
        {
            // an opened PDF/X document that becomes PDF/A: the same printing condition and profile
            var archive = (PdfDictionary)printing.Clone();
            archive[PdfName.S] = PdfName.Get("GTS_PDFA1");
            Catalog.GetArray(PdfName.Get("OutputIntents"))!.Add(AddObject(archive));
        }
        else if (pdfa && Catalog.GetArray(PdfName.Get("OutputIntents")) is not { Count: > 0 })
        {
            var icc = new PdfStream(SrgbProfile.Bytes);
            icc.Set(PdfName.N, 3);
            var srgb = new PdfDictionary(PdfName.Get("OutputIntent"));
            srgb[PdfName.S] = PdfName.Get("GTS_PDFA1");
            srgb.SetText(PdfName.Get("OutputConditionIdentifier"), "sRGB IEC61966-2.1");
            srgb.SetText(PdfName.Get("Info"), "sRGB IEC61966-2.1");
            srgb.SetText(PdfName.Get("RegistryName"), "http://www.color.org");
            srgb[PdfName.Get("DestOutputProfile")] = AddObject(icc);
            Catalog[PdfName.Get("OutputIntents")] = new PdfArray(AddObject(srgb));
        }

        var effective = FindOutputIntent(pdfx ? "GTS_PDFX" : "GTS_PDFA1");
        int components = effective?.GetStream(PdfName.Get("DestOutputProfile"))?.GetInt(PdfName.N) is int n and > 0 ? n : 4;
        ApplyDefaultColorSpaces(components);
        if (pdfx)
        {
            // the finished size of the page: the visible area unless the application says otherwise
            foreach (var page in Pages)
                if (!page.Dictionary.ContainsKey(PdfName.TrimBox) && !page.Dictionary.ContainsKey(PdfName.ArtBox)) page.TrimBox = page.CropBox;
        }
    }

    private static PdfDictionary OutputIntentDictionary(string subtype, PdfOutputIntent intent, PdfReference? profile)
    {
        var dictionary = new PdfDictionary(PdfName.Get("OutputIntent"));
        dictionary[PdfName.S] = PdfName.Get(subtype);
        dictionary.SetText(PdfName.Get("OutputConditionIdentifier"), intent.OutputConditionIdentifier);
        if (intent.OutputCondition != null) dictionary.SetText(PdfName.Get("OutputCondition"), intent.OutputCondition);
        if (intent.RegistryName != null) dictionary.SetText(PdfName.Get("RegistryName"), intent.RegistryName);
        dictionary.SetText(PdfName.Get("Info"), intent.Info ?? intent.OutputCondition ?? intent.OutputConditionIdentifier);
        if (profile != null) dictionary[PdfName.Get("DestOutputProfile")] = profile;
        return dictionary;
    }

    /// <summary>
    /// Device colors that do not match the printing condition are mapped with default color spaces, where the content
    /// uses them: RGB to sRGB for a gray or CMYK printing condition, and for PDF/X gray to a gray profile with the sRGB
    /// tone curve for an RGB printing condition. PDF/X-1a allows no ICC-based colors, so there the checker reports RGB
    /// content; CMYK content for another printing condition is reported as well.
    /// </summary>
    private void ApplyDefaultColorSpaces(int components)
    {
        if (XConformance == PdfXConformance.PdfX1A) return;
        bool rgb = components != 3;
        bool gray = components == 3 && XConformance != null; // PDF/A allows gray with any output intent
        if (!rgb && !gray) return;
        PdfReference? srgbProfile = null, grayProfile = null;
        PdfReference Profile(byte[] profile, int n)
        {
            var stream = new PdfStream(profile);
            stream.Set(PdfName.N, n);
            return AddObject(stream);
        }
        foreach (var content in DeviceColors.ContentStreams(this).ToList())
        {
            if (content.Resources is not { } resources) continue;
            var kinds = DeviceColors.Of(content.Content, resources);
            if (rgb && (kinds & ColorKinds.Rgb) != 0 && !DeviceColors.HasDefault(resources, ColorKinds.Rgb))
                ColorSpaces(resources)[DeviceColors.DefaultName(ColorKinds.Rgb)] =
                    new PdfArray(PdfName.Get("ICCBased"), srgbProfile ??= Profile(SrgbProfile.Bytes, 3));
            if (gray && (kinds & ColorKinds.Gray) != 0 && !DeviceColors.HasDefault(resources, ColorKinds.Gray))
                ColorSpaces(resources)[DeviceColors.DefaultName(ColorKinds.Gray)] =
                    new PdfArray(PdfName.Get("ICCBased"), grayProfile ??= Profile(SrgbProfile.GrayBytes, 1));
        }
    }

    private static PdfDictionary ColorSpaces(PdfDictionary resources)
    {
        if (resources.GetDictionary(PdfName.ColorSpace) is { } existing) return existing;
        var created = new PdfDictionary();
        resources[PdfName.ColorSpace] = created;
        return created;
    }
}
