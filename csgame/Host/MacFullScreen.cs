using System;
using System.Collections.Generic;
using Godot;
using KatamariReroll.Platform;

namespace KatamariReroll.Host;

/// REROLL's "Window Type" setting on a Mac. PC REROLL offers Full Screen (exclusive), Windowed and
/// Full-Screen Window (borderless); macOS has one full screen, so a Mac offers the first two, in
/// REROLL's own words. Other platforms keep all three.
///
/// quality.setting keeps REROLL's numbers (0 full screen, 1 window, 2 borderless), so a file can move
/// between a Mac and a PC; a saved 2 is full screen on a Mac. A Mac's 0 is borderless on a PC, which looks the same:
/// the PC's own Full Screen is drawn at the Resolution row's size, which a Mac doesn't use or show. settings.json says
/// whether a Mac saved it last.
///
/// The setting also follows the window: macOS lets the player change full screen without the game (the
/// green button), and REROLL applies its Window Type again whenever any display setting changes, which
/// would undo that.
///
/// It is also the way to that row for Alt+Enter on Windows (Switch).
public static class MacFullScreen
{
    const int ResolutionRow = 0, WindowRow = 1, FullScreen = 0, Windowed = 1, Borderless = 2;

    // QualitySetting's chosen values and its Save.
    static int[] chosen;
    static Action save, apply;
    // The Window Type the player switched to in setup, before the game has these settings.
    static int? early;
    // The full screen's size when Follow last looked, or none in a window.
    static (int, int) followed;

    /// The game has its display settings.
    internal static bool Bound => chosen != null;

    /// False on a Mac, where the row is Full Screen and Windowed only.
    public static bool ThreeModes => !WindowService.MacFullScreen;

    /// QualitySetting's constructor, once the row's names are in.
    public static void Bind(List<string> modes, int[] status, Action write, List<string> sizes, List<int> widths, List<int> heights)
    {
        SavedResolution.Bind(status, sizes, widths, heights);
        chosen = status;
        save = write;
        // REROLL's own way to apply every row, beside its Save. By name: public builds compile without its code.
        apply = write.Target?.GetType().GetMethod("Refresh") is { } refresh ? refresh.CreateDelegate<Action>(write.Target) : null;
        if (early is { } mode) status[WindowRow] = mode;
        if (!ThreeModes && modes.Count > Borderless) modes.RemoveAt(Borderless);
    }

    const string SavedOnMac = "displaySavedOnMac";

    /// QualitySetting.Load: a saved value, before REROLL clamps it to the row's choices.
    public static int Saved(int row, int value) => (row, value) switch
    {
        (ResolutionRow, _) => SavedResolution.Row(value),
        (WindowRow, Borderless) when !ThreeModes => FullScreen,
        (WindowRow, FullScreen) when ThreeModes && GameSettings.Get(SavedOnMac, false) => Borderless,
        _ => value,
    };

    /// QualitySetting.Save has written its file (SavedResolution.Save).
    internal static void Written()
    {
        if (GameSettings.Get(SavedOnMac, false) == ThreeModes) GameSettings.TrySet(SavedOnMac, !ThreeModes);
    }

    /// QualitySetting.Save: every row as it is now.
    internal static void SaveRows() => save?.Invoke();

    /// quality.setting was read, or there is none: a switch in setup is newer.
    internal static void Loaded()
    {
        if (early is not { } mode || chosen == null) return;
        early = null;
        // The file says Full Screen: setup only knew the borderless one, and the player's choice (and its size) stays.
        if (mode == Borderless && chosen[WindowRow] == FullScreen) return;
        chosen[WindowRow] = mode;
        save();
    }

    /// Alt+Enter on Windows (WindowsFullScreen): the row changes, applies and is saved as on its page.
    internal static void Switch()
    {
        if (chosen == null)
        {
            WindowService.SwitchBeforeGame();
            early = WindowService.FullScreen ? FullScreenRow : null;
            return;
        }
        // Applying the rows also caps the frame rate, which a mission with V Sync off has lifted.
        int rate = UnityEngine.Application.targetFrameRate;
        chosen[WindowRow] = WindowService.FullScreen ? Windowed : FullScreenRow;
        apply();
        UnityEngine.Application.targetFrameRate = rate;
        save();
        Redraw();
    }

    static int FullScreenRow => WindowService.LastFullScreen == UnityEngine.FullScreenMode.ExclusiveFullScreen ? FullScreen : Borderless;

