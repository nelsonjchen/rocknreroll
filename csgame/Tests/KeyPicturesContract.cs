using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using KatamariReroll.Host;
using MyGame;
using MyGame.InputStatus;
using KeyCode = UnityEngine.KeyCode;
using Maker = KatamariReroll.Host.KeyboardPicture.Maker;
using Picture = UnityEngine.Texture2D;

namespace KatamariReroll.Tests;

/// Every key the game's assignment screen accepts has a picture and a name, on a Mac and on a PC, also those a US
/// keyboard hasn't: the one beside the left Shift, a Japanese one's "\ _" and "¥", a Brazilian one's, F13 to F15.
/// Through REROLL's own KeyImage and InputController, with stand-in caps. No game data.
/// KATAMARI_CONTRACT_PICTURES=folder writes the pictures there.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/key_pictures_contract.tscn
public partial class KeyPicturesContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    int checks;
    readonly List<string> wrong = new();
    void Check(bool condition, string label) { checks++; if (!condition) wrong.Add(label); GD.Print((condition ? "  ok " : "  WRONG ") + label); }

    public override void _Ready()
    {
        var (mac, here, source) = (NativeInputBackend.Mac, KeyboardPicture.Here, PcKeyLayout.Source);
        try
        {
            foreach (var maker in OperatingSystem.IsMacOS() ? new[] { Maker.Mac, Maker.Windows, Maker.Linux } : new[] { Maker.Windows, Maker.Linux }) Everything(maker);
            Extra();
            FrenchM();
            if (wrong.Count > 0) throw new Exception(string.Join("; ", wrong));
            GD.Print($"key-pictures-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("key-pictures-contract: FAIL " + e); GetTree().Quit(1); return; }
        finally { (NativeInputBackend.Mac, KeyboardPicture.Here, PcKeyLayout.Source) = (mac, here, source); }
        GetTree().Quit();
    }

    static void Set(object target, string field, object value) => target.GetType().GetField(field, Inside).SetValue(target, value);

    static InputController input;

    // By name, so that the public build's names-only reference needs no more of REROLL's.
    static object Call(object target, string method, KeyCode key) => target.GetType().GetMethod(method, new[] { typeof(KeyCode) }).Invoke(target, new object[] { key });
    static Picture Art(KeyImage image, KeyCode key) => (Picture)Call(image, "GetKeyTexture", key);
    static UnityEngine.Sprite Icon(KeyImage image, KeyCode key) => (UnityEngine.Sprite)Call(image, "GetKeySprite", key);
    static bool Accepts(KeyCode key) => (bool)Call(input, "CheckKeyCode", key);

    /// A start of the game: REROLL's KeyImage with its pictures loaded.
    static KeyImage Start(Maker maker, string layout = "US")
    {
        KeyboardPicture.Here = maker;
        NativeInputBackend.Mac = maker == Maker.Mac;
        var (plain, shifted, japanese) = PcLayouts.Known[layout];
        PcKeyLayout.Pretend(plain, shifted, japanese);
        T Add<T>() where T : UnityEngine.MonoBehaviour
        {
            var holder = new UnityEngine.GameObject(typeof(T).Name);
            holder.SetActive(false);
            var made = holder.AddComponent<T>();
            if (typeof(SingletonMonoBehaviour<T>).IsAssignableFrom(typeof(T))) typeof(SingletonMonoBehaviour<T>).GetField("instance", Inside).SetValue(null, made);
            return made;
        }
        Add<GlobalWork>().language = DefineEnum.LANGUAGE.ENGLISH;
        input = Add<InputController>();
        var image = Add<KeyImage>();
        var (square, wide) = (MacKeysContract.Cap(false, new(155, 56, 10, 48)), MacKeysContract.Cap(true, new(120, 56, 80, 48)));
        var caps = Enumerable.Repeat(square, 100).ToArray();
        caps[79] = wide; // Return
        foreach (var language in new[] { "JP", "EN", "DE" }) Set(image, language, caps);
        typeof(KeyImage).GetMethod("Setup", Inside).Invoke(image, null);
        return image;
    }

    /// What the game gets when Godot tells of this key.
    static KeyCode Pressed(Key key, KeyLocation side = KeyLocation.Unspecified)
    {
        var backend = new NativeInputBackend();
        using var press = new InputEventKey { Keycode = key, PhysicalKeycode = key, Location = side, Pressed = true };
        backend.HandleEvent(press, 720);
        HeldKeys.LetGo();
        return Enum.GetValues<KeyCode>().FirstOrDefault(code => backend.GetKeyDown(code));
    }

    void Everything(Maker maker)
    {
        var image = Start(maker);
        var keys = Enum.GetValues<Key>().Concat(Enumerable.Range(33, 94).Select(letter => (Key)letter)).Distinct();
        var accepted = keys.Select(key => Pressed(key)).Where(code => code != KeyCode.None && Accepts(code)).Distinct().ToList();
        var none = accepted.Where(code => Icon(image, code) == null || Art(image, code) == null).ToList();
        Check(accepted.Count > 60 && none.Count == 0, $"{maker}: {accepted.Count} keys can be assigned, {none.Count} of them a white box: {string.Join(" ", none)}");
    }

    /// A French keyboard's M, kept as "Comma" in Chef's choice (KeyChoices.Kept): the picture is M's too.
    void FrenchM()
    {
        var image = Start(Maker.Windows, "French");
        var caps = (Dictionary<KeyCode, Picture>)typeof(KeyImage).GetField("textureList", Inside).GetValue(image);
        (caps[KeyCode.M], caps[KeyCode.Comma]) = (MacKeysContract.Cap(false, new(155, 56, 10, 48)), MacKeysContract.Cap(false, new(150, 56, 20, 48)));
        Set(input, "keyboardLayout", InputController.eKeyboardLayout.AZERTY);
        typeof(InputController).GetField("keyImage", Inside | BindingFlags.Public).SetValue(input, image);
        foreach (var key in new[] { KeyCode.M, KeyCode.Comma })
        {
            typeof(InputController).GetMethod("SetKeyboardMap").Invoke(input, new object[] { (int)KeyMap.StickLeftUp, key });
            Check(ReferenceEquals(typeof(InputController).GetMethod("GetIconTextureKeyboard").Invoke(input, new object[] { KeyMap.StickLeftUp, InputController.eKeyboradInputType.Game }), caps[key]), $"French: {key} chosen has {key}'s picture");
        }
    }

    static bool Same(Picture one, Picture other) => MacKeysContract.Pixels(one).AsSpan().SequenceEqual(MacKeysContract.Pixels(other));

    /// The keys a US keyboard hasn't, by what Godot 4.8 calls them (key_mapping_macos.mm, and the table in its
    /// Windows template), and what their pictures have on them; null where the game gets no key, so none can be assigned.
    void Extra()
    {
        var folder = System.Environment.GetEnvironmentVariable("KATAMARI_CONTRACT_PICTURES");
        void Key(Maker maker, string layout, string name, Key key, string print, string called)
        {
            var image = Start(maker, layout);
            var code = Pressed(key);
            string label = $"{maker}, {layout}: {name}";
            if (print == null) { Check(code == KeyCode.None || !Accepts(code), label + " can't be assigned"); return; }
            var picture = Art(image, code);
            Check(Accepts(code) && picture != null && Icon(image, code)?.texture == picture && MacKeycaps.Printed(code) == print, $"{label} has a picture of {print}");
            Check(MacKeyNames.KeyName(code, code.ToString()) == called, $"{label} is called {called} in sentences");
            if (picture == null) return;
            var empty = Art(image, print.Length > 3 ? KeyCode.Return : KeyCode.I);
            Check(picture.width == empty.width && picture.height == empty.height && !Same(picture, empty), $"{label}: on REROLL's cap");
            if (string.IsNullOrEmpty(folder)) return;
            using var pixels = picture.BottomRowFirst();
            pixels.FlipY();
            pixels.SavePng(System.IO.Path.Combine(folder, $"{maker}-{layout}-{code}.png"));
        }
        const string beside = "the key left of the bottom letters";
        foreach (var layout in new[] { "German", "French", "Spanish" })
        {
            Key(Maker.Windows, layout, beside, Godot.Key.Less, "<", "Less");
            var image = Start(Maker.Windows, layout);
            Check(Art(image, KeyCode.Pipe) is { } pipe && Art(image, KeyCode.Less) is { } less && Same(pipe, less), $"{layout}: < it is, drawn");
        }
        foreach (var layout in new[] { "Brazilian", "Polish", "Czech", "Russian" }) Key(Maker.Windows, layout, beside, Godot.Key.Bar, "\\", "Backslash");
        // Windows calls a British one OEM_5, as the US "\" and the yen key, not OEM_102: a key the game refuses.
        Key(Maker.Windows, "UK", beside, Godot.Key.Backslash, null, null);
        Key(Maker.Windows, "Japanese", "the \\ _ key", Godot.Key.Bar, "\\", "Backslash");
        // The yen key and 半/全 are ones the game refuses; the three beside the space bar, the Korean ones, the Brazilian
        // / and number pad comma have no name in Godot.
        Key(Maker.Windows, "Japanese", "¥", Godot.Key.Backslash, null, null);
        Key(Maker.Windows, "Japanese", "半/全", Godot.Key.Quoteleft, null, null);
        Key(Maker.Windows, "Japanese", "変換 and the like", Godot.Key.Unknown, null, null);
        Key(Maker.Linux, "German", beside, Godot.Key.Less, "<", "Less");
        foreach (var maker in new[] { Maker.Windows, Maker.Linux, Maker.Mac }.Where(maker => maker != Maker.Mac || OperatingSystem.IsMacOS()))
        {
            Key(maker, "US", "the menu key", Godot.Key.Menu, null, null);
            Key(maker, "US", "F13", Godot.Key.F13, "F13", "F13");
            Key(maker, "US", "F15", Godot.Key.F15, "F15", "F15");
            Key(maker, "US", "Help", Godot.Key.Help, "Help", "Help");
        }
        Key(Maker.Linux, "US", "Print Screen", Godot.Key.Print, "PrtSc", "Print");
        PcKeyLayout.Source = () => null;
        Check(MacKeycaps.Printed(KeyCode.Pipe) == "|" && MacKeyNames.KeyName(KeyCode.Pipe, "Pipe") == "Pipe", "Windows, an unknown layout: |");
        KeyboardPicture.Here = Maker.Windows;
        PcKeyLayout.Pretend(new string('·', 50), new string('·', 50), false);
        Check(MacKeycaps.Printed(KeyCode.Pipe) == "|", "and where the key types nothing");
        PcKeyLayout.Pretend(new string('ù', 50), new string('Ù', 50), false);
        Check(MacKeycaps.Printed(KeyCode.Pipe) == "Ù" && MacKeyNames.KeyName(KeyCode.Pipe, "Pipe") == "Ù", "a letter (Canadian French): its capital");

        if (!OperatingSystem.IsMacOS()) return;
        Key(Maker.Mac, "US", "the key left of the bottom letters, German", Godot.Key.Less, "<", "Less");
        Key(Maker.Mac, "US", "the same, British", Godot.Key.Quoteleft, null, null);
        Key(Maker.Mac, "US", "the key left of 1, German", Godot.Key.Asciicircum, "^", "Caret");
        Key(Maker.Mac, "US", "the same, British (§)", Godot.Key.Section, null, null);
        Key(Maker.Mac, "US", "the _ key, Japanese", Godot.Key.Underscore, "_", "Underscore");
        Key(Maker.Mac, "US", "¥", Godot.Key.Yen, null, null);
        Key(Maker.Mac, "US", "英数", Godot.Key.JisEisu, null, null);
        Key(Maker.Mac, "US", "かな", Godot.Key.JisKana, null, null);
        // The number pad's comma is the comma, which has REROLL's own picture.
        Check(Art(Start(Maker.Mac), Pressed(Godot.Key.Comma)) != null, "Mac, Japanese: the number pad's comma");
        var mac = Start(Maker.Mac);
        Check(!Same(Art(mac, KeyCode.Underscore), Art(mac, KeyCode.Minus)) && Lowest(Art(mac, KeyCode.Underscore)) > 90, "_ is at the foot of its cap, not a -");
        Accented();
        InputMethod();
    }

    /// A Mac's key that types no plain character counts as the US key in its place: the picture and the name are its own.
    void Accented()
    {
        var own = MacKeyLayout.Layout;
        try
        {
            foreach (var (layout, place, label) in new[]
            {
                ("German", Key.Bracketleft, "Ü"), ("SwissGerman", Key.Bracketleft, "Ü"), ("Swedish-Pro", Key.Bracketleft, "Å"), ("Danish", Key.Bracketleft, "Å"), ("Norwegian", Key.Bracketleft, "Å"),
                ("Italian-Pro", Key.Bracketleft, "È"), ("Swedish-Pro", Key.Bracketright, "¨"), ("Turkish-QWERTY-PC", Key.Bracketleft, "Ğ"),
            })
            {
                var image = Start(Maker.Mac);
                MacKeyLayout.Layout = "com.apple.keylayout." + layout;
                if (MacKeyLayout.Own("ANSI") == null) { GD.Print($"  {layout} isn't on this Mac"); continue; }
                var backend = new NativeInputBackend();
                using var press = new InputEventKey { Keycode = (Key)label[0], PhysicalKeycode = place, KeyLabel = (Key)label[0], Pressed = true };
                backend.HandleEvent(press, 720);
                HeldKeys.LetGo();
                var code = Enum.GetValues<KeyCode>().FirstOrDefault(key => backend.GetKeyDown(key));
                Check(code == (KeyCode)(int)place && Accepts(code), $"Mac, {layout}: the {label} key can be assigned, as {code}");
                var rerolls = Art(image, KeyCode.I);
                var picture = Art(image, code);
                Check(MacKeycaps.Printed(code) == label && picture != null && !Same(picture, rerolls) && Icon(image, code)?.texture == picture, $"Mac, {layout}: its picture shows {label} ({MacKeycaps.Printed(code)})");
                Check(ReferenceEquals(Art(image, code), picture), $"Mac, {layout}: drawn once");
                Check(MacKeyNames.KeyName(code, code.ToString()) == label, $"Mac, {layout}: it is called {MacKeyNames.KeyName(code, code.ToString())}");
                if (System.Environment.GetEnvironmentVariable("KATAMARI_CONTRACT_PICTURES") is { Length: > 0 } folder && picture != null)
                {
                    using var pixels = picture.BottomRowFirst();
                    pixels.FlipY();
                    pixels.SavePng(System.IO.Path.Combine(folder, $"Mac-{layout}-{code}.png"));
                }
                foreach (var plain in new[] { "US", "Russian" })
                {
                    MacKeyLayout.Layout = "com.apple.keylayout." + plain;
                    Check(ReferenceEquals(Art(image, code), rerolls) && Icon(image, code)?.texture == rerolls && MacKeyNames.KeyName(code, code.ToString()) == code.ToString(), $"    and after a change to {plain} it is REROLL's {code} again");
                }
            }
        }
        finally { MacKeyLayout.Layout = own; }
    }

    /// A Japanese keyboard has its signs in other places. With an input method on, Godot names a key by its US place.
    void InputMethod()
    {
        var (own, type) = (MacKeyLayout.Layout, MacKeyboard.Type);
        try
        {
            foreach (var (shape, layout, place, label) in new[]
            {
                ("JIS ", "inputmethod.Kotoeri.RomajiTyping.Japanese", KeyCode.LeftBracket, "@"), ("JIS ", "inputmethod.Kotoeri.RomajiTyping.Japanese", KeyCode.RightBracket, "["),
                ("JIS ", "inputmethod.Kotoeri.RomajiTyping.Japanese", KeyCode.Slash, "/"), ("JIS ", "keylayout.ABC", KeyCode.LeftBracket, "["),
                ("ANSI", "inputmethod.Kotoeri.RomajiTyping.Japanese", KeyCode.LeftBracket, "["), ("ANSI", "inputmethod.Kotoeri.RomajiTyping.Japanese", KeyCode.RightBracket, "]"),
            })
            {
                (MacKeyLayout.Layout, MacKeyboard.Type) = (own, type);
                var image = Start(Maker.Mac);
                var us = Art(image, place);
                MacKeyboard.Type = () => shape;
                MacKeyLayout.Layout = "com.apple." + layout;
                if (MacKeyLayout.Read(shape)[(char)KeyCode.LeftBracket].Main != (shape == "JIS " ? "@" : "[")) { GD.Print($"  {layout} isn't on this Mac"); continue; }
                bool changes = label != ((char)place).ToString();
                Check(MacKeycaps.Printed(place) == label && Same(Art(image, place), us) != changes, $"Mac, {shape} {layout}: the key right of P or its neighbour, {place}, shows {MacKeycaps.Printed(place)}, not {label}");
                Check(MacKeyNames.KeyName(place, place.ToString()) == (changes ? ((KeyCode)label[0]).ToString() : place.ToString()), $"    and is called {MacKeyNames.KeyName(place, place.ToString())}");
            }
        }
        finally { (MacKeyLayout.Layout, MacKeyboard.Type) = (own, type); }
    }

    /// The first row from the top with white in it.
    static int Lowest(Picture picture)
    {
        using var image = picture.BottomRowFirst();
        image.FlipY();
        for (int y = 24; y < 136; y++)
            for (int x = 110; x < 210; x++)
                if (image.GetPixel(x, y) is { R: > .8f, A: > .8f }) return y;
        return 0;
    }
}
