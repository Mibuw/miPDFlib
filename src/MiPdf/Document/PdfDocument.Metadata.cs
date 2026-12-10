using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.PdfX;

namespace MiPdf;

public sealed partial class PdfDocument
{
    private PdfAConformance? _conformance;

    /// <summary>
    /// PDF/A conformance to produce. When set, saving adds XMP metadata with PDF/A identification,
    /// an sRGB output intent and synchronizes the document information. Use <see cref="PdfAChecker"/>
    /// to find content that violates the standard (e.g. non-embedded fonts). Level A (PDF/A-1a, -2a, -3a) enables
    /// tagging, like <see cref="UAConformance"/>, and saving tags the annotations that are not in the structure tree.
    /// </summary>
    public PdfAConformance? Conformance
    {
        get => _conformance;
        set
        {
            _conformance = value;
            if (value?.RequiresStructure() == true) EnableTagging();
        }
    }

    /// <summary>Custom XMP schemas written with the metadata when <see cref="Conformance"/> or PDF/UA is set (e.g. Factur-X).</summary>
    public IList<XmpExtensionSchema> XmpExtensions { get; } = new List<XmpExtensionSchema>();

    /// <summary>
    /// Reads the PDF/A identification (pdfaid:part / pdfaid:conformance) from the XMP metadata, or null if the
    /// document does not claim PDF/A conformance. Note: this is the claim of the document, not a validation.
    /// </summary>
    public PdfAIdentification? GetPdfAIdentification()
    {
        if (GetXmpMetadata() is not { } xmp) return null;
        var text = System.Text.Encoding.UTF8.GetString(xmp);
        string? Value(string property)
        {
            // element form <pdfaid:part>2</pdfaid:part> or attribute form pdfaid:part="2"
            var element = System.Text.RegularExpressions.Regex.Match(text, $@"<pdfaid:{property}>\s*([^<\s]+)\s*</pdfaid:{property}>");
            if (element.Success) return element.Groups[1].Value;
            var attribute = System.Text.RegularExpressions.Regex.Match(text, $@"pdfaid:{property}\s*=\s*[""']([^""']+)[""']");
            return attribute.Success ? attribute.Groups[1].Value : null;
        }
        if (!int.TryParse(Value("part"), out int part) || part is < 1 or > 4) return null;
        return new PdfAIdentification(part, Value("conformance")?.ToUpperInvariant() ?? "");
    }

    /// <summary>
    /// The standard that requires embedded fonts which the document is set to produce or claims to conform to (PDF/A,
    /// PDF/UA or PDF/X, e.g. "PDF/A-2b"), or null if there is none.
    /// </summary>
    internal string? StandardRequiringEmbeddedFonts()
    {
        if (Conformance is { } pdfA) return $"PDF/A-{pdfA.Part()}{pdfA.Level().ToLowerInvariant()}";
        if (GetPdfAIdentification() is { } identification) return identification.ToString();
        if (_uaConformance is { } ua) return ua == PdfUAConformance.PdfUA2 ? "PDF/UA-2" : "PDF/UA-1";
        if (GetXmpMetadata() is { } xmp
            && System.Text.RegularExpressions.Regex.Match(System.Text.Encoding.UTF8.GetString(xmp), @"pdfuaid:part(?:>\s*|\s*=\s*[""'])\s*(\d)") is { Success: true } part)
            return "PDF/UA-" + part.Groups[1].Value;
        if (XConformance is { } pdfX) return pdfX.VersionName();
        return GetPdfXVersion();
    }

    /// <summary>
    /// Throws if text is to be drawn with a standard font (not embedded) although the document requires embedded fonts
    /// (see <see cref="StandardRequiringEmbeddedFonts"/>): the document would no longer conform. <paramref name="setting"/>
    /// names the option that selects the font.
    /// </summary>
    internal void RequireEmbeddedFont(MiPdf.Fonts.PdfFont font, string setting)
    {
        if (font is not MiPdf.Fonts.PdfStandardFont || StandardRequiringEmbeddedFonts() is not { } standard) return;
        throw new PdfException($"The document is {standard}, which requires embedded fonts, but the standard font {font.Name} is not " +
            $"embedded: set {setting} to a font from a font file (PdfTrueTypeFont.FromFile).");
    }

    /// <summary>Returns the XMP metadata of the document, or null.</summary>
    public byte[]? GetXmpMetadata() => Catalog.GetStream(PdfName.Metadata)?.GetBytes();

    /// <summary>Sets (or with null removes) the XMP metadata stream.</summary>
    public void SetXmpMetadata(byte[]? xmp)
    {
        if (xmp == null)
        {
            Catalog.Remove(PdfName.Metadata);
            return;
        }
        var stream = new PdfStream(xmp, compress: false);
        stream[PdfName.Type] = PdfName.Metadata;
        stream[PdfName.Subtype] = PdfName.XML;
        if (Catalog[PdfName.Metadata] is PdfReference existing) ReplaceObject(existing, stream);
        else Catalog[PdfName.Metadata] = AddObject(stream);
    }

