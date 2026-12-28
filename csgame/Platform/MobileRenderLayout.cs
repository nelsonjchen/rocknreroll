using System;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Platform;

/// Resize the original main render target and its RawImage, retaining their identities.
/// Only the mobile composition changes; item previews and capture textures stay original.
/// On desktop the target also grows to the window's physical pixels (Retina windows are
/// 2x their logical size), so the point-filtered game image is not blown up into blocks.
/// It stops at the pixels the screen shows (DisplayDensity): on a 1x monitor beside a
/// Retina screen, Godot's window has twice those pixels and macOS halves the picture.
public sealed class MobileRenderLayout : IDisposable
{
    readonly U.RectTransform rect;
    readonly U.Vector2 anchorMin, anchorMax, offsetMin, offsetMax;
    readonly Func<U.Vector2> preferred;
    U.RenderTexture[] targets;
    bool applied;

    public MobileRenderLayout(UI.RawImage output, Func<U.Vector2> preferred)
    {
        this.preferred = preferred;
        rect = output.rectTransform;
        anchorMin = rect.anchorMin; anchorMax = rect.anchorMax;
        offsetMin = rect.offsetMin; offsetMax = rect.offsetMax;
        AspectSettings.Changed += Apply;
        DisplayDensity.Changed += Apply;
        if (Godot.Engine.GetMainLoop() is Godot.SceneTree tree) (root = tree.Root).SizeChanged += Apply;
    }
    Godot.Window root;

    // Window pixels per render-target pixel, keeping the original aspect. Test runs draw as a player's does too;
    // KATAMARI_DESKTOP_RENDER_SCALE=0 (test only) leaves the picture at the game's own size.
    static float DesktopScale(U.Vector2 size)
    {
        bool testLane = !WindowService.AllowFullscreen && System.Environment.GetEnvironmentVariable("KATAMARI_DESKTOP_RENDER_SCALE") == "0";
        if (Godot.OS.HasFeature("android") || Godot.DisplayServer.GetName() == "headless") return 1;
        if (WindowService.TestRenderScale > 0) return DisplayDensity.Cap(WindowService.TestRenderScale, size.x, size.y);
        if (testLane) return 1;
        var window = Godot.DisplayServer.WindowGetSize();
        return DisplayDensity.Cap(Math.Min(window.X / Math.Max(1f, size.x), window.Y / Math.Max(1f, size.y)) * DisplayDensity.Value, size.x, size.y);
    }
    /// The 16:9 size DesktopScale scales to the window. A Mac's full screen has no resolution setting
    /// (Host/MacFullScreen), so there it is the 1280x720 base, as with wide screens on.
    internal static U.Vector2 BaseSize(bool fullScreen, Func<U.Vector2> resolution) =>
        WindowService.MacFullScreen && fullScreen ? new U.Vector2(1280, 720) : resolution();
    /// Whether a PC's Full-Screen Window on this screen is drawn differently for another Resolution. Only with wide
    /// screens off, on one dense enough for DisplayDensity.Cap: on a 4K screen 1280x720 is drawn at 2560x1440, the
    /// larger ones at 3840x2160. Elsewhere all of them end at the screen's own pixels.
    internal static bool ResolutionCounts(bool wide, Godot.Vector2I screen) =>
        !wide && Math.Min(screen.X / 1280f, screen.Y / 720f) > DisplayDensity.KeptRenderScale;
    public void Bind(U.RenderTexture[] targets) { this.targets = targets; Apply(); }
    void Apply()
    {
        if (targets == null || !rect) return;
        bool touch = AspectSettings.Override.HasValue || AspectSettings.WidePreview;
        var exclusive = WindowService.ExclusiveResolution;
        var size = touch ? new U.Vector2(U.Screen.width, U.Screen.height)
            : exclusive is { } resolution ? new U.Vector2(resolution.X, resolution.Y) : BaseSize(WindowService.FullScreen, preferred);
        // Wide screens take the screen's shape but still render at the window's pixels (Retina).
        float scale = AspectSettings.Override.HasValue || exclusive.HasValue ? 1 : DesktopScale(size);
        // Rounded like the screen cameras' views (NativeRenderHost.ViewPixels): truncated, the target was often
        // a pixel narrower or shorter than the view that shows it, and the point-filtered image repeated a line.
        int width = Math.Max(1, (int)MathF.Round(size.x * scale)), height = Math.Max(1, (int)MathF.Round(size.y * scale));
        // Also at 1x: the texture lasts the session, and an earlier stage may have been drawn in another window.
        foreach (var target in targets)
        {
            if (!target || target.width == width && target.height == height) continue;
            target.Release(); target.width = width; target.height = height;
            if (!target.Create()) throw new InvalidOperationException($"Could not resize mobile main render target to {width}x{height}.");
            Godot.GD.Print($"[render] main target {width}x{height} (scale {scale:0.##}, window {Godot.DisplayServer.WindowGetSize()})");
        }
        if (!AspectSettings.Enabled && !AspectSettings.WidePreview && !applied) return;
        rect.anchorMin = touch ? U.Vector2.zero : anchorMin;
        rect.anchorMax = touch ? U.Vector2.one : anchorMax;
        rect.offsetMin = touch ? U.Vector2.zero : offsetMin;
        rect.offsetMax = touch ? U.Vector2.zero : offsetMax;
        applied = touch;
    }
    public void Dispose()
    {
        AspectSettings.Changed -= Apply;
        DisplayDensity.Changed -= Apply;
        if (Godot.GodotObject.IsInstanceValid(root)) root.SizeChanged -= Apply;
    }
}
