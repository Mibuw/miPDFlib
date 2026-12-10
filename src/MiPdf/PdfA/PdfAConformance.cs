using System.Globalization;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MiPdf.Content;
using MiPdf.Objects;

namespace MiPdf.PdfA;

/// <summary>PDF/A conformance levels (ISO 19005).</summary>
public enum PdfAConformance
{
    /// <summary>PDF/A-1b (ISO 19005-1, PDF 1.4, no transparency).</summary>
    PdfA1B,

    /// <summary>PDF/A-2b (ISO 19005-2, PDF 1.7).</summary>
    PdfA2B,

    /// <summary>PDF/A-2u: like 2b, all text must be mappable to Unicode.</summary>
    PdfA2U,

    /// <summary>PDF/A-3b: like 2b, arbitrary embedded files allowed.</summary>
    PdfA3B,

    /// <summary>PDF/A-3u.</summary>
    PdfA3U,

    /// <summary>PDF/A-4 (ISO 19005-4, PDF 2.0): embedded files must be PDF/A files.</summary>
    PdfA4,

    /// <summary>PDF/A-4f: like PDF/A-4, arbitrary embedded files allowed (e.g. Factur-X/ZUGFeRD invoice data).</summary>
    PdfA4F,

    /// <summary>
    /// PDF/A-1a: like 1b, plus a complete logical structure (tagged PDF) and text mappable to Unicode. Setting it
    /// enables tagging (see <see cref="PdfDocument.EnableTagging"/>).
    /// </summary>
    PdfA1A,

    /// <summary>PDF/A-2a: like 2u, plus a complete logical structure (tagged PDF). Setting it enables tagging.</summary>
    PdfA2A,

    /// <summary>PDF/A-3a: like 3u, plus a complete logical structure (tagged PDF). Setting it enables tagging.</summary>
    PdfA3A,

    /// <summary>
    /// PDF/A-4e (engineering): like PDF/A-4, arbitrary embedded files allowed (not required), and 3D and RichMedia
    /// annotations (3D models in U3D or PRC).
    /// </summary>
    PdfA4E,
}

/// <summary>PDF/A identification read from a document (part 1-4, conformance level "A", "B", "U", "E", "F" or "").</summary>
public sealed record PdfAIdentification(int Part, string Conformance)
{
    /// <summary>
    /// The matching output level of miPDFlib, or null if there is none. Use it to keep the conformance when
    /// modifying a document.
    /// </summary>
    public PdfAConformance? ToConformance() => (Part, Conformance) switch
    {
        (1, "A") => PdfAConformance.PdfA1A,
        (1, "B") => PdfAConformance.PdfA1B,
        (2, "A") => PdfAConformance.PdfA2A,
        (2, "B") => PdfAConformance.PdfA2B,
        (2, "U") => PdfAConformance.PdfA2U,
        (3, "A") => PdfAConformance.PdfA3A,
        (3, "B") => PdfAConformance.PdfA3B,
        (3, "U") => PdfAConformance.PdfA3U,
        (4, "") => PdfAConformance.PdfA4,
        (4, "E") => PdfAConformance.PdfA4E,
        (4, "F") => PdfAConformance.PdfA4F,
        _ => null,
    };

    /// <summary>Returns the usual notation, e.g. "PDF/A-3b" (just "PDF/A-4" if the conformance level is empty).</summary>
    public override string ToString() => $"PDF/A-{Part}{Conformance.ToLowerInvariant()}";
}

internal static class PdfAExtensions
{
    public static int Part(this PdfAConformance c) => c switch
    {
        PdfAConformance.PdfA1A or PdfAConformance.PdfA1B => 1,
        PdfAConformance.PdfA2A or PdfAConformance.PdfA2B or PdfAConformance.PdfA2U => 2,
        PdfAConformance.PdfA3A or PdfAConformance.PdfA3B or PdfAConformance.PdfA3U => 3,
        _ => 4,
    };

    /// <summary>The pdfaid:conformance value; PDF/A-4 has none (or "F", "E").</summary>
    public static string Level(this PdfAConformance c) => c switch
    {
        PdfAConformance.PdfA1A or PdfAConformance.PdfA2A or PdfAConformance.PdfA3A => "A",
        PdfAConformance.PdfA2U or PdfAConformance.PdfA3U => "U",
        PdfAConformance.PdfA4 => "",
        PdfAConformance.PdfA4E => "E",
        PdfAConformance.PdfA4F => "F",
        _ => "B",
    };

    /// <summary>True if the level requires all text to be mappable to Unicode (levels A and U, and PDF/A-4).</summary>
    public static bool RequiresUnicode(this PdfAConformance c) => c.Level() is "A" or "U" || c.Part() == 4;

    /// <summary>True if the level requires a complete logical structure (level A).</summary>
    public static bool RequiresStructure(this PdfAConformance c) => c.Level() == "A";

