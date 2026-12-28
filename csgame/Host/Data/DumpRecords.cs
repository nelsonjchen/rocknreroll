using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace KatamariReroll.Data;

/// The records of one dumped file, parsed in blocks of about BlockBytes of text.
/// Between loads the blocks are kept packed, a twentieth of their parsed size (60 MB of
/// text and its 100 MB token index in a large mission), and one is parsed again when a
/// record in it is asked for: under a millisecond, where the whole file takes up to a second.
internal sealed class DumpRecords : IReadOnlyDictionary<long, JsonElement>
{
    // Text and index each stay under the 85 KB of the large-object heap. Its regions are never moved, so a few
    // arrays that stay kept 0.6 GB of holes between them after a large mission's load.
    const int BlockBytes = 24 << 10;
    // A scene's own file, up to 66 MB, is let go whole as soon as the scene is built: in arrays that the collector
    // does not carry from one generation to the next, a pause of 0.05 to 0.1 s in the middle of a load.
    const int SceneBlockBytes = 1 << 20;

    readonly record struct Place(int Block, int Index, int ClassId);

    sealed class Block
    {
        internal JsonElement Root;
        internal volatile JsonElement[] Parsed;
        internal byte[] Packed;
        internal int Length;
    }

    readonly Dictionary<long, Place> places = new();
    readonly List<Block> blocks = new();
    readonly List<long> order;

    // Blocks parsed since the last Unload, in every file.
    static int parsedBlocks;
    internal static int ParsedBlocks => Volatile.Read(ref parsedBlocks);
    internal static void Unloaded(int count) => Interlocked.Add(ref parsedBlocks, -count);

    DumpRecords(List<long> order) => this.order = order;

    /// A document parsed as a whole (contracts and small authored files).
    internal DumpRecords(JsonElement objects, List<long> order) : this(order)
    {
        var parsed = new JsonElement[objects.GetArrayLength()];
        int i = 0;
        foreach (var record in objects.EnumerateArray()) parsed[i++] = record;
        AddBlock(new Block { Root = objects, Parsed = parsed }, Array.ConvertAll(parsed, Identity));
    }

    /// `ranges` are the records in `source`, less the parts in `omitted` (both in file order).
    internal static unsafe DumpRecords Read(ReadOnlySpan<byte> source, List<(int Start, int End)> ranges,
        List<(int Start, int End)> omitted, List<long> order, bool scene, out int payload)
    {
        var spans = new List<(int First, int Last, int Omit, int Length)>();
        for (int first = 0, omit = 0; first < ranges.Count;)
        {
            int last = first, length = 1;
            do length += ranges[last].End - ranges[last].Start + 1;
            while (++last < ranges.Count && length < (scene ? SceneBlockBytes : BlockBytes));
            spans.Add((first, last, omit, length));
            while (omit < omitted.Count && omitted[omit].Start < ranges[last - 1].End) omit++;
            first = last;
        }
        var read = new Block[spans.Count];
        var places = new (long Id, int ClassId)[ranges.Count];
        fixed (byte* start = source)
        {
            nint at = (nint)start; // Pinned until every worker is done.
            int size = source.Length;
            void Read(int index)
            {
                var (first, last, omit, length) = spans[index];
                var source = new ReadOnlySpan<byte>((void*)at, size);
                var text = ArrayPool<byte>.Shared.Rent(length);
                try
                {
                    int to = 0;
                    for (int i = first; i < last; i++)
                    {
                        text[to++] = i == first ? (byte)'[' : (byte)',';
                        int from = ranges[i].Start;
                        for (; omit < omitted.Count && omitted[omit].Start < ranges[i].End; omit++)
                        {
                            source[from..omitted[omit].Start].CopyTo(text.AsSpan(to));
                            to += omitted[omit].Start - from;
                            from = omitted[omit].End;
                        }
                        source[from..ranges[i].End].CopyTo(text.AsSpan(to));
                        to += ranges[i].End - from;
                    }
                    text[to++] = (byte)']';
                    var block = new Block { Length = to };
                    Parse(block, text.AsMemory(0, to));
                    for (int i = first; i < last; i++) places[i] = Identity(block.Parsed[i - first]);
                    read[index] = block;
                }
                finally { ArrayPool<byte>.Shared.Return(text); }
            }
            // The rest take a few milliseconds.
            int next = -1;
            void ReadSome() { for (int i; (i = Interlocked.Increment(ref next)) < spans.Count;) Read(i); }
            long total = 0;
            foreach (var span in spans) total += span.Length;
            if (total < OwnThreadBytes) ReadSome();
            else OnOwnThreads(!scene || spans.Count < 4 ? 1 : Math.Clamp(Environment.ProcessorCount / 3, 1, 3), ReadSome);
        }
        var records = new DumpRecords(order);
        payload = 0;
        for (int i = 0; i < read.Length; i++)
        {
            records.AddBlock(read[i], places.AsSpan(spans[i].First, spans[i].Last - spans[i].First));
            payload += read[i].Length;
        }
        return records;
    }

