using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KatamariReroll.Import;

/// US English text from the player's US PS2 disc, over REROLL's own table.
/// Reads the executable's embedded pools and
/// names, FILE_01.BIN's external pools, item descriptions and two reviewed UI
/// labels. Writes us/text/manifest.json; every uncertain record keeps REROLL's.
/// Only locations and hashes live here; the wording stays on the player's disc.
public sealed class UsText
{
    const RegexOptions Opts = RegexOptions.CultureInvariant;
    static readonly Regex Tag = new(@"\{[^{}]*\}|<[^<>]*>", Opts);
    static readonly Regex ValidTag = new(@"\{(?:\^[0-9]{1,2}|#[0-7]|\?[0-9]|\+[0-9]|\$[tsakfdmwrpczyblengh]|&[an0-3estdfgh]|[0-9]+(?::[^{}]+)?)\}", Opts);
    static readonly Regex Ids = new("@m([^@]+)@", Opts);
    static readonly Regex Slot = new(@"\{\d+(?::[^{}]+)?\}", Opts);
    static readonly Regex Protected = new(@"\{[0-9]+(?::[^{}]+)?\}", Opts);
    static readonly Regex Spaces = new(@"\s+", Opts);
    // Verified USA ELF virtual addresses; locations are metadata, never retail text.
    const uint PoolDescriptor = 0x27EA90, File01Lba = 905152, NameBase = 0x1DF6B8, CommonPoolAddress = 0x4962F0;
    static readonly (int Index, long Offset, int Length)[] DescriptionRecipes =
        { (194, 756975552, 162), (821, 783080576, 112), (985, 786678464, 144), (1126, 791241616, 70), (1203, 793029712, 146), (1392, 797539824, 146), (1465, 801488416, 122) };

    sealed record Review(string Original, string Candidate, (int First, int End, string Token)[] Slots, string Stream = null);
    // Independently reviewed original MsgSys face/colour and logical-button mappings.
    static readonly Dictionary<string, Review> ReviewedRecords = new()
    {
        ["KG_C_URS_009"] = new("0c46f9dc4f56a36ece2e6ca6fc16807788baca76ec33ac9b9e21fabf1f199e59", "91d8d8af6a9942fd72e37c08ccfe730f4e09fcfec37e6881840af5c26f5c368e", new (int, int, string)[0]),
        ["KG_O_RSL_037"] = new("99ef405cd9a72f24006e623357704b90934ddbbf92124fd9ef3e07507bb2dc04", "f8dade02ce4a392b02c7a2afe120c3b6afcdf4c3802c6e9c649d54c1703d172a", new (int, int, string)[0]),
        ["KG_O_VSM_010"] = new("a75ea17095536f5b332afe155ca1e0f60d9b8d1abe9002319d0776ce8c21c7c9", "b9cb842b9e9b1cec84505c30b4d6a5d22e77fe372e16ab3566c803e965791c7f", new (int, int, string)[0]),
        ["KG_C_NRT_010"] = new("2445bc114b5aa1760aa793528840f518363fd042f2b1a28e33449e32534f6858", "f5dbd52f2fe2f4989417db670930854534c281f21dc3ca25ec4da18880aab241", new[] { (68, 69, "{0}"), (73, 80, "") }),
        ["KG_O_MSC_055"] = new("75b3c87feced0873c9d2c23cb2a0d732797a3d88eefe6165d3efc05e6b2ad48a", "09beff2649ccdd46bf58ceda8419f0caf4bca709069abd280b73c4b1afc53b6f", new[] { (8, 25, "{5}"), (60, 61, "{6}") }),
        ["KG_O_MSC_063"] = new("28c41d9781cb853e9c64cfb163866fc29dd30bc84457b68c0b860c87aa85c005", "250b5ca92aca2c08e854ca92a81095ed0bdb7439112668bf65ffbbe66e1bdcd8", new[] { (10, 11, "{7}") }),
        ["KG_O_MSC_064"] = new("97ebbb911681d2ad2a19d359e702aabba759944a1cac3c814238d902170409cc", "0c931f7ba3e555c172bc9b81e859ea6d5dcbdc30a26aadbb0cb7a50423643221", new[] { (10, 19, "{3}"), (23, 32, "{4}") }),
        ["KG_O_SLC_232"] = new("b0ccf99fee5f52ef529557abb098fb3a75eed84ae3721ff2148732c590fc3ea9", "acc1a089bf1cfaa5df63d6ff556a25e7bd6832a2ceaf0b5e09c749aa18ac0ac6", new[] { (86, 95, "{3}"), (99, 108, "{4}") }),
        ["KG_O_TTR_011"] = new("38b2ad0794695b0e10d5d1468f7565586e1ce11d4ebfdd7b15ed48206ac7987c", "ca37c77864e179fa95d32bb0c4c2b6069765455db639baf3ae86916ec4dd7cbf", new[] { (72, 85, "{2}"), (97, 107, "{1}") }),
        ["KG_S_CMM_004"] = new("c57eaebfb76d82bef975893d7f62964e9198065cc84e4be08f8aa89f3e33d4fb", "b4fdc08bd916220b42665b85ade0f88fb7a3aad930d6594973e4b470ac2b5053", new[] { (50, 54, "") }),
        ["KG_O_TTR_051"] = new("005328920a18fc631eff22905a49fbd7d187202ee784e4ef59b0e9e1ebc8a05d", "0928b5d2a4c5b7cc6ca0b9668dd31449dc90f6234848ac19ebfd4008b9f41138", new[] { (30, 31, "") }),
        ["KG_C_NRT_002"] = new("93fd178d7d68bec05fc3c7ca6da154b0d45b1319f8033f94082588a25b9f1b17", "5cba72830b5329c81656504d496a4a7621a0d6d0cac20ad10c6bae2788696804", new[] { (69, 69, "{#1}") }, "6fd0364eac4a704e12c22708a576383d9438490a1463813d4eea5bc4d14e2a00"),
        ["KG_O_GMO_023"] = new("d8e264fe4f63156f1d9020530521ff79c3d54703474eae38feb4c1d26a9d6e5b", "b3937efcab4b0837b4de55f8cd8f478f9c7ddb325964f27caacf771f3432830c", new[] { (37, 38, "") }),
    };

