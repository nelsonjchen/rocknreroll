using DefineEnum;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Esc pauses a mission from the keyboard and, on the pause screen, continues it
/// (Chef's choice; off in Original REROLL). REROLL pauses with Tab, which still
/// works, and Esc is its cancel key, which does nothing in ordinary play.
///
/// What an Esc press means is settled when the key goes down and stays until it is
/// let go. It is the pause key where REROLL's Tab would pause now and Esc is not
/// needed to leave a view (the Prince's look view with his camera, and his jump),
/// and on the pause screen itself with no question or settings page open. Anywhere
/// else it is REROLL's cancel, untouched. A press that is the pause key is hidden
/// from cancel for as long as it is held, so the press that continues the game
/// can't also end the look view under the pause, and one that closes a question
/// or a page can't also continue.
///
/// It reaches PauseMenu as a button of its own beside Start, not as Start, which
/// would also skip the King's line. PauseMenu still decides: no pause where REROLL
/// forbids it, and in a VS game only the player who paused can continue. The
/// keyboard is always Player 1's.
///
/// REROLL's keyboard setup never gives Esc or cancel to another key, but a saved
/// table can: Esc on any other action keeps that action and is not the pause key.
public static class EscPause
{
    /// The bit after REROLL's last button in a pad's button mask.
    const KeyMap Button = KeyMap.END;

    static bool down, taken, opens;

    /// Player 1's keyboard buttons, once a frame before every script (InputPadRewired).
    public static uint Filter(InputController input, uint keys)
    {
        bool held = U.Input.GetKey(U.KeyCode.Escape);
        if (held && !down) taken = U.Input.GetKeyDown(U.KeyCode.Escape) && Platform.GameSettings.EscPause && Free(input) && Means(Look(), out opens);
        down = held;
        return LookKeys.Filter(input, held && taken ? keys & ~(1u << (int)KeyMap.B) | 1u << (int)Button : keys);
    }

    /// PauseMenu, beside Start: this pad's Esc goes down as the pause key. Not when the
    /// pause has opened or closed since the key was pressed (Tab a frame before it).
    /// A pad that went in a player's hands pauses here too (LostPad).
    public static bool Pressed(InputPadBase pad, int paused) => pad.IsDown(Button) && opens == (paused == 0) || LostPad.Pauses(pad.ID, paused);

    /// PauseMenu: in a VS game only the player who paused can continue.
    public static bool MayAnswer(GlobalWork work, int player) =>
        work.u8Pause == 0 || work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_VS || work.u8PauseEntryPlayer == player;

    static bool Free(InputController input)
    {
        for (var key = KeyMap.A; key < KeyMap.END; key++)
            if (key != KeyMap.B && input.GetKeyboardMap(key) == U.KeyCode.Escape) return false;
        return true;
    }

    /// The game as the last frame left it. canPause: REROLL's pause screen would open now.
    /// top: the pause screen is Player 1's and shows no question or page.
    internal readonly record struct Scene(bool Paused, bool CanPause, bool View, bool Top);

    static bool Means(Scene scene, out bool opens)
    {
        opens = !scene.Paused;
        return scene.Paused ? scene.Top : scene.CanPause && !scene.View;
    }

    /// Contracts set it.
    internal static System.Func<Scene> Look = Now;

    static Scene Now()
    {
        var menu = SystemPause.PauseMenuNow();
        if (menu == null || SingletonMonoBehaviour<GlobalWork>.Instance is not { } work) return default;
        return new Scene(work.u8Pause != 0, SystemPause.PauseAllowedNow(work, menu), work.oujiViewMode[0] != 0,
            !menu.isActiveDialogReturn && work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY && work.u8SwPauseDisable == 0 && !OptionsPage.Active
            && (work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_VS || work.u8PauseEntryPlayer == 0));
    }
}
