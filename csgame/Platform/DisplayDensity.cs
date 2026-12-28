using System;
using Godot;

namespace KatamariReroll.Platform;

/// Display pixels per window pixel (at most 1). Godot measures every macOS
/// window in pixels of the densest connected screen, so beside a Retina
/// screen a 1x monitor's windows have twice the pixels it shows (full screen
/// on a 2560x1440 monitor is 5120x2880) and macOS halves the picture.
/// Render sizes taken from window pixels use this to stop at what the screen
/// shows; drawing more costs frame time for pixels that are thrown away.
public static class DisplayDensity
{
    public static float Value { get; private set; } = 1;
    /// The render scale (pixels per logical pixel) for screen cameras, their canvas planes and the game image. Scales
    /// up to 2.5 are kept, so 2x screens (a 14-inch MacBook's full screen is 2.36) draw every pixel.
    ///
    /// Up to a 4K screen's 3 it depends on the computer (`PixelsFor`): one that keeps 60 fps draws as many pixels as it
    /// can. The others stay at 2, as every one does on denser screens: a 5K Retina screen shows 4 per logical pixel
    /// (5120x2880 for the 1280x720 base), and drawing them all took MAS1 to 31-42 ms a frame on an M4 Pro, while 2
    /// (2560x1440) holds 60 fps and still draws text sharp.
    public const float MaxRenderScale = 2, KeptRenderScale = 2.5f, LargestScale = 3.01f;
    public static float Cap(float scale, float width, float height) => CapFor(scale, width * height, FullPixels);
    internal static float CapFor(float scale, float logicalPixels, float fullPixels) =>
        scale <= KeptRenderScale ? Math.Max(1f, scale)
        : scale > LargestScale ? MaxRenderScale
        : Math.Max(MaxRenderScale, Math.Min(scale, MathF.Sqrt(fullPixels / Math.Max(1, logicalPixels))));

    static readonly float FullPixels = PixelsFor(RenderingServer.GetVideoAdapterName(), System.Environment.ProcessorCount);

    /// The largest picture, in pixels, that this computer draws above scale 2.5; 0 is none, so it draws at 2.
    /// Apple's M4 Pro: 3200x2000, on a 16-inch MacBook Pro's 3456x2160 too. All of those took it 15 ms a frame in play
    /// but 19 on the pause screen, and a 4K screen's 16.5 in play. Timed with 20 graphics cores: the M4 Pro with 16
    /// has the same name, but 12 processor cores instead of 14. Every other chip: none, not timed.
    /// Godot's Metal renderer names the chip with its family: "Apple M4 Pro (Apple9)".
    internal static float PixelsFor(string name, int cores) => name.Split(" (")[0] == "Apple M4 Pro" && cores >= 14 ? 3200 * 2000 : 0;

    /// Raised when the window moves to a screen of another density.
    public static event Action Changed;

    /// Window pixels per logical point on this screen, for sizing windows. macOS uses the
    /// densest connected screen's scale for every window (above): with the screen's own
    /// scale, a 1x monitor beside a Retina screen got a window half the size asked for.
    public static float PixelsPerPoint(int screen) =>
        OS.GetName() == "macOS" ? DisplayServer.ScreenGetMaxScale() : DisplayServer.ScreenGetScale(screen);

    // macOS only: other platforms size windows in their own screen's pixels.
    static readonly bool macWindows = OS.GetName() == "macOS" && DisplayServer.GetName() != "headless";

    public static void Refresh()
    {
        float value = 1;
        if (macWindows)
        {
            float max = DisplayServer.ScreenGetMaxScale();
            int screen = DisplayServer.WindowGetCurrentScreen();
            if (max > 0 && screen >= 0) value = Math.Clamp(DisplayServer.ScreenGetScale(screen) / max, .1f, 1f);
        }
        if (value == Value) return;
        Value = value;
        Changed?.Invoke();
    }
}
