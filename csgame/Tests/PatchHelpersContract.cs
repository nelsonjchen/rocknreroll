using DefineEnum;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// The small rules that REROLL's edited lines call (csgame/patches): who may answer the pause button, the North
/// Star's X, and which confirm-button text and prompts are stale.
public partial class PatchHelpersContract : Node
{
    int passed, failed;
    void Check(bool ok, string what) { if (ok) passed++; else { failed++; GD.PrintErr("FAIL " + what); } }

    public override void _Ready()
    {
        var work = new UnityEngine.GameObject("work", false).AddComponent<GlobalWork>();
        foreach (var mode in new[] { GAMEINFO_MODE.GAMEINFO_MODE_1P, GAMEINFO_MODE.GAMEINFO_MODE_VS })
        for (int paused = 0; paused < 2; paused++)
        for (int entry = 0; entry < 2; entry++)
        for (int player = 0; player < 2; player++)
        {
            (work.u8GameInfoMode, work.u8Pause, work.u8PauseEntryPlayer) = (mode, paused, entry);
            bool refused = mode == GAMEINFO_MODE.GAMEINFO_MODE_VS && paused == 1 && entry != player;
            Check(EscPause.MayAnswer(work, player) == !refused, $"pause {mode} {paused} {entry} {player}");
            foreach (var type in new[] { GI_GAMETYPE.GI_GAMETYPE_A, GI_GAMETYPE.GI_GAMETYPE_E })
            {
                work.u8GameType = type;
                Check(!FinishPress.Asked(work), "no X, no question");
            }
        }
        foreach (var language in new[] { LANGUAGE.JAPANESE, LANGUAGE.ENGLISH })
        {
            string confirm = PadPrompts.CircleConfirms(language) ? "UI_SYS_177" : "UI_SYS_178";
            Check(PadPrompts.CircleConfirms(language) == (language == LANGUAGE.JAPANESE), $"{language}: the setting is Auto");
            Check(PadPrompts.ConfirmTextId("UI_SYS_177", language) == confirm && PadPrompts.ConfirmTextId("UI_SYS_178", language) == confirm, $"{language}: confirm text");
            Check(PadPrompts.ConfirmTextId("UI_SYS_153", language) == "UI_SYS_153", "an Xbox pad's text stays");
        }
        int shown = -1;
        Check(PadPrompts.Changed(ref shown, 0, LANGUAGE.ENGLISH) && shown == PadPrompts.StateThisFrame(0, LANGUAGE.ENGLISH), "a new state is reported and kept");
        Check(!PadPrompts.Changed(ref shown, 0, LANGUAGE.ENGLISH), "and only once");
        Check(PadPrompts.Changed(ref shown, 0, LANGUAGE.JAPANESE), "Circle confirms: stale again");
        Check(!PadPrompts.OfficialSiteShortcut, "Y never opens the site");
        GD.Print($"PatchHelpersContract {(failed == 0 ? "PASS" : "FAIL")} {passed}, {failed} failed");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }
}
