using DefineEnum;
using Godot;
using MyGame.InputStatus;
using Rewired;

namespace KatamariReroll.Host;

/// Android and Quest: the system Back button and losing focus, sent into the game
/// as REROLL's own pad input for Player 1 (project.godot sets
/// `quit_on_go_back=false`, so Back never quits).
///
/// Back presses REROLL's Start where Start opens the pause screen (PauseMenu:
/// mission or VS play that is not paused, outside the tutorial, ending and load
/// modes, with no pause-disable, map change, feedback, VS freeze or PauseMenu
/// question under way), REROLL's cancel in menus and dialogs (the pause screen's
/// return-to-planet question, the clear question of a mission you finish yourself),
/// and nothing in a mission while pausing is blocked. Cancel is B, or A where REROLL
/// swaps it (PlayStation prompts with circle to confirm; InputPadRewired). Start is
/// not used outside play because there it skips dialogue and films (MsgSys,
/// UIMoviePlayer), and cancel is not used in play because REROLL has no cancel
/// there: the 30 Hz tick hands it to the simulation as a face button
/// (Player.DoTriggerSimulation), and a VS winner's cancel drops the washtub. On the
/// pause screen itself cancel does nothing in REROLL, so Back leaves the game
/// paused; the pause screen closes with Start as before. (A Player 1 without a pad
/// gets Esc for cancel, and Esc continues the game there: EscPause.)
/// spec/systempause.qnt models the pad's side.
///
/// Losing focus (the notification shade, the Meta system menu) presses Start only
/// where Back would, so it opens REROLL's own pause screen and never closes it; it
/// is not retried later if pausing was not allowed at that moment.
///
/// The press goes through Rewired (ReInput.PulseButton), not the keyboard, so pad
/// prompts and rumble stay on the pad; a Player 1 without a pad gets the key
/// REROLL maps to that button instead.
public partial class SystemPause : Node
{
    const int PressFrames = 3;
    static SystemPause instance;
    Key heldKey = Key.None;
    int keyFrames;

    public static SystemPause TryCreate() => OS.HasFeature("android") ? new SystemPause { Name = "SystemPause" } : null;

    public override void _EnterTree() => instance = this;
    public override void _ExitTree() { if (instance == this) instance = null; }

    public override void _Notification(int what)
    {
        if (what == NotificationWMGoBackRequest) GoBack();
        else if (what == NotificationApplicationFocusOut) FocusLost("focus out");
    }

    /// Where pausing is allowed: REROLL's PauseMenu acts on a Start press now. Its
    /// question (PauseMenu.isActiveDialogReturn) takes Start away even unpaused: a
    /// mission you finish yourself asks it with the game running (Player's clear request).
    public static bool PauseAllowed(GAMEINFO_STATE state, GI_GMODE mode, GAMEINFO_MODE players, int paused,
        int pauseDisable, int mapChange, bool feedback, int vsBlur, int vsFreeze, bool pauseMenu, bool question) =>
        pauseMenu && !question && paused == 0 && state == GAMEINFO_STATE.GAMEINFO_STATE_PLAY
        && mode is not (GI_GMODE.GI_GMODE_TUTORIAL or GI_GMODE.GI_GMODE_ENDING or GI_GMODE.GI_GMODE_LOAD)
        && pauseDisable == 0 && mapChange == 0
        && (players == GAMEINFO_MODE.GAMEINFO_MODE_1P ? !feedback : vsBlur == 0 && vsFreeze == 0);

    /// Start goes in only where pausing is allowed and Player 1's Start is not already down
    /// (InputPadBase.IsPush): a Start the player is pressing toggles the pause in this frame's
    /// scripts while u8Pause still reads unpaused, and an injected one behind it, split from it
    /// by a frame the pad was not read, would be a second press that unpauses.
    public static bool InjectStart(bool pauseAllowed, bool startDown) => pauseAllowed && !startDown;

    public enum BackPress { None, Start, Cancel }

    /// What Back presses: cancel on a question or the pause screen, Start where pausing
    /// is allowed, nothing elsewhere in a mission (GameManager's scene: tutorial, ending,
    /// pause-disable and the rest), cancel in every other scene. In a mission it presses
    /// nothing while the player's own Start is down: that Start toggles the pause in this
    /// frame's scripts, so u8Pause is about to change under the choice.
    public static BackPress BackAction(bool missionScene, bool paused, bool question, bool startNow, bool startDown) =>
        question ? BackPress.Cancel : missionScene && startDown ? BackPress.None
        : paused ? BackPress.Cancel : startNow ? BackPress.Start
        : missionScene ? BackPress.None : BackPress.Cancel;

