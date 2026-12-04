using System.Diagnostics;
using System.Text;
using MiPdf.Graphics;
using MiPdf.Objects;
using MiPdf.PdfA;
using MiPdf.Redaction;
using MiPdf.Rendering;
using MiPdf.Text;

namespace MiPdf.Tests.Security;

/// <summary>
/// Regression tests for the findings of the security audit of December 2026 (docs/SECURITY-AUDIT.md). The documents
/// are built as an attacker would: small, and with structures much deeper than any real document has. A test that
/// fails here may end the test process with a stack overflow instead of failing on its own.
/// </summary>
public class AuditFindingsTests
{
    private static PdfName N(string name) => PdfName.Get(name);

    /// <summary>
    /// A page that draws the first of <paramref name="depth"/> forms, each of which draws the next one; the last form
    /// shows text in a font that is not embedded.
    /// </summary>
    private static PdfDocument FormsDrawingEachOther(int depth)
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 200, 200));
        var font = doc.AddObject(new PdfDictionary
        {
            [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = N("Type1"), [PdfName.BaseFont] = N("Helvetica"),
        });
        PdfObject next = doc.AddObject(Form("BT /F1 12 Tf 10 10 Td (bottom) Tj ET",
            new PdfDictionary { [PdfName.Font] = new PdfDictionary { [N("F1")] = font } }));
        for (int i = 1; i < depth; i++)
            next = doc.AddObject(Form("/Fm Do", new PdfDictionary { [PdfName.XObject] = new PdfDictionary { [N("Fm")] = next } }));
        page.Resources[PdfName.XObject] = new PdfDictionary { [N("Fm")] = next };
        page.SetContent("/Fm Do"u8.ToArray());
        return PdfDocument.Open(doc.ToArray());

        static PdfStream Form(string content, PdfDictionary resources)
        {
            var form = new PdfStream(Encoding.ASCII.GetBytes(content), compress: false);
            form[PdfName.Type] = PdfName.XObject;
            form[PdfName.Subtype] = PdfName.Form;
            form[PdfName.BBox] = PdfArray.FromRectangle(new PdfRectangle(0, 0, 200, 200));
            form[PdfName.Resources] = resources;
            return form;
        }
    }

    /// <summary>The number of forms drawn through each other, from the page down (walked without recursion).</summary>
    private static int FormDepth(PdfPage page)
    {
        int depth = 0;
        var resources = page.Resources;
        while (resources.GetDictionary(PdfName.XObject)?.GetStream(N("Fm")) is { } form)
        {
            depth++;
            resources = form.GetDictionary(PdfName.Resources) ?? new PdfDictionary();
        }
        return depth;
    }

    [Fact]
    public void PagesWithLongChainsOfReferencesAreCopied()
    {
        // F-01: the importer followed references by recursion; a chain of forms ended the process
        const int depth = 50_000;
        using var source = FormsDrawingEachOther(depth);

        using var copy = PdfDocument.Create();
        copy.ImportPage(source.GetPage(1));
        Assert.Equal(depth, FormDepth(copy.GetPage(1)));
        using var extracted = source.ExtractPages(new[] { 1 });
        using var merged = PdfDocument.Merge(new[] { source, extracted });
        Assert.Equal(2, merged.PageCount);

        // the copies are complete documents
        using var reopened = PdfDocument.Open(merged.ToArray());
        Assert.False(reopened.WasRepaired);
        Assert.Equal(depth, FormDepth(reopened.GetPage(2)));
    }

    [Fact]
    public void ObjectsThatReferToEachOtherAreCopiedOnce()
    {
        // the queue of the importer keeps what the recursion did: shared objects once, cycles closed
        var doc = PdfDocument.Create();
        var a = new PdfDictionary { [N("Name")] = new PdfString("a") };
        var b = new PdfDictionary { [N("Name")] = new PdfString("b") };
        var refA = doc.AddObject(a);
        var refB = doc.AddObject(b);
        a[N("Other")] = refB;
        b[N("Other")] = refA;
        var holder = new PdfArray(refA, refB, refA);
        using var source = PdfDocument.Open(Rewrap(doc, holder));
        var sourceHolder = source.Catalog.GetArray(N("Holder"))!;

        using var target = PdfDocument.Create();
        var copied = (PdfArray)target.ImportObject(sourceHolder);
        var copyA = (PdfReference)copied[0];
        Assert.Equal(copyA, copied[2]);
        var dictA = (PdfDictionary)copyA.Resolve();
        var dictB = (PdfDictionary)dictA.Get(N("Other"))!.Resolve();
        Assert.Equal("a", dictA.GetText(N("Name")));
        Assert.Equal("b", dictB.GetText(N("Name")));
        Assert.Same(dictA, dictB.Get(N("Other"))!.Resolve());

        static byte[] Rewrap(PdfDocument doc, PdfArray holder)
        {
            doc.AddPage();
            doc.Catalog[N("Holder")] = holder;
            return doc.ToArray();
        }
    }

    [Fact]
    public void ThePdfUAAndPdfAChecksFollowFormsOfAnyDepth()
    {
        // F-02: both checks descended into form resources by recursion
        const int depth = 50_000;
        using var doc = FormsDrawingEachOther(depth);
        // the font of the innermost form is found: the walk reaches the bottom
        Assert.Contains(doc.CheckPdfUA(), issue => issue.Contains("Helvetica is not embedded"));
        Assert.Contains(doc.CheckPdfA(PdfAConformance.PdfA2B), issue => issue.Contains("Helvetica is not embedded"));
    }

    private static PdfPage PageWithContent(PdfDocument doc, string content)
    {
        var page = doc.AddPage(new PdfRectangle(0, 0, 200, 200));
        page.Resources[PdfName.Font] = new PdfDictionary
        {
            [N("F1")] = new PdfDictionary { [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = N("Type1"), [PdfName.BaseFont] = N("Helvetica") },
        };
        page.SetContent(Encoding.ASCII.GetBytes(content));
        return page;
    }

    [Fact]
    public void DeeplyNestedMarkedContentTakesLinearTime()
    {
        // F-04: every BDC searched all sequences around it; 500,000 of them took longer than five minutes
        const int depth = 200_000;
        var content = new StringBuilder("/Span <</ActualText (outer)>> BDC ");
        for (int i = 0; i < depth; i++) content.Append("/P <</MCID 1>> BDC ");
        content.Append("BT /F1 12 Tf 10 100 Td (inner) Tj ET ");
        for (int i = 0; i < depth; i++) content.Append("EMC ");
        content.Append("EMC BT /F1 12 Tf 10 50 Td (after) Tj ET");
        var created = PdfDocument.Create();
        PageWithContent(created, content.ToString());
        using var doc = PdfDocument.Open(created.ToArray());

        var clock = Stopwatch.StartNew();
        string text = doc.GetPage(1).ExtractText();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{clock.Elapsed.TotalSeconds:F1} s");
        // the outermost replacement text stands for everything inside it
        Assert.Contains("outer", text);
        Assert.DoesNotContain("inner", text);
        Assert.Contains("after", text);
    }

    [Fact]
    public void NamesReadFromADocumentAreNotKeptAfterIt()
    {
        // F-05: every name of every document stayed in a static table
        string prefix = "Audit" + Guid.NewGuid().ToString("N");
        var properties = new StringBuilder();
        for (int i = 0; i < 1_000; i++) properties.Append('/').Append(prefix).Append(i).Append(' ').Append(i).Append(' ');
        var created = PdfDocument.Create();
        PageWithContent(created, $"/P << {properties} >> BDC BT /F1 12 Tf 10 100 Td (names) Tj ET EMC");
        using (var doc = PdfDocument.Open(created.ToArray()))
        {
            Assert.Equal("names", doc.GetPage(1).ExtractText().Trim());
            var operands = MiPdf.Content.ContentParser.Parse(doc.GetPage(1).GetContentBytes()).First(o => o.Operator == "BDC").Operands;
            var parsed = (PdfDictionary)operands[1];
            Assert.All(Enumerable.Range(0, 1_000), i => Assert.False(PdfName.IsShared(prefix + i)));

            // a name read from a document equals the shared name of the same value
            var key = parsed.Keys.First(k => k.Value == prefix + "7");
            Assert.True(key == PdfName.Get(prefix + "7"));
            Assert.Equal(PdfName.Get(prefix + "7").GetHashCode(), key.GetHashCode());
            Assert.Equal(7, parsed.GetInt(PdfName.Get(prefix + "7")));
        }
        // well-known names are still the shared instances
        var reopened = PdfDocument.Open(created.ToArray());
        Assert.Same(PdfName.Type, reopened.GetPage(1).Dictionary.Keys.First(k => k.Value == "Type"));
    }

    private static string Nested(int depth, string open, string close, string inner = "x") =>
        string.Concat(Enumerable.Repeat(open, depth)) + inner + string.Concat(Enumerable.Repeat(close, depth));

    [Fact]
    public void XmlNestedTooDeeplyIsRejectedQuickly()
    {
        // F-11: LINQ to XML takes time with the square of the depth (a save of a document with such XMP took minutes),
        // and nested XFDF fields ended the process
        const int depth = 200_000;
        var clock = Stopwatch.StartNew();

        var created = PdfDocument.Create();
        var page = PageWithContent(created, "BT /F1 12 Tf 10 100 Td (xml) Tj ET");
        created.GetOrCreateForm().AddTextField(page, "a", new PdfRectangle(10, 10, 100, 30));
        string xmp = "<?xml version=\"1.0\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" + Nested(depth, "<a>", "</a>") + "</x:xmpmeta>";
        created.Catalog[PdfName.Metadata] = created.AddObject(new PdfStream(Encoding.UTF8.GetBytes(xmp)));
        created.AddAttachment("factur-x.xml", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>" + Nested(depth, "<a>", "</a>")), "text/xml");
        using var doc = PdfDocument.Open(created.ToArray());

        Assert.NotEmpty(doc.ToArray());                                   // saving reads the XMP
        Assert.NotNull(doc.CheckPdfA(PdfAConformance.PdfA2B));
        Assert.Throws<PdfException>(() => MiPdf.Invoicing.FacturX.CheckConsistency(doc));
        string xfdf = "<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><fields>" +
                      Nested(depth, "<field name=\"a\">", "</field>", "<value>x</value>") + "</fields></xfdf>";
        Assert.Throws<PdfException>(() => doc.GetForm()!.ImportXfdf(xfdf));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{clock.Elapsed.TotalSeconds:F1} s");

        // the limit: 512 levels are read, more are not
        Assert.Null(MiPdf.Invoicing.FacturX.DetectProfile(Encoding.UTF8.GetBytes(Nested(511, "<a>", "</a>"))));
        Assert.Throws<ArgumentException>(() => MiPdf.Invoicing.FacturX.DetectProfile(Encoding.UTF8.GetBytes(Nested(514, "<a>", "</a>"))));
    }

    /// <summary>A page filled in a Separation color space whose tint transform has <paramref name="inputs"/> inputs.</summary>
    private static PdfDocument TintTransformWithInputs(int inputs)
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 100, 100));
        var function = new PdfStream("{ pop 0 0 }"u8.ToArray(), compress: true);
        function[N("FunctionType")] = new PdfNumber(4);
        function[N("Domain")] = new PdfArray(Enumerable.Range(0, 2 * inputs).Select(i => (PdfObject)new PdfNumber(i % 2)));
        function[N("Range")] = new PdfArray(new PdfNumber(0), new PdfNumber(1), new PdfNumber(0), new PdfNumber(1), new PdfNumber(0), new PdfNumber(1));
        page.Resources[PdfName.ColorSpace] = new PdfDictionary
        {
            [N("Sep")] = new PdfArray(N("Separation"), N("Spot"), N("DeviceRGB"), doc.AddObject(function)),
        };
        page.Resources[PdfName.Font] = new PdfDictionary
        {
            [N("F1")] = new PdfDictionary { [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = N("Type1"), [PdfName.BaseFont] = N("Helvetica") },
        };
        page.SetContent("/Sep cs 0.5 sc 0 0 100 100 re f BT /F1 12 Tf 10 50 Td (colored) Tj ET"u8.ToArray());
        return PdfDocument.Open(doc.ToArray());
    }

    [Fact]
    public void FunctionsWithMoreThan32InputsAreInvalid()
    {
        // F-03: the inputs of a function were allocated on the stack, as many as its /Domain asked for
        using var huge = TintTransformWithInputs(200_000);
        Assert.Equal("colored", huge.GetPage(1).ExtractText().Trim());
        Assert.NotEmpty(PdfTextExtractor.ExtractLetters(huge.GetPage(1)));
        Assert.Equal(100, PdfRenderer.Render(huge.GetPage(1), new PdfRenderOptions { Dpi = 72 }).Width);

        // 32 inputs are still a function, 33 are not
        using var at32 = TintTransformWithInputs(32);
        using var at33 = TintTransformWithInputs(33);
        PdfFunction? Load(PdfDocument d) =>
            PdfFunction.Load(d.GetPage(1).Resources.GetDictionary(PdfName.ColorSpace)!.GetArray(N("Sep"))![3]);
        Assert.Equal(32, Load(at32)!.Inputs);
        Assert.Null(Load(at33));
    }

    private const string Secret = "SECRET4711";

    /// <summary>
    /// A tagged page with the secret in tagged text and in the texts of its structure elements, in a note inside the
    /// area of that text (referred to by the structure), in a note with a pop-up elsewhere and in a form field.
    /// </summary>
    private static byte[] TaggedPageWithSecret()
    {
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, 612, 792));
        page.Resources[PdfName.Font] = new PdfDictionary
        {
            [N("F1")] = new PdfDictionary { [PdfName.Type] = PdfName.Font, [PdfName.Subtype] = N("Type1"), [PdfName.BaseFont] = N("Helvetica") },
        };
        page.SetContent(Encoding.ASCII.GetBytes($"/P << /MCID 0 >> BDC BT /F1 12 Tf 72 700 Td (tagged {Secret}) Tj ET EMC " +
                                                "/P << /MCID 1 >> BDC BT /F1 12 Tf 72 400 Td (other text) Tj ET EMC"));
        page.Dictionary[N("StructParents")] = new PdfNumber(0);
        var rootRef = doc.AddObject(new PdfDictionary { [PdfName.Type] = N("StructTreeRoot") });
        var section = new PdfDictionary { [PdfName.Type] = N("StructElem"), [PdfName.S] = N("Sect"), [PdfName.P] = rootRef };
        section.SetText(N("Alt"), "section about " + Secret);
        var sectionRef = doc.AddObject(section);
        PdfReference Element(string type, PdfObject kids, string? alt, string? actual)
        {
            var element = new PdfDictionary
            {
                [PdfName.Type] = N("StructElem"), [PdfName.S] = N(type), [PdfName.P] = sectionRef, [N("Pg")] = page.Reference, [PdfName.K] = kids,
            };
            if (alt != null) element.SetText(N("Alt"), alt);
            if (actual != null) element.SetText(PdfName.ActualText, actual);
            return doc.AddObject(element);
        }
        var tagged = Element("P", new PdfNumber(0), "alt " + Secret, "struct " + Secret);
        var other = Element("P", new PdfNumber(1), "unrelated", null);

        var inside = page.AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = N("Text"), [PdfName.Rect] = PdfArray.FromRectangle(new PdfRectangle(72, 700, 90, 715)), [N("StructParent")] = new PdfNumber(1),
        });
        inside.Contents = "note inside " + Secret;
        var annotation = Element("Annot", new PdfDictionary { [PdfName.Type] = N("OBJR"), [N("Obj")] = inside.Reference!, [N("Pg")] = page.Reference }, null, null);
        var outside = page.AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = N("Text"), [PdfName.Rect] = PdfArray.FromRectangle(new PdfRectangle(500, 100, 520, 115)),
        });
        outside.Contents = "note outside " + Secret;
        var popup = page.AddAnnotation(new PdfDictionary
        {
            [PdfName.Subtype] = N("Popup"), [PdfName.Rect] = PdfArray.FromRectangle(new PdfRectangle(500, 120, 600, 200)), [PdfName.Parent] = outside.Reference!,
        });
        outside.Dictionary[N("Popup")] = popup.Reference!;

        section[PdfName.K] = new PdfArray(tagged, other, annotation);
        var root = (PdfDictionary)rootRef.Resolve()!;
        root[PdfName.K] = sectionRef;
        root[N("ParentTree")] = new PdfDictionary { [N("Nums")] = new PdfArray(new PdfNumber(0), new PdfArray(tagged, other), new PdfNumber(1), annotation) };
        doc.Catalog[N("StructTreeRoot")] = rootRef;
        doc.Catalog[N("MarkInfo")] = new PdfDictionary { [N("Marked")] = PdfBoolean.True };
        doc.GetOrCreateForm().AddTextField(page, "account", new PdfRectangle(300, 300, 500, 320), "account " + Secret);
        return doc.ToArray();
    }

    /// <summary>The texts (strings and decoded streams) of the objects of a file that contain <paramref name="text"/>.</summary>
    private static List<string> ObjectsContaining(byte[] pdf, string text)
    {
        using var doc = PdfDocument.Open(pdf);
        var found = new List<string>();
        foreach (var (number, _) in doc.Store.FileEntries())
        {
            var obj = doc.Store.GetObject(number);
            var all = new StringBuilder();
            if (obj is PdfStream stream) all.Append(Encoding.Latin1.GetString(stream.GetBytes())).Append(' ');
            var pending = new Stack<PdfObject>();
            if (obj != null) pending.Push(obj);
            while (pending.Count > 0)
                switch (pending.Pop())
                {
                    case PdfString s: all.Append(Encoding.Latin1.GetString(s.Bytes)).Append(' '); break;
                    case PdfDictionary d: foreach (var (_, v) in d) pending.Push(v); break;
                    case PdfArray a: foreach (var v in a) pending.Push(v); break;
                }
            if (all.ToString().Contains(text, StringComparison.Ordinal)) found.Add(all.ToString());
        }
        return found;
    }

    private static PdfDictionary StructElement(PdfDocument doc, int mcid)
    {
        var nums = doc.Catalog.GetDictionary(N("StructTreeRoot"))!.GetDictionary(N("ParentTree"))!.GetArray(N("Nums"))!;
        return (PdfDictionary)((PdfArray)nums[1].Resolve()!)[mcid].Resolve()!;
    }

    [Fact]
    public void RedactedTextLeavesNoTraceInTheFile()
    {
        // F-14: the texts of the structure elements, notes outside the redacted areas and form values kept the text
        using var doc = PdfDocument.Open(TaggedPageWithSecret());
        var result = doc.RedactText(Secret);
        Assert.Equal(Secret.Length, result.GlyphsRemoved);
        Assert.True(result.StructureTextsRemoved >= 3, result.ToString());
        byte[] redacted = doc.ToArray();
        Assert.Empty(ObjectsContaining(redacted, Secret));

        using var reopened = PdfDocument.Open(redacted);
        Assert.Contains("other text", reopened.GetPage(1).ExtractText());
        Assert.Equal("unrelated", StructElement(reopened, 1).GetText(N("Alt")));
        Assert.Empty(reopened.GetPage(1).Annotations);
    }

    [Fact]
    public void RedactingAnAreaClearsTheTextsOfItsStructureElements()
    {
        // F-14: area redaction removes the alternate and replacement texts of the redacted content and of the elements
        // around it, and the note the structure referred to; content elsewhere keeps its texts
        using var doc = PdfDocument.Open(TaggedPageWithSecret());
        var result = doc.GetPage(1).Redact(new[] { new PdfRectangle(60, 690, 400, 720) });
        Assert.Equal(3, result.StructureTextsRemoved);
        byte[] redacted = doc.ToArray();
        var residues = string.Join("\n", ObjectsContaining(redacted, Secret));
        foreach (var gone in new[] { "tagged " + Secret, "alt " + Secret, "struct " + Secret, "section about " + Secret, "note inside " + Secret })
            Assert.DoesNotContain(gone, residues);
        Assert.Contains("note outside " + Secret, residues); // outside the area, as documented

        using var reopened = PdfDocument.Open(redacted);
        Assert.Null(StructElement(reopened, 0).GetText(N("Alt")));
        Assert.Equal("unrelated", StructElement(reopened, 1).GetText(N("Alt")));
    }
}
