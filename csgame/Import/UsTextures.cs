// Parts follow other people's code, rewritten in C# (licences in csgame/Licenses/THIRD-PARTY-NOTICES.txt):
// - DecodeReroll's DXT1 blocks: AssetStudio's Texture2DDecoder (bcn.cpp, color.h). Copyright (c) 2016 Radu, Copyright (c) 2016-2020 Perfare (MIT);
//   it has them from mikunyan (dxtc.c, color.h). Copyright (c) 2017 Ishotihadus (MIT).
// - ResizeNearest: Pillow's ImagingScaleAffine (Geometry.c). Copyright (c) 1997-2011 by Secret Labs AB, 1995-2011 by Fredrik Lundh and
//   contributors, 2010 by Jeffrey 'Alex' Clark and contributors (MIT-CMU).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KatamariReroll.Import;

/// English "over 10 cm" size-gate lettering.
/// Decodes the nine signs from FILE_01.BIN's PS2 GS uploads (PSMT4 with a
/// 16-colour CLUT), then redraws only the lettering panel of each REROLL sign
/// texture from the PS2 glyph shapes: REROLL's art, arrows, colours and alpha
/// stay. Writes us/textures/<hash>.png (rows bottom-first, as Unity stores
/// them) and manifest.json for Host/UsMode/TextureOverrides. The sign
/// locations ship as us-sign-textures.json; the pixels stay on the disc.
public sealed class UsTextures
{
    const int ImportVersion = 2;
    public Action<string> Log = Console.WriteLine;
    /// REROLL's katamari_Data, for a dump that left payloads there (UnitySideReader).
    public string RerollData;
    UnitySideReader sides;
    /// Signs left as they are: a mod changed the texture, so its lettering can't be found.
    public readonly List<string> Skipped = new();

    /// RGBA8 image; row 0 is the first row in memory.
    sealed class Rgba
    {
        public readonly int W, H;
        public readonly byte[] P;
        public Rgba(int w, int h, byte[] p = null) { W = w; H = h; P = p ?? new byte[w * h * 4]; }
        public int At(int x, int y) => (y * W + x) * 4;
        public Rgba Crop(int x0, int y0, int x1, int y1)
        {
            var r = new Rgba(x1 - x0, y1 - y0);
            for (int y = y0; y < y1; y++) Array.Copy(P, At(x0, y), r.P, r.At(0, y - y0), r.W * 4);
            return r;
        }
        public Rgba Flip()
        {
            var r = new Rgba(W, H);
            for (int y = 0; y < H; y++) Array.Copy(P, At(0, y), r.P, r.At(0, H - 1 - y), W * 4);
            return r;
        }
        public void Paste(Rgba other, int x0, int y0)
        {
            for (int y = 0; y < other.H; y++) Array.Copy(other.P, other.At(0, y), P, At(x0, y + y0), other.W * 4);
        }
        public Rgba Copy() => new(W, H, (byte[])P.Clone());
    }

    // --- PS2 GS memory --------------------------------------------------------

    static int Gs32(int x, int y, int bw) =>
        ((y / 32) * bw + x / 64) * 8192 + ((x >> 3 & 1) + (y >> 3 & 1) * 2 + (x >> 4 & 1) * 4 + (y >> 4 & 1) * 8 + (x >> 5 & 1) * 16) * 256
        + ((y & 7) / 2) * 64 + ((x & 1) + (y & 1) * 2 + (x >> 1 & 1) * 4 + (x >> 2 & 1) * 8) * 4;

    /// Where a PSMT4 pixel lies: the byte, and its half's shift. By the layout in the GS manual: pages of 128x128 pixels and 8 KB,
    /// in them 32 blocks of 32x16, in those four columns of 32x4. Every place in there is made of single bits of x and y;
    /// a column's lower two rows, and each second column, have the halves of every eight pixels changed over.
    static (int Address, int Shift) Psmt4(int x, int y, int bw)
    {
        static int Bit(int value, int bit) => value >> bit & 1;
        int page = y / 128 * Math.Max(1, bw / 2) + x / 128;
        int block = Bit(y, 4) + 2 * Bit(x, 5) + 4 * Bit(y, 5) + 8 * Bit(x, 6) + 16 * Bit(y, 6);
        int column = y / 4 % 4;
        int half = Bit(y, 1) + 2 * (x / 8 % 4) + 8 * Bit(x, 0) + 16 * Bit(y, 0) + 32 * Bit(x, 1) + 64 * (Bit(x, 2) ^ Bit(y, 1) ^ column & 1);
        return (page * 8192 + block * 256 + column * 64 + half / 2, half % 2 * 4);
    }

