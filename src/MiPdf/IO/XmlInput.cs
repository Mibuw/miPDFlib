using System.Xml;
using System.Xml.Linq;

namespace MiPdf.IO;

/// <summary>
/// Reads XML from documents and from callers (XMP metadata, XFA, Factur-X invoices, XFDF): without DTDs and external
/// resolution, and not nested deeper than <see cref="MaxDepth"/>. The time LINQ to XML needs to build a tree grows
/// with the square of its depth, and code that walks elements is often recursive; the depth is therefore checked with
/// a reader before the tree is built, which takes linear time.
/// </summary>
internal static class XmlInput
{
    /// <summary>The deepest nesting accepted (real XMP, XFA, invoices and XFDF stay far below).</summary>
    public const int MaxDepth = 512;

    private static XmlReaderSettings Settings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <exception cref="XmlException">The XML is not well-formed, has a DTD or is nested too deeply.</exception>
    public static XDocument LoadXDocument(byte[] xml, LoadOptions options = LoadOptions.None)
    {
        CheckDepth(XmlReader.Create(new MemoryStream(xml), Settings()));
        using var reader = XmlReader.Create(new MemoryStream(xml), Settings());
        return XDocument.Load(reader, options);
    }

    /// <exception cref="XmlException">The XML is not well-formed, has a DTD or is nested too deeply.</exception>
    public static XDocument LoadXDocument(string xml, LoadOptions options = LoadOptions.None)
    {
        CheckDepth(XmlReader.Create(new StringReader(xml), Settings()));
        using var reader = XmlReader.Create(new StringReader(xml), Settings());
        return XDocument.Load(reader, options);
    }

    /// <exception cref="XmlException">The XML is not well-formed, has a DTD or is nested too deeply.</exception>
    public static void LoadInto(XmlDocument document, byte[] xml)
    {
        CheckDepth(XmlReader.Create(new MemoryStream(xml), Settings()));
        using var reader = XmlReader.Create(new MemoryStream(xml), Settings());
        document.Load(reader);
    }

    private static void CheckDepth(XmlReader reader)
    {
        using (reader)
            while (reader.Read())
                if (reader.Depth > MaxDepth) throw new XmlException($"The XML is nested deeper than {MaxDepth} levels.");
    }
}
