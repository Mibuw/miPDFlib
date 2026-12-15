using System.Xml;
using System.Xml.Linq;
using MiPdf.PdfA;

namespace MiPdf.Invoicing;

/// <summary>Factur-X / ZUGFeRD 2.x profiles (conformance levels of the embedded CII invoice).</summary>
public enum FacturXProfile
{
    /// <summary>MINIMUM: only the document header data (not a valid invoice under EN 16931).</summary>
    Minimum,
    /// <summary>BASIC WL: header and totals without invoice lines (not a valid invoice under EN 16931).</summary>
    BasicWL,
    /// <summary>BASIC: a subset of EN 16931 including invoice lines.</summary>
    Basic,
    /// <summary>EN 16931 (COMFORT): the complete core invoice model of the European standard.</summary>
    EN16931,
    /// <summary>EXTENDED: EN 16931 plus additional data for more complex business processes.</summary>
    Extended,

    /// <summary>XRechnung (CII syntax) embedded as ZUGFeRD; file name "xrechnung.xml".</summary>
    XRechnung,
}

/// <summary>
/// Hybrid e-invoices according to Factur-X 1.0 / ZUGFeRD 2.x: a PDF/A-3 document with the structured invoice
/// (UN/CEFACT Cross Industry Invoice XML) as associated file and the Factur-X XMP metadata.
/// </summary>
/// <example>
/// <code>
/// using var pdf = PdfDocument.Create();
/// // ... render the human-readable invoice with embedded fonts ...
/// FacturX.Attach(pdf, File.ReadAllBytes("factur-x.xml"), FacturXProfile.EN16931);
/// pdf.Save("invoice.pdf");    // PDF/A-3b with factur-x.xml
/// </code>
/// </example>
public static partial class FacturX
{
    /// <summary>XMP namespace of the Factur-X extension schema.</summary>
    public const string NamespaceUri = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";

    private static readonly string[] KnownFileNames = { "factur-x.xml", "zugferd-invoice.xml", "ZUGFeRD-invoice.xml", "xrechnung.xml" };

    /// <summary>
    /// Embeds the invoice XML and prepares the document for PDF/A-3 (sets <see cref="PdfDocument.Conformance"/> to
    /// PDF/A-3b unless a PDF/A-3 level is already set). Fonts must be embedded for a valid PDF/A document.
    /// </summary>
    /// <param name="document">The visual invoice.</param>
    /// <param name="xml">The CII invoice XML (UTF-8).</param>
    /// <param name="profile">Profile of the XML.</param>
    /// <param name="fileName">Attachment name (default "factur-x.xml", or "xrechnung.xml" for <see cref="FacturXProfile.XRechnung"/>).</param>
    /// <exception cref="ArgumentException">The XML is not well-formed, or its guideline ID (BT-24) names a different profile.</exception>
    public static PdfAttachment Attach(PdfDocument document, byte[] xml, FacturXProfile profile, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(xml);
        var invoice = Parse(xml, nameof(xml));
        if (GuidelineId(invoice) is { } guideline && ProfileFromGuideline(guideline) is { } declared && declared != profile)
            throw new ArgumentException($"The XML declares the profile {ConformanceLevel(declared)} (guideline ID \"{guideline}\"), " +
                $"not {ConformanceLevel(profile)}.", nameof(profile));
        fileName ??= profile == FacturXProfile.XRechnung ? "xrechnung.xml" : "factur-x.xml";
        if (document.Conformance?.Part() != 3) document.Conformance = PdfAConformance.PdfA3B;

        foreach (var known in KnownFileNames) document.RemoveAttachment(known);
        var relationship = profile is FacturXProfile.Minimum or FacturXProfile.BasicWL ? AttachmentRelationship.Data : AttachmentRelationship.Alternative;
        var attachment = document.AddAttachment(fileName, xml, "text/xml", "Factur-X/ZUGFeRD invoice", relationship);

        for (int i = document.XmpExtensions.Count - 1; i >= 0; i--)
            if (document.XmpExtensions[i].NamespaceUri == NamespaceUri) document.XmpExtensions.RemoveAt(i);
        document.XmpExtensions.Add(new XmpExtensionSchema("fx", NamespaceUri, "Factur-X PDFA Extension Schema", new[]
        {
            new XmpProperty("DocumentFileName", fileName, "Text", "external", "The name of the embedded XML document"),
            new XmpProperty("DocumentType", "INVOICE", "Text", "external", "The type of the hybrid document in capital letters, e.g. INVOICE or ORDER"),
            new XmpProperty("Version", "1.0", "Text", "external", "The actual version of the standard applying to the embedded XML document"),
            new XmpProperty("ConformanceLevel", ConformanceLevel(profile), "Text", "external", "The conformance level of the embedded XML document"),
        }));
        return attachment;
    }

    /// <summary>The value of fx:ConformanceLevel for a profile.</summary>
    public static string ConformanceLevel(FacturXProfile profile) => profile switch
    {
        FacturXProfile.Minimum => "MINIMUM",
        FacturXProfile.BasicWL => "BASIC WL",
        FacturXProfile.Basic => "BASIC",
        FacturXProfile.EN16931 => "EN 16931",
        FacturXProfile.Extended => "EXTENDED",
        _ => "XRECHNUNG",
    };

