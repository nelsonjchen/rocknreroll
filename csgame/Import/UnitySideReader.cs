using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace KatamariReroll.Import;

/// Reads side payloads (texture, cubemap, mesh, font and text bytes) straight
/// from the player's REROLL files at runtime, for a setup build that imported
/// only the object graph (UnityDump.WritePayloads false). It runs the same
/// UnityDump.Side code the importer used to write them, so the bytes match a
/// full import's side files exactly.
///
/// A payload is named by a locator: Scheme + group + "|" + serialized file +
/// "|" + path id + "." + extension, optionally followed by "@" + offset + "+"
/// + size: where the object lies in its serialized file. The dump group is a
/// source name with '/' as "__". With an offset, a read is one positioned
/// read and a parse with the engine's class layout (these are engine classes
/// of REROLL's Unity version), with no metadata. Without one, the source's
/// serialized-file metadata is parsed once per handle and the object found by
/// path id. A bundle is read through its LZ4 blocks on demand, never unpacked
/// whole. Each source has up to HandlesPerSource handles, so SideFiles'
/// reader threads and the main thread read one mission bundle in parallel.
public sealed class UnitySideReader
{
    public const string Scheme = "reroll-side:";

    /// One open handle on a source; used by one thread at a time.
    sealed class Source
    {
        public AssetsManager Manager;
        public BundleFileInstance Bundle;
        public string Path;
        public Func<string, long, long, byte[]> Resource;
        public delegate void Into(string resource, long offset, Span<byte> to);
        public Into ResourceInto;
        Dictionary<string, AssetsFileInstance> files;

        /// `size` bytes at `offset` of serialized file `name`.
        public byte[] ReadAt(string name, long offset, long size)
        {
            if (Bundle != null)
            {
                int index = Bundle.file.GetFileIndex(name);
                if (index < 0) return null;
                Bundle.file.GetFileRange(index, out long start, out _);
                return ReadBytes(Bundle, start + offset, size);
            }
            if (!string.Equals(System.IO.Path.GetFileName(Path), name, StringComparison.OrdinalIgnoreCase)) return null;
            using var stream = File.OpenRead(Path);
            stream.Position = offset;
            var bytes = new byte[size];
            stream.ReadExactly(bytes);
            return bytes;
        }

