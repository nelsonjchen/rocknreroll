using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Godot;
using KatamariReroll.Data;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// A scene whose data can't be read or built still finishes loading, and a
/// later load reads the file again. Headless, authored fixture data in a
/// scratch folder:
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/scene_load_failure_contract.tscn
/// - SceneManager: a throwing build completes its operation, the rest of the
///   frame's batch still loads, and a throwing sceneLoaded subscriber doesn't
///   hide the load from the others. A bundle read that throws before its load
///   still loads the scene, and a throwing sceneUnloaded subscriber doesn't
///   stop a Single load half way.
///   A build that fails before anything wakes is tried once more from nothing.
/// - DumpStore: a parse that failed (on the caller or on a prefetch worker)
///   isn't cached; the next Load retries the file.
/// - Both together: a corrupt scene file loads as an empty scene, then a
///   reload after the file is fixed builds it.
public partial class SceneLoadFailureContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    sealed class ThrowingSource : ISceneSource
    {
        public bool Resolves(string name) => false;
        public bool Build(string path, int index, Scene target)
        {
            if (path.Contains("Broken")) throw new InvalidOperationException("fixture build failure");
            SceneManager.MoveGameObjectToScene(new U.GameObject(path), target);
            return true;
        }
    }

    /// Its first build attaches an object with an empty component slot, as one
    /// recorded Eternal mission load did (2026-12-21, cause unknown).
    sealed class BrokenOnceSource : ISceneSource
    {
        public int Builds, Breaks = 1;
        public bool Waking;
        public bool Resolves(string name) => false;
        public bool Build(string path, int index, Scene target)
        {
            SceneManager.AttachRoot(new U.GameObject("whole", false, false), target);
            if (Builds++ >= Breaks) return true;
            target.data.waking = Waking;
            var broken = new U.GameObject("broken", false, false);
            broken.components.Add(null);
            SceneManager.AttachRoot(broken, target);
            return true;
        }
    }

    const string ValidScene = """
{"name":"level0","externals":[],"objects":[
 {"id":"1","c":1,"t":"GameObject","d":{"m_Name":"fixed root","m_Layer":0,"m_IsActive":true,"m_Component":[{"component":{"m_FileID":0,"m_PathID":2}}]}},
 {"id":"2","c":4,"t":"Transform","d":{"m_GameObject":{"m_FileID":0,"m_PathID":1},"m_Father":{"m_FileID":0,"m_PathID":0},"m_Children":[],"m_LocalPosition":{"x":0,"y":0,"z":0},"m_LocalRotation":{"x":0,"y":0,"z":0,"w":1},"m_LocalScale":{"x":1,"y":1,"z":1}}}
]}
""";

    public override void _Ready()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-scene-failure-" + Guid.NewGuid().ToString("N"));
        try
        {
            SceneManagerBatch();
            BrokenHierarchy();
            DumpStoreRetry(Directory.CreateDirectory(Path.Combine(scratch, "store")).FullName);
            DumpSceneRetry(Directory.CreateDirectory(Path.Combine(scratch, "scene")).FullName);
            UnreadAssets(Directory.CreateDirectory(Path.Combine(scratch, "assets")).FullName);
            GD.Print($"SceneLoadFailureContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally { try { Directory.Delete(scratch, true); } catch { } }
    }

    void SceneManagerBatch()
    {
        SceneManager.source = new ThrowingSource();
        SceneManager.SetBuildScenes(new[] { "Assets/Broken.unity", "Assets/Next.unity" });
        var seen = new List<string>();
        Action<Scene, LoadSceneMode> throwing = (_, _) => throw new InvalidOperationException("fixture subscriber failure");
        Action<Scene, LoadSceneMode> recording = (scene, _) => seen.Add(scene.name);
        SceneManager.sceneLoaded += throwing;
        SceneManager.sceneLoaded += recording;
        try
        {
            var broken = SceneManager.LoadSceneAsync("Broken", LoadSceneMode.Additive);
            var next = SceneManager.LoadSceneAsync("Next", LoadSceneMode.Additive);
            bool brokenCompleted = false;
            broken.completed += _ => brokenCompleted = true;
            SceneManager.ProcessPending();
            Check(broken.isDone && brokenCompleted, "A throwing scene build still completes its operation");
            Check(next.isDone && SceneManager.GetSceneByName("Next").isLoaded && SceneManager.GetSceneByName("Next").rootCount == 1,
                "The rest of the frame's batch still loads after a throwing build");
            Check(seen.SequenceEqual(new[] { "Broken", "Next" }), "A throwing sceneLoaded subscriber doesn't hide either load from the next one");
        }
        finally
        {
            SceneManager.sceneLoaded -= throwing;
            SceneManager.sceneLoaded -= recording;
        }

        // An area's bundle read (GameManager's LoadNextArea) runs just before
        // its load. If it throws, the scene still loads and no reservation is
        // left behind for GetSceneByName to return first.
        var area = SceneManager.LoadSceneAsync("Next", LoadSceneMode.Additive, () => throw new InvalidOperationException("fixture bundle failure"));
        var reserved = SceneManager.sceneCount;
        SceneManager.ProcessPending();
        var areaScene = SceneManager.GetSceneAt(SceneManager.sceneCount - 1);
        Check(area.isDone && SceneManager.sceneCount == reserved && areaScene.isLoaded && areaScene.name == "Next" && areaScene.rootCount == 1,
            "A bundle read that throws before its scene loads still loads the scene");

        // A throwing sceneUnloaded subscriber doesn't stop a Single load half way.
        var unloaded = new List<string>();
        Action<Scene> throwingUnload = _ => throw new InvalidOperationException("fixture unload subscriber failure");
        Action<Scene> recordingUnload = scene => unloaded.Add(scene.name);
        SceneManager.sceneUnloaded += throwingUnload;
        SceneManager.sceneUnloaded += recordingUnload;
        try
        {
            var before = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(scene => scene.isLoaded).ToArray();
            var single = SceneManager.LoadSceneAsync("Next", LoadSceneMode.Single);
            SceneManager.ProcessPending();
            var now = SceneManager.GetActiveScene();
            Check(single.isDone && now.name == "Next" && now.isLoaded && now.rootCount == 1 && before.All(scene => !scene.IsValid()),
                "A throwing sceneUnloaded subscriber doesn't stop a Single load from unloading every scene and loading its own");
            Check(unloaded.Count == before.Length, "Every unload reaches the other sceneUnloaded subscribers");
        }
        finally
        {
            SceneManager.sceneUnloaded -= throwingUnload;
            SceneManager.sceneUnloaded -= recordingUnload;
        }
    }

    void BrokenHierarchy()
    {
        var source = new BrokenOnceSource();
        SceneManager.source = source;
        SceneManager.SetBuildScenes(new[] { "Assets/Stage.unity" });
        U.Object.FindObjectsOfType<U.Camera>(); // a cached query, which attaching a branch must walk it for
        var load = SceneManager.LoadSceneAsync("Stage", LoadSceneMode.Additive);
        SceneManager.ProcessPending();
        var stage = SceneManager.GetSceneByName("Stage");
        Check(load.isDone && stage.isLoaded && source.Builds == 2 && stage.GetRootGameObjects().Select(r => r.name).SequenceEqual(new[] { "whole" }),
            "A scene whose attachment fails before anything wakes is built again");
        Check(U.Object.FindObjectsOfType<U.Camera>().Length == 0 && U.Object.FindObjectsOfType<U.GameObject>().Length > 0, "Queries walk the rebuilt scene");

        source = new BrokenOnceSource { Waking = true };
        SceneManager.source = source;
        U.Object.FindObjectsOfType<U.Camera>();
        load = SceneManager.LoadSceneAsync("Stage", LoadSceneMode.Additive);
        SceneManager.ProcessPending();
        Check(load.isDone && source.Builds == 1, "A build that fails once scripts may have run isn't repeated");
        // Drop the unusable scene by hand: nothing can walk it.
        SceneManager.GetSceneAt(SceneManager.sceneCount - 1).data.roots.Clear();
        SceneManager.InvalidateObjectQueries();
        SceneManager.UnloadSceneAsync(SceneManager.GetSceneAt(SceneManager.sceneCount - 1));
        SceneManager.ProcessPending();
    }

    static void WriteIndex(string root)
    {
        File.WriteAllText(Path.Combine(root, "index.json"), """{"sources":{"fixture":{"group":"g","files":["level0","level1"]}}}""");
        Directory.CreateDirectory(Path.Combine(root, "g"));
    }

    static void WriteFile(string root, string name, string json)
    {
        using var compressor = new ZstdSharp.Compressor();
        File.WriteAllBytes(Path.Combine(root, "g", name + ".json.zst"),
            json == null ? Encoding.UTF8.GetBytes("not a zstd frame") : compressor.Wrap(Encoding.UTF8.GetBytes(json)).ToArray());
    }

    void DumpStoreRetry(string root)
    {
        WriteIndex(root);
        WriteFile(root, "level0", null);
        var store = new DumpStore(root);
        bool threw = false;
        try { store.Load("level0"); } catch { threw = true; }
        Check(threw && !store.IsLoadingOrLoaded("level0"), "A failed parse leaves no cached entry");
        WriteFile(root, "level0", ValidScene);
        Check(store.Load("level0")?.Objects.Count == 2, "The next Load reads the fixed file");

        WriteFile(root, "level1", null);
        store.Prefetch(new[] { "level1" });
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (store.IsLoadingOrLoaded("level1") && DateTime.UtcNow < deadline) Thread.Sleep(5);
        WriteFile(root, "level1", ValidScene.Replace("\"level0\"", "\"level1\""));
        SerializedFileData retried = null;
        try { retried = store.Load("level1"); } catch { }
        Check(retried?.Objects.Count == 2, "A prefetch worker's failed parse doesn't stick either");
    }

    void DumpSceneRetry(string root)
    {
        WriteIndex(root);
        WriteFile(root, "level0", null);
        WriteFile(root, "level1", ValidScene.Replace("\"level0\"", "\"level1\""));
        var store = new DumpStore(root);
        SceneManager.source = new DumpSceneSource(store, new UnityLoader(store));
        SceneManager.SetBuildScenes(new[] { "Assets/Stage.unity", "Assets/Other.unity" });
        var first = SceneManager.LoadSceneAsync("Stage");
        Pump(() => first.isDone);
        var stage = SceneManager.GetSceneByName("Stage");
        Check(first.isDone && stage.isLoaded && stage.rootCount == 0 && SceneManager.GetActiveScene() == stage,
            "A scene file that won't parse loads as an empty scene instead of stalling the load");
        WriteFile(root, "level0", ValidScene);
        // Let the read-ahead the failed load started finish before reloading.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (ScenePrefetch.IsRunning("level0") && DateTime.UtcNow < deadline) Thread.Sleep(5);
        var second = SceneManager.LoadSceneAsync("Stage");
        Pump(() => second.isDone);
        stage = SceneManager.GetSceneByName("Stage");
        Check(second.isDone && stage.isLoaded && stage.GetRootGameObjects().Select(r => r.name).SequenceEqual(new[] { "fixed root" }),
            "Reloading after the file is fixed builds the scene");
    }

    const string Assets = """
{"name":"level0","externals":[],"objects":[
 {"id":"1","c":28,"t":"Texture2D","d":{"m_Name":"picture","m_TextureSettings":{"m_FilterMode":1,"m_WrapU":1,"m_Aniso":1}},"side":{"data":"picture.tex","width":4,"height":4,"format":4,"mips":1}},
 {"id":"2","c":213,"t":"Sprite","d":{"m_Name":"sprite","m_Rect":{"x":0,"y":0,"width":4,"height":4},"m_Pivot":{"x":0.5,"y":0.5},"m_PixelsToUnits":100,"m_Border":{"x":0,"y":0,"z":0,"w":0},"m_RD":{"texture":{"m_FileID":0,"m_PathID":1}}}},
 {"id":"3","c":21,"t":"Material","d":{"m_Name":"material","m_SavedProperties":{"m_TexEnvs":[["_MainTex",{"m_Texture":{"m_FileID":0,"m_PathID":1},"m_Scale":{"x":1,"y":1},"m_Offset":{"x":0,"y":0}}]],"m_Floats":[],"m_Colors":[]}}},
 {"id":"4","c":128,"t":"Font","d":{"m_Name":"away","m_FontSize":24,"m_FallbackFonts":[{"m_FileID":0,"m_PathID":5}]},"side":{"data":"away.ttf"}},
 {"id":"5","c":128,"t":"Font","d":{"m_Name":"here","m_FontSize":24,"m_FallbackFonts":[{"m_FileID":0,"m_PathID":4}]},"side":{"data":"here.ttf"}},
 {"id":"6","c":28,"t":"Texture2D","d":{"m_Name":"Test SDF Atlas","m_TextureSettings":{"m_FilterMode":1,"m_WrapU":1,"m_Aniso":1}},"side":{"data":"atlas.tex","width":4,"height":4,"format":1,"mips":1}},
 {"id":"7","c":28,"t":"Texture2D","d":{"m_Name":"damaged"},"side":{"data":"damaged.tex","width":4,"height":4,"format":4,"mips":1}},
 {"id":"8","c":89,"t":"Cubemap","d":{"m_Name":"reflection","m_Width":1,"m_Height":1},"side":{"data":"sky.cube","format":4,"mips":1,"face_bytes":4}}
]}
""";

    /// REROLL's drive is away while a menu is built: its pictures and texts come when it is back.
    void UnreadAssets(string root)
    {
        if (OperatingSystem.IsWindows()) return; // takes a file's read permission away
        WriteIndex(root);
        WriteFile(root, "level0", Assets);
        string[] away = { "picture.tex", "away.ttf", "atlas.tex", "sky.cube" };
        string At(string name) => Path.Combine(root, "g", name);
        void Allow(UnixFileMode mode) { foreach (var name in away) File.SetUnixFileMode(At(name), mode); }
        File.WriteAllBytes(At("picture.tex"), Enumerable.Repeat((byte)200, 64).ToArray());
        File.WriteAllBytes(At("atlas.tex"), new byte[16]);
        File.WriteAllBytes(At("sky.cube"), Enumerable.Repeat((byte)200, 24).ToArray());
        File.WriteAllBytes(At("away.ttf"), new byte[] { 1 });
        File.WriteAllBytes(At("here.ttf"), new byte[] { 2 });
        Allow(UnixFileMode.None);
        File.WriteAllBytes(At("damaged.tex"), new byte[64]);
        File.SetUnixFileMode(At("damaged.tex"), UnixFileMode.None); // for good, and the first one asked for
        var loader = new UnityLoader(new DumpStore(root));
        var context = loader.AssetContext("level0");
        string threw = null;
        T Get<T>(long id) where T : U.Object { try { return (T)loader.Get(context, id); } catch (Exception e) { threw = e.GetType().Name; return null; } }
        var damaged = Get<U.Texture2D>(7);
        var sprite = Get<U.Sprite>(2);
        var material = Get<U.Material>(3);
        var atlas = Get<U.Texture2D>(6);
        var fonts = (Away: Get<U.Font>(4), Here: Get<U.Font>(5));
        var sky = Get<U.Cubemap>(8);
        Check(threw == null && sky && sky.godotCubemap == null, $"What shiny things reflect can't be read either: it is empty, not missing ({threw ?? "no exception"})");
        U.RenderSettings.reflectionCube = sky;
        void NewFrame() { Host.Render.MaterialBridge.BeginFrame(); Host.Render.MaterialBridge.EndFrame(); }
        NewFrame();
        int drawn = Host.Render.MaterialBridge.Epoch;
        Check(threw == null && sprite && material && fonts.Away && fonts.Here, $"A menu is built although its pictures and fonts can't be read ({threw ?? "no exception"})");
        Check(sprite.texture?.godotTexture == null && fonts.Away.godotFont == null && fonts.Here.godotFont != null, "without those");
        void Wait(double seconds, Func<bool> done)
        {
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds && !done(); Thread.Sleep(5)) UnreadFiles.Tick();
        }
        Wait(1.2, () => false);
        Allow(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        int epoch = U.Texture.GodotEpoch;
        Wait(5, () => sprite.texture?.godotTexture != null && fonts.Away.godotFont != null && atlas?.godotTexture != null && sky?.godotCubemap != null);
        Check(sprite.texture?.godotTexture != null && sprite.texture.width == 4, "Once they can be read the sprite has its picture, also behind one that never can");
        Check(damaged && damaged.godotTexture == null, "which stays empty");
        Check(ReferenceEquals(material.mainTexture, sprite.texture) && U.Texture.GodotEpoch != epoch, "so has the material, and what draws it is told");
        NewFrame();
        Check(sky?.godotCubemap != null && Host.Render.MaterialBridge.Epoch != drawn, "what shiny things reflect is there, and what is drawn already takes it");
        U.RenderSettings.reflectionCube = null;
        Check(atlas is { FieldInRed: true, godotTexture: ImageTexture } && ((ImageTexture)atlas.godotTexture).GetFormat() == Image.Format.R8, "a text atlas is one");
        Check(fonts.Away.godotFont is FontFile { Fallbacks.Count: 1 }, "the font is there, with its fallback");
        Check(fonts.Here.godotFont is FontFile { Fallbacks.Count: 1 }, "and is the other font's");
    }

    static void Pump(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            SceneManager.ProcessPending();
            Thread.Sleep(2);
        }
    }
}
