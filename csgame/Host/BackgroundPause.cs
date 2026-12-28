using Godot;

namespace KatamariReroll.Host;

/// Another app is in front: the game, its sound and its clock stop until the player comes
/// back, as REROLL's do (its PlayerSettings turn Unity's runInBackground off). Desktop only:
/// Android and the Quest open REROLL's pause screen instead (SystemPause). Test runs, whose
/// windows are never in front, keep Application.runInBackground on.
public static class BackgroundPause
{
    static bool away;

    /// Whether this launch goes on without the player: a phone or headset, or a test run.
    internal static bool RunsInBackground(string[] args) =>
        OS.HasFeature("android") || System.Environment.GetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS") == "1"
        || System.Environment.GetEnvironmentVariable("KATAMARI_RUN_IN_BACKGROUND") == "1"
        || System.Array.Exists(args, arg => arg is "--qa-output" or "--capture-title" or "--screen-capture" or "--frames" or "--auto-roll");

    static Platform.WindowService.GameWindow Window => Platform.WindowService.Desktop;
    // A minimized window is away too: on a Mac its app stays the one in front.
    static bool Minimized => Window.Present && Window.Minimized;

    /// The app went to the back or came to the front (UnityHost).
    internal static void Focus(SceneTree tree, bool front)
    {
        bool was = away;
        away = !(front && !Minimized) && !UnityEngine.Application.runInBackground;
        if (was && !away) { back = (Engine.GetProcessFrames(), Time.GetTicksMsec()); clicked = MouseDown(); }
        Apply(tree);
    }

    static (ulong Frame, ulong Time) back;
    static bool clicked;
    /// Contracts set it.
    internal static System.Func<bool> MouseDown = () => (DisplayServer.MouseGetButtonState() & MouseButtonMask.Left) != 0;

    /// A Mac: whether this press on the game's picture is the click that brought the game back. macOS gives it to the
    /// game as well, and it would skip the film that waited there. Windows tells of the focus after that click, which
    /// the stopped game doesn't get.
    internal static bool CameBackBy(InputEventMouseButton press)
    {
        if (!NativeInputBackend.Mac || press.ButtonIndex != MouseButton.Left || back.Time == 0) return false;
        // The button was down already as the game came to the front, or went down in that frame. A click on the title
        // bar never arrives here: half a second later any click is the player's.
        bool own = Engine.GetProcessFrames() == back.Frame || clicked && Time.GetTicksMsec() - back.Time < 500;
        back = default;
        return own;
    }

    /// The window lost or got its focus (UnityHost). The About panel takes it too: only a minimized window stops the game.
    internal static void WindowFocus(SceneTree tree, bool front)
    {
        if (!front) { if (Minimized) Focus(tree, front: false); }
        else if (away) { Recheck(tree); RecheckSoon(tree); }
    }

    /// The game starts (UnityHost). The player may have gone to another app during the launcher or setup, when
    /// there was no game to be told.
    internal static void Started(SceneTree tree)
    {
        if (!Window.Present || UnityEngine.Application.runInBackground) return;
        // After the change of scene.
        Callable.From(() =>
        {
            if (Window.Focused) return;
            Focus(tree, front: false);
            RecheckSoon(tree);
        }).CallDeferred();
    }

    /// The window has changed: the player may be back without a word from the system.
    internal static void Recheck(SceneTree tree)
    {
        if (!Window.Focused) return;
        Setup.PadUi.Back();
        if (away) Focus(tree, front: true);
    }

    /// A window that opens or changes may have its focus a moment later.
    static void RecheckSoon(SceneTree tree)
    {
        foreach (double wait in new[] { 0.25, 1 }) tree.CreateTimer(wait, processAlways: true).Timeout += () => Recheck(tree);
    }

    static bool sleeps;

    /// The Settings panel stops the game too: it goes on once the panel is closed and the player is here.
    public static void Apply(SceneTree tree)
    {
        tree.Paused = Setup.SettingsOverlay.IsOpen || away;
        // While the player is away the display may go to sleep. In front it stays on, also on the pause screen and
        // in Settings: a pad doesn't count as somebody there. An import goes on in the back, so it isn't put to sleep
        // until that has ended (SetupScreen.BuildEnded).
        bool sleep = away && !Setup.SettingsOverlay.Building;
        if (sleep == sleeps || !Window.Present) return;
        sleeps = sleep;
        Window.KeepAwake(!sleep);
    }
}