    sealed record Boundary(string Original, string Stream, int First, int End, bool OriginalWrapping = false);
    // Independently reviewed source page/face boundaries.
    static readonly Dictionary<string, Boundary> ReviewedBoundaries = new()
    {
        ["KG_O_GMO_037"] = new("f07ff157d0a147a139db62af369d548cece33439ee7f8f5725b89a3a60b73bb4", "b60043c1a322a3d205cbe5d555615d2cd5c782e2f9e64dbe036006d3eca4892b", 28, 36),
        ["KG_O_GMO_038"] = new("695662f72d73167a19038086d6b7082f0711d10420186209dd6e48d9b88ccb40", "b60043c1a322a3d205cbe5d555615d2cd5c782e2f9e64dbe036006d3eca4892b", 36, 92),
        ["KG_O_SLC_134"] = new("db219234c0749931c287398948c770dcbfda911c56cf1e49d9fb5474def04e28", "c7f1cd4ddf544ff1dcec7aa0a0d726a69777cb549804093d1aafc6d0b561b08d", 384, 434),
        ["KG_O_SLC_137"] = new("c3051c4df329ad73fdfaedc6f75bbc649750a9d216f123c0facc6f52d7bc1bf8", "6d92295b16f5ebc9270ff56e28db52574f8093a4427dc8a3398563aed37a4232", 112, 214, true),
        ["KG_O_SLC_143"] = new("5881fc5f1e2731e95c7fd2feea58bea803d66d4d4573ba204d976bfc06d2fd96", "59a53c0887190d63f1e73608f76de6b7fb69e5d5c3e625efcf27f7e759e51931", 113, 214, true),
        ["KG_O_SLC_149"] = new("8328e1be12c9bea36f2b6e67158c943c4b3df0047c076b1b0feb63f6896f3918", "9444dff69330f142169bf2e33a6987ab932e4c1d9d776490ffdfb356ab573a04", 138, 240, true),
        ["KG_O_SLC_155"] = new("8328e1be12c9bea36f2b6e67158c943c4b3df0047c076b1b0feb63f6896f3918", "f2243462b302d32970b7a7fad76c2fdce79158c543474fb779fb9d360b96129f", 130, 232, true),
        ["KG_O_SLC_161"] = new("c3051c4df329ad73fdfaedc6f75bbc649750a9d216f123c0facc6f52d7bc1bf8", "e327b0e70de3698a4a2d09cc751fedba10b996602c802bb1c8ae4dc30556ca1b", 108, 209, true),
        ["KG_O_SLC_168"] = new("c3051c4df329ad73fdfaedc6f75bbc649750a9d216f123c0facc6f52d7bc1bf8", "7f951797919501170c5157079046187ee840a2da9e621204479ca86455907544", 114, 215, true),
        ["KG_O_SLC_176"] = new("c3051c4df329ad73fdfaedc6f75bbc649750a9d216f123c0facc6f52d7bc1bf8", "0b1edb76029be0b2204862c230a2eb68a6a69ebf581837ea4e52e6c8bf3e8ee5", 113, 214, true),
        ["KG_O_SLC_182"] = new("8aaa6243e6918e30a6c243fa11645013fb38249d07f2cdd74c9f1c84ade012b4", "9b343db3341fcdb9b4aae428b90e7bbe82661ad116cd91f2c7a8cead778cc123", 70, 136, true),
    };

    sealed record UiResource(long Offset, int PackedSize, int UnpackedSize, uint Param, string Sha256);
    sealed record UiRecipe(string Original, UiResource Resource, int SectionOffset, int SectionBytes, string SectionSha256, (string Key, int A, int B, string Digest)[] Fragments);
    // Reviewed bitmap-label counterparts: slices of the player's own REROLL rows.
    static readonly Dictionary<string, UiRecipe> ReviewedUi = new()
    {
        ["UI_SYS_108"] = new("69ccf41657c359c3385cbfeb66d3a68995b60b4a1efc99a46f3ed163e0953cad",
            new(734281728, 994304, 2420720, 1293, "6a3a83035f077d27d288766100dccdf600626866d04fb4584c9184c373d890d2"),
            278624, 8336, "4308d82469653c6038915727e7a9c04af65867aea33fc95c8da0603fbe2b801a",
            new[] { ("UI_SYS_108", 0, 13, "69ccf41657c359c3385cbfeb66d3a68995b60b4a1efc99a46f3ed163e0953cad"), ("UI_SYS_108", 20, 21, "69ccf41657c359c3385cbfeb66d3a68995b60b4a1efc99a46f3ed163e0953cad") }),
        ["UI_NIC_047"] = new("775988890d65203232eff854d2c0862ce648c94ab0d1fcab68aa7bcca91866f9",
            new(732907520, 1373448, 4618624, 1293, "b17032134ad500d8755a642d61dc1e1d9714bf1a00c616c535c3fa7f8e9a21b1"),
            1363472, 8336, "7418f1fa9f0f993a376eabfbb21dcda6d64388d7cc0800c8da22bd59eb7e86d3",
            new[] { ("UI_TTR_015", 0, 4, "1ff57a29d7c9d11bdf61c1b80f2b289b44c1ea844824d4b94a0d52b6ba5fc858") }),
    };

