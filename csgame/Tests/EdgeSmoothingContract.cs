using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: the edge smoothing of every stage in one session (Host/EdgeSmoothing). REROLL's own
/// SetupRenderTexture runs for each stage's cameras, which its scenes keep with smoothing off.
public partial class EdgeSmoothingContract : Node
{
    /// Only the texture's own bookkeeping: nothing is drawn.
    sealed class Device : U.IRenderHost
    {
        public int ScreenWidth => 1280;
        public int ScreenHeight => 720;
        public bool CreateRenderTexture(U.RenderTexture texture) => true;
        public void ReleaseRenderTexture(U.RenderTexture texture) { }
        public void Blit(U.Texture source, U.RenderTexture target, U.Material material, int pass) => throw new NotSupportedException();
        public Godot.Image CaptureScreen() => throw new NotSupportedException();
        public void ComponentEnabled(U.Component component) { }
        public void ComponentDisabled(U.Component component) { }
        public void ComponentDestroyed(U.Component component) { }
    }

    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly MethodInfo Samples = typeof(NativeRenderHost).GetMethod("CameraMsaa", Inside);
    static readonly MethodInfo Ahead = typeof(NativeRenderHost).GetMethod("Msaa", Inside, new[] { typeof(int) });
    int checks;

    void Check(bool passed, string what)
    {
        checks++;
        if (!passed) throw new InvalidOperationException(what);
    }

    // REROLL's scripts, run by hand as their scene would.
    static void Set(object target, string field, object value) => target.GetType().GetField(field, Inside).SetValue(target, value);
    static void Call(object target, string method) => target.GetType().GetMethod(method, Inside).Invoke(target, null);

    /// One stage opens, is drawn and closes: the samples of each of its game cameras.
    static List<Viewport.Msaa> Stage(int cameras, int width = 1280, int height = 720)
    {
        var drawn = new List<Viewport.Msaa>();
        var expected = (Viewport.Msaa)Ahead.Invoke(null, new object[] { KatamariReroll.Host.EdgeSmoothing.NextStage(SingletonMonoBehaviour<GlobalWork>.Instance.renderTexture?[0], QualitySetting.Instance.AntialiasingNo) });
        bool sized = SingletonMonoBehaviour<GlobalWork>.Instance.renderTexture is not { } made ? width * height <= 2560 * 1440 : made[0].width == width;
        var owner = new U.GameObject("GameMain"); owner.SetActive(false);
        var game = owner.AddComponent<GameManager>();
        var shown = new U.GameObject("GameImage", true);
        var output = shown.AddComponent<RawImage>();
        var opened = new List<SetupRenderTexture>();
        for (int i = 0; i < cameras; i++)
        {
            var holder = new U.GameObject(i == 0 ? "GameManager" : "Camera2P"); holder.SetActive(false);
            var camera = holder.AddComponent<U.Camera>(); camera.allowMSAA = false;
            var setup = holder.AddComponent<SetupRenderTexture>();
            Set(setup, "gameManager", game); Set(setup, "mainCamera", camera); Set(setup, "outputImage", output);
            Call(setup, "Awake");
            opened.Add(setup);
        }
        foreach (var setup in opened)
        {
            Call(setup, "Update");
            var camera = setup.GetComponent<U.Camera>();
            if (camera.targetTexture is not { } target || target.name != "GameMainTexture0") throw new InvalidOperationException("a game camera is not drawn into the game's texture");
            target.width = width; target.height = height; // as Platform/MobileRenderLayout follows the window
            drawn.Add((Viewport.Msaa)Samples.Invoke(null, new object[] { camera }));
        }
        // The King's talk prepares the stage's pipelines for the camera it will have. A first stage's size, or a new one, isn't known then.
        if (sized && expected != drawn[0]) throw new InvalidOperationException($"a stage was prepared for {expected} and is drawn with {drawn[0]}");
        foreach (var setup in opened) { Call(setup, "OnDestroy"); U.Object.DestroyImmediate(setup.gameObject); }
        U.Object.DestroyImmediate(shown); U.Object.DestroyImmediate(owner);
        return drawn;
    }

