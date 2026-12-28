using System.Collections.Generic;

namespace KatamariReroll.Host;

/// What is printed on a key: what it types with Shift above what it types alone. A letter's Top is empty.
public readonly record struct KeyLegend(string Top, string Main);

/// The legends of a keyboard, by the character a US keyboard has in each place (Godot's Key has the same
/// number). "§" is the extra key of a European (ISO) keyboard beside the left Shift ("`" on a Mac, where the
/// two change places), "¥" and "_" those of a Japanese (JIS) one; "_" is also the one a Brazilian has.
internal static class KeyLegends
{
    internal const string Places = "`1234567890-=QWERTYUIOP[]\\ASDFGHJKL;'ZXCVBNM,./§¥_", Shifted = "~!@#$%^&*()_+QWERTYUIOP{}|ASDFGHJKL:\"ZXCVBNM<>?±|_";

    /// A US keyboard's own characters.
    internal static Dictionary<char, KeyLegend> Us()
    {
        var legends = new Dictionary<char, KeyLegend>();
        for (int i = 0; i < Places.Length; i++) legends[Places[i]] = Of(Places[i].ToString(), Shifted[i].ToString());
        return legends;
    }

    internal static KeyLegend Of(string plain, string shifted)
    {
        if (plain == "") return new("", "");
        // A letter's key has its capital alone, except where Shift types something else (a French "é" is under "2").
        if (shifted == "" || shifted == plain) return new("", plain);
        return char.IsLower(plain, 0) && char.IsUpper(shifted, 0) ? new("", shifted) : new(shifted, plain);
    }

    /// Whether the layout types Latin letters, so that its own characters can be shown.
    internal static bool HasLatin(Dictionary<char, KeyLegend> typed)
    {
        int latin = 0;
        for (char place = 'A'; place <= 'Z'; place++)
            if (typed.TryGetValue(place, out var letter) && letter.Main is { Length: 1 } text && text[0] is >= 'A' and <= 'Z') latin++;
        return latin >= 13;
    }

    /// A layout without Latin letters (Russian, Greek) has a US keyboard's: the game takes such a key for the US
    /// one in its place (NativeInputBackend), so its key pictures show those too. So has a key that types nothing.
    internal static Dictionary<char, KeyLegend> Latin(Dictionary<char, KeyLegend> typed, Dictionary<char, KeyLegend> us)
    {
        if (!HasLatin(typed)) return us;
        foreach (var (place, legend) in us) if (!typed.TryGetValue(place, out var own) || own.Main == "") typed[place] = legend;
        return typed;
    }
}
