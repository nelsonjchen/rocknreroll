using System;
using System.Reflection;
using DefineEnum;
using MyGame;
using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// REROLL gives each connected pad its own player, so in single-player only
/// the first pad drives the Prince. Outside 2-player play every connected pad
/// drives Player 1, so whichever pad is picked up works. The VS cousin-select
/// screen (UIKinoko) and VS games keep REROLL's one-pad-per-player input.
public static class PadSharing
{
    static UIKinoko versusSelect;
    // UIKinoko stays enabled after the player leaves the Mushroom; only its
    // canvas hides. Its visibility, not the component's, marks the screen open.
    static UnityEngine.GameObject versusCanvas;
    static readonly FieldInfo canvasField = typeof(UIKinoko).GetField("_canvas", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo loadingField = typeof(UIKinoko).GetField("_loadingVSMission", BindingFlags.Instance | BindingFlags.NonPublic);

    public static void Install()
    {
        Rewired.ReInput.SharePlayerOnePads = Active;
        Rewired.ReInput.TwoPlayers = TwoPlayers;
        Rewired.ReInput.PlayerOneOnKeyboard = PlayerOneOnKeyboard;
        Rewired.ReInput.Selecting = () => VersusSelectOpen;
        Rewired.ReInput.LendPad = LendPad;
    }

    public static bool UsesSharedQuickTurn(InputPadBase pad) =>
        pad is InputPadRewired && pad.ID == 0 && !OperatingSystem.IsAndroid() && Active();

    public static bool QuickTurnHeld(InputPadRewired pad, Rewired.Player player, uint buttons, uint keyboard)
    {
        const uint left = 1u << (int)KeyMap.L3;
        const uint right = 1u << (int)KeyMap.R3;
        const uint chord = left | right;
        if (((buttons | keyboard) & chord) != chord || !UsesSharedQuickTurn(pad)) return false;
        // The original player could combine keyboard input with its assigned
        // pad. Test that combination separately for each shared controller.
        return (keyboard & chord) == chord
            || player?.HasStickClickChord((keyboard & left) != 0, (keyboard & right) != 0) == true;
    }

    public static void BufferQuickTurnPress(InputPadBase pad, ref bool left, ref bool right)
    {
        if (!pad.IsSharedQuickTurnDownPF) return;
        bool rightPressed = pad.IsDownPF(KeyMap.R3);
        // Preserve single edges for a staggered press. If other shared pads
        // already held both actions, the verified chord still needs an edge.
        left |= pad.IsDownPF(KeyMap.L3) || !rightPressed;
        right |= rightPressed;
    }

    /// UIKinoko.Show: the first time and on every return to the Mushroom.
    public static void VersusSelectOpened(UIKinoko screen)
    {
        versusSelect = screen;
        versusCanvas = (canvasField?.GetValue(screen) as UnityEngine.Component)?.gameObject;
        Rewired.ReInput.ShareOutPads();
    }

    /// On the Mushroom, Player 1 has no pad and is not using the keyboard, and Player 2's pad is the one left
    /// (Player 1's was unplugged or ran out). Sharing ends there, so nobody could act for Player 1. While
    /// the keyboard is in use it is Player 1's, and Player 2's pad is only Player 2's, as in REROLL. With sharing
    /// off, only for the pad that Player 1 also uses away from here (ReInput.GuestPad): they came with it.
    public static bool PlayerOneAway(InputController input) =>
        input.Pad(0) is InputPadRewired pad && pad.ConnectCount == 0 && !pad.PortKeyboardActive
            && (Platform.GameSettings.PadSharing || Rewired.ReInput.GuestPad) && VersusSelectOpen && input.Pad(1).ConnectCount > 0;

    /// The pad that travels between the planets (StartsMover.UpdateStarKind) and works the Mushroom's rules
    /// page (UIKinoko): Player 1's, or the only one left. Player 1's cousin is let go instead, as REROLL
    /// does for Player 2's (KinokoItokoSelector).
    public static InputPadBase PlanetPad(InputController input) => PlayerOneAway(input) ? input.Pad(1) : input.Pad(0);

    /// The prompts REROLL shows for a Player 1 without a pad: keyboard keys, or the buttons of the pad that
    /// is left on the Mushroom, whose L1/R1, X and Y work there (PlanetPad).
    public static IconType PadlessIcons() =>
        SingletonMonoBehaviour<InputController>.Instance is { } input && PlayerOneAway(input) ? input.Pad(1).IconType : IconType.Keybord;

    internal static bool VersusSelectOpen =>
        versusSelect != null && versusSelect.isActiveAndEnabled && (versusCanvas == null || versusCanvas.activeInHierarchy);

    /// The cousin select, until its "Begin?" is answered with Yes: it stays open behind the black while the first
    /// round loads, but lets no cousin go any more.
    internal static bool VersusSelectChoosing => VersusSelectOpen && loadingField?.GetValue(versusSelect) is not true;

    static bool Active()
    {
        return Platform.GameSettings.PadSharing && !TwoPlayers();
    }

    static bool TwoPlayers()
    {
        if (VersusSelectOpen) return true;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        return global != null && global.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS;
    }

    /// Only the winner can answer Retry after a VS game (GameManager, MsgSys). When the winner's pad has gone,
    /// the other player's answers for them until it is back; otherwise the game waits for a pad that may be
    /// flat. Not for a Player 1 on the keyboard. Also with pad sharing off where a lost pad pauses the game (LostPad):
    /// the other player went on without it, and the result would hold them. Else REROLL's.
    static bool LendPad(int player) =>
        (Platform.GameSettings.PadSharing || PadFixes.On) && !VersusSelectOpen && !(player == 0 && PlayerOneOnKeyboard())
        && SingletonMonoBehaviour<GlobalWork>.Instance is { } work && work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS
        && work.manGame != null && work.manGame.u8VSWinner == player;

    /// Player 1's keyboard answers too, when it is Player 2 who won and has no pad.
    public static bool LendsKeyboard(int player) =>
        player == 1 && !Rewired.ReInput.players.GetPlayer(1).controllers.HasOwnPad && LendPad(1);

    // REROLL's Define.ON, as a literal so the names-only stub needn't carry Define's constants.
    const int DefineOn = 1;

    // The player whose VS pause the other is looking after, or -1.
    static int pausedFor = -1;

    /// The VS pause that is open is this player's, also while the other looks after it.
    internal static bool PauseIsFor(int player) =>
        (pausedFor >= 0 ? pausedFor : SingletonMonoBehaviour<GlobalWork>.Instance.u8PauseEntryPlayer) == player;

    /// Only the player who paused a VS game can resume or quit (PauseMenu). While their pad is gone the pause
    /// is the other player's; it goes back when the pad does. Also with pad sharing off
    /// where a lost pad pauses the game (LostPad), or that pause would hold the other player. Else it stays REROLL's.
    public static void LookAfterPause(GlobalWork work, InputController input)
    {
        if (work.u8Pause != DefineOn || work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_VS) { pausedFor = -1; return; }
        int owner = pausedFor >= 0 ? pausedFor : work.u8PauseEntryPlayer;
        bool away = (Platform.GameSettings.PadSharing || PadFixes.On) && Away(owner) && !Away(1 - owner);
        int now = away ? 1 - owner : owner;
        pausedFor = away ? owner : -1;
        if (now == work.u8PauseEntryPlayer) return;
        work.manHUD.objVSPausePrinceOn[work.u8PauseEntryPlayer].SetActive(false);
        work.manHUD.objVSPausePrinceOff[work.u8PauseEntryPlayer].SetActive(false);
        work.u8PauseEntryPlayer = now;
        // The Charge and Lock on pictures, which REROLL sets once, when the pause opens.
        if (work.manHUD.objVSPause.GetComponent<PlayerOnOff>() is { } pictures) pictures.Setup(now);

        bool Away(int player) => input.Pad(player).ConnectCount == 0 && !(player == 0 && PlayerOneOnKeyboard());
    }

    static bool PlayerOneOnKeyboard() =>
        SingletonMonoBehaviour<InputController>.Instance is { } input && input.Pad(0) is InputPadRewired { PortKeyboardActive: true };
}