    /// `kept`: every stage is as smooth as the session's first.
    void Session(bool kept, string mode, Viewport.Msaa smooth = Viewport.Msaa.Msaa4X)
    {
        var work = (GlobalWork)RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
        // A new game: its tutorial makes the texture.
        Check(Stage(1)[0] == smooth, $"{mode}: the tutorial is not smoothed");
        var texture = work.renderTexture[0];
        foreach (string stage in new[] { "mission 1 after the tutorial", "mission 1 by Retry", "mission 10", "mission 10 by Retry" })
            Check(Stage(1)[0] == (kept ? smooth : Viewport.Msaa.Disabled), $"{mode}: {stage} has the wrong smoothing");
        foreach (string stage in new[] { "a 2-player game", "its rematch" })
            Check(Stage(2).TrueForAll(samples => samples == (kept ? smooth : Viewport.Msaa.Disabled)), $"{mode}: a half of {stage} has the wrong smoothing");
        Check(ReferenceEquals(work.renderTexture[0], texture), $"{mode}: the game's texture was made again");
        // A session that starts with a 2-player game: in REROLL its first half is smooth and its second is not.
        work.renderTexture = null;
        var halves = Stage(2);
        Check(halves[0] == smooth && halves[1] == (kept ? smooth : Viewport.Msaa.Disabled), $"{mode}: a first 2-player game is {halves[0]} and {halves[1]}");
    }

    /// The result's screen camera, off in REROLL's scene, and one that draws a small picture.
    sealed class ResultScene : ISceneSource
    {
        public U.Camera Screen, Picture;
        public bool Resolves(string name) => false;
        public bool Build(string path, int index, Scene scene)
        {
            Screen = Camera("End Screen Camera"); Picture = Camera("Camera3DModel");
            Picture.targetTexture = new U.RenderTexture(64, 64, 24);
            return true;
            U.Camera Camera(string name)
            {
                var holder = new U.GameObject(name); SceneManager.MoveGameObjectToScene(holder, scene);
                var camera = holder.AddComponent<U.Camera>(); camera.allowMSAA = false;
                return camera;
            }
        }
    }

    void Result(bool smoothed, string mode)
    {
        var result = new ResultScene();
        SceneManager.source = result; SceneManager.SetBuildScenes(new[] { "Assets/Result2.unity" });
        SceneManager.LoadScene("Result2", LoadSceneMode.Additive); SceneManager.ProcessPending();
        Check((Viewport.Msaa)Samples.Invoke(null, new object[] { result.Screen }) == (smoothed ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Disabled), $"{mode}: the star picture has the wrong smoothing");
        Check((Viewport.Msaa)Samples.Invoke(null, new object[] { result.Picture }) == Viewport.Msaa.Disabled, $"{mode}: a caught thing's picture is smoothed");
        SceneManager.UnloadScene("Result2");
    }

    /// The Antialiasing row, changed between two stages, is for the next one. The texture is kept from the first.
    void ChangedRow(Action<int> choose, bool smoothed, string mode)
    {
        var work = (GlobalWork)RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
        choose(1); Stage(1);
        foreach (var (row, wanted) in new[] { (0, Viewport.Msaa.Msaa8X), (2, Viewport.Msaa.Msaa2X), (1, Viewport.Msaa.Msaa4X) })
        {
            choose(row);
            foreach (var samples in Stage(2))
                Check(samples == (smoothed ? wanted : Viewport.Msaa.Disabled), $"{mode}: a stage after the row changed has {samples}, not {(smoothed ? wanted : Viewport.Msaa.Disabled)}");
        }
    }

