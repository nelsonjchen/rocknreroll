using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using MyGame;
using MyGame.InputStatus;
using KeyCode = UnityEngine.KeyCode;
using Layout = MyGame.InputController.eKeyboardLayout;

namespace KatamariReroll.Tests;

/// Which of REROLL's three key sets a keyboard gets (Win32Window.LayoutByKeys), and that the keys a player
/// chose stay the same keys when that changed (Host/KeyChoices), through REROLL's own save and load of
/// Setting/input.setting. No game data.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/key_layouts_contract.tscn
public partial class KeyLayoutsContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    /// What each letter's place on a US keyboard types.
    static Func<Key, Key> Letters(string typed) => place => place is >= Key.A and <= Key.Z ? (Key)typed[(int)(place - Key.A)] : place;
    static readonly string Us = "ABCDEFGHIJKLMNOPQRSTUVWXYZ", Qwertz = Us.Replace('Y', '-').Replace('Z', 'Y').Replace('-', 'Z');
    static readonly string Azerty = "QBCDEFGHIJKL,NOPARSTUVZXYW";
    static Func<Key, Key> Windows(string name)
    {
        var row = PcLayouts.Known[name].Plain.ToUpperInvariant();
        return place => KeyLegends.Places.IndexOf((char)place) is >= 0 and var at && row[at] < 128 ? (Key)row[at] : place;
    }

    public override void _Ready()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-key-layouts-" + Guid.NewGuid().ToString("N"));
        try
        {
            System.IO.Directory.CreateDirectory(folder); UnityEngine.Application.UserRoot = folder;
            Sets();
            Switched();
            Choices();
            FromReroll();
            OwnKeys();
            GD.Print($"KeyLayoutsContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr("FAIL " + e); GetTree().Quit(1); }
        finally { System.IO.Directory.Delete(folder, true); }
    }

    static Layout Judge(Func<Key, Key> typed) => Win32Window.LayoutByKeys(typed) switch { "fr" => Layout.AZERTY, "de" => Layout.QWERTZ, _ => Layout.QWERTY };

    void Sets()
    {
        // As REROLL's own list of Windows layouts has them.
        foreach (var (name, set) in new[] { ("US", Layout.QWERTY), ("UK", Layout.QWERTY), ("Japanese", Layout.QWERTY), ("Spanish", Layout.QWERTY), ("Brazilian", Layout.QWERTY), ("Polish", Layout.QWERTY), ("Russian", Layout.QWERTY), ("German", Layout.QWERTZ), ("French", Layout.AZERTY) })
            Check(Judge(Windows(name)) == set, $"Windows, {name}: {set}, as in REROLL");
        Check(Judge(Letters(Azerty)) == Layout.AZERTY, "Belgian (AZERTY's letters): AZERTY, as in REROLL");
        foreach (var (name, letters, set) in new[] { ("Canadian French", Us, "en"), ("Swiss French", Qwertz, "de"), ("French", Azerty, "fr") })
            Check(Win32Window.LayoutOn(false, true, Letters(letters), () => "fr") == set && Win32Window.LayoutOn(true, false, Letters(letters), () => "fr") == set && Win32Window.LayoutOn(false, false, Letters(letters), () => "fr") == "fr",
                $"{name}: Windows and the Mac go by the letters, others by the language");
        Check(Judge(Letters(Us)) == Layout.QWERTY, "Canadian French (a US keyboard's letters): QWERTY, as in REROLL");
        Check(Judge(Letters(Qwertz)) == Layout.QWERTZ, "Swiss French (a German keyboard's letters): QWERTZ, by its keys");
    }

    /// The Key Assignment screen opens, with this keyboard's layout active. Its rows are left out: they need the scene.
    static void Open(InputController input, string layout)
    {
        Win32Window.Pretended = layout;
        typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Inside).SetValue(null, input);
        var holder = new UnityEngine.GameObject("keys");
        holder.SetActive(false);
        var screen = holder.AddComponent(typeof(InputController).Assembly.GetType("SubSceneKeyboardConfig")); // by name: the names-only stub hasn't it
        screen.GetType().GetField("keycode", Inside).SetValue(screen, Array.Empty<KeyMap>());
        screen.GetType().GetMethod("SetUI", Inside).Invoke(screen, null);
    }

    /// The layout is changed while the game runs, then keys are chosen.
    void Switched()
    {
        int up = (int)KeyMap.StickLeftUp, left = (int)KeyMap.StickLeftLeft;
        var singleton = typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Inside);
        var before = singleton.GetValue(null);
        try
        {
            foreach (var preset in new[] { "chef", "original" })
            {
                GameSettings.TrySet("preset", preset);
                bool chef = preset == "chef";
                foreach (var (from, to, name, one, two) in new[] { (Layout.QWERTY, Layout.AZERTY, "fr", KeyCode.Z, KeyCode.Q), (Layout.AZERTY, Layout.QWERTY, "en", KeyCode.W, KeyCode.A), (Layout.QWERTY, Layout.QWERTZ, "de", KeyCode.Z, KeyCode.Q) })
                {
                    var input = Start(from);
                    Open(input, name);
                    input.SetKeyboardMap(up, one); input.SetKeyboardMap(left, two);
                    var chosen = Keys(input);
                    Check(chosen[up] == one && chosen[left] == two, $"{preset}: {from}, changed to {to} in the game: {one} and {two} chosen");
                    input.SaveSetting();
                    input = Start(to); input.LoadSetting();
                    Check(Keys(input).SequenceEqual(chosen) == chef, $"    after the next start {(chef ? "they are the same keys" : "they are others, as in REROLL")} ({Text(Keys(input))})");
                }

                // To a French one, and its M and comma chosen: REROLL keeps one under the other's name.
                if (chef)
                {
                    var input = Start(Layout.QWERTY);
                    Open(input, "fr");
                    input.SetKeyboardMap(up, KeyCode.M); input.SetKeyboardMap(left, KeyCode.Comma);
                    var chosen = Keys(input);
                    Check(chosen[up] == KeyCode.M && chosen[left] == KeyCode.Comma, $"{preset}: changed to French in the game: M and the comma chosen");
                    input.SaveSetting();
                    input = Start(Layout.AZERTY); input.LoadSetting();
                    Check(Keys(input).SequenceEqual(chosen), $"    after the next start they are the same keys ({Text(Keys(input))})");
                    Open(input, "en");
                    Check(Keys(input)[up] != Keys(input)[left], $"    back on a US one in the game they are still two keys ({Text(Keys(input))})");
                }

                // A choice stays in its place on the keyboard when the layout changes between two games, as in REROLL.
                var french = Start(Layout.AZERTY);
                french.SetKeyboardMap(up, KeyCode.A); french.SetKeyboardMap(left, KeyCode.T); french.SaveSetting();
                french = Start(Layout.QWERTY); french.LoadSetting();
                Check(Keys(french)[up] == KeyCode.Q && Keys(french)[left] == KeyCode.T, $"{preset}: chosen on a French keyboard, played on a US one: the same places");
                Open(french, "en");
                Check(Keys(french)[up] == KeyCode.Q && Keys(french)[left] == KeyCode.T, $"{preset}: opening the screen changes nothing");
            }

            // A file that can only be read the old way (AZERTY's M) goes on so.
            GameSettings.TrySet("preset", "chef");
            var old = typeof(KeyChoices).GetField("asBefore", Inside);
            var languageBefore = KeyChoices.LanguageBefore;
            try
            {
                KeyChoices.LanguageBefore = () => "nl";
                var belgian = Start(Layout.QWERTY); belgian.SetKeyboardMap(up, KeyCode.M); belgian.SetKeyboardMap(left, KeyCode.Q); var kept = Keys(belgian);
                old.SetValue(null, true); belgian.SaveSetting();
                belgian = Start(Layout.AZERTY); belgian.LoadSetting();
                Open(belgian, "fr");
                Check(Keys(belgian).SequenceEqual(kept), "Belgian Dutch with M chosen in an old build: opening the screen changes nothing");
            }
            finally { KeyChoices.LanguageBefore = languageBefore; old.SetValue(null, false); }
        }
        finally { Win32Window.Pretended = null; singleton.SetValue(null, before); GameSettings.TrySet("preset", "chef"); }
    }

    static readonly FieldInfo map = typeof(InputController).GetField("KeyMapKeybord", Inside), judged = typeof(InputController).GetField("keyboardLayout", Inside);
    static readonly MethodInfo played = typeof(InputController).GetMethod("ChangeKeyCode_KeyboardType", Inside);

    /// A start of the game with this keyboard.
    static InputController Start(Layout layout)
    {
        var input = (InputController)Activator.CreateInstance(typeof(InputController), nonPublic: true);
        input.KeyboardInitialize();
        judged.SetValue(input, layout);
        typeof(InputController).GetField("userdatastore", Inside).SetValue(input, new Rewired.Data.UserDataStore_MCGame());
        var pads = (InputPadBase[])typeof(InputController).GetField("gamePad", Inside).GetValue(input);
        var holder = new UnityEngine.GameObject("pads");
        for (int i = 0; i < pads.Length; i++) pads[i] = holder.AddComponent<InputPadRewired>();
        return input;
    }

    /// The keys the player presses, by control.
    static KeyCode[] Keys(InputController input) => ((KeyCode[])map.GetValue(input)).Select(key => (KeyCode)played.Invoke(input, new object[] { key })).ToArray();
    static string Text(IEnumerable<KeyCode> keys) => string.Join(" ", keys.Where(key => key != KeyCode.None));

    void Choices()
    {
        var languageBefore = KeyChoices.LanguageBefore;
        var old = typeof(KeyChoices).GetField("asBefore", Inside); // set, SaveSetting writes the file of a build before the change
        int right = (int)KeyMap.StickRightUp, up = (int)KeyMap.StickLeftUp, left = (int)KeyMap.StickLeftLeft;
        try
        {
            foreach (var (keyboard, language, before, now) in new[]
            {
                ("Canadian French", "fr", Layout.AZERTY, Layout.QWERTY), ("Swiss French", "fr", Layout.AZERTY, Layout.QWERTZ),
                ("Belgian Dutch", "nl", Layout.QWERTY, Layout.AZERTY), ("Czech", "cs", Layout.QWERTY, Layout.QWERTZ),
                ("French", "fr", Layout.AZERTY, Layout.AZERTY), ("German", "de", Layout.QWERTZ, Layout.QWERTZ), ("US", "en", Layout.QWERTY, Layout.QWERTY),
            })
            {
                KeyChoices.LanguageBefore = () => language;
                // Nothing chosen: the right set.
                var input = Start(before); old.SetValue(null, true); input.SaveSetting();
                input = Start(now); input.LoadSetting();
                Check(Keys(input).SequenceEqual(Keys(Start(now))), $"{keyboard}, no key chosen: {now}'s keys");

                // Chosen in the old build: the same keys, also after the next save and start.
                input = Start(before);
                foreach (var (control, key) in new[] { (up, KeyCode.W), (left, KeyCode.A), (right, KeyCode.Y), ((int)KeyMap.X, KeyCode.Z), ((int)KeyMap.L1, KeyCode.Q) }) input.SetKeyboardMap(control, key);
                var chosen = Keys(input);
                Check(chosen[up] == KeyCode.W && chosen[left] == KeyCode.A && chosen[right] == KeyCode.Y, $"{keyboard}: W, A and Y chosen");
                old.SetValue(null, true); input.SaveSetting();
                for (int start = 1; start <= 3; start++)
                {
                    input = Start(now); input.LoadSetting();
                    Check(Keys(input).SequenceEqual(chosen), $"{keyboard}, start {start}: the player's own keys stay ({Text(Keys(input))}; chosen {Text(chosen)})");
                    if (start > 1) input.SaveSetting();
                }

                // Chosen in this build.
                input = Start(now); input.LoadSetting(); input.SetKeyboardMap(up, KeyCode.T); chosen = Keys(input); input.SaveSetting();
                input = Start(now); input.LoadSetting();
                Check(Keys(input).SequenceEqual(chosen) && chosen[up] == KeyCode.T, $"{keyboard}: and a key chosen now");
            }

            // REROLL can't save AZERTY's M, so this player's keyboard stays what it was.
            KeyChoices.LanguageBefore = () => "nl";
            var belgian = Start(Layout.QWERTY); belgian.SetKeyboardMap(up, KeyCode.M); belgian.SetKeyboardMap(left, KeyCode.Q); var kept = Keys(belgian);
            old.SetValue(null, true); belgian.SaveSetting();
            for (int start = 1; start <= 2; start++)
            {
                belgian = Start(Layout.AZERTY); belgian.LoadSetting();
                Check(Keys(belgian).SequenceEqual(kept), $"Belgian Dutch with M chosen, start {start}: every key stays");
                belgian.SaveSetting();
            }
            belgian.DefaultKeyboardMap(); belgian.SaveSetting();
            belgian = Start(Layout.AZERTY); belgian.LoadSetting();
            Check(Keys(belgian).SequenceEqual(Keys(Start(Layout.AZERTY))), "and going back to the default keys gives AZERTY's");
        }
        finally { KeyChoices.LanguageBefore = languageBefore; old.SetValue(null, false); }
    }

    static string Crypted(InputController input, string how, string text) => (string)typeof(InputController).GetMethod(how).Invoke(input, new object[] { text });

    /// The file as REROLL writes it: the keys, and a store for pads, with nothing of ours in either.
    static void AsReroll(InputController input)
    {
        const string name = "Setting/input.setting";
        var file = System.Text.Json.Nodes.JsonNode.Parse(Crypted(input, "Decrypt", System.Text.Encoding.UTF8.GetString(FileManager.Instance.Read(FileManager.SaveTemporaryPath, name))).TrimEnd('\0'));
        var (keys, values) = (file["keys"].AsArray(), file["values"].AsArray());
        for (int i = keys.Count - 1; i >= 0; i--)
            if ((string)keys[i] == "rewired") values[i] = "{\"keys\":[],\"values\":[]}";
            else if ((string)keys[i] != "keyboard") { keys.RemoveAt(i); values.RemoveAt(i); }
        FileManager.Instance.Write(FileManager.SaveTemporaryPath, name, System.Text.Encoding.UTF8.GetBytes(Crypted(input, "Encrypt", file.ToJsonString())));
    }

    /// Setting/input.setting copied over from REROLL on a PC. REROLL took a Canadian French keyboard for a US one, as we do.
    void FromReroll()
    {
        var languageBefore = KeyChoices.LanguageBefore;
        try
        {
            foreach (var (keyboard, layout) in new[] { ("Canadian French", Layout.QWERTY), ("French", Layout.AZERTY) })
            {
                KeyChoices.LanguageBefore = () => "fr";
                var input = Start(layout);
                input.SetKeyboardMap((int)KeyMap.R1, KeyCode.F);
                var chosen = Keys(input);
                input.SaveSetting();
                AsReroll(input);
                for (int start = 1; start <= 2; start++)
                {
                    input = Start(layout); input.LoadSetting();
                    Check(Keys(input).SequenceEqual(chosen), $"{keyboard}, keys from REROLL on a PC, start {start}: they stay ({Text(Keys(input))}; chosen {Text(chosen)})");
                    input.SaveSetting();
                }
            }
        }
        finally { KeyChoices.LanguageBefore = languageBefore; }
    }

    /// What the Key Assignment screen takes for a key pressed on these keyboards. `Pressed` is that screen's own order.
    void OwnKeys()
    {
        // By name: the names-only stub has neither.
        static object Ask(InputController input, string what, params object[] with) => typeof(InputController).GetMethod(what).Invoke(input, with);
        static bool Takes(InputController input, KeyCode key) => (bool)Ask(input, "CheckKeyCode", key);
        static int? Pressed(InputController input, KeyMap control, KeyCode key)
        {
            if (!Takes(input, key)) return null;
            int other = (int)Ask(input, "CheckKeyboardMap", (int)control, key);
            input.SetKeyboardMap((int)control, key);
            return other;
        }
        static KeyCode Key(InputController input, KeyMap control) => Keys(input)[(int)control];
        foreach (var preset in new[] { "chef", "original" })
        {
            GameSettings.TrySet("preset", preset);
            bool chef = preset == "chef";

            // A German keyboard: Y is L2's own key and may come back to it. Z is the fixed Y button's there.
            var german = Start(Layout.QWERTZ);
            Check(Key(german, KeyMap.L2) == KeyCode.Y && Key(german, KeyMap.Y) == KeyCode.Z, $"{preset}, German: L2 is Y and the fixed button Z");
            Pressed(german, KeyMap.L2, KeyCode.P);
            Check(Pressed(german, KeyMap.L2, KeyCode.Y) != null == chef && Key(german, KeyMap.L2) == (chef ? KeyCode.Y : KeyCode.P), $"{preset}, German: Y {(chef ? "goes back to L2" : "is refused, as in REROLL")}");
            Pressed(german, KeyMap.L1, KeyCode.Z);
            Check(Key(german, KeyMap.Y) == KeyCode.Z == chef, $"{preset}, German: Z {(chef ? "is refused" : "takes the fixed button's place, as in REROLL")}");
            foreach (var layout in new[] { Layout.QWERTY, Layout.AZERTY })
            {
                var input = Start(layout);
                Check(!Takes(input, KeyCode.Y) && !Takes(input, KeyCode.X) && !Takes(input, KeyCode.V) && Takes(input, KeyCode.Z) && Takes(input, KeyCode.M) && Takes(input, KeyCode.Comma), $"{preset}, {layout}: Y, X and V are refused as ever");
            }

            // A French one: M is M, also next to the comma and after a restart.
            var french = Start(Layout.AZERTY);
            Pressed(french, KeyMap.StickLeftUp, KeyCode.M);
            Check(Key(french, KeyMap.StickLeftUp) == (chef ? KeyCode.M : KeyCode.Comma), $"{preset}, French: M chosen is {Key(french, KeyMap.StickLeftUp)}");
            Check(Pressed(french, KeyMap.L1, KeyCode.Comma) is { } taken && (chef ? taken == -1 : taken == (int)KeyMap.StickLeftUp) && Key(french, KeyMap.L1) == KeyCode.Comma, $"{preset}, French: the comma is a key of its own: {Key(french, KeyMap.L1)}");
            if (!chef) continue;
            Check(Pressed(french, KeyMap.R1, KeyCode.M) == (int)KeyMap.StickLeftUp && Key(french, KeyMap.R1) == KeyCode.M && Key(french, KeyMap.StickLeftUp) == KeyCode.E, "chef, French: M a second time changes places");
            var chosen = Keys(french);
            Check(chosen.Where(key => key != KeyCode.None).Distinct().Count() == chosen.Count(key => key != KeyCode.None), "chef, French: no key twice");
            french.SaveSetting();
            french = Start(Layout.AZERTY); french.LoadSetting();
            Check(Keys(french).SequenceEqual(chosen), "chef, French: the same after a restart");
        }
        GameSettings.TrySet("preset", "chef");
    }
}