    /// Resolution is the window's size, and what a PC's Full Screen is drawn at. A Mac's full screen always fills the
    /// display and draws for its pixels, whatever the row says, and so does a PC's Full-Screen Window, but for one case
    /// (ResolutionCounts). There the row shows "-" and doesn't change.
    public static bool Unused(int row) => row == ResolutionRow && chosen != null && (ThreeModes
        ? chosen[WindowRow] == Borderless && !MobileRenderLayout.ResolutionCounts(Wide ?? AspectSettings.WidePreview, Win32Window.ScreenSize())
        : chosen[WindowRow] == FullScreen);

    /// Contracts set this.
    internal static bool? Wide;

    /// Looks at the window four times a second. Godot reports the green button's full screen only once
    /// macOS has finished moving the window, without an event of its own.
    public static void Install(Node host)
    {
        if (ThreeModes || DisplayServer.GetName() == "headless") return;
        var timer = new Timer { Name = "MacFullScreen", WaitTime = 0.25, Autostart = true, ProcessMode = Node.ProcessModeEnum.Always };
        timer.Timeout += () => Follow(WindowService.FullScreen);
        host.AddChild(timer);
        var window = host.GetWindow();
        window.WindowInput += input =>
        {
            if (!IsShortcut(input)) return;
            window.SetInputAsHandled();
            Toggle();
        };
    }

    /// The View menu's item and its keys. The setting follows at once.
    public static void Toggle()
    {
        WindowService.ToggleMacFullScreen();
        Follow(WindowService.FullScreen);
    }

    /// Control-Command-F, the keys of MacMenu's Enter Full Screen: the menu hands them on to the window.
    /// With Control held macOS gives a control character, and Godot then names the key by its US place: Dvorak's F is
    /// Y. The label is what the key types on its own. Dvorak - QWERTY Command and Russian need the place.
    internal static bool IsShortcut(InputEvent input) =>
        input is InputEventKey { Pressed: true, Echo: false, CtrlPressed: true, MetaPressed: true, ShiftPressed: false, AltPressed: false } key
        && (key.Keycode == Key.F || key.KeyLabel == Key.F);

    /// The window is, or isn't, in full screen now. If the settings didn't do that, the player did: the
    /// setting takes the window's state and is saved, without touching the window.
    internal static void Follow(bool fullScreen)
    {
        if (chosen == null) return;
        // macOS is still moving the window when the menu item, its keys or the settings have just switched it: the
        // full screen's own size comes later, and the planets' camera is fitted to that.
        var size = fullScreen ? (UnityEngine.Screen.width, UnityEngine.Screen.height) : default;
        bool resized = size != followed;
        followed = size;
        if (fullScreen == WindowService.FullScreenApplied)
        {
            if (fullScreen && resized) FitPlanet();
            return;
        }
        WindowService.FullScreenApplied = fullScreen;
        chosen[WindowRow] = fullScreen ? FullScreen : Windowed;
        save();
        // The game image was sized while the window moved, before it counted as full screen or a window.
        AspectSettings.NotifyResized();
        Redraw();
    }

    /// The window has its new size, a little after Switch.
    internal static void Resized() { if (chosen != null) FitPlanet(); }

    /// REROLL fits the planets' camera to a 4:3 or 16:10 full screen, as they open and after each change on
    /// its Display Settings page (KatamariPauseController). Also under a screen that covers the planets.
    /// The title draws an Earth of its own, which gives way to the planets' at the same size: its camera goes along
    /// in Chef's choice (REROLL set it once, as the title opened).
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void FitPlanet()
    {
        UnityEngine.Camera planets = null, title = null;
        for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            foreach (var root in UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).GetRootGameObjects())
                if (root.name == "GO_starsMover" && root.GetComponentInChildren<StartsMover>(true) is { } mover) { mover.SetCameraFieldOfView(); planets = mover._cameraMain; }
                else if (root.GetComponent("Title3Manager") is { } opening) title = OptionsPage.Field<UnityEngine.Camera>(opening, "_camera");
        if (RerollFixes.On && planets && title) title.fieldOfView = planets.fieldOfView;
        UnityHost.RedrawStill();
    }

    // Apart, since setup has no QualityManager and comes through Switch.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Redraw()
    {
        // Display Settings is open: its texts are drawn again on its next frame.
        if (UnityEngine.Object.FindObjectOfType<QualityManager>() is { } page) OptionsPage.SetField(page, "redraw", true);
        FitPlanet();
    }
}