    // --- glyph tables -------------------------------------------------------

    static Dictionary<int, string> Glyphs()
    {
        var result = new Dictionary<int, string> { [0x100] = " ", [0xFFFE] = "\n" };
        foreach (var (b, start, count) in new[] { (0x200, 'A', 26), (0x220, 'a', 26), (0x250, '0', 10) })
            for (int i = 0; i < count; i++) result[b + i] = ((char)(start + i)).ToString();
        foreach (var (k, v) in new[] { (0x241, "\""), (0x242, "'"), (0x243, ","), (0x244, "."), (0x245, "/"), (0x248, "!"), (0x24C, "?"), (0x24D, "-"), (0x24F, "#"),
                     (0x25A, "&"), (0x25B, ":"), (0x25C, "ã"), (0x25D, "é"), (0x25F, "("), (0x260, ")") }) result[k] = v;
        return result;
    }

    static readonly Dictionary<int, string> Commands = BuildCommands();
    static Dictionary<int, string> BuildCommands()
    {
        // Arguments are packed in each word's low bits; 0x100a is a one-unit wait.
        var result = new Dictionary<int, string>();
        string[] first = { "{$t}", "{$s}", "{$a}", "", "", "{$f}", "", "{$m}", "{$w}", "{$r}", "{^1}", "{$p}", "{$c}", "{$z}", "{$y}", "{$b}", "{$l}", "{$e}", "{$n}", "{$g}", "{$h}" };
        for (int i = 0; i < first.Length; i++) result[0x1000 + i] = first[i];
        for (int i = 0; i < 8; i++) result[0x2000 + i] = "{#" + i + "}";
        for (int i = 0; i < 6; i++) result[0x3000 + i] = "{?" + i + "}";
        result[0x4000] = "{%2}"; result[0x4001] = "{%3}";
        string[] fifth = { "{&a}", "{&n}", "{&0}", "{&1}", "{&2}", "{&3}", "{&e}", "", "{&s}", "{&t}", "{&d}", "{&f}", "{&g}", "{&h}" };
        for (int i = 0; i < fifth.Length; i++) result[0x5000 + i] = fifth[i];
        for (int i = 0; i < 7; i++) result[0x6000 + i] = "{+" + i + "}";
        for (int i = 0; i < 16; i++) result[0x7000 + i] = "{!" + "0123456789abcdef"[i] + "}";
        result[0xF000] = "\n"; result[0xFF00] = "\n";
        return result;
    }

    /// The ordered group-2 codebook from REROLL's own font-test command.
    static Dictionary<int, string> GlyphExtensions(List<(string Id, string Data)> commandRows)
    {
        var test = commandRows.FirstOrDefault(r => r.Id == "@COM_TEST_6").Data ?? "";
        int at = test.IndexOf("#0", StringComparison.Ordinal);
        if (at < 0) return new();
        var characters = Regex.Replace(test.Substring(at + 2), @"[$#?%&+!][a-z0-9]|\^[0-9]+", "", Opts);
        if (characters.Length is < 85 or > 256 || Regex.IsMatch(characters, @"[\x00-\x7f{}<>]", Opts))
            throw new InvalidDataException("Unsupported REROLL font-test codebook");
        var result = new Dictionary<int, string>();
        for (int i = 0; i < characters.Length; i++) result[0x200 + i] = characters[i].ToString();
        return result;
    }

    sealed class Decoded { public string Text; public List<(int Offset, int Word)> Unknown = new(); }

    static Dictionary<int, string> kingTable;
    static Dictionary<int, string> KingTable(Dictionary<int, string> extra)
    {
        var table = new Dictionary<int, string>();
        foreach (var (k, v) in Glyphs()) if (k < 0xFF00) table[k + 0x400] = v;
        table[0x80] = " ";
        for (int i = 0; i < 10; i++) table[0x300 + i] = i.ToString();
        foreach (var (k, v) in new[] { (0x401, "♥"), (0x402, "ー"), (0x405, "?"), (0x406, "!"), (0x40B, "c"), (0x40C, "m"), (0x500, "、"), (0x501, "。"), (0x502, ","),
                     (0x503, "."), (0x504, "・"), (0x505, ":"), (0x506, "'"), (0x509, "\""), (0x50E, "-"), (0x63A, "í") }) table[k] = v;
        foreach (var (k, v) in Commands) table[k] = v;
        const string kana = "　アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワヲンガギグゲゴザジズゼゾダヂヅデドバパビピブプベペボポ";
        for (int i = 0; i < kana.Length; i++) table[i] = kana[i].ToString();
        const string small = "ァィゥェォッャュョ";
        for (int i = 0; i < small.Length; i++) table[0x100 + i] = small[i].ToString();
        foreach (var (k, v) in extra) table[k] = v;
        return table;
    }

    static readonly Regex Waits = new(@"(?:\{\^1\})+", Opts);
    static Decoded DecodeWords(IReadOnlyList<int> words, Dictionary<int, string> table)
    {
        var result = new Decoded();
        var text = new StringBuilder();
        bool ended = false;
        for (int offset = 0; offset < words.Count; offset++)
        {
            int word = words[offset];
            if (word == 0xFFFF) { ended = true; break; }
            if (!table.TryGetValue(word, out var value))
            {
                value = $"⟦{word:x4}⟧";
                result.Unknown.Add((offset, word));
            }
            text.Append(value);
        }
        if (!ended) throw new InvalidDataException("Unterminated text stream");
        result.Text = Waits.Replace(text.ToString(), m => "{^" + (m.Value.Length / 4) + "}");
        return result;
    }

    // --- pools --------------------------------------------------------------

    sealed class Stream
    {
        public int Index;
        public bool Absent;
        public string Sha256;
        public List<int> Words;
        public string Text;
        public List<(int Offset, int Word)> Unknown = new();
    }
    sealed record Pool(int Number, List<Stream> Entries);

