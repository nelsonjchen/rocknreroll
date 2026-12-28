using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Tests;

/// What the engine shares with a worker's code is disposed on the main thread (EngineValues.DisposeOnMain says why).
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/dispose_race_contract.tscn
/// The race itself needs two threads within a few instructions; its cause does not. FedSongContract checks the songs' feeds.
public partial class DisposeRaceContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override async void _Ready()
    {
        try
        {
            using var watch = new DisposeWatch();
            var seen = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            var plain = new Thread(seen.Dispose); plain.Start(); plain.Join();
            Check(DisposeWatch.Elsewhere.SequenceEqual(new[] { "Image" }), "A picture disposed on another thread is seen");
            DisposeWatch.Elsewhere.Clear();

            const int Pictures = 200;
            var pictures = Enumerable.Range(0, Pictures).Select(_ => Image.CreateEmpty(64, 64, false, Image.Format.Rgba8)).ToArray();
            var textures = new ImageTexture[Pictures];
            var reader = new Thread(() => { for (int i = 0; i < Pictures; i++) textures[i] = TextureLoader.Upload(pictures[i]); });
            reader.Start();
            while (reader.IsAlive) RenderingServer.ForceSync(); // drops the engine's references meanwhile
            Check(DisposeWatch.Elsewhere.IsEmpty, $"A picture uploaded by the read-ahead is not disposed there ({DisposeWatch.Elsewhere.Count} were)");
            string art = ProjectSettings.GlobalizePath("res://Art/TutorialDualSense"), name = System.IO.Path.GetFileNameWithoutExtension(System.IO.Directory.GetFiles(art, "*.png")[0]);
            Texture2D pad = null;
            var worker = new Thread(() => pad = KatamariReroll.Host.TutorialPadPictures.ReadOne("TutorialDualSense", name, art, false));
            worker.Start(); worker.Join();
            Check(pad != null && DisposeWatch.Elsewhere.IsEmpty, "Nor is a controller picture read from its file");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(!pictures.Any(IsInstanceValid), "But on the main thread, by the next frame");
            Check(textures.All(texture => texture.GetWidth() == 64), "And its texture stays");
            var own = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            EngineValues.DisposeOnMain(own); EngineValues.DisposeOnMain(null);
            Check(!IsInstanceValid(own), "On the main thread it is disposed at once");
            GD.Print($"DisposeRaceContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr(error); GetTree().Quit(1); }
    }
}

/// Notes each counted object that our code, not the finalizer, disposes away from the thread that made this.
sealed unsafe class DisposeWatch : IDisposable
{
    internal static readonly ConcurrentQueue<string> Elsewhere = new();
    static nint* slot;
    static nint original;
    static int main;

    internal DisposeWatch()
    {
        main = System.Environment.CurrentManagedThreadId; Elsewhere.Clear();
        slot = CollectInside.Slot("godotsharp_internal_refcounted_disposed"); original = *slot;
        *slot = (nint)(delegate* unmanaged<nint, nint, byte, void>)&Disposed;
    }
    public void Dispose() => *slot = original;

    [UnmanagedCallersOnly]
    static void Disposed(nint engineObject, nint handle, byte finalizer)
    {
        if (finalizer == 0 && System.Environment.CurrentManagedThreadId != main)
            Elsewhere.Enqueue(handle == 0 ? "unknown" : GCHandle.FromIntPtr(handle).Target?.GetType().Name ?? "unknown");
        ((delegate* unmanaged<nint, nint, byte, void>)original)(engineObject, handle, finalizer);
    }
}
