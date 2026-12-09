using System.Text;
using MiPdf.Content;
using MiPdf.Objects;
using MiPdf.PdfA;

namespace MiPdf.PdfX;

/// <summary>
/// Basic PDF/X checks: identification and trapping state, output intent, page boxes, embedded fonts, colors that
/// match the printing condition, transparency and layers where the part does not allow them, annotations in the
/// printed area and forbidden features. Not a replacement for a preflight tool such as the one of Adobe Acrobat.
/// </summary>
public static class PdfXChecker
{
    /// <summary>
    /// Checks a document against the basic requirements of the given PDF/X part and returns a readable message per
    /// issue found (page numbers are 1-based); an empty list means no issue was found by these checks.
    /// </summary>
    public static IReadOnlyList<string> Check(PdfDocument document, PdfXConformance conformance)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<string>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        void Add(string issue)
        {
            if (reported.Add(issue)) issues.Add(issue);
        }

        var catalog = document.Catalog;
        var info = document.Info;
        bool x4 = conformance.IsPdfX4();
        string version = conformance.VersionName();
        if (document.IsEncrypted) Add("Encryption is not allowed.");

        // identification, title, dates and trapping state
        string? infoVersion = info.Get(PdfName.Get("GTS_PDFXVersion"));
        string xmp = document.GetXmpMetadata() is { } metadata ? Encoding.UTF8.GetString(metadata) : "";
        bool HasXmp(string property) => xmp.Contains($"<{property}>", StringComparison.Ordinal) || xmp.Contains($"{property}=", StringComparison.Ordinal);
        if (x4)
        {
            if (!HasXmp("pdfxid:GTS_PDFXVersion") || !xmp.Contains("PDF/X-4", StringComparison.Ordinal))
                Add("XMP metadata does not contain the PDF/X identification (pdfxid:GTS_PDFXVersion PDF/X-4).");
            if (infoVersion != null && infoVersion != version) Add($"Info /GTS_PDFXVersion is '{infoVersion}', not '{version}'.");
            foreach (var property in new[] { "dc:title", "xmp:CreateDate", "xmp:ModifyDate", "pdf:Trapped", "xmpMM:DocumentID", "xmpMM:VersionID" })
                if (!HasXmp(property)) Add($"XMP metadata does not contain {property}.");
        }
        else if (infoVersion != version)
            Add(infoVersion == null ? $"Info /GTS_PDFXVersion ({version}) is missing." : $"Info /GTS_PDFXVersion is '{infoVersion}', not '{version}'.");
        if (string.IsNullOrWhiteSpace(info.Title)) Add("Document title (Info /Title) is missing.");
        if (info.CreationDate == null) Add("Creation date (Info /CreationDate) is missing.");
        if (info.ModificationDate == null) Add("Modification date (Info /ModDate) is missing.");
        if (info.Trapped == null) Add("The trapping state (Info /Trapped True or False) is missing.");

        // output intent
        var intents = catalog.GetArray(PdfName.Get("OutputIntents"))?.Select(o => o.Resolve()).OfType<PdfDictionary>().ToList() ?? new List<PdfDictionary>();
        var intent = intents.FirstOrDefault(i => i.GetName(PdfName.S)?.Value == "GTS_PDFX");
        int components = 4;
        PdfStream? profile = null;
        if (intent == null) Add("Output intent for PDF/X (/S /GTS_PDFX) is missing.");
        else
        {
            if (string.IsNullOrWhiteSpace(intent.GetText(PdfName.Get("OutputConditionIdentifier"))))
                Add("The output intent has no /OutputConditionIdentifier.");
            profile = intent.GetStream(PdfName.Get("DestOutputProfile"));
            if (profile != null)
            {
                var header = profile.GetBytes();
                if (header.Length < 132 || Encoding.ASCII.GetString(header, 36, 4) != "acsp") Add("The output profile is not an ICC profile.");
                else
                {
                    components = Encoding.ASCII.GetString(header, 16, 4) switch { "GRAY" => 1, "RGB " => 3, _ => 4 };
                    if (Encoding.ASCII.GetString(header, 12, 4) != "prtr") Add("The output profile is not an ICC output profile (device class 'prtr').");
                    if (conformance == PdfXConformance.PdfX1A && Encoding.ASCII.GetString(header, 16, 4) != "CMYK")
                        Add("PDF/X-1a requires a CMYK printing condition.");
                }
            }
            else if (x4) Add("PDF/X-4 requires the output profile (/DestOutputProfile).");
            else if (string.IsNullOrWhiteSpace(intent.GetText(PdfName.Get("RegistryName"))))
                Add("An output intent without profile must name a printing condition of a registry (/RegistryName).");
            var profiles = intents.Select(i => i.Get(PdfName.Get("DestOutputProfile"))).Where(p => p != null).ToList();
            if (profiles.Select(p => p!.Resolve()).Distinct(ReferenceEqualityComparer.Instance).Count() > 1)
                Add("All output intents must use the same output profile.");
        }

