using System.Collections.Generic;
using Godot;
using Box = KatamariReroll.Host.KeyboardPicture.Box;
using Cap = KatamariReroll.Host.KeyboardPicture.Cap;
using KeyCode = UnityEngine.KeyCode;
using Place = KatamariReroll.Host.KeyboardPicture.Place;

namespace KatamariReroll.Host;

/// Where the keys of a keyboard are, what is on those that type nothing, and what Godot calls each of them.
internal static class KeyboardShapes
{
    /// A row of keys that grows to the right.
    sealed class Rows
    {
        internal readonly List<Cap> Caps = new();
        internal float X, Y, High = 1;

        internal void Key(float wide, string text, Key key, Place at = Place.Middle, KeyLocation side = KeyLocation.Unspecified)
        {
            Caps.Add(new(new(X, Y, wide, High), Text: text, At: at, Key: key, Side: side));
            X += wide;
        }

        internal void Left(float wide, string text, Key key) => Key(wide, text, key, side: KeyLocation.Left);
        internal void Right(float wide, string text, Key key) => Key(wide, text, key, side: KeyLocation.Right);

        /// Characters: Godot's Key has the number of the character a US keyboard has in the place.
        internal void Chars(string places, float wide = 1)
        {
            foreach (char place in places) { Caps.Add(new(new(X, Y, wide, High), place, Key: (Key)place)); X += wide; }
        }

        internal void Functions(int from, int to) { for (int i = from; i <= to; i++) Key(1, "F" + i, Godot.Key.F1 + (i - 1)); }

        internal void Next(float x = 0) { Y += High; High = 1; X = x; }
    }

    /// A compact Mac keyboard.
    internal static List<Cap> Mac(string shape, MacLegends legends)
    {
        bool iso = shape == "ISO ", jis = shape == "JIS ", words = legends == MacLegends.Words;
        // The words of the game's own key pictures, or what those show on a keyboard with symbols.
        string Name(KeyCode key, string symbol) => MacKeycaps.Word(key, legends) ?? symbol;
        string tab = Name(KeyCode.Tab, "⇥"), shift = Name(KeyCode.LeftShift, "⇧"), back = Name(KeyCode.Backspace, "⌫"), enter = Name(KeyCode.Return, "↩"),
            control = Name(KeyCode.LeftControl, "⌃"), option = Name(KeyCode.LeftAlt, "⌥"), command = words ? "command" : "⌘", lockCaps = words ? "caps lock" : "⇪";
        const KeyLocation left = KeyLocation.Left, right = KeyLocation.Right;

        // Nothing tells of the lock or Touch ID, of fn, or (Godot 4.8) of caps lock.
        var rows = new Rows { High = .72f };
        rows.Key(1.5f, "esc", Key.Escape, Place.Left);
        rows.Functions(1, 12);
        rows.Key(1, "lock", Key.None);
        rows.Next();
        if (jis) { rows.Chars("1", 1.5f); rows.Chars("234567890-=¥"); rows.Key(1, back, Key.Backspace); }
        else { rows.Chars((iso ? "§" : "`") + "1234567890-="); rows.Key(1.5f, back, Key.Backspace, Place.Right); }
        rows.Next();
        rows.Key(1.5f, tab, Key.Tab, Place.Left);
        rows.Chars("QWERTYUIOP[]");
        if (iso || jis) rows.Caps.Add(new(new(13.5f, rows.Y, 1, 1, 1, .25f), Text: enter, Key: Key.Enter));
        else rows.Chars("\\");
        rows.Next();
        rows.Key(1.75f, jis ? control : lockCaps, jis ? Key.Ctrl : Key.Capslock, Place.Left, jis ? left : KeyLocation.Unspecified);
        rows.Chars("ASDFGHJKL;'");
        if (iso || jis) rows.Chars("\\"); else rows.Key(1.75f, enter, Key.Enter, Place.Right);
        rows.Next();
        rows.Key(iso ? 1.25f : 2.25f, shift, Key.Shift, Place.Left, left);
        if (iso) rows.Chars("`");
        rows.Chars("ZXCVBNM,./");
        if (jis) rows.Chars("_");
        rows.Key(jis ? 1.25f : 2.25f, shift, Key.Shift, Place.Right, right);
        rows.Next();
        if (jis)
        {
            rows.Key(1, lockCaps, Key.Capslock); rows.Left(1, option, Key.Alt); rows.Left(1.25f, command, Key.Meta); rows.Key(1.25f, "英数", Key.JisEisu);
            rows.Key(3.5f, null, Key.Space);
            rows.Key(1.25f, "かな", Key.JisKana); rows.Right(1.25f, command, Key.Meta); rows.Key(1, "fn", Key.None);
        }
        else
        {
            rows.Key(1, "fn", Key.None); rows.Left(1, control, Key.Ctrl); rows.Left(1, option, Key.Alt); rows.Left(1.25f, command, Key.Meta);
            rows.Key(5, null, Key.Space);
            rows.Right(1.25f, command, Key.Meta); rows.Right(1, option, Key.Alt);
        }
        Arrows(rows, 11.5f, rows.Y, .5f);
        return rows.Caps;
    }