    // JsonDocument indexes a text in arrays of the shared pool, which keeps them for the thread that gave them
    // back: about 40 MB after a mission's load, on threads that did not need them again. They go with a thread that ends.
    const long OwnThreadBytes = 1 << 20;

    static void OnOwnThreads(int count, Action work)
    {
        ExceptionDispatchInfo failed = null;
        var threads = new Thread[count];
        for (int i = 0; i < count; i++)
        {
            threads[i] = new Thread(() =>
            {
                try { work(); }
                catch (Exception error) { Interlocked.CompareExchange(ref failed, ExceptionDispatchInfo.Capture(error), null); }
            }) { IsBackground = true, Name = "Dump reader" };
            threads[i].Start();
        }
        foreach (var thread in threads) thread.Join();
        failed?.Throw();
    }

    // A document keeps the pool's array for its index, up to twice as large as it need be. The clone has its own
    // copy of the text and an index of exactly the size used (as ParseValue does, which reads the text twice).
    static void Parse(Block block, ReadOnlyMemory<byte> text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement.Clone();
        var parsed = new JsonElement[root.GetArrayLength()];
        int i = 0;
        foreach (var record in root.EnumerateArray()) parsed[i++] = record;
        block.Root = root;
        block.Parsed = parsed;
        Interlocked.Increment(ref parsedBlocks);
    }

    static (long Id, int ClassId) Identity(JsonElement record) => (Import.ObjectId.Parse(record.GetProperty("id").GetString()),
        record.TryGetProperty("c", out var c) && c.TryGetInt32(out int number) ? number : 0);

    void AddBlock(Block block, ReadOnlySpan<(long Id, int ClassId)> identities)
    {
        for (int i = 0; i < identities.Length; i++)
        {
            places[identities[i].Id] = new Place(blocks.Count, i, identities[i].ClassId);
            order.Add(identities[i].Id);
        }
        blocks.Add(block);
    }

    JsonElement At(Place place) => (blocks[place.Block].Parsed ?? Open(blocks[place.Block]))[place.Index];

    static JsonElement[] Open(Block block)
    {
        lock (block)
        {
            if (block.Parsed is { } parsed) return parsed;
            var text = ArrayPool<byte>.Shared.Rent(block.Length);
            try
            {
                using var decompressor = new ZstdSharp.Decompressor();
                Parse(block, text.AsMemory(0, decompressor.Unwrap(block.Packed, text)));
            }
            finally { ArrayPool<byte>.Shared.Return(text); }
            return block.Parsed;
        }
    }

    /// Packs the blocks that are not packed yet. Any thread; what is parsed stays so.
    internal void Pack()
    {
        ZstdSharp.Compressor compressor = null;
        try
        {
            foreach (var block in blocks)
                lock (block)
                {
                    if (block.Packed != null || block.Length == 0 || block.Parsed == null) continue;
                    compressor ??= new ZstdSharp.Compressor(1);
                    block.Packed = compressor.Wrap(JsonMarshal.GetRawUtf8Value(block.Root)).ToArray();
                }
        }
        finally { compressor?.Dispose(); }
    }

    /// Lets go of the parsed form of every packed block. A record still in use keeps its own.
    /// Returns the bytes of text let go. The caller sees to it that no load is running: a load
    /// knows prepared fonts and pictures by their record.
    internal int Unload()
    {
        int unloaded = 0;
        foreach (var block in blocks)
            lock (block)
            {
                if (block.Packed == null || block.Parsed == null) continue;
                block.Parsed = null;
                block.Root = default;
                unloaded += block.Length;
            }
        return unloaded;
    }

    /// The record's Unity class, without parsing its block.
    internal int ClassId(long id) => places.TryGetValue(id, out var place) ? place.ClassId : 0;

    internal (long Text, long Packed, int Blocks, int Open) Size()
    {
        long text = 0, packed = 0; int open = 0;
        foreach (var block in blocks)
        {
            packed += block.Packed?.Length ?? 0;
            if (block.Parsed == null) continue;
            open++; text += block.Length;
        }
        return (text, packed, blocks.Count, open);
    }

    public int Count => places.Count;
    public IEnumerable<long> Keys => places.Keys;
    public IEnumerable<JsonElement> Values { get { foreach (var place in places.Values) yield return At(place); } }
    public JsonElement this[long id] => At(places[id]);
    public bool ContainsKey(long id) => places.ContainsKey(id);
    public bool TryGetValue(long id, out JsonElement record)
    {
        bool found = places.TryGetValue(id, out var place);
        record = found ? At(place) : default;
        return found;
    }
    public IEnumerator<KeyValuePair<long, JsonElement>> GetEnumerator()
    {
        foreach (var (id, place) in places) yield return KeyValuePair.Create(id, At(place));
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