    static List<int> Words(ReadOnlySpan<byte> payload)
    {
        var words = new List<int>(payload.Length / 2);
        for (int i = 0; i + 1 < payload.Length; i += 2) words.Add(BitConverter.ToUInt16(payload.Slice(i, 2)));
        return words;
    }

    List<Pool> ReadPools(Ps2Elf elf, System.IO.Stream disc)
    {
        var pools = new List<Pool>();
        for (int number = 0; number < 30; number++)
        {
            long address = PoolDescriptor + number * 16;
            var d = elf.Read(address, 16);
            uint param = BitConverter.ToUInt32(d), sizeFlags = BitConverter.ToUInt32(d[4..]), lba = BitConverter.ToUInt32(d[8..]), packed = BitConverter.ToUInt32(d[12..]);
            uint size = sizeFlags >> 4, flags = sizeFlags & 15;
            if (param is not (0x40D or 0x50D) || flags != 9 || size is < 4 or > 200000) throw new InvalidDataException("Not the supported USA disc descriptor table");
            long offset = ((long)lba - File01Lba) * 2048;
            if (offset < 0) throw new InvalidDataException("Invalid text pool LBA");
            var header = UsDisc.ReadAt(disc, offset, 16);
            var raw = UsDisc.ReadAt(disc, offset + 16, (int)packed);
            uint check = BitConverter.ToUInt32(header, 0), inverse = BitConverter.ToUInt32(header, 4), wrapper = BitConverter.ToUInt32(header, 8), zero = BitConverter.ToUInt32(header, 12);
            if ((check ^ inverse) != 0xFFFFFFFF || wrapper != param || zero != 0) throw new InvalidDataException("Disc resource wrapper mismatch");
            var data = UsData.ExpandLz(raw, (int)size, param);
            uint count = BitConverter.ToUInt32(data, 0);
            if (count is 0 or >= 1000 || 4 + count * 4 > data.Length) throw new InvalidDataException("Invalid pool count");
            var offsets = new uint[count];
            for (int i = 0; i < count; i++) offsets[i] = BitConverter.ToUInt32(data, 4 + i * 4);
            var entries = new List<Stream>();
            for (int index = 0; index < count; index++)
            {
                uint start = offsets[index];
                if (start == 0 || start == 0xFFFFFFFF || start == data.Length) { entries.Add(new Stream { Index = index, Absent = true }); continue; }
                if (start < 4 + count * 4 || start > data.Length || start % 2 != 0) throw new InvalidDataException("Invalid stream offset");
                long end = data.Length;
                foreach (var v in offsets) if (start < v && v <= data.Length && v < end) end = v;
                var payload = data.AsSpan((int)start, (int)(end - start));
                var words = Words(payload);
                var decoded = DecodeWords(words, kingTable);
                entries.Add(new Stream { Index = index, Sha256 = UsData.Sha(payload), Words = words, Text = decoded.Text, Unknown = decoded.Unknown });
            }
            pools.Add(new Pool(number, entries));
        }
        pools.Add(ReadCommonPool(elf));
        return pools;
    }

    Pool ReadCommonPool(Ps2Elf elf)
    {
        uint count = elf.U32(CommonPoolAddress);
        if (count != 47) throw new InvalidDataException("Unsupported USA executable common message table");
        var entries = new List<Stream>();
        for (int index = 0; index < count; index++)
        {
            uint start = elf.U32(CommonPoolAddress + 4 + index * 4);
            if (start < 4 + 4 * count || start > 100000 || start % 2 != 0) throw new InvalidDataException("Invalid embedded message offset");
            var words = new List<int>();
            for (int delta = 0; delta < 65536; delta += 2)
            {
                int word = BitConverter.ToUInt16(elf.Read(CommonPoolAddress + start + delta, 2));
                words.Add(word);
                if (word == 0xFFFF) break;
            }
            var raw = new byte[words.Count * 2];
            for (int i = 0; i < words.Count; i++) BitConverter.TryWriteBytes(raw.AsSpan(i * 2), (ushort)words[i]);
            var decoded = DecodeWords(words, kingTable);
            entries.Add(new Stream { Index = index, Absent = words[0] == 0xFFFF, Sha256 = UsData.Sha(raw), Words = words, Text = decoded.Text, Unknown = decoded.Unknown });
        }
        return new Pool(30, entries);
    }

    // --- matching -----------------------------------------------------------

