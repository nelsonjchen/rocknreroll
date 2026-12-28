using System;
using System.Collections.Generic;
using UnityEngine;

namespace KatamariReroll.Host;

/// Mac keyboards call the key PC REROLL names "Enter" the return key. These are
/// REROLL's own two texts for it, the title screen's "Press Enter Key" and the
/// key's bare name, as Apple says them (Italian says Invio, as PC REROLL does). The
/// numeric keypad's key is "enter" on a Mac too, and stays.
///
/// A keyboard with words on its keys (MacKeyboard) has English ones, whatever the
/// game's language: there the texts say the word on the key.
public static class MacKeyNames
{
    // Japanese, English, French, German, Italian, Spanish, as TEXT_DATA orders them.
    static readonly Dictionary<string, (string[] Named, string[] Printed)> texts = new()
    {
        ["UI_SYS_245"] = (new[] { "PRESS RETURN KEY", "Press Return Key", "Appuyer sur la touche Retour", "Return drücken", "Premi Invio", "Pulsa la tecla Retorno" },
            new[] { "PRESS RETURN KEY", "Press Return Key", "Appuyer sur la touche Return", "Return drücken", "Premi Return", "Pulsa la tecla Return" }),
        ["UI_SYS_195"] = (new[] { "Return", "Return", "Retour", "Return", "Invio", "Retorno" }, new[] { "Return", "Return", "Return", "Return", "Return", "Return" }),
    };

    static List<Entity_king_text.Param> loaded;

    /// Called once, when REROLL's text table loads.
    public static void Apply(List<Entity_king_text.Param> table)
    {
        if (!OperatingSystem.IsMacOS()) return;
        loaded = table;
        Rename(table, MacKeyboard.Legends);
    }

    /// Another kind of keyboard.
    internal static void Refresh()
    {
        if (loaded != null) Rename(loaded, MacKeyboard.Legends);
    }

    public static void Rename(List<Entity_king_text.Param> table, MacLegends legends)
    {
        foreach (var row in table)
        {
            if (row?.TEXT_ID == null || row.TEXT_DATA == null || !texts.TryGetValue(row.TEXT_ID, out var both)) continue;
            var names = legends == MacLegends.Words ? both.Printed : both.Named;
            for (int i = 0; i < names.Length && i < row.TEXT_DATA.Count; i++) row.TEXT_DATA[i] = names[i];
        }
    }

    // The same languages, for the keys a Mac names differently. The numeric keypad's Enter stays.
    static readonly string[]
        Return = { "Return", "Return", "Retour", "Return", "Invio", "Retorno" },
        Control = { "Control", "Control", "Contrôle", "Control", "Control", "Control" },
        Option = { "Option", "Option", "Option", "Option", "Opzione", "Opción" },
        Delete = { "Delete", "Delete", "Supprimer", "Rückschritt", "Elimina", "Eliminar" },
        ForwardDelete = { "Forward Delete", "Forward Delete", "Suppression avant", "Entfernen", "Elimina avanti", "Suprimir" };

    /// The name REROLL writes for a key inside its messages ("Ctrl", "BS", or "LeftAlt" for a key it has no name for).
    public static string KeyName(KeyCode key, string rerollName) =>
        key == KeyCode.Pipe ? Sign(MacKeycaps.Printed(key))
        : MacKeycaps.Accented(key) is { } letter ? Sign(letter)
        : OperatingSystem.IsMacOS() ? KeyName(key, rerollName, SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? (int)SingletonMonoBehaviour<GlobalWork>.Instance.language : 1, MacKeyboard.Legends) : rerollName;

    /// A sign's name ("Less" for "<"), as REROLL calls the others: in the King's messages "#", "+" and the like are commands.
    static string Sign(string print) => print is [var sign and < (char)127] && !char.IsAsciiLetterOrDigit(sign) ? ((KeyCode)sign).ToString() : print;

    internal static string KeyName(KeyCode key, string rerollName, int language, MacLegends legends)
    {
        // The word on the key, with a capital as in REROLL's other names.
        if (MacKeycaps.Word(key, legends) is { } word) return char.ToUpperInvariant(word[0]) + word[1..];
        if (legends == MacLegends.Words) language = 1;
        var names = key switch
        {
            KeyCode.Return => Return,
            KeyCode.LeftControl or KeyCode.RightControl => Control,
            KeyCode.LeftAlt or KeyCode.RightAlt => Option,
            KeyCode.Backspace => Delete,
            KeyCode.Delete => ForwardDelete,
            _ => null,
        };
        return names == null ? rerollName : names[language is >= 0 and < 6 ? language : 1];
    }
}
