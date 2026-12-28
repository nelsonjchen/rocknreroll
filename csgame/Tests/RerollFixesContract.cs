#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// REROLL's own small faults (Host/RerollFixes, Host/SavedResolution): right in Chef's choice, REROLL's in
/// Original REROLL. Headless, with the game itself; HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/reroll_fixes_contract.tscn
/// - The saved Resolution is the same size on another screen, and the choice outlives a smaller one.
/// - The Resolution row has the sizes of the screen the window is on now.
/// - On a computer set to Turkish, every object of the Collection has its model.
/// - Japanese counts of 10,000 and more read right.
/// - The slips in the texts are put right (Host/WordFixes), for the whole table.
/// - The save screen's letters stand under their cards in a 16:10 or 4:3 full screen, and after a switch there.
/// - The Easy tutorial's Look and Jump labels go back when their pictures are turned off in an open view.
/// - The Textures row of Display Settings, which does nothing, is not on the page (REROLL's scene has it switched off).
/// - Start pressed just before the idle title plays its film again flies to the planet; without a press the film plays.
public partial class RerollFixesContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }
    static void Preset(bool chef) => GameSettings.Set("preset", chef ? "chef" : "original");
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            U.Application.UserRoot = user;
            Counts();
            var screen = Win32Window.ScreenSize;
            Resolutions();
            Win32Window.ScreenSize = screen;
            File.Delete(Path.Combine(FileManager.SaveTemporaryPath, "Setting/quality.setting"));
            Preset(true);
            AddChild(new UnityHost());
            await Title();
            await Labels();
            if (failures == 0) GD.Print($"reroll-fixes-contract: PASS {checks}");
            else { GD.PrintErr($"reroll-fixes-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("reroll-fixes-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    void Counts()
    {
        static string Read(float count) => System.Text.RegularExpressions.Regex.Replace(RerollFixes.CompareCount(count, "REROLL's"), "<[^>]*>", "");
        Preset(true);
        foreach (var (count, words) in new[] { (10000f, "1万"), (12345f, "1万2345"), (16500f, "1万6500"), (20005f, "2万5"), (99999f, "9万9999"), (3000000000f, "300000万") })
            Check(Read(count) == words, $"{count} is {words} ({Read(count)})");
        Preset(false);
        Check(Read(16500) == "REROLL's", "Original REROLL: its own number");
    }

    // ---- Resolution

    /// REROLL's settings, made on a screen of this size.
    static QualitySetting On(int width, int height)
    {
        Win32Window.ScreenSize = () => new Vector2I(width, height);
        return MacFullScreenContract.Settings();
    }
    static string Size(QualitySetting setting) => $"{setting.Resolution.x}x{setting.Resolution.y}";
    static QualitySetting Next(int width, int height) { var setting = On(width, height); SettingFiles.Load(setting.Load, "quality.setting"); return setting; }
    static void Choose(QualitySetting setting, string size) { while (Size(setting) != size) setting.ChangeIndex(0, 1); setting.Save(); }

    void Resolutions()
    {
        Preset(true);
        Choose(On(1920, 1080), "1920x1080");
        Check(Size(Next(1920, 1080)) == "1920x1080", "1080p: 1920x1080 again at the next start");
        Check(Size(Next(3840, 2160)) == "1920x1080", $"and on a 4K screen ({Size(Next(3840, 2160))})");
        Choose(On(3024, 1964), "1280x720");
        Check(Size(Next(3840, 2160)) == "1280x720", $"MacBook to 4K: 1280x720 ({Size(Next(3840, 2160))})");
        Choose(On(3840, 2160), "3840x2160");
        var laptop = Next(1920, 1080);
        Check(Size(laptop) == "1920x1080", "4K to 1080p: the largest there is");
        laptop.ChangeIndex(2, 1);
        laptop.Save();
        Check(Size(Next(1920, 1080)) == "1920x1080" && Size(Next(3840, 2160)) == "3840x2160", "another setting saved there doesn't lose the 4K choice");
        Choose(Next(1920, 1080), "1280x720");
        Check(Size(Next(3840, 2160)) == "1280x720", "a new choice there is the new choice");
        Choose(On(3840, 2160), "3840x2160");
        Choose(laptop = Next(1920, 1080), "1600x900");
        Choose(laptop, "1920x1080");
        Check(Size(Next(3840, 2160)) == "1920x1080", $"also when it is the size the laptop had started with, after another ({Size(Next(3840, 2160))})");
        Choose(On(3840, 2160), "3840x2160");
        laptop = Next(1920, 1080);
        laptop.ChangeIndex(0, 1);
        Choose(laptop, "1920x1080");
        Check(Size(Next(3840, 2160)) == "3840x2160", "looking at the other sizes and leaving the page as it was is no choice");

        // A file another copy of the game wrote, and one from before the size was kept.
        Choose(On(3840, 2160), "3840x2160");
        Preset(false);
        MacFullScreenContract.Status(laptop = On(1920, 1080))[0] = 1;
        GameSettings.Set("resolutionRow", "0 3840");
        var file = Path.Combine(FileManager.SaveTemporaryPath, "Setting/quality.setting");
        laptop.Save();
        GameSettings.Set("resolutionRow", "0 3840");
        Preset(true);
        Check(Size(Next(1920, 1080)) == "1600x900", "a file changed elsewhere wins");
        foreach (var odd in new[] { "", "1", "x y", "1 2 3", "1 x" })
        {
            GameSettings.Set("resolutionRow", odd);
            Check(Size(Next(1920, 1080)) == "1600x900", $"with \"{odd}\" beside it, as REROLL");
        }
        Check(Crypt.Decrypt(File.ReadAllText(file)).Split(',').Length == 9, "the file keeps REROLL's eight values");

        Preset(false);
        Choose(On(1920, 1080), "1920x1080");
        Check(Size(Next(3840, 2160)) == "3840x2160", "Original REROLL: the same place in the row, another size");
    }

    // ---- The texts

    /// Every text of the game, as each preset shows it.
    void Words()
    {
        var table = SingletonMonoBehaviour<GlobalWork>.Instance.localKingText;
        string[] languages = { "Japanese", "English", "French", "German", "Italian", "Spanish" };
        string Read(string id, int language) => table.GetLocaliseText(id, language) ?? "";
        string Plain(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\{[^{}]*\}|<[^<>]*>", "");
        IEnumerable<string> All(Func<string, int, bool> wrong) => from row in table.list from l in Enumerable.Range(0, 6) where wrong(row.TEXT_ID, l) select $"{row.TEXT_ID} {languages[l]}";
        // The countries of the credits: 195 of them, OT_OBJ_1501 to 1695.
        IEnumerable<string> Twice() => from l in Enumerable.Range(0, 6) from same in Enumerable.Range(1501, 195).GroupBy(n => Read($"OT_OBJ_{n}", l)) where same.Count() > 1 select $"{same.Key} ({languages[l]})";
        IEnumerable<string> Brackets() => All((id, l) => { var text = Plain(Read(id, l)); if (text.IndexOf('¡') < 0) text = text.Replace("!", ""); return new[] { "()", "（）", "«»", "「」", "¡!" }.Any(pair => text.Count(c => c == pair[0]) != text.Count(c => c == pair[1])); });
        IEnumerable<string> Doubled() => All((id, l) => (id, l) is ("KG_O_SLC_077", 3) or ("OT_CMM_0730", 2) && System.Text.RegularExpressions.Regex.IsMatch(Read(id, l), @"\b(\w+)\s\1\b"));
        // In the middle of a sentence. Two after its end are the writer's way, and a line's start and end are layout.
        IEnumerable<string> Gaps() => All((id, l) => System.Text.RegularExpressions.Regex.IsMatch(Read(id, l), @"[^\s.!?]  +\S"));
        // No space after a full stop, comma, exclamation or question mark, or a full stop after a question mark. Right as they are: U.S., n.º and Pg.Préc.
        IEnumerable<string> Tight() => All((id, l) => l > 0 && System.Text.RegularExpressions.Regex.IsMatch(System.Text.RegularExpressions.Regex.Replace(Plain(Read(id, l)), @"\bU\.S\.|\bn\.º|^Pg\.", ""), @"[^\W\d_][,.!?][^\W\d_]|\?\."));
        // The King's scripts: a text whose last line is the whole of the text after it.
        string Bare(string text) => Plain(text).Trim();
        var scripts = U.Resources.Load<KingText>("KingTextData").data.Select(d => System.Text.RegularExpressions.Regex.Matches(d.data, "@m([^@]+)@").Select(m => m.Groups[1].Value).ToArray()).ToList();
        var known = table.list.Select(row => row.TEXT_ID).ToHashSet();
        IEnumerable<string> Echoes() => (from ids in scripts from pair in ids.Zip(ids.Skip(1)) where known.Contains(pair.First) && known.Contains(pair.Second) from l in Enumerable.Range(0, 6)
            let lines = Read(pair.First, l).Split('\n') where lines.Length > 1 && Bare(lines[^1]) != "" && Bare(lines[^1]) == Bare(Read(pair.Second, l)) select $"{pair.First} {languages[l]}").Distinct();
        void None(IEnumerable<string> found, string label) { var list = found.ToList(); Check(list.Count == 0, $"{label} ({string.Join(", ", list)})"); }
        Preset(true);
        None(Twice(), "no two countries of the credits have one name");
        foreach (var (id, names) in new[]
        {
            ("OT_OBJ_1527", "Guyana Guyana Guyana Guyana Guyana".Split(' ')),
            ("OT_OBJ_1568", "Turkey Turquie Türkei Turchia Turquía".Split(' ')),
            ("OT_OBJ_1595", "Ghana Ghana Ghana Ghana Ghana".Split(' ')),
            ("OT_OBJ_1620", new[] { "Central African Republic", "République centrafricaine", "Zentralafrikanische Republik", "Repubblica Centrafricana", "República Centroafricana" }),
            // The countries as the game lists them stay.
            ("OT_OBJ_1613", "Swaziland Swaziland Swasiland Swaziland Suazilandia".Split(' ')),
            ("OT_OBJ_1678", "Macedonia Macédoine Mazedonien Macedonia Macedonia".Split(' ')),
        })
        {
            var shown = Enumerable.Range(1, 5).Select(l => Read(id, l)).ToArray();
            Check(shown.SequenceEqual(names), $"{id} is {string.Join(", ", shown)}");
        }
        None(Brackets(), "every bracket, quotation mark and Spanish exclamation has its other half");
        None(Doubled(), "no word is there twice");
        None(Echoes(), "the King says no line twice in a row");
        None(Gaps(), "no two spaces in the middle of a sentence");
        None(Tight(), "a space after every full stop and comma between words, and no full stop after a question mark");
        var slips = new (string Id, int Language, string Right)[]
        {
            ("UI_SYS_096", 3, "Rinderfamilie"), ("UI_SYS_115", 3, "Durchmesser/Ziel:"), ("MV_S_STR_003", 2, "Les étoiles ont"),
            ("KG_S_S05_016", 1, "sushi everywhere."), ("KG_C_NRT_004", 1, "But,{^4} there's"), ("KG_O_SLC_205", 1, "so straightforward and"),
            ("KG_O_GMO_010", 1, "So minuscule?"), ("OT_CMM_0675", 1, "ago. The ox"), ("OT_CMM_0128", 1, "An acquaintance of"),
            ("OT_OBJ_1258", 1, "Mandarin Carton"), ("KG_O_SLC_077", 2, "importants,{^3} seuls"), ("KG_C_GMN_017", 2, "Oh,{^6} voilà"),
            ("KG_O_MSC_024", 2, "que les{^5} {#7}têtes"), ("KG_O_RSL_096", 2, "Qu'y a-t-il"), ("KG_O_RSL_126", 2, "Qu'y a-t-il"), ("KG_O_RSL_281", 2, "Qu'y a-t-il"), ("KG_O_SLC_042", 2, "Moelleux,"),
            ("OT_CMM_0728", 2, "tout ce qui se trouve"), ("OT_CMM_0878", 2, "on les\nreprésente toujours"), ("OT_CMM_1240", 2, "adorent\nfaire des trous"),
            ("KG_O_SLC_048", 3, "Tulpen.{^4} Rosen"), ("KG_O_RSL_126", 3, "erblickt!{^4} Was"), ("KG_O_RSL_181", 3, "großartig.{^6} Man"),
            ("MO_M_MNM_008", 3, "Familie hier."), ("MO_M_MNM_025", 3, "einen Schnurrbart"), ("OT_OBJ_0739", 3, "(drei Meter)"),
            ("OT_OBJ_1415", 3, "Souvenirladenangestellter"), ("OT_STR_242", 3, "Klimaanlage"), ("OT_PRE_005", 3, "Coole Maske"),
            ("KG_S_S10_008", 4, "3 m, eh?\n"), ("KG_S_S10_010", 4, "60 m, eh?\n"), ("KG_S_S10_011", 4, "200 m, eh?\n"),
            ("KG_O_RSL_023", 4, "torniamo a"), ("KG_O_RSL_189", 4, "della {#6}grazia"), ("MV_C_RVV_017", 4, "con tutta la"),
            ("MO_M_MNM_023", 4, "sentito dire che"), ("OT_OBJ_0134", 4, "meteorologica"), ("OT_STR_024", 4, "A volontà"),
            ("OT_STR_089", 4, "eccessivo"), ("OT_STR_380", 4, "Pangea"), ("KG_O_SLC_043", 5, "buenos,{^5} pero"),
            ("KG_O_RSL_222", 5, "constelación,{^3} pero"), ("OT_CMM_0633", 5, "en la espalda"), ("MO_M_MNM_009", 1, "imagination or did the moon"),
        };
        foreach (var (id, language, right) in slips) Check(Read(id, language).Contains(right), $"{id} {languages[language]}: {Read(id, language).Replace("\n", " / ")}");
        Preset(false);
        int changed = table.list.Sum(row => Enumerable.Range(0, 6).Count(l => Read(row.TEXT_ID, l) != (row.TEXT_DATA[l] ?? "")));
        Check(changed == 0 && Twice().Count() == 5 && Brackets().Count() == 4 && Echoes().Count() == 4 && slips.All(slip => !Read(slip.Id, slip.Language).Contains(slip.Right)), $"Original REROLL: its own words ({changed} others)");
        Preset(true);
        changed = table.list.Sum(row => Enumerable.Range(0, 6).Count(l => Read(row.TEXT_ID, l) != (row.TEXT_DATA[l] ?? "")));
        Check(changed == 76, $"Chef's choice changes 76 texts of the whole table, no more ({changed})");
    }

    // ---- The title

    static object Get(object of, string name) => of.GetType().GetField(name, Any).GetValue(of);
    static Title3Manager Manager => U.Object.FindObjectOfType<Title3Manager>();
    int titles;

    async Task Until(Func<bool> done, string what, Rewired.TouchGamepad press = null, double seconds = 120)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception("never: " + what);
            press?.EndFrame();
            press?.SetButton(JoyButton.Start, i % 20 < 4);
            await Frames(1);
        }
        press?.EndFrame();
        press?.SetButton(JoyButton.Start, false);
    }

    async Task Title()
    {
        var pad = new Rewired.TouchGamepad();
        Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        AutoloadTitle.Focused = () => true;
        await Until(() => SceneManager.GetActiveScene().name == "Title2", "Title2");
        Words();
        Turkish();
        await Textures();
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        SaveManager2.Save(work, SaveManager2.Slot.ONE);
        SaveFlow.Saved(SaveManager2.Slot.ONE);
        await SaveScreen();
        SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Title3") titles++; };
        SceneManager.LoadScene("Title2");
        await Until(() => titles == 1, "Title3");

        await AtTitle(pad);
        U.PlayerLoop.time += 45;
        await Frames(5);
        Check(titles == 1, "45 seconds at the title: still there");
        U.PlayerLoop.time += 6;
        await Frames(30);
        Check(titles == 2, "50 seconds without a press: the film plays again");

        Preset(false);
        Check(await Flight(pad) == 3, "Original REROLL: the film cuts the flight off");
        Preset(true);
        Check(await Flight(pad) == 3, "the flight goes on past the 50 seconds");
        await Until(() => !SceneManager.GetSceneByName("Title3").isLoaded, "the planet", seconds: 30);
        await Frames(60);
        Check(titles == 3 && SceneManager.GetActiveScene().name == "UI_MainMenu", "and ends on the planet");
        await OtherScreen();
    }

    sealed class Desk : WindowService.GameWindow
    {
        public DisplayServer.WindowMode Now = DisplayServer.WindowMode.Windowed;
        public override DisplayServer.WindowMode Mode { get => Now; set => Now = value; }
        public override bool Focused => true;
    }

    /// REROLL widens the save screen's view in full screen on a 16:10 or 4:3 screen, whose sides it would lack. The port
    /// keeps the 16:9 width there: widened too, the letters were too small for their cards, and stayed so in a window.
    async Task SaveScreen()
    {
        if (!AspectSettings.WidePreview) return; // the picture stays 16:9, which REROLL never widens
        var (desktop, size) = (WindowService.Desktop, GetTree().Root.Size);
        var desk = new Desk();
        WindowService.Desktop = desk;
        GameSettings.Set("autoload", false);
        async Task Shape(bool full, int width, int height)
        {
            desk.Now = full ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed;
            GetTree().Root.Size = new Vector2I(width, height);
            await Frames(10);
            if (U.Screen.fullScreen != full || U.Screen.width * height != U.Screen.height * width) throw new Exception($"the screen is {U.Screen.width}x{U.Screen.height}");
        }
        async Task<(float View, float Right, float Left)> Open(bool full, int width, int height, bool stay = false)
        {
            await Shape(full, width, height);
            if (stay) { MacFullScreen.Resized(); await Frames(10); }
            else
            {
                SceneManager.LoadScene("Title2");
                await Frames(5);
                await Until(() => Arrows() is { } prince && ((U.Component)Get(prince, "_image_arrowRight")).gameObject.activeInHierarchy, "the save screen");
                await Frames(10);
            }
            float Place(string arrow) => ((U.Component)Get(Arrows(), arrow)).transform.position.x / U.Screen.width;
            return (((U.Transform)Get(U.Object.FindObjectOfType<Title2Manager>(), "_cameraTran")).GetComponent<U.Camera>().fieldOfView, Place("_image_arrowRight"), Place("_image_arrowLeft"));
        }
        static CoroCoroController Arrows() => U.Object.FindObjectOfType<CoroCoroController>();
        static bool Same((float, float, float) one, (float, float, float) other) =>
            one.Item1 == other.Item1 && Math.Abs(one.Item2 - other.Item2) < .002f && Math.Abs(one.Item3 - other.Item3) < .002f;
        try
        {
            foreach (var (name, width, height) in new[] { ("16:10", 1280, 800), ("4:3", 1280, 960) })
            {
                var window = await Open(false, 1280, 720);
                var filled = await Open(true, width, height, stay: true);
                var full = await Open(true, width, height);
                var left = await Open(false, 1280, 720, stay: true);
                Check(Same(full, window), $"the save screen opened in a {name} full screen has its letters under their cards: {full}, in a window {window}");
                Check(Same(left, window), $"    so it has back in a window: {left}");
                Check(Same(filled, window), $"    and gone from one into full screen: {filled}");
            }
        }
        finally
        {
            GameSettings.Set("autoload", true);
            WindowService.Desktop = desktop;
            GetTree().Root.Size = size;
        }
    }

    /// The Easy tutorial's Look and Jump labels, with their pictures turned off in Settings while the view is open.
    async Task Labels()
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        foreach (var (view, box, normal, open) in new[] { (2, "2", "Text1", "TextDown"), (1, "4", "Text1", "Text1Down") })
        {
            work.u8GameMode = DefineEnum.GI_GMODE.GI_GMODE_TUTORIAL;
            (work.moveType[0], work.oujiViewMode[0], TutorialFixes.EasyArt) = (1, 0, true);
            SceneManager.LoadScene("UI_HUD");
            await Frames(5);
            await Until(() => U.Object.FindObjectOfType<TutorialUI>() != null, "the tutorial's pages", seconds: 30);
            await Frames(10);
            var page = ((U.GameObject[])Get(U.Object.FindObjectOfType<TutorialUI>(), "objPage2"))[1].transform.Find(box);
            string Shown() => string.Join("+", new[] { normal, open }.Where(name => page.Find(name).gameObject.activeSelf));
            string before = Shown();
            work.oujiViewMode[0] = view;
            await Frames(3);
            string during = Shown();
            TutorialFixes.EasyArt = false;
            work.oujiViewMode[0] = 0;
            await Frames(3);
            Check(before == normal && during == open && Shown() == normal, $"Easy tutorial, view {view}: {before}, {during} while it is open, and with the pictures turned off meanwhile {Shown()} after it");
        }
    }

    /// The film is skipped, and the title has come up by itself.
    async Task AtTitle(Rewired.TouchGamepad pad)
    {
        await Until(() => Manager is { } m && ((U.Component)Get(m, "_text_start")).gameObject.activeSelf, "the film's end", pad);
        await Until(() => Manager is { } m && ((bool)Get(m, "_isEnd")), "the title");
    }

    /// Start just before the 50 seconds are up. The titles loaded a little later.
    async Task<int> Flight(Rewired.TouchGamepad pad)
    {
        await AtTitle(pad);
        U.PlayerLoop.time += 49;
        var manager = Manager;
        await Until(() => !(bool)Get(manager, "_isEnd"), "Start", pad);
        U.PlayerLoop.time += 2;
        await Frames(30);
        return titles;
    }

    // ---- Display Settings

    async Task Textures()
    {
        foreach (bool chef in new[] { true, false })
        {
            Preset(chef);
            SceneManager.LoadScene("Quality", LoadSceneMode.Additive);
            await Until(() => U.Object.FindObjectOfType<QualityManager>() != null, "Display Settings", seconds: 30);
            await Frames(10);
            var panel = U.Object.FindObjectOfType<QualityManager>().GetComponentInChildren<MyGame.UguiUtility>().transform;
            var shown = new[] { "TextItem3", "TextItemExp3", "Button3L", "Button3R" }.Where(name => panel.Find(name).gameObject.activeInHierarchy);
            MyGame.UguiFocus Row(int n) => panel.Find("TextItem" + n).GetComponent<MyGame.UguiFocus>();
            Check(!shown.Any() && Row(2).DownKeyMove == Row(4) && Row(4).UpKeyMove == Row(2), $"{(chef ? "Chef's choice" : "Original REROLL")}: no Textures row on Display Settings, and the cursor goes from V Sync to Anti-aliasing ({string.Join(", ", shown)})");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            SceneManager.UnloadSceneAsync("Quality");
            await Frames(10);
        }
        Preset(true);
    }

    /// The window is moved to a screen of another size while the game runs.
    async Task OtherScreen()
    {
        var setting = QualitySetting.Instance;
        var (screen, asked) = (Win32Window.ScreenSize, WindowService.windowedSize);
        // Every size of the row as its page shows it, from the one it opens with.
        async Task<List<string>> Page(int width, int height)
        {
            Win32Window.ScreenSize = () => new Vector2I(width, height);
            SceneManager.LoadScene("Quality", LoadSceneMode.Additive);
            await Until(() => U.Object.FindObjectOfType<QualityManager>() != null, "Display Settings", seconds: 30);
            await Frames(10);
            var text = U.Object.FindObjectOfType<QualityManager>().GetComponentInChildren<MyGame.UguiUtility>().transform.Find("TextItemExp0").GetComponent<U.UI.Text>();
            var sizes = new List<string> { text.text };
            for (setting.ChangeIndex(0, 1); setting.GetItemName(0) != sizes[0] && sizes.Count < 9; setting.ChangeIndex(0, 1)) sizes.Add(setting.GetItemName(0));
            return sizes;
        }
        async Task Close() { SceneManager.UnloadSceneAsync("Quality"); await Frames(10); }
        void Choose(string size) { for (int i = 0; i < 9 && setting.GetItemName(0) != size; i++) setting.ChangeIndex(0, 1); }
        try
        {
            var laptop = await Page(1920, 1080);
            Choose("1600x900");
            await Close();
            var monitor = await Page(3840, 2160);
            Check(laptop.Max(Wide) == 1920 && monitor.Max(Wide) == 3840 && monitor.Count == 5, $"moved from a 1080p screen to a 4K one, Resolution has its sizes ({string.Join(", ", monitor)})");
            Check(monitor[0] == "1600x900", $"    and still shows the size that was chosen ({monitor[0]})");
            Choose("3840x2160");
            Check(setting.Resolution == new U.Vector2(3840, 2160), $"    and the screen's own can be chosen ({Size(setting)})");
            await Close();
            WindowService.windowedSize = new Vector2I(3840, 2160);
            laptop = await Page(1920, 1080);
            Check(laptop[0] == "1920x1080" && laptop.Max(Wide) == 1920 && laptop.Count == 3, $"moved back, the larger sizes are gone ({string.Join(", ", laptop)})");
            Check(WindowService.windowedSize == new Vector2I(1920, 1080), $"    and another row changed there leaves the window as it is ({WindowService.windowedSize})");
            await Close();
            monitor = await Page(3840, 2160);
            Check(monitor[0] == "3840x2160", $"    and the choice is kept for the way back ({monitor[0]})");
            Choose("1920x1080");
            await Close();
            Preset(false);
            await Page(1280, 720); await Close();
            Check((await Page(3840, 2160)).Count == 5, "Original REROLL: the sizes of the screen the game started on stay");
            await Close();
        }
        finally { Preset(true); (Win32Window.ScreenSize, WindowService.windowedSize) = (screen, asked); }
        static int Wide(string size) => int.Parse(size.Split('x')[0]);
    }

    // ---- The Collection

    void Turkish()
    {
        var bundle = AssetBundleSimulator.Instance.GetAssetBundle("nicecollection");
        var scene = (MonoScene)RuntimeHelpers.GetUninitializedObject(typeof(MonoScene));
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var old = work.assetNiceCollection;
        work.assetNiceCollection = bundle;
        typeof(MonoScene).GetField("_gWork", Any).SetValue(scene, work);
        var model = typeof(MonoScene).GetMethod("GetModel", Any);
        bool Has(string id) { try { return (U.Transform)model.Invoke(scene, new object[] { id }) != null; } catch (TargetInvocationException) { return false; } }
        var ids = new[] { "FISH09_D", "OILTANK_G", "RADICON02_C" };
        var region = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "en-US", "tr-TR", "az-Latn-AZ", "ja-JP" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Preset(true);
                Check(ids.All(Has), $"{name}: {string.Join(", ", ids)} have their models");
            }
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            Preset(false);
            Check(!Has(ids[0]), "Original REROLL, tr-TR: none, as in REROLL");
        }
        finally { CultureInfo.CurrentCulture = region; work.assetNiceCollection = old; Preset(true); }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class RerollFixesContract : Godot.Node { }
#endif
