using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using KeyCode = UnityEngine.KeyCode;
using Picture = UnityEngine.Texture2D;

namespace KatamariReroll.Tests;

/// Keys on a Mac: which keyboard it is (MacKeyboard, through its seam), their pictures (MacKeycaps) on
/// stand-in caps drawn here, Command shortcuts and keyboard layouts (NativeInputBackend, Win32Window).
/// No game data.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/mac_keys_contract.tscn
public partial class MacKeysContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override void _Ready()
    {
        var (mac, keyboard, layout) = (NativeInputBackend.Mac, MacKeyboard.Type, MacKeyLayout.Layout);
        try
        {
            Shortcuts();
            Layouts();
            AltGr();
            if (OperatingSystem.IsMacOS()) Pictured();
            else GD.Print("  not a Mac: its key layouts not asked");
            Keyboards();
            if (OperatingSystem.IsMacOS()) Pictures();
            else GD.Print("  no Mac fonts here: pictures not drawn");
            GD.Print($"mac-keys-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("mac-keys-contract: FAIL " + e); GetTree().Quit(1); return; }
        finally { (NativeInputBackend.Mac, MacKeyboard.Type, MacKeyLayout.Layout) = (mac, keyboard, layout); }
        GetTree().Quit();
    }

    static void Send(NativeInputBackend input, Key key, bool pressed, bool command = false, bool echo = false, Key place = Key.None, KeyLocation side = KeyLocation.Unspecified, Key label = Key.None)
    {
        using var e = new InputEventKey { Keycode = key, PhysicalKeycode = place == Key.None ? key : place, Pressed = pressed, MetaPressed = command, Echo = echo, Location = side, KeyLabel = label };
        input.HandleEvent(e, 720);
    }

    void Shortcuts()
    {
        NativeInputBackend.Mac = true;
        var input = new NativeInputBackend();
        Send(input, Key.Meta, true, side: KeyLocation.Left);
        foreach (var key in new[] { Key.W, Key.Comma, Key.Q, Key.H, Key.M, Key.Shift, Key.Key4, Key.Tab, Key.Ctrl, Key.F })
        {
            input.EndFrame();
            Send(input, key, true, command: true);
            Send(input, key, true, command: true, echo: true);
            Check(!input.GetKey(NativeInputBackend.MapKey(key, KeyLocation.Unspecified)) && !input.anyKeyDown, $"Command-{key} is not a game key");
        }
        Send(input, Key.Meta, false, side: KeyLocation.Left);
        Send(input, Key.W, true, echo: true);
        Check(!input.GetKey(KeyCode.W), "nor when Command is let go first and the key repeats");
        Send(input, Key.W, false);
        Send(input, Key.W, true);
        Check(input.GetKey(KeyCode.W) && input.GetKeyDown(KeyCode.W), "pressed again without Command it is");
        Send(input, Key.Meta, true, side: KeyLocation.Left);
        Check(input.GetKey(KeyCode.W), "a key held before Command stays held");
        input.EndFrame();
        Send(input, Key.W, false, command: true);
        Check(!input.GetKey(KeyCode.W), "and is let go under Command");
        Send(input, Key.S, true);
        input.ReleaseAll();
        Check(!input.anyKey, "losing focus lets go of everything (Command-Tab)");
        Send(input, Key.Meta, false, side: KeyLocation.Left); Send(input, Key.S, false);
        Check(!input.anyKey, "late releases change nothing");

        NativeInputBackend.Mac = false;
        input = new NativeInputBackend();
        Send(input, Key.W, true, command: true);
        Check(input.GetKey(KeyCode.W), "PC: the Windows key changes nothing, as before");
        Send(input, Key.W, false, command: true);
        Check(!input.anyKey, "PC: released, as before");

        // Num Lock on: while a Shift is down, Windows calls the number pad's 1 End.
        input = new NativeInputBackend();
        Send(input, Key.Kp1, true);
        Send(input, Key.Shift, true, side: KeyLocation.Left);
        input.EndFrame();
        Send(input, Key.End, true, echo: true, place: Key.Kp1);
        Check(input.GetKey(KeyCode.Keypad1) && !input.GetKey(KeyCode.End) && !input.anyKeyDown, "PC: the number pad's 1, held into Shift, is still 1 when it repeats");
        Send(input, Key.End, false, place: Key.Kp1);
        Check(!input.GetKey(KeyCode.Keypad1) && input.GetKeyUp(KeyCode.Keypad1), "PC: and is let go");
        Send(input, Key.End, true, place: Key.Kp1);
        Check(input.GetKey(KeyCode.End), "PC: pressed under Shift it is End, as Windows says");
        Send(input, Key.Kp1, false);
        Send(input, Key.Shift, false, side: KeyLocation.Left);
        Check(!input.anyKey, "PC: and is let go after Shift");
        // The same without the word "repeat".
        Send(input, Key.Kp1, true); input.EndFrame();
        Send(input, Key.End, true, place: Key.Kp1);
        Check(!input.GetKey(KeyCode.Keypad1) && input.GetKey(KeyCode.End), "PC: one key is never two at once");
        Send(input, Key.End, false, place: Key.Kp1);
        Check(input.GetKeyUp(KeyCode.End) && !input.anyKey, "PC: and nothing stays down");
        input.EndFrame();
        // Pause has Num Lock's place there.
        Send(input, Key.Numlock, true); Send(input, Key.Pause, true, place: Key.Numlock); input.EndFrame(); Send(input, Key.Numlock, false);
        Check(input.GetKey(KeyCode.Pause) && !input.GetKey(KeyCode.Numlock), "PC: Num Lock and Pause are two keys");
        Send(input, Key.Pause, false, place: Key.Numlock);
        Check(!input.anyKey, "PC: both let go");
    }

    /// The player's own left Ctrl next to a held AltGr. Windows has its Ctrl down already, so theirs comes as a repeat
    /// (inferred from how Windows marks keys, not seen on a PC).
    void PlayersCtrl()
    {
        const KeyLocation left = KeyLocation.Left, right = KeyLocation.Right;
        NativeInputBackend input = null;
        void Ctrl(bool echo) => Send(input, Key.Ctrl, true, echo: echo, side: left);
        void Alt(bool echo) => Send(input, Key.Alt, true, echo: echo, side: right);
        int Presses(int frames) { int count = 0; for (int i = 0; i < frames; i++) { input.EndFrame(); if (input.GetKeyDown(KeyCode.LeftControl)) count++; } return count; }
        bool Both() => input.GetKey(KeyCode.LeftControl) && input.GetKey(KeyCode.RightAlt);

        input = new(); Ctrl(false); Alt(false); input.EndFrame(); Ctrl(true); Alt(true); input.EndFrame();
        Ctrl(true);
        Check(Presses(1) == 1 && Both(), "    Ctrl pressed while AltGr is held is Ctrl");
        Ctrl(true); Check(Presses(3) == 0 && Both(), "    once, and it stays held");
        Send(input, Key.Ctrl, false, side: left); Check(!input.GetKey(KeyCode.LeftControl) && input.GetKey(KeyCode.RightAlt), "    and is let go");

        input = new(); Ctrl(false); Ctrl(true); Alt(false);
        Check(Both() && input.GetKeyDown(KeyCode.LeftControl), "    Ctrl and then AltGr in one frame are both");
        input = new(); Ctrl(false); Alt(false); Ctrl(true);
        Check(Presses(1) == 1 && Both(), "    AltGr and then Ctrl in one frame are both");
        input = new(); Ctrl(false); Alt(false); input.EndFrame(); Ctrl(true); Ctrl(true); Alt(true);
        Check(Presses(1) == 1 && Both(), "    also when AltGr repeats in that frame");

        // Let go within the frame: nothing stays down, on a layout with AltGr and on one without.
        foreach (bool echo in new[] { true, false })
        {
            input = new(); if (echo) Ctrl(false); Alt(false); input.EndFrame();
            Ctrl(echo); Send(input, Key.Ctrl, false, side: left);
            Check(Presses(2) == 0 && !input.GetKey(KeyCode.LeftControl), $"    a tap of Ctrl beside {(echo ? "AltGr" : "a plain right Alt")} within one frame doesn't stay down");
        }

        // AltGr alone: a long frame with its press and its repeats, a repeat that two frames share, and Settings opening.
        input = new(); Ctrl(false); Alt(false); Ctrl(true); Alt(true); Ctrl(true); Alt(true);
        Check(!input.GetKey(KeyCode.LeftControl) && Presses(3) == 0, "    AltGr's own Ctrl isn't, in one long frame");
        Ctrl(true); input.EndFrame(); Alt(true);
        Check(!input.GetKey(KeyCode.LeftControl) && !input.GetKeyDown(KeyCode.LeftControl) && !input.anyKeyDown && Presses(3) == 0, "    nor when its repeat comes in two frames");
        Ctrl(true); input.Pause();
        Check(Presses(2) == 0 && !input.anyKey, "    nor after Settings opened in the middle of one");
    }

    /// Windows presses a left Ctrl itself with each AltGr, and again when it repeats.
    void AltGr()
    {
        NativeInputBackend.Mac = false;
        const KeyLocation left = KeyLocation.Left, right = KeyLocation.Right;
        static KeyCode First(NativeInputBackend input) => Enum.GetValues<KeyCode>().FirstOrDefault(input.GetKeyDown); // as the Key Assignment screen looks
        var (root, folder) = (UnityEngine.Application.UserRoot, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-mac-keys-" + Guid.NewGuid().ToString("N")));
        try
        {
            UnityEngine.Application.UserRoot = folder;
            foreach (var preset in new[] { "original", "chef" })
            {
                Platform.GameSettings.TrySet("preset", preset);
                bool chef = preset == "chef";
                var input = new NativeInputBackend();
                Send(input, Key.Ctrl, true, side: left); Send(input, Key.Alt, true, side: right);
                Check(First(input) == (chef ? KeyCode.RightAlt : KeyCode.LeftControl) && input.GetKey(KeyCode.RightAlt), $"{preset}, PC: AltGr is taken for {First(input)}{(chef ? "" : ", as in REROLL")}");
                if (chef)
                {
                    Check(!input.GetKey(KeyCode.LeftControl) && !input.GetKeyUp(KeyCode.LeftControl), "    and does nothing of Ctrl's in play");
                    for (int i = 0; i < 3; i++)
                    {
                        input.EndFrame();
                        Send(input, Key.Ctrl, true, echo: true, side: left); Send(input, Key.Alt, true, echo: true, side: right);
                        Check(!input.GetKey(KeyCode.LeftControl) && input.GetKey(KeyCode.RightAlt) && !input.anyKeyDown, "    nor when it repeats");
                    }
                    input.EndFrame();
                    Send(input, Key.Ctrl, false, side: left); Send(input, Key.Alt, false, side: right);
                    Check(!input.anyKey && !input.GetKeyUp(KeyCode.LeftControl) && input.GetKeyUp(KeyCode.RightAlt), "    and is let go as itself");
                    input.EndFrame();
                    // Held while the window lost focus: only its repeats come.
                    Send(input, Key.Ctrl, true, echo: true, side: left); Send(input, Key.Alt, true, echo: true, side: right);
                    Check(!input.GetKey(KeyCode.LeftControl) && input.GetKey(KeyCode.RightAlt), "    nor back in the window with it still held");
                    input.ReleaseAll(); input.EndFrame();
                    PlayersCtrl();
                }
                Send(input, Key.Ctrl, false, side: left); Send(input, Key.Alt, false, side: right); input.EndFrame();

                Send(input, Key.Ctrl, true, side: left);
                Check(First(input) == KeyCode.LeftControl, $"{preset}, PC: the Ctrl key alone is Ctrl");
                input.EndFrame();
                Send(input, Key.Ctrl, true, echo: true, side: left); Send(input, Key.Alt, true, side: right);
                Check(input.GetKey(KeyCode.LeftControl) && input.GetKey(KeyCode.RightAlt) && First(input) == KeyCode.RightAlt, $"{preset}, PC: a Ctrl held before stays held");
                Send(input, Key.Ctrl, false, side: left); Send(input, Key.Alt, false, side: right); input.EndFrame();
                Send(input, Key.Ctrl, true, side: left); Send(input, Key.Alt, true, side: left);
                Check(input.GetKey(KeyCode.LeftControl) && input.GetKey(KeyCode.LeftAlt), $"{preset}, PC: Ctrl with the left Alt stays Ctrl");
                input.ReleaseAll(); input.EndFrame();
                Send(input, Key.Alt, true, side: right); input.EndFrame(); Send(input, Key.Ctrl, true, side: left);
                Check(input.GetKey(KeyCode.LeftControl) && First(input) == KeyCode.LeftControl, $"{preset}, PC: Ctrl pressed after the right Alt is Ctrl");
                input.ReleaseAll();
            }
        }
        finally
        {
            Platform.GameSettings.TrySet("preset", "chef");
            UnityEngine.Application.UserRoot = root;
            if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
        }
    }

    void Layouts()
    {
        NativeInputBackend.Mac = true;
        MacKeyLayout.Layout = "com.apple.keylayout.US"; // not this Mac's own; the labels below are given by hand
        // As macOS sends them: Keycode is what the key types with the modifiers held, KeyLabel what it types alone.
        var input = new NativeInputBackend();
        Send(input, Key.Z, true, place: Key.W, label: Key.Z);
        Check(input.GetKey(KeyCode.Z), "French: the key marked Z is Z");
        Send(input, Key.Ctrl, true, side: KeyLocation.Left);
        // With Control down macOS reports the key by its place.
        input.EndFrame();
        Send(input, Key.W, false, place: Key.W, label: Key.Z);
        Check(!input.GetKey(KeyCode.Z) && !input.GetKey(KeyCode.W), "French: Z is let go while Control is down");
        Send(input, Key.W, true, place: Key.W, label: Key.Z);
        Check(input.GetKey(KeyCode.Z) && !input.GetKey(KeyCode.W), "French: and pressed as Z while Control is down");
        input.ReleaseAll(); input.EndFrame();
        Send(input, Key.Ampersand, true, place: Key.Key1, label: Key.Ampersand); Send(input, Key.Key2, true, place: Key.Key2, label: (Key)'É'); Send(input, Key.Parenleft, true, place: Key.Key5, label: Key.Parenleft);
        Check(input.GetKey(KeyCode.Alpha1) && input.GetKey(KeyCode.Alpha2) && input.GetKey(KeyCode.Alpha5), "French: the number row is 1 to 0, which have pictures");
        Send(input, Key.Semicolon, true, place: Key.Comma, label: Key.Semicolon); Send(input, Key.Minus, true, place: Key.Equal, label: Key.Minus);
        Check(input.GetKey(KeyCode.Semicolon) && input.GetKey(KeyCode.Minus) && !input.GetKey(KeyCode.Comma) && !input.GetKey(KeyCode.Equals), "French: ; and - are not , and =");

        // Godot 4.7.2 cannot be asked what these two places type: it answers for the keypad's , and =.
        foreach (bool control in new[] { false, true })
        {
            input = new NativeInputBackend();
            if (control) Send(input, Key.Ctrl, true, side: KeyLocation.Left);
            Send(input, control ? Key.Comma : Key.W, true, place: Key.Comma, label: Key.W); Send(input, control ? Key.Equal : Key.Bracketright, true, place: Key.Equal, label: Key.Bracketright);
            Check(input.GetKey(KeyCode.W) && input.GetKey(KeyCode.RightBracket) && !input.GetKey(KeyCode.Comma) && !input.GetKey(KeyCode.Equals), $"Dvorak: W and ] are W and ]{(control ? " with Control down" : "")}");
        }
        input = new NativeInputBackend();
        Send(input, Key.Y, true, place: Key.Y, label: (Key)'Н');
        Check(input.GetKey(KeyCode.Y), "Russian: a key that types no Latin letter is its place");

        input = new NativeInputBackend();
        Send(input, Key.Comma, true, label: Key.Comma);
        Send(input, Key.Shift, true, side: KeyLocation.Left);
        input.EndFrame();
        Send(input, Key.Less, false, place: Key.Comma, label: Key.Comma);
        Check(!input.GetKey(KeyCode.Comma) && input.GetKey(KeyCode.LeftShift), "a comma held into Shift is let go");

        NativeInputBackend.Mac = false;
        input = new NativeInputBackend();
        Send(input, Key.Z, true, place: Key.W, label: Key.X);
        Check(input.GetKey(KeyCode.Z), "PC: a key is the one Godot names, as before");

        static Key French(Key place) => place switch { Key.Q => Key.A, Key.A => Key.Q, Key.W => Key.Z, Key.Z => Key.W, _ => place };
        Check(Platform.Win32Window.LayoutByKeys(French) == "fr", "a layout with A at Q plays as AZERTY");
        Check(Platform.Win32Window.LayoutByKeys(place => place == Key.Y ? Key.Z : place) == "de", "one with Z at Y as QWERTZ");
        Check(Platform.Win32Window.LayoutByKeys(place => place) == "en" && Platform.Win32Window.LayoutByKeys(place => place == Key.Q ? Key.Apostrophe : Key.F) == "en", "US, Canadian French and Dvorak as QWERTY");
    }

    /// macOS's own layouts: every key does what the pictures show in its place, a US keyboard's where a layout has no
    /// Latin letters. Some of those type ' / ; or , on letter keys (Hebrew's Q, W on Hebrew - PC, Greek and Bulgarian Q).
    void Pictured()
    {
        NativeInputBackend.Mac = true;
        var bad = new List<string>();
        foreach (var name in new[] { "US", "French", "German", "Dvorak", "Colemak", "Turkish", "Czech", "Hebrew", "Hebrew-PC", "Greek", "GreekPolytonic", "Bulgarian", "Bulgarian-Phonetic", "Sinhala", "Tifinagh-AZERTY", "Russian", "RussianWin", "Ukrainian", "Serbian", "Arabic", "ArabicPC", "Persian-ISIRI2901", "Thai", "Devanagari", "US" })
        {
            MacKeyLayout.Layout = "com.apple.keylayout." + name;
            var own = MacKeyLayout.Own("ANSI");
            if (own == null) { GD.Print($"  {name} isn't on this Mac"); continue; }
            var shown = MacKeyLayout.Read("ANSI");
            bool latin = KeyLegends.HasLatin(own);
            var input = new NativeInputBackend();
            var wrong = new List<string>();
            foreach (char at in KeyLegends.Places)
            {
                // French types & on 1, and ISO and Japanese keyboards' extra keys aren't on this one.
                if (at > 126 || at == '_' || latin && at is not (>= 'A' and <= 'Z')) continue;
                var place = (Key)at;
                var label = own[at].Main is { Length: 1 } typed ? (Key)char.ToUpperInvariant(typed[0]) : Key.None;
                if (shown[at].Main is not { Length: 1 } mark || mark[0] is <= ' ' or > '~') continue; // no picture of é
                Send(input, label == Key.None ? place : label, true, place: place, label: label);
                if (!input.GetKey(NativeInputBackend.MapKey((Key)mark[0], KeyLocation.Unspecified))) wrong.Add($"{at} does nothing for the {mark} shown");
                Send(input, label == Key.None ? place : label, false, place: place, label: label);
                if (input.anyKey) wrong.Add($"{at} stays down");
                input.ReleaseAll(); input.EndFrame();
            }
            GD.Print($"  {name}{(latin ? "" : ", no Latin letters")}: {(wrong.Count == 0 ? "every key is the one shown" : string.Join(", ", wrong))}");
            if (wrong.Count > 0) bad.Add(name);
        }
        Check(bad.Count == 0, $"macOS's layouts: the keys are the ones shown; not on: {(bad.Count == 0 ? "none" : string.Join(", ", bad))}");
        // The layout changed with a key held: it is let go as what it was pressed as.
        MacKeyLayout.Layout = "com.apple.keylayout.French";
        var held = new NativeInputBackend();
        Send(held, Key.A, true, place: Key.Q, label: Key.A);
        MacKeyLayout.Layout = "com.apple.keylayout.Hebrew";
        Send(held, Key.Slash, false, place: Key.Q, label: Key.Slash);
        Check(!held.anyKey, "a key held while the layout changes is let go");
        Send(held, Key.Slash, true, place: Key.Q, label: Key.Slash);
        Check(held.GetKey(KeyCode.Q), "and the next press goes by the new layout");
    }

    void Keyboards()
    {
        const MacLegends words = MacLegends.Words, symbols = MacLegends.Symbols;
        Check(MacKeyboard.Choose("ANSI", "Mac16,8", false) == words, "a US keyboard has words");
        Check(MacKeyboard.Choose("ISO ", "Mac16,8", false) == symbols && MacKeyboard.Choose("JIS ", "Mac16,8", false) == symbols, "European and Japanese ones have symbols");
        Check(MacKeyboard.Choose("ANSI", "Mac16,8", true) == symbols, "and Korean and Chinese ones, which have the US shape");
        Check(MacKeyboard.Choose("ANSI", "Mac17,2", false) == words && MacKeyboard.Choose("ANSI", "Mac17,3", false) == symbols && MacKeyboard.Choose("ANSI", "", false) == words, "a 2026 MacBook's own has symbols, the October 2025 one's words");
        Check(MacKeyboard.Choose("ANSI", "Mac17,3", false, external: true) == words && MacKeyboard.Choose("ISO ", "Mac17,3", false, external: true) == symbols && MacKeyboard.Choose("ANSI", "Mac17,3", true, external: true) == symbols, "another US keyboard on a 2026 MacBook has words, a European or Korean one symbols");
        Check(MacKeyboard.Choose(null, "Mac16,8", false) == null, "an unknown one decides nothing");
        Check(MacKeyboard.Unknown("ABC") == words && MacKeyboard.Unknown("U.S.") == words && MacKeyboard.Unknown("German") == symbols && MacKeyboard.Unknown("") == symbols, "then a US layout means words, any other symbols");
        Check(MacKeyboard.Name(0x414e5349) == "ANSI" && MacKeyboard.Name(0x49534f20) == "ISO " && MacKeyboard.Name(0x4a495320) == "JIS " && MacKeyboard.Name(0x3f3f3f3f) == null && MacKeyboard.Name(0) == null, "macOS's names for the types");
        if (OperatingSystem.IsMacOS()) Check(MacKeyboard.Type() is "ANSI" or "ISO " or "JIS " or null, $"this Mac's keyboard: {MacKeyboard.Type() ?? "unknown"}");
        if (OperatingSystem.IsMacOS()) GD.Print($"  this Mac's own keyboard: number {MacKeyboard.OwnNumber()}, the one typed on: {MacKeyboard.Number()}");

        foreach (var row in MacKeycaps.Table)
            foreach (var legends in new[] { words, symbols })
            {
                string name = MacKeyNames.KeyName(row.Key, "REROLL", 2, legends);
                if (MacKeycaps.Word(row.Key, legends) is { } word) Check(name.ToLowerInvariant() == word, $"{row.Key}: sentences say the word on the key, {name}");
            }
        Check(MacKeyNames.KeyName(KeyCode.Backspace, "BS", 2, symbols) == "Supprimer" && MacKeyNames.KeyName(KeyCode.LeftShift, "Shift", 2, symbols) == "Shift", "a symbol is named in the game's language");
    }

    // A 320x160 key picture like REROLL's: grey rims, a dark face that differs by row, white words,
    // and a dot. Stored bottom row first, as Unity's textures are.
    internal static Picture Cap(bool wide, Rect2I word, int dot = 0)
    {
        var image = Image.CreateEmpty(320, 160, false, Image.Format.Rgba8);
        int left = wide ? 64 : 94, right = 320 - left;
        for (int y = 14; y < 146; y++)
            for (int x = left; x < right; x++)
            {
                bool rim = x < left + 6 || x >= right - 6;
                image.SetPixel(x, y, y < 20 ? Color.Color8(198, 199, 198, 175) : rim ? Color.Color8(100, 100, 100, 150) : Color.Color8((byte)(32 - y / 10), 24, 22, (byte)(90 + y / 2)));
            }
        image.FillRect(word, Colors.White);
        if (dot != 0) image.FillRect(new Rect2I(dot < 0 ? left + 19 : right - 28, 117, 9, 9), Colors.White);
        image.FlipY();
        return Picture.FromGodot("keyb", ImageTexture.CreateFromImage(image));
    }

    static bool White(MacKeycaps.Cap cap, int x, int y) => cap.At(x, y) is { R: > .8f, A: > .8f };

    static Rect2I Ink(MacKeycaps.Cap cap, int dot)
    {
        int l = 320, t = 160, r = 0, b = 0;
        for (int y = 21; y < 140; y++)
            for (int x = 72; x < 248; x++)
                if (White(cap, x, y) && !(dot != 0 && y >= 112)) { l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x + 1); b = Math.Max(b, y + 1); }
        return new Rect2I(l, t, r - l, b - t);
    }

    static Dictionary<KeyCode, Picture> Caps()
    {
        var word = new Rect2I(120, 56, 80, 48);
        var full = new Rect2I(100, 56, 116, 48); // REROLL's "Delete", "Home" and "End" reach the rims
        var pictures = new Dictionary<KeyCode, Picture> { [KeyCode.I] = Cap(false, new(155, 56, 10, 48)) };
        foreach (var key in new[] { KeyCode.Tab, KeyCode.Return }) pictures[key] = Cap(true, word);
        foreach (var key in new[] { KeyCode.LeftControl, KeyCode.LeftAlt, KeyCode.LeftShift }) pictures[key] = Cap(true, word, -1);
        foreach (var key in new[] { KeyCode.RightControl, KeyCode.RightAlt, KeyCode.RightShift }) pictures[key] = Cap(true, word, 1);
        foreach (var key in new[] { KeyCode.Delete, KeyCode.Home, KeyCode.End }) pictures[key] = Cap(false, full);
        foreach (var key in new[] { KeyCode.PageUp, KeyCode.PageDown, KeyCode.KeypadEnter, KeyCode.Backspace, KeyCode.Escape }) pictures[key] = Cap(false, new(140, 40, 40, 80));
        return pictures;
    }

    // The picture's own pixels: headless Godot has no real textures, and drops an update of one.
    internal static byte[] Pixels(Picture picture) { using var image = picture.BottomRowFirst(); image.Convert(Image.Format.Rgba8); return image.GetData(); }

    static byte[] Original(Picture picture) { using var image = picture.godotTexture.GetImage(); image.Convert(Image.Format.Rgba8); return image.GetData(); }

    void Pictures()
    {
        using (var font = MacKeycaps.Rounded())
        {
            Check(MacKeycaps.Glyph('\uE123') == null, "a symbol no font has is missing, not a box");
            Check(MacKeycaps.Text("t\u3042b", font) == null, "nor is a word with a letter the font hasn't");
        }
        foreach (var (type, count) in new[] { ("ANSI", 16), ("ISO ", 11), ("JIS ", 11) })
        {
            var legends = MacKeyboard.Choose(type, "Mac16,8", false)!.Value;
            var before = Caps();
            var pictures = new Dictionary<KeyCode, Picture>(before);
            int made = MacKeycaps.Redraw(pictures, legends);
            Check(made == count, $"{type}: {made} keys drawn");
            Check(ReferenceEquals(pictures[KeyCode.I], before[KeyCode.I]), $"{type}: the other pictures stay REROLL's");
            foreach (var row in MacKeycaps.Table)
            {
                var picture = pictures[row.Key];
                Check(picture.width == 320 && picture.height == 160 && picture.Reduced != null, $"{type} {row.Key}: REROLL's size, with smaller copies for small prompts");
                if ((legends == MacLegends.Words ? row.Words : row.Symbols) is not { } mark)
                {
                    Check(Pixels(picture).AsSpan().SequenceEqual(Original(before[row.Key])), $"{type} {row.Key}: REROLL's own picture");
                    continue;
                }
                using var image = picture.BottomRowFirst();
                var cap = MacKeycaps.Cap.Read(image);
                var ink = Ink(cap, mark.Dot);
                int rim = mark.Wide || row.Key is KeyCode.Tab or KeyCode.Return || mark.Dot != 0 ? 64 : 94;
                Check(Math.Abs(ink.Position.X + ink.End.X - 320) <= 3, $"{type} {row.Key} {mark.Text}: centred {ink}");
                Check(ink.Position.X >= rim + 11 && ink.End.X <= 320 - rim - 11 && ink.Position.Y >= 28 && ink.End.Y <= 134, $"{type} {row.Key} {mark.Text}: inside the cap");
                if (!mark.Word) Check(Math.Abs(ink.Size.Y - mark.Size) <= 3 && Math.Abs(ink.Position.Y + ink.End.Y - 160) <= 3, $"{type} {row.Key}: {ink.Size.Y} high, {mark.Size} asked");
                bool left = White(cap, 64 + 23, 121), right = White(cap, 256 - 24, 121);
                Check(left == mark.Dot < 0 && right == mark.Dot > 0, $"{type} {row.Key}: REROLL's dot, on its side only");
                Check(mark.Dot == 0 || ink.End.Y < 112 || ink.Position.X > 64 + 31 && ink.End.X < 256 - 31, $"{type} {row.Key}: clear of the dot");
            }
        }

        // One keyboard put down and another picked up: what is on screen follows.
        var type2 = "ANSI";
        MacKeyboard.Type = () => type2;
        MacKeyboard.Reset();
        bool wordsFirst = MacKeyboard.Legends == MacLegends.Words; // not on a 2026 MacBook
        var live = Caps();
        MacKeycaps.Redraw(live, MacKeyboard.Legends);
        var tab = live[KeyCode.Tab];
        var held = tab.godotTexture;
        int drawn = MacKeycaps.Drawn;
        var small = tab.Reduced.For(held, 6);
        byte[] ansi = Pixels(tab), ansiReturn = Pixels(live[KeyCode.Return]);
        type2 = null; MacKeyboard.Follow();
        Check(Pixels(tab).AsSpan().SequenceEqual(ansi), "an unknown keyboard changes nothing");
        type2 = "JIS "; MacKeyboard.Follow();
        Check(MacKeyboard.Legends == MacLegends.Symbols && ReferenceEquals(tab.godotTexture, held) && ReferenceEquals(tab.Reduced.For(held, 6), small), "another keyboard: the same textures");
        Check(MacKeycaps.Drawn == drawn + (wordsFirst ? 1 : 0), "and the quick menu, which keeps cropped copies, is told");
        if (wordsFirst)
        {
            Check(!Pixels(tab).AsSpan().SequenceEqual(ansi), "with its symbols");
            Check(!Pixels(live[KeyCode.Return]).AsSpan().SequenceEqual(ansiReturn) && Pixels(live[KeyCode.Return]).AsSpan().SequenceEqual(Original(Caps()[KeyCode.Return])), "return is REROLL's arrow again");
            type2 = "ANSI"; MacKeyboard.Follow();
            Check(Pixels(tab).AsSpan().SequenceEqual(ansi), "and back");
        }
        type2 = null; MacKeyboard.Reset();
        Check(MacKeyboard.Legends is MacLegends.Words or MacLegends.Symbols, "no known keyboard at all still picks one");

        var pictures2 = Caps();
        Check(MacKeycaps.Letter(KeyCode.Hash, pictures2) is { } hash && Ink(MacKeycaps.Cap.Read(hash), 0).Size.Y is > 70 and < 110, "a key REROLL has no picture of gets its character");
        var sprites = new Dictionary<KeyCode, UnityEngine.Sprite>();
        MacKeycaps.AddLetter(KeyCode.Plus, pictures2, sprites);
        var plus = pictures2[KeyCode.Plus];
        MacKeycaps.AddLetter(KeyCode.Plus, pictures2, sprites); MacKeycaps.AddLetter(KeyCode.Menu, pictures2, sprites);
        Check(ReferenceEquals(pictures2[KeyCode.Plus], plus) && sprites.Count == 1, "made once, and only for keys the game can be given");
        Check(MacKeycaps.Letter(KeyCode.Hash, new()) == null, "and none without REROLL's cap");

        // REROLL's own picture stays when the caps are not as expected.
        var odd = new Dictionary<KeyCode, Picture> { [KeyCode.Delete] = Cap(false, new(100, 56, 116, 48)), [KeyCode.Tab] = Picture.FromGodot("x", null) };
        var original = Original(odd[KeyCode.Delete]);
        foreach (var legends in new[] { MacLegends.Words, MacLegends.Symbols })
            Check(MacKeycaps.Redraw(odd, legends) == 0 && Pixels(odd[KeyCode.Delete]).AsSpan().SequenceEqual(original), "no clean cap: REROLL's picture stays");
    }
}
