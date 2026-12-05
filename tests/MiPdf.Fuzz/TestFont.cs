using System.Buffers.Binary;
using System.Text;

namespace MiPdf.Fuzz;

/// <summary>
/// A small TrueType font made in code, so that the seeds exercise font parsing, subsetting and rendering without a
/// font whose license would have to be observed: five shapes (box, triangle, diamond, circle with curves, ring with
/// two contours) and a composite glyph, for the space, the digits and the letters.
/// </summary>
internal static class TestFont
{
    private const int Advance = 600;

    public static byte[] Create()
    {
        (int X, int Y, bool On)[] Box(int x0, int y0, int x1, int y1) => [(x0, y0, true), (x0, y1, true), (x1, y1, true), (x1, y0, true)];
        (int X, int Y, bool On)[] Circle(int cx, int cy, int r) =>
        [
            (cx, cy - r, true), (cx - r, cy - r, false), (cx - r, cy, true), (cx - r, cy + r, false),
            (cx, cy + r, true), (cx + r, cy + r, false), (cx + r, cy, true), (cx + r, cy - r, false),
        ];

        // glyph ids: 0 .notdef, 1 space, 2 box, 3 triangle, 4 diamond, 5 circle, 6 ring, 7 composite (circle and box)
        var glyphs = new List<byte[]>
        {
            Simple(Box(50, 0, 550, 700), Enumerable.Reverse(Box(100, 50, 500, 650)).ToArray()),
            Array.Empty<byte>(),
            Simple(Box(50, 0, 550, 700)),
            Simple([(50, 0, true), (300, 700, true), (550, 0, true)]),
            Simple([(300, 0, true), (50, 350, true), (300, 700, true), (550, 350, true)]),
            Simple(Circle(300, 350, 250)),
            Simple(Circle(300, 350, 250), Enumerable.Reverse(Circle(300, 350, 120)).ToArray()),
            Composite(circle: 5, box: 2),
        };
        int numGlyphs = glyphs.Count;

        var glyf = new MemoryStream();
        var loca = new MemoryStream();
        foreach (var glyph in glyphs)
        {
            Write16(loca, (int)(glyf.Length / 2));
            glyf.Write(glyph);
            while (glyf.Length % 4 != 0) glyf.WriteByte(0);
        }
        Write16(loca, (int)(glyf.Length / 2));

        var head = new MemoryStream();
        Write32(head, 0x00010000); Write32(head, 0x00010000); Write32(head, 0); Write32(head, 0x5F0F3CF5);
        Write16(head, 0x000B); Write16(head, 1000);
        Write32(head, 0); Write32(head, 0); Write32(head, 0); Write32(head, 0); // created, modified
        Write16(head, 25); Write16(head, 0); Write16(head, 650); Write16(head, 750); // bounding box of all glyphs
        Write16(head, 0); Write16(head, 8); Write16(head, 2); Write16(head, 0); Write16(head, 0); // short loca

        var hhea = new MemoryStream();
        Write32(hhea, 0x00010000); Write16(hhea, 800); Write16(hhea, -200); Write16(hhea, 0); Write16(hhea, Advance);
        Write16(hhea, 0); Write16(hhea, 0); Write16(hhea, 650); Write16(hhea, 1); Write16(hhea, 0); Write16(hhea, 0);
        for (int i = 0; i < 5; i++) Write16(hhea, 0);
        Write16(hhea, numGlyphs);

        var maxp = new MemoryStream();
        Write32(maxp, 0x00010000); Write16(maxp, numGlyphs); Write16(maxp, 16); Write16(maxp, 2); Write16(maxp, 12);
        Write16(maxp, 2); Write16(maxp, 2);
        for (int i = 0; i < 6; i++) Write16(maxp, 0);
        Write16(maxp, 2); Write16(maxp, 1);

        var hmtx = new MemoryStream();
        for (int i = 0; i < numGlyphs; i++) { Write16(hmtx, Advance); Write16(hmtx, 50); }

        var os2 = new MemoryStream();
        Write16(os2, 4); Write16(os2, Advance); Write16(os2, 400); Write16(os2, 5); Write16(os2, 0); // fsType 0: installable
        for (int i = 0; i < 11; i++) Write16(os2, 0);
        os2.Write(new byte[10 + 16]); // panose, Unicode ranges
        os2.Write("NONE"u8);
        Write16(os2, 0x40); Write16(os2, 0x20); Write16(os2, 0x7A); // regular, first and last character
        Write16(os2, 800); Write16(os2, -200); Write16(os2, 0); Write16(os2, 800); Write16(os2, 200);
        Write32(os2, 1); Write32(os2, 0); // Latin 1 code page
        Write16(os2, 500); Write16(os2, 700); Write16(os2, 0); Write16(os2, 0x20); Write16(os2, 1);

        var post = new MemoryStream();
        Write32(post, 0x00030000); Write32(post, 0); Write16(post, -100); Write16(post, 50);
        for (int i = 0; i < 5; i++) Write32(post, 0);

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["OS/2"] = os2.ToArray(), ["cmap"] = Cmap(), ["glyf"] = glyf.ToArray(), ["head"] = head.ToArray(),
            ["hhea"] = hhea.ToArray(), ["hmtx"] = hmtx.ToArray(), ["loca"] = loca.ToArray(), ["maxp"] = maxp.ToArray(),
            ["name"] = Names(), ["post"] = post.ToArray(),
        };

