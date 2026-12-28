using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// The shape and the legends of a PC keyboard, from what the player's key layout types.
public static class PcKeyLayout
{
    /// What each of KeyLegends.Places types alone and with Shift ("" for nothing). Japanese: the system says
    /// the keyboard is one.
    internal sealed record Typed(string[] Plain, string[] Shifted, bool Japanese = false);

    /// What the system answers, or null when it can't be known. The harness and contracts stand in for it.
    internal static Func<Typed> Source = Ask;

    /// For the test harness: a known layout in place of the system's, a character for each of KeyLegends.Places.
    public static void Pretend(string plain, string shifted, bool japanese)
    {
        var typed = Row(plain, shifted, japanese);
        Source = () => typed;
    }

    /// "·" is a key that types nothing.
    internal static Typed Row(string plain, string shifted, bool japanese = false)
    {
        static string[] Each(string row) => Array.ConvertAll(row.ToCharArray(), letter => letter == '·' ? "" : letter.ToString());
        return new(Each(plain), Each(shifted), japanese);
    }

    /// The keyboard sold with this layout: "ANSI", "ISO ", "JIS ", or "ABNT", the Brazilian one, which is ISO with
    /// one more key before the right Shift. No system says which it is, except a Japanese one, but the layout
    /// tells: on the US shape the key above Enter types "\" (US, Dvorak, Polish, Russian, Korean...), on the
    /// European one the same key is beside a tall Enter and types something else ("#" in the UK and Germany).
    internal static (string Shape, Dictionary<char, KeyLegend> Keys) Read(Typed typed)
    {
        var keys = new Dictionary<char, KeyLegend>();
        for (int i = 0; i < KeyLegends.Places.Length; i++) keys[KeyLegends.Places[i]] = KeyLegends.Of(typed.Plain[i], typed.Shifted[i]);
        bool latin = KeyLegends.HasLatin(keys);
        string shape = typed.Japanese ? "JIS " : !latin || keys['\\'].Main is "\\" or "" ? "ANSI" : keys['_'].Main != "" ? "ABNT" : "ISO ";
        keys = KeyLegends.Latin(keys, KeyLegends.Us());
        // This key types "\" on Windows; the yen sign is what is printed on it.
        if (typed.Japanese) keys['¥'] = new("|", "¥");
        return (shape, keys);
    }

    /// What is on the key Windows calls OEM_102: the one left of the bottom letters (not a British one, which is
    /// OEM_5, "\"), on a Japanese keyboard the one before the right Shift. Null when it types nothing.
    internal static string Extra(Typed typed)
    {
        int at = KeyLegends.Places.IndexOf(typed.Japanese ? '_' : '§');
        return KeyLegends.Of(typed.Plain[at], typed.Shifted[at]).Main is { Length: > 0 } main ? main : null;
    }

    static Typed Ask() => OperatingSystem.IsWindows() ? Windows() : Labels(place => DisplayServer.KeyboardGetLabelFromPhysical(place));

    /// Linux: Godot says only what a key types alone, and for an accent what a US keyboard has there. So only a
    /// US keyboard is known for sure, and one without Latin letters, which is shown as one.
    internal static Typed Labels(Func<Key, Key> label)
    {
        int same = 0, latin = 0;
        const int common = 47; // Places before the extra keys
        for (int i = 0; i < common; i++)
        {
            var place = (Key)KeyLegends.Places[i];
            var typed = label(place);
            if (typed == place) same++;
            if (place is >= Key.A and <= Key.Z && typed is >= Key.A and <= Key.Z) latin++;
        }
        return same == common || latin < 13 ? Row(KeyLegends.Places.ToLowerInvariant(), KeyLegends.Shifted) : null;
    }

    /// The scan codes of KeyLegends.Places.
    static readonly byte[] Codes =
    {
        0x29, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D,
        0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B, 0x2B,
        0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28,
        0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x56, 0x7D, 0x73,
    };

    static (nint Layout, int Type, Typed Typed) last;

    /// The layout of this thread, which owns the window: main thread only. Asked again only for another layout.
    static Typed Windows()
    {
        nint layout = GetKeyboardLayout(0);
        int type = GetKeyboardType(0);
        if (last.Typed != null && last.Layout == layout && last.Type == type) return last.Typed;
        var state = new byte[256];
        var text = new char[8];
        string Type(byte code)
        {
            const uint toKey = 3; // MAPVK_VSC_TO_VK_EX
            uint key = MapVirtualKeyExW(code, toKey, layout);
            // Without this flag the call would take part in the player's typing: it would use up or leave behind
            // an accent that waits for its letter. Windows 10 1607 has it, and .NET 10 needs that too.
            const uint leaveState = 1 << 2;
            int length = key == 0 ? 0 : ToUnicodeEx(key, code, state, text, text.Length, leaveState, layout);
            // Less than 0: an accent, which is in `text` by itself.
            string typed = length == 0 ? "" : new(text, 0, length < 0 ? 1 : Math.Min(length, text.Length));
            return typed == "" || char.IsControl(typed[0]) || char.GetUnicodeCategory(typed[0]) == System.Globalization.UnicodeCategory.NonSpacingMark ? "" : typed;
        }
        // An accent the player has just typed would be in every answer: ask again later.
        const byte space = 0x39;
        if (Type(space) != " ") return last.Typed;
        string[] All() => Array.ConvertAll(Codes, code => Type(code) is var typed && typed != "" && !char.IsWhiteSpace(typed[0]) ? typed : "");
        var plain = All();
        state[0x10] = state[0xA0] = 0x80; // VK_SHIFT and VK_LSHIFT are down
        const int japanese = 7;
        last = (layout, type, new(plain, All(), type == japanese));
        return last.Typed;
    }

    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern int GetKeyboardType(int flag);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyExW(uint code, uint map, nint layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint key, uint code, byte[] state, [Out] char[] text, int room, uint flags, nint layout);
}