    static string Normalized(string value)
    {
        var sb = new StringBuilder();
        foreach (var c in Tag.Replace(value, "")) if (c < 128 && char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    static (string Visible, List<int> Positions) VisibleProjection(string value)
    {
        var spans = new bool[value.Length];
        foreach (Match m in Tag.Matches(value)) for (int i = m.Index; i < m.Index + m.Length; i++) spans[i] = true;
        var positions = new List<int>();
        var sb = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
            if (!spans[i] && !PyText.IsSpace(value[i])) { positions.Add(i); sb.Append(value[i]); }
        return (sb.ToString(), positions);
    }

    static readonly Regex CommandToken = new(@"@m([^@]+)@|[$#?%&+!][a-z0-9]|\^[0-9]+", Opts);
    static string ExpandCommand(string data, Dictionary<string, string> table) =>
        CommandToken.Replace(data, m => m.Value.StartsWith("@m") ? (table.TryGetValue(m.Groups[1].Value, out var v) ? v : "") : "{" + m.Value + "}");

    static List<(Stream Stream, (string Id, string Data)? Command, double Similarity)> AlignStreams(List<Stream> streams, List<(string Id, string Data)> targets, Dictionary<string, string> table)
    {
        int n = streams.Count, m = targets.Count;
        var sourceKeys = streams.Select(s => Normalized(s.Text ?? "")).ToArray();
        var targetKeys = targets.Select(t => Normalized(ExpandCommand(t.Data, table))).ToArray();
        var score = new double[n + 1, m + 1];
        var back = new byte[n + 1, m + 1]; // 0 none, 1 pair, 2 source, 3 target
        var similarities = new double[n + 1, m + 1];
        for (int i = 1; i <= n; i++) score[i, 0] = -i * .6;
        for (int j = 1; j <= m; j++) score[0, j] = -j * .6;
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
            {
                string a = sourceKeys[i - 1], b = targetKeys[j - 1];
                double similarity = a.Length > 0 || b.Length > 0 ? new PyText.Matcher(a, b).Ratio() : 1.0;
                similarities[i, j] = similarity;
                double pair = score[i - 1, j - 1] + 2 * similarity - .5, source = score[i - 1, j] - .6, target = score[i, j - 1] - .6;
                double best = pair; byte way = 1;
                if (source > best) { best = source; way = 2; }
                if (target > best) { best = target; way = 3; }
                score[i, j] = best; back[i, j] = way;
            }
        var pairs = new List<(Stream, (string, string)?, double)>();
        int x = n, y = m;
        while (x > 0 || y > 0)
        {
            int way = back[x, y] != 0 ? back[x, y] : x > 0 ? 2 : 3;
            if (way == 1) { pairs.Add((streams[x - 1], targets[y - 1], similarities[x, y])); x--; y--; }
            else if (way == 2) { pairs.Add((streams[x - 1], null, 0)); x--; }
            else y--;
        }
        pairs.Reverse();
        return pairs;
    }

    static bool ValidMarkup(string text)
    {
        if (text.Contains('⟦') || text.Contains('\0')) return false;
        return ValidTag.Replace(text, "").IndexOfAny(new[] { '{', '}', '<', '>' }) < 0;
    }

    static Dictionary<int, int> BoundaryMap(string a, string b, List<int> boundaries)
    {
        var result = new Dictionary<int, int> { [0] = 0 };
        result[a.Length] = b.Length;
        var operations = new PyText.Matcher(a, b).Opcodes();
        foreach (var (kind, start, end, left, _) in operations)
            if (kind == "equal")
                foreach (var value in boundaries)
                    if (start <= value && value <= end && !result.ContainsKey(value)) result[value] = left + value - start;
        foreach (var (kind, start, end, _, _) in operations)
            if (kind != "equal")
                for (int k = 1; k < boundaries.Count - 1; k++)
                    if (start <= boundaries[k] && boundaries[k] <= end) result.Remove(boundaries[k]);
        return result;
    }

    sealed class Record { public string Usa; public string Reason; public string Adaptation; public string RawUsa; public bool HasRaw; public Record Copy() => (Record)MemberwiseClone(); }

    static string[] Shape(string value) => Tag.Matches(value).Select(m => Regex.Replace(m.Value, @"\^\d+", "^N", Opts)).ToArray();
    static readonly Regex Prefix = new(@"^(?:\{[^{}]*\}|\s)*", Opts);
    static readonly Regex TailTag = new(@"\{[^{}]*\}\s*$", Opts);

    static List<Record> SplitStream(Stream stream, List<string> ids, Dictionary<string, string> table)
    {
        var originals = ids.Select(i => table[i]).ToList();
        var boundaries = new List<int> { 0 };
        int cursor = 0;
        foreach (var s in originals) { cursor += VisibleProjection(s).Visible.Length; boundaries.Add(cursor); }
        var source = stream.Text;
        var a = string.Concat(originals.Select(s => VisibleProjection(s).Visible));
        var (b, positions) = VisibleProjection(source);
        var mapped = BoundaryMap(a, b, boundaries);
        var records = new List<Record>();
        for (int number = 0; number < originals.Count; number++)
        {
            var original = originals[number];
            bool hasStart = mapped.TryGetValue(boundaries[number], out int start), hasEnd = mapped.TryGetValue(boundaries[number + 1], out int end);
            if (positions.Count == 0 || !hasStart || !hasEnd || start >= end)
            {
                records.Add(new Record { Reason = "unmatched or empty record boundary" });
                continue;
            }
            int left = start < positions.Count ? positions[start] : source.Length;
            int right = end < positions.Count ? positions[end] : source.Length;
            var value = Prefix.Match(original).Value + source.Substring(left, right - left);
            var originalTags = Shape(original);
            while (!Shape(value).SequenceEqual(originalTags))
            {
                var tail = TailTag.Match(value);
                if (!tail.Success) break;
                value = value.Substring(0, tail.Index);
            }
            value = string.Join("\n", PyText.SplitLines(PyText.Strip(value)).Select(PyText.RStrip));
            string reason = null;
            if (value.Contains("{$n}")) reason = "PS2 internal glyph buffer expansion has no equivalent in REROLL";
            else if (!Shape(value).SequenceEqual(originalTags) || !ValidMarkup(value)) reason = "record controls/substitutions do not match";
            else if (PyText.SplitLines(value).Count > PyText.SplitLines(original).Count) reason = "USA wrapping exceeds original localized record";
            records.Add(new Record { Usa = value, Reason = reason });
        }
        return records;
    }

    static string Collapse(string text) => PyText.Strip(Spaces.Replace(text, " "));

    static Record ResolveRecord(string ident, string original, Record record, Stream stream)
    {
        if (ReviewedBoundaries.TryGetValue(ident, out var boundary) && UsData.Sha(original) == boundary.Original && UsData.Sha(stream.Text) == boundary.Stream)
        {
            var value = PyText.Strip(stream.Text.Substring(boundary.First, boundary.End - boundary.First));
            var rawValue = value;
            bool keep = true;
            if (boundary.OriginalWrapping)
            {
                if (Collapse(value) != Collapse(original)) return record;
                value = original;
            }
            if (keep && ValidMarkup(value) && PyText.SplitLines(value).Count <= PyText.SplitLines(original).Count)
                return new Record { Usa = value, RawUsa = rawValue, HasRaw = true, Adaptation = "hash-bound independently reviewed source page boundary" };
        }
        var usa = record.Usa;
        if (usa == null && original.Length > 0 && ValidMarkup(original) && PyText.Strip(Tag.Replace(original, "")).Length == 0 && PyText.Count(stream.Text, original) == 1)
            return new Record { Usa = original, Adaptation = "unique identical control-only source record" };
        if (usa == null) return record;
        if (record.Reason == "USA wrapping exceeds original localized record" && Collapse(usa) == Collapse(original))
            return new Record { Usa = original, Adaptation = "identical USA wording and controls; original REROLL wrapping retained" };
        if (ReviewedRecords.TryGetValue(ident, out var review) && UsData.Sha(original) == review.Original && UsData.Sha(usa) == review.Candidate &&
            (review.Stream == null || UsData.Sha(stream.Text) == review.Stream))
        {
            foreach (var (first, end, token) in review.Slots.OrderByDescending(s => s))
                usa = usa.Substring(0, first) + token + usa.Substring(end);
            string[] Prot(string t) => Protected.Matches(t).Select(m => m.Value).ToArray();
            if (ValidMarkup(usa) && Prot(usa).SequenceEqual(Prot(original)) && PyText.SplitLines(usa).Count == PyText.SplitLines(original).Count)
                return new Record { Usa = usa, Adaptation = "hash-bound original face/color or logical action mapping" };
        }
        return record;
    }

    sealed class Use
    {
        public int Pool, Index; public string Command, Usa, Reason, Adaptation, RawUsa, SourceSha;
        public JsonObject Json() => new()
        {
            ["pool"] = Pool, ["index"] = Index, ["command"] = Command, ["usa"] = Usa, ["reason"] = Reason,
            ["adaptation"] = Adaptation, ["raw_usa"] = RawUsa, ["source_sha256"] = SourceSha,
        };
    }

    static JsonArray Strings(IEnumerable<string> values) => UsData.Array(values.Select(v => (JsonNode)JsonValue.Create(v)));

    (JsonObject Summary, JsonArray Fallbacks, SortedDictionary<string, JsonObject> Overrides) BuildKingDiff(List<Pool> pools, List<(string Id, string Data)> commandRows, Dictionary<string, string> table)
    {
        var groups = new Dictionary<string, List<(string, string)>>();
        foreach (var command in commandRows)
        {
            var group = command.Id.StartsWith("@GAME_") ? command.Id.Split('_')[1] : command.Id.Split('_')[0].Substring(1);
            if (!groups.TryGetValue(group, out var list)) groups[group] = list = new();
            list.Add(command);
        }
        var uses = new SortedDictionary<string, List<Use>>(StringComparer.Ordinal);
        int streamsWithIds = 0, unknownWords = 0, externalUnknownWords = 0;
        var fallbacks = new JsonArray();
        var overrides = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        string[] named = { "VS", "SEL", "GO", "TUTO", null, null };
        foreach (var pool in pools)
        {
            int number = pool.Number;
            string group = number == 30 ? "COM" : number < 6 ? named[number] : $"M{number - 5:00}";
            var pairs = group != null ? AlignStreams(pool.Entries, groups.TryGetValue(group, out var g) ? g : new(), table)
                : pool.Entries.Select(s => (s, ((string, string)?)null, 0.0)).ToList();
            foreach (var (stream, command, similarity) in pairs)
            {
                var ids = command is { } c ? Ids.Matches(c.Item2).Select(m => m.Groups[1].Value).ToList() : new List<string>();
                unknownWords += stream.Unknown.Count;
                if (number < 30) externalUnknownWords += stream.Unknown.Count;
                if (ids.Count > 0) streamsWithIds++;
                if (ids.Count == 0 || ids.Any(i => !table.ContainsKey(i))) continue;
                var records = SplitStream(stream, ids, table);
                var rawRecords = records.Select(r => r.Copy()).ToList();
                if (similarity < .8) foreach (var r in records) r.Reason = "dispatch correspondence needs independent confirmation";
                if (similarity >= .8) records = ids.Select((ident, k) => ResolveRecord(ident, table[ident], records[k], stream)).ToList();
                for (int index = 0; index < ids.Count; index++)
                {
                    var r = records[index];
                    if (!uses.TryGetValue(ids[index], out var list)) uses[ids[index]] = list = new();
                    list.Add(new Use
                    {
                        Pool = number, Index = stream.Index, Command = command.Value.Item1, Usa = r.Usa, Reason = r.Reason, Adaptation = r.Adaptation,
                        RawUsa = r.HasRaw ? r.RawUsa : rawRecords[index].Usa ?? r.Usa, SourceSha = stream.Sha256,
                    });
                }
            }
        }
        int poolIds = uses.Count, confident = 0, differing = 0, wording = 0;
        foreach (var (ident, sourceUses) in uses)
        {
            var known = sourceUses.Where(u => u.Usa != null).Select(u => u.Usa).ToList();
            var semantic = known.Select(Collapse).ToHashSet();
            string reason = null;
            if (known.Count != sourceUses.Count || sourceUses.Any(u => !string.IsNullOrEmpty(u.Reason))) reason = "one or more source uses cannot be imported confidently";
            else if (semantic.Count != 1) reason = "shared REROLL ID has different USA source variants";
            var usa = known.Count > 0 && semantic.Count == 1 ? known[0] : null;
            var original = table[ident];
            var rawKnown = sourceUses.Where(u => u.RawUsa != null).Select(u => u.RawUsa).ToList();
            if (rawKnown.Count > 0 && rawKnown.Any(v => v != original)) differing++;
            if (rawKnown.Count > 0 && rawKnown.Any(v => Normalized(v) != Normalized(original))) wording++;
            if (reason == null) confident++;
            var usesJson = UsData.Array(sourceUses.Select(u => (JsonNode)u.Json()));
            if (reason != null)
            {
                var details = sourceUses.Where(u => !string.IsNullOrEmpty(u.Reason)).Select(u => u.Reason).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToList();
                if (semantic.Count > 1) details.Add("shared ID would require context-dependent wording, controls or wait anchors");
                fallbacks.Add(new JsonObject { ["id"] = ident, ["reason"] = reason, ["details"] = Strings(details) });
            }
            else if (usa != original)
                overrides[ident] = new JsonObject { ["english"] = usa, ["reroll_sha256"] = UsData.Sha(original), ["sources"] = usesJson };
        }
        int total = poolIds;
        foreach (var (ident, original) in table.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!ident.StartsWith("KG_") || uses.ContainsKey(ident)) continue;
            total++;
            fallbacks.Add(new JsonObject
            {
                ["id"] = ident, ["reason"] = "no USA source dispatch in external or embedded common pools",
                ["details"] = Strings(new[] { original.Length == 0 ? "empty reserved record" : "REROLL-only demonstration dialogue has no USA retail source binding" }),
            });
        }
        int applied = overrides.Count(p => Normalized(p.Value["english"].GetValue<string>()) != Normalized(table[p.Key]));
        var summary = new JsonObject
        {
            ["pools"] = pools.Count, ["external_pools"] = pools.Count(p => p.Number < 30),
            ["source_slots"] = pools.Sum(p => p.Entries.Count),
            ["nonempty_streams"] = pools.Sum(p => p.Entries.Count(s => s.Words is { Count: > 0 } ? s.Words[0] != 0xFFFF : !string.IsNullOrEmpty(s.Text))),
            ["streams_with_ids"] = streamsWithIds, ["mapped_ids"] = poolIds, ["total_king_ids"] = total,
            ["confident_ids"] = confident, ["differing_records"] = differing, ["wording_changes"] = wording,
            ["applied_wording_changes"] = applied, ["fallback_ids"] = fallbacks.Count,
            ["unknown_glyph_words"] = unknownWords, ["external_unknown_glyph_words"] = externalUnknownWords,
        };
        return (summary, fallbacks, overrides);
    }

    // --- items and UI -------------------------------------------------------

    static readonly Regex DoubleZero = new("00", Opts);
    void ItemOverrides(Ps2Elf elf, System.IO.Stream disc, List<(string Id1, string Id2)> mono, Dictionary<string, string> table, SortedDictionary<string, JsonObject> overrides, JsonArray logs, ref int count)
    {
        var plain = Glyphs();
        var found = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        void Add(string ident, byte[] raw, JsonObject source)
        {
            var decoded = DecodeWords(Words(raw), plain);
            string text = decoded.Text, original = table[ident];
            if (text.Length == 0 || decoded.Unknown.Count > 0) return;
            if (original.Contains('{'))
            {
                var slots = Slot.Matches(original).Select(m => m.Value).ToList();
                if (slots.Count != 2 || DoubleZero.Matches(text).Count != 2)
                {
                    logs.Add(new JsonObject { ["id"] = ident, ["reason"] = "unmatched runtime format arguments" });
                    return;
                }
                int next = 0;
                text = DoubleZero.Replace(text, _ => slots[next++]);
            }
            if (text != original)
            {
                source["source_sha256"] = UsData.Sha(raw);
                found[ident] = new JsonObject { ["english"] = text, ["reroll_sha256"] = UsData.Sha(original), ["sources"] = new JsonArray(source) };
            }
        }
        for (int index = 0; index < Math.Min(1718, mono.Count); index++)
            Add(mono[index].Id1, elf.Read(NameBase + index * 80, 80).ToArray(), new JsonObject { ["file"] = "ELF", ["address"] = NameBase + index * 80 });
        if (disc != null)
            foreach (var (index, offset, length) in DescriptionRecipes)
                Add(mono[index].Id2, UsDisc.ReadAt(disc, offset, length), new JsonObject { ["file"] = "FILE_01.BIN", ["offset"] = offset });
        foreach (var (k, v) in found) overrides[k] = v;
        count = found.Count;
    }

    void UiOverrides(System.IO.Stream disc, Dictionary<string, string> table, SortedDictionary<string, JsonObject> overrides, JsonArray logs, ref int count)
    {
        var resources = new Dictionary<long, byte[]>();
        foreach (var (ident, recipe) in ReviewedUi)
        {
            if (!table.TryGetValue(ident, out var original) || UsData.Sha(original) != recipe.Original)
            {
                logs.Add(new JsonObject { ["id"] = ident, ["reason"] = "UI original row identity changed" });
                continue;
            }
            if (recipe.Fragments.Any(f => !table.ContainsKey(f.Key) || UsData.Sha(table[f.Key]) != f.Digest || !(0 <= f.A && f.A <= f.B && f.B <= table[f.Key].Length)))
            {
                logs.Add(new JsonObject { ["id"] = ident, ["reason"] = "UI source fragment identity changed" });
                continue;
            }
            var location = recipe.Resource;
            if (!resources.TryGetValue(location.Offset, out var data))
            {
                var wrapper = UsDisc.ReadAt(disc, location.Offset, 16);
                var raw = UsDisc.ReadAt(disc, location.Offset + 16, location.PackedSize);
                uint check = BitConverter.ToUInt32(wrapper, 0), inverse = BitConverter.ToUInt32(wrapper, 4), param = BitConverter.ToUInt32(wrapper, 8), zero = BitConverter.ToUInt32(wrapper, 12);
                if ((check ^ inverse) != 0xFFFFFFFF || param != location.Param || zero != 0) throw new InvalidDataException("UI resource wrapper mismatch");
                resources[location.Offset] = data = UsData.ExpandLz(raw, location.UnpackedSize, param);
            }
            var section = data.AsSpan(recipe.SectionOffset, recipe.SectionBytes);
            if (UsData.Sha(data) != location.Sha256 || UsData.Sha(section) != recipe.SectionSha256)
            {
                logs.Add(new JsonObject { ["id"] = ident, ["reason"] = "UI source resource or sprite identity changed" });
                continue;
            }
            var replacement = string.Concat(recipe.Fragments.Select(f => table[f.Key].Substring(f.A, f.B - f.A)));
            if (!ValidMarkup(replacement) || !Protected.Matches(replacement).Select(m => m.Value).SequenceEqual(Protected.Matches(original).Select(m => m.Value)))
            {
                logs.Add(new JsonObject { ["id"] = ident, ["reason"] = "UI replacement markup or substitutions changed" });
                continue;
            }
            if (replacement != original)
            {
                overrides[ident] = new JsonObject
                {
                    ["english"] = replacement, ["reroll_sha256"] = recipe.Original,
                    ["sources"] = new JsonArray(new JsonObject
                    {
                        ["file"] = "FILE_01.BIN", ["resource_offset"] = location.Offset, ["resource_sha256"] = location.Sha256,
                        ["sector_offset"] = recipe.SectionOffset, ["source_sha256"] = recipe.SectionSha256,
                        ["adaptation"] = "reviewed original bitmap label; same Entity_king_text UI consumer",
                    }),
                };
                count++;
            }
        }
    }

    // --- entry --------------------------------------------------------------

    public Action<string> Log = Console.WriteLine;

    /// Reads REROLL's text tables from the dump and the disc, writes outDir/manifest.json.
    public JsonObject Run(UsDisc disc, string dumpRoot, string outDir)
    {
        var resources = Path.Combine(dumpRoot, "resources.assets", "resources.assets.json.zst");
        List<(string Id, string Text)> rows = new();
        List<(string Id, string Data)> commandRows = new();
        List<(string Id1, string Id2)> mono = new();
        using (var doc = UsData.ReadDump(resources))
        {
            var objects = new Dictionary<string, JsonElement>();
            foreach (var o in doc.RootElement.GetProperty("objects").EnumerateArray())
                if (o.TryGetProperty("d", out var d) && d.ValueKind == JsonValueKind.Object)
                    objects[d.TryGetProperty("m_Name", out var name) ? name.GetString() ?? "" : "\0none"] = d;
            foreach (var r in objects["king_text"].GetProperty("list").EnumerateArray())
                rows.Add((r.GetProperty("TEXT_ID").GetString(), r.GetProperty("TEXT_DATA")[1].GetString()));
            foreach (var r in objects["KingTextData"].GetProperty("data").EnumerateArray())
                commandRows.Add((r.GetProperty("id").GetString(), r.GetProperty("data").GetString()));
            foreach (var r in objects["mononame"].GetProperty("list").EnumerateArray())
                mono.Add((r.GetProperty("TEXT_ID1").GetString(), r.GetProperty("TEXT_ID2").GetString()));
        }
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, text) in rows) { PyText.RequireBmp(text); table[id] = text; }
        foreach (var (_, data) in commandRows) PyText.RequireBmp(data);
        var extra = GlyphExtensions(commandRows);
        kingTable = KingTable(extra);

