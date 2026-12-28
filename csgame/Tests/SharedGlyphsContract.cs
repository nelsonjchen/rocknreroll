using System;
using System.Linq;
using Godot;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Tests;

/// A kept text has its glyphs after another canvas gave up the size they share (NativeCanvas.RedrawTexts). When a
/// mission's time ran out, the first number of the size turned into a white box. The same when Window Type goes from
/// Full-Screen Window to Full Screen: the window and the game's screen keep their sizes, but not the letters. Headless.
public partial class SharedGlyphsContract : Node
{
    int drawn = 90; // 45 drawn at 2 and 60 at 1.5
    static readonly Vector2I Layout = new(640, 360);
    readonly FontFile data = new() { Data = ((FontFile)ThemeDB.FallbackFont).Data };
    CameraCanvasPlane first, kept;
    U.Camera firstCamera, keptCamera;
    Vector2I firstPixels = Layout * 2;
    int frame, failures;

    void Check(bool ok, string what) { if (!ok) { failures++; GD.PrintErr($"FAIL {what}"); } }

    NativeCanvas overlay;
    int redrawn;

    void Overlay()
    {
        var root = GetTree().Root;
        root.Size = new(1920, 1080); root.ContentScaleSize = new(1280, 720); root.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        var canvas = new U.GameObject("overlay", true).AddComponent<U.Canvas>(); canvas.renderMode = U.RenderMode.ScreenSpaceOverlay;
        NativeCanvas.PrepareRoot(canvas, 1280, 720);
        var label = new U.GameObject("overlay text", true); label.transform.SetParent(canvas.transform, false);
        ((U.RectTransform)label.transform).sizeDelta = new U.Vector2(600, 300);
        var text = label.AddComponent<UI.Text>(); text.font = new U.Font { godotFont = data }; text.fontSize = 50; text.text = "5";
        AddChild(overlay = new NativeCanvas());
    }

    /// Asking for the size's own page would keep it: the list only looks.
    bool HasPages() => TextServerManager.GetPrimaryInterface().FontGetSizeCacheInfo(data.GetRids()[0])
        .Any(size => (Vector2I)size["size_px"] == new Vector2I(drawn, 0) && (int)size["textures"] > 0);

    (CameraCanvasPlane, U.Camera) Text(string name, int size)
    {
        var camera = new U.GameObject(name + " camera").AddComponent<U.Camera>(); camera.orthographic = true;
        var canvas = new U.GameObject(name, true).AddComponent<U.Canvas>();
        canvas.renderMode = U.RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 5;
        NativeCanvas.PrepareRoot(canvas, Layout.X, Layout.Y);
        var label = new U.GameObject(name + " text", true); label.transform.SetParent(canvas.transform, false);
        ((U.RectTransform)label.transform).sizeDelta = new U.Vector2(600, 300);
        var text = label.AddComponent<UI.Text>(); text.font = new U.Font { godotFont = data }; text.fontSize = size; text.text = "5";
        return (new CameraCanvasPlane(this, canvas, camera, GetViewport().FindWorld3D().Scenario), camera);
    }

    public override void _Process(double delta)
    {
        try
        {
            switch (++frame)
            {
                case 1 or 21: (first, firstCamera) = Text("first", drawn / 2); break;
                case 5 or 25: Check(HasPages(), "the first canvas draws its text"); (kept, keptCamera) = Text("kept", drawn * 2 / 3); break;
                case 10: firstPixels = Layout * 3; break;
                // In the very next picture, and later.
                case 11 or 15: Check(HasPages(), "the text keeps its glyphs when the other canvas changes its pixels"); break;
                case 20: first.Dispose(); kept.Dispose(); first = kept = null; firstPixels = Layout * 2; drawn = 120; break;
                case 30: first.Dispose(); first = null; break;
                // Godot 4.8 keeps them by itself then.
                case 31 or 35: Check(HasPages(), "the text keeps its glyphs when the other canvas goes"); break;
                case 36: kept.Dispose(); kept = null; Overlay(); break;
                case 40: drawn = 75; Check(HasPages(), "an overlay draws its text at the window's pixels"); break;
                case 41: redrawn = CanvasTextCommands.Redrawn; WindowService.SetExclusiveResolution(new(1280, 720)); break;
                case 43: Check(CanvasTextCommands.Redrawn > redrawn, "Full Screen: the text is drawn again, without the letters that Godot threw away"); break;
                case 45: Check(CanvasTextCommands.Redrawn == redrawn + 1, "and only once"); break;
                case 46: redrawn = CanvasTextCommands.Redrawn; WindowService.SetExclusiveResolution(null); break;
                case 48: Check(CanvasTextCommands.Redrawn > redrawn && HasPages(), "Full-Screen Window again: the same"); break;
                case 49:
                    GD.Print($"{(failures == 0 ? "PASS" : "FAIL")} shared_glyphs");
                    GetTree().Quit(failures == 0 ? 0 : 1);
                    return;
            }
            first?.Refresh(firstCamera, Layout, firstPixels, 1);
            overlay?.Refresh(1280, 720, rootsPrepared: true);
            kept?.Refresh(keptCamera, Layout, Layout * 3 / 2, 1);
        }
        catch (Exception error) { GD.PrintErr($"FAIL {error}"); GetTree().Quit(1); }
    }
}
