namespace KatamariReroll.Host;

/// The King's "first time" lines (first object, first knock, first water...). Only the first photo's line stops the
/// game, but REROLL starts it again when any of them is over, and takes the end of whatever line is up for that end. A
/// size change that came while such a line was up, or in the second after it had silenced the King, was let go of when
/// the King's size line ended: the ball rolled and the props rushed by during the fade and the look at the way through,
/// with the clock stopped. The size change starts the game again itself.
///
/// Chef's choice only: Original REROLL, US mode and PS2-faithful mode keep REROLL's behaviour. No row in Settings.
public static class FirstLine
{
    static bool Enabled => RerollFixes.On && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    /// MsgSys.sWatch_1stMsg: the freeze (GlobalWork.u8SwFreeze) once such a line is over.
    public static int FreezeAfter(int sizeChange, int freeze) => sizeChange != 0 && Enabled ? freeze : 0;
}
