using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using MyGame;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: the King's first talk read from the first page to the last through the game's own
/// MsgSys (sCreateData, sTimer) with stand-in words, on a keyboard, on controllers and changing between them,
/// in all six languages; the switch, US mode and PS2-faithful mode; and that KingLinesText fits the balloon.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/king_lines_contract.tscn
public partial class KingLinesContract : Node
{
    readonly HashSet<string> failures = new();
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) failures.Add(label); }

    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static FieldInfo Field(Type type, string name) => type.GetField(name, Any) ?? throw new MissingFieldException(type.Name, name);
    static T Get<T>(object owner, string name) => (T)Field(owner.GetType(), name).GetValue(owner);
    static void Set(object owner, string name, object value) => Field(owner.GetType(), name).SetValue(owner, value);

    // @TUTO_A_1's shape: 13 pages, a face before some. The words are stand-ins; page 7 has a first line that page
    // 6 leads into (none in Japanese), and page 11 names a button and the device.
    const string Talk = "$c?1&1&h%b@mKG_O_TTR_001@@mKG_O_TTR_002@@mKG_O_TTR_003@&s@mKG_O_TTR_004@&n@mKG_O_TTR_005@@mKG_O_TTR_006@&s@mKG_O_TTR_007@"
        + "@mKG_O_TTR_008@&a@mKG_O_TTR_009@&n@mKG_O_TTR_010@@mKG_O_TTR_011@&s@mKG_O_TTR_012@&n@mKG_O_TTR_013@";
    const int AllPages = 13, First = 6;
    static string Stand(int page, bool japanese) => page switch
    {
        6 => japanese ? "Shaking?" : "But first,\nshaking?",
        10 => "Turn it off with\n{2} on {1}.",
        _ => $"Page {page + 1}.",
    };
    static readonly string[] Faces = { "0", "0", "0", "2", "0", "0", "2", "2", "1", "0", "0", "2", "0" };

    // A device, and what page 11 calls its button.
    sealed record Device(string Name, string Guid, string Back);
    static readonly Device Keys = new(null, null, null);
    static readonly Device Xbox = new("Xbox 360 Controller", "030000005e0400008e02000000010000", "UI_SYS_168"),
        DualShock4 = new("PS4 Controller", "030000004c050000cc09000000010000", "UI_SYS_191"),
        Sixaxis = new("PS3 Controller", "03007a2e4c0500006802000000016800", "SELECT");

    MsgSys talk;
    GlobalWork work;
    InputPadRewired hand;
    readonly Dictionary<Device, Joystick> plugged = new();

    public override void _Ready()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rocknreroll-king-lines-" + Guid.NewGuid().ToString("N"));
        var saved = U.Application.UserRoot;
        try
        {
            Profile(folder, "{}");
            Build();
            Fits();
            Talks();
            Off(folder);
            foreach (var failure in failures.Take(20)) GD.PushError(failure);
            GD.Print(failures.Count == 0 ? $"KingLinesContract PASS {checks}" : $"KingLinesContract FAIL {failures.Count} of {checks}");
            GetTree().Quit(failures.Count == 0 ? 0 : 1);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { U.Application.UserRoot = saved; Directory.Delete(folder, true); }
    }

    static void Profile(string folder, string settings)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), settings);
        U.Application.UserRoot = folder;
    }

    void Build()
    {
        T Add<T>() where T : U.Component { var holder = new U.GameObject(typeof(T).Name); holder.SetActive(false); return holder.AddComponent<T>(); }
        work = Add<GlobalWork>();
        var input = Add<InputController>();
        Set(input, "gamePad", new InputPadBase[] { hand = Add<InputPadRewired>(), Add<InputPadRewired>() });
        Set(input, "KeyMapKeybordDefault", Get<U.KeyCode[]>(input, "KeyMapKeybord"));
        Set(hand, "player", ReInput.players.GetPlayer("Player0"));
        Field(typeof(SingletonMonoBehaviour<InputController>), "instance").SetValue(null, input);

        // REROLL's table, through its own OnEnable.
        var table = U.ScriptableObject.CreateInstance<Entity_king_text>();
        void Text(string id, Func<int, string> words) => table.list.Add(new() { TEXT_ID = id, SPEAKER = "", AUDIO_FILENAME = "", TEXT_DATA = Enumerable.Range(0, 7).Select(l => l == 6 ? "" : words(l)).ToList() });
        for (int page = 0; page < AllPages; page++) { int p = page; Text($"KG_O_TTR_{page + 1:D3}", l => Stand(p, l == 0)); }
        foreach (var id in new[] { "UI_SYS_140", "UI_SYS_168", "UI_SYS_191" }) Text(id, _ => id);
        Text("UI_SYS_185", _ => "SHARE"); Text("UI_SYS_270", _ => "Controller"); Text("UI_SYS_271", _ => "Keyboard");
        typeof(Entity_king_text).GetMethod("OnEnable", Any).Invoke(table, null);
        work.localKingText = table;

        talk = Add<MsgSys>();
        Set(talk, "gWork", work);
        Set(talk, "objWindowMouth", Array.Empty<U.GameObject>());
        talk.sMsgUnit = new MsgSys._MSGUNIT[1800];
    }

    void Use(Device device)
    {
        Set(hand, "isKeyboardActive", device == Keys);
        if (device == Keys) return;
        // One controller at a time: the one in the player's hands.
        foreach (var (other, joystick) in plugged.ToArray()) if (other != device) { ReInput.DisconnectTestJoystick(joystick); plugged.Remove(other); }
        if (!plugged.ContainsKey(device)) plugged[device] = ReInput.ConnectTestJoystick(new TouchGamepad(), device.Name, device.Guid);
    }

    // Reads the talk; `device` is what is in use when each page comes up. Returns what each page shows and his face.
    List<(string Words, string Face)> Read(int language, Func<int, Device> device, string script = Talk)
    {
        work.language = (LANGUAGE)language;
        Set(talk, "fontWidth", language == 0 ? 50 : 32);
        foreach (var name in new[] { "psCrtUnit", "u16LineCount", "u16DispPoint", "u16DispStartPoint", "u16DispLine", "u8Window", "u8Color", "u8KingFace", "u8KingMouth", "u8KingMouthOld", "u8Fade", "s16AutoTime", "s16AutoWait" }) Set(talk, name, 0);
        Set(talk, "u8Auto", 1);   // pages turn by themselves here: no press, King or sound to stand in for
        Set(talk, "u8Skip", 1);   // a letter a call
        Set(talk, "pu16Data", script);
        Use(device(0));
        talk.sCreateData();
        Set(talk, "u16EndDispPoint", Get<int>(talk, "u16Count") - 1);

        var pages = new List<(string, string)>();
        var timer = typeof(MsgSys).GetMethod("sTimer", Any);
        for (int calls = 0; calls < 5000; calls++)
        {
            int at = Get<int>(talk, "u16DispPoint");
            string code = talk.sMsgUnit[at].u16Code;
            if (code is "$w" or "@e")
            {
                int start = Get<int>(talk, "u16DispStartPoint");
                var units = talk.sMsgUnit.Skip(start).Take(at - start).ToArray();
                string words = string.Concat(units.Select(u => u.u16Code switch { "@n" => "\n", "@w" => "", "" => " ", _ => u.u16Code })).TrimEnd('\n');
                pages.Add((words, units.Length == 0 ? "" : units.Last(u => u.pAnim != null).u8KingFace.ToString()));
                int line = Get<int>(talk, "u16DispLine");
                Check(line == (pages.Count - 1) * (language == 0 ? 2 : 3), $"Page {pages.Count} is at line {line}");
                if (code == "@e") { Check(at == Get<int>(talk, "u16EndDispPoint"), $"The talk ends at its last unit"); return pages; }
                Use(device(pages.Count));
            }
            // MsgSys.gYm_MessageSystem
            if ((int)timer.Invoke(talk, null) != 0 && Get<int>(talk, "u16DispPoint") < Get<int>(talk, "u16EndDispPoint")) Set(talk, "u16DispPoint", Get<int>(talk, "u16DispPoint") + 1);
        }
        Check(false, "The talk never ends");
        return pages;
    }

    static string Plain(string words) => System.Text.RegularExpressions.Regex.Replace(words, @"\{[^{}]*\}", "");

    static string Expected(int language, int page, Device device)
    {
        if (page is < First or >= First + KingLinesText.Pages) return Stand(page, language == 0);
        if (device == Keys) return (page == First && language != 0 ? "But first,\n" : "") + Plain(KingLinesText.Keyboard[language][page - First]);
        return Stand(page, language == 0).Replace("{2}", device.Back).Replace("{1}", "Controller");
    }

    void Same(string label, int language, Func<int, Device> device)
    {
        var read = Read(language, device);
        Check(read.Count == AllPages, $"{label}: {read.Count} pages");
        for (int page = 0; page < Math.Min(read.Count, AllPages); page++)
        {
            string expected = Expected(language, page, device(page));
            Check(read[page].Words == expected, $"{label}, page {page + 1}: \"{read[page].Words}\", not \"{expected}\"");
            Check(read[page].Face == Faces[page], $"{label}, page {page + 1}: face {read[page].Face}, not {Faces[page]}");
        }
    }

    void Talks()
    {
        var random = new Random(7);
        var devices = new[] { Keys, Xbox, DualShock4, Sixaxis };
        for (int language = 0; language < 6; language++)
        {
            var name = ((LANGUAGE)language).ToString();
            foreach (var device in devices) Same($"{name}, {device.Name ?? "keyboard"}", language, _ => device);
            for (int change = 1; change < AllPages; change++)
            {
                int at = change;
                Same($"{name}, a controller from page {at + 1}", language, page => page < at ? Keys : Xbox);
                Same($"{name}, the keyboard from page {at + 1}", language, page => page < at ? DualShock4 : Keys);
                Same($"{name}, another controller from page {at + 1}", language, page => page < at ? Xbox : Sixaxis);
            }
            for (int trial = 0; trial < 40; trial++)
            {
                var hands = Enumerable.Range(0, AllPages).Select(_ => devices[random.Next(devices.Length)]).ToArray();
                Same($"{name}, any device any time {trial}", language, page => hands[page]);
            }
        }
        // Laying the talk out again happens once a page, in the frame the page turns.
        Read(1, _ => Keys);
        long begin = Stopwatch.GetTimestamp();
        for (int i = 0; i < 50; i++) { Set(talk, "psCrtUnit", 0); Set(talk, "u16LineCount", 0); talk.sCreateData(); }
        GD.Print($"[king-lines] a page laid out in {Stopwatch.GetElapsedTime(begin).TotalMilliseconds / 50:0.00} ms");
        // Neither keyboard nor controller: a phone's on-screen buttons get REROLL's lines, a Mac's mouse the keyboard's.
        foreach (var joystick in plugged.Values) ReInput.DisconnectTestJoystick(joystick);
        plugged.Clear();
        Set(hand, "isKeyboardActive", false);
        Check(hand.IconType == MyGame.InputStatus.IconType.Keybord, "No controller: the keyboard's lines");
        ReInput.SetTouchGamepad(new TouchGamepad());
        ReInput.EnableTouchGamepad(true);
        Check(hand.IconType != MyGame.InputStatus.IconType.Keybord, "On-screen buttons: REROLL's lines");
        ReInput.SetTouchGamepad(null);
        // Another talk is never touched.
        const string other = "$c?1&1&h%b@mKG_O_TTR_001@@mKG_O_TTR_002@@mKG_O_TTR_012@";
        var pages = Read(1, _ => Keys, other);
        Check(pages.Count == 3 && Get<string>(talk, "pu16Data") == other, "Another talk stays as it is");
    }

    void Off(string folder)
    {
        Check(Platform.GameSettings.KingKeyboardLines, "On in Chef's choice");
        void Untouched(string label)
        {
            foreach (var device in new[] { Keys, Xbox })
            {
                var pages = Read(1, _ => device);
                Check(pages.Count == AllPages && pages[First].Words == Stand(First, false) && pages[First + 1].Words == Stand(First + 1, false), $"{label}: {pages.ElementAtOrDefault(First).Words}");
                Check(Get<string>(talk, "pu16Data") == Talk, $"{label}: REROLL's talk");
            }
        }
        Profile(Path.Combine(folder, "original"), "{\"preset\":\"original\"}");
        Check(!Platform.GameSettings.KingKeyboardLines, "Off in Original REROLL");
        Untouched("Original REROLL");
        Profile(Path.Combine(folder, "switch"), "{\"kingKeyboardLines\":false}"); Untouched("Switch off");
        Profile(Path.Combine(folder, "us"), "{\"usLocalization\":true}"); Untouched("US mode");
        Profile(Path.Combine(folder, "faithful"), "{\"faithfulGameplay\":true}"); Untouched("PS2-faithful mode");
        // Turned off, or on, in the middle.
        Profile(Path.Combine(folder, "during"), "{}");
        Check(Read(1, page => { Platform.GameSettings.Set("kingKeyboardLines", page < 8); return Keys; }) is { Count: AllPages } off
            && off[7].Words == Expected(1, 7, Keys) && off[8].Words == Stand(8, false), "Turned off during the talk: REROLL's from the next page");
        Check(Read(1, page => { Platform.GameSettings.Set("kingKeyboardLines", page >= 8); return Keys; }) is { Count: AllPages } on
            && on[7].Words == Stand(7, false) && on[8].Words == Expected(1, 8, Keys), "Turned on during the talk: ours from the next page");
    }

    void Fits()
    {
        Check(KingLinesText.Keyboard.Length == 6, "Six languages");
        for (int language = 0; language < KingLinesText.Keyboard.Length; language++)
        {
            work.language = (LANGUAGE)language;
            int letter = language == 0 ? 50 : 32;
            Set(talk, "fontWidth", letter);
            var pages = KingLinesText.Keyboard[language];
            Check(pages.Length == KingLinesText.Pages, $"{work.language}: {pages.Length} pages");
            // REROLL's page 10 is the "if" half of a sentence and its page 11 the "then" half, and either page can be
            // REROLL's or ours: so are ours. The pages before end their sentences.
            string half = Plain(pages[3]).TrimEnd(), rest = Plain(pages[4]);
            Check(half[^1] is ',' or '、', $"{work.language}: page 4 leaves its sentence to page 5: \"{half}\"");
            Check(language == 0 || char.IsLower(rest[0]), $"{work.language}: page 5 goes on with it: \"{rest}\"");
            foreach (int page in new[] { 0, 1, 2, 4 }) Check(".!?。！？".Contains(Plain(pages[page]).TrimEnd()[^1]), $"{work.language}: page {page + 1} ends its sentence");
            for (int page = 0; page < pages.Length; page++)
            {
                string label = $"{work.language}, page {page + 1}";
                var lines = Plain(pages[page]).Split('\n');
                // His balloon holds three lines, two in Japanese; page 1 comes after REROLL's own first line.
                Check(lines.Length + (page == 0 && language != 0 ? 1 : 0) <= (language == 0 ? 2 : 3), $"{label}: {lines.Length} lines");
                foreach (var line in lines)
                {
                    // REROLL's widest line in this talk in English is 38 letters wide, its balloon 1364 of 1920; in Japanese 17.
                    float width = line.Sum(c => talk.gYm_FontGetWidth(c == ' ' ? "" : c.ToString())) / (float)letter;
                    Check(width > 0 && width <= (language == 0 ? 18 : 38), $"{label}: \"{line}\" is {width} letters wide");
                }
                var codes = System.Text.RegularExpressions.Regex.Matches(pages[page], @"\{([^{}]*)\}").Select(m => m.Groups[1].Value).ToArray();
                Check(codes.All(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^(\^\d|#[0-7]|&[ns])$")), $"{label}: codes {string.Join(" ", codes)}");
                Check(codes.LastOrDefault(c => c[0] == '#') is null or "#0", $"{label}: a color is left on");
                Check(!lines.Any(line => line.IndexOfAny("{}@\r".ToCharArray()) >= 0), $"{label}: a broken code");
            }
        }
    }
}
