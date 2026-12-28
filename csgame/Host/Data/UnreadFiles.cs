using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Object = UnityEngine.Object;

namespace KatamariReroll.Data;

/// Pictures and fonts whose file couldn't be read when they were built, because REROLL's drive was away. They
/// are empty until it is back: one's file after another's is tried on another thread, a second after each failure, and
/// once it can be read all of them are filled, a few in each frame.
static class UnreadFiles
{
    const double FrameMs = 4;
    readonly record struct Entry(WeakReference<Object> Asset, string Path, Action<Object> Fill);
    static readonly object gate = new();
    static readonly Queue<Entry> entries = new();
    static Task trial;
    static long askAgain;
    static bool readable;

    /// What a drive that went away gives, also a file that isn't there any more.
    internal static bool Unreadable(Exception e) => e is System.IO.IOException or UnauthorizedAccessException or ObjectDisposedException;

    /// `fill` reads `path` again, on the main thread. It must not hold `asset`: one nobody uses any more is dropped.
    internal static void Add(Object asset, string path, Action<Object> fill)
    {
        lock (gate)
        {
            if (entries.Count == 0) (readable, askAgain) = (false, Environment.TickCount64 + 1000);
            entries.Enqueue(new(new(asset), path, fill));
        }
    }

    internal static void Tick()
    {
        if (entries.Count == 0) return;
        if (!readable)
        {
            if (trial == null)
            {
                if (Environment.TickCount64 < askAgain) return;
                Entry first;
                lock (gate) first = entries.Peek();
                trial = Task.Run(() => SideFiles.Read(first.Path));
                return;
            }
            if (!trial.IsCompleted) return;
            readable = trial.Exception?.GetBaseException() is not { } failure || !Unreadable(failure);
            trial = null;
            askAgain = Environment.TickCount64 + 1000;
            // One that never can be read (a damaged file) must not keep the others waiting.
            if (!readable) lock (gate) entries.Enqueue(entries.Dequeue());
        }
        for (long start = Stopwatch.GetTimestamp(); readable && Stopwatch.GetElapsedTime(start).TotalMilliseconds < FrameMs;)
        {
            Entry next;
            lock (gate) if (!entries.TryDequeue(out next)) return;
            if (!next.Asset.TryGetTarget(out var asset) || !asset) continue;
            try { next.Fill(asset); }
            catch (Exception e) when (Unreadable(e))
            {
                lock (gate) entries.Enqueue(next);
                (readable, askAgain) = (false, Environment.TickCount64 + 1000);
            }
            catch (Exception e) { Godot.GD.PushWarning($"[assets] {asset.name}: {e.Message}"); }
        }
    }
}
