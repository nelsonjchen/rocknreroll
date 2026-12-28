using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace KatamariReroll.Data;

/// One dumped Unity serialized file: its externals table and objects by
/// path id (DumpRecords), for lazy construction.
public sealed class SerializedFileData
{
    public readonly string Name;
    public readonly string Directory;
    public readonly string[] Externals;
    internal readonly int PayloadBytes; // UTF-8 bytes of the records, excluding their token index.
    // The host needs the exported mesh streams and builds collision trees from
    // their indices. Keep the imported PhysX and skinning arrays available to
    // raw-data callers without indexing every scalar in the gameplay document.
    internal readonly DumpRecords RuntimeObjects;
    public IReadOnlyDictionary<long, JsonElement> Objects { get; }
    public readonly List<long> Order = new();

    SerializedFileData(string name, string directory, JsonElement externals)
    {
        Name = name;
        Directory = directory;
        Externals = new string[externals.GetArrayLength()];
        var i = 0;
        foreach (var e in externals.EnumerateArray()) Externals[i++] = DumpStore.NormalizeExternal(e.GetString());
    }

    internal SerializedFileData(string name, string directory, JsonDocument document)
        : this(name, directory, document.RootElement.GetProperty("externals"))
    {
        Objects = RuntimeObjects = new DumpRecords(document.RootElement.GetProperty("objects"), Order);
    }

    SerializedFileData(string name, string directory, byte[] compressed, ReadOnlySpan<byte> source, TextIndex index)
        : this(name, directory, index.Externals)
    {
        Objects = RuntimeObjects = DumpRecords.Read(source, index.Records, index.Omitted, Order, DumpStore.IsScene(name), out PayloadBytes);
        if (index.Omitted.Count > 0) Objects = new FullRecords(RuntimeObjects, index.Originals, compressed);
    }

    /// The whole dump is up to 190 MB of text, of which gameplay keeps a third. It is unpacked outside the
    /// managed heap: large arrays that die at once leave holes there that stay the game's for the session.
    internal static unsafe SerializedFileData Read(string name, string directory, byte[] compressed)
    {
        ulong size = ZstdSharp.Decompressor.GetDecompressedSize(compressed);
        if (size == 0 || size > int.MaxValue) return Read(name, directory, compressed, Decompress(compressed).Span);
        void* memory = NativeMemory.Alloc((nuint)size);
        try
        {
            var source = new Span<byte>(memory, (int)size);
            using var decompressor = new ZstdSharp.Decompressor();
            // For an unpledged zstd frame the size can be an upper bound.
            return Read(name, directory, compressed, source[..decompressor.Unwrap(compressed, source)]);
        }
        finally { NativeMemory.Free(memory); }
    }

    static SerializedFileData Read(string name, string directory, byte[] compressed, ReadOnlySpan<byte> source) =>
        new(name, directory, compressed, source, new TextIndex(source));

    static ReadOnlyMemory<byte> Decompress(byte[] compressed)
    {
        using var decompressor = new ZstdSharp.Decompressor();
        var size = ZstdSharp.Decompressor.GetDecompressedSize(compressed);
        if (size == 0 || size > int.MaxValue) return decompressor.Unwrap(compressed).ToArray();
        var bytes = new byte[size];
        // For an unpledged zstd frame the size can be an upper bound.
        int written = decompressor.Unwrap(compressed, bytes, 0);
        return bytes.AsMemory(0, written);
    }