    /// A PC keyboard without a number pad: the function row, the main block, and the six keys and arrows beside it.
    /// `super`: what the key with a system's logo is called; no logo is drawn.
    internal static List<Cap> Pc(string shape, string super)
    {
        bool jis = shape == "JIS ", brazil = shape == "ABNT", iso = shape == "ISO " || brazil;
        var rows = new Rows();
        // On a Japanese keyboard Windows is said to tell of 半/全 and Caps Lock going down but not up (not tried),
        // so those don't light up. Godot has no name for "¥", "_" (a Brazilian one's too) and the three keys beside the space bar there.
        const float gap = .25f, side = 15 + gap;
        void Six(string one, Key first, string two, Key second, string three, Key third)
        {
            rows.X = side;
            rows.Key(1, one, first); rows.Key(1, two, second); rows.Key(1, three, third);
        }
        rows.Key(1, "Esc", Key.Escape);
        rows.X = 2; rows.Functions(1, 4);
        rows.X = 6.5f; rows.Functions(5, 8);
        rows.X = 11; rows.Functions(9, 12);
        Six("PrtSc", Key.Print, "ScrLk", Key.Scrolllock, "Pause", Key.Pause);
        rows.Next();
        rows.Y += gap;
        if (jis) rows.Key(1, "半/全", Key.None); else rows.Chars("`");
        rows.Chars("1234567890-=");
        if (jis) { rows.Chars("¥"); rows.Key(1, "Bksp", Key.Backspace); } else rows.Key(2, "Backspace", Key.Backspace, Place.Right);
        Six("Ins", Key.Insert, "Home", Key.Home, "PgUp", Key.Pageup);
        rows.Next();
        rows.Key(1.5f, "Tab", Key.Tab, Place.Left);
        rows.Chars("QWERTYUIOP[]");
        if (iso || jis) rows.Caps.Add(new(new(13.5f, rows.Y, 1.5f, 1, 1, .25f), Text: "Enter", Key: Key.Enter));
        else rows.Chars("\\", 1.5f);
        Six("Del", Key.Delete, "End", Key.End, "PgDn", Key.Pagedown);
        rows.Next();
        rows.Key(1.75f, "Caps Lock", jis ? Key.None : Key.Capslock, Place.Left);
        rows.Chars("ASDFGHJKL;'");
        if (iso || jis) rows.Chars("\\"); else rows.Key(2.25f, "Enter", Key.Enter, Place.Right);
        rows.Next();
        rows.Key(iso ? 1.25f : 2.25f, "Shift", Key.Shift, Place.Left, KeyLocation.Left);
        if (iso) rows.Chars("§");
        rows.Chars("ZXCVBNM,./");
        if (jis || brazil) rows.Chars("_");
        rows.Key(15 - rows.X, "Shift", Key.Shift, Place.Right, KeyLocation.Right);
        rows.Next();
        rows.Key(1.25f, "Ctrl", Key.Ctrl, Place.Left, KeyLocation.Left);
        if (jis)
        {
            rows.Left(1, super, Key.Meta); rows.Left(1.25f, "Alt", Key.Alt); rows.Key(1.25f, "無変換", Key.None);
            rows.Key(4.25f, null, Key.Space);
            rows.Key(1.25f, "変換", Key.None); rows.Key(1.25f, "かな", Key.None); rows.Right(1.25f, "Alt", Key.Alt); rows.Key(1, "Menu", Key.Menu);
        }
        else
        {
            rows.Left(1.25f, super, Key.Meta); rows.Left(1.25f, "Alt", Key.Alt);
            rows.Key(6.25f, null, Key.Space);
            // Keyboards of the European shape have third characters, and say so on this key.
            rows.Right(1.25f, iso ? "AltGr" : "Alt", Key.Alt); rows.Right(1.25f, super, Key.Meta); rows.Key(1.25f, "Menu", Key.Menu);
        }
        rows.Key(1.25f, "Ctrl", Key.Ctrl, Place.Right, KeyLocation.Right);
        Arrows(rows, side, rows.Y - 1, 1);
        return rows.Caps;
    }

    static void Arrows(Rows rows, float x, float y, float high)
    {
        void Arrow(float x, float y, string way, Key key) => rows.Caps.Add(new(new Box(x, y, 1, high), Text: way, Key: key));
        Arrow(x + 1, y, "up", Key.Up);
        Arrow(x, y + high, "left", Key.Left); Arrow(x + 1, y + high, "down", Key.Down); Arrow(x + 2, y + high, "right", Key.Right);
    }
}
