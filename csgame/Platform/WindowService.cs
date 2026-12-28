using System;
using System.Runtime.InteropServices;
using Godot;
using Mode = UnityEngine.FullScreenMode;

namespace KatamariReroll.Platform;

/// Window settings: size, full screen and focus.
/// Test runs keep windows unfocused and never switch to full screen.
public static class WindowService
{
    public static bool AllowFullscreen = true;
    /// Test runs can opt into player (Retina point) window sizing without full screen.
    // KATAMARI_DESKTOP_RENDER_SCALE=1 (test only): size the window in logical points, as in desktop play.
    // 0: draw the game's picture at 1x whatever the window's pixels (MobileRenderLayout).
    public static bool ForceLogicalWindowSize = System.Environment.GetEnvironmentVariable("KATAMARI_DESKTOP_RENDER_SCALE") == "1";
    /// KATAMARI_TEST_RENDER_SCALE=n (test only): render the game image and screen cameras at n
    /// physical pixels per logical pixel whatever the window's size, to measure a 5K display's
    /// cost in a smaller window. 0 when unset.
    internal static readonly float TestRenderScale =
        float.TryParse(System.Environment.GetEnvironmentVariable("KATAMARI_TEST_RENDER_SCALE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var testScale) && testScale > 0 ? testScale : 0;

    /// The game's own window. Contracts stand in for it.
    internal class GameWindow
    {
        public virtual bool Present => DisplayServer.GetName() != "headless";
        public virtual DisplayServer.WindowMode Mode { get => DisplayServer.WindowGetMode(); set => DisplayServer.WindowSetMode(value); }
        public virtual bool Focused => DisplayServer.WindowIsFocused();
        /// In the Dock or the taskbar. A Mac's window is asked itself: for a zoomed one Godot looks at that first.
        public virtual bool Minimized => OperatingSystem.IsMacOS()
            ? Miniaturized((nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle)) : Mode == DisplayServer.WindowMode.Minimized;
        /// What the system draws around the picture: the title bar and the edges. A Mac's window is placed as before, without them.
        public virtual (Vector2I TopLeft, Vector2I Total) Borders => MacFullScreen ? default
            : (DisplayServer.WindowGetPosition() - DisplayServer.WindowGetPositionWithDecorations(), DisplayServer.WindowGetSizeWithDecorations() - DisplayServer.WindowGetSize());
        /// Whether the display stays on although nobody touches the mouse or the keys (a pad doesn't count). Godot starts with it on.
        public virtual void KeepAwake(bool on) => DisplayServer.ScreenSetKeepOn(on);
        public virtual Rect2I Frame
        {
            get => new(DisplayServer.WindowGetPosition(), DisplayServer.WindowGetSize());
            set { DisplayServer.WindowSetSize(value.Size); DisplayServer.WindowSetPosition(value.Position); }
        }
        public virtual void ShowBorder() => DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, false);
        /// What windows may cover on the screen this one is on, and on any screen.
        public virtual Rect2I Usable => DisplayServer.ScreenGetUsableRect(DisplayServer.WindowGetCurrentScreen());
        public virtual bool OnScreen(Rect2I frame)
        {
            for (int screen = 0; screen < DisplayServer.GetScreenCount(); screen++)
                if (DisplayServer.ScreenGetUsableRect(screen).HasPoint(frame.GetCenter())) return true;
            return false;
        }
    }
    internal static GameWindow Desktop = new();

    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern byte Ask(nint target, nint selector);
    /// NSWindow.isMiniaturized.
    internal static bool Miniaturized(nint window) => Ask(window, sel_registerName("isMiniaturized")) != 0;

    static (Window Window, Window.ContentScaleModeEnum Mode, Vector2I Size)? windowedScale;
    internal static Vector2I? ExclusiveResolution { get; private set; }

    public static Mode FullscreenMode => Desktop.Mode switch
    {
        DisplayServer.WindowMode.ExclusiveFullscreen => Mode.ExclusiveFullScreen,
        DisplayServer.WindowMode.Fullscreen => Mode.FullScreenWindow,
        DisplayServer.WindowMode.Maximized => Mode.MaximizedWindow,
        _ => Mode.Windowed,
    };

    internal static DisplayServer.WindowMode GodotMode(Mode mode) => mode switch
    {
        Mode.ExclusiveFullScreen => DisplayServer.WindowMode.ExclusiveFullscreen,
        Mode.FullScreenWindow => DisplayServer.WindowMode.Fullscreen,
        Mode.MaximizedWindow => DisplayServer.WindowMode.Maximized,
        _ => DisplayServer.WindowMode.Windowed,
    };

    /// macOS has one kind of full screen, the Space the green button gives: exclusive full screen is
    /// that same Space in Godot, plus the port's scaled-up picture. The Mac never uses it. Contracts set this.
    internal static bool MacFullScreen = OS.GetName() == "macOS";

    /// What changing the window mode does. `SizeFirst`: a Mac window takes the chosen size before it goes
    /// full screen, because macOS gives it back the frame it had when it leaves. `SizeAfter`: other windows
    /// are sized once they are windows; a Mac window leaving full screen is still animating then.
    internal readonly record struct Change(Mode Mode, bool AtResolution, bool SizeFirst, bool SizeAfter);

    internal static Change Plan(Mode now, Mode wanted)
    {
        bool full = wanted is Mode.ExclusiveFullScreen or Mode.FullScreenWindow, wasFull = now is Mode.ExclusiveFullScreen or Mode.FullScreenWindow;
        if (MacFullScreen) return new(full ? Mode.FullScreenWindow : wanted, false, full && !wasFull, wanted == Mode.Windowed && !wasFull);
        return new(wanted, wanted == Mode.ExclusiveFullScreen, false, wanted == Mode.Windowed);
    }

    // The size the settings last gave the window.
    internal static Vector2I windowedSize;

    /// REROLL applies every Display Settings row again whenever one changes. Its window can't be resized, but
    /// the port's can: while the settings ask for the window they already gave, the player's own size, place
    /// and maximized state stay.
    internal static bool KeepsWindow(Mode now, Mode wanted, Vector2I size) =>
        wanted == Mode.Windowed && now is Mode.Windowed or Mode.MaximizedWindow && size == windowedSize;

    public static bool FullScreen => FullscreenMode is Mode.ExclusiveFullScreen or Mode.FullScreenWindow;
    /// Whether the settings last put the window in full screen; when FullScreen differs, the player
    /// changed it another way (Host/MacFullScreen.Follow).
    internal static bool FullScreenApplied;
    /// The full screen last entered, for the keys that go back to it (Host/WindowsFullScreen).
    internal static Mode LastFullScreen = Mode.FullScreenWindow;

    // The window full screen replaced, and the size the settings had asked for then. A Mac keeps its own.
    static (Rect2I Frame, Mode Mode, Vector2I Asked)? before;

    public static void SetFullscreen(Mode mode)
    {
        if (OS.HasFeature("android") || !AllowFullscreen || !Desktop.Present) return;
        var previous = FullscreenMode;
        var change = Plan(previous, mode);
        if (!change.AtResolution) SetExclusiveResolution(null);
        bool full = mode is Mode.ExclusiveFullScreen or Mode.FullScreenWindow;
        if (full) LastFullScreen = mode;
        if (full && previous is Mode.Windowed or Mode.MaximizedWindow) before = (Desktop.Frame, previous, windowedSize);
        Desktop.Mode = GodotMode(change.Mode);
        FullScreenApplied = FullScreen;
        // On a Mac the window is still leaving its Space here, and nothing makes it borderless.
        if (!MacFullScreen && mode == Mode.Windowed && previous is Mode.ExclusiveFullScreen or Mode.FullScreenWindow)
            Desktop.ShowBorder();
    }

    /// The window comes back as it was before full screen: the player may have moved, sized or maximized it.
    /// Not when the settings now ask for another size than then, or its screen is gone.
    static bool Restore(Vector2I asked)
    {
        if (before is not { } was || was.Asked != asked || !Desktop.OnScreen(was.Frame)) return false;
        if (was.Mode == Mode.MaximizedWindow) Desktop.Mode = DisplayServer.WindowMode.Maximized;
        else Desktop.Frame = was.Frame;
        return true;
    }

    /// Full screen and back before the game's settings exist (first-run setup).
    internal static void SwitchBeforeGame()
    {
        if (!FullScreen) { SetFullscreen(LastFullScreen); return; }
        SetFullscreen(Mode.Windowed);
        Restore(windowedSize);
    }

    /// The player's own switch on a Mac, as the green button: macOS keeps the window's frame.
    internal static void ToggleMacFullScreen()
    {
        if (!AllowFullscreen || !Desktop.Present) return;
        Desktop.Mode = FullScreen ? DisplayServer.WindowMode.Windowed : DisplayServer.WindowMode.Fullscreen;
    }

    public static void SetResolution(int width, int height, Mode mode)
    {
        if (OS.HasFeature("android") || !Desktop.Present) return;
        if (!AllowFullscreen) { SetWindowedSize(width, height); return; }
        if (KeepsWindow(FullscreenMode, mode, new Vector2I(width, height))) return;
        bool leaves = FullScreen;
        var change = Plan(FullscreenMode, mode);
        if (change.AtResolution) SetExclusiveResolution(new Vector2I(width, height));
        if (change.SizeFirst && windowedSize != new Vector2I(width, height)) SetWindowedSize(width, height);
        SetFullscreen(mode);
        if (change.SizeAfter && !(leaves && Restore(new Vector2I(width, height)))) SetWindowedSize(width, height);
    }

    internal static void SetExclusiveResolution(Vector2I? size)
    {
        if (Engine.GetMainLoop() is not SceneTree tree || size == ExclusiveResolution) return;
        ExclusiveResolution = size;
        var window = tree.Root;
        if (size is { } resolution)
        {
            // Godot keeps the monitor's video mode in exclusive fullscreen.
            // Render at the selected size and scale the completed viewport.
            windowedScale ??= (window, window.ContentScaleMode, window.ContentScaleSize);
            window.ContentScaleSize = resolution;
            window.ContentScaleMode = Window.ContentScaleModeEnum.Viewport;
        }
        else if (windowedScale is { } old)
        {
            old.Window.ContentScaleSize = old.Size;
            old.Window.ContentScaleMode = old.Mode;
            windowedScale = null;
        }
        // At 1280x720 the canvases keep their size and the window its own: only the stretch between them changes.
        Host.Render.NativeCanvas.RedrawTexts();
    }

    /// Window pixels for each pixel of a chosen resolution. A Mac's are logical points, as for a desktop
    /// Unity window. A PC's are the screen's own pixels at any Windows scaling, as REROLL's are and as
    /// Resolutions() lists them; Godot reports that scaling since 4.8.
    internal static float SizeScale(float screenScale) => MacFullScreen ? screenScale : 1;

    // Godot sizes windows in physical pixels, so scale for Retina and keep the window on screen.
    // Test runs (AllowFullscreen off) keep exact pixel viewports for captures.
    static void SetWindowedSize(int width, int height)
    {
        windowedSize = new Vector2I(width, height);
        if (!AllowFullscreen && !ForceLogicalWindowSize) { DisplayServer.WindowSetSize(new Vector2I(width, height)); return; }
        float scale = SizeScale(DisplayDensity.PixelsPerPoint(DisplayServer.WindowGetCurrentScreen()));
        var usable = Desktop.Usable;
        var size = new Vector2I(Mathf.RoundToInt(width * scale), Mathf.RoundToInt(height * scale));
        // The frame is the picture's: the title bar goes above it.
        var borders = Desktop.Borders;
        var room = usable.Size - borders.Total;
        float fit = Mathf.Min(1f, Mathf.Min((float)room.X / size.X, (float)room.Y / size.Y));
        size = new Vector2I(Mathf.RoundToInt(size.X * fit), Mathf.RoundToInt(size.Y * fit));
        Desktop.Frame = new Rect2I(usable.Position + borders.TopLeft + (room - size) / 2, size);
    }

    public static void SetVsync(bool enabled)
    {
        DisplayServer.WindowSetVsyncMode(enabled ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
        RefreshFrameLimit();
    }

    /// Set by the Quest presentation: the headset paces frames.
    public static bool XrPaced;

    internal static void RefreshFrameLimit()
    {
        // The game requests 60 fps whenever VSync is on, because it was built for
        // 60 Hz displays, and frame-counted coroutines (the Earth menu's Prince
        // flight, for one) assume it. Unity would ignore the request under VSync
        // and run at 120 Hz on a ProMotion Mac, doubling those animations, so
        // honour it in every mode.
        int requested = UnityEngine.Application.targetFrameRate;
        // In a headset the XR runtime paces frames to the display (set to 60 Hz);
        // a second limiter beats against it and drops frames.
        Engine.MaxFps = requested <= 0 || XrPaced ? 0 : requested;
    }

    public static UnityEngine.Resolution[] Resolutions()
    {
        var screen = DisplayServer.ScreenGetSize();
        var sizes = new[] { new Vector2I(1280, 720), new Vector2I(1600, 900), new Vector2I(1920, 1080), new Vector2I(2560, 1440), screen };
        var list = new System.Collections.Generic.List<UnityEngine.Resolution>();
        foreach (var size in sizes)
        {
            if (size.X > screen.X || size.Y > screen.Y) continue;
            if (list.Exists(r => r.width == size.X && r.height == size.Y)) continue;
            list.Add(new UnityEngine.Resolution { width = size.X, height = size.Y, refreshRate = 60 });
        }
        return list.ToArray();
    }
}