    /// <summary>True if arbitrary embedded files are allowed (PDF/A-3, PDF/A-4f and PDF/A-4e).</summary>
    public static bool AllowsAnyAttachment(this PdfAConformance c) =>
        c.Part() == 3 || c is PdfAConformance.PdfA4F or PdfAConformance.PdfA4E;
}

/// <summary>A property of an <see cref="XmpExtensionSchema"/>.</summary>
/// <param name="Name">Property name (local name).</param>
/// <param name="Value">Property value.</param>
/// <param name="ValueType">XMP value type for the PDF/A schema description ("Text", "Integer", ...).</param>
/// <param name="Category">"external" (user visible) or "internal".</param>
/// <param name="Description">Description for the PDF/A schema description.</param>
public sealed record XmpProperty(string Name, string Value, string ValueType = "Text", string Category = "external", string Description = "");

/// <summary>
/// Custom XMP properties (e.g. Factur-X/ZUGFeRD). For PDF/A documents the schema is also declared in the
/// pdfaExtension block as required by ISO 19005.
/// </summary>
public sealed record XmpExtensionSchema(string Prefix, string NamespaceUri, string SchemaName, IReadOnlyList<XmpProperty> Properties);

/// <summary>Creates XMP metadata packets from the document information.</summary>
public static class XmpMetadata
{
    private static XmpExtensionSchema PdfUASchema(PdfUAConformance ua)
    {
        var part = new XmpProperty("part", ua == PdfUAConformance.PdfUA2 ? "2" : "1", "Integer", "internal", "Indicates, which part of ISO 14289 standard is followed");
        var properties = ua == PdfUAConformance.PdfUA2
            ? new[] { part, new XmpProperty("rev", "2024", "Integer", "internal", "Indicates the year of the ISO 14289 part that is followed") }
            : new[] { part };
        return new("pdfuaid", "http://www.aiim.org/pdfua/ns/id/", "PDF/UA Universal Accessibility Schema", properties);
    }

    /// <summary>The PDF/X identification schema of PDF/X-4 (declared as extension schema when combined with PDF/A-1 to -3).</summary>
    private static readonly XmpExtensionSchema PdfXSchema = new("pdfxid", "http://www.npes.org/pdfx/ns/id/", "PDF/X ID Schema",
        new[] { new XmpProperty("GTS_PDFXVersion", "PDF/X-4", "Text", "internal", "ID of PDF/X standard") });

    /// <summary>The declaration of pdf:Trapped for PDF/A-1 to -3 (the property itself is in the main description).</summary>
    private static readonly XmpExtensionSchema TrappedSchema = new("pdf", "http://ns.adobe.com/pdf/1.3/", "Adobe PDF Schema",
        new[] { new XmpProperty("Trapped", "", "Text", "internal", "Indication if the document has been modified to include trapping information") });

