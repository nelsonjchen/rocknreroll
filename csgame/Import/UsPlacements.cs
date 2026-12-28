using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KatamariReroll.Import;

/// The US release's prop edits in MAS8 and Eternal 2. Reads the US disc's mission placements and
/// pairs them with the Japanese layout REROLL follows, read from the player's own
/// REROLL mission data (the simulation's M_08.mono and M_23.mono, which start with
/// the same section table as the disc's missions). Each record is bound to its
/// prop in the player's Unity dump. Writes us/placements/manifest.json for
/// Host/UsMode/PlacementOverrides.
public sealed class UsPlacements
{
    static readonly string[] Fields = { "u16MonoNameIdx", "u8LocPosType", "s8RandomLocGroupNo", "s16MonoMoveTypeNo", "s8MonoHitOnAreaNo", "u8MonoLinkActNo",
        "u8MonoExActTypeNo", "u8MonoIdNameNo", "s8MonoDispOffAreaNo", "u8VsMonoDropFlag", "s8MonoCommentNo", "s8MonoCommentGroupNo", "s8MonoTwinsNo", "u8MonoShakeOffFlag" };
    const uint UsMissionTable = 0x27f350, File01Lba = 905152, ParentTable = 0x267798;

    /// The two edited missions: scene bundle, mission number, REROLL's mission data and the Digest of its placement records.
    static readonly (string Bundle, int Mission, string Data, string Digest)[] Missions =
    {
        ("m_08_abcd", 8, "M_08.mono", "1dd7657389959c2678a53b17724be4d9e3396d8f0c570c47c8bde5d2cd3c9e83"),
        ("m_23_abcd", 23, "M_23.mono", "b43c7aaf247a255b762f5f7bba9f98577496bea077b0d7dd7cf1a69c01bcf64f"),
    };

    public Action<string> Log = Console.WriteLine;
    /// REROLL's katamari_Data, for a graph-only Unity dump (UnitySideReader).
    public string RerollData;
    /// The mission data that isn't REROLL's own (a modified copy): the edits are made for REROLL's
    /// layout, so that mission keeps the copy's.
    public readonly List<string> Skipped = new();

    sealed record Rec(int Area, int Index, byte[] Raw)
    {
        public string Hex = UsData.Hex(Raw);
        public JsonObject Json() => new() { ["area"] = Area, ["index"] = Index, ["raw"] = Hex };
    }

    static int[] FieldValues(byte[] raw)
    {
        if (raw.Length != 64) throw new InvalidDataException("Placement must be 64 bytes");
        return new int[] { BitConverter.ToUInt16(raw, 0), raw[2], (sbyte)raw[3], BitConverter.ToInt16(raw, 4), (sbyte)raw[6], raw[7], raw[8], raw[9], (sbyte)raw[10], raw[11],
            (sbyte)raw[12], (sbyte)raw[13], (sbyte)raw[14], raw[15] };
    }

    static JsonObject FieldsJson(byte[] raw)
    {
        var values = FieldValues(raw);
        var o = new JsonObject();
        for (int i = 0; i < Fields.Length; i++) o[Fields[i]] = values[i];
        return o;
    }

    static double F(byte[] raw, int offset) => BitConverter.ToSingle(raw, offset);

    static JsonObject Transform(byte[] raw)
    {
        double x = F(raw, 16), y = F(raw, 20), z = F(raw, 24);
        double rx = F(raw, 32), ry = F(raw, 36), rz = F(raw, 40), angle = F(raw, 44);
        double length = Math.Sqrt(rx * rx + ry * ry + rz * rz);
        if (length == 0 && angle != 0) throw new InvalidDataException("Nonzero rotation with zero axis");
        double sine = length != 0 ? Math.Sin(angle / 2) / length : 0;
        // The scene exporter reflects Unity X; PS2 -> shim Unity inverts XYZ.
        return new JsonObject
        {
            ["position"] = new JsonArray(-x / 100, -y / 100, -z / 100),
            ["rotation"] = new JsonArray(-rx * sine, -ry * sine, -rz * sine, Math.Cos(angle / 2)),
            ["scale"] = new JsonArray(F(raw, 48), F(raw, 52), F(raw, 56)),
        };
    }

