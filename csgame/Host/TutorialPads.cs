using System;
using Godot;

namespace KatamariReroll.Host;

/// The tutorial controller picture follows the last joystick used, the way
/// REROLL switches between its keyboard and pad pictures. PC REROLL itself
/// shows the PS4 picture whenever any Sony pad is connected, and the Xbox one
/// for every other pad, although its data also ships the Switch release's
/// Pro Controller picture. Meta Quest Touch controllers get a drawn Touch pair
/// in REROLL's Joy-Con pair slot (TutorialQuestArt). Other button prompts keep
/// REROLL's own rule.
public static class TutorialPads
{
    public const int Xbox = 0, PlayStation = 1, JoyConPair = 2, SwitchPro = 4;
    static Rewired.Joystick last;
    static ulong polledFrame = ulong.MaxValue;

    /// The last joystick with input, or the first connected one before any input.
    public static Rewired.Joystick Active()
    {
        var frame = Engine.GetProcessFrames();
        if (frame == polledFrame) return last;
        polledFrame = frame;
        var player = Rewired.ReInput.players.GetPlayer("Player0");
        if (player == null) return last = null;
        Rewired.Joystick first = null;
        bool lastPresent = false;
        // Outside 2-player play every pad drives the Prince (PadSharing).
        var joysticks = Rewired.ReInput.SharePlayerOnePads?.Invoke() == true
            ? Rewired.ReInput.ConnectedJoysticks : player.controllers.Joysticks;
        foreach (var joystick in joysticks)
        {
            if (!joystick.isConnected) continue;
            first ??= joystick;
            if (HasInput(joystick)) last = joystick;
            lastPresent |= joystick == last;
        }
        if (!lastPresent) last = first;
        return last;
    }

    /// TutorialUI joystick slot for the active pad.
    public static int Slot(int fallback)
    {
        if (System.Environment.GetEnvironmentVariable("KATAMARI_TEST_SWITCHPRO") == "1") return SwitchPro;
        var joystick = Active();
        if (joystick == null) return fallback;
        if (joystick.isSwitchPro) return SwitchPro;
        if (IsQuestTouch() && TutorialQuestArt.Available) return JoyConPair;
        return joystick.name.IndexOf("DualShock", StringComparison.Ordinal) > 0 ? PlayStation : Xbox;
    }

    /// The Touch controllers' virtual pad is the pad in use.
    /// `KATAMARI_TEST_QUEST_TOUCH=1` forces it for the virtual-pad harness.
    public static bool IsQuestTouch() =>
        System.Environment.GetEnvironmentVariable("KATAMARI_TEST_QUEST_TOUCH") == "1"
        || Active()?.rawName?.Trim() == PadPrompts.QuestTouchName;

    static bool HasInput(Rewired.Joystick joystick)
    {
        for (var button = JoyButton.A; button <= JoyButton.Touchpad; button++)
            if (joystick.Button(button)) return true;
        for (var axis = JoyAxis.LeftX; axis <= JoyAxis.TriggerRight; axis++)
            if (Mathf.Abs(joystick.Axis(axis)) > .5f) return true;
        return false;
    }
}