    /// <summary>Reads xmpMM:DocumentID from XMP metadata (kept when the metadata is written again), or null.</summary>
    internal static string? ReadDocumentId(byte[] xmp)
    {
        if (Parse(xmp) is not { } document) return null;
        XNamespace mm = "http://ns.adobe.com/xap/1.0/mm/";
        var value = document.Descendants(Rdf + "Description").Attributes(mm + "DocumentID").FirstOrDefault()?.Value
            ?? document.Descendants(mm + "DocumentID").FirstOrDefault()?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Builds an XMP packet with Dublin Core, XMP, PDF and (optionally) PDF/A identification properties.</summary>
    public static byte[] Create(PdfDocumentInfo info, PdfAConformance? conformance) => Create(info, conformance, null, null);

    /// <summary>Builds an XMP packet with Dublin Core, XMP, PDF and optional PDF/A and PDF/UA identification.</summary>
    public static byte[] Create(PdfDocumentInfo info, PdfAConformance? conformance, PdfUAConformance? ua, string? language) =>
        Create(info, conformance, ua, language, Array.Empty<XmpExtensionSchema>());

    /// <summary>Builds an XMP packet including custom extension schemas.</summary>
    public static byte[] Create(PdfDocumentInfo info, PdfAConformance? conformance, PdfUAConformance? ua, string? language,
        IEnumerable<XmpExtensionSchema> extensions) => Create(info, conformance, ua, language, extensions, null, null, trapped: false);

    /// <summary>
    /// Builds an XMP packet; with <paramref name="pdfx"/> also the PDF/X identification (PDF/X-4 only, the earlier
    /// parts identify themselves in the document information) and the media management properties that PDF/X-4
    /// requires; with <paramref name="trapped"/> pdf:Trapped from the document information.
    /// </summary>
    internal static byte[] Create(PdfDocumentInfo info, PdfAConformance? conformance, PdfUAConformance? ua, string? language,
        IEnumerable<XmpExtensionSchema> extensions, PdfX.PdfXConformance? pdfx, string? documentId, bool trapped)
    {
        // characters XML does not allow (a control character in a title) are replaced
        static string E(string s) => SecurityElement.Escape(Text.XmlText.Clean(s));
        static string D(DateTimeOffset d) => d.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        var schemas = extensions.ToList();
        if (pdfx == PdfX.PdfXConformance.PdfX4) schemas.Insert(0, PdfXSchema);
        if (ua is { } uaConformance) schemas.Insert(0, PdfUASchema(uaConformance));

        var sb = new StringBuilder();
        sb.Append("<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        sb.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" ")
          .Append("xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\"");
        if (pdfx != null) sb.Append(" xmlns:xmpMM=\"http://ns.adobe.com/xap/1.0/mm/\"");
        sb.Append(">\n");
        if (conformance is { } c)
        {
            sb.Append($"<pdfaid:part>{c.Part()}</pdfaid:part>\n");
            if (c.Part() == 4) sb.Append("<pdfaid:rev>2020</pdfaid:rev>\n");
            if (c.Level().Length > 0) sb.Append($"<pdfaid:conformance>{c.Level()}</pdfaid:conformance>\n");
        }
        sb.Append("<dc:format>application/pdf</dc:format>\n");
        if (language != null) sb.Append($"<dc:language><rdf:Bag><rdf:li>{E(language)}</rdf:li></rdf:Bag></dc:language>\n");
        if (info.Title is { } title) sb.Append($"<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">{E(title)}</rdf:li></rdf:Alt></dc:title>\n");
        if (info.Author is { } author) sb.Append($"<dc:creator><rdf:Seq><rdf:li>{E(author)}</rdf:li></rdf:Seq></dc:creator>\n");
        if (info.Subject is { } subject) sb.Append($"<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">{E(subject)}</rdf:li></rdf:Alt></dc:description>\n");
        if (info.Keywords is { } keywords) sb.Append($"<pdf:Keywords>{E(keywords)}</pdf:Keywords>\n");
        if (info.Producer is { } producer) sb.Append($"<pdf:Producer>{E(producer)}</pdf:Producer>\n");
        if (info.Creator is { } creator) sb.Append($"<xmp:CreatorTool>{E(creator)}</xmp:CreatorTool>\n");
        if (info.CreationDate is { } created) sb.Append($"<xmp:CreateDate>{D(created)}</xmp:CreateDate>\n");
        if (info.ModificationDate is { } modified)
            sb.Append($"<xmp:ModifyDate>{D(modified)}</xmp:ModifyDate>\n<xmp:MetadataDate>{D(modified)}</xmp:MetadataDate>\n");
        if (trapped && info.Trapped is { } isTrapped) sb.Append($"<pdf:Trapped>{(isTrapped ? "True" : "False")}</pdf:Trapped>\n");
        if (pdfx != null)
        {
            sb.Append($"<xmpMM:DocumentID>{E(documentId ?? "uuid:" + Guid.NewGuid().ToString("D"))}</xmpMM:DocumentID>\n")
              .Append("<xmpMM:VersionID>1</xmpMM:VersionID>\n<xmpMM:RenditionClass>default</xmpMM:RenditionClass>\n");
        }
        sb.Append("</rdf:Description>\n");

        foreach (var schema in schemas)
        {
            sb.Append($"<rdf:Description rdf:about=\"\" xmlns:{schema.Prefix}=\"{E(schema.NamespaceUri)}\">\n");
            foreach (var p in schema.Properties) sb.Append($"<{schema.Prefix}:{p.Name}>{E(p.Value)}</{schema.Prefix}:{p.Name}>\n");
            sb.Append("</rdf:Description>\n");
        }

        // pdf:Trapped is not one of the predefined properties of PDF/A-1 to -3: it is declared like an extension
        var declared = new List<XmpExtensionSchema>(schemas);
        if (trapped && info.Trapped != null) declared.Add(TrappedSchema);
        if (conformance is { } described && described.Part() < 4 && declared.Count > 0)
        {
            // PDF/A-1 to -3 require a schema description for properties outside their predefined schemas
            sb.Append("<rdf:Description rdf:about=\"\" xmlns:pdfaExtension=\"http://www.aiim.org/pdfa/ns/extension/\" ")
              .Append("xmlns:pdfaSchema=\"http://www.aiim.org/pdfa/ns/schema#\" xmlns:pdfaProperty=\"http://www.aiim.org/pdfa/ns/property#\">\n")
              .Append("<pdfaExtension:schemas><rdf:Bag>\n");
            foreach (var schema in declared)
            {
                sb.Append("<rdf:li rdf:parseType=\"Resource\">\n")
                  .Append($"<pdfaSchema:schema>{E(schema.SchemaName)}</pdfaSchema:schema>\n")
                  .Append($"<pdfaSchema:namespaceURI>{E(schema.NamespaceUri)}</pdfaSchema:namespaceURI>\n")
                  .Append($"<pdfaSchema:prefix>{schema.Prefix}</pdfaSchema:prefix>\n")
                  .Append("<pdfaSchema:property><rdf:Seq>\n");
                foreach (var p in schema.Properties)
                {
                    sb.Append("<rdf:li rdf:parseType=\"Resource\">\n")
                      .Append($"<pdfaProperty:name>{p.Name}</pdfaProperty:name>\n")
                      .Append($"<pdfaProperty:valueType>{p.ValueType}</pdfaProperty:valueType>\n")
                      .Append($"<pdfaProperty:category>{p.Category}</pdfaProperty:category>\n")
                      .Append($"<pdfaProperty:description>{E(p.Description)}</pdfaProperty:description>\n")
                      .Append("</rdf:li>\n");
                }
                sb.Append("</rdf:Seq></pdfaSchema:property>\n</rdf:li>\n");
            }
            sb.Append("</rdf:Bag></pdfaExtension:schemas>\n</rdf:Description>\n");
        }
        sb.Append("</rdf:RDF>\n</x:xmpmeta>\n");
        sb.Append(new string(' ', 2000)).Append("\n<?xpacket end=\"w\"?>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    private static XDocument? Parse(byte[] xmp)
    {
        try
        {
            return IO.XmlInput.LoadXDocument(xmp, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the document information properties (title, author, subject, keywords, creator, producer, dates) from XMP
    /// metadata as a document information dictionary; null if the packet cannot be parsed or has none of them.
    /// </summary>
    internal static PdfDictionary? ReadInfo(byte[] xmp)
    {
        if (Parse(xmp) is not { } document) return null;
        var descriptions = document.Descendants(Rdf + "Description").ToList();
        string? Value(XNamespace ns, string name)
        {
            if (descriptions.Attributes(ns + name).FirstOrDefault() is { } attribute) return attribute.Value;
            if (document.Descendants(ns + name).FirstOrDefault() is not { } element) return null;
            var items = element.Descendants(Rdf + "li").ToList();
            if (items.Count == 0) return element.Value.Trim();
            // language alternatives: the default language; sequences (dc:creator): all entries
            if (element.Element(Rdf + "Alt") != null)
                return (items.FirstOrDefault(li => li.Attribute(XNamespace.Xml + "lang")?.Value == "x-default") ?? items[0]).Value;
            return string.Join(", ", items.Select(li => li.Value));
        }

        var info = new PdfDictionary();
        void Text(PdfName key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) info.SetText(key, value);
        }
        void Date(PdfName key, string? value)
        {
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date))
                info.SetText(key, PdfDate.Format(date));
        }
        Text(PdfName.Title, Value(Dc, "title"));
        Text(PdfName.Author, Value(Dc, "creator"));
        Text(PdfName.Subject, Value(Dc, "description"));
        Text(PdfName.Keywords, Value(Pdf, "Keywords"));
        Text(PdfName.Creator, Value(Xmp, "CreatorTool"));
        Text(PdfName.Producer, Value(Pdf, "Producer"));
        Date(PdfName.CreationDate, Value(Xmp, "CreateDate"));
        Date(PdfName.ModDate, Value(Xmp, "ModifyDate"));
        if (Value(Pdf, "Trapped") is { } trapped && trapped is "True" or "False") info[PdfName.Trapped] = PdfName.Get(trapped);
        return info.Count > 0 ? info : null;
    }

    /// <summary>
    /// Updates xmp:ModifyDate, xmp:MetadataDate and/or pdf:Producer in existing XMP metadata from the document
    /// information, keeping everything else; with <paramref name="allProperties"/> also the title, author, subject,
    /// keywords, creator tool and creation date that differ. Returns null if the packet cannot be parsed or nothing
    /// changed (it is then left unchanged).
    /// </summary>
    internal static byte[]? Update(byte[] xmp, PdfDocumentInfo info, bool dates, bool producer, bool allProperties = false)
    {
        if (Parse(xmp) is not { } document) return null;
        var current = allProperties ? ReadInfo(xmp) ?? new PdfDictionary() : null;
        bool changed = false;
        var description = document.Descendants(Rdf + "Description").FirstOrDefault();
        if (description == null) return null;

        void Set(XNamespace ns, string prefix, string name, string value)
        {
            changed = true;
            value = Text.XmlText.Clean(value);
            var element = document.Descendants(ns + name).FirstOrDefault();
            if (element != null && !element.HasElements)
            {
                element.Value = value;
                return;
            }
            var attribute = document.Descendants(Rdf + "Description").Attributes(ns + name).FirstOrDefault();
            if (attribute != null)
            {
                attribute.Value = value;
                return;
            }
            if (element != null) return; // unexpected structured value: leave it alone
            if (description.GetPrefixOfNamespace(ns) == null) description.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
            description.Add(new XElement(ns + name, value));
        }

        if (dates && info.ModificationDate is { } modified)
        {
            string date = modified.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            Set(Xmp, "xmp", "ModifyDate", date);
            Set(Xmp, "xmp", "MetadataDate", date);
        }
        if (producer && info.Producer is { } text) Set(Pdf, "pdf", "Producer", text);

        // language alternatives (rdf:Alt, the x-default entry) and ordered lists (rdf:Seq, replaced by one entry)
        void SetList(XNamespace ns, string prefix, string name, string container, string value)
        {
            changed = true;
            value = Text.XmlText.Clean(value);
            foreach (var attribute in document.Descendants(Rdf + "Description").Attributes(ns + name).ToList()) attribute.Remove();
            var element = document.Descendants(ns + name).FirstOrDefault();
            if (element == null)
            {
                if (description.GetPrefixOfNamespace(ns) == null) description.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
                description.Add(element = new XElement(ns + name));
            }
            var list = element.Element(Rdf + container);
            if (list == null)
            {
                element.RemoveNodes();
                element.Add(list = new XElement(Rdf + container));
            }
            if (container == "Alt")
            {
                var item = list.Elements(Rdf + "li").FirstOrDefault(li => li.Attribute(XNamespace.Xml + "lang")?.Value == "x-default");
                if (item == null) list.AddFirst(item = new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default")));
                item.Value = value;
            }
            else
            {
                list.RemoveNodes();
                list.Add(new XElement(Rdf + "li", value));
            }
        }

        if (current != null)
        {
            bool Changed(PdfName key, string? value) => value != null && current.GetText(key) != value;
            if (Changed(PdfName.Title, info.Title)) SetList(Dc, "dc", "title", "Alt", info.Title!);
            if (Changed(PdfName.Author, info.Author)) SetList(Dc, "dc", "creator", "Seq", info.Author!);
            if (Changed(PdfName.Subject, info.Subject)) SetList(Dc, "dc", "description", "Alt", info.Subject!);
            if (Changed(PdfName.Keywords, info.Keywords)) Set(Pdf, "pdf", "Keywords", info.Keywords!);
            if (Changed(PdfName.Creator, info.Creator)) Set(Xmp, "xmp", "CreatorTool", info.Creator!);
            if (info.CreationDate is { } created && PdfDate.Parse(current.GetText(PdfName.CreationDate)) != created)
                Set(Xmp, "xmp", "CreateDate", created.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));
        }
        return changed ? Serialize(document) : null;
    }

    private static byte[] Serialize(XDocument document)
    {
        using var output = new MemoryStream();
        var writerSettings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = document.Declaration == null };
        using (var writer = XmlWriter.Create(output, writerSettings)) document.Save(writer);
        return output.ToArray();
    }

    /// <summary>The namespaces of the identification of standards (PDF/A, PDF/UA, PDF/X) and of the PDF/A extension schemas.</summary>
    private static readonly HashSet<string> IdentificationNamespaces = new(StringComparer.Ordinal)
    {
        "http://www.aiim.org/pdfa/ns/id/", "http://www.aiim.org/pdfua/ns/id/", "http://www.npes.org/pdfx/ns/id/",
        "http://www.aiim.org/pdfa/ns/extension/", "http://www.aiim.org/pdfa/ns/schema#", "http://www.aiim.org/pdfa/ns/property#",
        "http://www.aiim.org/pdfa/ns/type#", "http://www.aiim.org/pdfa/ns/field#",
    };

    private static readonly System.Text.RegularExpressions.Regex XmpDate = new(
        @"^\s*\d{4}(-\d{2}(-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})?)?)?)?\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Replaces text in the values of XMP metadata – the text of elements, the values of attributes and comments –
    /// with <paramref name="replace"/>; a date that would change is removed with its property instead (a changed date
    /// is no longer one), and the identification of standards and the PDF/A extension schemas stay. Returns the
    /// changed packet and the number of values changed or removed; null if nothing changed; <paramref name="parsed"/>
    /// is false if the packet cannot be parsed.
    /// </summary>
    internal static byte[]? ReplaceText(byte[] xmp, Func<string, string> replace, out int changed, out bool parsed)
    {
        changed = 0;
        parsed = false;
        if (Parse(xmp) is not { } document) return null;
        parsed = true;
        int count = 0;
        string? Replaced(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var result = replace(value);
            return result == value ? null : Text.XmlText.Clean(result);
        }
        static bool Identification(XElement element) =>
            element.AncestorsAndSelf().Any(e => IdentificationNamespaces.Contains(e.Name.NamespaceName));
        foreach (var node in document.DescendantNodes().ToList())
        {
            switch (node)
            {
                case XText text when text.Parent is { } owner && !Identification(owner) && Replaced(text.Value) is { } value:
                    if (XmpDate.IsMatch(text.Value)) owner.Remove();
                    else text.Value = value;
                    count++;
                    break;
                case XComment comment when Replaced(comment.Value) is { } value:
                    comment.Value = value.Replace("--", "- -", StringComparison.Ordinal);
                    count++;
                    break;
                case XElement element when !Identification(element):
                    foreach (var attribute in element.Attributes().ToList())
                        if (!attribute.IsNamespaceDeclaration && Replaced(attribute.Value) is { } value)
                        {
                            if (XmpDate.IsMatch(attribute.Value)) attribute.Remove();
                            else attribute.Value = value;
                            count++;
                        }
                    break;
            }
        }
        changed = count;
        return count > 0 ? Serialize(document) : null;
    }

    /// <summary>
    /// Keeps only the properties for which <paramref name="keep"/> is true (elements and attributes of the
    /// <c>rdf:Description</c> elements), with the descriptions of the extension schemas still used, and removes
    /// comments. Returns the changed packet, null if nothing changed;
    /// <paramref name="parsed"/> is false if the packet cannot be parsed.
    /// </summary>
    internal static byte[]? KeepOnly(byte[] xmp, Func<XName, bool> keep, out bool parsed)
    {
        parsed = false;
        if (Parse(xmp) is not { } document) return null;
        parsed = true;
        bool changed = false;
        foreach (var comment in document.DescendantNodes().OfType<XComment>().ToList())
        {
            comment.Remove();
            changed = true;
        }
        foreach (var description in document.Descendants(Rdf + "Description").ToList())
        {
            if (description.Parent?.Name != Rdf + "RDF") continue; // a structured value inside a property
            foreach (var attribute in description.Attributes().ToList())
                if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace != Rdf && !keep(attribute.Name))
                {
                    attribute.Remove();
                    changed = true;
                }
            foreach (var element in description.Elements().ToList())
                if (!keep(element.Name))
                {
                    element.Remove();
                    changed = true;
                }
        }
        if (!changed) return null;

        // the descriptions of extension schemas (PDF/A-1 to -3) whose properties are all gone
        var descriptions = document.Descendants(Rdf + "Description").Where(d => d.Parent?.Name == Rdf + "RDF").ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var description in descriptions)
        {
            foreach (var element in description.Elements()) used.Add(element.Name.NamespaceName);
            foreach (var attribute in description.Attributes()) if (!attribute.IsNamespaceDeclaration) used.Add(attribute.Name.NamespaceName);
        }
        XNamespace schema = "http://www.aiim.org/pdfa/ns/schema#", extension = "http://www.aiim.org/pdfa/ns/extension/";
        foreach (var uri in document.Descendants(schema + "namespaceURI").ToList())
            if (!used.Contains(uri.Value.Trim()) && uri.Parent is { } item && item.Name == Rdf + "li") item.Remove();
        foreach (var schemas in document.Descendants(extension + "schemas").ToList())
            if (!schemas.Descendants(Rdf + "li").Any()) schemas.Remove();
        // and the declarations of namespaces no longer used
        foreach (var description in descriptions)
        {
            var namespaces = new HashSet<string>(description.DescendantsAndSelf().Select(e => e.Name.NamespaceName)
                .Concat(description.DescendantsAndSelf().Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.NamespaceName)), StringComparer.Ordinal);
            foreach (var declaration in description.Attributes().Where(a => a.IsNamespaceDeclaration).ToList())
                if (!namespaces.Contains(declaration.Value)) declaration.Remove();
        }
        return Serialize(document);
    }

    /// <summary>Removes the conformance level of the PDF/A identification (<c>pdfaid:conformance</c>); null if it has none.</summary>
    internal static byte[]? RemoveConformanceLevel(byte[] xmp)
    {
        if (Parse(xmp) is not { } document) return null;
        XNamespace pdfaid = "http://www.aiim.org/pdfa/ns/id/";
        var elements = document.Descendants(pdfaid + "conformance").ToList();
        var attributes = document.Descendants(Rdf + "Description").Attributes(pdfaid + "conformance").ToList();
        if (elements.Count == 0 && attributes.Count == 0) return null;
        foreach (var element in elements) element.Remove();
        foreach (var attribute in attributes) attribute.Remove();
        return Serialize(document);
    }

    /// <summary>
    /// Removes the thumbnail images (<c>xmp:Thumbnails</c>), which show the page as it was; null if there are none
    /// or the packet cannot be parsed.
    /// </summary>
    internal static byte[]? RemoveThumbnails(byte[] xmp)
    {
        if (Parse(xmp) is not { } document) return null;
        var thumbnails = document.Descendants(Xmp + "Thumbnails").ToList();
        if (thumbnails.Count == 0) return null;
        foreach (var element in thumbnails) element.Remove();
        return Serialize(document);
    }
}

/// <summary>
/// Basic PDF/A checks (fonts embedded, no encryption, annotation appearances, transparency for PDF/A-1,
/// device color spaces, forbidden actions/filters). Not a replacement for a full validator such as veraPDF.
/// </summary>
public static class PdfAChecker
{
    /// <summary>
    /// Checks a document against the basic requirements of the given conformance level and returns a readable
    /// message per issue found (page numbers are 1-based); an empty list means no issue was found by these checks.
    /// </summary>
    public static IReadOnlyList<string> Check(PdfDocument document, PdfAConformance conformance)
    {
        var issues = new List<string>();
        if (document.IsEncrypted) issues.Add("Encryption is not allowed.");
        var visitedFonts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var visitedResources = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        bool cmykIntent = document.Catalog.GetArray(PdfName.Get("OutputIntents"))?.GetDictionary(0)
            ?.GetStream(PdfName.Get("DestOutputProfile"))?.GetInt(PdfName.N) == 4;
        for (int i = 0; i < document.PageCount; i++)
        {
            var page = document.GetPage(i + 1);
            string where = $"page {i + 1}";
            if (page.GetInheritable(PdfName.Resources) is PdfDictionary res)
                CheckResources(res, where, conformance, cmykIntent, issues, visitedFonts, visitedResources);
            CheckContent(page.GetContentBytes(), where, cmykIntent, issues);
            foreach (var annot in page.Annotations)
            {
                var subtype = annot.Subtype;
                var rect = annot.Rect;
                // PDF/A-1 requires an appearance for every form field (6.9), an invisible signature too
                bool needsAp = subtype is not ("Popup" or "Link") && rect.Width > 0 && rect.Height > 0
                    || subtype == "Widget" && conformance.Part() == 1;
                if (needsAp && annot.Dictionary.GetDictionary(PdfName.AP)?.ContainsKey(PdfName.N) != true)
                    issues.Add($"{where}: {subtype} annotation without appearance stream.");
                int flags = annot.Dictionary.GetInt(PdfName.F);
                if (subtype != "Popup" && (flags & 4) == 0) issues.Add($"{where}: {subtype} annotation without print flag.");
                if ((flags & (1 | 2 | 32)) != 0) issues.Add($"{where}: {subtype} annotation is invisible, hidden or noview.");
                if (subtype == "FileAttachment" && !conformance.AllowsAnyAttachment())
                    issues.Add($"{where}: file attachment annotations require PDF/A-3, PDF/A-4f or PDF/A-4e.");
                if (subtype is "Sound" or "Movie" or "Screen")
                    issues.Add($"{where}: {subtype} annotations are not allowed.");
                if (subtype is "3D" or "RichMedia" && conformance != PdfAConformance.PdfA4E)
                    issues.Add($"{where}: {subtype} annotations require PDF/A-4e.");
                if (annot.Dictionary.GetDictionary(PdfName.Get("A"))?.GetName(PdfName.S)?.Value is "JavaScript" or "Launch")
                    issues.Add($"{where}: forbidden action in annotation.");
                if (annot.Dictionary.GetDictionary(PdfName.AP)?.Get(PdfName.N) is PdfStream ap && ap.GetDictionary(PdfName.Resources) is { } apRes)
                    CheckResources(apRes, where + " annotation", conformance, cmykIntent, issues, visitedFonts, visitedResources);
            }
        }
        if (document.Catalog.GetDictionary(PdfName.Get("OCProperties")) is { } optionalContent)
        {
            if (conformance.Part() == 1) issues.Add("Optional content (layers) is not allowed in PDF/A-1.");
            var configurations = new[] { optionalContent.GetDictionary(PdfName.Get("D")) }
                .Concat(optionalContent.GetArray(PdfName.Get("Configs"))?.Select(c => c.Resolve() as PdfDictionary) ?? Enumerable.Empty<PdfDictionary?>());
            foreach (var configuration in configurations.OfType<PdfDictionary>())
            {
                if (string.IsNullOrEmpty(configuration.GetText(PdfName.Name))) issues.Add("Optional content configuration without /Name.");
                if (configuration.ContainsKey(PdfName.Get("AS"))) issues.Add("Optional content configuration with /AS (automatic state changes).");
            }
        }
        var names = document.Catalog.GetDictionary(PdfName.Get("Names"));
        if (names?.ContainsKey(PdfName.Get("JavaScript")) == true) issues.Add("Document-level JavaScript is not allowed.");
        if (conformance.Part() is 2 or 4 && !conformance.AllowsAnyAttachment() && names?.ContainsKey(PdfName.Get("EmbeddedFiles")) == true)
            issues.Add($"PDF/A-{conformance.Part()} allows only embedded PDF/A files (embedded files found; use PDF/A-3 or PDF/A-4f).");
        if (conformance == PdfAConformance.PdfA4F && names?.ContainsKey(PdfName.Get("EmbeddedFiles")) != true)
            issues.Add("PDF/A-4f requires at least one embedded file (use PDF/A-4 for documents without attachments).");
        if (conformance.AllowsAnyAttachment())
        {
            var associated = document.Catalog.GetArray(PdfName.Get("AF"))?.Select(o => o.Resolve()).ToList() ?? new List<PdfObject>();
            foreach (var attachment in document.Attachments)
            {
                if (attachment.FileSpec.GetName(PdfName.Get("AFRelationship")) == null)
                    issues.Add($"Embedded file '{attachment.FileName}' has no /AFRelationship.");
                if (attachment.MimeType == null) issues.Add($"Embedded file '{attachment.FileName}' has no MIME type (/Subtype).");
                if (attachment.ModificationDate == null) issues.Add($"Embedded file '{attachment.FileName}' has no /ModDate.");
                if (!associated.Any(o => ReferenceEquals(o, attachment.FileSpec)))
                    issues.Add($"Embedded file '{attachment.FileName}' is not an associated file (/AF).");
            }
        }
        if (document.Catalog.GetStream(PdfName.Metadata) == null) issues.Add("XMP metadata is missing.");
        if (document.Catalog.GetArray(PdfName.Get("OutputIntents")) is not { Count: > 0 }) issues.Add("Output intent is missing.");
        if (conformance.RequiresStructure()) Tagging.PdfUAChecker.CheckLogicalStructure(document, issues);
        return issues;
    }

    /// <summary>
    /// Checks the resources and those of the form XObjects they use, however deeply nested (walked with a stack of
    /// their own, not by recursion).
    /// </summary>
    private static void CheckResources(PdfDictionary resources, string where, PdfAConformance conformance, bool cmykIntent, List<string> issues,
        HashSet<PdfDictionary> fonts, HashSet<PdfDictionary> visited)
    {
        var pending = new Stack<PdfDictionary>();
        pending.Push(resources);
        while (pending.Count > 0) CheckResourcesOf(pending.Pop(), where, conformance, cmykIntent, issues, fonts, visited, pending);
    }

    private static void CheckResourcesOf(PdfDictionary resources, string where, PdfAConformance conformance, bool cmykIntent, List<string> issues,
        HashSet<PdfDictionary> fonts, HashSet<PdfDictionary> visited, Stack<PdfDictionary> pending)
    {
        if (!visited.Add(resources)) return;
        if (resources.GetDictionary(PdfName.Font) is { } fontDict)
        {
            foreach (var (name, value) in fontDict)
            {
                if (value.Resolve() is not PdfDictionary font || !fonts.Add(font)) continue;
                if (!IsEmbedded(font)) issues.Add($"{where}: font {font.GetName(PdfName.BaseFont)?.Value ?? name.Value} is not embedded.");
                if (conformance.RequiresUnicode() && font.GetName(PdfName.Subtype)?.Value is "Type0" && !font.ContainsKey(PdfName.ToUnicode))
                    issues.Add($"{where}: font {font.GetName(PdfName.BaseFont)?.Value} has no ToUnicode map (required for level U and PDF/A-4).");
            }
        }
        if (conformance.Part() == 1 && resources.GetDictionary(PdfName.ExtGState) is { } gsDict)
        {
            foreach (var (_, value) in gsDict)
            {
                if (value.Resolve() is not PdfDictionary gs) continue;
                if (gs.GetDouble(PdfName.Get("ca"), 1) < 1 || gs.GetDouble(PdfName.Get("CA"), 1) < 1 ||
                    (gs.Get(PdfName.SMask) is { } sm && sm is not PdfName { Value: "None" }))
                    issues.Add($"{where}: transparency is not allowed in PDF/A-1.");
            }
        }
        if (resources.GetDictionary(PdfName.XObject) is { } xobjects)
        {
            foreach (var (_, value) in xobjects)
            {
                if (value.Resolve() is not PdfStream x) continue;
                if (x.GetFilters().Any(f => f == PdfName.LZWDecode)) issues.Add($"{where}: LZW compression is not allowed.");
                if (x.GetName(PdfName.Subtype) == PdfName.Image)
                {
                    if (conformance.Part() == 1 && x.ContainsKey(PdfName.SMask)) issues.Add($"{where}: image soft masks are not allowed in PDF/A-1.");
                    if (!cmykIntent && x.GetName(PdfName.ColorSpace) == PdfName.DeviceCMYK && !DeviceColorsDefault(resources)) issues.Add($"{where}: DeviceCMYK image requires a CMYK output intent or DefaultCMYK.");
                }
                else if (x.GetDictionary(PdfName.Resources) is { } inner)
                    pending.Push(inner);
            }
        }
    }

    private static bool DeviceColorsDefault(PdfDictionary resources) =>
        resources.GetDictionary(PdfName.ColorSpace)?.ContainsKey(PdfName.Get("DefaultCMYK")) == true;

    internal static bool IsEmbedded(PdfDictionary font)
    {
        var subtype = font.GetName(PdfName.Subtype)?.Value;
        if (subtype == "Type3") return true;
        if (subtype == "Type0") font = font.GetArray(PdfName.DescendantFonts)?.GetDictionary(0) ?? font;
        var descriptor = font.GetDictionary(PdfName.FontDescriptor);
        return descriptor != null && (descriptor.ContainsKey(PdfName.FontFile) || descriptor.ContainsKey(PdfName.FontFile2) || descriptor.ContainsKey(PdfName.FontFile3));
    }

    private static void CheckContent(byte[] content, string where, bool cmykIntent, List<string> issues)
    {
        if (cmykIntent) return;
        foreach (var op in ContentParser.Parse(content))
        {
            if (op.Operator is "k" or "K")
            {
                issues.Add($"{where}: DeviceCMYK colors require a CMYK output intent.");
                return;
            }
        }
    }
}
