using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using Look = KatamariReroll.Host.TutorialDualSenseArt.Look;

namespace KatamariReroll.Host;

/// The pictures of TutorialDualSenseArt, read and sent to the graphics card on other threads as soon as
/// such a pad is connected: on the game's thread the first switch to one stopped it for 0.2 s.
/// TutorialUI holds this while it is open.
public sealed class TutorialPadPictures
{
    internal static readonly string[] Names = { "body", "left_stick", "right_stick", "l1_on", "l1", "r1_on", "r1", "l2_on", "l2", "r2_on", "r2" };
    const int Threads = 3;

    static readonly WeakReference<TutorialPadPictures> current = new(null);
    static readonly List<Task> reads = new();
    /// The open tutorial's.
    internal static TutorialPadPictures Current => current.TryGetTarget(out var open) ? open : new();

    readonly Dictionary<Look, Task<Godot.Texture2D[]>> made = new();
    readonly Dictionary<Look, Sprite[]> sprites = new();

    public TutorialPadPictures() => current.SetTarget(this);

    /// Every frame: a pad can be plugged in at any time.
    public void Update()
    {
        foreach (var pad in Rewired.ReInput.ConnectedJoysticks)
            if (pad.isConnected && TutorialDualSenseArt.Of(pad) is { } look) Start(look);
    }

    Task<Godot.Texture2D[]> Start(Look look)
    {
        if (made.TryGetValue(look, out var task)) return task;
        var folder = Environment.GetEnvironmentVariable("KATAMARI_TUTORIAL_ART");
        if (look != TutorialDualSenseArt.DualSense || string.IsNullOrEmpty(folder)) folder = null;
        // No data folder (a contract), or one with no checkout above it: only the project's own pictures.
        var checkout = string.IsNullOrEmpty(Application.DataRoot) ? null : new DirectoryInfo(Application.DataRoot).Parent?.Parent?.Parent?.FullName;
        var files = folder ?? (checkout == null ? null : Path.Combine(checkout, "csgame/Art", look.Folder));
        made[look] = task = Task.Run(() => Read(look, files, folder == null));
        lock (reads) { reads.RemoveAll(read => read.IsCompleted); reads.Add(task); }
        return task;
    }

    internal bool Ready(Look look) => Start(look).IsCompleted;

    /// The pictures in Names' order, waiting for them if need be; null when a file is missing.
    internal Sprite[] Get(Look look)
    {
        if (sprites.TryGetValue(look, out var done)) return done;
        var task = Start(look);
        long start = Stopwatch.GetTimestamp();
        Godot.Texture2D[] textures = null;
        try { textures = task.GetAwaiter().GetResult(); }
        catch (Exception e) { Godot.GD.PushWarning($"[pad-art] {look.Folder} not read: {e.Message}"); }
        double waited = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (waited > 1) Godot.GD.Print($"[pad-art] waited {waited:0} ms for {look.Folder}");
        return sprites[look] = textures == null ? null : Array.ConvertAll(textures, picture =>
        {
            var texture = Texture2D.FromGodot("", picture);
            return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f));
        });
    }

    /// The game is closing: textures must not be made after the engine is gone.
    public static void FinishReads()
    {
        lock (reads)
            foreach (var read in reads) ((IAsyncResult)read).AsyncWaitHandle.WaitOne();
    }

    static Godot.Texture2D[] Read(Look look, string files, bool project)
    {
        var textures = new Godot.Texture2D[Names.Length];
        Parallel.For(0, Names.Length, new ParallelOptions { MaxDegreeOfParallelism = Threads },
            i => textures[i] = ReadOne(look.Folder, Names[i], files, project));
        return Array.IndexOf(textures, null) < 0 ? textures : null;
    }

    /// The files are stored bottom row first, as textures are.
    internal static Godot.Texture2D ReadOne(string folder, string name, string files, bool project)
    {
        // Exported builds carry only the imported texture; harness projects have another res://.
        var resource = $"res://Art/{folder}/{name}.png";
        // A checkout that was never imported has only the .import file: Exists is true and Load gives null.
        if (project && Godot.ResourceLoader.Exists(resource) && Godot.ResourceLoader.Load<Godot.Texture2D>(resource) is { } imported)
            return imported;
        var path = files == null ? null : Path.Combine(files, name + ".png");
        if (!File.Exists(path)) return null;
        var image = new Godot.Image();
        try
        {
            if (image.LoadPngFromBuffer(File.ReadAllBytes(path)) != Godot.Error.Ok) return null;
            image.Convert(Godot.Image.Format.Rgba8);
            return Godot.ImageTexture.CreateFromImage(image);
        }
        finally { Render.EngineValues.DisposeOnMain(image); }
    }
}