    /// Position in the exported scene's space (Unity with X reflected).
    static (double, double, double) MetaPosition(byte[] raw) => (F(raw, 16) / 100, -F(raw, 20) / 100, -F(raw, 24) / 100);

    static double Dist((double, double, double) a, (double, double, double) b)
    {
        double dx = a.Item1 - b.Item1, dy = a.Item2 - b.Item2, dz = a.Item3 - b.Item3;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    static (byte[] Data, JsonArray Sources) Mission(Ps2Elf elf, Stream disc, int missionId)
    {
        var chunks = new List<byte[]>();
        var sources = new JsonArray();
        for (int part = 0; part < 4; part++)
        {
            long descriptor = UsMissionTable + missionId * 64 + part * 16;
            var d = elf.Read(descriptor, 16);
            uint param = BitConverter.ToUInt32(d), sizeFlags = BitConverter.ToUInt32(d[4..]), lba = BitConverter.ToUInt32(d[8..]), packed = BitConverter.ToUInt32(d[12..]);
            if ((sizeFlags & 15) != 9 || sizeFlags >> 4 is 0 or >= 32 * 1024 * 1024 || packed is 0 or >= 32 * 1024 * 1024) throw new InvalidDataException("Unsupported mission descriptor");
            long offset = ((long)lba - File01Lba) * 2048;
            if (offset < 0) throw new InvalidDataException("Negative disc offset");
            var header = UsDisc.ReadAt(disc, offset, 16);
            if ((BitConverter.ToUInt32(header, 0) ^ BitConverter.ToUInt32(header, 4)) != 0xffffffff || BitConverter.ToUInt32(header, 8) != param || BitConverter.ToUInt32(header, 12) != 0)
                throw new InvalidDataException("Mission wrapper mismatch");
            var raw = UsDisc.ReadAt(disc, offset + 16, (int)packed);
            var padded = new byte[raw.Length + 16];
            raw.CopyTo(padded, 0);
            var decoded = UsData.ExpandLz(padded, (int)(sizeFlags >> 4), param);
            chunks.Add(decoded);
            sources.Add(new JsonObject
            {
                ["descriptor"] = $"0x{descriptor:x}", ["offset"] = offset, ["packed_size"] = (long)packed,
                ["packed_sha256"] = UsData.Sha(raw), ["sha256"] = UsData.Sha(decoded), ["unpacked_size"] = decoded.Length,
            });
        }
        return (chunks.SelectMany(c => c).ToArray(), sources);
    }

    static List<Rec> Records(byte[] data)
    {
        if (data.Length < 40) throw new InvalidDataException("Truncated mission");
        uint count = BitConverter.ToUInt32(data, 0);
        if (count is < 9 or > 25000 || 4 + count * 4 > data.Length) throw new InvalidDataException("Invalid section count");
        var offsets = new int[count];
        for (int i = 0; i < count; i++)
        {
            offsets[i] = (int)BitConverter.ToUInt32(data, 4 + i * 4);
            if (offsets[i] < 4 + count * 4 || offsets[i] >= data.Length) throw new InvalidDataException("Invalid section offset");
        }
        var sorted = offsets.Distinct().OrderBy(o => o).ToArray();
        var ends = new Dictionary<int, int>();
        for (int i = 0; i < sorted.Length; i++) ends[sorted[i]] = i + 1 < sorted.Length ? sorted[i + 1] : data.Length;
        var result = new List<Rec>();
        for (int area = 0; area < 5; area++)
        {
            int start = offsets[4 + area];
            if (start + 4 <= data.Length && data[start] == 'N' && data[start + 1] == 'I' && data[start + 2] == 'L' && data[start + 3] == ' ') continue;
            int cursor = start, index = 0, end = ends[start];
            bool terminated = false;
            while (cursor + 2 <= end)
            {
                if (BitConverter.ToUInt16(data, cursor) == 65535) { terminated = true; break; }
                if (cursor + 64 > end) throw new InvalidDataException("Truncated placement record");
                var raw = data.AsSpan(cursor, 64).ToArray();
                if (FieldValues(raw)[0] >= 1718) throw new InvalidDataException("Unsupported prop id");
                for (int k = 0; k < 12; k++) if (!float.IsFinite(BitConverter.ToSingle(raw, 16 + k * 4))) throw new InvalidDataException("Nonfinite placement");
                result.Add(new Rec(area, index, raw));
                cursor += 64; index++;
            }
            if (!terminated) throw new InvalidDataException("Missing placement terminator");
        }
        return result;
    }

    // --- the player's REROLL scene ----------------------------------------------

    sealed class Prop
    {
        public long Component, GameObject, TransformId;
        public string Name;
        public int Area;
        public (double, double, double) World;
        public Dictionary<string, long> Unity = new();
        public long ParentProp;
    }

    static List<Prop> SceneProps(string bundleFile)
    {
        var dir = Path.GetDirectoryName(bundleFile);
        using var doc = UsData.ReadDump(bundleFile);
        var root = doc.RootElement;
        var externals = root.GetProperty("externals").EnumerateArray().Select(e => e.GetString()).ToList();
        var scripts = new Dictionary<(int, long), string>();
        string Script(JsonElement pointer)
        {
            int file = pointer.GetProperty("m_FileID").GetInt32();
            long id = pointer.GetProperty("m_PathID").GetInt64();
            if (scripts.TryGetValue((file, id), out var name)) return name;
            if (file == 0) throw new InvalidDataException("Local MonoScript references are not expected");
            var external = Path.GetFileName(externals[file - 1]);
            var match = Directory.GetFiles(dir, "*.json.zst").FirstOrDefault(f => string.Equals(Path.GetFileName(f), external + ".json.zst", StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("Script file not in the dump: " + external);
            using var other = UsData.ReadDump(match);
            foreach (var o in other.RootElement.GetProperty("objects").EnumerateArray())
                if (o.GetProperty("t").GetString() == "MonoScript")
                    scripts[(file, ObjectId.Parse(o.GetProperty("id").GetString()))] = o.GetProperty("d").GetProperty("m_ClassName").GetString();
            return scripts.TryGetValue((file, id), out name) ? name : null;
        }
        var names = new Dictionary<long, string>();
        var transforms = new Dictionary<long, (long GameObject, double[] T, double[] R, double[] S, long Father)>();
        var transformOf = new Dictionary<long, long>();
        var behaviours = new List<(long Id, long GameObject, string Script, JsonElement Data)>();
        double[] V(JsonElement e, params string[] keys) => keys.Select(k => (double)e.GetProperty(k).GetSingle()).ToArray();
        foreach (var o in root.GetProperty("objects").EnumerateArray())
        {
            var type = o.GetProperty("t").GetString();
            long id = ObjectId.Parse(o.GetProperty("id").GetString());
            if (!o.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.Object) continue;
            if (type == "GameObject") names[id] = d.GetProperty("m_Name").GetString();
            else if (type == "Transform")
            {
                long go = d.GetProperty("m_GameObject").GetProperty("m_PathID").GetInt64();
                var p = V(d.GetProperty("m_LocalPosition"), "x", "y", "z");
                var r = V(d.GetProperty("m_LocalRotation"), "x", "y", "z", "w");
                // The scene export's (glTF) space reflects Unity's X axis.
                transforms[id] = (go, new[] { -p[0], p[1], p[2] }, new[] { r[0], -r[1], -r[2], r[3] }, V(d.GetProperty("m_LocalScale"), "x", "y", "z"),
                    d.GetProperty("m_Father").GetProperty("m_PathID").GetInt64());
                transformOf[go] = id;
            }
            else if (type == "MonoBehaviour")
            {
                var script = Script(d.GetProperty("m_Script"));
                if (script is "AttachableProp" or "PropMaterialController")
                    behaviours.Add((id, d.GetProperty("m_GameObject").GetProperty("m_PathID").GetInt64(), script, d.Clone()));
            }
        }
        var world = new Dictionary<long, double[,]>();
        double[,] World(long t)
        {
            if (world.TryGetValue(t, out var m)) return m;
            var (_, p, r, s, father) = transforms[t];
            double x = r[0], y = r[1], z = r[2], w = r[3], sx = s[0], sy = s[1], sz = s[2];
            var local = new double[,]
            {
                { (1 - 2 * y * y - 2 * z * z) * sx, (2 * x * y - 2 * z * w) * sy, (2 * x * z + 2 * y * w) * sz, p[0] },
                { (2 * x * y + 2 * z * w) * sx, (1 - 2 * x * x - 2 * z * z) * sy, (2 * y * z - 2 * x * w) * sz, p[1] },
                { (2 * x * z - 2 * y * w) * sx, (2 * y * z + 2 * x * w) * sy, (1 - 2 * x * x - 2 * y * y) * sz, p[2] },
                { 0, 0, 0, 1 },
            };
            if (father != 0 && transforms.ContainsKey(father))
            {
                var parent = World(father);
                var product = new double[4, 4];
                for (int row = 0; row < 4; row++)
                    for (int col = 0; col < 4; col++)
                    {
                        double sum = 0;
                        for (int k = 0; k < 4; k++) sum += parent[row, k] * local[k, col];
                        product[row, col] = sum;
                    }
                local = product;
            }
            return world[t] = local;
        }
        var areas = new Dictionary<long, int>();
        foreach (var b in behaviours.Where(b => b.Script == "PropMaterialController"))
            areas[transformOf[b.GameObject]] = b.Data.GetProperty("areaNo").GetInt32();
        var props = new List<Prop>();
        foreach (var b in behaviours.Where(b => b.Script == "AttachableProp"))
        {
            long node = transformOf[b.GameObject], parent = node;
            while (!areas.ContainsKey(parent) && transforms[parent].Father != 0 && transforms.ContainsKey(transforms[parent].Father)) parent = transforms[parent].Father;
            var m = World(node);
            var prop = new Prop
            {
                Component = b.Id, GameObject = b.GameObject, TransformId = node, Name = names[b.GameObject],
                Area = areas.TryGetValue(parent, out var area) ? area : -1, World = (m[0, 3], m[1, 3], m[2, 3]),
                ParentProp = b.Data.GetProperty("parentProp").GetProperty("m_PathID").GetInt64(),
            };
            foreach (var f in Fields.Append("isReserve")) prop.Unity[f] = b.Data.GetProperty(f).GetInt64();
            props.Add(prop);
        }
        return props;
    }

    // --- pairing and binding ----------------------------------------------------

    static List<(Rec J, Rec U, string Kind)> PairRecords(List<Rec> jp, List<Rec> us)
    {
        var queues = new Dictionary<(int, string), Queue<Rec>>();
        var queueOrder = new List<Queue<Rec>>();
        foreach (var j in jp)
        {
            if (!queues.TryGetValue((j.Area, j.Hex), out var q)) { queues[(j.Area, j.Hex)] = q = new Queue<Rec>(); queueOrder.Add(q); }
            q.Enqueue(j);
        }
        var pairs = new List<(Rec, Rec, string)>();
        var remainingUs = new List<Rec>();
        foreach (var u in us)
        {
            if (queues.TryGetValue((u.Area, u.Hex), out var q) && q.Count > 0) pairs.Add((q.Dequeue(), u, "unchanged"));
            else remainingUs.Add(u);
        }
        var remainingJp = queueOrder.SelectMany(q => q).OrderBy(j => j.Area).ThenBy(j => j.Index).ToList();
        foreach (var j in remainingJp.ToList())
        {
            var candidate = remainingUs.FirstOrDefault(u => u.Hex == j.Hex);
            if (candidate != null) { pairs.Add((j, candidate, "area_transfer")); remainingJp.Remove(j); remainingUs.Remove(candidate); }
        }
        foreach (var j in remainingJp.ToList())
        {
            int ident = FieldValues(j.Raw)[0];
            var same = remainingUs.Where(u => FieldValues(u.Raw)[0] == ident).ToList();
            var exact = remainingUs.Where(u => j.Raw.AsSpan(16, 12).SequenceEqual(u.Raw.AsSpan(16, 12))).ToList();
            Rec candidate = null;
            if (same.Count > 0)
            {
                double best = double.MaxValue;
                foreach (var u in same) { double d = Dist(MetaPosition(j.Raw), MetaPosition(u.Raw)); if (d < best) { best = d; candidate = u; } }
            }
            else if (exact.Count > 0) candidate = exact[0];
            if (candidate == null || (Dist(MetaPosition(j.Raw), MetaPosition(candidate.Raw)) > 30 && exact.Count == 0)) continue;
            string kind = FieldValues(candidate.Raw)[0] != ident ? "prop_substitution"
                : !j.Raw.AsSpan(16, 12).SequenceEqual(candidate.Raw.AsSpan(16, 12)) ? "moved" : "flags_or_rotation";
            pairs.Add((j, candidate, kind)); remainingJp.Remove(j); remainingUs.Remove(candidate);
        }
        pairs.AddRange(remainingJp.Select(j => (j, (Rec)null, "removed")));
        pairs.AddRange(remainingUs.Select(u => ((Rec)null, u, "added")));
        return pairs;
    }

    static Prop Bind(Rec record, List<Prop> props, HashSet<long> used, bool unchanged)
    {
        var values = FieldValues(record.Raw);
        var position = MetaPosition(record.Raw);
        double limit = unchanged ? 1.0 : .001;
        var candidates = props.Where(p => p.Area == record.Area && p.Unity["isReserve"] == 0 && !used.Contains(p.Component)
                && Fields.Select((f, i) => p.Unity[f] == values[i]).All(v => v) && Dist(p.World, position) < limit)
            .OrderBy(p => Dist(p.World, position)).ToList();
        if (unchanged && candidates.Count > 1 && Dist(candidates[1].World, position) - Dist(candidates[0].World, position) > .001) candidates = candidates.Take(1).ToList();
        if (candidates.Count != 1) throw new InvalidDataException($"Placement binding not unique: {record.Area}/{record.Index} ({candidates.Count})");
        used.Add(candidates[0].Component);
        return candidates[0];
    }

    static JsonObject Identity(Prop prop, string bundle) => new()
    {
        ["bundle"] = bundle, ["component"] = ObjectId.Text(prop.Component), ["game_object"] = ObjectId.Text(prop.GameObject), ["transform"] = ObjectId.Text(prop.TransformId),
    };

    static List<(int Area, int Child, int Parent)> ParentPairs(Ps2Elf elf, int mission)
    {
        uint table = elf.U32(ParentTable + mission * 4);
        var result = new List<(int, int, int)>();
        for (int area = 0; area < 4; area++)
        {
            uint pointer = elf.U32(table + area * 4);
            if (pointer == 0) continue;
            bool ended = false;
            for (int i = 0; i < 10000; i++)
            {
                var pair = elf.Read(pointer + i * 4, 4);
                short child = BitConverter.ToInt16(pair), parent = BitConverter.ToInt16(pair[2..]);
                if (child < 0) { ended = true; break; }
                result.Add((area, child, parent));
            }
            if (!ended) throw new InvalidDataException("Unterminated parent table");
        }
        return result;
    }

    static JsonObject BuildBundle(string bundle, List<Rec> jp, List<Rec> us, List<Prop> props, string serialized, string sourceHash, List<(int Area, int Child, int Parent)> parents)
    {
        var pairs = PairRecords(jp, us);
        var mapping = new Dictionary<(int, int), Prop>();
        var used = new HashSet<long>();
        foreach (var (j, _, kind) in pairs.Where(p => p.Kind != "unchanged").Concat(pairs.Where(p => p.Kind == "unchanged")))
            if (j != null) mapping[(j.Area, j.Index)] = Bind(j, props, used, kind == "unchanged");
        var edits = new JsonArray();
        var order = new List<(int Area, int Index, string Key)>();
        var ordered = pairs.Select((p, i) => (p, i)).OrderBy(x => (x.p.U ?? x.p.J).Area).ThenBy(x => (x.p.U ?? x.p.J).Index)
            .ThenBy(x => x.p.Kind, StringComparer.Ordinal).ThenBy(x => x.i).Select(x => x.p);
        foreach (var (j, u, kind) in ordered)
        {
            var target = j != null ? Identity(mapping[(j.Area, j.Index)], bundle) : null;
            var key = target != null ? target["component"].GetValue<string>() : $"us:{u.Area}:{u.Index}";
            if (u != null) order.Add((u.Area, u.Index, key));
            if (kind == "unchanged") continue;
            var entry = new JsonObject { ["kind"] = kind, ["key"] = key, ["target"] = target, ["jp"] = j?.Json(), ["us"] = u?.Json() };
            if (u != null)
            {
                var values = FieldValues(u.Raw);
                entry["fields"] = FieldsJson(u.Raw);
                entry["transform"] = Transform(u.Raw);
                if (kind is "added" or "prop_substitution")
                {
                    var template = props.Where(p => p.Unity["u16MonoNameIdx"] == values[0] && p.Unity["isReserve"] == 0)
                        .OrderBy(p => p.Unity["s8RandomLocGroupNo"] != -1).ThenBy(p => p.ParentProp != 0).ThenBy(p => p.Component).FirstOrDefault()
                        ?? throw new InvalidDataException("No authenticated source prefab");
                    var prefab = Identity(template, bundle);
                    prefab["serialized"] = serialized;
                    prefab["path"] = template.Name;
                    prefab["source_sha256"] = sourceHash;
                    entry["prefab"] = prefab;
                }
                entry["parent_component"] = j != null ? mapping[(j.Area, j.Index)].ParentProp : 0;
            }
            edits.Add(entry);
        }
        var parentIndices = parents.ToDictionary(p => (p.Area, p.Child), p => p.Parent);
        var keys = order.ToDictionary(o => (o.Area, o.Index), o => o.Key);
        var orderJson = new JsonArray();
        foreach (var o in order)
        {
            int index = parentIndices.TryGetValue((o.Area, o.Index), out var p) ? p : -1;
            orderJson.Add(new JsonObject { ["area"] = o.Area, ["index"] = o.Index, ["key"] = o.Key, ["parent_key"] = index >= 0 ? keys[(o.Area, index)] : null });
        }
        return new JsonObject
        {
            ["serialized"] = serialized, ["source_sha256"] = sourceHash, ["edits"] = edits, ["order"] = orderJson,
            ["jp_counts"] = new JsonArray(Enumerable.Range(0, 5).Select(a => (JsonNode)jp.Count(r => r.Area == a)).ToArray()),
            ["us_counts"] = new JsonArray(Enumerable.Range(0, 5).Select(a => (JsonNode)us.Count(r => r.Area == a)).ToArray()),
        };
    }

    /// The Japanese records, from the player's REROLL mission data, or null when they aren't the known ones.
    List<Rec> JapaneseRecords(string dumpRoot, JsonElement missionGroup, string name, string digest)
    {
        var group = missionGroup.GetProperty("group").GetString();
        foreach (var serialized in missionGroup.GetProperty("files").EnumerateArray())
        {
            var file = Path.Combine(dumpRoot, group, serialized.GetString() + ".json.zst");
            using var doc = UsData.ReadDump(file);
            foreach (var o in doc.RootElement.GetProperty("objects").EnumerateArray())
            {
                if (o.GetProperty("t").GetString() != "TextAsset" || o.GetProperty("d").GetProperty("m_Name").GetString() != name) continue;
                // A setup build leaves the payload in REROLL's files ("ref").
                var side = o.GetProperty("side");
                var data = side.TryGetProperty("data", out var sideFile)
                    ? File.ReadAllBytes(Path.Combine(dumpRoot, group, sideFile.GetString()))
                    : new UnitySideReader(RerollData ?? throw new InvalidOperationException("RerollData is needed for a graph-only dump"))
                        .Read(UnitySideReader.Locator(group, serialized.GetString(), o.GetProperty("id").GetString(), side.GetProperty("ref").GetString(),
                            side.TryGetProperty("at", out var at) ? (at.GetInt64(), side.GetProperty("size").GetInt64()) : null))
                      ?? throw new InvalidDataException("No data for " + name);
                try
                {
                    var records = Records(data);
                    return Digest(records) == digest ? records : null;
                }
                catch (InvalidDataException) { return null; }
            }
        }
        throw new InvalidDataException($"REROLL's {name} is not in the dump");
    }

    /// SHA-256 over each record's area number and its 64 bytes.
    static string Digest(List<Rec> records)
    {
        var all = new byte[records.Count * 65];
        for (int i = 0; i < records.Count; i++)
        {
            all[i * 65] = (byte)records[i].Area;
            records[i].Raw.CopyTo(all, i * 65 + 1);
        }
        return UsData.Sha(all);
    }

    public JsonObject Run(UsDisc disc, string dumpRoot, string outDir)
    {
        var elfData = disc.ReadAll("SLUS_210.08");
        var elf = new Ps2Elf(elfData);
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(dumpRoot, "index.json")));
        var sources = new JsonObject { ["us_elf_sha256"] = UsData.Sha(elfData) };
        var bundles = new JsonObject();
        using var file01 = disc.Open("FILE_01.BIN");
        var dumped = index.RootElement.GetProperty("sources");
        foreach (var (bundle, mid, missionData, digest) in Missions)
        {
            var (data, usSources) = Mission(elf, file01, mid);
            var us = Records(data);
            var jp = JapaneseRecords(dumpRoot, dumped.GetProperty("bundle/mission"), missionData, digest);
            if (jp == null)
            {
                Skipped.Add(missionData);
                Log($"US placements {bundle}: left out, the placements in this copy's {missionData} are not REROLL's own");
                continue;
            }
            var group = dumped.GetProperty("bundle/" + bundle);
            var serialized = group.GetProperty("files").EnumerateArray().Select(f => f.GetString()).First(n => !n.EndsWith(".sharedAssets"));
            var sourcePath = Path.Combine(dumpRoot, group.GetProperty("group").GetString(), serialized + ".json.zst");
            var props = SceneProps(sourcePath);
            var built = BuildBundle(bundle, jp, us, props, serialized, UsData.FileSha(sourcePath), ParentPairs(elf, mid));
            bundles[bundle] = built;
            sources[bundle] = new JsonObject { ["jp"] = new JsonObject { ["data"] = missionData, ["records_sha256"] = digest }, ["us"] = usSources };
            var kinds = built["edits"].AsArray().GroupBy(e => e["kind"].GetValue<string>()).Select(g => $"{g.Key} {g.Count()}");
            Log($"US placements {bundle}: {string.Join(", ", kinds)}");
        }
        var manifest = new JsonObject { ["format_version"] = 1, ["coordinate_space"] = "unity", ["sources"] = sources, ["bundles"] = bundles };
        if (Skipped.Count > 0) manifest["left_out"] = new JsonArray(Skipped.Select(name => (JsonNode)JsonValue.Create(name)).ToArray());
        UsData.WriteJson(Path.Combine(outDir, "manifest.json"), manifest);
        return manifest;
    }
}
