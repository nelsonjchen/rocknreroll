using System;
using System.Linq;
using Godot;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Tests;

/// A PC's Full Screen at 1280x720 shows a canvas of the same size in the same window as its Full-Screen Window, drawn
/// with fewer pixels: the kept texts and the pictures drawn small follow the change, both ways. Headless.
public partial class StretchedWindowContract : Node
{
    static readonly Vector2I Layout = new(1280, 720);
    readonly FontFile data = new() { Data = ((FontFile)ThemeDB.FallbackFont).Data };
    NativeCanvas canvas;
    int frame, failures, made;

    void Check(bool ok, string what) { if (!ok) failures++; GD.Print((ok ? "  ok " : "  NOT ") + what); }

    /// Whether the font has glyphs drawn at this size. Asking for the size's own page would keep it: the list only looks.
    bool HasPages(int size) => TextServerManager.GetPrimaryInterface().FontGetSizeCacheInfo(data.GetRids()[0])
        .Any(entry => (Vector2I)entry["size_px"] == new Vector2I(size, 0) && (int)entry["textures"] > 0);
    float Stretch => GetTree().Root.GetStretchTransform().X.Length();

    public override void _Ready()
    {
        var root = GetTree().Root;
        root.Size = Layout * 2;
        root.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        root.ContentScaleSize = Layout;
        var overlay = new U.GameObject("overlay", true);
        overlay.AddComponent<U.Canvas>();
        T Add<T>(string name, float width, float height) where T : U.Component
        {
            var go = new U.GameObject(name, true);
            go.transform.SetParent(overlay.transform, false);
            ((U.RectTransform)go.transform).sizeDelta = new U.Vector2(width, height);
            return go.AddComponent<T>();
        }
        var text = Add<UI.Text>("text", 600, 300);
        text.font = new U.Font { godotFont = data }; text.fontSize = 45; text.text = "5";
        Image Picture() { var image = Image.CreateEmpty(320, 160, false, Image.Format.Rgba8); image.Fill(Colors.White); return image; }
        using var full = Picture();
        var shown = Add<UI.Image>("picture", 80, 40);
        shown.sprite = U.Sprite.Create(new U.Texture2D(320, 160) { godotTexture = ImageTexture.CreateFromImage(full), Reduced = new(Picture) }, new U.Rect(0, 0, 320, 160), new U.Vector2(.5f, .5f));
        made = ReducedArt.Made;
        canvas = new NativeCanvas();
        AddChild(canvas);
    }

    public override void _Process(double delta)
    {
        try
        {
            switch (++frame)
            {
                case 8:
                    Check(Stretch == 2 && HasPages(90) && ReducedArt.Made == made + 1, $"Full-Screen Window: the text and the picture are drawn for twice the canvas (stretch {Stretch}, {ReducedArt.Made - made} copies)");
                    // The layout measured it at 45, which made glyphs too: without them only drawing anew makes some.
                    TextServerManager.GetPrimaryInterface().FontRemoveSizeCache(data.GetRids()[0], new Vector2I(45, 0));
                    WindowService.SetExclusiveResolution(Layout);
                    break;
                case 16:
                    Check(Stretch == 1 && GetTree().Root.Size == Layout * 2, $"Full Screen at 1280x720: the same window, stretch {Stretch}");
                    Check(HasPages(45), $"the text is drawn anew at that size (glyphs at 45: {HasPages(45)}, at the old 90: {HasPages(90)})");
                    Check(ReducedArt.Made == made + 2, $"and the picture takes its smaller copy ({ReducedArt.Made - made} copies)");
                    WindowService.SetExclusiveResolution(null);
                    break;
                case 24:
                    Check(Stretch == 2 && HasPages(90), $"back in Full-Screen Window the text is drawn sharp again (stretch {Stretch}, glyphs at 90: {HasPages(90)})");
                    GD.Print($"{(failures == 0 ? "PASS" : "FAIL")} stretched_window");
                    GetTree().Quit(failures == 0 ? 0 : 1);
                    return;
            }
            canvas.Refresh(Layout.X, Layout.Y);
        }
        catch (Exception error) { GD.PrintErr($"FAIL {error}"); GetTree().Quit(1); }
    }
}