    /// <summary>Checks the document against basic PDF/A rules (see <see cref="PdfAChecker"/>).</summary>
    /// <remarks>
    /// If <see cref="Conformance"/> is set, the metadata and output intent written on saving are created first (and
    /// for level A the tags of the annotations).
    /// </remarks>
    public IReadOnlyList<string> CheckPdfA(PdfAConformance conformance)
    {
        if (Conformance != null && !IsEncrypted)
        {
            var options = new PdfSaveOptions();
            ApplyAccessibility(options);
            ApplyConformance(options);
        }
        return PdfAChecker.Check(this, conformance);
    }

    private const string ProducerName = "miPDFlib";

    /// <summary>Modification date and producer on saving (see <see cref="PdfSaveOptions.UpdateModificationDate"/>).</summary>
    private void UpdateDocumentInfo(PdfSaveOptions options)
    {
        bool producerChanged = false;
        if (options.UpdateProducer && IsOpenedFromFile)
        {
            var producer = Info.Producer;
            if (string.IsNullOrWhiteSpace(producer)) Info.Producer = ProducerName;
            else if (!producer.Contains(ProducerName, StringComparison.Ordinal)) Info.Producer = producer + "; modified with " + ProducerName;
            producerChanged = Info.Producer != producer;
        }
        if (options.UpdateModificationDate) Info.ModificationDate = DateTimeOffset.Now;
        // with PDF/A, PDF/UA, PDF/X or XMP extensions the XMP metadata is rewritten from the document information anyway
        if (Conformance != null || _uaConformance != null || XmpExtensions.Count > 0 || XConformance != null || GetXmpMetadata() is not { } xmp) return;
        // opened PDF/A documents: PDF/A-1 to -3 require the same values in both, PDF/A-4 keeps them in the XMP metadata only
        bool allProperties = GetPdfAIdentification() != null;
        if ((options.UpdateModificationDate || producerChanged || allProperties)
            && XmpMetadata.Update(xmp, Info, options.UpdateModificationDate, producerChanged, allProperties) is { } updated)
            SetXmpMetadata(updated);
    }

    private void ApplyConformance(PdfSaveOptions options)
    {
        if (Conformance == null && _uaConformance == null && XmpExtensions.Count == 0 && XConformance == null) return;
        if (XConformance is { } pdfx) CheckPdfXSettings(pdfx, options);
        if (Conformance is { } conformance)
        {
            if (IsEncrypted) throw new PdfException("PDF/A documents must not be encrypted.");
            if (_uaConformance is { } ua && (ua == PdfUAConformance.PdfUA2) != (conformance.Part() == 4))
                throw new PdfException(ua == PdfUAConformance.PdfUA2
                    ? "PDF/UA-2 is based on PDF 2.0 and can only be combined with PDF/A-4."
                    : "PDF/A-4 is based on PDF 2.0 and can only be combined with PDF/UA-2.");
            if (conformance.Part() == 1)
            {
                if (options.UseObjectStreams) throw new PdfException("PDF/A-1 does not allow object streams; set UseObjectStreams = false.");
                Version = "1.4";
            }
            else if (conformance.Part() == 4)
            {
                if (!options.Incremental) Version = "2.0";
            }
            else if (string.CompareOrdinal(Version, "1.7") != 0 && !options.Incremental) Version = "1.7";
        }
        else if (_uaConformance == PdfUAConformance.PdfUA2)
        {
            if (string.CompareOrdinal(Version, "2.0") < 0 && !options.Incremental) Version = "2.0";
        }
        else if (string.CompareOrdinal(Version, "1.7") < 0 && !options.Incremental) Version = "1.7";
        // PDF/X-1a and -3 are based on PDF 1.4, PDF/X-4 on PDF 1.6: also the highest version they allow in the header
        if (XConformance is { } x && !options.Incremental && string.CompareOrdinal(Version, x.PdfVersion()) > 0) Version = x.PdfVersion();

        if (options.UpdateModificationDate || Info.ModificationDate == null) Info.ModificationDate = DateTimeOffset.Now;
        Info.CreationDate ??= Info.ModificationDate;
        Info.Producer ??= "miPDFlib";
        string? documentId = null;
        if (XConformance is { } printing)
        {
            Info.Set(PdfName.Get("GTS_PDFXVersion"), printing.VersionName());
            Info.Trapped ??= false;
            documentId = (GetXmpMetadata() is { } previous ? XmpMetadata.ReadDocumentId(previous) : null) ?? "uuid:" + Guid.NewGuid().ToString("D");
        }
        // True or False is written as a name and repeated in the XMP metadata (PDF/A-1 requires both to agree);
        // Unknown and other values are removed
        if (Info.Trapped is { } trapped) Info.Trapped = trapped;
        else Info.Remove(PdfName.Trapped);
        SetXmpMetadata(XmpMetadata.Create(Info, Conformance, _uaConformance, Language, XmpExtensions, XConformance, documentId, trapped: true));
        ApplyOutputIntents();
    }
}
