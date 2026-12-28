using System;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Setup;

/// Pad controls for the Settings panel over the game. Godot's ui_* actions
/// (focus moves, press, cancel) come with keyboard keys only here, so a pad
/// player who opened Settings from the pause screen (Square) could neither
/// move through it nor leave it. These add the d-pad and left stick to the
/// focus moves and the face buttons to press and cancel, following the
/// port's confirm rule: with PlayStation icons, Circle confirms and Cross
/// cancels when the game is in Japanese (or Settings says Circle), as REROLL
/// does; otherwise Cross/A confirms and Circle/B cancels.
///
/// Nothing else in the game reads Godot's ui_* actions (REROLL's input goes
/// through Compat/Rewired), so mapping them for the whole session is safe.
/// Mapped again each time the panel opens, as the pad or language may change.
public static partial class PadUi
{
    /// Whether Circle (the east button) confirms on Player 1's pad, also while the keyboard
    /// is in use: the first press on the pad is meant as its own buttons.
    public static bool CircleConfirms()
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        if (work == null || input == null) return false;
        // No pad yet: the normal Cross/A-confirm default.
        return SettingsControls.Pad(input) is { } pad && (pad.IconType == MyGame.InputStatus.IconType.PS4 || PadPrompts.SonyPad(0) != null) && PadPrompts.CircleConfirms(work.language);
    }

    public static void Map(bool circleConfirms)
    {
        circle = circleConfirms;
        if (Away) return;
        Set("ui_accept", Button(circleConfirms ? JoyButton.B : JoyButton.A));
        Set("ui_cancel", Button(circleConfirms ? JoyButton.A : JoyButton.B));
        Set("ui_up", Button(JoyButton.DpadUp), Motion(JoyAxis.LeftY, -1));
        Set("ui_down", Button(JoyButton.DpadDown), Motion(JoyAxis.LeftY, 1));
        Set("ui_left", Button(JoyButton.DpadLeft), Motion(JoyAxis.LeftX, -1));
        Set("ui_right", Button(JoyButton.DpadRight), Motion(JoyAxis.LeftX, 1));
    }

    /// What is written on the pad's button for a prompt of the guide, where the lower button confirms (setup).
    public static string ButtonName(string prompt, int device) => ButtonName(prompt, Input.GetJoyName(device), Input.GetJoyGuid(device));

    internal static string ButtonName(string prompt, string pad, string guid)
    {
        var names = Rewired.Joystick.IsSony(pad, guid) ? ("L1", "R1", "Cross", "Circle")
            : Rewired.Joystick.IsNintendo(pad, guid) ? ("L", "R", "B", "A") : ("LB", "RB", "A", "B");
        return prompt switch { "L1" => names.Item1, "R1" => names.Item2, "Enter" => names.Item3, "Cancel" => names.Item4, _ => null };
    }

    static bool circle;
    static readonly string[] actions = { "ui_accept", "ui_cancel", "ui_up", "ui_down", "ui_left", "ui_right" };

    /// Another app is in front, perhaps a game played with this pad. Godot hears pads there too, and the panel
    /// goes on while the game is stopped: the pad does nothing in it until the player is back.
    internal static bool Away { get; private set; }

    /// The player is back without a word from the system (BackgroundPause.Recheck).
    internal static void Back() => Leave(false);

    static void Leave(bool away)
    {
        if (away == Away) return;
        Away = away;
        if (away) foreach (var action in actions) Set(action); else Map(circle);
    }

    /// In every setup and Settings screen: told when the app goes to the back and comes to the front. As for the game
    /// (BackgroundPause), a window in the Dock is away too, and the window's own focus may be the only word of a return.
    internal sealed partial class Watch : Node
    {
        public override void _Notification(int what)
        {
            bool docked = what is (int)NotificationWMWindowFocusOut or (int)NotificationApplicationFocusIn && Platform.WindowService.Desktop is { Present: true, Minimized: true };
            if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut && docked)
                Leave(!BackgroundPause.RunsInBackground(LaunchArgs.Get()));
            // Command-Tab back to the app leaves its window in the Dock.
            else if (what == NotificationApplicationFocusIn && !docked || what == NotificationWMWindowFocusIn || what == NotificationExitTree) Leave(false);
        }
    }

    static InputEvent Button(JoyButton button) => new InputEventJoypadButton { ButtonIndex = button, Device = -1 };
    static InputEvent Motion(JoyAxis axis, float value) => new InputEventJoypadMotion { Axis = axis, AxisValue = value, Device = -1 };

    /// Replaces the action's pad events, keeping its keys.
    static void Set(string name, params InputEvent[] pad)
    {
        var action = EngineValues.Keep(name);
        if (!InputMap.HasAction(action)) return;
        var events = InputMap.ActionGetEvents(action);
        using var own = ((Godot.Collections.Array)events).Own();
        foreach (var existing in events)
            if (existing is InputEventJoypadButton or InputEventJoypadMotion) InputMap.ActionEraseEvent(action, existing);
        foreach (var e in pad) InputMap.ActionAddEvent(action, e);
    }
}
