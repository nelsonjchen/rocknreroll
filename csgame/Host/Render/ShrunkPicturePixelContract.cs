// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// Needs a window (tools/run_contracts.py --authorized-muted-no-focus), no game data. Pictures drawn much smaller than
/// they are, or seen at a flat angle, are averaged as REROLL's mipmaps do:
/// - a photo of the album (a JPEG read by a script into a texture with mipmaps);
/// - the picture a camera draws into a texture with mipmaps (a cousin, the Prince of the menus);
/// - a floor whose texture asks for anisotropic filtering (the tutorial's room).
public partial class ShrunkPicturePixelContract : Node
{
    int checks, failures;
    string output;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    public override async void _Ready()
    {
        try
        {
            AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true; Platform.WindowService.AllowFullscreen = false;
            var args = OS.GetCmdlineUserArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--capture-title") output = args[i + 1];
            if (output == null || DisplayServer.GetName() == "headless") throw new Exception("this one needs a window");
            Directory.CreateDirectory(output);
            GetTree().Root.ContentScaleMode = Window.ContentScaleModeEnum.Disabled;
            await Floor();
            await Pictures();
        }
        catch (Exception e) { failures++; GD.PrintErr(e.ToString()); }
        if (failures == 0) GD.Print($"shrunk-picture-contract: PASS {checks}");
        else GD.PrintErr($"shrunk-picture-contract: FAIL {failures} of {checks}");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    /// What the window shows; macOS stops drawing a covered one, so this draws, after the canvases (a deferred call).
    async Task<Image> Shown(string name, Action frame = null)
    {
        for (int i = 0; i < 6; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            frame?.Invoke();
            var drawn = new TaskCompletionSource();
            Callable.From(() => Callable.From(() => { RenderingServer.ForceDraw(); drawn.SetResult(); }).CallDeferred()).CallDeferred();
            await drawn.Task;
        }
        var image = ViewportImage.Read(GetViewport());
        image.SavePng(Path.Combine(output, name + ".png"));
        image.Convert(Image.Format.Rgba8);
        return image;
    }

    static float Contrast(Image image, int left, int top, int right, int bottom)
    {
        float low = 1, high = 0;
        for (int y = top; y < bottom; y++) for (int x = left; x < right; x++) { float r = image.GetPixel(x, y).R; low = Math.Min(low, r); high = Math.Max(high, r); }
        return high - low;
    }

    // ---- A floor

    async Task Floor()
    {
        using var stripes = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
        for (int y = 0; y < 256; y++) for (int x = 0; x < 256; x++) stripes.SetPixel(x, y, (x & 4) == 0 ? Colors.White : Colors.Black);
        stripes.GenerateMipmaps();
        using var pixels = ImageTexture.CreateFromImage(stripes);
        var camera = new Camera3D { Position = new Vector3(0, 1, 0), Fov = 75 }; AddChild(camera);
        camera.Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Gray, TonemapMode = Godot.Environment.ToneMapper.Linear };
        var floor = new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(8, 40) }, Position = new Vector3(0, 0, -20) }; AddChild(floor);
        // The stripes run away from the camera. Four units off, a pixel covers 2 texels across them and 9 along them.
        async Task<float> Far(int level, U.FilterMode mode)
        {
            var texture = U.Texture2D.FromGodot("stripes", pixels); texture.anisoLevel = level; texture.filterMode = mode;
            var source = new U.Material(U.Shader.Find("CustomTutorial")) { mainTexture = texture, mainTextureScale = new U.Vector2(8, 40) };
            floor.MaterialOverride = MaterialBridge.Material(source);
            using var image = await Shown($"floor-{level}-{mode}");
            int height = image.GetHeight(), middle = image.GetWidth() / 2;
            float focal = height / 2f / MathF.Tan(Mathf.DegToRad(75) / 2);
            int row = height / 2 + (int)(focal / 4);
            return Contrast(image, middle - 60, row, middle + 60, row + 1);
        }
        float plain = await Far(1, U.FilterMode.Bilinear), wanted = await Far(3, U.FilterMode.Bilinear), more = await Far(6, U.FilterMode.Trilinear);
        Check(plain < .1f, $"a floor's stripes four units off, in a texture that asks for nothing: contrast {plain:0.00}, as before");
        Check(wanted > .25f && more > .25f, $"    in one that asks for anisotropic filtering: {wanted:0.00} (level 3), {more:0.00} (level 6, trilinear)");
        floor.QueueFree(); camera.QueueFree();
    }

    // ---- The interface

    static readonly Color Flat = Color.Color8(200, 100, 50);

    /// Stripes one pixel wide on the left, one colour on the right, and nothing at all around the right half's lower part.
    static Image Art(int width, int height, bool hole)
    {
        var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        image.Fill(Flat);
        for (int y = 0; y < height; y++) for (int x = 0; x < width / 2; x++) image.SetPixel(x, y, (x & 1) == 0 ? Colors.White : Colors.Black);
        if (hole) image.FillRect(new Rect2I(width / 2, height / 2 + 5, width / 2, height / 2 - 5), new Color(0, 0, 0, 0));
        return image;
    }

    async Task Pictures()
    {
        var host = new RenderTextureContractHost(); AddChild(host);
        var renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        var size = GetViewport().GetVisibleRect().Size;
        var root = new U.GameObject("interface", true);
        root.AddComponent<U.Canvas>().renderMode = U.RenderMode.ScreenSpaceOverlay;
        T Place<T>(string name, float x, float y, float width, float height) where T : UI.Graphic
        {
            var go = new U.GameObject(name, true);
            go.transform.SetParent(root.transform, false);
            var shown = go.AddComponent<T>();
            var rect = (U.RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new U.Vector2(0, 0);
            rect.anchoredPosition = new U.Vector2(x, size.Y - y - height); rect.sizeDelta = new U.Vector2(width, height);
            return shown;
        }
        Place<UI.Image>("paper", 0, 0, size.X, size.Y).color = U.Color.white;

        // MemoryScene's way, at about the sizes of a 1280x720 and a 2560x1440 window (not 8 and 4 to 1 exactly, where a sample
        // falls between two stripes and hides the fault), and near its own.
        using var art = Art(1024, 576, false);
        var photo = new U.Texture2D(1024, 576);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        photo.LoadImage(art.SaveJpgToBuffer(1));
        GD.Print($"[photo] read in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:0.0} ms");
        var sprite = U.Sprite.Create(photo, new U.Rect(0, 0, 1024, 576), U.Vector2.zero);
        var places = new[] { (X: 20, Width: 150, Height: 84), (X: 180, Width: 290, Height: 163) };
        foreach (var (x, width, height) in places) Place<UI.Image>("photo", x, 20, width, height).sprite = sprite;
        Place<UI.Image>("large photo", 20, 300, 700, 394).sprite = sprite;

        // KinokoRotator's way, at 1280x720 and at 2560x1440.
        var target = new U.RenderTexture(1024, 1024, 16) { useMipMap = true, autoGenerateMips = true };
        var unmipped = new U.RenderTexture(1024, 1024, 16);
        using var figure = Art(1024, 1024, true);
        var drawn = U.Texture2D.FromGodot("figure", ImageTexture.CreateFromImage(figure));
        U.Graphics.Blit(drawn, target); U.Graphics.Blit(drawn, unmipped);
        Place<UI.RawImage>("figure", 480, 20, 171, 171).texture = target;
        Place<UI.RawImage>("larger figure", 680, 20, 342, 342).texture = target;
        Place<UI.RawImage>("figure without mipmaps", 1050, 20, 171, 171).texture = unmipped;
        var faint = Place<UI.RawImage>("tinted figure", 1050, 220, 171, 171); faint.texture = target; faint.color = new U.Color(.5f, 1, 1, .5f);
        var plain = Place<UI.Image>("tinted plain", 1050, 420, 100, 100); plain.color = new U.Color(200 / 255f * .5f, 100 / 255f, 50 / 255f, .5f);

        using var image = await Shown("pictures", renderer.Flush);
        foreach (var (x, width, height) in places)
        {
            float left = Contrast(image, x + 4, 24, x + width / 2 - 4, 16 + height);
            Check(left < .1f, $"a photo {width} pixels wide: its one-pixel stripes are an even grey (contrast {left:0.00})");
        }
        float large = Contrast(image, 30, 310, 360, 680);
        Check(large > .3f, $"    700 pixels wide it is the photo itself, unblurred (contrast {large:0.00})");
        foreach (var (x, side) in new[] { (480, 171), (680, 342) })
        {
            float left = Contrast(image, x + 4, 24, x + side / 2 - 4, 16 + side);
            // Three texels to a pixel are two white and one black, then one white and two black: not quite even.
            Check(left < .2f, $"a camera's picture {side} pixels wide: its one-pixel stripes are nearly an even grey (contrast {left:0.00})");
            // Against the same part of the figure drawn as before: OpenGL shows this whole window lighter (--opengl).
            var solid = image.GetPixel(x + side * 3 / 4, 20 + side / 4); var before = image.GetPixel(1050 + 128, 20 + 43);
            Check(Near(solid, before), $"    a plain part keeps its colour ({solid.ToHtml(false)}, {before.ToHtml(false)})");
            // The lower edge of the figure, over white: no channel may be darker than both.
            float darkest = 1;
            for (int y = 20 + side / 2 - 3; y < 20 + side / 2 + 5; y++) darkest = Math.Min(darkest, image.GetPixel(x + side * 3 / 4, y).R);
            Check(darkest > Flat.R - .03f, $"    its edge has no dark line (red {darkest:0.00}, {Flat.R:0.00} inside)");
        }
        float raw = Contrast(image, 1054, 24, 1050 + 81, 180);
        Check(raw > .2f, $"    one without mipmaps is drawn as before (contrast {raw:0.00})");
        var tinted = image.GetPixel(1050 + 128, 220 + 43); var same = image.GetPixel(1100, 470);
        Check(Near(tinted, same), $"    colour and transparency of the interface count as before ({tinted.ToHtml(false)}, {same.ToHtml(false)})");
        renderer.Dispose(); U.RenderHost.Current = null;
    }

    static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) < .02f && Math.Abs(a.G - b.G) < .02f && Math.Abs(a.B - b.B) < .02f;
}
