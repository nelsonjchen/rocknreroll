using System.Collections.Generic;
using DefineEnum;

namespace KatamariReroll.Host;

/// The King greets each cousin once a level, and says once that a royal present was found and should be kept. Rolled up
/// while he said something else, or during a size change, REROLL counted the line as said and it never came: in
/// Make a Star 1 a cousin stands beside a coin whose group has a line of its own. Here it waits until he is done.
///
/// Only these two: a remark about a thing long rolled past would come too late. Chef's choice only: Original REROLL, US
/// mode and PS2-faithful mode lose the line. No row in Settings.
public static class WaitingLine
{
    const int Breath = 30; // simulation ticks (a second) of quiet play before it
    static readonly List<int> comments = new();
    static int[] level; // REROLL's list of what was said, which each start makes anew
    static int quiet;

    static bool Enabled => RerollFixes.On && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    /// GlobalManager.sMessage, about to say what this thing's comment is: true when it waits instead.
    public static bool Keep(GlobalWork work, MsgSys talk, AttachableProp thing)
    {
        if (thing.u16MonoNameIdx is not (>= 1469 and <= 1472 or >= 1695 and <= 1717)) return false; // presents, cousins
        if (talk.gYm_MessageCheckJob() == 0 && talk.gYm_MessageCheckDisable() == 0) return false;
        if (work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_1P || work.u8SwPlayDemo != 0 || !Enabled) return false;
        if (level != work.u8SwPersonalMsgComplete) comments.Clear();
        level = work.u8SwPersonalMsgComplete;
        comments.Add(thing.s8MonoCommentNo);
        quiet = 0;
        return true;
    }

    /// PS2KatamariSimulation.DoTick.
    public static void Ticked(GlobalWork work)
    {
        if (comments.Count == 0) return;
        if (!Enabled || level != work.u8SwPersonalMsgComplete || work.u8GameMode != 0 || work.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY)
        {
            comments.Clear();
            return;
        }
        // The size change, the area change and the goal wait for the end of the King's talk: none of theirs is his to break into.
        var talk = work.manGame.sMsgSys;
        if (work.u8Pause != 0 || work.u8SwFreeze != 0 || work.u8SwMapChange != 0 || work.player[0].u8SwChange != 0
            || talk.gYm_MessageCheckJob() != 0 || talk.gYm_MessageCheckDisable() != 0 || talk.u8ReqCount != 0)
        {
            quiet = 0;
            return;
        }
        if (++quiet < Breath) return;
        quiet = 0;
        int comment = comments[0];
        comments.RemoveAt(0);
        talk.gYm_GameMsg_CatchMonoLocal(comment);
    }
}
