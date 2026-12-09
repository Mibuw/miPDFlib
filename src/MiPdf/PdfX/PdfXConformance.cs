namespace MiPdf.PdfX;

/// <summary>PDF/X conformance levels (ISO 15930) for the exchange of print data.</summary>
public enum PdfXConformance
{
    /// <summary>
    /// PDF/X-1a:2003 (ISO 15930-4, PDF 1.4): CMYK and spot colors only, for a CMYK printing condition; no
    /// transparency.
    /// </summary>
    PdfX1A,

    /// <summary>
    /// PDF/X-3:2003 (ISO 15930-6, PDF 1.4): like PDF/X-1a, plus color-managed colors (ICC-based, sRGB through
    /// DefaultRGB) and gray or RGB printing conditions; no transparency.
    /// </summary>
    PdfX3,

    /// <summary>PDF/X-4 (ISO 15930-7:2010, PDF 1.6): color-managed colors, transparency and layers.</summary>
    PdfX4,
}

internal static class PdfXExtensions
{
    /// <summary>The value of GTS_PDFXVersion.</summary>
    public static string VersionName(this PdfXConformance c) => c switch
    {
        PdfXConformance.PdfX1A => "PDF/X-1a:2003",
        PdfXConformance.PdfX3 => "PDF/X-3:2003",
        _ => "PDF/X-4",
    };

    /// <summary>The PDF version the part is based on (also the highest one it allows in the header).</summary>
    public static string PdfVersion(this PdfXConformance c) => c == PdfXConformance.PdfX4 ? "1.6" : "1.4";

    /// <summary>True if transparency and the features of PDF 1.5 and 1.6 (layers, JPEG 2000, object streams) are allowed.</summary>
    public static bool IsPdfX4(this PdfXConformance c) => c == PdfXConformance.PdfX4;

    /// <summary>True if device-independent (ICC-based, calibrated, Lab) colors are allowed.</summary>
    public static bool AllowsManagedColors(this PdfXConformance c) => c != PdfXConformance.PdfX1A;

    /// <summary>Reads the conformance from a GTS_PDFXVersion value, or null for other parts or revisions.</summary>
    public static PdfXConformance? FromVersionName(string? name) => name?.Trim() switch
    {
        "PDF/X-1a:2003" => PdfXConformance.PdfX1A,
        "PDF/X-3:2003" => PdfXConformance.PdfX3,
        "PDF/X-4" => PdfXConformance.PdfX4,
        _ => null,
    };
}