        // pages: boxes and annotations
        for (int i = 0; i < document.PageCount; i++)
        {
            var page = document.GetPage(i + 1);
            string where = $"page {i + 1}";
            bool hasTrim = page.Dictionary.ContainsKey(PdfName.TrimBox), hasArt = page.Dictionary.ContainsKey(PdfName.ArtBox);
            if (!hasTrim && !hasArt) Add($"{where}: neither TrimBox nor ArtBox is set.");
            if (hasTrim && hasArt) Add($"{where}: TrimBox and ArtBox must not both be set.");
            var finished = hasTrim ? page.TrimBox : page.ArtBox;
            var bleed = page.BleedBox; // the CropBox if not set
            if (!Within(finished, bleed)) Add($"{where}: the {(hasTrim ? "TrimBox" : "ArtBox")} extends beyond the BleedBox.");
            if (!Within(bleed, page.CropBox) || !Within(page.CropBox, page.MediaBox)) Add($"{where}: the BleedBox or CropBox extends beyond the MediaBox.");
            if (!x4 && page.Dictionary.GetDictionary(PdfName.Get("Group"))?.GetName(PdfName.S)?.Value == "Transparency")
                Add($"{where}: transparency is not allowed in {version}.");
            foreach (var annotation in page.Annotations)
            {
                if (annotation.Subtype is "Popup") continue;
                var rect = annotation.Rect;
                if (rect.Width <= 0 && rect.Height <= 0) continue;
                // print marks may be in the bleed area, everything else must be outside of it
                var area = annotation.Subtype is "PrinterMark" or "TrapNet" ? finished : bleed;
                if (Overlaps(rect, area)) Add($"{where}: {annotation.Subtype} annotation inside the {(area.Equals(finished) ? "trimmed page" : "BleedBox")}.");
                if (annotation.Dictionary.GetDictionary(PdfName.Get("A"))?.GetName(PdfName.S)?.Value is "JavaScript" or "Launch")
                    Add($"{where}: forbidden action in annotation.");
            }
        }

