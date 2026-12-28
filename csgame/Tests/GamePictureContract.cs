#if !RECOVERED_ALC // as the other contracts: tests of the full build
using System;
using Godot;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The size the game's own picture is drawn at (Platform/MobileRenderLayout, DisplayDensity). Headless, no game data.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/game_picture_contract.tscn
/// - Wide screens off, as in Original REROLL: the picture is kept from stage to stage, and each stage gives it the size
///   of the window and the Resolution there are now.
/// - A larger window or screen is never drawn with fewer pixels, up to a 4K one, where the graphics card is up to it.
public partial class GamePictureContract : Node
{
    sealed class Device : U.IRenderHost
    {
        public int ScreenWidth => 1280;
        public int ScreenHeight => 720;
        public bool CreateRenderTexture(U.RenderTexture texture) => true;
        public void ReleaseRenderTexture(U.RenderTexture texture) { }
        public void Blit(U.Texture source, U.RenderTexture target, U.Material material, int pass) => throw new NotSupportedException();
        public Image CaptureScreen() => throw new NotSupportedException();
        public void ComponentEnabled(U.Component component) { }
        public void ComponentDisabled(U.Component component) { }
        public void ComponentDestroyed(U.Component component) { }
    }

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    public override void _Ready()
    {
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_WIDE_PREVIEW", "0"); // before AspectSettings is first used
            if (AspectSettings.WidePreview) throw new Exception("wide screens are on");
            U.RenderHost.Current = new Device();
            Stages();
            Scales();
            if (failures == 0) GD.Print($"game-picture-contract: PASS {checks}");
            else GD.PrintErr($"game-picture-contract: FAIL {failures} of {checks}");
        }
        catch (Exception e) { failures++; GD.PrintErr("game-picture-contract: FAIL " + e); }
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    void Stages()
    {
        // Kept by GlobalWork; the last stage drew it for a 1440p full screen.
        var kept = new U.RenderTexture(2560, 1440, 24);
        kept.Create();
        void Stage(int width, int height, string label)
        {
            var output = new U.GameObject("GameImage", true).AddComponent<U.UI.RawImage>();
            using (var layout = new MobileRenderLayout(output, () => new U.Vector2(width, height)))
            {
                layout.Bind(new[] { kept });
                Check(kept.width == width && kept.height == height, $"{label}: {width}x{height} ({kept.width}x{kept.height})");
            }
            U.Object.DestroyImmediate(output.gameObject);
        }
        Stage(1280, 720, "a stage in a 1280x720 window, after one in a larger full screen");
        Stage(1280, 720, "the next one there");
        Stage(1920, 1080, "after the Resolution was made larger on the planet");
        Stage(1280, 720, "and smaller again");
    }

    void Scales()
    {
        const float Base = 1280 * 720;
        float chip = DisplayDensity.PixelsFor("Apple M4 Pro (Apple9)", 14), small = DisplayDensity.PixelsFor("Apple M2 (Apple8)", 8);
        foreach (var (name, cores) in new[] { ("Apple M1 (Apple7)", 8), ("Apple M4 (Apple9)", 10), ("Apple M4 Pro (Apple9)", 12), ("Apple M4 Max (Apple9)", 16), ("Apple M3 Pro (Apple9)", 12), ("Intel(R) UHD Graphics 770", 20), ("", 14) })
            Check(DisplayDensity.PixelsFor(name, cores) == 0, $"'{name}', {cores} processor cores: 2560x1440 on a 4K screen, as before");

        // The pixels the picture has on a screen this wide: a view's size (NativeRenderHost.ViewPixels).
        static int Drawn(float width, float pixels) => (int)MathF.Round(1280 * DisplayDensity.CapFor(width / 1280, Base, pixels));
        foreach (var (name, height) in new[] { ("16:9", 720f), ("16:10", 800f) })
        {
            float last = 0, fell = 0;
            for (float scale = 1; scale <= 3; scale += .01f) { float drawn = DisplayDensity.CapFor(scale, 1280 * height, chip); if (drawn < last && fell == 0) fell = scale; last = drawn; }
            Check(fell == 0, $"an M4 Pro: a larger {name} window up to 4K never has a coarser picture ({(fell == 0 ? "none" : $"at {fell:0.00}")})");
        }
        Check(Drawn(3840, chip) is > 3200 and < 3840, $"an M4 Pro: a 4K screen has as many as it can draw at 60 fps ({Drawn(3840, chip)})");
        // A 16-inch MacBook Pro's full screen is 16:10.
        float wide = 1280 * DisplayDensity.CapFor(2.7f, 1280 * 800, chip);
        Check(Math.Abs(wide - 3200) < 1, $"an M4 Pro: a 16-inch MacBook Pro's full screen is drawn 3200 of its 3456 pixels wide ({wide:0})");
        foreach (var (name, pixels) in new[] { ("an M4 Pro", chip), ("an M2", small) })
            Check(Drawn(3024, pixels) == 3024 && Drawn(5120, pixels) == 2560, $"{name}: a 14-inch MacBook Pro and a 5K screen as before ({Drawn(3024, pixels)}, {Drawn(5120, pixels)})");
        // Every shape a window can have, and Original REROLL's 1920x1080 on a 5K screen.
        foreach (var (name, width, height) in new[] { ("16:9", 1280, 720), ("16:10", 1280, 800), ("4:3", 1280, 960), ("21:9", 1706, 720), ("32:9", 2560, 720), ("a Resolution of 1920x1080", 1920, 1080) })
            foreach (float scale in new[] { 2.6f, 3f })
            {
                float drawn = DisplayDensity.CapFor(scale, width * height, chip), before = DisplayDensity.MaxRenderScale;
                Check(drawn >= before && (drawn == before || width * height * drawn * drawn <= chip * 1.001f), $"{name}, {scale} pixels for each: no coarser than before, and not above what was timed ({width * drawn:0}x{height * drawn:0})");
            }
    }
}
#endif