    /// <summary>Returns the embedded invoice XML of a Factur-X/ZUGFeRD document, or null.</summary>
    public static byte[]? GetInvoiceXml(PdfDocument document)
    {
        foreach (var name in KnownFileNames)
            if (document.GetAttachment(name) is { } attachment) return attachment.GetData();
        return null;
    }

    /// <summary>
    /// Returns the profile declared in the XMP metadata (fx:ConformanceLevel), or null. Besides the namespace of
    /// Factur-X and ZUGFeRD 2.1 and later, the ones of ZUGFeRD 2.0 and 1.0 are read (the 1.0 level COMFORT gives
    /// <see cref="FacturXProfile.EN16931"/>), as an element or as an attribute. The profile the XML itself declares is
    /// <c>DetectProfile(GetInvoiceXml(document))</c>.
    /// </summary>
    public static FacturXProfile? GetProfile(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.GetXmpMetadata() is not { } xmp) return null;
        XDocument metadata;
        try
        {
            metadata = IO.XmlInput.LoadXDocument(xmp);
        }
        catch (XmlException)
        {
            return null;
        }
        foreach (var element in metadata.Descendants())
        {
            if (IsConformanceLevel(element.Name) && ProfileFromLevel(element.Value) is { } profile) return profile;
            foreach (var attribute in element.Attributes())
                if (IsConformanceLevel(attribute.Name) && ProfileFromLevel(attribute.Value) is { } declared) return declared;
        }
        return null;
    }

    /// <summary>XMP namespaces of the invoice data: Factur-X (also ZUGFeRD 2.1 and later), ZUGFeRD 2.0 and ZUGFeRD 1.0.</summary>
    private static readonly string[] XmpNamespaces =
        { NamespaceUri, "urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#", "urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#" };

    private static bool IsConformanceLevel(XName name) => name.LocalName == "ConformanceLevel" && XmpNamespaces.Contains(name.NamespaceName);

    /// <summary>Maps an fx:ConformanceLevel to a profile, ignoring case, spaces, hyphens and underscores ("BASIC WL", "EN16931").</summary>
    private static FacturXProfile? ProfileFromLevel(string level) =>
        new string(level.Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '_').ToArray()).ToUpperInvariant() switch
        {
            "MINIMUM" => FacturXProfile.Minimum,
            "BASICWL" => FacturXProfile.BasicWL,
            "BASIC" => FacturXProfile.Basic,
            "EN16931" or "COMFORT" => FacturXProfile.EN16931,
            "EXTENDED" => FacturXProfile.Extended,
            "XRECHNUNG" => FacturXProfile.XRechnung,
            _ => null,
        };

    /// <summary>
    /// Determines the profile from the guideline ID (BT-24) of a CII invoice, for example
    /// <c>urn:cen.eu:en16931:2017</c> → <see cref="FacturXProfile.EN16931"/>; of ZUGFeRD 1.0 too, whose profile COMFORT
    /// gives <see cref="FacturXProfile.EN16931"/>. Returns null if the ID is missing or unknown.
    /// </summary>
    /// <exception cref="ArgumentException">The XML is not well-formed.</exception>
    public static FacturXProfile? DetectProfile(byte[] xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return ProfileFromGuideline(GuidelineId(Parse(xml, nameof(xml))));
    }

    /// <summary>
    /// Maps Factur-X 1.0 / ZUGFeRD 2.x, ZUGFeRD 1.0 (urn:ferd:CrossIndustryDocument:invoice:1p0:comfort) and XRechnung
    /// guideline IDs to a profile.
    /// </summary>
    internal static FacturXProfile? ProfileFromGuideline(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        id = id.Trim();
        if (id.Contains("xrechnung", StringComparison.OrdinalIgnoreCase)) return FacturXProfile.XRechnung;
        if (id.EndsWith(":minimum", StringComparison.OrdinalIgnoreCase)) return FacturXProfile.Minimum;
        if (id.EndsWith(":basicwl", StringComparison.OrdinalIgnoreCase)) return FacturXProfile.BasicWL;
        if (id.EndsWith(":basic", StringComparison.OrdinalIgnoreCase)) return FacturXProfile.Basic;
        if (id.EndsWith(":comfort", StringComparison.OrdinalIgnoreCase)) return FacturXProfile.EN16931;
        if (id.EndsWith(":extended", StringComparison.OrdinalIgnoreCase)) return FacturXProfile.Extended;
        if (id == "urn:cen.eu:en16931:2017") return FacturXProfile.EN16931;
        return null;
    }

    private static string? GuidelineId(XDocument invoice) =>
        Element(invoice.Root, "ExchangedDocumentContext", "SpecifiedExchangedDocumentContext")
            ?.Elements().FirstOrDefault(e => e.Name.LocalName == "GuidelineSpecifiedDocumentContextParameter")
            ?.Elements().FirstOrDefault(e => e.Name.LocalName == "ID")?.Value.Trim();

    /// <summary>Child element by local name (CII and ZUGFeRD 1.0 use different namespaces and some different names).</summary>
    private static XElement? Element(XElement? parent, params string[] localNames) =>
        parent?.Elements().FirstOrDefault(e => localNames.Contains(e.Name.LocalName));

    /// <summary>Parses untrusted XML without DTDs or external resolution.</summary>
    private static XDocument Parse(byte[] xml, string paramName)
    {
        try
        {
            return IO.XmlInput.LoadXDocument(xml);
        }
        catch (XmlException ex)
        {
            throw new ArgumentException("The invoice is not well-formed XML: " + ex.Message, paramName, ex);
        }
    }
}