        // content: colors, fonts, transparency, images, PostScript
        var fonts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var resourcesSeen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var content in DeviceColors.ContentStreams(document))
        {
            string where = content.Where;
            var kinds = DeviceColors.Of(content.Content, content.Resources);
            if (conformance == PdfXConformance.PdfX1A)
            {
                if ((kinds & ColorKinds.Rgb) != 0) Add($"{where}: RGB colors are not allowed in PDF/X-1a (use CMYK or spot colors).");
                if ((kinds & ColorKinds.Managed) != 0) Add($"{where}: ICC-based, calibrated and Lab colors are not allowed in PDF/X-1a.");
            }
            else
            {
                if ((kinds & ColorKinds.Rgb) != 0 && components != 3 && !DeviceColors.HasDefault(content.Resources, ColorKinds.Rgb))
                    Add($"{where}: RGB colors need an RGB printing condition or a DefaultRGB color space.");
                if ((kinds & ColorKinds.Gray) != 0 && components == 3 && !DeviceColors.HasDefault(content.Resources, ColorKinds.Gray))
                    Add($"{where}: gray colors need a gray or CMYK printing condition or a DefaultGray color space.");
                if ((kinds & ColorKinds.Managed) != 0 && profile == null)
                    Add($"{where}: ICC-based, calibrated and Lab colors require the output profile (/DestOutputProfile).");
            }
            if ((kinds & ColorKinds.Cmyk) != 0 && components != 4 && !DeviceColors.HasDefault(content.Resources, ColorKinds.Cmyk))
                Add($"{where}: CMYK colors need a CMYK printing condition or a DefaultCMYK color space.");
            if (ContentParser.Parse(content.Content).Any(op => op.Operator == "PS")) Add($"{where}: the PS operator is not allowed.");
            if (content.Resources is { } resources && resourcesSeen.Add(resources))
                CheckResources(resources, where, conformance, fonts, Add);
        }

        // document level
        if (catalog.GetDictionary(PdfName.Get("OCProperties")) is { } optionalContent)
        {
            if (!x4) Add($"Optional content (layers) is not allowed in {version}.");
            var configurations = new[] { optionalContent.GetDictionary(PdfName.Get("D")) }
                .Concat(optionalContent.GetArray(PdfName.Get("Configs"))?.Select(c => c.Resolve() as PdfDictionary) ?? Enumerable.Empty<PdfDictionary?>());
            foreach (var configuration in configurations.OfType<PdfDictionary>())
            {
                if (string.IsNullOrEmpty(configuration.GetText(PdfName.Name))) Add("Optional content configuration without /Name.");
                if (configuration.ContainsKey(PdfName.Get("AS"))) Add("Optional content configuration with /AS (automatic state changes).");
            }
        }
        if (catalog.GetDictionary(PdfName.Get("Names"))?.ContainsKey(PdfName.Get("JavaScript")) == true) Add("Document-level JavaScript is not allowed.");
        if (catalog.Get(PdfName.Get("OpenAction"))?.Resolve() is PdfDictionary open && open.GetName(PdfName.S)?.Value is "JavaScript" or "Launch")
            Add("Forbidden open action.");
        return issues;
    }

    private static void CheckResources(PdfDictionary resources, string where, PdfXConformance conformance, HashSet<PdfDictionary> fonts, Action<string> add)
    {
        bool x4 = conformance.IsPdfX4();
        string version = conformance.VersionName();
        if (resources.GetDictionary(PdfName.Font) is { } fontDictionary)
        {
            foreach (var (name, value) in fontDictionary)
                if (value.Resolve() is PdfDictionary font && fonts.Add(font) && !PdfAChecker.IsEmbedded(font))
                    add($"{where}: font {font.GetName(PdfName.BaseFont)?.Value ?? name.Value} is not embedded.");
        }
        if (resources.GetDictionary(PdfName.ExtGState) is { } states)
        {
            foreach (var (_, value) in states)
            {
                if (value.Resolve() is not PdfDictionary gs) continue;
                if (!x4 && (gs.GetDouble(PdfName.Get("ca"), 1) < 1 || gs.GetDouble(PdfName.Get("CA"), 1) < 1
                    || gs.Get(PdfName.SMask) is { } mask && mask.Resolve() is not PdfName { Value: "None" }
                    || gs.Get(PdfName.Get("BM"))?.Resolve() is PdfName { Value: not ("Normal" or "Compatible") }))
                    add($"{where}: transparency is not allowed in {version}.");
                if (gs.ContainsKey(PdfName.Get("TR")) || gs.Get(PdfName.Get("TR2"))?.Resolve() is { } tr2 && tr2 is not PdfName { Value: "Default" })
                    add($"{where}: transfer functions are not allowed.");
            }
        }
        if (resources.GetDictionary(PdfName.XObject) is { } xobjects)
        {
            foreach (var (_, value) in xobjects)
            {
                if (value.Resolve() is not PdfStream xobject) continue;
                var filters = xobject.GetFilters();
                if (filters.Any(f => f == PdfName.LZWDecode)) add($"{where}: LZW compression is not allowed.");
                string? subtype = xobject.GetName(PdfName.Subtype)?.Value;
                if (subtype == "PS") add($"{where}: PostScript XObjects are not allowed.");
                if (subtype != "Image" || x4) continue;
                if (filters.Any(f => f.Value is "JBIG2Decode" or "JPXDecode")) add($"{where}: JBIG2 and JPEG 2000 images require PDF/X-4.");
                if (xobject.ContainsKey(PdfName.SMask) || xobject.GetInt(PdfName.Get("SMaskInData")) != 0)
                    add($"{where}: image soft masks (transparency) are not allowed in {version}.");
            }
        }
    }

    private static bool Within(PdfRectangle inner, PdfRectangle outer) =>
        inner.Left >= outer.Left - 0.01 && inner.Bottom >= outer.Bottom - 0.01 && inner.Right <= outer.Right + 0.01 && inner.Top <= outer.Top + 0.01;

    private static bool Overlaps(PdfRectangle a, PdfRectangle b) =>
        a.Left < b.Right && a.Right > b.Left && a.Bottom < b.Top && a.Top > b.Bottom;
}