    /// Where each record is in the dump's text.
    readonly struct TextIndex
    {
        internal readonly JsonElement Externals;
        internal readonly List<(int Start, int End)> Records = new(), Omitted = new();
        internal readonly Dictionary<long, Range> Originals = new();

        internal TextIndex(ReadOnlySpan<byte> source)
        {
            var reader = new Utf8JsonReader(source);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1) continue;
                bool objects = reader.ValueTextEquals("objects"u8), externals = reader.ValueTextEquals("externals"u8);
                if (externals) { Externals = JsonElement.ParseValue(ref reader); continue; }
                reader.Read();
                if (!objects) { reader.Skip(); continue; }
                // The last objects property wins, like JsonElement.GetProperty.
                Originals.Clear();
                Omitted.Clear();
                Records.Clear();
                if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("objects is not an array");
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    int start = (int)reader.TokenStartIndex;
                    if (reader.TokenType == JsonTokenType.StartObject) IndexRecord(ref reader, Omitted, Originals);
                    else reader.Skip(); // DumpRecords refuses a record without an id.
                    Records.Add((start, (int)reader.BytesConsumed));
                }
            }
            if (Externals.ValueKind != JsonValueKind.Array) throw new JsonException("no externals");
        }
    }

    static void IndexRecord(ref Utf8JsonReader reader, List<(int Start, int End)> omitted, Dictionary<long, Range> originals)
    {
        int start = (int)reader.TokenStartIndex;
        int before = omitted.Count;
        var id = default(Utf8JsonReader);
        bool mesh = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isId = reader.ValueTextEquals("id"u8);
            bool isType = reader.ValueTextEquals("t"u8);
            bool isData = reader.ValueTextEquals("d"u8);
            reader.Read();
            if (isId) id = reader;
            if (isType) mesh = reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("Mesh"u8);
            if (isData && reader.TokenType == JsonTokenType.StartObject)
                OmitCookedArrays(ref reader, omitted);
            else reader.Skip();
        }
        if (!mesh && omitted.Count > before) omitted.RemoveRange(before, omitted.Count - before);
        // Without cooked arrays there is no original to keep apart; DumpRecords reports a malformed id.
        if (originals.Count == 0 && omitted.Count == before) return;
        if (id.TokenType != JsonTokenType.String || !Import.ObjectId.TryParse(id.GetString(), out long pathId)) return;
        if (omitted.Count > before) originals[pathId] = start..(int)reader.BytesConsumed;
        else originals.Remove(pathId);
    }

    static void OmitCookedArrays(ref Utf8JsonReader data, List<(int Start, int End)> omitted)
    {
        while (data.Read() && data.TokenType == JsonTokenType.PropertyName)
        {
            bool cooked = data.ValueTextEquals("m_BakedTriangleCollisionMesh"u8) || data.ValueTextEquals("m_BakedConvexCollisionMesh"u8)
                || data.ValueTextEquals("m_Skin"u8) || data.ValueTextEquals("m_BindPose"u8);
            data.Read();
            int start = (int)data.BytesConsumed;
            bool array = data.TokenType == JsonTokenType.StartArray;
            data.Skip();
            int end = (int)data.BytesConsumed - 1;
            if (cooked && array && end > start) omitted.Add((start, end));
        }
    }

    sealed class FullRecords(DumpRecords runtime, Dictionary<long, Range> originals, byte[] compressed)
        : IReadOnlyDictionary<long, JsonElement>
    {
        // A tool can still inspect the original imported tree, even if the file
        // changes or is forgotten. Gameplay never inflates this second view.
        readonly Lazy<ReadOnlyMemory<byte>> source = new(() => Decompress(compressed));
        public int Count => runtime.Count;
        public IEnumerable<long> Keys => runtime.Keys;
        public IEnumerable<JsonElement> Values { get { foreach (long key in Keys) yield return this[key]; } }
        public JsonElement this[long key]
        {
            get
            {
                if (!originals.TryGetValue(key, out var range)) return runtime[key];
                var reader = new Utf8JsonReader(source.Value[range].Span);
                return JsonElement.ParseValue(ref reader);
            }
        }
        public bool ContainsKey(long key) => runtime.ContainsKey(key);
        public bool TryGetValue(long key, out JsonElement value)
        {
            if (!runtime.TryGetValue(key, out value)) return false;
            if (originals.ContainsKey(key)) value = this[key];
            return true;
        }
        public IEnumerator<KeyValuePair<long, JsonElement>> GetEnumerator()
        {
            foreach (long key in Keys) yield return KeyValuePair.Create(key, this[key]);
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static string Type(JsonElement record) => record.GetProperty("t").GetString();
    public static int ClassId(JsonElement record) => record.GetProperty("c").GetInt32();
    public static JsonElement Data(JsonElement record) => record.TryGetProperty("d", out var d) ? d : default;

    /// The side payload's file, or for a setup build that left payloads in
    /// REROLL's files ("ref" instead of "data") a locator SideFiles reads
    /// through Import.UnitySideReader.
    public string SidePath(JsonElement record, out JsonElement side)
    {
        side = default;
        if (!record.TryGetProperty("side", out side)) return null;
        if (side.TryGetProperty("data", out var data)) return Path.Combine(Directory, data.GetString());
        if (side.TryGetProperty("ref", out var extension))
            return Import.UnitySideReader.Locator(Path.GetFileName(Directory), Name, record.GetProperty("id").GetString(), extension.GetString(),
                side.TryGetProperty("at", out var at) && side.TryGetProperty("size", out var size) ? (at.GetInt64(), size.GetInt64()) : null);
        return null;
    }
}

/// A record of an asset file, read when it is asked for. The file stays packed for it (a scene's own file would not:
/// that one is let go as soon as the scene is built).
internal sealed class DumpRecord(SerializedFileData file, long id)
{
    internal JsonElement Data => SerializedFileData.Data(file.RuntimeObjects[id]);
}

/// Reads the Unity data that Import/UnityDump.cs writes (game-data/cs, or local/imported/cs).
public sealed class DumpStore
{
    public readonly string Root;
    readonly Dictionary<string, string> groupOfFile = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<string>> filesOfGroup = new(StringComparer.OrdinalIgnoreCase);
    // index.json's exact spelling of each file. Externals name CABs in lower
    // case; case-sensitive storage (Android, Linux) needs the on-disk name.
    readonly Dictionary<string, string> canonicalName = new(StringComparer.OrdinalIgnoreCase);
    // Files parse at most once. Prefetching workers and the main thread share
    // one Lazy per file: a caller that needs a file mid-parse waits for it.
    readonly ConcurrentDictionary<string, Lazy<SerializedFileData>> loaded = new(StringComparer.OrdinalIgnoreCase);

    public DumpStore(string root)
    {
        Root = root;
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "index.json")));
        foreach (var source in index.RootElement.GetProperty("sources").EnumerateObject())
        {
            var group = source.Value.GetProperty("group").GetString();
            var files = new List<string>();
            foreach (var f in source.Value.GetProperty("files").EnumerateArray())
            {
                files.Add(f.GetString());
                groupOfFile[f.GetString()] = group;
                canonicalName[f.GetString()] = f.GetString();
            }
            filesOfGroup[group] = files;
        }
    }

    /// Unity externals name files by archive path; the dump names them by
    /// serialized file name.
    public static string NormalizeExternal(string path)
    {
        if (path == null) return null;
        var slash = path.LastIndexOf('/');
        return slash >= 0 ? path.Substring(slash + 1) : path;
    }

    public bool Has(string serializedName) => groupOfFile.ContainsKey(serializedName);

    public IReadOnlyList<string> FilesOfGroup(string group) =>
        filesOfGroup.TryGetValue(group, out var files) ? files : Array.Empty<string>();

    public SerializedFileData Load(string serializedName) => Entry(serializedName)?.Value;

    /// Whether `serializedName` has been parsed or is being parsed.
    public bool IsLoadingOrLoaded(string serializedName) => serializedName != null && loaded.ContainsKey(serializedName);

    /// Drops the cached parse of `serializedName`. Holders of the parsed file
    /// keep it alive; the next Load re-reads it from disk.
    public void Forget(string serializedName) => loaded.TryRemove(serializedName, out _);

    internal int ReleaseIndex(string serializedName) =>
        loaded.TryRemove(serializedName, out var entry) && entry.IsValueCreated ? entry.Value.PayloadBytes : 0;

    /// Between loads: packs the parsed files on a worker, then `Unload` drops their parsed form.
    internal System.Threading.Tasks.Task Pack()
    {
        var files = Parsed();
        return System.Threading.Tasks.Task.Run(() => { foreach (var file in files) file.RuntimeObjects.Pack(); });
    }

    /// Returns the bytes of text let go.
    internal long Unload()
    {
        long unloaded = 0;
        foreach (var file in Parsed()) unloaded += file.RuntimeObjects.Unload();
        return unloaded;
    }

    List<SerializedFileData> Parsed()
    {
        var files = new List<SerializedFileData>();
        foreach (var pair in loaded) if (pair.Value.IsValueCreated) files.Add(pair.Value.Value);
        return files;
    }

    /// Parses files on worker threads ahead of a synchronous Load. Results are
    /// identical to loading on the caller; this only moves the work earlier.
    public void Prefetch(IEnumerable<string> serializedNames)
    {
        foreach (var name in serializedNames)
        {
            if (name == null || loaded.ContainsKey(name)) continue;
            var entry = Entry(name);
            if (entry != null) ThreadPool.UnsafeQueueUserWorkItem(static e => { try { _ = e.Value; } catch { } }, entry, preferLocal: false);
        }
    }

    Lazy<SerializedFileData> Entry(string serializedName)
    {
        if (serializedName == null) return null;
        if (loaded.TryGetValue(serializedName, out var entry)) return entry;
        if (!canonicalName.TryGetValue(serializedName, out var canonical)) return null;
        // Keep captures inside the miss-only factory. Capturing `group` in
        // this method allocates a display class even on the cached return.
        return loaded.GetOrAdd(canonical, static (name, store) => store.NewEntry(name), this);
    }

    // ExecutionAndPublication caches a thrown exception for good. Drop this
    // entry on a failed parse (only this one: a later Forget and reload may
    // have replaced it) so the next Load reads the file again.
    Lazy<SerializedFileData> NewEntry(string name)
    {
        Lazy<SerializedFileData> entry = null;
        entry = new Lazy<SerializedFileData>(() =>
        {
            try { return Parse(name, groupOfFile[name]); }
            catch
            {
                loaded.TryRemove(new KeyValuePair<string, Lazy<SerializedFileData>>(name, entry));
                throw;
            }
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        return entry;
    }

    SerializedFileData Parse(string serializedName, string group)
    {
        var directory = Path.Combine(Root, group);
        return SerializedFileData.Read(serializedName, directory, File.ReadAllBytes(Path.Combine(directory, serializedName + ".json.zst")));
    }

    /// A scene's own file (Unity's names for them), not one of its assets'.
    internal static bool IsScene(string serializedName) => !serializedName.EndsWith("Assets", StringComparison.OrdinalIgnoreCase) &&
        (serializedName.StartsWith("BuildPlayer-", StringComparison.OrdinalIgnoreCase) || serializedName.StartsWith("level", StringComparison.OrdinalIgnoreCase));

    /// The serialized file a PPtr's m_FileID points at, relative to `from`.
    public string Target(SerializedFileData from, int fileId) =>
        fileId == 0 ? from.Name : fileId - 1 < from.Externals.Length ? from.Externals[fileId - 1] : null;
}
