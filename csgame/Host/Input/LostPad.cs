using Rewired;

namespace KatamariReroll.Host;

/// A pad that runs flat or is switched off in a player's hands opens REROLL's pause screen (Chef's choice).
/// REROLL has the calls for it (InputController's ChangeControllerAction and ShowControllerSupport), but the PC
/// game never fills them in, and the clock ran on while the player looked for a cable.
///
/// Only the pad the player used last counts, and not while Player 1 plays on the keyboard. PauseMenu takes it as
/// that player's pause (EscPause.Pressed), so REROLL decides when pausing is allowed: the pause waits for that,
/// and is dropped once the player has a pad in hand again or takes up the keyboard. In a VS game the other player
/// can go on without them (PadSharing.LookAfterPause), and is asked once: their own pause, or one for their own
/// lost pad, is no answer for the other's, nor is the next round. Not on Android, where the touch screen takes over.
public static class LostPad
{
    // What was there when the pad went: the mission's PauseMenu (none while a VS round loads), whether it was a VS
    // game, whose next round has another PauseMenu, the next pad's number, and the pad's last use.
    readonly record struct Loss(PauseMenu Mission, bool Two, int NextId, ulong Used);
    static readonly Loss?[] losses = new Loss?[2];

    /// ReInput.Disconnect: `pad` goes, and is still on its players' lists.
    internal static void Going(Joystick pad)
    {
        if (System.OperatingSystem.IsAndroid() || !PadFixes.On) return;
        bool two = ReInput.TwoPlayers?.Invoke() == true;
        var mission = SystemPause.PauseMenuNow();
        if (mission == null && (!two || PadSharing.VersusSelectChoosing)) return;
        for (int player = 0; player < (two ? 2 : 1); player++)
        {
            var holder = ReInput.players.GetPlayer(player);
            // A pad lent for the result is not theirs to lose (PadSharing.LendPad).
            if (!OnKeyboard(player) && (!two || holder.controllers.HasOwnPad) && holder.InHand(pad)) losses[player] = new Loss(mission, two, ReInput.NextJoystickId, pad.used);
        }
    }

    /// PauseMenu, for each player where a press of Start would pause: whether this player's pad has gone.
    internal static bool Pauses(int player, int paused)
    {
        if ((uint)player >= losses.Length || losses[player] is not { } loss) return false;
        bool two = loss.Two && ReInput.TwoPlayers?.Invoke() == true;
        bool answered = paused != 0 && (!two || PadSharing.PauseIsFor(player));
        if (!answered && !OnKeyboard(player) && (two || loss.Mission == SystemPause.PauseMenuNow())
            && !ReInput.players.GetPlayer(player).HasPadSince(loss.NextId, loss.Used)) return paused == 0;
        losses[player] = null;
        return false;
    }

    static bool OnKeyboard(int player) => player == 0 && ReInput.PlayerOneOnKeyboard?.Invoke() == true;
}
