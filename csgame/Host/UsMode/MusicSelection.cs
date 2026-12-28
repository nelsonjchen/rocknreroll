namespace KatamariReroll.Host.UsMode;

/// US PS2 song choices REROLL changed. Indices are SoundData.bgmName IDs
/// (BGM_M values).
public static class MusicSelection
{
    const int YouAreSmart = 14, WandaWanda = 20;

    /// The first-time tutorial-B level: the US and Korean PS2 discs play
    /// WANDA WANDA (ID 20); Japan and REROLL play You Are Smart (ID 14).
    /// REROLL ships the US master of WANDA WANDA, so no disc data is needed.
    public static int TutorialB(int reroll) =>
        reroll == YouAreSmart && Platform.GameSettings.UsTutorialSong ? WandaWanda : reroll;
}