    static (Rgba Image, JsonArray Sources) DecodePs2(Stream file01, JsonElement recipe)
    {
        var vram = new byte[4 * 1024 * 1024];
        var sources = new JsonArray();
        long payload = recipe.GetProperty("payload_offset").GetInt64();
        foreach (var upload in recipe.GetProperty("uploads").EnumerateArray())
        {
            int Get(string k) => upload.GetProperty(k).GetInt32();
            long offset = payload + upload.GetProperty("offset").GetInt64();
            var raw = UsDisc.ReadAt(file01, offset, Get("length"));
            if (Get("psm") != 0) throw new InvalidDataException("Unexpected sign upload format");
            int w = Get("w"), h = Get("h"), ux = Get("x"), uy = Get("y"), bw = Get("bw"), b = Get("base");
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int at = Gs32(x + ux, y + uy, bw) + b * 256, src = (y * w + x) * 4;
                    for (int k = 0; k < 4; k++) vram[at + k] = raw[src + k];
                }
            sources.Add(new JsonObject { ["offset"] = offset, ["bytes"] = raw.Length, ["sha256"] = UsData.Sha(raw) });
        }
        var t = recipe.GetProperty("tex0");
        int T(string k) => t.GetProperty(k).GetInt32();
        if (T("psm") != 20 || T("cpsm") != 0 || T("csm") != 0 || T("csa") != 0) throw new InvalidDataException("Unexpected sign TEX0 state");
        var colors = new byte[16 * 4];
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 8; x++)
                for (int k = 0; k < 4; k++) colors[(y * 8 + x) * 4 + k] = vram[Gs32(x, y, 1) + T("cbp") * 256 + k];
        int tw = T("w"), th = T("h"), tbw = T("tbw"), tbp = T("tbp");
        var image = new Rgba(tw, th);
        for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                var (at, shift) = Psmt4(x, y, tbw);
                int index = (vram[at + tbp * 256] >> shift) & 15, o = image.At(x, y);
                image.P[o] = colors[index * 4]; image.P[o + 1] = colors[index * 4 + 1]; image.P[o + 2] = colors[index * 4 + 2];
                image.P[o + 3] = (byte)Math.Min(colors[index * 4 + 3] * 255 / 128, 255);
            }
        return (image, sources);
    }

    // --- REROLL textures --------------------------------------------------------

    /// RGBA32 as it is, or DXT1 as Texture2DDecoder rounds it (see the top of this file).
    static Rgba DecodeReroll(byte[] raw, int w, int h, int format)
    {
        if (format == 4) return new Rgba(w, h, raw.AsSpan(0, w * h * 4).ToArray());
        if (format != 10) throw new InvalidDataException($"Unexpected target Unity texture format {format}");
        var image = new Rgba(w, h);
        int blocksX = (w + 3) / 4, blocksY = (h + 3) / 4;
        var c = new int[16]; // r,g,b,a for four colours
        for (int by = 0; by < blocksY; by++)
            for (int bx = 0; bx < blocksX; bx++)
            {
                int at = (by * blocksX + bx) * 8;
                int q0 = BitConverter.ToUInt16(raw, at), q1 = BitConverter.ToUInt16(raw, at + 2);
                void Rgb565(int d, int i) { c[i * 4] = (d >> 8 & 0xf8) | (d >> 13); c[i * 4 + 1] = (d >> 3 & 0xfc) | (d >> 9 & 3); c[i * 4 + 2] = (d << 3 & 0xff) | (d >> 2 & 7); c[i * 4 + 3] = 255; }
                Rgb565(q0, 0); Rgb565(q1, 1);
                for (int k = 0; k < 3; k++)
                {
                    if (q0 > q1) { c[8 + k] = (c[k] * 2 + c[4 + k]) / 3; c[12 + k] = (c[k] + c[4 + k] * 2) / 3; }
                    else { c[8 + k] = (c[k] + c[4 + k]) / 2; c[12 + k] = 0; }
                }
                c[11] = 255; c[15] = 255;
                uint d = BitConverter.ToUInt32(raw, at + 4);
                for (int i = 0; i < 16; i++, d >>= 2)
                {
                    int x = bx * 4 + i % 4, y = by * 4 + i / 4;
                    if (x >= w || y >= h) continue;
                    int o = image.At(x, y), s = (int)(d & 3) * 4;
                    image.P[o] = (byte)c[s]; image.P[o + 1] = (byte)c[s + 1]; image.P[o + 2] = (byte)c[s + 2]; image.P[o + 3] = (byte)c[s + 3];
                }
            }
        return image;
    }

    // --- lettering --------------------------------------------------------------

    static bool Red(byte[] p, int o)
    {
        int r = p[o], g = p[o + 1], b = p[o + 2];
        return r > g + 25 && (r - g) > (g - b) * 0.8;
    }

    static bool[,] RedMask(Rgba image)
    {
        var mask = new bool[image.H, image.W];
        for (int y = 0; y < image.H; y++) for (int x = 0; x < image.W; x++) mask[y, x] = Red(image.P, image.At(x, y));
        return mask;
    }

    static (int X0, int Y0, int X1, int Y1) TextBounds(Rgba readable)
    {
        var mask = RedMask(readable);
        // Exclude the continuous red side rails. Arrows and measurement text form
        // separate row groups; the bottom group contains the whole measurement.
        var rows = new List<int>();
        for (int y = 0; y < readable.H; y++)
        {
            int sum = 0;
            for (int x = 4; x < readable.W - 4; x++) if (mask[y, x]) sum++;
            if (sum > 2) rows.Add(y);
        }
        var groups = new List<List<int>>();
        foreach (var row in rows)
        {
            if (groups.Count == 0 || row - groups[^1][^1] > 1) groups.Add(new List<int>());
            groups[^1].Add(row);
        }
        groups = groups.Where(g => g.Count >= 3).ToList();
        if (groups.Count < 2) throw new InvalidDataException("Could not separate arrows from sign lettering");
        var group = groups[^1];
        int gutter = readable.W == 130 && readable.H == 114 ? 1 : 0;
        return (3 + gutter, group[0] - 1, readable.W - 3 - gutter, group[^1] + 2);
    }

    /// Pillow's Image.resize(NEAREST), pixel for pixel: it adds the step up from one pixel to the next, as ImagingScaleAffine does.
    static bool[,] ResizeNearest(bool[,] source, int width, int height)
    {
        int sh = source.GetLength(0), sw = source.GetLength(1);
        double ax = (double)sw / width, ay = (double)sh / height;
        var xs = new int[width];
        double xo = ax * 0.5;
        for (int x = 0; x < width; x++) { xs[x] = xo < 0 ? -1 : (int)xo; xo += ax; }
        var result = new bool[height, width];
        double yo = ay * 0.5;
        for (int y = 0; y < height; y++)
        {
            int yi = yo < 0 ? -1 : (int)yo;
            for (int x = 0; x < width; x++) result[y, x] = yi >= 0 && yi < sh && xs[x] >= 0 && xs[x] < sw && source[yi, xs[x]];
            yo += ay;
        }
        return result;
    }

    /// numpy.median of one channel (mean of the middle pair for an even count).
    static double Median(List<byte> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + (double)sorted[n / 2]) / 2;
    }

    static double[] RedMedian(Rgba image)
    {
        var channels = new[] { new List<byte>(), new List<byte>(), new List<byte>() };
        for (int i = 0; i < image.W * image.H; i++)
            if (Red(image.P, i * 4)) for (int k = 0; k < 3; k++) channels[k].Add(image.P[i * 4 + k]);
        if (channels[0].Count == 0) return new[] { double.NaN, double.NaN, double.NaN };
        return channels.Select(Median).ToArray();
    }

    sealed record Composite(Rgba Image, (int X0, int Y0, int X1, int Y1) RawBox, JsonObject Metadata, bool[,] Mask, byte[] Ink, byte[] Paper, (int X0, int Y0, int X1, int Y1) GlyphBox);

    /// Keep REROLL art/alpha; reconstruct only the lettering from PS2 glyphs.
    static Composite CompositeLettering(Rgba original, Rgba ps2)
    {
        var target = original.Flip();
        var source = ps2.Flip();
        var glyphBox = TextBounds(target);
        var (sx0, sy0, sx1, sy1) = TextBounds(source);
        var sourceRed = RedMask(source);
        var sourceMask = new bool[sy1 - sy0, sx1 - sx0];
        for (int y = sy0; y < sy1; y++) for (int x = sx0; x < sx1; x++) sourceMask[y - sy0, x - sx0] = sourceRed[y, x];
        // Re-rasterize the original stepped glyph contours with nearest sampling.
        int mw = glyphBox.X1 - glyphBox.X0, mh = glyphBox.Y1 - glyphBox.Y0;
        var mask = ResizeNearest(sourceMask, mw, mh);
        var data = target.Copy();
        var inkChannels = new[] { new List<byte>(), new List<byte>(), new List<byte>() };
        for (int y = glyphBox.Y0; y < glyphBox.Y1; y++)
            for (int x = glyphBox.X0; x < glyphBox.X1; x++)
            {
                int o = data.At(x, y);
                if (Red(data.P, o)) for (int k = 0; k < 3; k++) inkChannels[k].Add(data.P[o + k]);
            }
        if (inkChannels[0].Count == 0) throw new InvalidDataException("No REROLL foreground colour");
        var ink = inkChannels.Select(c => (byte)Median(c)).ToArray();
        // Sample the clean gap below the arrows for the panel's paper colour.
        var counts = new Dictionary<(byte, byte, byte), int>();
        var firstSeen = new List<(byte, byte, byte)>();
        for (int y = Math.Max(0, glyphBox.Y0 - 3); y < glyphBox.Y0; y++)
            for (int x = glyphBox.X0; x < glyphBox.X1; x++)
            {
                int o = data.At(x, y);
                if (Red(data.P, o)) continue;
                var key = (data.P[o], data.P[o + 1], data.P[o + 2]);
                if (counts.TryGetValue(key, out int n)) counts[key] = n + 1;
                else { counts[key] = 1; firstSeen.Add(key); }
            }
        if (counts.Count == 0) throw new InvalidDataException("No clean panel background below arrows");
        var best = firstSeen[0];
        foreach (var key in firstSeen) if (counts[key] > counts[best]) best = key;
        var paper = new[] { best.Item1, best.Item2, best.Item3 };
        // Clear the entire text panel, three fringe rows above and below.
        var box = (X0: glyphBox.X0, Y0: Math.Max(0, glyphBox.Y0 - 3), X1: glyphBox.X1, Y1: Math.Min(target.H, glyphBox.Y1 + 3));
        for (int y = box.Y0; y < box.Y1; y++)
            for (int x = box.X0; x < box.X1; x++) { int o = data.At(x, y); data.P[o] = paper[0]; data.P[o + 1] = paper[1]; data.P[o + 2] = paper[2]; }
        for (int y = 0; y < mh; y++)
            for (int x = 0; x < mw; x++)
                if (mask[y, x]) { int o = data.At(glyphBox.X0 + x, glyphBox.Y0 + y); data.P[o] = ink[0]; data.P[o + 1] = ink[1]; data.P[o + 2] = ink[2]; }
        var result = data.Flip();
        int height = original.H;
        var rawBox = (box.X0, height - box.Y1, box.X1, height - box.Y0);
        var rawGlyphBox = (glyphBox.X0, height - glyphBox.Y1, glyphBox.X1, height - glyphBox.Y0);
        // Bottom-first rows, packed big-endian, as numpy.packbits.
        var bits = new byte[(mw * mh + 7) / 8];
        for (int y = 0; y < mh; y++)
            for (int x = 0; x < mw; x++)
                if (mask[mh - 1 - y, x]) { int i = y * mw + x; bits[i / 8] |= (byte)(0x80 >> (i % 8)); }
        JsonArray Box((int, int, int, int) b) => new(b.Item1, b.Item2, b.Item3, b.Item4);
        var metadata = new JsonObject
        {
            ["ink"] = new JsonArray(ink.Select(v => (JsonNode)(int)v).ToArray()), ["paper"] = new JsonArray(paper.Select(v => (JsonNode)(int)v).ToArray()),
            ["readable_text_box"] = Box(box), ["readable_glyph_box"] = Box(glyphBox), ["glyph_box"] = Box(rawGlyphBox),
            ["glyph_mask"] = new JsonObject { ["width"] = mw, ["height"] = mh, ["row_order"] = "unity_bottom_first", ["bit_order"] = "big", ["bits_base64"] = Convert.ToBase64String(bits) },
        };
        return new Composite(result, rawBox, metadata, mask, ink, paper, rawGlyphBox);
    }

    /// The cleared panel must be exactly paper plus the new glyphs: no original lettering left.
    static void CheckResidualInk(Composite c)
    {
        var (bx0, by0, bx1, by1) = c.RawBox;
        var (gx0, gy0, gx1, gy1) = c.GlyphBox;
        int mh = c.Mask.GetLength(0);
        for (int y = by0; y < by1; y++)
            for (int x = bx0; x < bx1; x++)
            {
                bool glyph = x >= gx0 && x < gx1 && y >= gy0 && y < gy1 && c.Mask[mh - 1 - (y - gy0), x - gx0];
                var want = glyph ? c.Ink : c.Paper;
                int o = c.Image.At(x, y);
                if (c.Image.P[o] != want[0] || c.Image.P[o + 1] != want[1] || c.Image.P[o + 2] != want[2])
                    throw new InvalidDataException("Original lettering remains in a US sign");
            }
    }

    // --- PNG ------------------------------------------------------------------

    static readonly uint[] crcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> be = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(be, data.Length);
        output.Write(be);
        var typed = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(typed, 0);
        data.CopyTo(typed, 4);
        output.Write(typed);
        uint crc = 0xFFFFFFFF;
        foreach (var b in typed) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(be, crc ^ 0xFFFFFFFF);
        output.Write(be);
    }

    static void WritePng(string path, Rgba image)
    {
        using var output = File.Create(path);
        output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, image.W);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.H);
        header[8] = 8; header[9] = 6; // 8-bit RGBA
        Chunk(output, "IHDR", header);
        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true))
            for (int y = 0; y < image.H; y++) { z.WriteByte(0); z.Write(image.P, image.At(0, y), image.W * 4); }
        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", Array.Empty<byte>());
    }

    // --- entry ------------------------------------------------------------------

    static JsonDocument Recipes()
    {
        using var stream = typeof(UsTextures).Assembly.GetManifestResourceStream("us-sign-textures.json")
            ?? throw new InvalidOperationException("us-sign-textures.json is not embedded");
        return JsonDocument.Parse(stream);
    }

    static string ManifestKey(string serialized, string pathId) => $"{serialized}:{ObjectId.Text(ObjectId.Parse(pathId))}";

    public JsonObject Run(UsDisc disc, string dumpRoot, string outDir)
    {
        Directory.CreateDirectory(outDir);
        using var recipes = Recipes();
        var ps2 = new Dictionary<string, (Rgba Image, JsonArray Sources)>();
        using (var file01 = disc.Open("FILE_01.BIN"))
            foreach (var recipe in recipes.RootElement.GetProperty("ps2").EnumerateObject())
                ps2[recipe.Name] = DecodePs2(file01, recipe.Value);
        var grouped = new SortedDictionary<(string File, string Cab, string PathId), List<(string Model, int[] Box)>>();
        foreach (var t in recipes.RootElement.GetProperty("targets").EnumerateArray())
        {
            var key = (t[1].GetString(), t[2].GetString(), t[3].GetString());
            if (!grouped.TryGetValue(key, out var list)) grouped[key] = list = new();
            list.Add((t[0].GetString(), t[4].ValueKind == JsonValueKind.Null ? null : t[4].EnumerateArray().Select(v => v.GetInt32()).ToArray()));
        }
        var textures = new JsonObject();
        // One source's dump at a time: `grouped` is sorted by file.
        JsonDocument document = null;
        string opened = null;
        var objects = new Dictionary<string, JsonElement>();
        try
        {
            void Sign(string file, string cab, string pathId, List<(string Model, int[] Box)> targets)
            {
                if (file != opened)
                {
                    objects.Clear();
                    document?.Dispose();
                    document = null;
                    // The last source's image copies (up to 38 MB each, a dozen
                    // a sign) would otherwise pile up to 2 GB before a collection.
                    GC.Collect();
                    document = UsData.ReadDump(Path.Combine(dumpRoot, file));
                    opened = file;
                    foreach (var o in document.RootElement.GetProperty("objects").EnumerateArray())
                        if (o.GetProperty("t").GetString() == "Texture2D") objects[ObjectId.Plain(o.GetProperty("id").GetString())] = o;
                }
                var side = objects[pathId].GetProperty("side");
                int width = side.GetProperty("width").GetInt32(), height = side.GetProperty("height").GetInt32(), format = side.GetProperty("format").GetInt32();
                // A setup build leaves the payload in REROLL's files ("ref").
                var raw = side.TryGetProperty("data", out var sideFile)
                    ? File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.Combine(dumpRoot, file)), sideFile.GetString()))
                    : (sides ??= new UnitySideReader(RerollData ?? throw new InvalidOperationException("RerollData is needed for a graph-only dump")))
                        .Read(UnitySideReader.Locator(Path.GetDirectoryName(file), cab, pathId, side.GetProperty("ref").GetString(),
                            // Where it is: else the reader parses, and keeps, each mission's whole object table.
                            side.TryGetProperty("at", out var at) ? (at.GetInt64(), side.GetProperty("size").GetInt64()) : null))
                      ?? throw new InvalidDataException($"No texture data for {file}:{pathId}");
                var original = DecodeReroll(raw, width, height, format);
                var result = original.Copy();
                var edits = new JsonArray();
                foreach (var (model, box) in targets)
                {
                    var crop = box != null ? original.Crop(box[0], box[1], box[2], box[3]) : original;
                    // Both disc palettes are decoded; pick the one nearest REROLL's ink.
                    var targetInk = RedMedian(crop);
                    int palette = 0; double bestDistance = double.PositiveInfinity;
                    for (int p = 0; p < 2; p++)
                    {
                        var m = RedMedian(ps2[$"{model}:{p}"].Image);
                        double d = Math.Sqrt(Enumerable.Range(0, 3).Sum(k => (m[k] - targetInk[k]) * (m[k] - targetInk[k])));
                        if (p == 0 || d < bestDistance) { bestDistance = d; palette = p; }
                    }
                    var (english, sources) = ps2[$"{model}:{palette}"];
                    var composite = CompositeLettering(crop, english);
                    CheckResidualInk(composite);
                    result.Paste(composite.Image, box?[0] ?? 0, box?[1] ?? 0);
                    var edit = new JsonObject
                    {
                        ["model"] = model, ["crop"] = box != null ? new JsonArray(box.Select(v => (JsonNode)v).ToArray()) : null,
                        ["lettering_box"] = new JsonArray(composite.RawBox.X0, composite.RawBox.Y0, composite.RawBox.X1, composite.RawBox.Y1),
                        ["ps2_palette"] = palette, ["ps2_sources"] = sources.DeepClone(), ["alternate_palette_sources"] = ps2[$"{model}:{1 - palette}"].Sources.DeepClone(),
                    };
                    foreach (var (k, v) in composite.Metadata) edit[k] = v.DeepClone();
                    edits.Add(edit);
                }
                for (int i = 3; i < result.P.Length; i += 4)
                    if (result.P[i] != original.P[i]) throw new InvalidDataException("Texture dimensions/alpha changed");
                var key = ManifestKey(cab, pathId);
                var filename = UsData.Sha(key).Substring(0, 24) + ".png";
                var target = Path.Combine(outDir, filename);
                WritePng(target, result);
                textures[key] = new JsonObject
                {
                    ["file"] = filename, ["serialized_file"] = cab, ["path_id"] = pathId, ["width"] = width, ["height"] = height,
                    ["unity_format"] = format, ["mips"] = side.GetProperty("mips").GetInt32(), ["source_sha256"] = UsData.Sha(raw),
                    ["output_sha256"] = UsData.FileSha(target), ["edits"] = edits,
                };
            }
            foreach (var ((file, cab, pathId), targets) in grouped)
                try { Sign(file, cab, pathId, targets); }
                // The disc was checked before (UsImport.Verify), so it is REROLL's side. Only this sign is lost, not the
                // voices and films that are imported after it. A file that can't be read still stops the import.
                catch (Exception e) when (e is InvalidDataException or KeyNotFoundException or ArgumentException or IndexOutOfRangeException)
                {
                    Skipped.Add(ManifestKey(cab, pathId));
                    Log($"US textures {file}:{pathId}: left out, this copy's sign isn't REROLL's own ({e.Message})");
                }
        }
        finally { document?.Dispose(); }
        var manifest = new JsonObject
        {
            ["disc_file_sha256"] = disc.Sha256("FILE_01.BIN"), ["format_version"] = 1, ["import_version"] = ImportVersion,
            ["row_order"] = "unity_bottom_first", ["textures"] = textures,
        };
        if (Skipped.Count > 0) manifest["left_out"] = new JsonArray(Skipped.Select(key => (JsonNode)JsonValue.Create(key)).ToArray());
        // Publish the manifest last: readers only see complete PNGs.
        UsData.WriteJson(Path.Combine(outDir, "manifest.json"), manifest);
        Log($"US textures: {textures.Count} REROLL textures with English sign lettering" + (Skipped.Count > 0 ? $", {Skipped.Count} left as they are" : ""));
        return manifest;
    }
}
