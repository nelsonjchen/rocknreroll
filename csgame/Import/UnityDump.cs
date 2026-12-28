using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace KatamariReroll.Import;

/// Converts the player's REROLL data (katamari_Data) into the import the C#
/// host loads: one zstd JSON document of type-tree objects per serialized
/// file, plus side files for textures, meshes, fonts and binary text.
/// Nothing from the game is embedded here.
public sealed class UnityDump
{
    public const string UnityVersion = "2018.1.9f2";
    const string Texture = "Texture2D", Cube = "Cubemap", Mesh = "Mesh", Audio = "AudioClip", Font = "Font", Shader = "Shader", Text = "TextAsset";
    static readonly HashSet<int> RawFormats = new() { 1, 3, 4, 5, 7, 10, 12, 13, 14, 17, 20, 24, 25, 63 };
    static readonly string[] Bulky = { "image data", "m_VertexData", "m_CompressedMesh", "m_IndexBuffer", "m_FontData", "m_StreamData" };

    readonly string dataRoot;
    readonly string outRoot;
    readonly ClassLayouts classes;
    /// MonoScripts of the player data files, by (file name, path id).
    readonly ConcurrentDictionary<string, Dictionary<long, (string asm, string ns, string cls)>> scripts = new(StringComparer.OrdinalIgnoreCase);

    /// False for the setup build: side payloads stay in REROLL's files and
    /// each side records a "ref" (the payload's extension) instead of a
    /// written file's "data" name, plus the object's "at" (offset in its
    /// serialized file) and "size"; UnitySideReader reads them at runtime.
    /// True (the default) writes them.
    public bool WritePayloads = true;

    /// A mission's source needs up to about 600 MB while it converts, and the
    /// largest ones run first, together. More than four at once saves little
    /// time (11.2 s against 10.6 s with twelve) for 2 GB more.
    const int DefaultJobs = 4;

    public Action<string> Log = Console.WriteLine;
    public Action<double> Progress;
    /// The first source that failed, and why (the disk is full, the file is damaged).
    public Failure FirstFailure;
    public sealed record Failure(string File, Exception Error);

    public UnityDump(string dataRoot, string outRoot, ClassLayouts classes)
    {
        this.dataRoot = dataRoot;
        this.outRoot = outRoot;
        this.classes = classes;
    }

