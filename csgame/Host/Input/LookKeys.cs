using System;
using DefineEnum;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// The look-around view with the player's own keys (Chef's choice; Original REROLL keeps its fault). REROLL reads
/// its default keys in that view, so a player who gave "look around" another key opened the view with it and could
/// not close it again. With look and jump swapped, the default key that does close it is the player's jump view,
/// which opened straight after.
///
/// Here the player's own look key closes the view as well, unless it is one that looks around there (W A S D).
/// A button that only the change of keys would press waits until its key is let go; directions don't,
/// so a held one still starts the katamari rolling.
///
/// It works on Player 1's button mask, before any script sees a press. The look button then stays held across both
/// changes of keys, and one press can't open and close the view.
public static class LookKeys
{
    const uint Look = 1u << (int)KeyMap.L1;
    const int LookView = 2;
    static readonly uint directions = Bits(KeyMap.Left, KeyMap.StickRightDown);
    static readonly uint looksAround = Bits(KeyMap.StickLeftLeft, KeyMap.StickLeftDown);

    // The keys change back within a frame or two of the view's end.
    const int After = 10;

    static int watching;
    static uint last, held, waiting;
    static U.KeyCode[] defaults;

    static uint Bits(KeyMap from, KeyMap to)
    {
        uint bits = 0;
        for (var key = from; key <= to; key++) bits |= 1u << (int)key;
        return bits;
    }

    /// Player 1's keyboard buttons, once a frame before every script.
    public static uint Filter(InputController input, uint keys)
    {
        var (view, closes) = Scene();
        bool opened = view && watching == 0;
        watching = view ? After : Math.Max(0, watching - 1);
        if (watching == 0 && waiting == 0 || !RerollFixes.On) { watching = 0; waiting = 0; return last = keys; }

        bool game = OptionsPage.ReadsGameKeys(input);
        uint own = Read(input, InputController.eKeyboradInputType.Game), rerolls = Read(input, InputController.eKeyboradInputType.Default);
        input.KeyboradInputType = game ? InputController.eKeyboradInputType.Game : InputController.eKeyboradInputType.Default;
        if (closes && !game && (own & Look) != 0) keys = OwnLook(input, keys);

        // New in the mask, but held before: the keys changed, not the player's fingers.
        waiting = (waiting | (opened ? ~0u : held) & ~last & ~directions) & keys;
        held = own | rerolls;
        return last = keys & ~waiting;
    }

    static uint Read(InputController input, InputController.eKeyboradInputType set)
    {
        input.KeyboradInputType = set;
        return input.GetKeyboardInput();
    }

    /// The player's look key is the look button here. What else it is among the default keys gives way, unless
    /// it looks around.
    static uint OwnLook(InputController input, uint keys)
    {
        uint was = Default(input);
        return (was & looksAround) != 0 ? keys : keys & ~was | Look;
    }

    /// The button that the player's look key is among the default keys.
    static uint Default(InputController input)
    {
        defaults ??= OptionsPage.Field<U.KeyCode[]>(input, "KeyMapKeybordDefault");
        int other = Array.IndexOf(defaults, input.GetKeyboardMap(KeyMap.L1));
        return other < 0 ? 0 : 1u << other;
    }

    /// Whether the player's look key closes the view as well as opening it. In Original REROLL only its own does.
    public static bool Closes(InputController input) => RerollFixes.On ? (Default(input) & looksAround) == 0 : Default(input) == Look;

    /// View: Player 1 looks around. Closes: the look button would close it now.
    static (bool View, bool Closes) Scene()
    {
        if (SingletonMonoBehaviour<GlobalWork>.Instance is not { } work || work.oujiViewMode[0] != LookView) return default;
        // The view mode outlives the mission: after its time ran out in the view, the menus still find it here.
        // The first tutorial, replayed from the bird, ends in play as well: there only its GameManager has gone.
        if (work.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY || work.manGame == null) return default;
        // His camera has the look button for its photos.
        return (true, work.u8Pause == 0 && work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_1P && !work.isOujiCameraShowing);
    }
}