    /// A Mac draws the largest images one step below the player's choice, from the first stage on.
    void Large(string mode, Viewport.Msaa whole, Viewport.Msaa first, Viewport.Msaa later)
    {
        var work = (GlobalWork)RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
        Check(Stage(1, 3024, 1701)[0] == first, $"{mode}: a MacBook's full screen has the wrong smoothing in the first stage");
        Check(Stage(1, 3024, 1701)[0] == later, $"{mode}: a MacBook's full screen has the wrong smoothing in a later stage");
        var fiveK = Stage(1, 2560, 1440)[0];
        Check(fiveK == (later == Viewport.Msaa.Disabled ? later : whole), $"{mode}: a 5K screen's image has the wrong smoothing");
    }

    public override void _Ready()
    {
        bool mac = KatamariReroll.Host.EdgeSmoothing.Mac;
        var folder = Path.Combine(Path.GetTempPath(), "katamari-edge-smoothing-" + Guid.NewGuid().ToString("N"));
        string us = System.Environment.GetEnvironmentVariable("KATAMARI_US_MODE"), faithful = System.Environment.GetEnvironmentVariable("KATAMARI_FAITHFUL_MODE");
        try
        {
            Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", null);
            U.RenderHost.Current = new Device();
            // x4 is REROLL's default; x8, x4 and x2 are its choices.
            var quality = (QualitySetting)RuntimeHelpers.GetUninitializedObject(typeof(QualitySetting));
            Set(quality, "instance", quality);
            Set(quality, "_screenWidthValue", new List<int> { 1280 }); Set(quality, "_screenHeightValue", new List<int> { 720 });
            void Choose(int smoothing) => Set(quality, "statusNo", new[] { 0, 1, 1, 0, smoothing, 1, 1, 1 });
            Choose(1);

            Session(true, "Chef's choice");
            U.QualitySettings.antiAliasing = 4; KatamariReroll.Host.EdgeSmoothing.Install(); Result(true, "Chef's choice");
            Choose(0); Session(true, "Chef's choice at x8", Viewport.Msaa.Msaa8X);
            Choose(2); Session(true, "Chef's choice at x2", Viewport.Msaa.Msaa2X);
            KatamariReroll.Host.EdgeSmoothing.Mac = true;
            Choose(0); Large("x8 on a Mac", Viewport.Msaa.Msaa8X, Viewport.Msaa.Msaa4X, Viewport.Msaa.Msaa4X);
            Choose(1); Large("x4 on a Mac", Viewport.Msaa.Msaa4X, Viewport.Msaa.Msaa2X, Viewport.Msaa.Msaa2X);
            Choose(2); Large("x2 on a Mac", Viewport.Msaa.Msaa2X, Viewport.Msaa.Msaa2X, Viewport.Msaa.Msaa2X);
            Choose(1);
            KatamariReroll.Host.EdgeSmoothing.Mac = false; Large("x4 elsewhere", Viewport.Msaa.Msaa4X, Viewport.Msaa.Msaa4X, Viewport.Msaa.Msaa4X);
            KatamariReroll.Host.EdgeSmoothing.Mac = true;
            ChangedRow(Choose, true, "Chef's choice");
            GameSettings.TrySet("preset", "original"); Session(false, "Original REROLL"); Result(false, "Original REROLL");
            ChangedRow(Choose, false, "Original REROLL");
            Large("Original REROLL on a Mac", Viewport.Msaa.Msaa4X, Viewport.Msaa.Msaa4X, Viewport.Msaa.Disabled);
            GameSettings.TrySet("preset", "chef"); Session(true, "back in Chef's choice");
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", "1"); Session(false, "US mode"); Result(false, "US mode");
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null);
            System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", "1"); Session(false, "PS2-faithful mode");
            GD.Print($"EdgeSmoothingContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally
        {
            KatamariReroll.Host.EdgeSmoothing.Mac = mac;
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", us); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", faithful);
            Directory.Delete(folder, true);
        }
    }
}