    /// REROLL's own files only. A player's backup beside a bundle (st1.bak) holds serialized files of the
    /// same names, and would stand in for the bundle; REROLL opens its bundles by name.
    /// `broken`: REROLL's own whose first bytes aren't a Unity file's.
    static List<(string name, string path)> Sources(string dataRoot, Action<string> log, List<(string name, string path)> broken)
    {
        var found = new List<(string, string)>();
        // As REROLL spells them: Windows and most Macs open St1 for st1, and so does setup's check of the copy.
        var own = RerollCopy.UnitySources.ToDictionary(name => name, StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, prefix, isBundle) in new[]
        {
            (dataRoot, "", false),
            (Path.Combine(dataRoot, "Resources"), "Resources/", false),
            (Path.Combine(dataRoot, "StreamingAssets/StandaloneWindows"), "bundle/", true),
        })
        {
            var paths = Directory.EnumerateFiles(dir).OrderBy(p => p, StringComparer.Ordinal).ToList();
            var names = paths.Select(path => prefix + Path.GetFileName(path)).ToHashSet();
            foreach (var path in paths)
            {
                var name = prefix + Path.GetFileName(path);
                bool unity = IsUnityInput(path, isBundle), ours = own.TryGetValue(name, out var listed) && (listed == name || !names.Contains(listed));
                if (!unity && ours) broken.Add((listed, path));
                else if (!unity) log($"Skipped {name}: no {(isBundle ? "UnityFS" : "Unity serialized-file")} header");
                else if (!ours) log($"Skipped {name}: not one of REROLL's files");
                else found.Add((listed, path));
            }
        }
        return found;
    }

    static bool IsUnityInput(string path, bool isBundle)
    {
        if (!isBundle) return AssetsFile.IsAssetsFile(path);
        using var stream = File.OpenRead(path);
        Span<byte> signature = stackalloc byte[8];
        return stream.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) == signature.Length
            && signature.SequenceEqual("UnityFS\0"u8);
    }

    /// Dumps the selected sources (all by default). Returns the number of failed sources.
    public int Run(IReadOnlyCollection<string> only = null, int jobs = 0, CancellationToken cancel = default)
    {
        bool fullDump = only == null || only.Count == 0;
        var broken = new List<(string name, string path)>();
        var selected = Sources(dataRoot, Log, broken).Where(s => fullDump || only.Contains(s.name))
            .OrderByDescending(s => new FileInfo(s.path).Length).ToList();
        broken.RemoveAll(s => !fullDump && !only.Contains(s.name));
        foreach (var (name, _) in broken) Log($"FAILED {name}: no Unity header");
        if (fullDump && selected.Count == 0)
            throw new InvalidDataException("No Unity sources were found in REROLL's data folder");

        Directory.CreateDirectory(outRoot);
        var staging = Path.Combine(outRoot, ".dump-" + Guid.NewGuid().ToString("N"));
        var results = new ConcurrentDictionary<string, string>();
        int failed = broken.Count, finished = 0;
        bool keepStaging = false;
        FileStream inUse = null;
        try
        {
            Directory.CreateDirectory(staging);
            inUse = HoldStaging(staging);
            if (fullDump) RemoveAbandoned(staging, published: false);
            Parallel.ForEach(Partitioner.Create(selected, EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = jobs > 0 ? jobs : Math.Clamp(Environment.ProcessorCount - 2, 1, DefaultJobs), CancellationToken = cancel }, source =>
            {
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var (json, objects, failures) = Dump(source.name, source.path, staging);
                    if (failures == 0) results[source.name] = json;
                    else Interlocked.Increment(ref failed);
                    Log($"{source.name}: {objects} objects, {failures} failures, {clock.Elapsed.TotalSeconds:F1} s");
                }
                catch (Exception e)
                {
                    Interlocked.Increment(ref failed);
                    Interlocked.CompareExchange(ref FirstFailure, new(Path.GetFileName(source.path), e), null);
                    Log($"FAILED {source.name}\n{e}");
                }
                finally
                {
                    Progress?.Invoke((double)Interlocked.Increment(ref finished) / selected.Count);
                }
            });
            cancel.ThrowIfCancellationRequested();
            if (broken.Count > 0) FirstFailure ??= new(Path.GetFileName(broken[0].path), new InvalidDataException("It doesn't start as a Unity file does"));
            if (failed == 0) Publish(staging, results, fullDump, ref keepStaging);
            if (failed == 0 && fullDump) RemoveAbandoned(staging, published: true);
            return failed;
        }
        finally
        {
            inUse?.Dispose();
            if (!keepStaging) Platform.FileRetry.ClearFolder(staging, Log);
        }
    }

    // Held open while a dump writes its staging folder; the system lets go of it
    // when the app quits or is killed.
    static FileStream HoldStaging(string staging) =>
        File.Open(Path.Combine(staging, ".in-use"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    /// Deletes the staging folders of dumps that were quit or killed, before a full
    /// dump, which may need their room. One killed while publishing may hold the last
    /// copy of the files it was replacing (.previous): that goes only after a full
    /// dump was `published`.
    void RemoveAbandoned(string staging, bool published)
    {
        foreach (var dir in Directory.GetDirectories(outRoot, ".dump-*"))
        {
            if (dir == staging || !published && Directory.Exists(Path.Combine(dir, ".previous"))) continue;
            try
            {
                HoldStaging(dir).Dispose();
                Directory.Delete(dir, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log($"Left {dir}: {e.Message}"); }
        }
    }

    void Publish(string staging, ConcurrentDictionary<string, string> results, bool fullDump, ref bool keepStaging)
    {
        var previous = Path.Combine(staging, ".previous");
        var rollback = new Stack<(string from, string to)>();
        using var publishLock = File.Open(Path.Combine(outRoot, ".dump.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        Directory.CreateDirectory(previous);
        try
        {
            foreach (var name in results.Keys.OrderBy(n => n, StringComparer.Ordinal))
            {
                var group = name.Replace("/", "__");
                var target = Path.Combine(outRoot, group);
                var backup = Path.Combine(previous, group);
                if (Directory.Exists(target))
                {
                    Platform.FileRetry.Run(() => Directory.Move(target, backup));
                    rollback.Push((backup, target));
                }
                var converted = Path.Combine(staging, group);
                Platform.FileRetry.Run(() => Directory.Move(converted, target));
                rollback.Push((target, converted));
            }
            WriteIndex(results, Path.Combine(staging, "index.json.tmp"), fullDump);
        }
        catch
        {
            // Keep the backup available if rollback itself failed.
            keepStaging = true;
            foreach (var (from, to) in rollback) Platform.FileRetry.Run(() => Directory.Move(from, to));
            keepStaging = false;
            throw;
        }
    }

    void WriteIndex(ConcurrentDictionary<string, string> results, string temp, bool fullDump)
    {
        var indexPath = Path.Combine(outRoot, "index.json");
        var existing = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!fullDump && File.Exists(indexPath))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
            foreach (var s in doc.RootElement.GetProperty("sources").EnumerateObject()) existing[s.Name] = s.Value.GetRawText();
        }
        foreach (var kv in results) existing[kv.Key] = kv.Value;
        var text = new StringBuilder("{\"sources\":{");
        bool first = true;
        foreach (var kv in existing)
        {
            if (!first) text.Append(',');
            first = false;
            text.Append(JsonSerializer.Serialize(kv.Key)).Append(':').Append(kv.Value);
        }
        text.Append("}}");
        File.WriteAllText(temp, text.ToString());
        Platform.FileRetry.Move(temp, indexPath);
    }

    (string indexJson, int objects, int failures) Dump(string name, string path, string staging)
    {
        var group = Path.Combine(staging, name.Replace("/", "__"));
        Directory.CreateDirectory(group);
        var manager = new AssetsManager();
        var files = new List<(AssetsFileInstance inst, Func<string, long, long, byte[]> resource)>();
        BundleFileInstance bundle = null;
        try
        {
            if (name.StartsWith("bundle/"))
            {
                bundle = manager.LoadBundleFile(path, true);
                var reader = bundle.file.DataReader;
                byte[] Resource(string source, long offset, long size)
                {
                    var entryName = source[(source.LastIndexOf('/') + 1)..];
                    int index = bundle.file.GetFileIndex(entryName);
                    if (index < 0) throw new FileNotFoundException(source);
                    bundle.file.GetFileRange(index, out long start, out _);
                    lock (reader) { reader.Position = start + offset; return reader.ReadBytes((int)size); }
                }
                for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
                    if (bundle.file.IsAssetsFile(i)) files.Add((manager.LoadAssetsFileFromBundle(bundle, i, false), Resource));
            }
            else
            {
                var directory = Path.GetDirectoryName(path);
                byte[] Resource(string source, long offset, long size)
                {
                    var file = source[(source.LastIndexOf('/') + 1)..];
                    using var stream = File.OpenRead(Path.Combine(directory, file));
                    if (offset + size > stream.Length) throw new EndOfStreamException($"{file} is cut short");
                    stream.Position = offset;
                    var bytes = new byte[size];
                    stream.ReadExactly(bytes);
                    return bytes;
                }
                files.Add((manager.LoadAssetsFile(path, false), Resource));
            }

            int failures = 0;
            var documents = new List<string>();
            int total = 0;
            foreach (var (inst, resource) in files)
            {
                var file = inst.file;
                documents.Add(inst.name);
                // One copy of the document, up to 200 MB for a mission, grows
                // here and is compressed in place.
                using var document = new NativeBuffer();
                using var w = new Utf8JsonWriter(document, new JsonWriterOptions { SkipValidation = true });
                w.WriteStartObject();
                w.WriteString("name", inst.name);
                w.WriteStartArray("externals");
                foreach (var e in file.Metadata.Externals) w.WriteStringValue(string.IsNullOrEmpty(e.OriginalPathName) ? e.PathName : e.OriginalPathName);
                w.WriteEndArray();
                w.WriteStartArray("objects");
                foreach (var info in file.AssetInfos)
                {
                    int classId = info.TypeId;
                    string kind = ClassName(classId, null);
                    object data;
                    object side = null;
                    total++;
                    try
                    {
                        var bytes = ReadObject(inst, info);
                        var typeTree = TreeFor(classes, file, info);
                        kind = ClassName(classId, typeTree);
                        switch (kind)
                        {
                            case Texture: case Cube: case Mesh: case Font: case Text:
                            {
                                var d = (TreeDict)ReadChecked(typeTree, bytes);
                                var sideBase = Path.Combine(group, $"{inst.name}.{info.PathId}");
                                side = Side(kind, d, resource, (ext, payload) => Store(sideBase, ext, payload));
                                // Where the object is in its serialized file, so the
                                // game reads it without parsing the file's metadata.
                                if (!WritePayloads && side is TreeDict located && located.Exists(e => e.Key == "ref"))
                                {
                                    located.Add(new("at", info.GetAbsoluteByteOffset(file)));
                                    located.Add(new("size", (long)info.ByteSize));
                                }
                                if (kind != Text) foreach (var key in Bulky) d.Remove(key);
                                data = d;
                                break;
                            }
                            case Shader:
                            {
                                var d = (TreeDict)ReadChecked(typeTree, bytes);
                                var parsed = d.Dict("m_ParsedForm")?["m_Name"]?.ToString();
                                data = new TreeDict { new("m_Name", string.IsNullOrEmpty(parsed) ? d["m_Name"]?.ToString() ?? "" : parsed) };
                                break;
                            }
                            default:
                                data = classId == 114 ? ReadMonoBehaviour(inst, typeTree, bytes) : ReadChecked(typeTree, bytes);
                                break;
                        }
                    }
                    catch (Exception e)
                    {
                        failures++;
                        Interlocked.CompareExchange(ref FirstFailure, new(Path.GetFileName(path), e), null);
                        Log($"Failed object in {name}, {inst.name}:{info.PathId} ({kind}): {e.Message}");
                        continue;
                    }
                    w.WriteStartObject();
                    w.WriteString("id", ObjectId.Text(info.PathId));
                    w.WriteNumber("c", classId);
                    w.WriteString("t", kind);
                    w.WritePropertyName("d");
                    TreeJson.Write(w, data);
                    if (side != null) { w.WritePropertyName("side"); TreeJson.Write(w, side); }
                    w.WriteEndObject();
                    // The writer keeps everything until it is flushed.
                    if (w.BytesPending > 1 << 20) w.Flush();
                }
                if (failures != 0) continue;
                w.WriteEndArray();
                w.WriteEndObject();
                w.Flush();
                // Level 12 with a 128 MB long-distance window: a bundle's
                // graph repeats prefabs megabytes apart, which this finds
                // (about 3x smaller than level 6, at similar speed). Readers
                // need no change: 2^27 is zstd's default decoding limit.
                using var compressor = new ZstdSharp.Compressor(12);
                compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_enableLongDistanceMatching, 1);
                compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_windowLog, 27);
                var target = Path.Combine(group, inst.name + ".json.zst");
                using (var packed = new NativeBuffer(ZstdSharp.Compressor.GetCompressBound(document.Bytes.Length)))
                using (var stream = File.Create(target + ".tmp"))
                    stream.Write(packed.Free[..compressor.Wrap(document.Bytes, packed.Free)]);
                Platform.FileRetry.Move(target + ".tmp", target);
            }
            if (failures != 0) return (null, total, failures);

            var index = new StringBuilder();
            index.Append("{\"source\":").Append(JsonSerializer.Serialize(name));
            index.Append(",\"group\":").Append(JsonSerializer.Serialize(Path.GetFileName(group)));
            index.Append(",\"files\":").Append(JsonSerializer.Serialize(documents.OrderBy(n => n, StringComparer.Ordinal)));
            index.Append(",\"objects\":").Append(total);
            index.Append(",\"failures\":[]}");
            return (index.ToString(), total, 0);
        }
        finally
        {
            manager.UnloadAllAssetsFiles(true); manager.UnloadAllBundleFiles();
            converted = null; // its keys are this source's own type trees
        }
    }

    internal static byte[] ReadObject(AssetsFileInstance inst, AssetFileInfo info)
    {
        var reader = inst.file.Reader;
        lock (reader)
        {
            reader.Position = info.GetAbsoluteByteOffset(inst.file);
            return reader.ReadBytes((int)info.ByteSize);
        }
    }

    KeyValuePair<string, object> Store(string sideBase, string ext, byte[] payload)
    {
        if (!WritePayloads) return new("ref", ext);
        var path = sideBase + "." + ext;
        File.WriteAllBytes(path, payload);
        return new("data", Path.GetFileName(path));
    }

    /// The side record of a Texture2D, Cubemap, Mesh, Font or TextAsset `d`
    /// (a TextAsset loses its m_Script). `store` takes the payload's
    /// extension and bytes and returns the entry that names it ("data" for a
    /// written file, "ref" for one read from REROLL's files at runtime).
    internal static TreeDict Side(string kind, TreeDict d, Func<string, long, long, byte[]> resource,
        Func<string, byte[], KeyValuePair<string, object>> store)
    {
        switch (kind)
        {
            case Mesh:
            {
                var meta = MeshExport.Build(d, StreamedMesh(d, resource), out var payload);
                meta.Insert(0, store("mesh", payload));
                return meta;
            }
            case Font:
            {
                var payload = d["m_FontData"] is ByteList bl ? bl.Bytes : Array.Empty<byte>();
                return payload.Length == 0 ? new TreeDict() : new TreeDict { store("ttf", payload) };
            }
            case Text:
            {
                var script = d["m_Script"];
                d.Remove("m_Script");
                var payload = script is RawString rs ? rs.Bytes : script is ByteList bl ? bl.Bytes : Array.Empty<byte>();
                return new TreeDict { store("bytes", payload) };
            }
            default:
                return TextureSide(d, kind, resource, store);
        }
    }

    internal static TypeNode TreeFor(ClassLayouts classes, AssetsFile file, AssetFileInfo info)
    {
        if (file.Metadata.TypeTreeEnabled)
        {
            var type = file.Metadata.TypeTreeTypes[info.TypeIdOrIndex];
            if (type.Nodes != null && type.Nodes.Count > 0) return FromTypeTree(type);
        }
        return classes.Get(info.TypeId);
    }

    [ThreadStatic] static Dictionary<TypeTreeType, TypeNode> converted;

    static TypeNode FromTypeTree(TypeTreeType type)
    {
        converted ??= new Dictionary<TypeTreeType, TypeNode>(ReferenceEqualityComparer.Instance);
        if (converted.TryGetValue(type, out var cached)) return cached;
        var flat = new List<(int, string, string, int, int)>();
        foreach (var n in type.Nodes)
            flat.Add((n.Level, n.GetTypeString(type.StringBufferBytes, TypeTreeType.COMMON_STRING_TABLE), n.GetNameString(type.StringBufferBytes, TypeTreeType.COMMON_STRING_TABLE), n.ByteSize, (int)n.MetaFlags));
        return converted[type] = TypeNode.FromFlat(flat);
    }

    string ClassName(int classId, TypeNode tree) => ClassName(classes, classId, tree);
    internal static string ClassName(ClassLayouts classes, int classId, TypeNode tree) => classes.Name(classId) ?? tree?.Type ?? classId.ToString();

    internal static object ReadChecked(TypeNode tree, byte[] bytes)
    {
        if (tree == null) throw new InvalidDataException("No type tree");
        var reader = new TreeReader(bytes);
        var value = reader.Read(tree);
        if (reader.Position != bytes.Length)
            throw new InvalidDataException($"Expected to read {bytes.Length} bytes, but only read {reader.Position} bytes");
        return value;
    }

    /// MonoBehaviours read with the file's tree; when that is absent or
    /// doesn't fit, the script's fields are generated from Managed/.
    readonly ConcurrentDictionary<(string, string, string), TypeNode> templates = new();
    readonly object generatorLock = new();
    MonoCecilTempGenerator generator;

    object ReadMonoBehaviour(AssetsFileInstance inst, TypeNode tree, byte[] bytes)
    {
        // UnityPy order: the file's tree (or the engine base layout), checked; then generated fields.
        try { return ReadChecked(tree, bytes); } catch (Exception) { }
        var baseTree = classes.Get(114);
        var reader = new TreeReader(bytes);
        var head = (TreeDict)reader.Read(baseTree);
        var pointer = head.Dict("m_Script");
        var key = Script(inst, pointer.Int("m_FileID"), pointer.Long("m_PathID"));
        if (!templates.TryGetValue(key, out var full))
            lock (generatorLock)
            {
                if (!templates.TryGetValue(key, out full))
                {
                    generator ??= new MonoCecilTempGenerator(Path.Combine(dataRoot, "Managed"));
                    var generated = generator.GetTemplateField(ToTemplate(baseTree), key.Item1, key.Item2, key.Item3, new AssetsTools.NET.Extra.UnityVersion(UnityVersion));
                    templates[key] = full = FromTemplate(generated);
                }
            }
        return ReadChecked(full, bytes);
    }

    (string, string, string) Script(AssetsFileInstance inst, int fileId, long pathId)
    {
        string fileName = fileId == 0 ? inst.name : Path.GetFileName(inst.file.Metadata.Externals[fileId - 1].PathName);
        var table = scripts.GetOrAdd(fileName, LoadScripts);
        if (!table.TryGetValue(pathId, out var script)) throw new InvalidDataException($"MonoScript {fileName}:{pathId} not found");
        return script;
    }

    Dictionary<long, (string, string, string)> LoadScripts(string fileName)
    {
        var path = Path.Combine(dataRoot, fileName);
        if (!File.Exists(path)) path = Path.Combine(dataRoot, "Resources", fileName);
        var manager = new AssetsManager();
        try
        {
            var inst = manager.LoadAssetsFile(path, false);
            var tree = classes.Get(115);
            var table = new Dictionary<long, (string, string, string)>();
            foreach (var info in inst.file.GetAssetsOfType(115))
            {
                var bytes = ReadObject(inst, info);
                var d = (TreeDict)new TreeReader(bytes).Read(inst.file.Metadata.TypeTreeEnabled ? FromTypeTree(inst.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]) : tree);
                table[info.PathId] = (d["m_AssemblyName"].ToString(), d["m_Namespace"].ToString(), d["m_ClassName"].ToString());
            }
            return table;
        }
        finally { manager.UnloadAllAssetsFiles(true); }
    }

    static AssetTypeTemplateField ToTemplate(TypeNode node)
    {
        var field = new AssetTypeTemplateField
        {
            Name = node.Name,
            Type = node.Type,
            IsArray = node.Type == "Array",
            IsAligned = node.Aligned,
            HasValue = node.Children.Count == 0 || node.Type == "string" || node.Type == "Array",
            Children = node.Children.Select(ToTemplate).ToList(),
        };
        field.ValueType = AssetTypeValueField.GetValueTypeByTypeName(node.Type);
        if (field.IsArray) field.ValueType = AssetValueType.Array;
        return field;
    }

    static TypeNode FromTemplate(AssetTypeTemplateField field)
    {
        var node = new TypeNode { Name = field.Name, Type = field.Type, Aligned = field.IsAligned };
        foreach (var child in field.Children) node.Children.Add(FromTemplate(child));
        return node;
    }

    static byte[] StreamedMesh(TreeDict mesh, Func<string, long, long, byte[]> resource)
    {
        if (mesh.Dict("m_StreamData") is TreeDict stream && stream.Str("path") is { Length: > 0 } source)
            return resource(source, stream.Long("offset"), stream.Long("size"));
        return null;
    }

    static TreeDict TextureSide(TreeDict tex, string kind, Func<string, long, long, byte[]> resource,
        Func<string, byte[], KeyValuePair<string, object>> store)
    {
        int width = tex.Int("m_Width"), height = tex.Int("m_Height"), format = tex.Int("m_TextureFormat");
        var settings = tex.Dict("m_TextureSettings");
        var meta = new TreeDict
        {
            new("width", (long)width), new("height", (long)height), new("format", (long)format),
            new("mips", tex["m_MipCount"] ?? 1L), new("filter", settings["m_FilterMode"]),
            new("wrap", settings["m_WrapU"]), new("aniso", settings["m_Aniso"]),
        };
        var data = (tex["image data"] as Typeless)?.Bytes ?? Array.Empty<byte>();
        if (data.Length == 0 && tex.Dict("m_StreamData") is TreeDict stream && stream.Long("size") > 0)
        {
            data = resource(stream.Str("path"), stream.Long("offset"), stream.Long("size"));
        }
        if (data.Length == 0 || width == 0 || height == 0) return meta;
        if (RawFormats.Contains(format))
        {
            meta.Add(store(kind == Cube ? "cube" : "tex", data));
            if (kind == Cube) { meta.Add(new("faces", 6L)); meta.Add(new("face_bytes", (long)(data.Length / 6))); }
            return meta;
        }
        if (kind == Cube) throw new InvalidDataException($"Cubemap format {format} needs a six-face decoder");
        if (format != 2) throw new InvalidDataException($"Texture format {format} has no decoder");
        // ARGB4444: first mip only, to RGBA32 in Unity's row order.
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            int p = data[i * 2] | (data[i * 2 + 1] << 8);
            rgba[i * 4 + 0] = (byte)(((p >> 8) & 15) * 17);
            rgba[i * 4 + 1] = (byte)(((p >> 4) & 15) * 17);
            rgba[i * 4 + 2] = (byte)((p & 15) * 17);
            rgba[i * 4 + 3] = (byte)(((p >> 12) & 15) * 17);
        }
        meta.Remove("format");
        meta.Remove("mips");
        meta.Insert(2, new("format", 4L));
        meta.Insert(3, new("mips", 1L));
        meta.Add(store("tex", rgba));
        meta.Add(new("decoded", true));
        return meta;
    }
}

