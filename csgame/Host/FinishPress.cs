using DefineEnum;
using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// The North Star's X ("this size is right"), read in the player's 60 Hz steps
/// (see StepPress). REROLL's two-frame window is too short above 120 fps.
internal static class FinishPress
{
    static readonly StepPress press = new();

    public static bool Down => press.Down;

    /// X was pressed while the player rolls the North Star.
    public static bool Asked(GlobalWork work) => Down && work.u8GameType == GI_GAMETYPE.GI_GAMETYPE_E
        && work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_VS && work.u8Pause == 0;

    public static void Poll(GlobalWork work, bool steps)
    {
        if (work.u8GameType != GI_GAMETYPE.GI_GAMETYPE_E) return;
        // The question stops time, so no step would see the second frame of the press that
        // opened it: kept, it asked again as soon as the player had answered. REROLL's
        // window closes unread there. Until the question is put away the steps read nothing.
        bool asking = work.player[0] != null && work.player[0].gYm_GameClearCheckApplyE();
        press.Poll(steps && !asking, UnityEngine.Time.deltaTime > 0f
            && SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad().IsDownPF(KeyMap.X));
    }
}