        var elf = new Ps2Elf(disc.ReadAll("SLUS_210.08"));
        bool hasFile01 = disc.Has("FILE_01.BIN");
        using var file01 = hasFile01 ? disc.Open("FILE_01.BIN") : null;
        var pools = hasFile01 ? ReadPools(elf, file01) : new List<Pool> { ReadCommonPool(elf) };
        var (summary, fallbacks, overrides) = BuildKingDiff(pools, commandRows, table);
        var logs = new JsonArray();
        int items = 0, ui = 0;
        ItemOverrides(elf, file01, mono, table, overrides, logs, ref items);
        if (!hasFile01) logs.Add(new JsonObject { ["id"] = null, ["reason"] = "ELF-only input: external King pools and item descriptions require FILE_01.BIN; original text retained" });
        if (hasFile01) UiOverrides(file01, table, overrides, logs, ref ui);
        else logs.Add(new JsonObject { ["id"] = null, ["reason"] = "ELF-only input: UI sprite identities require FILE_01.BIN" });

        var english = new JsonObject();
        foreach (var (k, v) in overrides) english[k] = v;
        foreach (var log in logs.ToList()) { logs.Remove(log); fallbacks.Add(log); }
        summary["item_overrides"] = items;
        summary["ui_overrides"] = ui;
        summary["elf_only"] = !hasFile01;
        var manifest = new JsonObject
        {
            ["schema_version"] = 1,
            ["sources"] = new JsonObject
            {
                ["elf_sha256"] = UsData.Sha(elf.Data),
                ["file_01_sha256"] = hasFile01 ? disc.Sha256("FILE_01.BIN") : null,
                ["reroll_sha256"] = UsData.FileSha(resources),
            },
            ["english"] = english,
            ["fallbacks"] = fallbacks,
            ["summary"] = summary,
        };
        UsData.WriteJson(Path.Combine(outDir, "manifest.json"), manifest);
        Log($"US text: {english.Count} English rows ({items} item names, {ui} UI labels), {fallbacks.Count} kept from REROLL");
        return manifest;
    }
}
