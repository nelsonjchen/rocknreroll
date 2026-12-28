// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

// Reduced copies of UI pictures: a picture shown well below its size is drawn from a copy made once
// from its own pixels, with no dark fringe; one shown near its size, or part of an atlas, never is.
public partial class ReducedArtContract : Node
{
    bool passed = true;
    int checks, frame, reads;
    NativeCanvas canvas;
    UI.Image small, trimmed, near, atlas;
    int before;
    long bytes;
    TextureRect control;
    int controlWidth;

    void Check(bool ok, string what) { checks++; passed &= ok; if (!ok) GD.PrintErr("REDUCED_ART_FAIL " + what); }

    // White on the left half, and black wherever it is transparent, as REROLL stores its prompts.
    Image Picture()
    {
        reads++;
        var image = Image.CreateEmpty(320, 160, false, Image.Format.Rgba8);
        image.FillRect(new Rect2I(0, 0, 163, 160), Colors.White);
        return image;
    }

    /// REROLL's drive is away when a picture is first drawn small.
    void Away()
    {
        int asked = 0;
        bool away = true;
        using var picture = ImageTexture.CreateFromImage(Picture());
        ReducedArt Art() => new(() => { asked++; return away ? throw new System.IO.IOException("away") : Picture(); });
        ReducedArt first = Art(), second = Art();
        string threw = null;
        bool Whole(ReducedArt art) { try { return ReferenceEquals(art.For(picture, 4, later: true), picture); } catch (Exception e) { threw = e.GetType().Name; return false; } }
        Check(Whole(first), $"a picture that can't be read again is drawn as it is ({threw ?? "no exception"})");
        for (int i = 0; i < 20; i++) { Whole(first); Whole(second); }
        Check(asked == 1, $"and its file isn't asked for in every frame, nor another one ({asked} reads)");
        System.Threading.Thread.Sleep(1100);
        away = false;
        threw = null;
        Check(!Whole(first) && threw == null && asked == 2, $"later it gets its smaller copy ({threw ?? "no exception"}, {asked} reads)");
    }

    public override void _Ready()
    {
        Platform.WindowService.AllowFullscreen = false;
        GetTree().Root.Size = new(1280, 720);
        Check(ReducedArt.Step(.5f) == 0 && ReducedArt.Step(1.5f) == 0, "pictures near their own size keep the original");
        Check(ReducedArt.Fits(320, 160) && !ReducedArt.Fits(512, 512), "prompts are reduced, the zooming 512x512 pictures are not");
        foreach (float shrink in new[] { 1.8f, 2.5f, 3f, 3.75f, 4f, 5f, 6f, 7.5f, 12f })
        {
            float left = shrink / MathF.Pow(2, ReducedArt.Step(shrink) / 2f);
            Check(left is > 1.19f and < 1.71f, $"shrink {shrink} leaves {left} to the sampler");
        }

        using (var image = Picture())
        {
            ReducedArt.Reduce(image, 113, 57);
            bool white = true, edge = false;
            for (int x = 0; x < 113; x++)
            {
                var pixel = image.GetPixel(x, 28);
                edge |= pixel.A is > .1f and < .9f;
                if (pixel.A > .05f) white &= pixel.R > .97f;
            }
            Check(edge, "the edge is smoothed");
            Check(white, "transparent black does not darken the edge");
        }

        Away();
        using var full = Picture();
        U.Texture2D Texture() => new(320, 160) { godotTexture = ImageTexture.CreateFromImage(full), Reduced = new(Picture) };
        var texture = Texture();
        reads = 0;
        var root = new U.GameObject("reduced art", true);
        root.AddComponent<U.Canvas>();
        UI.Image Show(float width, U.Rect part)
        {
            var go = new U.GameObject("picture", true);
            go.transform.SetParent(root.transform, false);
            ((U.RectTransform)go.transform).sizeDelta = new U.Vector2(width, width / 2);
            var shown = go.AddComponent<UI.Image>();
            shown.sprite = U.Sprite.Create(texture, part, new U.Vector2(.5f, .5f));
            return shown;
        }
        near = Show(300, new U.Rect(0, 0, 320, 160));
        atlas = Show(40, new U.Rect(0, 0, 160, 80));
        small = Show(80, new U.Rect(0, 0, 320, 160));
        // REROLL's own prompt sprites are the whole picture less its clear border (key_str7's rect here).
        trimmed = Show(80, new U.Rect(0, 0, 320, 160));
        trimmed.sprite = U.Sprite.Create(Texture(), new U.Rect(0, 0, 320, 160), new U.Vector2(.5f, .5f));
        trimmed.sprite.textureRect = new U.Rect(92, 0, 148, 160);
        trimmed.sprite.textureRectOffset = new U.Vector2(92, 0);
        small.gameObject.SetActive(false);
        trimmed.gameObject.SetActive(false);
        before = ReducedArt.Made;
        // One canvas unit to a pixel, whatever window the test has.
        canvas = new NativeCanvas { RasterPixels = new(1280, 720) };
        AddChild(canvas);

        var original = ImageTexture.CreateFromImage(full);
        control = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, CustomMinimumSize = new(48, 24) };
        var pixels = (Image)full.Duplicate();
        new ReducedArt(() => (Image)pixels.Duplicate()).Follow(control, original);
        AddChild(control);
        controlWidth = control.Texture.GetWidth();
        Check(controlWidth < 320, "a control starts with a reduced copy");
        before = ReducedArt.Made;
        bytes = ReducedArt.MadeBytes;

        // The worst single copy, for the log: the frame budget cannot split one.
        foreach (var (w, h) in new[] { (320, 160), (448, 448) })
        {
            double worst = 0;
            for (int i = 0; i < 6; i++)
            {
                using var packed = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
                packed.FillRect(new Rect2I(0, 0, w / 2, h), Colors.White);
                packed.Compress(Image.CompressMode.S3Tc);
                bool compressed = packed.IsCompressed();
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                ReducedArt.Reduce(packed, w / 2, h / 2);
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                worst = Math.Max(worst, ms);
                if (i == 5) GD.Print($"reduce {w}x{h} compressed={compressed} last {ms:0.00} ms, worst {worst:0.00} ms");
            }
        }
    }

    public override void _Process(double delta)
    {
        if (frame == 3)
        {
            Check(reads == 0 && ReducedArt.Made == before, "nothing is reduced for near-size or atlas pictures");
            small.gameObject.SetActive(true);
            trimmed.gameObject.SetActive(true);
            GetTree().Root.Size = new(2560, 1440);
        }
        canvas.Refresh(1280, 720);
        if (frame++ < 8) return;
        Check(reads == 2 && ReducedArt.Made == before + 3, $"one copy for each picture (and the control's larger one), however many frames (read {reads}, made {ReducedArt.Made - before})");
        long made = ReducedArt.MadeBytes - bytes - 4L * control.Texture.GetWidth() * control.Texture.GetHeight();
        Check(made == 2 * 4 * 113 * 57, $"a trimmed sprite takes the same size of copy as a whole one ({made} bytes)");
        Check(control.Texture.GetWidth() > controlWidth, "a control takes a larger copy when the window grows");
        GD.Print($"REDUCED_ART_CONTRACT_{(passed ? "PASS" : "FAIL")} {checks}");
        GetTree().Quit(passed ? 0 : 1);
    }
}
