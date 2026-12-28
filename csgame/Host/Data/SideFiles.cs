using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace KatamariReroll.Data;

/// Raw side files (texture, mesh, cubemap, font and text payloads) read ahead
/// on worker threads while the main thread builds a scene. Unity streams these
/// in the background during LoadSceneAsync; here the main thread still builds
/// every object in the original order, and takes bytes a worker has already
/// read (otherwise it reads the file itself, as before). The main thread never
/// waits on read-ahead.
///
/// Each prefetched file is handed out once and then dropped. Files nobody
/// took expire after a few seconds, and a byte budget bounds what can be held.
public static class SideFiles
{
    sealed class Entry
    {
        public readonly string Path;
        public readonly long Queued = Environment.TickCount64;
        public byte[] Bytes;
        /// Bytes held (counted against the budget); -1 once taken or expired.
        public long Size;
        public Entry(string path) { Path = path; }
    }

    const long Budget = 256L << 20;
    const long ExpiryMs = 10_000;
    const int Readers = 4;
    static readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    static readonly BlockingCollection<Entry> queue = new();
    static long outstanding;
    static int readersStarted;
    // Expiry must also run when there is no subsequent scene load.
    static readonly Timer expiry = new(_ => Expire(), null, ExpiryMs, 1_000);

    /// The file's bytes, or null when it does not exist. `path` may be an
    /// Import.UnitySideReader locator (DumpStore.SidePath).
    public static byte[] Read(string path)
    {
        if (path == null) return null;
        bool queued = entries.TryRemove(path, out var entry);
        if (queued && Take(entry) is { } bytes)
        {
            if (traceTakes) Console.WriteLine($"[sides] take hit {path}");
            return Remember(path, bytes);
        }
        if (recent.TryGetValue(path, out var kept))
        {
            if (traceTakes) Console.WriteLine($"[sides] take recent {path}");
            return kept.Bytes;
        }
        if (traceTakes) Console.WriteLine($"[sides] take miss queued={queued} outstanding={Interlocked.Read(ref outstanding) >> 20}MB t={Environment.TickCount64} {path}");
        return Remember(path, Load(path));
    }

    // Mesh and texture payloads read from REROLL's files, kept a few seconds
    // after they are handed out. A mesh is read twice while a scene builds
    // (Unity-side vertex arrays, then the Godot mesh); a side file's second
    // read is a cheap cached file read, a locator's would parse and convert
    // the object again. Readers only read these arrays. Of a large mission's
    // pictures two larger than this were asked for again; the rest of them,
    // 250 MB, only waited.
    const long RecentBudget = 256L << 20, RecentPicture = 512L << 10;
    static readonly ConcurrentDictionary<string, (byte[] Bytes, long Tick)> recent = new(StringComparer.Ordinal);
    static long recentBytes;

    /// Payloads are held for scenes just read; they expire ExpiryMs after the last one.
    internal static bool Holding => Interlocked.Read(ref recentBytes) > 0 || Interlocked.Read(ref outstanding) > 0;

    /// The scenes that read these are built.
    internal static void Forget()
    {
        foreach (var pair in recent)
            if (recent.TryRemove(pair)) Interlocked.Add(ref recentBytes, -pair.Value.Bytes.Length);
        if (reroll.IsValueCreated) reroll.Value.ForgetBlocks();
    }

    static byte[] Remember(string path, byte[] bytes)
    {
        if (bytes == null || !Import.UnitySideReader.IsLocator(path) || !(path.Contains(".mesh", StringComparison.Ordinal) || path.Contains(".tex", StringComparison.Ordinal)))
            return bytes;
        if (bytes.Length > RecentPicture && !path.Contains(".mesh", StringComparison.Ordinal)) return bytes;
        if (Interlocked.Read(ref recentBytes) + bytes.Length <= RecentBudget && recent.TryAdd(path, (bytes, Environment.TickCount64)))
            Interlocked.Add(ref recentBytes, bytes.Length);
        return bytes;
    }