/// Unity 2018.1.9f2 engine class layouts (unity-2018.1.9f2-classes.json beside this
/// file, embedded in the assembly; made from UnityPy's class database).
public sealed class ClassLayouts
{
    readonly Dictionary<int, TypeNode> trees = new();
    readonly Dictionary<int, string> names = new();

    public const string ResourceName = "unity-2018.1.9f2-classes.json";

    /// The table embedded in this assembly.
    public static ClassLayouts Embedded()
    {
        using var stream = typeof(ClassLayouts).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(ResourceName + " is not embedded");
        return Parse(stream);
    }

    public static ClassLayouts Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Parse(stream);
    }

    static ClassLayouts Parse(Stream stream)
    {
        var layouts = new ClassLayouts();
        using var doc = JsonDocument.Parse(stream);
        foreach (var n in doc.RootElement.GetProperty("names").EnumerateObject())
            layouts.names[int.Parse(n.Name, CultureInfo.InvariantCulture)] = n.Value.GetString();
        foreach (var c in doc.RootElement.GetProperty("classes").EnumerateObject())
        {
            int id = int.Parse(c.Name, CultureInfo.InvariantCulture);
            var flat = new List<(int, string, string, int, int)>();
            foreach (var n in c.Value.GetProperty("nodes").EnumerateArray())
                flat.Add((n[0].GetInt32(), n[1].GetString(), n[2].GetString(), n[3].GetInt32(), n[5].GetInt32()));
            layouts.trees[id] = TypeNode.FromFlat(flat);
        }
        return layouts;
    }

    public TypeNode Get(int classId) => trees.TryGetValue(classId, out var t) ? t : null;
    public string Name(int classId) => names.TryGetValue(classId, out var n) ? n : null;
}