        BundleBlocks Blocks => Bundle?.file.DataReader.BaseStream as BundleBlocks;
        public void ForgetBlocks() => Blocks?.Forget();
        public void Close() { try { Manager.UnloadAll(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { } }
        public void Lose() => Blocks?.Lose();
        public bool Holding => Blocks is { Holding: true };

        /// The source's serialized files, parsed on first use.
        public Dictionary<string, AssetsFileInstance> Files
        {
            get
            {
                if (files != null) return files;
                files = new(StringComparer.OrdinalIgnoreCase);
                if (Bundle != null)
                {
                    for (int i = 0; i < Bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
                        if (Bundle.file.IsAssetsFile(i))
                        {
                            var inst = Manager.LoadAssetsFileFromBundle(Bundle, i, false);
                            files[inst.name] = inst;
                        }
                }
                else
                {
                    var inst = Manager.LoadAssetsFile(Path, false);
                    files[inst.name] = inst;
                }
                return files;
            }
        }
    }

    sealed class Pool
    {
        public readonly ConcurrentBag<Source> Idle = new();
        public int Opened;
    }

    /// SideFiles runs four reader threads and the main thread reads too; a
    /// handle costs only its bundle directory, so none of them waits.
    const int HandlesPerSource = 8;
    readonly string dataRoot;
    readonly ClassLayouts classes;
    readonly ConcurrentDictionary<string, Pool> pools = new(StringComparer.OrdinalIgnoreCase);

    public UnitySideReader(string dataRoot, ClassLayouts classes = null)
    {
        this.dataRoot = dataRoot;
        this.classes = classes ?? ClassLayouts.Embedded();
    }

    static readonly ConcurrentDictionary<string, UnitySideReader> shared = new(StringComparer.Ordinal);

    /// One reader per REROLL data folder, shared by every caller.
    public static UnitySideReader For(string dataRoot) => shared.GetOrAdd(dataRoot, root => new UnitySideReader(root));

    public static bool IsLocator(string path) => path != null && path.StartsWith(Scheme, StringComparison.Ordinal);

    public static string Locator(string group, string serializedFile, string pathId, string extension, (long At, long Size)? located = null) =>
        Scheme + group + "|" + serializedFile + "|" + pathId + "." + extension + (located is { } l ? "@" + l.At + "+" + l.Size : "");

    /// Engine class of each payload extension (Unity 2018.1 class ids).
    static int ClassOf(string extension) => extension switch
    {
        "tex" => 28, "cube" => 89, "mesh" => 43, "ttf" => 128, "bytes" => 49,
        _ => throw new FormatException($"unknown side extension {extension}"),
    };

    /// The payload a locator names, or null when the object or its payload
    /// isn't there.
    public byte[] Read(string locator)
    {
        if (!IsLocator(locator)) throw new ArgumentException("not a side locator", nameof(locator));
        var parts = locator.Substring(Scheme.Length).Split('|');
        if (parts.Length != 3) throw new FormatException(locator);
        var tail = parts[2];
        var dot = tail.IndexOf('.');
        var at = tail.IndexOf('@');
        if (dot < 0) throw new FormatException(locator);
        var pathId = ObjectId.Parse(tail.AsSpan(0, dot));
        if (trace)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var traced = Read(parts, tail, dot, at, pathId);
            Console.WriteLine($"[sides] read {parts[0]} {tail} {clock.Elapsed.TotalMilliseconds:F2} ms {traced?.Length ?? 0} bytes thread {Environment.CurrentManagedThreadId}");
            return traced;
        }
        return Read(parts, tail, dot, at, pathId);
    }

    byte[] Read(string[] parts, string tail, int dot, int at, long pathId)
    {
        return With(parts[0], source =>
        {
            TypeNode tree;
            byte[] bytes;
            string kind;
            if (at > 0)
            {
                var plus = tail.IndexOf('+', at);
                int classId = ClassOf(tail[(dot + 1)..at]);
                bytes = source.ReadAt(parts[1], long.Parse(tail.AsSpan(at + 1, plus - at - 1)), long.Parse(tail.AsSpan(plus + 1)));
                if (bytes == null) return null;
                tree = classes.Get(classId);
                kind = classes.Name(classId);
            }
            else
            {
                if (!source.Files.TryGetValue(parts[1], out var inst)) return null;
                var info = inst.file.GetAssetInfo(pathId);
                if (info == null) return null;
                tree = UnityDump.TreeFor(classes, inst.file, info);
                kind = UnityDump.ClassName(classes, info.TypeId, tree);
                bytes = UnityDump.ReadObject(inst, info);
            }
            var d = (TreeDict)UnityDump.ReadChecked(tree, bytes);
            byte[] payload = null;
            UnityDump.Side(kind, d, source.Resource, (_, data) => { payload = data; return new("ref", ""); });
            return payload;
        });
    }

    /// `size` bytes at `offset` of a resource file (an AudioClip's or a
    /// streamed texture's m_Source) belonging to `group`.
    public byte[] ReadResource(string group, string resource, long offset, long size) =>
        With(group, source => source.Resource(resource, offset, size));

    /// ReadResource into memory the caller owns.
    public unsafe void ReadResource(string group, string resource, long offset, Span<byte> to)
    {
        fixed (byte* start = to)
        {
            var (at, size) = ((nint)start, to.Length);
            With(group, source => { source.ResourceInto(resource, offset, new Span<byte>((void*)at, size)); return true; });
        }
    }

    // Not BinaryReader.ReadBytes, which reads some streams as ReadInto says: the shared pool kept 64 MB after a
    // stage's largest picture.
    static byte[] ReadBytes(BundleFileInstance bundle, long at, long size)
    {
        var bytes = new byte[size];
        bundle.file.DataReader.Position = at;
        ReadInto(bundle.file.DataReader.BaseStream, bytes);
        return bytes;
    }

    static void ReadInto(Stream stream, Span<byte> to)
    {
        // Stream.Read(Span) copies through a rented array of the span's size
        // when a stream has no version of its own: ask for a little at a time.
        while (to.Length > 0)
        {
            int read = stream.Read(to[..Math.Min(to.Length, 1 << 16)]);
            if (read == 0) throw new EndOfStreamException();
            to = to[read..];
        }
    }

    /// Runs `work` with an idle handle on `group`, opening one while fewer than
    /// HandlesPerSource exist, otherwise waiting for one to come back.
    T With<T>(string group, Func<Source, T> work)
    {
        var pool = pools.GetOrAdd(group, _ => new Pool());
        Source source;
        while (!pool.Idle.TryTake(out source))
        {
            if (Interlocked.Increment(ref pool.Opened) <= HandlesPerSource)
            {
                try { source = Open(group); break; }
                catch { Interlocked.Decrement(ref pool.Opened); throw; }
            }
            Interlocked.Decrement(ref pool.Opened);
            lock (pool) if (pool.Idle.IsEmpty) Monitor.Wait(pool, 50);
        }
        try
        {
            try { return work(source); }
            // A drive that went away takes the open file with it, also when it is back: once more with a new handle.
            catch (Exception e) when (source.Bundle != null && e is (IOException and not FileNotFoundException) or UnauthorizedAccessException or ObjectDisposedException)
            {
                source.Close();
                source = null;
                source = Open(group);
                return work(source);
            }
        }
        finally
        {
            if (source != null) pool.Idle.Add(source); else Interlocked.Decrement(ref pool.Opened);
            lock (pool) Monitor.Pulse(pool);
        }
    }

    /// Lets go of the unpacked blocks that idle handles keep, up to 3 MB each: 80 MB after a mission's load.
    /// The files stay open.
    public void ForgetBlocks()
    {
        foreach (var pool in pools.Values)
        {
            // Taken all before any goes back: a bag hands out first what the same thread put in last.
            var idle = new List<Source>();
            while (pool.Idle.TryTake(out var source)) idle.Add(source);
            foreach (var source in idle)
            {
                source.ForgetBlocks();
                pool.Idle.Add(source);
            }
            lock (pool) Monitor.PulseAll(pool);
        }
    }

    /// The idle handles of `group`, and those of them that hold unpacked blocks (for tests).
    internal (int Idle, int Holding) Handles(string group)
    {
        int idle = 0, holding = 0;
        if (pools.TryGetValue(group, out var pool))
            foreach (var source in pool.Idle) { idle++; if (source.Holding) holding++; }
        return (idle, holding);
    }

    /// The idle handles of `group` lose their file, as when its drive is unplugged and comes back (for tests).
    internal void Lose(string group)
    {
        if (pools.TryGetValue(group, out var pool)) foreach (var source in pool.Idle) source.Lose();
    }

    /// The dump group of a REROLL file (UnityDump: source name, '/' as "__").
    public string Group(string path)
    {
        var full = Path.GetFullPath(path);
        var bundles = Path.GetFullPath(Path.Combine(dataRoot, "StreamingAssets", "StandaloneWindows")) + Path.DirectorySeparatorChar;
        var resources = Path.GetFullPath(Path.Combine(dataRoot, "Resources")) + Path.DirectorySeparatorChar;
        if (full.StartsWith(bundles, StringComparison.Ordinal)) return "bundle__" + full.Substring(bundles.Length);
        if (full.StartsWith(resources, StringComparison.Ordinal)) return "Resources__" + full.Substring(resources.Length);
        return Path.GetFileName(full);
    }

    /// The REROLL file a dump group came from (UnityDump.Sources).
    public string SourcePath(string group)
    {
        if (group.StartsWith("bundle__", StringComparison.Ordinal))
            return Path.Combine(dataRoot, "StreamingAssets", "StandaloneWindows", group.Substring("bundle__".Length));
        if (group.StartsWith("Resources__", StringComparison.Ordinal))
            return Path.Combine(dataRoot, "Resources", group.Substring("Resources__".Length));
        return Path.Combine(dataRoot, group);
    }

    /// KATAMARI_SIDE_TRACE=1: log each handle's open time (diagnostics).
    static readonly bool trace = Environment.GetEnvironmentVariable("KATAMARI_SIDE_TRACE") == "1";

    /// A handle: the bundle's directory only (its metadata loads on demand).
    Source Open(string group)
    {
        var clock = trace ? System.Diagnostics.Stopwatch.StartNew() : null;
        var path = SourcePath(group);
        var source = new Source { Manager = new AssetsManager(), Path = path };
        if (group.StartsWith("bundle__", StringComparison.Ordinal))
        {
            // Not unpacked: AssetsTools reads LZ4 bundles block by block.
            var bundle = source.Bundle = source.Manager.LoadBundleFile(path, false);
            if (bundle.file.DataReader.BaseStream is LZ4BlockStream packed)
                bundle.file.DataReader = new AssetsFileReader(new BundleBlocks(packed.BaseStream, packed.BaseOffset, bundle.file.BlockAndDirInfo.BlockInfos));
            source.Resource = (resource, offset, size) =>
            {
                var entryName = resource[(resource.LastIndexOf('/') + 1)..];
                int index = bundle.file.GetFileIndex(entryName);
                if (index < 0) throw new FileNotFoundException(resource);
                bundle.file.GetFileRange(index, out long start, out _);
                return ReadBytes(bundle, start + offset, size);
            };
            source.ResourceInto = (resource, offset, to) =>
            {
                int index = bundle.file.GetFileIndex(resource[(resource.LastIndexOf('/') + 1)..]);
                if (index < 0) throw new FileNotFoundException(resource);
                bundle.file.GetFileRange(index, out long start, out _);
                bundle.file.DataReader.Position = start + offset;
                ReadInto(bundle.file.DataReader.BaseStream, to);
            };
        }
        else
        {
            var directory = Path.GetDirectoryName(path);
            source.Resource = (resource, offset, size) =>
            {
                using var stream = File.OpenRead(Path.Combine(directory, resource[(resource.LastIndexOf('/') + 1)..]));
                stream.Position = offset;
                var bytes = new byte[size];
                stream.ReadExactly(bytes);
                return bytes;
            };
            source.ResourceInto = (resource, offset, to) =>
            {
                using var stream = File.OpenRead(Path.Combine(directory, resource[(resource.LastIndexOf('/') + 1)..]));
                stream.Position = offset;
                ReadInto(stream, to);
            };
        }
        if (clock != null) Console.WriteLine($"[sides] open {group} {clock.Elapsed.TotalMilliseconds:F1} ms on thread {Environment.CurrentManagedThreadId}");
        return source;
    }
}
