namespace KatamariReroll.Host;

/// The pause's "return to the Prince's planet", Yes, from a level that goes straight there. REROLL's planet came in the
/// next frame. Ours may still have to be built, with the pause already lifted behind the black: the clock ran on
/// with its countdown, the stick rolled the katamari, and the time could even run out.
public static class PauseLeave
{
    /// PauseMenu.GoToOujiStar. The level stops as it does for Retry and at the end of a 2-player match (GameManager.gNp_DllExit).
    public static void ToPlanet(GlobalWork work, UnityEngine.SceneManagement.Scene level)
    {
        work.u8SwSubTaskClr = 1;
        Data.DumpSceneSource.LoadHomePlanet(level);
    }
}