        var font = new MemoryStream();
        int count = tables.Count, power = 1, log = 0;
        while (power * 2 <= count) { power *= 2; log++; }
        Write32(font, 0x00010000); Write16(font, count); Write16(font, power * 16); Write16(font, log); Write16(font, count * 16 - power * 16);
        int offset = 12 + 16 * count;
        foreach (var (tag, data) in tables)
        {
            font.Write(Encoding.ASCII.GetBytes(tag));
            Write32(font, (int)Checksum(data));
            Write32(font, offset);
            Write32(font, data.Length);
            offset += (data.Length + 3) & ~3;
        }
        int headOffset = 0;
        foreach (var (tag, data) in tables)
        {
            if (tag == "head") headOffset = (int)font.Length;
            font.Write(data);
            while (font.Length % 4 != 0) font.WriteByte(0);
        }
        var bytes = font.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(headOffset + 8), unchecked(0xB1B0AFBA - Checksum(bytes)));
        return bytes;
    }

    private static byte[] Simple(params (int X, int Y, bool On)[][] contours)
    {
        var points = contours.SelectMany(c => c).ToList();
        var flags = new MemoryStream();
        var xs = new MemoryStream();
        var ys = new MemoryStream();
        int lastX = 0, lastY = 0;
        foreach (var (x, y, on) in points)
        {
            // the short and the repeated forms of the coordinates, as font tools write them
            int flag = on ? 1 : 0, dx = x - lastX, dy = y - lastY;
            if (dx == 0) flag |= 0x10;
            else if (Math.Abs(dx) < 256) { flag |= 0x02 | (dx > 0 ? 0x10 : 0); xs.WriteByte((byte)Math.Abs(dx)); }
            else Write16(xs, dx);
            if (dy == 0) flag |= 0x20;
            else if (Math.Abs(dy) < 256) { flag |= 0x04 | (dy > 0 ? 0x20 : 0); ys.WriteByte((byte)Math.Abs(dy)); }
            else Write16(ys, dy);
            flags.WriteByte((byte)flag);
            (lastX, lastY) = (x, y);
        }
        var glyph = new MemoryStream();
        Write16(glyph, contours.Length);
        Write16(glyph, points.Min(p => p.X)); Write16(glyph, points.Min(p => p.Y));
        Write16(glyph, points.Max(p => p.X)); Write16(glyph, points.Max(p => p.Y));
        int end = -1;
        foreach (var contour in contours) Write16(glyph, end += contour.Length);
        Write16(glyph, 0); // no instructions
        glyph.Write(flags.ToArray());
        glyph.Write(xs.ToArray());
        glyph.Write(ys.ToArray());
        return glyph.ToArray();
    }

    private static byte[] Composite(int circle, int box)
    {
        var glyph = new MemoryStream();
        Write16(glyph, -1);
        Write16(glyph, 25); Write16(glyph, 0); Write16(glyph, 650); Write16(glyph, 750);
        // the circle at half size (word arguments, a scale), then the box moved (byte arguments)
        Write16(glyph, 0x0001 | 0x0002 | 0x0008 | 0x0020); Write16(glyph, circle); Write16(glyph, 0); Write16(glyph, 0); Write16(glyph, 0x2000);
        Write16(glyph, 0x0002); Write16(glyph, box); glyph.WriteByte(100); glyph.WriteByte(50);
        return glyph.ToArray();
    }

    /// <summary>Format 4 (Windows, Unicode BMP): the space by a delta, digits and letters through the glyph id array.</summary>
    private static byte[] Cmap()
    {
        var ranges = new (int Start, int End)[] { ('0', '9'), ('A', 'Z'), ('a', 'z') };
        int segments = 2 + ranges.Length;
        var ids = new List<int>();
        var table = new MemoryStream();
        Write16(table, 4); Write16(table, 0); Write16(table, 0); // length is set below
        int power = 1, log = 0;
        while (power * 2 <= segments) { power *= 2; log++; }
        Write16(table, segments * 2); Write16(table, power * 2); Write16(table, log); Write16(table, segments * 2 - power * 2);
        Write16(table, ' ');
        foreach (var (_, end) in ranges) Write16(table, end);
        Write16(table, 0xFFFF);
        Write16(table, 0);
        Write16(table, ' ');
        foreach (var (start, _) in ranges) Write16(table, start);
        Write16(table, 0xFFFF);
        Write16(table, 1 - ' ');
        foreach (var _ in ranges) Write16(table, 0);
        Write16(table, 1);
        Write16(table, 0);
        for (int s = 0; s < ranges.Length; s++)
        {
            Write16(table, 2 * (segments - 1 - s) + 2 * ids.Count);
            for (int c = ranges[s].Start; c <= ranges[s].End; c++) ids.Add(2 + (c - ranges[s].Start) % 6);
        }
        Write16(table, 0);
        foreach (int id in ids) Write16(table, id);
        var subtable = table.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(subtable.AsSpan(2), (ushort)subtable.Length);

        var cmap = new MemoryStream();
        Write16(cmap, 0); Write16(cmap, 1); Write16(cmap, 3); Write16(cmap, 1); Write32(cmap, 12);
        cmap.Write(subtable);
        return cmap.ToArray();
    }

    private static byte[] Names()
    {
        var names = new (int Id, string Text)[] { (1, "miPDFlib Fuzz"), (2, "Regular"), (4, "miPDFlib Fuzz Regular"), (6, "miPDFlibFuzz-Regular") };
        var strings = new MemoryStream();
        var table = new MemoryStream();
        Write16(table, 0); Write16(table, names.Length); Write16(table, 6 + 12 * names.Length);
        foreach (var (id, text) in names)
        {
            var value = Encoding.BigEndianUnicode.GetBytes(text);
            Write16(table, 3); Write16(table, 1); Write16(table, 0x409); Write16(table, id);
            Write16(table, value.Length); Write16(table, (int)strings.Length);
            strings.Write(value);
        }
        table.Write(strings.ToArray());
        return table.ToArray();
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            uint word = 0;
            for (int k = 0; k < 4; k++) word = (word << 8) | (i + k < data.Length ? data[i + k] : 0u);
            sum = unchecked(sum + word);
        }
        return sum;
    }

    private static void Write16(Stream s, int value)
    {
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)value);
    }

    private static void Write32(Stream s, int value)
    {
        Write16(s, value >> 16);
        Write16(s, value);
    }
}
