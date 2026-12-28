namespace KatamariReroll.Host;

/// REROLL shows a comet on the result screen when it beats the record on the clock, in whole seconds
/// (ResultController.Setup), but saves it when it beats the record at all, in thirtieths of a second
/// (GlobalManager.gYm_GameClearUpdate). Only a comet that is shown is given a name. So one that was faster by less than
/// the clock shows took the record's place without a word, under the name of the last comet shown since the game started,
/// or none; and without a name its card on the star chart (MeteorMaker) looks for a text that does not exist, and never opens.
///
/// Here the record is kept unless a new comet is shown, and a card saved without a name opens without one.
/// Chef's choice only: Original REROLL, US mode and PS2-faithful mode keep REROLL's behaviour. It has no row in Settings.
public static class CometRecord
{
    static bool Enabled => Platform.GameSettings.CometRecords
        && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    /// gYm_GameClearUpdate: whether a comet's time takes the place of the record. Both are thirtieths of a second.
    public static bool Beats(int record, int time) => Enabled ? record / 30 > time / 30 : record > time;

    /// MeteorMaker.StartMeteorParent: an earlier version saved this comet without a name.
    public static bool Unnamed(SI_MISSION mission) => mission.u8FallenStarName == 0 && Enabled;
}
