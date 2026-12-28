namespace KatamariReroll.Host;

/// The King's message system keeps a press of Start (MsgSys.isKeySkip) until somebody asks for it. In play nobody asks
/// until his next size-change talk, and that talk does not drop an old press as his other talks do
/// (gYm_MessageRequest). So a second Start as the opening talk faded out, or the pause screen opened over one of his lines,
/// took his next size-change talk away as soon as he appeared, and with it the shot of the way into the next area and
/// his "There's a way through here.".
///
/// His other talks drop the old presses, but then take their first step at once and read the pad again: at the result,
/// the press that ended one comment was kept for the next one too, and took it away as soon as it was written.
///
/// Here both begin without old presses; Start during a talk still skips it. Chef's choice only: Original
/// REROLL, US mode and PS2-faithful mode keep REROLL's behaviour. It has no row in Settings.
public static class TalkPresses
{
    /// MsgSys.sRequest_AreaChange, before the talks at a size change and at the goal size; gYm_MessageRequest, after the
    /// first step of a talk asked for there.
    public static void Forget(MsgSys talk)
    {
        if (Platform.GameSettings.FreshTalkPresses && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay) talk._KEY_SKIP();
    }
}