    /// Whether REROLL reads the press of pad A as cancel (Cross with circle to confirm).
    /// InputPadRewired swaps by its own copy of the icon type, and a press of A or B while
    /// the keyboard was last used first sets that copy from the pad (PlayStation for a
    /// DualShock-named pad, the touch pad included), while the IconType it reports still
    /// says keyboard; going by IconType alone, Back would press confirm there.
    public static bool CancelIsCross(IconType icon, bool dualShock, bool circleConfirms) =>
        circleConfirms && (icon == IconType.PS4 || icon == IconType.Keybord && dualShock);

    // InputPadRewired.IsDualShock for Player 1.
    static bool PlayerOneDualShock()
    {
        var player = ReInput.players.GetPlayer(0);
        if (player == null) return false;
        foreach (var joystick in player.controllers.Joysticks)
            if (joystick.name.IndexOf("DualShock", System.StringComparison.Ordinal) > 0) return true;
        return false;
    }

    internal static PauseMenu PauseMenuNow()
    {
        var menu = UnityEngine.Object.FindObjectOfType<PauseMenu>();
        return menu != null && menu.isActiveAndEnabled ? menu : null;
    }

    static bool StartDown(MyGame.InputController input) => input.Pad() is { } pad && pad.IsPush(KeyMap.Start);

    static bool StartNow(MyGame.InputController input, GlobalWork work, PauseMenu menu) =>
        InjectStart(PauseAllowedNow(work, menu), StartDown(input));

    internal static bool PauseAllowedNow(GlobalWork work, PauseMenu menu) =>
        work != null && PauseAllowed(work.u8State, work.u8GameMode, work.u8GameInfoMode, work.u8Pause, work.u8SwPauseDisable,
            work.u8SwMapChange, work.feedBackEffect != null && work.feedBackEffect.enabled,
            work.manGame != null ? work.manGame.sScrBlurSw : 0, work.u8SwFreeze, menu != null, menu != null && menu.isActiveDialogReturn);

    public static void GoBack()
    {
        // The port's settings panel pauses the tree, so REROLL would never read a pressed cancel: Back closes it.
        if (Setup.SettingsOverlay.IsOpen) { Setup.SettingsOverlay.Close(); GD.Print("[system-pause] Back: closed settings"); return; }
        if (Busy) return;
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        if (input == null) return;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var menu = PauseMenuNow();
        var game = UnityEngine.Object.FindObjectOfType<GameManager>();
        var action = BackAction(game != null && game.isActiveAndEnabled, work != null && work.u8Pause != 0,
            menu != null && menu.isActiveDialogReturn, StartNow(input, work, menu), StartDown(input));
        if (action == BackPress.None) { GD.Print("[system-pause] Back: none (pausing is blocked here)"); return; }
        var pad = input.Pad();
        var button = action == BackPress.Start ? JoyButton.Start
            : CancelIsCross(pad != null ? pad.IconType : IconType.PC, PlayerOneDualShock(), PadPrompts.CircleConfirms(input.Language))
                ? JoyButton.A : JoyButton.B;
        GD.Print($"[system-pause] Back: {button}");
        Press(input, button);
    }

    /// The app lost focus: open REROLL's pause screen if pausing is allowed now.
    public static void FocusLost(string why)
    {
        if (Busy) return;
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        if (input == null || !StartNow(input, SingletonMonoBehaviour<GlobalWork>.Instance, PauseMenuNow())) return;
        GD.Print($"[system-pause] {why}: Start");
        Press(input, JoyButton.Start);
    }

    static bool Busy => ReInput.PulsePending || instance != null && instance.keyFrames > 0;

    static void Press(MyGame.InputController input, JoyButton button)
    {
        var player = ReInput.players.GetPlayer(0);
        if (player != null && player.controllers.joystickCount > 0) { ReInput.PulseButton(button, PressFrames); return; }
        // A keyboard-only Player 1: the key REROLL maps to the button (Esc is always cancel).
        if (instance == null) return;
        var map = button == JoyButton.Start ? KeyMap.Start : KeyMap.B;
        var key = input.GetKeyboardMap(map);
        var godotKey = key == UnityEngine.KeyCode.Escape ? Key.Escape : key == UnityEngine.KeyCode.Tab ? Key.Tab
            : key >= UnityEngine.KeyCode.A && key <= UnityEngine.KeyCode.Z ? Key.A + (key - UnityEngine.KeyCode.A) : Key.None;
        if (godotKey == Key.None) return;
        instance.heldKey = godotKey; instance.keyFrames = PressFrames;
        SendKey(godotKey, true);
    }

    static void SendKey(Key key, bool pressed)
    {
        using var e = new InputEventKey { Keycode = key, Pressed = pressed };
        Godot.Input.ParseInputEvent(e);
    }

    public override void _Process(double delta)
    {
        if (keyFrames > 0 && --keyFrames == 0) { SendKey(heldKey, false); heldKey = Key.None; }
    }
}
