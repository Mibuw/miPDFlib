using System.Text;
using MiPdf.Forms;
using MiPdf.Objects;
using MiPdf.Signatures;
using MiPdf.Tagging;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// Signatures in tagged documents (<see cref="PdfSignatureOptions.Tagging"/>): the first signature is added to the
/// logical structure; a further one leaves the structure as it is, because a change of it is no part of the signature
/// and is listed by viewers as a change of the document the earlier signatures signed.
/// </summary>
public class SignatureTaggingTests : IClassFixture<TestPki>
{
    private readonly TestPki _pki;

    public SignatureTaggingTests(TestPki pki) => _pki = pki;

    private static byte[] TaggedPdf()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.AddPage();
        doc.EnableTagging().Root.AddChild(StructureType.Document);
        var pdf = doc.ToArray();
        Assert.True(PdfDocument.Open(pdf).IsTagged);
        return pdf;
    }

    private static PdfSignatureOptions At(double x, int page = 1, SignatureTagging tagging = SignatureTagging.Automatic) =>
        new() { Rectangle = new PdfRectangle(x, 50, x + 150, 100), PageNumber = page, Tagging = tagging };

    private static PdfDictionary Widget(byte[] pdf, string field) =>
        PdfDocument.Open(pdf).GetForm()!.GetField<PdfSignatureField>(field)!.Widgets[0].Dictionary;

    private static bool IsInTheStructure(byte[] pdf, string field) => Widget(pdf, field).ContainsKey(PdfName.Get("StructParent"));

    private static string Update(byte[] before, byte[] after) => Encoding.Latin1.GetString(after, before.Length, after.Length - before.Length);

    private static DocumentChangeKind[] ChangesAfter(byte[] pdf, int signature) =>
        PdfSignatureValidator.Validate(pdf)[signature].ChangesAfterSigning.Select(c => c.Kind).Distinct().Order().ToArray();

    [Fact]
    public void TheFirstSignatureOfATaggedDocumentIsAddedToTheStructure()
    {
        var original = TaggedPdf();
        var signed = PdfSigner.Sign(original, _pki.Rsa, At(50));
        Assert.True(IsInTheStructure(signed, "Signature1"));
        string update = Update(original, signed);
        Assert.Contains("/S/Form", update);
        Assert.Contains("/Tabs/S", update);
        Assert.Equal("Digital signature of Max Mustermann", PdfDocument.Open(signed).GetForm()!.GetField("Signature1")!.ToolTip);
    }

    [Fact]
    public void AFurtherSignatureLeavesTheStructureAsItIs()
    {
        var first = PdfSigner.Sign(TaggedPdf(), _pki.Rsa, At(50));
        var second = PdfSigner.Sign(first, _pki.Rsa, At(250, page: 2));
        Assert.All(PdfSignatureValidator.Validate(second), r => Assert.True(r.IsIntegrityValid, string.Join("; ", r.Errors)));

        // for the first signature nothing has happened but another signature
        Assert.Equal(new[] { DocumentChangeKind.Signature }, ChangesAfter(second, 0));
        Assert.False(IsInTheStructure(second, "Signature2"));
        string update = Update(first, second);
        Assert.DoesNotContain("StructTreeRoot", update);
        Assert.DoesNotContain("StructElem", update);
        Assert.DoesNotContain("/Tabs", update);

        // the field is described all the same: the description is part of the field itself
        Assert.Equal("Digital signature of Max Mustermann", PdfDocument.Open(second).GetForm()!.GetField("Signature2")!.ToolTip);
        Assert.NotNull(Widget(second, "Signature2").GetText(PdfName.Contents));

        // nor does a document time-stamp after the signatures change the structure
        var stamped = PdfSigner.AddDocumentTimestamp(second, new FakeTsa(_pki));
        Assert.DoesNotContain(DocumentChangeKind.Structure, ChangesAfter(stamped, 0));
        Assert.DoesNotContain("StructElem", Update(second, stamped));
    }

    [Fact]
    public void TaggingCanBeAskedForAndTurnedOff()
    {
        var original = TaggedPdf();
        var first = PdfSigner.Sign(original, _pki.Rsa, At(50));

        // asked for: the further signature is in the structure, which the first signature sees as a change (a permitted one)
        var always = PdfSigner.Sign(first, _pki.Rsa, At(250, page: 2, SignatureTagging.Always));
        Assert.True(IsInTheStructure(always, "Signature2"));
        Assert.Equal(TestHelpers.Names(new[] { DocumentChangeKind.Signature, DocumentChangeKind.Structure }.Order()), TestHelpers.Names(ChangesAfter(always, 0)));
        Assert.False(PdfSignatureValidator.Validate(always)[0].HasDisallowedChanges);
        Assert.Contains("/Tabs/S", Update(first, always));

        // turned off: also the first signature leaves the structure as it is
        var never = PdfSigner.Sign(original, _pki.Rsa, At(50, tagging: SignatureTagging.Never));
        Assert.False(IsInTheStructure(never, "Signature1"));
        Assert.DoesNotContain("StructElem", Update(original, never));
        Assert.DoesNotContain("/Tabs", Update(original, never));
    }

    [Theory]
    [InlineData(true, SignatureTagging.Automatic)]
    [InlineData(true, SignatureTagging.Always)]
    [InlineData(false, SignatureTagging.Automatic)]
    public void AFieldThatExistsInASignedDocumentGetsItsValueAndItsAppearanceOnly(bool tagged, SignatureTagging tagging)
    {
        // Acrobat takes anything else that changes in such a field (a description, a link to the structure) for a
        // change of the properties of a form field and reports the earlier signature as invalid
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        if (tagged) doc.EnableTagging().Root.AddChild(StructureType.Document);
        var form = doc.GetOrCreateForm();
        form.AddSignatureField(page, "First", new PdfRectangle(50, 50, 200, 100));
        form.AddSignatureField(page, "Second", new PdfRectangle(250, 50, 400, 100)); // without a description
        var prepared = doc.ToArray();

        var first = PdfSigner.Sign(prepared, _pki.Rsa, new PdfSignatureOptions { FieldName = "First" });
        var second = PdfSigner.Sign(first, _pki.Rsa, new PdfSignatureOptions { FieldName = "Second", Tagging = tagging });
        Assert.All(PdfSignatureValidator.Validate(second), r => Assert.True(r.IsIntegrityValid, string.Join("; ", r.Errors)));
        Assert.Equal(new[] { DocumentChangeKind.Signature }, ChangesAfter(second, 0));

        var before = Widget(first, "Second");
        var after = Widget(second, "Second");
        Assert.Equal(new[] { "V" }, after.Keys.Select(k => k.Value).Except(before.Keys.Select(k => k.Value)));
        Assert.Empty(before.Keys.Select(k => k.Value).Except(after.Keys.Select(k => k.Value)));
        Assert.Null(after.GetText(PdfName.Contents));
        Assert.Null(after.GetText(PdfName.Get("TU")));

        // the first signature of the document may describe its field: no signature has seen it without
        Assert.Equal(tagged, Widget(first, "First").GetText(PdfName.Get("TU")) != null);
    }

    [Fact]
    public void FieldsTaggedBeforeTheFirstSignatureAreSignedWithoutAChangeOfTheStructure()
    {
        // the way to several signatures in a PDF/UA document: the fields are there, and in the structure, before the first one signs
        var doc = PdfDocument.Create();
        var page = doc.AddPage();
        var root = doc.EnableTagging().Root.AddChild(StructureType.Document);
        page.Dictionary[PdfName.Get("Tabs")] = PdfName.S;
        var form = doc.GetOrCreateForm();
        foreach (var (name, x) in new[] { ("Buyer", 50.0), ("Seller", 250.0) })
        {
            var field = form.AddSignatureField(page, name, new PdfRectangle(x, 50, x + 150, 100));
            field.ToolTip = "Signature of the " + name.ToLowerInvariant();
            var annotation = page.Annotations.Single(a => ReferenceEquals(a.Dictionary, field.Widgets[0].Dictionary));
            root.AddChild(StructureType.Form, field.ToolTip).AddAnnotation(annotation, page);
        }
        var prepared = doc.ToArray();

        var first = PdfSigner.Sign(prepared, _pki.Rsa, new PdfSignatureOptions { FieldName = "Buyer" });
        var second = PdfSigner.Sign(first, _pki.Rsa, new PdfSignatureOptions { FieldName = "Seller" });
        Assert.DoesNotContain("StructElem", Update(prepared, first));
        Assert.DoesNotContain("StructElem", Update(first, second));
        Assert.Equal(new[] { DocumentChangeKind.Signature }, ChangesAfter(second, 0));
        Assert.True(IsInTheStructure(second, "Buyer"));
        Assert.True(IsInTheStructure(second, "Seller"));
        Assert.Equal("Signature of the seller", PdfDocument.Open(second).GetForm()!.GetField("Seller")!.ToolTip);
    }
}
