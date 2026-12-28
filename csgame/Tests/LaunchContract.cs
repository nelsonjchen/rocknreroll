using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Setup;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Tests;

/// An ordinary launch of the game (Host/UnityHost, as boot.tscn), with no test or debug options.
/// Headless, with HOME pointing at a scratch folder: it saves the settings a player would have.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/launch_contract.tscn
/// - Sound turned on in Settings is still on at the next launch.
/// - Settings opens, and closes, in the launch's first frames.
/// - Control Type, Vibration, BGM and SE chosen before a new game are the new game's, however early they were
///   chosen. Continuing a save brings its own instead, and Settings says so at the title.
/// - The Prince's roll into the letter follows SE.
/// - The title continues the save that is in the slot then, not the one it was when its cards showed; or what
///   the card shows, when the file can't be opened or its checksum isn't known.
/// - While the game runs, a second copy is refused; once it is gone, the next one starts.
/// - Another app in front stops the game until the player is back, whatever the Settings panel does meanwhile.
public partial class LaunchContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","sound":true}""");
            AddChild(new UnityHost());
            Check(AudioOutput.Enabled && AudioServer.IsBusMute(0), "Sound saved as ON is on after a restart, and a test of it is silent");
            await Frames(1);
            SettingsOverlay.Open("Controls");
            await Frames(2);
            SettingsOverlay.Close();
            Check(!GetTree().Paused, "Settings opened before the pad has started closes again");
            await Frames(10); // the first scene starts
            if (OS.GetCmdlineUserArgs().Contains("--largest")) // the only part that also runs with KATAMARI_CAPTURE_NO_FOCUS=1
            {
                await Reach("Title2");
                await Largest();
                GD.Print($"launch-contract: PASS {checks} (--largest)");
                GetTree().Quit(0);
                return;
            }
            Away();
            await Frames(1); // its panel is freed
            OneAtATime(user);
            await Choices();
            await ChangedUnderTheTitle();
            await Largest();
            GD.Print($"launch-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("launch-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static bool Have(int control, bool vibration, int bgm, int se) =>
        Work.moveType[0] == control && Work.isVibration[0] == vibration && Mathf.IsEqualApprox(Work.bgmVolume, bgm / 33f) && Mathf.IsEqualApprox(Work.seVolume, se / 33f);

    async Task Choices()
    {
        Rewired.ReInput.ConnectTestJoystick(new Rewired.TouchGamepad(), "Contract Pad"); // Vibration needs one
        await Slide(1, 11);
        Check(SceneManager.GetActiveScene().name == "AppStart", "SE is chosen before the title");
        await Reach("Title2");
        Check(await SettingsShow(SettingsControls.TitleNote), "At the title, Settings says what its game options are for");
        Check(await Shows("Vibration", "ON"), "Vibration shows as a new game has it");
        await Press("Control Type");
        await Press("Vibration");
        await Slide(0, 8);
        await Reach("TutorialOpening");
        Check(Have(1, false, 8, 11), "No saves: the new game has what was chosen before it");
        Check(await SettingsShow("Control Type") && !await SettingsShow(SettingsControls.TitleNote), "And keeps it with its save from here");

        (Work.moveType[0], Work.isVibration[0], Work.bgmVolume, Work.seVolume) = (0, true, 22 / 33f, 5 / 33f);
        SaveManager2.Save(Work, SaveManager2.Slot.ONE);
        SaveFlow.Saved(SaveManager2.Slot.ONE);
        AutoloadTitle.Focused = () => true;
        typeof(SaveFlow).GetField("gamePlayed", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, false); // as just launched
        SceneManager.LoadScene("Title2");
        await Reach("Title2");
        Check(Have(0, false, 33, 33), "The next title starts over");
        Check(Heard(22, 5), $"The title plays at the volumes of the game it offers ({Mixer(0)}, {Mixer(1)} dB)");
        Check(await Sliders() is (22, 5), $"and Settings' sliders stand where it plays ({await Sliders()})");
        Check(await SettingsShow(SettingsControls.TitleNote) && SettingsControls.TitleNote.Contains("last game's volumes"), "With a save too, Settings says that it brings its own, and what the title plays at");
        await Press("Control Type");
        await Slide(0, 8);
        Check(Have(1, false, 8, 33) && Heard(8, 5), "The title's own music follows BGM");
        Check(await Sliders() is (8, 5), $"and SE's slider stays with its sound ({await Sliders()})");
        float loudest = await LoudestRoll();
        await Reach("Title3");
        Check(loudest <= Level(5) + .01f, $"The Prince's roll into the letter is no louder than SE ({loudest} dB, SE {Level(5)} dB)");
        Check(Have(0, true, 22, 5) && Heard(22, 5), "Continued, the save has its own");

        SceneManager.LoadScene("Title2");
        await Reach("Title2");
        Check(Have(0, false, 33, 33), "And what was chosen before it is forgotten");
        await Press("Control Type");
        var roll = Roll();
        await Frames(5);
        roll.ResetForwardLoop();
        Check(Near(Mixer(2), Level(5)), $"After No to the letter's question, the roll is as loud as SE again ({Mixer(2)} dB)");
        StartNewGame();
        await Reach("TutorialOpening");
        Check(Have(1, true, 33, 33), "A new game beside a save has its choice, and REROLL's Vibration");
        Check(Heard(33, 33) && await Sliders() is (33, 33), $"and starts at full volume, as its sliders say ({Mixer(0)}, {Mixer(1)} dB, {await Sliders()})");

        Platform.GameSettings.Set("preset", "original");
        SceneManager.LoadScene("Title2");
        await Reach("Title2");
        Check(Heard(33, 33) && await Sliders() is (33, 33) && !SettingsControls.TitleNote.Contains("last game's volumes"), "Original REROLL: the title plays at full volume");
        Roll();
        await Frames(3);
        Check(Mixer(2) > -1f, $"and the roll starts at full volume ({Mixer(2)} dB)");
        await Slide(1, 0);
        await Frames(2);
        Check(Mixer(2) <= -80f, $"With SE turned to 0 in Settings, the roll is silent ({Mixer(2)} dB)");
        await Slide(1, 11);
        await Frames(2);
        Check(Mixer(2) <= Level(11) + .01f && Mixer(2) > -80f, $"and heard again under the SE picked next ({Mixer(2)} dB, SE {Level(11)} dB)");
        StartNewGame();
        await Reach("TutorialOpening");
        Check(Near(Mixer(2), Level(11)), $"The new game's talking sound is at that SE too ({Mixer(2)} dB)");
        Platform.GameSettings.Set("preset", "chef");
    }

    /// The Prince rolls into the letter, as when both sticks are pushed forward.
    static Title2Selector Roll()
    {
        var selector = OptionsPage.Field<Title2Selector>(UnityEngine.Object.FindObjectOfType<Title2Manager>(), "_title2Selector");
        selector.PortForward();
        return selector;
    }
    static void StartNewGame()
    {
        var title = UnityEngine.Object.FindObjectOfType<Title2Manager>();
        title.StartCoroutine((System.Collections.IEnumerator)typeof(Title2Manager).GetMethod("GoToTutorial", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(title, null));
    }
    /// The loudest that VOICE, the roll's channel, gets while autoload rolls the Prince.
    async Task<float> LoudestRoll()
    {
        var selector = OptionsPage.Field<Title2Selector>(UnityEngine.Object.FindObjectOfType<Title2Manager>(), "_title2Selector");
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !selector.PortRolling; await Frames(1))
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception("the title never continued by itself");
        float loudest = -80f;
        for (; SceneManager.GetActiveScene().name == "Title2" && selector.PortRolling; await Frames(1)) loudest = Mathf.Max(loudest, Mixer(2));
        return loudest;
    }
    static float Level(int steps) => Mathf.LinearToDb(steps / 33f);
    static bool Near(float one, float other) => Mathf.Abs(one - other) < .01f;

    /// What the mixer has for BGM (0), SE (1) or VOICE (2).
    static float Mixer(int volume)
    {
        OptionsPage.Field<UnityEngine.Audio.AudioMixer>(SingletonMonoBehaviour<SoundController>.Instance, "audioMixer").GetFloat(volume switch { 0 => "VolumeBGM", 1 => "VolumeSE", _ => "VolumeVoice" }, out float level);
        return level;
    }
    static bool Heard(int bgm, int se) => Mathf.Abs(Mixer(0) - Mathf.LinearToDb(bgm / 33f)) < .01f && Mathf.Abs(Mixer(1) - Mathf.LinearToDb(se / 33f)) < .01f;

    void OneAtATime(string user)
    {
        bool refused = false;
        try { OneGame.Open(user).Dispose(); }
        catch (IOException) { refused = true; }
        Check(refused, "The running game holds its user folder");
        var other = Path.Combine(user, "other");
        Directory.CreateDirectory(other);
        var own = typeof(OneGame).GetField("held", BindingFlags.Static | BindingFlags.NonPublic);
        var running = own.GetValue(null);
        own.SetValue(null, null); // as the launcher of another copy
        using (OneGame.Open(other)) Check(OneGame.OpenElsewhere(other, 200), "Setup doesn't open beside a running game either");
        Check(!OneGame.OpenElsewhere(other, 0) && !OneGame.OpenElsewhere(Path.Combine(user, "missing"), 0), "It does without one, and on a first start");
        OneGame.Open(other).Dispose(); // asking didn't take it
        own.SetValue(null, running);
        using (OneGame.Open(other)) Check(!OneGame.Hold(other, 200), "A copy that finds it held doesn't start");
        Check(OneGame.Hold(other, 200), "Once the other one is gone, it does");
        Check(OneGame.Hold(Path.Combine(user, "missing"), 200), "Trouble with the file itself doesn't stop the player");
    }

    /// Another program, or another copy of the game, changes slot 1 while the title waits.
    async Task ChangedUnderTheTitle()
    {
        var path = SafeSave.SlotPath(SaveManager2.Slot.ONE);
        async Task<int> Continues(Action change)
        {
            typeof(SaveFlow).GetField("gamePlayed", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, false); // as just launched
            SceneManager.LoadScene("Title2");
            await Reach("Title2");
            var title = UnityEngine.Object.FindObjectOfType<Title2Manager>();
            for (int frame = 0; OptionsPage.Field<SaveManager2.SaveData[]>(title, "_saveDatas")[0].siMission == null; frame++)
                if (frame > 3000) throw new Exception("the title's cards never showed"); else await Frames(1);
            change();
            await Reach("Title3");
            return Work.siMission[1].u16ClearCount;
        }
        void Save(int clears)
        {
            int was = Work.siMission[1].u16ClearCount;
            Work.siMission[1].u16ClearCount = clears;
            SaveManager2.Save(Work, SaveManager2.Slot.ONE);
            Work.siMission[1].u16ClearCount = was;
        }
        Save(1);
        Check(await Continues(() => { }) == 1, "Slot 1 as its card shows it continues");
        int now = await Continues(() => Save(7));
        Check(now == 7, $"Saved again while the title was up, the newer save continues ({now})");
        byte[] seven = File.ReadAllBytes(path);
        Save(8);
        now = await Continues(() => File.WriteAllBytes(path, seven));
        Check(now == 8, $"A file that isn't the one systemData records isn't loaded: the game on the card continues ({now})");
        for (int saves = 0; saves < 3; saves++) SaveManager2.Save(Work, SaveManager2.Slot.ONE); // as autosave does
        Check(Directory.GetFiles(Path.GetDirectoryName(path), "saveDataONE.kept-*").Any(file => File.ReadAllBytes(file).AsSpan().SequenceEqual(seven)), "and that file is kept when the game is saved");
        Save(9);
        if (!OperatingSystem.IsWindows())
        {
            now = await Continues(() => File.SetUnixFileMode(path, UnixFileMode.None));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Check(now == 9, $"The file can't be opened just then: the game on the card continues ({now})");
        }
    }

    /// The size on a save's card: the largest katamari ever rolled, whatever became of its star. Original REROLL has
    /// the biggest star there is now.
    async Task Largest()
    {
        // By name: the split build's stub of REROLL's code has only what the port itself calls.
        static void Call(string step) => typeof(GlobalManager).GetMethod(step).Invoke(SingletonMonoBehaviour<GlobalManager>.Instance, null);
        // A result of `size` mm in `mission`: noted as the largest (an Eternal one never is), and its star kept or not.
        void Result(int mission, int size, bool noted, bool star)
        {
            // The title has started over: the game goes on from the save.
            var data = new SaveManager2.SaveData();
            data.Init();
            SaveManager2.Load(ref data, SaveManager2.Slot.ONE);
            SaveManager2.SetSaveData(ref data, Work);
            Work.playMission = (DefineEnum.GAMEINFO_MIS)mission;
            Work.katamariDiameterInt[0] = size;
            if (noted) Call("gYm_GameClearMaxSize");
            if (star) Call("gYm_GameClearUpdateSize");
        }
        async Task<string> Card(bool save = true)
        {
            if (save) SaveManager2.Save(Work, SaveManager2.Slot.ONE);
            var last = UnityEngine.Object.FindObjectOfType<Title2Manager>();
            typeof(SaveFlow).GetField("gamePlayed", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, true); // no countdown
            SceneManager.LoadScene("Title2");
            for (int frame = 0; frame < 3000; frame++)
            {
                await Frames(1);
                if (UnityEngine.Object.FindObjectOfType<Title2Manager>() is { } title && title != last && OptionsPage.Field<SaveManager2.SaveData[]>(title, "_saveDatas")[0].siMission != null)
                    return OptionsPage.Field<UnityEngine.UI.Text[]>(title, "_text_size")[0].text.Split('\n')[^1];
            }
            throw new Exception("the title's cards never showed");
        }
        foreach (var mission in Work.siMission) mission.u32ClearSize = 0;
        Work.u32KataMaxSize = 0;
        SaveManager2.Save(Work, SaveManager2.Slot.ONE);
        Result(10, 900000, noted: true, star: true);
        var first = await Card();
        Check(first.Contains("900"), $"A Moon of 900 m: the save's card says so ({first})");
        Result(10, 700000, noted: true, star: true);
        var smaller = await Card();
        Check(smaller == first, $"A smaller Moon in its place, faster: the largest katamari stays ({smaller})");
        Platform.GameSettings.Set("preset", "original");
        var original = await Card(save: false);
        Platform.GameSettings.Set("preset", "chef");
        Check(original.Contains("700"), $"Original REROLL: the card says what the star is now ({original})");
        Result(10, 950000, noted: true, star: false);
        var dust = await Card();
        Check(dust.Contains("950"), $"A record made into stardust counts ({dust})");
        Result(24, 990000, noted: false, star: true);
        SaveManager2.Save(Work, SaveManager2.Slot.ONE);
        Result(24, 100000, noted: false, star: true);
        var eternal = await Card();
        Check(eternal.Contains("990"), $"and so does one in an Eternal level, whose star is always replaced ({eternal})");
        // Time ran out near the goal, or the level was left from the pause there: no result, only its stardust.
        foreach (var (preset, size, holds) in new[] { ("original", 993000, "990"), ("chef", 996000, "996") })
        {
            Result(10, size, noted: false, star: false);
            Platform.GameSettings.Set("preset", preset);
            Call("UpdateStarDustCount");
            Platform.GameSettings.Set("preset", "chef");
            var failed = await Card();
            Check(failed.Contains(holds), $"{preset}: one made into stardust without a result {(preset == "chef" ? "counts too" : "is not noted")} ({failed})");
        }
        // The game's own end of a lost level. Far from the goal it makes neither star nor stardust, and the size isn't noted:
        // docs/public/release-notes.md says "made into a star or stardust".
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        foreach (var (level, size, holds) in new[] { ("GI_CLEVEL_DUST", 997000, "997"), ("GI_CLEVEL_FAIL", 999000, "997") })
        {
            Result(10, size, noted: false, star: false);
            var rated = typeof(GlobalWork).GetField("u8CurrentClearLevel", inside);
            rated.SetValue(Work, Enum.Parse(rated.FieldType, level));
            var type = typeof(GlobalManager).Assembly.GetType("GameOverManager", throwOnError: true);
            var end = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            void Set(string field, object value) => type.GetField(field, inside).SetValue(end, value);
            Set("sKing", System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type.GetField("sKing", inside).FieldType));
            Set("gWork", Work);
            Set("gMan", SingletonMonoBehaviour<GlobalManager>.Instance);
            var rain = new[] { new UnityEngine.GameObject("stardust rain"), new UnityEngine.GameObject("rain") };
            Set("objRain", rain);
            foreach (var drops in rain) drops.SetActive(false);
            try { type.GetMethod("GameOverTask", inside).Invoke(end, null); }
            catch (TargetInvocationException e) when (e.InnerException is NullReferenceException) { } // the King's words, after the rain
            Check(rain[0].activeSelf == (level == "GI_CLEVEL_DUST") && rain[1].activeSelf != rain[0].activeSelf, $"{level}: the lost level's end ran");
            foreach (var drops in rain) UnityEngine.Object.Destroy(drops);
            var ended = await Card();
            Check(ended.Contains(holds), $"{level}: {size / 1000} m {(level == "GI_CLEVEL_DUST" ? "counts" : "is not noted")} ({ended})");
        }
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Reach(string scene)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); SceneManager.GetActiveScene().name != scene; await Frames(1))
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never reached {scene}, still in {SceneManager.GetActiveScene().name}");
        await Frames(10);
    }

    static Node Panel => ((SceneTree)Engine.GetMainLoop()).Root.GetNode("RockAndRerollSettings");
    static T[] All<T>(Node under) where T : Node => under.FindChildren("*", "", true, false).OfType<T>().ToArray();
    static string Words(Node node) => (node as RichTextLabel)?.Text ?? (node as Label)?.Text;
    /// The row's choice button.
    static Button Choice(string row)
    {
        var node = All<Control>(Panel).First(control => Words(control) == row).GetParent();
        while (All<Button>(node).Length == 0) node = node.GetParent();
        return All<Button>(node).Single();
    }

    async Task<bool> Shows(string row, string value)
    {
        SettingsOverlay.Open("Controls");
        await Frames(1);
        bool shown = All<Label>(Choice(row)).Any(label => label.Text == value);
        SettingsOverlay.Close();
        await Frames(1);
        return shown;
    }

    /// The row's next choice, as a player presses it.
    async Task Press(string row)
    {
        SettingsOverlay.Open("Controls");
        await Frames(1);
        Choice(row).EmitSignal(Control.SignalName.GuiInput, new InputEventAction { Action = "ui_right", Pressed = true });
        SettingsOverlay.Close();
        await Frames(1);
    }

    /// BGM (0) or SE (1), in the slider's steps.
    async Task Slide(int volume, int steps)
    {
        SettingsOverlay.Open("Play");
        await Frames(1);
        All<HSlider>(Panel)[volume].Value = steps / 33.0;
        SettingsOverlay.Close();
        await Frames(1);
    }

    /// Where BGM's and SE's sliders stand, in steps.
    async Task<(int Bgm, int Se)> Sliders()
    {
        SettingsOverlay.Open("Play");
        await Frames(1);
        var steps = All<HSlider>(Panel).Take(2).Select(slider => Mathf.RoundToInt(slider.Value * 33)).ToArray();
        SettingsOverlay.Close();
        await Frames(1);
        return (steps[0], steps[1]);
    }

    async Task<bool> SettingsShow(string text)
    {
        SettingsOverlay.Open("Controls");
        await Frames(1);
        bool shown = All<Control>(Panel).Any(node => Words(node) == text);
        SettingsOverlay.Close();
        await Frames(1);
        return shown;
    }

    void Away()
    {
        var tree = GetTree();
        // As Godot sends them to every node.
        void Front(bool front) => tree.Root.PropagateNotification((int)(front ? NotificationApplicationFocusIn : NotificationApplicationFocusOut));
        Front(false);
        Check(tree.Paused, "Another app in front stops the game");
        Front(true);
        Check(!tree.Paused, "And it goes on when the player is back");
        SettingsOverlay.Open();
        Front(false);
        Front(true);
        Check(tree.Paused, "Coming back to an open Settings panel doesn't start the game under it");
        SettingsOverlay.Close();
        Check(!tree.Paused, "Closing the panel does");
        Front(false);
        SettingsOverlay.Open();
        Front(true);
        SettingsOverlay.Close();
        Check(!tree.Paused, "A panel opened while away doesn't leave the game stopped");
        foreach (var test in new[] { "--qa-output", "--capture-title" })
            Check(BackgroundPause.RunsInBackground(new[] { test, "x" }), $"A test run ({test}) goes on behind other apps");
        Check(!BackgroundPause.RunsInBackground(new[] { "--start-mission", "1", "--enable-audio", "--debug-keys" }), "A player's launch doesn't");
    }
}
