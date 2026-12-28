using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using Image = Godot.Image;
using Cap = KatamariReroll.Host.KeyboardPicture.Cap;
using Legend = KatamariReroll.Host.KeyLegend;
using Look = KatamariReroll.Host.KeyboardPicture.Look;
using Maker = KatamariReroll.Host.KeyboardPicture.Maker;
using Slot = UnityEngine.UI.Image;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The tutorial's keyboard picture: what a Mac's keys say in several layouts (macOS's own, without changing the
/// player's) and a PC's (PcLayouts), the shapes, the drawing, the keys that are held, and TutorialKeyboard in
/// REROLL's slot with a stand-in picture. No game data. KATAMARI_CONTRACT_PICTURES=folder writes the drawings there.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/keyboard_picture_contract.tscn
public partial class KeyboardPictureContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override void _Ready()
    {
        var (mac, type, layout, drawer) = (NativeInputBackend.Mac, MacKeyboard.Type, MacKeyLayout.Layout, TutorialKeyboard.Drawer);
        var (here, source) = (KeyboardPicture.Here, PcKeyLayout.Source);
        var macDown = HeldKeys.MacDown;
        try
        {
            Letters();
            Shapes();
            PcLetters();
            PcShapes();
            Labels();
            Held();
            Tutorial();
            Lights();
            PcTutorial();
            PcDrawings();
            Quits();
            if (OperatingSystem.IsMacOS()) Drawings();
            else GD.Print("  no Mac fonts here: pictures not drawn");
            GD.Print($"keyboard-picture-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("keyboard-picture-contract: FAIL " + e); GetTree().Quit(1); return; }
        finally
        {
            (NativeInputBackend.Mac, MacKeyboard.Type, MacKeyLayout.Layout, TutorialKeyboard.Drawer) = (mac, type, layout, drawer);
            (KeyboardPicture.Here, PcKeyLayout.Source) = (here, source);
            HeldKeys.LetGo();
            HeldKeys.MacDown = macDown;
            MacKeyboard.Reset();
        }
        GetTree().Quit();
    }

    static string Row(Dictionary<char, Legend> keys, string places) => string.Concat(places.Select(place => keys[place].Main));
    static string Tops(Dictionary<char, Legend> keys, string places) => string.Concat(places.Select(place => keys[place].Top));
    static bool Same(Dictionary<char, Legend> one, Dictionary<char, Legend> other) => one.Count == other.Count && one.All(key => other[key.Key] == key.Value);

    const string Numbers = "1234567890", Upper = "QWERTYUIOP", Home = "ASDFGHJKL", Lower = "ZXCVBNM";

    void Letters()
    {
        var us = KeyLegends.Us();
        Check(Row(us, Upper + Home + Lower) == Upper + Home + Lower && Tops(us, Upper) == "" && Tops(us, Numbers) == "!@#$%^&*()" && us['/'] == new Legend("?", "/"), "a US keyboard's own characters");
        var cyrillic = us.ToDictionary(key => key.Key, key => char.IsLetter(key.Key) ? new Legend("", "Ж") : key.Value);
        Check(Same(KeyLegends.Latin(cyrillic, us), us), "a layout without Latin letters has the US ones");
        var partly = new Dictionary<char, Legend>(us) { ['Q'] = new("", ""), ['W'] = new("", "Z") };
        Check(KeyLegends.Latin(partly, us) is var kept && kept['Q'].Main == "Q" && kept['W'].Main == "Z", "and a key that types nothing its US one");
        if (!OperatingSystem.IsMacOS()) { Check(Same(MacKeyLayout.Read("ANSI"), us), "away from a Mac nothing is asked"); return; }

        Dictionary<char, Legend> Read(string name, string shape) { MacKeyLayout.Layout = "com.apple.keylayout." + name; return MacKeyLayout.Read(shape); }
        Check(Same(Read("US", "ANSI").Where(key => !"§¥_".Contains(key.Key)).ToDictionary(), us.Where(key => !"§¥_".Contains(key.Key)).ToDictionary()), "macOS's US layout is that one");
        var french = Read("French", "ISO ");
        Check(Row(french, Upper) == "AZERTYUIOP" && Row(french, Home + ";") == "QSDFGHJKLM" && Row(french, Lower) == "WXCVBN,", "French: AZERTY");
        Check(Tops(french, Numbers) == Numbers && french['2'] == new Legend("2", "é") && french['`'] == new Legend(">", "<") && french['§'] == new Legend("#", "@"), "French: digits above, and the extra key's < and >");
        var german = Read("German", "ISO ");
        Check(Row(german, Upper) == "QWERTZUIOP" && Row(german, Lower) == "YXCVBNM" && german['['].Main == "Ü" && german['-'] == new Legend("?", "ß") && german['`'] == new Legend(">", "<"), "German: QWERTZ, with one Ü and ? above ß");
        var dvorak = Read("Dvorak", "ANSI");
        Check(Row(dvorak, "RTYUIOP") == "PYFGCRL" && Row(dvorak, Home) == "AOEUIDHTN" && dvorak['Q'] == new Legend("\"", "'") && dvorak['/'].Main == "Z", "Dvorak");
        Check(Same(Read("Russian", "ANSI"), us), "Russian: Latin letters");
        var japanese = Read("ABC", "JIS ");
        Check(japanese['2'] == new Legend("\"", "2") && japanese['['] == new Legend("`", "@") && japanese['_'].Main == "_" && japanese['¥'].Main is "¥" or "\\", "a Japanese keyboard's own signs");
        foreach (var method in new[] { "Kotoeri.RomajiTyping.Roman", "Kotoeri.RomajiTyping.Japanese", "SCIM.ITABC" })
            foreach (var shape in new[] { "JIS ", "ISO ", "ANSI" })
            {
                var plain = Read("ABC", shape);
                MacKeyLayout.Layout = "com.apple.inputmethod." + method;
                Check(Same(MacKeyLayout.Read(shape), plain), $"with Apple's {method} on, the signs of the {shape.Trim()} keyboard are the ones it types");
                Check(MacKeyLayout.Own(shape) == null, "    and the game's keys go by a US keyboard's, as Godot names them");
            }
        // Each method brings its own layout. Pinyin's has Latin letters, but types ， and 。, which aren't on the keys.
        foreach (var under in new[] { "PinyinKeyboard", "TraditionalPinyinKeyboard", "ZhuyinBopomofo", "KANA", "French" })
            foreach (var shape in new[] { "JIS ", "ISO ", "ANSI" })
            {
                var plain = Read("ABC", shape);
                (MacKeyLayout.Layout, MacKeyLayout.LayoutUnder) = ("com.apple.inputmethod.SCIM.ITABC", "com.apple.keylayout." + under);
                Check(Same(MacKeyLayout.Read(shape), plain), $"an input method that uses {under}: the {shape.Trim()} keyboard's own signs");
            }
        MacKeyLayout.LayoutUnder = "com.apple.keylayout.British";
        Check(MacKeyLayout.Read("ISO ")['3'].Top == "£", "and one that uses the British layout: its signs");
        MacKeyLayout.LayoutUnder = "com.apple.keylayout.ABC";
        MacKeyLayout.Layout = "com.apple.keylayout.Nothing";
        Check(Same(MacKeyLayout.Read("ANSI"), us), "an unknown layout has the US ones");
        MacKeyLayout.Layout = null;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < 100; i++) MacKeyLayout.Read("ANSI");
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds / 100;
        Check(Row(MacKeyLayout.Read("ANSI"), Lower).Length == Lower.Length && ms < 2, $"this Mac's layout, asked in {ms:0.000} ms");
    }

    void Shapes()
    {
        const MacLegends words = MacLegends.Words, symbols = MacLegends.Symbols;
        foreach (var shape in new[] { "ANSI", "ISO ", "JIS " })
            foreach (var legends in new[] { words, symbols })
            {
                var caps = KeyboardShapes.Mac(shape, legends);
                // Every place of the 14.5 by 5.72 plate is under one key, but the two beside the up arrow.
                bool whole = true;
                float area = 0;
                foreach (var cap in caps)
                {
                    var box = cap.Box;
                    area += box.W * box.H + box.Foot * (box.W - box.FootX);
                    whole &= box.X >= 0 && box.X + box.W <= 14.5f && box.Y + box.H + box.Foot <= 5.721f;
                }
                for (float y = .1f; y < 5.7f; y += .2f)
                    for (float x = .03f; x < 14.5f; x += .1f)
                    {
                        int over = caps.Count(cap => Under(cap.Box, x, y)), wanted = y > 4.72f && y < 5.22f && x > 11.5f && (x < 12.5f || x > 13.5f) ? 0 : 1;
                        whole &= over == wanted;
                    }
                Check(whole && Math.Abs(area - (14.5f * 5.72f - 1)) < .01f, $"{shape} {legends}: {caps.Count} keys fill the plate without a gap or an overlap");
                Check(!caps.Where(cap => cap.Char != 0).GroupBy(cap => cap.Char).Any(group => group.Count() > 1), $"{shape} {legends}: each character has one key");
                bool tall = caps.Any(cap => cap.Box.Foot > 0), extra = caps.Any(cap => cap.Char == '§'), yen = caps.Any(cap => cap.Char == '¥') && caps.Any(cap => cap.Char == '_');
                Check((tall, extra, yen) == (shape != "ANSI", shape == "ISO ", shape == "JIS "), $"{shape}: its return and extra keys");
                var labels = caps.Where(cap => cap.Text != null).Select(cap => cap.Text).ToList();
                foreach (var (word, symbol, count) in new[] { ("shift", "⇧", 2), ("control", "⌃", 1), ("option", "⌥", shape == "JIS " ? 1 : 2), ("command", "⌘", 2), ("return", "↩", 1), ("delete", "⌫", 1), ("tab", "⇥", 1), ("caps lock", "⇪", 1) })
                    Check(labels.Count(label => label == (legends == words ? word : symbol)) == count && !labels.Contains(legends == words ? symbol : word), $"{shape} {legends}: {(legends == words ? word : symbol)}");
            }
        // The key pictures beside it say the same.
        foreach (var key in new[] { U.KeyCode.Tab, U.KeyCode.LeftShift, U.KeyCode.LeftControl, U.KeyCode.LeftAlt, U.KeyCode.Return, U.KeyCode.Backspace, U.KeyCode.Escape })
            Check(KeyboardShapes.Mac("ANSI", words).Any(cap => cap.Text == MacKeycaps.Word(key, words)), $"{key} has its key picture's word");
        foreach (var row in MacKeycaps.Table)
            if (row.Key is U.KeyCode.Tab or U.KeyCode.LeftControl or U.KeyCode.LeftAlt)
                Check(KeyboardShapes.Mac("ISO ", symbols).Any(cap => cap.Text == row.Symbols?.Text), $"{row.Key} has its key picture's symbol");
    }

    static bool Under(KeyboardPicture.Box box, float x, float y) =>
        x > box.X && x < box.X + box.W && y > box.Y && y < box.Y + box.H
        || box.Foot > 0 && x > box.X + box.FootX && x < box.X + box.W && y >= box.Y + box.H && y < box.Y + box.H + box.Foot;

    static TutorialJoypad.Status Pad(int width, int height)
    {
        var pad = new U.GameObject("Keyboard", true);
        var part = new U.GameObject("ImageL", true);
        part.transform.SetParent(pad.transform, false);
        var image = part.AddComponent<Slot>();
        image.sprite = U.Sprite.Create(new U.Texture2D(width, height), new U.Rect(0, 0, width, height), new U.Vector2(.5f, .5f));
        var light = new U.GameObject("Light", true);
        light.transform.SetParent(pad.transform, false);
        light.transform.localPosition = new U.Vector3(-.92f, -150.37f, 0);
        return new() { imgController1 = image, objLight1 = light.transform };
    }

    /// The game is closed while a picture is drawn, in a tutorial that is already over.
    void Quits()
    {
        MacKeyLayout.Layout = null;
        MacKeyboard.Type = () => "ISO ";
        MacKeyboard.Reset();
        KeyboardPicture.Here = Maker.Mac;
        int drawn = 0;
        TutorialKeyboard.Drawer = look => { System.Threading.Thread.Sleep(300); System.Threading.Interlocked.Increment(ref drawn); return Blank(look); };
        var over = Pad(2000, 960);
        var art = new TutorialKeyboard(() => over);
        art.Update(true);
        if (!art.Busy) { MacKeyboard.Type = () => "ANSI"; MacKeyboard.Reset(); art = new TutorialKeyboard(() => over); art.Update(true); }
        Check(art.Busy && drawn == 0, "a picture is being drawn");
        GetTree().Root.EmitSignal(Node.SignalName.TreeExiting);
        Check(drawn == 1, "and is done before the engine goes");
        // The tutorial is over before it was shown: nothing may keep it.
        var kept = (System.Collections.ICollection)typeof(TutorialKeyboard).GetField("drawings", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
        for (int i = 0; i < 100 && kept.Count > 0; i++) System.Threading.Thread.Sleep(10);
        Check(kept.Count == 0, "a finished picture isn't kept in memory");
    }

    static void Wait(TutorialKeyboard art, bool shown) { art.Wait(); art.Update(shown); }

    void Tutorial()
    {
        string type = "ANSI";
        MacKeyboard.Type = () => type;
        MacKeyboard.Reset();
        MacKeyLayout.Layout = null;
        var asked = new List<Look>();
        TutorialKeyboard.Drawer = look => { lock (asked) asked.Add(look); return Blank(look); };

        void Untouched(TutorialJoypad.Status pad, U.Sprite before, string label) =>
            Check(ReferenceEquals(pad.imgController1.sprite, before) && pad.imgController1.transform.childCount == 0, label);

        KeyboardPicture.Here = null;
        var pad = Pad(2000, 960);
        var original = pad.imgController1.sprite;
        var art = new TutorialKeyboard(() => pad);
        art.Update(true); Wait(art, true);
        Untouched(pad, original, "Android and Quest: REROLL's picture");
        Check(asked.Count == 0, "and nothing is drawn");

        KeyboardPicture.Here = Maker.Mac;
        var odd = Pad(1024, 512);
        var oddBefore = odd.imgController1.sprite;
        art = new TutorialKeyboard(() => odd);
        art.Update(true); Wait(art, true);
        Untouched(odd, oddBefore, "an unexpected picture stays");
        foreach (var none in new Func<TutorialJoypad.Status>[] { () => null, () => new(), () => throw new IndexOutOfRangeException("contract: no keyboard") })
            new TutorialKeyboard(none).Update(true);
        Check(asked.Count == 0, "and a missing one is no error");

        var draw = TutorialKeyboard.Drawer;
        TutorialKeyboard.Drawer = _ => throw new InvalidOperationException("contract: no font");
        art = new TutorialKeyboard(() => pad);
        art.Update(true); Wait(art, true);
        Untouched(pad, original, "a failed drawing leaves REROLL's picture");
        TutorialKeyboard.Drawer = draw;

        // A controller first: the picture is made all the same, once.
        art = new TutorialKeyboard(() => pad);
        var first = art;
        art.Update(false);
        Check(art.Busy, "drawn while a controller is used");
        Wait(art, false);
        var slot = pad.imgController1;
        Check(slot.transform.childCount == 1 && asked.Count == 1, "one picture, one drawing");
        var layer = (U.RectTransform)slot.transform.GetChild(0);
        var picture = layer.GetComponent<Slot>();
        Check(picture.sprite.texture.name == "keyboard_player" && picture.sprite.texture.Reduced != null, "the player's keyboard, with smaller copies for smaller windows");
        var plan = KeyboardPicture.Plan.Of(asked[0].Caps(), Maker.Mac);
        float pixel = layer.sizeDelta.x / picture.sprite.texture.width, top = layer.anchoredPosition.y + layer.sizeDelta.y / 2 - KeyboardPicture.Margin * pixel,
            left = layer.anchoredPosition.x - layer.sizeDelta.x / 2 + KeyboardPicture.Margin * pixel, bottom = top - plan.Height * plan.Density * pixel;
        Check(Math.Abs(480 - top - 259) < .01f, $"its top edge on REROLL's ({480 - top})");
        Check(Math.Abs(left + 825) < .01f && Math.Abs(plan.Width * plan.Density * pixel - 1650) < .01f, "880 pixels wide at 2560x1440, in the middle");
        Check(480 - bottom < 960, $"and inside REROLL's picture ({480 - bottom})");
        Check(ReferenceEquals(slot.sprite.texture, original.texture) && slot.sprite.rect.width == 2000 && slot.sprite.rect.height == 960, "the antenna from the player's own picture, in its place");
        var cut = slot.sprite.textureRect;
        Check(cut.x == slot.sprite.textureRectOffset.x && cut.y == slot.sprite.textureRectOffset.y && cut.yMax >= 960 - 45 && cut.y < 960 - 259 && cut.y > 960 - 281, "and no other part of it");
        Check(cut.x >= 1000 - 825 && cut.xMax <= 1000 + 825, "its foot behind the case");
        Check(pad.objLight1.localPosition == new U.Vector3(-.92f, -150.37f, 0), "the antenna's light stays");
        var shown = picture.sprite;
        for (int i = 0; i < 5; i++) { art.Update(true); art.Update(false); }
        Check(asked.Count == 1 && !art.Busy && ReferenceEquals(picture.sprite, shown), "to the keyboard and back: the same picture");

        var next = Pad(2000, 960);
        var again = new TutorialKeyboard(() => next);
        again.Update(true);
        Check(asked.Count == 1 && !again.Busy && ReferenceEquals(next.imgController1.transform.GetChild(0).GetComponent<Slot>().sprite, shown), "the next tutorial has the same picture at once");
        var bad = Pad(2000, 960);
        var badBefore = bad.imgController1.sprite;
        type = "JIS "; MacKeyboard.Follow();
        Image[] lost = null;
        TutorialKeyboard.Drawer = look => lost = draw(look);
        art = new TutorialKeyboard(() => bad);
        art.Update(true); art.Wait();
        lost[0].Dispose();
        asked.RemoveAt(asked.Count - 1);
        art.Update(true); art.Update(true);
        U.PlayerLoop.Frame(0);
        Untouched(bad, badBefore, "a picture that can't be shown leaves REROLL's");
        TutorialKeyboard.Drawer = draw;
        type = "ANSI"; MacKeyboard.Follow();
        art = first;

        // Another keyboard while a controller is in use: drawn before the keyboard is shown again.
        type = "ISO "; MacKeyboard.Follow();
        System.Threading.Thread.Sleep(510);
        art.Update(false);
        Check(!art.Busy, "a change is looked at twice");
        System.Threading.Thread.Sleep(510);
        art.Update(false);
        Check(art.Busy && ReferenceEquals(picture.sprite, shown), "another keyboard while a controller is used: drawn beside the game, with the old picture until then");
        Wait(art, false);
        Check(asked[^1].Shape == "ISO " && asked[^1].Legends == MacLegends.Symbols && slot.transform.childCount == 1 && !ReferenceEquals(picture.sprite, shown), "then its shape and symbols");
        if (OperatingSystem.IsMacOS())
        {
            MacKeyLayout.Layout = "com.apple.keylayout.French";
            art.Update(true);
            Check(!art.Busy, "the layout is asked twice a second, not each frame");
            for (int i = 0; i < 2; i++) { System.Threading.Thread.Sleep(510); art.Update(true); }
            Wait(art, true);
            Check(asked.Count == 3 && asked[^1].Keys['Q'].Main == "A", "another layout: its letters");
        }
        type = null;
        Check(Look.Current().Shape == "ANSI", "an unknown keyboard has the US shape");
        TutorialKeyboard.Drawer = KeyboardPicture.Draw;
    }

    static Image[] Blank(Look look)
    {
        var size = KeyboardPicture.Plan.Of(look.Caps(), look.By).Size;
        return new[] { Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8), Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8) };
    }

    static PcKeyLayout.Typed Pc(string name) { var (plain, shifted, japanese) = PcLayouts.Known[name]; return PcKeyLayout.Row(plain, shifted, japanese); }

    void PcLetters()
    {
        var us = KeyLegends.Us();
        foreach (var (name, shape, letters) in new[]
        {
            ("US", "ANSI", Upper + Home + Lower), ("Polish", "ANSI", Upper + Home + Lower), ("UK", "ISO ", Upper + Home + Lower), ("German", "ISO ", "QWERTZUIOPASDFGHJKLYXCVBNM"),
            ("French", "ISO ", "AZERTYUIOPQSDFGHJKLWXCVBN,"), ("Spanish", "ISO ", Upper + Home + Lower), ("Czech", "ISO ", "QWERTZUIOPASDFGHJKLYXCVBNM"),
            ("Brazilian", "ABNT", Upper + Home + Lower), ("Japanese", "JIS ", Upper + Home + Lower), ("Russian", "ANSI", Upper + Home + Lower),
        })
        {
            var (read, keys) = PcKeyLayout.Read(Pc(name));
            Check(read == shape && Row(keys, Upper + Home + Lower) == letters, $"{name}: {shape.Trim()}, {letters[..6]}");
        }
        Dictionary<char, Legend> Keys(string name) => PcKeyLayout.Read(Pc(name)).Keys;
        bool Plain(Dictionary<char, Legend> keys) => us.All(key => "§¥_".Contains(key.Key) || keys[key.Key] == key.Value);
        Check(Plain(Keys("US")) && Plain(Keys("Polish")) && Plain(Keys("Russian")), "US, Polish and Russian have a US keyboard's keys");
        var uk = Keys("UK");
        Check(uk['3'] == new Legend("£", "3") && uk['2'] == new Legend("\"", "2") && uk['\\'] == new Legend("~", "#") && uk['§'] == new Legend("|", "\\") && uk['`'] == new Legend("¬", "`") && uk['\''] == new Legend("@", "'"), "UK: £, # beside the return, and \\ beside the left Shift");
        var german = Keys("German");
        Check(german['['].Main == "Ü" && german[';'].Main == "Ö" && german['\''].Main == "Ä" && german['-'] == new Legend("?", "ß") && german['§'] == new Legend(">", "<") && german['`'] == new Legend("°", "^") && german['='] == new Legend("`", "´"), "German: umlauts, and the accents that wait for a letter");
        var french = Keys("French");
        Check(Tops(french, Numbers) == Numbers && french['2'] == new Legend("2", "é") && french['['] == new Legend("¨", "^") && french['`'] == new Legend("", "²") && french['\\'] == new Legend("µ", "*") && french['§'] == new Legend(">", "<"), "French: digits above");
        Check(Keys("Spanish") is var spanish && spanish[';'].Main == "Ñ" && spanish['\\'].Main == "Ç", "Spanish: Ñ and Ç");
        var brazil = Keys("Brazilian");
        Check(brazil['_'] == new Legend("?", "/") && brazil['/'] == new Legend(":", ";") && brazil[';'].Main == "Ç" && brazil['§'] == new Legend("|", "\\"), "Brazilian: / on the key only it has");
        var japanese = Keys("Japanese");
        Check(japanese['¥'] == new Legend("|", "¥") && japanese['_'] == new Legend("_", "\\") && japanese['['] == new Legend("`", "@") && japanese['='] == new Legend("~", "^") && japanese['0'].Main == "0" && japanese['2'] == new Legend("\"", "2"), "Japanese: its own signs");
    }

    void PcShapes()
    {
        foreach (var shape in new[] { "ANSI", "ISO ", "JIS ", "ABNT" })
        {
            var caps = KeyboardShapes.Pc(shape, "Win");
            // Every place of the function row and the block below it, but the gaps of a tenkeyless keyboard.
            static bool Wanted(float x, float y)
            {
                if (y > 1 && y < 1.25f || x > 15 && x < 15.25f) return false;
                if (y < 1) return !(x > 1 && x < 2 || x > 6 && x < 6.5f || x > 10.5f && x < 11);
                if (x < 15) return true;
                return y < 3.25f || y > 5.25f || y > 4.25f && x > 16.25f && x < 17.25f;
            }
            bool whole = caps.All(cap => cap.Box.X >= 0 && cap.Box.Y >= 0 && cap.Box.X + cap.Box.W <= 18.25f && cap.Box.Y + cap.Box.H + cap.Box.Foot <= 6.25f);
            for (float y = .1f; y < 6.25f; y += .2f)
                for (float x = .03f; x < 18.25f; x += .1f)
                    whole &= caps.Count(cap => Under(cap.Box, x, y)) == (Wanted(x, y) ? 1 : 0);
            Check(whole, $"{shape}: {caps.Count} keys, tenkeyless, without a hole or an overlap");
            // The usual counts of a tenkeyless board: US 87, European 88, Brazilian 89, Japanese 91.
            Check(caps.Count == shape switch { "ANSI" => 87, "ISO " => 88, "ABNT" => 89, _ => 91 }, $"{shape}: as many keys as such keyboards have");
            Check(!caps.Where(cap => cap.Char != 0).GroupBy(cap => cap.Char).Any(group => group.Count() > 1), $"{shape}: each character has one key");
            int Count(string label) => caps.Count(cap => cap.Text == label);
            Check(new[] { "Esc", "Tab", "Caps Lock", "Enter", "PrtSc", "ScrLk", "Pause", "Ins", "Home", "PgUp", "Del", "End", "PgDn", "Menu", "up", "down", "left", "right", "F1", "F12", shape == "JIS " ? "Bksp" : "Backspace" }.All(label => Count(label) == 1)
                && Count("Shift") == 2 && Count("Ctrl") == 2 && Count("Win") == (shape == "JIS " ? 1 : 2), $"{shape}: the usual words");
            Check((Count("Alt"), Count("AltGr")) == (shape is "ISO " or "ABNT" ? (1, 1) : (2, 0)), $"{shape}: Alt and AltGr");
        }
        foreach (var caps in new[] { "ANSI", "ISO ", "JIS ", "ABNT" }.Select(shape => KeyboardShapes.Pc(shape, "Win")).Concat(new[] { "ANSI", "ISO ", "JIS " }.Select(shape => KeyboardShapes.Mac(shape, MacLegends.Words))))
        {
            var known = caps.Where(cap => cap.Key != Key.None).ToList();
            Check(known.Select(cap => (cap.Key, cap.Side)).Distinct().Count() == known.Count, $"{known.Count} of {caps.Count} keys can light up, each on its own");
            Check(known.All(cap => cap.Key is Key.Shift or Key.Ctrl or Key.Alt or Key.Meta == (cap.Side != KeyLocation.Unspecified)), "and only Shift, Ctrl, Alt and the like have a side");
        }
    }

    void Labels()
    {
        Check(PcKeyLayout.Labels(place => place) is { } us && PcKeyLayout.Read(us) is { Shape: "ANSI" } read && read.Keys['2'] == new Legend("@", "2") && read.Keys['Q'].Main == "Q", "Linux: a US layout has a US keyboard");
        Check(PcKeyLayout.Labels(place => place is >= Key.A and <= Key.Z ? (Key)0x416 : place) != null, "and so has one without Latin letters");
        Check(PcKeyLayout.Labels(place => place switch { Key.Y => Key.Z, Key.Z => Key.Y, _ => place }) == null, "another layout isn't known well enough");
    }

    static void Press(NativeInputBackend input, Key place, bool down = true, KeyLocation side = KeyLocation.Unspecified, bool echo = false)
    {
        using var key = new InputEventKey { PhysicalKeycode = place, Keycode = place, KeyLabel = place, Location = side, Pressed = down, Echo = echo };
        input.HandleEvent(key, 720);
    }

    void Held()
    {
        const KeyLocation left = KeyLocation.Left, right = KeyLocation.Right;
        var input = new NativeInputBackend();
        bool Is(Key place, KeyLocation side = KeyLocation.Unspecified) => HeldKeys.Has(place, side);
        NativeInputBackend.Mac = false;
        HeldKeys.LetGo();
        Press(input, Key.W); Press(input, Key.I);
        int changes = HeldKeys.Changes;
        Press(input, Key.W, echo: true);
        Check(Is(Key.W) && Is(Key.I) && !Is(Key.S) && HeldKeys.Changes == changes, "two keys held; a repeat changes nothing");
        // By place: on a French keyboard the key in Q's place types A.
        using (var french = new InputEventKey { PhysicalKeycode = Key.Q, Keycode = Key.A, KeyLabel = Key.A, Pressed = true }) input.HandleEvent(french, 720);
        Check(Is(Key.Q) && !Is(Key.A), "a key goes by its place, not by what it types");
        Press(input, Key.W, false);
        Check(!Is(Key.W) && Is(Key.I), "one let go, the other still held");
        input.ReleaseAll();
        Check(!Is(Key.I) && !Is(Key.Q), "all let go when the window loses focus");
        Press(input, Key.W); input.Pause();
        Check(!Is(Key.W), "and when the game stops for Settings");
        foreach (var place in new[] { Key.Shift, Key.Ctrl, Key.Alt, Key.Meta })
        {
            Press(input, place, side: left); Press(input, place, side: right);
            bool both = Is(place, left) && Is(place, right);
            Press(input, place, false, left);
            Check(both && !Is(place, left) && Is(place, right), $"{place}: left and right are two keys");
            input.ReleaseAll();
        }
        Press(input, Key.Ctrl, side: left); Press(input, Key.Alt, side: right);
        Check(!Is(Key.Ctrl, left) && Is(Key.Alt, right), "Windows: AltGr alone, without the left Ctrl it brings");
        Press(input, Key.Ctrl, side: left, echo: true); Press(input, Key.Alt, side: right, echo: true);
        Check(!Is(Key.Ctrl, left) && Is(Key.Alt, right), "nor when it repeats");
        input.ReleaseAll();
        // As Godot tells of it on Windows.
        void Pause(bool down) { using var key = new InputEventKey { PhysicalKeycode = Key.Numlock, Keycode = Key.Pause, KeyLabel = Key.Pause, Pressed = down }; input.HandleEvent(key, 720); }
        Pause(true);
        Check(Is(Key.Pause) && !Is(Key.Numlock), "Windows: Pause, which has Num Lock's place");
        Pause(false);
        Check(!Is(Key.Pause), "and it goes dark again");

        NativeInputBackend.Mac = true;
        foreach (var (place, code) in new[] { (Key.Shift, U.KeyCode.LeftShift), (Key.Alt, U.KeyCode.LeftAlt), (Key.Ctrl, U.KeyCode.LeftControl) })
        {
            Press(input, place, side: left); Press(input, place, side: right);
            // As Godot tells it on a Mac: the left one goes up, "pressed".
            input.EndFrame();
            Press(input, place, side: left);
            Check(!Is(place, left) && Is(place, right) && !input.GetKey(code), $"Mac: the left {place} let go while the right one is held, for the picture and the game");
            Press(input, place, false, right);
            Check(!Is(place, right), "then the right one");
            input.ReleaseAll();

            // Both held while the window loses focus or Settings opens, and then let go one after the other.
            foreach (bool settings in new[] { false, true })
            {
                void Stop() { if (settings) input.Pause(); else input.ReleaseAll(); input.EndFrame(); }
                string when = settings ? "Settings" : "lost focus";
                HeldKeys.MacDown = (_, side) => side == right;
                Press(input, place, side: left); Press(input, place, side: right); Stop();
                Press(input, place, side: left); // let go
                Check(!Is(place, left) && !input.GetKey(code), $"Mac: the left {place} let go after {when}, with the right one still held, isn't a press");
                Press(input, place, false, right);
                Check(!Is(place, left) && !Is(place, right) && !input.GetKey(code), "then the right one: nothing stays down");
                // The right one held after it, instead of before.
                Press(input, place, side: left); Stop();
                Press(input, place, side: right); Press(input, place, side: left);
                Check(!Is(place, left) && Is(place, right), "nor is it with the right one pressed after that");
                Press(input, place, false, right);
                // Let go while away, where nobody tells, and pressed again.
                Press(input, place, side: left); Stop();
                Press(input, place, side: left);
                Check(Is(place, left) && input.GetKey(code), $"Mac: a {place} pressed again after {when} is a press");
                Press(input, place, false, left);
                HeldKeys.MacDown = (_, _) => true;
                Press(input, place, side: left); Press(input, place, side: right); Stop();
                Press(input, place, side: left);
                Check(Is(place, left) && input.GetKey(code), "also where both were held and it is down again");
                Press(input, place); Press(input, place, false, right);
                input.ReleaseAll();
                Press(input, place, false, right);
            }
        }
    }

    /// The keys that are lit on the picture in this slot.
    static List<Rect2> Lit(TutorialJoypad.Status pad)
    {
        var keyboard = pad.imgController1.transform.GetChild(0);
        var lit = new List<Rect2>();
        for (int i = 0; i < keyboard.childCount; i++)
        {
            var layer = (U.RectTransform)keyboard.GetChild(i);
            if (!layer.gameObject.activeSelf) continue;
            var sprite = layer.GetComponent<Slot>().sprite;
            // The whole picture, so that a smaller window has its smaller copies, but only the key drawn.
            float scale = layer.sizeDelta.x / sprite.rect.width;
            if (sprite.texture.Reduced == null || sprite.rect.width != sprite.texture.width || layer.sizeDelta != ((U.RectTransform)keyboard).sizeDelta || layer.anchoredPosition != U.Vector2.zero || sprite.textureRectOffset != new U.Vector2(sprite.textureRect.x, sprite.textureRect.y)) throw new Exception("a light that isn't the whole picture");
            lit.Add(new Rect2(sprite.textureRect.x * scale, (sprite.rect.height - sprite.textureRect.yMax) * scale, sprite.textureRect.width * scale, sprite.textureRect.height * scale));
        }
        return lit;
    }

    void Lights()
    {
        NativeInputBackend.Mac = true;
        KeyboardPicture.Here = Maker.Mac;
        MacKeyboard.Type = () => "ISO ";
        MacKeyboard.Reset();
        MacKeyLayout.Layout = null;
        TutorialKeyboard.Drawer = Blank;
        var input = new NativeInputBackend();
        HeldKeys.LetGo();
        var pad = Pad(2000, 960);
        var art = new TutorialKeyboard(() => pad);
        Press(input, Key.W);
        art.Update(true); Wait(art, true);
        art.Update(true);
        var caps = Look.Current().Caps();
        var plan = KeyboardPicture.Plan.Of(caps, Maker.Mac);
        float key = plan.Shown / plan.Width * 60, border = (14 + KeyboardPicture.Margin / plan.Density) * plan.Shown / plan.Width;
        // Where the key is, in REROLL's pixels from the picture's top left.
        bool On(Rect2 lit, float x, float y, float w, float h) => (lit.Position - new Vector2(border + x * key, border + y * key)).Length() < 2 && (lit.Size - new Vector2(w * key, h * key)).Length() < 2;
        Check(Lit(pad) is { Count: 1 } one && On(one[0], 2.5f, 1.72f, 1, 1), "W was held before the picture came: lit, over its key");
        Press(input, Key.I); Press(input, Key.Shift, side: KeyLocation.Right);
        art.Update(true);
        Check(Lit(pad).Count == 3 && Lit(pad).Any(lit => On(lit, 8.5f, 1.72f, 1, 1)) && Lit(pad).Any(lit => On(lit, 12.25f, 3.72f, 2.25f, 1)), "with I and the right Shift, all three");
        Press(input, Key.Enter);
        art.Update(true);
        var enter = pad.imgController1.transform.GetChild(0).GetChild(3);
        Check(enter.childCount == 1 && Lit(pad).Any(lit => On(lit, 13.5f, 1.72f, 1, 1)), "the tall return in two parts");
        Press(input, Key.Capslock);
        input.ReleaseAll();
        art.Update(true);
        Check(Lit(pad).Count == 0, "focus lost: none");
        Press(input, Key.W); art.Update(true);
        Check(!TutorialKeyboard.Paused() && Lit(pad).Count == 1, "a key that is still held stays lit");
        input.Pause();
        Check(TutorialKeyboard.Paused() && Lit(pad).Count == 0 && !TutorialKeyboard.Paused(), "Settings, while no frame runs: the light goes out at once, and only then is there something to draw");
        // The light of a key: made once, then only switched.
        for (int i = 0; i < 3; i++) { Press(input, Key.W); art.Update(true); Press(input, Key.W, false); art.Update(true); }
        Check(pad.imgController1.transform.GetChild(0).childCount == 4, "a key's light is made once");
        Press(input, Key.W); art.Update(true);
        System.Threading.Thread.Sleep(510);
        art.Update(true); // the look twice a second, which isn't counted here
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) art.Update(true);
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(used == 0, $"a frame with a key held allocates nothing ({used} bytes in 200)");
        Press(input, Key.W, false); art.Update(true); Press(input, Key.W);
        before = GC.GetAllocatedBytesForCurrentThread();
        art.Update(true);
        used = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(used < 200 && Lit(pad).Count == 1, $"and lighting it again next to nothing ({used} bytes)");
        // Leaving the tutorial, and the next one with the same picture.
        input.ReleaseAll();
        var next = Pad(2000, 960);
        art = new TutorialKeyboard(() => next);
        art.Update(true);
        Check(Lit(next).Count == 0, "the next tutorial starts without a light");
        Press(input, Key.W); art.Update(true);
        U.Object.DestroyImmediate(next.imgController1.gameObject);
        input.Pause();
        Check(!TutorialKeyboard.Paused(), "Settings after the tutorial has gone: nothing to do");
    }

    void PcTutorial()
    {
        KeyboardPicture.Here = Maker.Windows;
        PcKeyLayout.Typed typed = null;
        PcKeyLayout.Source = () => typed;
        int drawn = 0;
        TutorialKeyboard.Drawer = look => { drawn++; return Blank(look); };
        var pad = Pad(2000, 960);
        var slot = pad.imgController1;
        var original = slot.sprite;
        var art = new TutorialKeyboard(() => pad);
        for (int i = 0; i < 2; i++) { art.Update(true); Wait(art, true); }
        Check(drawn == 0 && ReferenceEquals(slot.sprite, original) && slot.transform.childCount == 0, "PC, layout not known: REROLL's picture");
        void Later() { for (int i = 0; i < 2; i++) { System.Threading.Thread.Sleep(510); art.Update(true); } Wait(art, true); }
        typed = Pc("German");
        Later();
        Check(drawn == 1 && slot.transform.childCount == 1 && !ReferenceEquals(slot.sprite, original), "once it is, the PC keyboard");
        var layer = (U.RectTransform)slot.transform.GetChild(0);
        var plan = KeyboardPicture.Plan.Of(Look.Current().Caps(), Maker.Windows);
        float pixel = layer.sizeDelta.x / layer.GetComponent<Slot>().sprite.texture.width, top = layer.anchoredPosition.y + layer.sizeDelta.y / 2 - KeyboardPicture.Margin * pixel;
        float bottom = 480 - top + plan.Height * plan.Density * pixel;
        Check(Math.Abs(480 - top - 259) < .01f && bottom < 960 && plan.Shown <= 2000, $"in REROLL's place, from 259 to {bottom:0} of 960");
        typed = null;
        Later();
        Check(ReferenceEquals(slot.sprite, original) && !layer.gameObject.activeSelf, "a layout that isn't known any more: REROLL's again");
        typed = Pc("German");
        Later();
        Check(!ReferenceEquals(slot.sprite, original) && layer.gameObject.activeSelf && slot.transform.childCount == 1, "and back");
    }

    void PcDrawings()
    {
        string folder = System.Environment.GetEnvironmentVariable("KATAMARI_CONTRACT_PICTURES");
        foreach (var name in PcLayouts.Known.Keys)
        {
            var (shape, keys) = PcKeyLayout.Read(Pc(name));
            var look = new Look(shape, default, keys, Maker.Windows);
            // A Japanese font is the system's.
            Drawing(look, "PC " + name, folder, shape == "JIS " && OperatingSystem.IsLinux() ? 5 : 1);
        }
    }

    /// Draws it on another thread; every key but `blank` must be printed, and as large and in the same place when held.
    byte[] Drawing(Look look, string name, string folder, int blank)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var images = System.Threading.Tasks.Task.Run(() => KeyboardPicture.Draw(look)).Result;
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        using var image = images[0];
        using var held = images[1];
        var caps = look.Caps();
        var plan = KeyboardPicture.Plan.Of(caps, look.By);
        Check(image.GetSize() == plan.Size && held.GetSize() == plan.Size && image.GetPixel(0, 0).A == 0 && image.GetPixel(image.GetWidth() / 2, 25).A == 1, $"{name}: drawn in {ms:0} ms, off the main thread");
        if (folder != null)
        {
            image.SavePng(System.IO.Path.Combine(folder, name.Replace(' ', '-') + ".png"));
            // W, I and the left Shift held, as the game lays them over it.
            foreach (var cap in caps.Where(cap => cap.Key is Key.W or Key.I || cap is { Key: Key.Shift, Side: KeyLocation.Left }))
                foreach (var part in cap.Parts()) image.BlendRect(held, plan.Pixels(part), plan.Pixels(part).Position);
            image.SavePng(System.IO.Path.Combine(folder, name.Replace(' ', '-') + "-held.png"));
        }
        var pixels = image.GetData();
        var lit = held.GetData();
        var bare = caps.Where(cap => !Printed(pixels, cap, plan, 180)).ToList();
        Check(bare.Count == blank && bare.Any(cap => cap.Key == Key.Space), $"{name}: every key but the space bar is printed ({string.Join(", ", bare.Select(cap => cap.Text ?? cap.Char.ToString()))})");
        Check(caps.Count(cap => !Printed(lit, cap, plan, 120)) == blank, $"{name}: and when held");
        // The part a key takes from the held picture ends in clear pixels, so it brings nothing of its neighbour.
        bool clear = true;
        foreach (var cap in caps.Where(cap => cap.Box.Foot == 0))
        {
            var part = plan.Pixels(cap.Box);
            for (int x = part.Position.X; x < part.End.X; x++) clear &= lit[(part.Position.Y * plan.Size.X + x) * 4 + 3] == 0 && lit[((part.End.Y - 1) * plan.Size.X + x) * 4 + 3] == 0;
        }
        Check(clear, $"{name}: a held key stays inside its own part");
        return pixels;
    }

    void Drawings()
    {
        string folder = System.Environment.GetEnvironmentVariable("KATAMARI_CONTRACT_PICTURES");
        var seen = new List<byte[]>();
        foreach (var (shape, legends, layout) in new[] { ("ANSI", MacLegends.Words, "US"), ("ISO ", MacLegends.Symbols, "French"), ("ISO ", MacLegends.Symbols, "German"), ("JIS ", MacLegends.Symbols, "ABC"), ("ANSI", MacLegends.Words, "Dvorak"), ("ANSI", MacLegends.Symbols, "US") })
        {
            MacKeyLayout.Layout = "com.apple.keylayout." + layout;
            string name = $"{shape.Trim()} {legends} {layout}";
            var pixels = Drawing(new(shape, legends, MacKeyLayout.Read(shape)), name, folder, 1);
            Check(!seen.Any(other => other.AsSpan().SequenceEqual(pixels)), $"{name}: a picture of its own");
            seen.Add(pixels);
        }
    }

    static bool Printed(byte[] pixels, Cap cap, KeyboardPicture.Plan plan, int dark)
    {
        float unit = plan.Density;
        var box = cap.Parts().Last();
        int ink = 0;
        // Inside the face, clear of the key's sides and front.
        for (float y = (box.Y * 60 + 14 + 9.5f) * unit; y < (box.Y * 60 + 14 + box.H * 60 - 12) * unit; y++)
            for (float x = (box.X * 60 + 14 + 9) * unit; x < (box.X * 60 + 14 + box.W * 60 - 9) * unit; x++)
                if (pixels[(((int)y + KeyboardPicture.Margin) * plan.Size.X + (int)x + KeyboardPicture.Margin) * 4 + 1] < dark) ink++;
        return ink > 20;
    }
}
