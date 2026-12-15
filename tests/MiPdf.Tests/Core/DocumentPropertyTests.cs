using System.Text;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Images;
using MiPdf.IO;
using MiPdf.Objects;
using MiPdf.Rendering;

namespace MiPdf.Tests.Core;

/// <summary>
/// Property-based tests of whole documents (FsCheck, see <see cref="PropertyTests"/>): pages of any size, sequences
/// of page operations compared with a model of the pages, incremental updates, the cross-reference table and the
/// references of saved files, text written and extracted again, and graphics states that q and Q restore.
/// </summary>
public class DocumentPropertyTests
{
    // ---- pages of any size ----

    /// <summary>A page: its media box, a crop box inside it (or none) and the rotation as set (any multiple of 90).</summary>
    private sealed record PageSpec(PdfRectangle MediaBox, PdfRectangle? CropBox, int Rotation);

    /// <summary>Pages from 3 to 14,400 points wide and high (the limits of ISO 32000-1, C.2), anywhere in user space.</summary>
    private static readonly Gen<PageSpec> PageSpecs =
        from left in Gen.Choose(-100000, 100000)
        from bottom in Gen.Choose(-100000, 100000)
        from width in Gen.Frequency((4, Gen.Choose(300, 200000)), (1, Gen.Choose(300, 1440000)))
        from height in Gen.Frequency((4, Gen.Choose(300, 200000)), (1, Gen.Choose(300, 1440000)))
        from cropped in Gen.Elements(false, true)
        from inset in Gen.Choose(0, 450).ArrayOf(4)
        from rotation in Gen.Elements(0, 90, 180, 270, 360, -90, -270, 450, 720)
        let media = new PdfRectangle(left / 100.0, bottom / 100.0, (left + width) / 100.0, (bottom + height) / 100.0)
        let crop = new PdfRectangle(media.Left + media.Width * inset[0] / 1000, media.Bottom + media.Height * inset[1] / 1000,
            media.Right - media.Width * inset[2] / 1000, media.Top - media.Height * inset[3] / 1000)
        select new PageSpec(media, cropped ? crop : null, rotation);

