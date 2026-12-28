// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host.Render;

/// For test runs only: an isolated returning-player save, no input, viewport readback.
public sealed class CaptureProbe
{
    readonly UnityHost host;
    readonly string directory;
    readonly bool returning;
    int titleFrames, readyFrames, introFrames;
    Title2Selector readySelector;
    bool capturing;
    long lastFrameTick;
    readonly System.Collections.Generic.List<double> frameMs = new();
    readonly System.Collections.Generic.List<double> allTitleFrameMs = new();
    readonly System.Collections.Generic.List<object> interruptedReadySegments = new();
    public CaptureProbe(UnityHost host, string directory, bool returning)
    {
        this.host = host; this.directory = Path.GetFullPath(directory); this.returning = returning;
        Directory.CreateDirectory(this.directory);
        UnityEngine.Application.UserRoot = Path.Combine(this.directory, "user");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        host.GetWindow().Unfocusable = true;
        SceneManager.sceneLoaded += Loaded;
    }
    void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "Title2" || !returning) return;
        var data = new SaveManager2.SaveData(); data.Init();
        var global = UnityEngine.Object.FindObjectOfType<GlobalWork>();
        SaveManager2.SwitchInit(); SaveManager2.SetSaveData(ref data, global);
        SaveManager2.Save(global, SaveManager2.Slot.ONE, emptyMode: false);
        GD.Print("[capture] isolated original-format returning-title save created");
    }
    double Percentile(double p) { var values = frameMs.OrderBy(v => v).ToArray(); return values.Length == 0 ? 0 : values[(int)((values.Length - 1) * p)]; }

    public async void Frame()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double interval = lastFrameTick == 0 ? 0 : (now - lastFrameTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        lastFrameTick = now;
        // Fresh-save captures also record the intro film the title leads into.
        int intro = !returning && SceneManager.GetSceneByName("TutorialOpening").isLoaded ? ++introFrames : 0;
        if (intro > 0 && intro % 120 == 0 && intro <= 2400)
        {
            KatamariReroll.Host.Render.ViewportImage.Read(host.GetViewport()).SavePng(Path.Combine(directory, $"intro-{intro:0000}.png"));
            if (intro == 240) File.WriteAllText(Path.Combine(directory, "intro-scene.json"), JsonSerializer.Serialize(new {
                cameras = UnityEngine.Camera.allCameras.Select(c => new { c.name, scene = c.gameObject.scene.name, c.depth, c.cullingMask, clear = c.clearFlags.ToString(), rt = c.targetTexture?.name, c.enabled }).ToArray(),
                canvases = UnityEngine.Object.FindObjectsOfType<UnityEngine.Canvas>().Select(c => new { c.name, scene = c.gameObject.scene.name, mode = c.renderMode.ToString(), cam = c.worldCamera?.name, c.sortingOrder, c.isRootCanvas, active = c.isActiveAndEnabled, layer = c.gameObject.layer }).ToArray(),
                images = UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Graphic>().Where(g => g.isActiveAndEnabled).Select(g => new { g.name, type = g.GetType().Name, scene = g.gameObject.scene.name, color = g.color.ToString(), alpha = g.canvasRenderer.GetAlpha(), tex = g.mainTexture?.name, layer = g.gameObject.layer, rect = g.rectTransform.rect.ToString(), canvas = g.canvas?.name }).ToArray() }));
            return;
        }
        if (capturing || !SceneManager.GetSceneByName("Title2").isLoaded) return;
        allTitleFrameMs.Add(interval); titleFrames++;
        if (readySelector == null) readySelector = UnityEngine.Object.FindObjectOfType<Title2Selector>();
        bool menuReady = !returning || readySelector != null && readySelector.isActiveAndEnabled;
        if (!menuReady && frameMs.Count > 0)
        {
            interruptedReadySegments.Add(new { endTitleFrame = titleFrames - 1, rawIntervalsMs = frameMs.ToArray() });
            frameMs.Clear();
        }
        readyFrames = menuReady ? readyFrames + 1 : 0;
        if (readyFrames > 300) frameMs.Add(interval);
        if (returning ? frameMs.Count < 600 : titleFrames < 180) return;
        capturing = true;
        await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var path = Path.Combine(directory, "title.png");
        bool titleReady = !returning || UnityEngine.Object.FindObjectsOfType<Title2Selector>().Any(s => s.isActiveAndEnabled);
        var result = KatamariReroll.Host.Render.ViewportImage.Read(host.GetViewport()).SavePng(path);
        File.WriteAllText(Path.Combine(directory, "capture.json"), JsonSerializer.Serialize(new {
            scene = "Title2", titleFrames, readyFrames, titleReady, returningSaveFixture = returning, screenshot = path,
            saveResult = result.ToString(), audioMuted = AudioServer.IsBusMute(0),
            fullscreenAllowed = KatamariReroll.Platform.WindowService.AllowFullscreen,
            unfocusable = host.GetWindow().Unfocusable,
            cameras = UnityEngine.Camera.allCameras.Select(c => new { c.name, c.depth, c.cullingMask, c.orthographic, c.fieldOfView }).ToArray(),
            framePerformance = new { scope = "Title2 ready returning menu after 300 consecutive active-selector warmup frames; Stopwatch probe-to-probe wall intervals after render-host flush, includes vsync/scheduling, not gameplay", samples = frameMs.Count,
                medianMs = Percentile(0.5), p95Ms = Percentile(0.95), p99Ms = Percentile(0.99), meanFps = frameMs.Count > 0 ? frameMs.Count / (frameMs.Sum() / 1000) : 0,
                maxMs = frameMs.Count > 0 ? frameMs.Max() : 0, intervalsOver30FpsBudget = frameMs.Count(v => v > 1000.0 / 30), rawIntervalsMs = frameMs.ToArray() },
            titleIntroAndMenuPerformance = new { scope = "Every measured Title2 interval including original intro/menu activation; no startup stalls excluded", samples = allTitleFrameMs.Count,
                maxMs = allTitleFrameMs.Max(), intervalsOver30FpsBudget = allTitleFrameMs.Count(v => v > 1000.0 / 30), rawIntervalsMs = allTitleFrameMs.ToArray(), interruptedReadySegments },
            animators = UnityEngine.Object.FindObjectsOfType<UnityEngine.Animator>().Select(a => new { a.name, controller = a.runtimeAnimatorController?.name, behaviourCount = a.GetBehaviours<UnityEngine.StateMachineBehaviour>().Length, normalizedTime = a.GetCurrentAnimatorStateInfo(0).normalizedTime }).ToArray(),
            textLayouts = UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Text>().Select(t => new { t.name, t.text, t.fontSize, alignment = t.alignment.ToString(), t.lineSpacing, t.resizeTextForBestFit,
                rect = new[] { t.rectTransform.rect.width, t.rectTransform.rect.height }, fontHeight = t.font?.godotFont?.GetHeight(t.fontSize) }).ToArray(),
            renderers = UnityEngine.Object.FindObjectsOfType<UnityEngine.Renderer>().Length,
            shaders = UnityEngine.Object.FindObjectsOfType<UnityEngine.Renderer>().SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.shader?.name).Distinct().ToArray()
        }, new JsonSerializerOptions { WriteIndented = true }));
        GD.Print($"[capture] Title2 viewport {path}: {result}");
        host.GetTree().Quit(result == Error.Ok && titleReady ? 0 : 1);
    }
}