    static readonly bool traceTakes = Environment.GetEnvironmentVariable("KATAMARI_SIDE_TRACE") == "1";
    static readonly Lazy<Import.UnitySideReader> reroll = new(() => Import.UnitySideReader.For(UnityEngine.Application.DataRoot));
    static byte[] Load(string path)
    {
        if (Import.UnitySideReader.IsLocator(path)) return reroll.Value.Read(path);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// Queues `paths` for the reader threads, in the order they are yielded.
    /// Enumerates on the calling (worker) thread.
    public static void Prefetch(IEnumerable<string> paths) => Prefetch(paths, false);

    internal static void Prefetch(IEnumerable<string> paths, bool readTextures)
    {
        StartReaders();
        Expire();
        if (traceTakes) Console.WriteLine($"[sides] prefetch start t={Environment.TickCount64}");
        foreach (var path in paths)
        {
            var entry = new Entry(path);
            if (!entries.TryAdd(path, entry)) continue;
            // A staged bundle's worker can finish its atlas reads before it
            // signals the main thread to begin resolving prop materials.
            if (readTextures && path.EndsWith(".tex", StringComparison.Ordinal)) ReadEntry(entry);
            else queue.Add(entry);
        }
    }

    static void Expire()
    {
        long expired = Environment.TickCount64 - ExpiryMs;
        foreach (var pair in recent)
            if (pair.Value.Tick < expired && recent.TryRemove(pair)) Interlocked.Add(ref recentBytes, -pair.Value.Bytes.Length);
        foreach (var pair in entries)
            if (pair.Value.Queued < expired && entries.TryRemove(pair.Key, out var stale)) Take(stale);
    }

    /// Atomically takes the published bytes and releases their reservation.
    static byte[] Take(Entry entry)
    {
        lock (entry)
        {
            if (entry.Size > 0) Interlocked.Add(ref outstanding, -entry.Size);
            entry.Size = -1;
            var bytes = entry.Bytes;
            entry.Bytes = null;
            return bytes;
        }
    }

    static bool Reserve(long size)
    {
        long used = Interlocked.Read(ref outstanding);
        while (size <= Budget - used)
        {
            long previous = Interlocked.CompareExchange(ref outstanding, used + size, used);
            if (previous == used) return true;
            used = previous;
        }
        return false;
    }

    static void StartReaders()
    {
        if (Interlocked.Exchange(ref readersStarted, 1) != 0) return;
        for (int i = 0; i < Readers; i++)
            new Thread(ReadLoop) { IsBackground = true, Name = "SideFiles reader", Priority = ThreadPriority.BelowNormal }.Start();
    }

    static void ReadLoop()
    {
        foreach (var entry in queue.GetConsumingEnumerable()) ReadEntry(entry);
    }

    static void ReadEntry(Entry entry)
    {
        // Already taken by the main thread, expired, or over budget: skip.
        if (Interlocked.Read(ref entry.Size) < 0 || Interlocked.Read(ref outstanding) >= Budget) return;
        byte[] bytes;
        try { bytes = Load(entry.Path); }
        catch { bytes = null; }
        if (bytes == null || bytes.Length == 0) return;
        lock (entry)
        {
            // Account before publication. Simultaneous readers must not
            // each admit a whole file beyond the cache's byte budget.
            if (entry.Size < 0 || !Reserve(bytes.Length)) return;
            entry.Size = bytes.Length;
            entry.Bytes = bytes;
        }
    }

    /// Side file of a dumped record that the loader reads as a whole.
    public static string PathOf(SerializedFileData file, System.Text.Json.JsonElement record)
    {
        if (!record.TryGetProperty("side", out _)) return null;
        var type = SerializedFileData.Type(record);
        if (type is not ("Texture2D" or "Mesh" or "Cubemap" or "Font" or "TextAsset")) return null;
        if (type == "Texture2D" && TextureLoader.MadeWhenShown(file, record)) return null;
        return file.SidePath(record, out _);
    }
}