    [Fact]
    public Task PagesKeepTheirBoxesAndRotations() =>
        PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(PageSpecs.NonEmptyListOf(), Gen.Elements(false, true))), input =>
        {
            var (specs, objectStreams) = input;
            var doc = PdfDocument.Create();
            foreach (var spec in specs)
            {
                var page = doc.AddPage(spec.MediaBox);
                if (spec.CropBox is { } crop) page.CropBox = crop;
                page.Rotation = spec.Rotation;
            }
            using var reopened = PdfDocument.Open(doc.ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams }));
            Assert.Equal(specs.Count, reopened.PageCount);
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                var page = reopened.GetPage(i + 1);
                var visible = spec.CropBox ?? spec.MediaBox;
                int rotation = (spec.Rotation % 360 + 360) % 360;
                Near(spec.MediaBox, page.MediaBox);
                Near(visible, page.CropBox);
                Assert.Equal(rotation, page.Rotation);
                Near(rotation % 180 == 0 ? visible.Width : visible.Height, page.Width);
                Near(rotation % 180 == 0 ? visible.Height : visible.Width, page.Height);
            }
        }), maxTest: 100, endSize: 20);

    // ---- page operations compared with a model ----

    /// <summary>The page operations of <see cref="PdfDocument"/>.</summary>
    private enum Step { Add, Insert, Remove, Move, Reorder, Import, Rotate }

    /// <summary>A page operation and the numbers it takes its indexes from.</summary>
    private static readonly Gen<(Step Kind, int[] Numbers)> Steps =
        Gen.Zip(Gen.Elements(Enum.GetValues<Step>()), Gen.Choose(0, 1000).ArrayOf(), (kind, numbers) => (kind, numbers));

    /// <summary>What the pages of a document should be: the marker and the rotation of each page.</summary>
    private sealed class PageModel
    {
        public List<(string Marker, int Rotation)> Pages { get; init; } = new();
        public int Created;

        /// <summary>A new marker: no marker is part of another ("Q1Q" is not in "Q12Q").</summary>
        public string NewMarker() => $"Q{++Created}Q";

        public PageModel Copy() => new() { Pages = new(Pages), Created = Created };
    }

    /// <summary>The key of the page dictionary that holds the marker of a page.</summary>
    private static readonly PdfName MarkerKey = PdfName.Get("MiPdfTestMarker");

    /// <summary>Marks a page: in its dictionary and as text on the page.</summary>
    private static void Mark(PdfPage page, string marker)
    {
        page.Dictionary[MarkerKey] = new PdfString(marker);
        using var canvas = page.GetCanvas();
        canvas.DrawText(marker, PdfStandardFont.Helvetica, 12, 20, 20);
    }

    /// <summary>The document pages are imported from: three pages, the second turned.</summary>
    private static (PdfDocument Document, List<(string Marker, int Rotation)> Pages) ImportSource()
    {
        var doc = PdfDocument.Create();
        var pages = new List<(string, int)>();
        for (int i = 1; i <= 3; i++)
        {
            var page = doc.AddPage(new PdfRectangle(0, 0, 300, 200));
            Mark(page, $"S{i}S");
            page.Rotation = i == 2 ? 90 : 0;
            pages.Add(($"S{i}S", page.Rotation));
        }
        return (PdfDocument.Open(doc.ToArray()), pages);
    }

    /// <summary>A document with <paramref name="count"/> marked pages, and its model.</summary>
    private static (PdfDocument Document, PageModel Model) MarkedDocument(int count)
    {
        var doc = PdfDocument.Create();
        var model = new PageModel();
        for (int i = 0; i < count; i++)
        {
            string marker = model.NewMarker();
            Mark(doc.AddPage(new PdfRectangle(0, 0, 300, 200)), marker);
            model.Pages.Add((marker, 0));
        }
        return (doc, model);
    }

    /// <summary>Applies a page operation to the document and to the model.</summary>
    private static void Apply(PdfDocument doc, PageModel model, (Step Kind, int[] Numbers) step,
        (PdfDocument Document, List<(string Marker, int Rotation)> Pages) source)
    {
        var pages = model.Pages;
        int Number(int i) => step.Numbers.Length > i ? step.Numbers[i] : i;
        switch (step.Kind)
        {
            case Step.Add:
            {
                string marker = model.NewMarker();
                Mark(doc.AddPage(new PdfRectangle(0, 0, 300, 200)), marker);
                pages.Add((marker, 0));
                break;
            }
            case Step.Insert:
            {
                int index = Number(0) % (pages.Count + 1);
                string marker = model.NewMarker();
                Mark(doc.InsertPage(index, new PdfRectangle(0, 0, 300, 200)), marker);
                pages.Insert(index, (marker, 0));
                break;
            }
            case Step.Remove when pages.Count > 1:
            {
                int index = Number(0) % pages.Count;
                doc.RemovePage(index);
                pages.RemoveAt(index);
                break;
            }
            case Step.Move:
            {
                int from = Number(0) % pages.Count, to = Number(1) % pages.Count;
                doc.MovePage(from, to);
                var page = pages[from];
                pages.RemoveAt(from);
                pages.Insert(to, page);
                break;
            }
            case Step.Reorder:
            {
                // indexes may repeat pages and leave others out
                var order = step.Numbers.Take(8).Select(n => n % pages.Count).DefaultIfEmpty(0).ToList();
                doc.ReorderPages(order);
                var reordered = order.Select(i => pages[i]).ToList();
                pages.Clear();
                pages.AddRange(reordered);
                break;
            }
            case Step.Import:
            {
                // page numbers may repeat; all pages if none
                var numbers = step.Numbers.Skip(1).Take(4).Select(n => n % 3 + 1).ToList();
                int? at = Number(0) % 2 == 0 ? Number(0) / 2 % (pages.Count + 1) : null;
                doc.ImportPages(source.Document, numbers.Count > 0 ? numbers : null, at);
                pages.InsertRange(at ?? pages.Count, (numbers.Count > 0 ? numbers : [1, 2, 3]).Select(n => source.Pages[n - 1]));
                break;
            }
            case Step.Rotate:
            {
                int index = Number(0) % pages.Count, rotation = Number(1) % 4 * 90;
                doc.GetPage(index + 1).Rotation = rotation;
                pages[index] = (pages[index].Marker, rotation);
                break;
            }
        }
    }

    /// <summary>The pages of the document are those of the model, in its order and with its rotations.</summary>
    private static void AssertPages(PdfDocument doc, IReadOnlyList<(string Marker, int Rotation)> expected, bool text = false)
    {
        Assert.Equal(expected.Select(p => p.Marker), doc.Pages.Select(p => p.Dictionary.GetText(MarkerKey)));
        Assert.Equal(expected.Select(p => p.Rotation), doc.Pages.Select(p => p.Rotation));
        if (!text) return;
        Assert.Equal(expected.Select(p => p.Marker), doc.Pages.Select(p => p.ExtractText().Trim()));
    }

    /// <summary>
    /// The page tree of a document read from a file: each page once, the counts of the nodes those of their leaves,
    /// and every font a content stream selects in the resources of its page.
    /// </summary>
    private static void AssertPageTree(PdfDocument doc)
    {
        Assert.Equal(doc.PageCount, doc.Pages.Select(p => p.Reference.ObjectNumber).Distinct().Count());
        int Leaves(PdfDictionary node, int depth)
        {
            Assert.True(depth < 64, "the page tree is too deep");
            if (node.GetName(PdfName.Type)?.Value == "Page") return 1;
            int leaves = node.GetArray(PdfName.Kids)!.Sum(kid => Leaves((PdfDictionary)kid.Resolve(), depth + 1));
            Assert.Equal(leaves, node.GetInt(PdfName.Count, -1));
            return leaves;
        }
        Assert.Equal(doc.PageCount, Leaves(doc.Catalog.GetDictionary(PdfName.Pages)!, 0));
        foreach (var page in doc.Pages)
        {
            var fonts = page.Resources.GetDictionary(PdfName.Font);
            foreach (Match font in Regex.Matches(Encoding.Latin1.GetString(page.GetContentBytes()), @"/([^\s/\[\]()<>]+)\s+[\d.]+\s+Tf"))
                Assert.True(fonts?.ContainsKey(PdfName.Get(font.Groups[1].Value)) == true, $"font {font.Groups[1].Value} is not in the resources");
        }
    }

    [Fact]
    public Task PageOperationsGiveThePagesOfTheModel() =>
        PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(Gen.Zip(Gen.Choose(1, 4), Steps.ListOf()), Gen.Elements(false, true))), input =>
        {
            var ((count, steps), objectStreams) = input;
            var source = ImportSource();
            var (doc, model) = MarkedDocument(count);
            foreach (var step in steps)
            {
                Apply(doc, model, step, source);
                AssertPages(doc, model.Pages);
            }
            using var reopened = PdfDocument.Open(doc.ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams }));
            AssertPages(reopened, model.Pages, text: true);
            AssertPageTree(reopened);
        }), maxTest: 100, endSize: 25);

    // ---- incremental updates ----

    [Fact]
    public Task IncrementalUpdatesKeepTheVersionsBeforeThem()
    {
        var titles = Gen.OneOf(Gen.Constant<string?>(null), PropertyTests.Texts.Where(t => t.Length > 0).Select(t => (string?)t));
        var updates = Gen.Choose(1, 4).SelectMany(n => Gen.Zip(Steps.ListOf(), titles).ListOf(n));
        return PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(Gen.Zip(Gen.Choose(1, 3), updates), Gen.Elements(false, true))), input =>
        {
            var ((count, rounds), objectStreams) = input;
            var source = ImportSource();
            var (created, model) = MarkedDocument(count);
            var bytes = created.ToArray(new PdfSaveOptions { UseObjectStreams = objectStreams });
            var versions = new List<(byte[] Bytes, PageModel Model, string? Title)> { (bytes, model.Copy(), null) };
            foreach (var (steps, title) in rounds)
            {
                var before = bytes;
                using (var doc = PdfDocument.Open(before))
                {
                    foreach (var step in steps) Apply(doc, model, step, source);
                    if (title != null) doc.Info.Title = title;
                    bytes = doc.ToArray(new PdfSaveOptions { Incremental = true });
                }
                // the update is appended: the version before it is left as it was
                Assert.True(bytes.AsSpan(0, before.Length).SequenceEqual(before), "the incremental update changed the file before it");
                versions.Add((bytes, model.Copy(), title ?? versions[^1].Title));
            }
            foreach (var (version, expected, title) in versions)
            {
                using var doc = PdfDocument.Open(version);
                AssertPages(doc, expected.Pages);
                AssertPageTree(doc);
                Assert.Equal(title == null ? null : PdfString.WellFormed(title), doc.Info.Title);
            }
        }), maxTest: 100, endSize: 15);
    }

    // ---- the cross-reference table and the references of saved files ----

    [Fact]
    public Task SavedFilesHaveACrossReferenceTableForEveryObjectTheyReference() =>
        PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(Gen.Zip(Gen.Choose(1, 4), Steps.ListOf()), Gen.Elements(false, true))), input =>
        {
            var ((count, steps), linked) = input;
            var source = ImportSource();
            var (doc, model) = MarkedDocument(count);
            if (linked)
            {
                // outlines and links point to pages that the steps may remove
                foreach (var page in doc.Pages.ToList())
                {
                    doc.Outlines.AddChild(page.Dictionary.GetText(MarkerKey)!, page);
                    page.AddLink(new PdfRectangle(10, 10, 60, 30), doc.GetPage(1));
                }
            }
            foreach (var step in steps) Apply(doc, model, step, source);
            var file = doc.ToArray(new PdfSaveOptions { UseObjectStreams = false });

            var entries = CrossReferences(file);
            var (free, freeGeneration) = (entries[0].InUse, entries[0].Generation);
            Assert.False(free);
            Assert.Equal(65535, freeGeneration);
            foreach (var (number, (offset, generation, inUse)) in entries)
                if (inUse)
                    Assert.True(Encoding.Latin1.GetString(file, (int)offset, Math.Min(32, file.Length - (int)offset)).StartsWith($"{number} {generation} obj"),
                        $"the entry of object {number} does not point to it ({offset})");
            var trailer = Encoding.Latin1.GetString(file)[(Encoding.Latin1.GetString(file).LastIndexOf("trailer", StringComparison.Ordinal))..];
            Assert.Equal(entries.Keys.Max() + 1, int.Parse(Regex.Match(trailer, @"/Size\s+(\d+)").Groups[1].Value));

            // every reference of the objects reached from the trailer is an object of the table
            using var reopened = PdfDocument.Open(file);
            var visited = new HashSet<int>();
            void Walk(PdfObject? obj)
            {
                switch (obj)
                {
                    case PdfReference reference:
                        Assert.True(entries.TryGetValue(reference.ObjectNumber, out var entry) && entry.InUse && entry.Generation == reference.Generation,
                            $"reference {reference.ObjectNumber} {reference.Generation} R to an object the file does not have");
                        if (visited.Add(reference.ObjectNumber)) Walk(reference.Resolve());
                        break;
                    case PdfDictionary dictionary:
                        foreach (var (_, value) in dictionary) Walk(value);
                        break;
                    case PdfArray array:
                        foreach (var item in array) Walk(item);
                        break;
                }
            }
            Walk(reopened.Catalog);
            Walk(reopened.Info.Dictionary);
            AssertPages(reopened, model.Pages);

            // pages that are no longer in the document are not left in the file either (unless an outline or link keeps them)
            if (!linked)
            {
                var text = Encoding.Latin1.GetString(file);
                var kept = model.Pages.Select(p => p.Marker).ToHashSet();
                foreach (var marker in Enumerable.Range(1, model.Created).Select(n => $"Q{n}Q").Concat(["S1S", "S2S", "S3S"]))
                    if (kept.Contains(marker)) Assert.Contains($"({marker})", text); // the markers of the pages are in the file as they are
                    else Assert.DoesNotContain(marker, text);
            }
        }), maxTest: 100, endSize: 25);

    /// <summary>
    /// The entries of the cross-reference table of a file written without object streams and without updates, read
    /// here rather than by the parser of the library: object number, offset, generation and whether it is in use.
    /// </summary>
    private static Dictionary<int, (long Offset, int Generation, bool InUse)> CrossReferences(byte[] file)
    {
        string text = Encoding.Latin1.GetString(file);
        var startxref = Regex.Match(text, @"startxref\s+(\d+)\s+%%EOF\s*$");
        Assert.True(startxref.Success, "the file does not end with startxref and %%EOF");
        int start = int.Parse(startxref.Groups[1].Value);
        Assert.Equal("xref", text.Substring(start, 4));
        int end = text.IndexOf("trailer", start, StringComparison.Ordinal);
        var tokens = text[(start + 4)..end].Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var entries = new Dictionary<int, (long, int, bool)>();
        for (int i = 0; i < tokens.Length;)
        {
            int first = int.Parse(tokens[i]), count = int.Parse(tokens[i + 1]);
            i += 2;
            for (int n = 0; n < count; n++, i += 3)
            {
                Assert.Matches(@"^\d{10}$", tokens[i]);
                Assert.Matches(@"^\d{5}$", tokens[i + 1]);
                Assert.True(entries.TryAdd(first + n, (long.Parse(tokens[i]), int.Parse(tokens[i + 1]), tokens[i + 2] == "n")), $"object {first + n} twice in the table");
            }
        }
        return entries;
    }

    // ---- text written and extracted again ----

    /// <summary>The characters WinAnsiEncoding gives the standard fonts, without the space and the soft hyphen.</summary>
    private static readonly int[] WinAnsiCharacters =
    [
        .. Enumerable.Range(0x21, 0x5E), .. Enumerable.Range(0xA1, 0x5F).Where(c => c != 0xAD),
        0x20AC, 0x201A, 0x0192, 0x201E, 0x2026, 0x2020, 0x2021, 0x02C6, 0x2030, 0x0160, 0x2039, 0x0152, 0x017D, 0x2018, 0x2019,
        0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x02DC, 0x2122, 0x0161, 0x203A, 0x0153, 0x017E, 0x0178,
    ];

    /// <summary>
    /// The characters of Latin, Greek and Cyrillic and some punctuation that the font shows with a glyph of their own:
    /// characters that share a glyph cannot be told apart in the PDF, and those that need shaping, spaces, controls
    /// and characters that Unicode normalization changes are left out.
    /// </summary>
    private static int[] DisplayableCharacters(PdfTrueTypeFont font)
    {
        var candidates = Enumerable.Range(0x21, 0x5E).Concat(Enumerable.Range(0xA1, 0x2AF - 0xA1)).Concat(Enumerable.Range(0x370, 0x530 - 0x370))
            .Concat(Enumerable.Range(0x2010, 0x2040 - 0x2010)).Append(0x20AC).Append(0x2122)
            .Where(c => font.CanDisplay(c) && !char.IsWhiteSpace((char)c) && !char.IsControl((char)c)
                && char.GetUnicodeCategory((char)c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.OtherNotAssigned)
                && !MiPdf.Text.Shaping.Shaper.NeedsShaping(((char)c).ToString())
                && ((char)c).ToString().Normalize(NormalizationForm.FormKC) == ((char)c).ToString());
        return candidates.GroupBy(c => font.Program.GetGlyphId(c)).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
    }

    /// <summary>Lines of words of the characters, separated by single spaces.</summary>
    private static Gen<string[]> Lines(int[] characters)
    {
        var words = Gen.Choose(1, 8).SelectMany(n => Gen.Elements(characters).ArrayOf(n)).Select(word => string.Concat(word.Select(c => (char)c)));
        var lines = Gen.Choose(1, 6).SelectMany(n => words.ArrayOf(n)).Select(line => string.Join(" ", line));
        return Gen.Choose(1, 5).SelectMany(n => lines.ArrayOf(n));
    }

    /// <summary>Writes the lines one below the other and returns the document saved and read again.</summary>
    private static PdfDocument WriteLines(string[] lines, PdfFont font, double size)
    {
        double width = lines.Max(line => font.GetTextWidth(line, size)) + 40, height = lines.Length * size * 2 + 40;
        var doc = PdfDocument.Create();
        var page = doc.AddPage(new PdfRectangle(0, 0, width, height));
        using (var canvas = page.GetCanvas())
            for (int i = 0; i < lines.Length; i++) canvas.DrawText(lines[i], font, size, 20, height - 20 - (i + 1) * size * 2);
        Assert.Equal(string.Join("\n", lines), page.ExtractText().Trim());
        return PdfDocument.Open(doc.ToArray());
    }

    [Fact]
    public Task TextOfTheStandardFontsIsExtractedAsWritten() =>
        PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(Lines(WinAnsiCharacters), Gen.Choose(6, 30))), input =>
        {
            using var doc = WriteLines(input.Item1, PdfStandardFont.Helvetica, input.Item2);
            Assert.Equal(string.Join("\n", input.Item1), doc.GetPage(1).ExtractText().Trim());
        }), maxTest: 100, endSize: 30);

    [Fact]
    public Task TextOfEmbeddedFontsIsExtractedAsWritten()
    {
        if (TestHelpers.FindSystemFont() is not { } path) return Task.CompletedTask;
        var font = PdfTrueTypeFont.FromFile(path);
        var characters = DisplayableCharacters(font);
        Assert.True(characters.Length > 150, $"{characters.Length} characters");
        return PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(Lines(characters), Gen.Choose(6, 30))), input =>
        {
            using var doc = WriteLines(input.Item1, font, input.Item2);
            Assert.Equal(string.Join("\n", input.Item1), doc.GetPage(1).ExtractText().Trim());
        }), maxTest: 100, endSize: 30);
    }

    // ---- graphics states ----

    /// <summary>Graphics operations of the canvas.</summary>
    private enum Paint { Save, Restore, Transform, Clip, Fill, Stroke, Colors, Line, Opacity, Text, ClipText, Image }

    private static readonly Gen<(Paint Kind, int[] Numbers)> Paints =
        Gen.Zip(Gen.Elements(Enum.GetValues<Paint>()), Gen.Choose(0, 1000).ArrayOf(8), (kind, numbers) => (kind, numbers));

    private static readonly byte[] TwoByTwo = TestHelpers.CreatePng(2, 2, [255, 0, 0, 128, 0, 255, 0, 255, 0, 0, 255, 0, 255, 255, 0, 200], alpha: true);

    /// <summary>Draws the operation; <paramref name="depth"/> counts the states saved and not yet restored.</summary>
    private static void Draw(PdfCanvas c, (Paint Kind, int[] Numbers) paint, ref int depth)
    {
        var n = paint.Numbers;
        double X(int i) => n[i] / 1000.0 * 260 - 30;
        PdfColor Color(int i) => (n[i] % 3) switch
        {
            0 => PdfColor.Gray(n[i + 1] / 1000.0),
            1 => PdfColor.Rgb(n[i + 1] / 1000.0, n[i + 2] / 1000.0, n[i + 3] / 1000.0),
            _ => PdfColor.Cmyk(n[i + 1] / 1000.0, n[i + 2] / 1000.0, n[i + 3] / 1000.0, n[i] / 1000.0),
        };
        switch (paint.Kind)
        {
            case Paint.Save:
                c.SaveState();
                depth++;
                break;
            case Paint.Restore when depth > 0:
                c.RestoreState();
                depth--;
                break;
            case Paint.Transform:
                // also matrices that flip, shear or are singular
                c.Transform(n[0] / 250.0 - 2, n[1] / 500.0 - 1, n[2] / 500.0 - 1, n[3] / 250.0 - 2, X(4), X(5));
                break;
            case Paint.Clip:
                (n[0] % 2 == 0 ? c.Rectangle(X(1), X(2), n[3] / 5.0, n[4] / 5.0) : c.Circle(X(1), X(2), n[3] / 10.0)).Clip(evenOdd: n[5] % 2 == 0);
                break;
            case Paint.Fill:
                c.MoveTo(X(0), X(1)).CurveTo(X(2), X(3), X(4), X(5), X(6), X(7)).ClosePath();
                if (n[0] % 2 == 0) c.Fill(evenOdd: n[1] % 2 == 0);
                else c.FillAndStroke();
                break;
            case Paint.Stroke:
                c.MoveTo(X(0), X(1)).LineTo(X(2), X(3)).LineTo(X(4), X(5)).Stroke();
                break;
            case Paint.Colors:
                c.SetFillColor(Color(0)).SetStrokeColor(Color(4));
                break;
            case Paint.Line:
                c.SetLineWidth(n[0] / 50.0).SetLineCap((LineCap)(n[1] % 3)).SetLineJoin((LineJoin)(n[2] % 3)).SetMiterLimit(1 + n[3] / 100.0);
                if (n[4] % 2 == 0) c.SetDashPattern([1 + n[5] / 100.0, n[6] / 100.0], n[7] / 100.0);
                else c.SetSolidLine();
                break;
            case Paint.Opacity:
                c.SetOpacity(n[0] / 1000.0, n[1] / 1000.0, new[] { "Normal", "Multiply", "Screen", "Difference", "Luminosity" }[n[2] % 5]);
                break;
            case Paint.Text:
                c.DrawText("Text", PdfStandardFont.Helvetica, 1 + n[0] / 20.0, X(1), X(2));
                break;
            case Paint.ClipText:
                // text rendering modes 4 to 7 add the glyphs to the clipping path
                c.BeginText().SetFont(PdfStandardFont.HelveticaBold, 10 + n[0] / 10.0).SetTextRenderingMode((TextRenderingMode)(n[1] % 8))
                    .SetTextPosition(X(2), X(3)).ShowText("Clip").EndText();
                break;
            case Paint.Image:
                c.DrawImage(PdfImage.FromBytes(TwoByTwo), X(0), X(1), n[2] / 5.0 + 1, n[3] / 5.0 + 1);
                break;
        }
    }

    [Fact]
    public Task WhatIsDrawnAfterRestoringTheStateIsNotChangedByWhatWasDrawnBefore()
    {
        var rectangles = Gen.Choose(0, 255).ArrayOf(3).SelectMany(rgb => Gen.Choose(10, 140).ArrayOf(2).SelectMany(at => Gen.Choose(12, 50).ArrayOf(2)
            .Select(size => (Rgb: rgb, X: at[0], Y: at[1], Width: size[0], Height: size[1]))));
        return PropertyTests.Verify(Prop.ForAll(Arb.From(Gen.Zip(Paints.ListOf(), rectangles)), input =>
        {
            var (paints, rect) = input;
            var doc = PdfDocument.Create();
            var page = doc.AddPage(new PdfRectangle(0, 0, 200, 200));
            using (var c = page.GetCanvas())
            {
                int depth = 0;
                c.SaveState();
                foreach (var paint in paints) Draw(c, paint, ref depth);
                for (; depth > 0; depth--) c.RestoreState();
                c.RestoreState();
                // an opaque rectangle in the state of the page
                c.SetFillColor(PdfColor.FromRgb((byte)rect.Rgb[0], (byte)rect.Rgb[1], (byte)rect.Rgb[2]))
                    .Rectangle(rect.X, rect.Y, rect.Width, rect.Height).Fill();
            }
            var options = new PdfRenderOptions { Dpi = 72, Timeout = TestHelpers.Seconds(60) };
            var drawn = PdfRenderer.Render(page, options);
            int i = ((200 - rect.Y - rect.Height / 2) * drawn.Width + rect.X + rect.Width / 2) * 4;
            for (int k = 0; k < 3; k++) Assert.InRange(drawn.Rgba[i + k], rect.Rgb[k] - 1, rect.Rgb[k] + 1);
            Assert.Equal(255, drawn.Rgba[i + 3]);
            // the page read again looks the same
            using var reopened = PdfDocument.Open(doc.ToArray());
            Assert.Equal(drawn.Rgba, PdfRenderer.Render(reopened.GetPage(1), options).Rgba);
        }), maxTest: 100, endSize: 30);
    }

    // ---- helpers ----

    private static void Near(double expected, double actual) => Assert.True(Math.Abs(expected - actual) < 1e-4, $"{actual}, expected {expected}");

    private static void Near(PdfRectangle expected, PdfRectangle actual)
    {
        Near(expected.Left, actual.Left);
        Near(expected.Bottom, actual.Bottom);
        Near(expected.Right, actual.Right);
        Near(expected.Top, actual.Top);
    }
}
