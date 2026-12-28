using System;
using System.Collections.Generic;
using System.Linq;
using KatamariReroll.Platform;
using U = UnityEngine;
using Layout = MyGame.InputController.eKeyboardLayout;

namespace KatamariReroll.Host;

/// The keys a player chose on REROLL's Key Assignment screen (Setting/input.setting).
///
/// REROLL saves each as the key a US keyboard has for it ("Z" for the W of an AZERTY one), so the file
/// means other keys once the game takes the keyboard for another kind. Until December 2026 the port went by
/// the layout's language: Canadian and Swiss French played as AZERTY, Belgian Dutch as QWERTY. A file from
/// then is read as it was meant, so the player's keys stay; one without any choice gets the right defaults.
/// REROLL on a PC always went by the layout itself, as we do now: its file is read as it is.
public static class KeyChoices
{
    const string ByKeys = "layoutByKeys";
    /// UserDataStore_MCGame's own key: every build of the port since November 2026 writes it, and REROLL never does.
    const string OurPads = "RocknReroll_v1_ControllerAssignments";
    static bool asBefore;
    /// Contracts stand in for the system.
    internal static Func<string> LanguageBefore = Win32Window.LayoutByLanguage;

    /// InputController.CheckKeyCode: the key whose lock counts. REROLL locks the keys of its fixed buttons by the names
    /// they have on a US keyboard. On a German one the fixed button is Z, and Y is L2's own key: REROLL refused Y, and
    /// Z took the fixed button's place without a word.
    public static U.KeyCode Locked(U.KeyCode key, Layout layout) => !RerollFixes.On || layout != Layout.QWERTZ ? key : key switch
    {
        U.KeyCode.Y => U.KeyCode.Z,
        U.KeyCode.Z => U.KeyCode.Y,
        _ => key,
    };

    /// InputController.ChangeKeyCode_KeyboardType and SetKeyboardMap: a French keyboard's M. REROLL plays the kept "M" as
    /// the comma there and keeps the comma as "M", but had nothing to keep M as: M chosen became the comma. It is kept as
    /// "Comma", which REROLL never writes on such a keyboard.
    public static bool IsFrenchM(U.KeyCode kept, Layout layout) => kept == U.KeyCode.Comma && layout == Layout.AZERTY && RerollFixes.On;
    public static U.KeyCode Kept(U.KeyCode key, Layout layout) => key == U.KeyCode.M && IsFrenchM(U.KeyCode.Comma, layout) ? U.KeyCode.Comma : key;

    /// InputController.SaveSetting: says in the file which way the keyboard was told.
    public static void Saving(Dictionary<string, string> file) { if (!asBefore) file[ByKeys] = "1"; }

    /// The Key Assignment screen: whether the keyboard is judged again. REROLL did it once, at the start. After a change of
    /// layout in the game, a key chosen here was kept as the old layout's, and was another one from the next start on.
    public static bool JudgeAgain => RerollFixes.On && !asBefore;

    /// InputController.LoadSetting, with the file's keys.
    public static void Loaded(Dictionary<string, string> file, U.KeyCode[] keys, U.KeyCode[] defaults, Dictionary<U.KeyCode, U.KeyCode[]> swaps, ref Layout layout)
    {
        asBefore = false;
        if (file.ContainsKey(ByKeys) || !file["rewired"].Contains(OurPads) || keys.SequenceEqual(defaults)) return;
        var before = LanguageBefore() switch { "fr" => Layout.AZERTY, "de" => Layout.QWERTZ, _ => Layout.QWERTY };
        if (before == layout) return;
        var (now, meant) = (layout, new U.KeyCode[keys.Length]);
        U.KeyCode Key(U.KeyCode saved, Layout on) => swaps.TryGetValue(saved, out var key) ? key[(int)on] : saved;
        for (int i = 0; i < keys.Length; i++)
        {
            var key = Key(keys[i], before);
            meant[i] = swaps.Where(swap => swap.Value[(int)now] == key).Select(swap => swap.Key).DefaultIfEmpty(key).First();
            // REROLL has no way to save AZERTY's M, and here a file from then is read as REROLL would: such a player goes on as before.
            if (Key(meant[i], now) != key) { asBefore = true; layout = before; return; }
        }
        meant.CopyTo(keys, 0);
    }
}
