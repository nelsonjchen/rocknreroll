#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using Slot = SaveManager2.Slot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Autosave after a settings.json that can't be read, on REROLL's own title and planet. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/held_sign_contract.tscn -- --start-mission planet
/// - It saves nothing by itself, and the planet's sign says so in every launch: after a save was loaded, by hand or
///   by Autoload, and after a level.
/// - It ends when the player turns Autosave on, there or in a later launch, or picks a preset.
/// - With a settings.json that can be read, no such sign shows.
/// In a window, KATAMARI_SHOTS=folder saves pictures of the sign.
public partial class HeldSignContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const string Broken = "{ \"preset\": \"chef\", \"autosave\": true,, \"lastSlot\": 0 }";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;

    int checks, failures;
    string settings;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    readonly Rewired.TouchGamepad pad = new();
    async Task Until(Func<bool> done, string what, bool start = false)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++, await Frames(1))
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never: {what} (scenes {string.Join("+", Enumerable.Range(0, SceneManager.sceneCount).Select(at => SceneManager.GetSceneAt(at).name))})");
            pad.EndFrame();
            pad.SetButton(JoyButton.Start, start && StartsMover.isTitleEarchMode && i % 30 < 4);
        }
        pad.EndFrame();
        pad.SetButton(JoyButton.Start, false);
        await Frames(2);
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            settings = Path.Combine(user, "settings.json");
            File.WriteAllText(settings, """{"preset":"chef"}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Select") Work.siGame.firstOujiStar = 1; };
            AddChild(new UnityHost());
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            await Planet();
            SaveManager2.Save(Work, Slot.ONE);

            await Cases();
            if (failures == 0) GD.Print($"held-sign-contract: PASS {checks}");
            else { GD.PrintErr($"held-sign-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("held-sign-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Planet()
    {
        await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded && U.Object.FindObjectOfType<OujiStarCharacter>() is { PortMenuReady: true }, "the planet at rest");
        await Until(() => U.Object.FindObjectOfType<StartsMover>().PortCanTravel, "the Prince's first step");
        await Frames(90); // the fade in
    }

    /// The game starts, with this settings.json or the one that is there, and slot 1 is continued.
    async Task Launch(string text, bool autoload)
    {
        if (text != null)
        {
            foreach (var aside in Directory.GetFiles(Path.GetDirectoryName(settings), "settings.json.unreadable*")) File.Delete(aside);
            File.WriteAllText(settings, text);
        }
        typeof(GameSettings).GetField("data", Any).SetValue(null, null);
        typeof(SaveFlow).GetField("gamePlayed", Any).SetValue(null, false);
        SceneManager.LoadScene("Title2");
        await Until(() => SceneManager.GetActiveScene().name == "Title2" && U.Object.FindObjectOfType<Title2Manager>() is { } now
            && OptionsPage.Field<SaveManager2.SaveData[]>(now, "_saveDatas")[0].siMission != null, "the title's cards");
        if (!autoload)
        {
            await Frames(400);
            Check(SceneManager.GetActiveScene().name == "Title2", "    the last slot isn't known: the title waits for the player");
            var title = U.Object.FindObjectOfType<Title2Manager>();
            OptionsPage.Field<CoroCoroController>(title, "_corocoro").PortStartAt(0); // in front of slot 1: Original REROLL starts at 2
            title.StartCoroutine((System.Collections.IEnumerator)typeof(Title2Manager).GetMethod("GoToNextScene", Any).Invoke(title, null)); // Yes to "Continue?"
        }
        await Until(() => SceneManager.GetActiveScene().name == "Title3", "the game continued");
        await Until(() => !SceneManager.GetSceneByName("Title3").isLoaded, "the title's flight to the planet", start: true);
        await Planet();
    }

    /// To a level and back.
    async Task Level()
    {
        SaveFlow.SceneOpened("GameMain");
        Work.siMission[1].u16ClearCount++;
        SceneManager.LoadScene("UI_MainMenu");
        await Frames(5);
        await Planet();
    }

    static string Sign() => SceneManager.GetSceneByName("UI_MainMenu").GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<AutosaveSign>(true)).FirstOrDefault()?.GetComponent<U.UI.Text>().text.Replace("\n", " / ") ?? "none";
    static int Clears()
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        return SaveManager2.Load(ref data, Slot.ONE) ? data.siMission[1].u16ClearCount : -1;
    }
    static string Words => AutosaveUi.FailedText[1] + " / " + SaveTrouble.SettingsText[1];

    void Held(string when, int saved)
    {
        Check(Sign() == Words, $"{when}: the sign says \"{Sign()}\"");
        Check(!GameSettings.Autosave && Clears() == saved, $"    nothing is saved by itself ({Clears()})");
        Check(!File.ReadAllText(settings).Contains("\"autosave\": false"), "    and settings.json doesn't say that the player turned it off");
    }

    async Task Cases()
    {
        Work.language = DefineEnum.LANGUAGE.ENGLISH;
        int saved = Clears();
        await Launch(Broken, autoload: false);
        Held("the first launch, a save loaded", saved);
        await Picture("1-first-launch");
        await Level(); Held("    back from a level", saved);
        await Launch(null, autoload: true);
        Held("the second launch, by Autoload", saved);
        await Picture("2-second-launch");
        await Level(); Held("    back from a level", saved);
        await Launch(null, autoload: true);
        Held("the third", saved);

        // Settings opened and closed without a change.
        var before = File.ReadAllText(settings);
        Setup.SettingsOverlay.Open("Saves");
        await Frames(3);
        Setup.SettingsOverlay.Close();
        await Frames(30);
        Held("    Settings opened and closed", saved);
        Check(File.ReadAllText(settings) == before, "    and nothing is written by it");
        if (!OperatingSystem.IsWindows())
        {
            // No rights to the file, and not damaged: the title waits, as it doesn't know the last slot.
            File.SetUnixFileMode(settings, UnixFileMode.None);
            await Launch(null, autoload: false);
            Check(Sign() == Words && !GameSettings.Autosave && Clears() == saved, $"no rights to read it: the sign says \"{Sign()}\", and nothing is saved by itself");
            File.SetUnixFileMode(settings, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await Launch(null, autoload: true);
            Held("    and in the launch after it", saved);
        }

        // Turned on in Settings, over the planet and its sign.
        Setup.SettingsOverlay.Open("Saves");
        await Frames(3);
        GameSettings.TrySet("autosave", true);
        Setup.SettingsOverlay.Close();
        await Frames(5);
        SaveFlow.FinishWrite(wait: true);
        await Frames(5);
        Check(!Sign().Contains(SaveTrouble.SettingsText[1]), $"turned on: the sign is gone ({Sign()})");
        await Level();
        Check(Clears() == saved + 1 && !Sign().Contains(AutosaveUi.FailedText[1]), $"    and a level is saved ({Clears()}, {Sign()})");
        await Picture("3-turned-on");
        await Launch(null, autoload: true);
        Check(GameSettings.Autosave && Sign() == "none", $"    at the next launch it is on, without a sign ({Sign()})");

        // A preset instead, before the game is continued.
        await Launch(Broken, autoload: false);
        Check(Sign() == Words, "damaged again: the sign is back");
        GameSettings.TrySet("autosave", false); GameSettings.TrySet("preset", "original"); // as SetupScreen.SaveAll
        await Frames(5);
        Check(Sign() == "none", $"Original REROLL is picked: the sign goes ({Sign()})");
        await Launch(null, autoload: false);
        Check(Sign() == "none" && !GameSettings.Autosave, "    and the next launch has none");

        // Turned off by the player: that is no news.
        await Launch("""{"preset":"chef","autosave":false,"lastSlot":0}""", autoload: true);
        Check(Sign() == "none", $"Autosave off by the player's choice: no sign ({Sign()})");
        await Level();
        Setup.SettingsOverlay.Open("Saves");
        await Frames(3);
        Setup.SettingsOverlay.Close();
        await Frames(30);
        Check(Sign() == "none" && !File.ReadAllText(settings).Contains("autosaveHeld"), $"    nor after a level and Settings ({Sign()})");
    }

    async Task Picture(string name)
    {
        if (DisplayServer.GetName() == "headless" || System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS") is not { Length: > 0 } folder) return;
        await Frames(20);
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = Host.Render.ViewportImage.Read(GetViewport());
        picture.SavePng(Path.Combine(folder, name + ".png"));
    }
}
#else
namespace KatamariReroll.Tests;
public partial class HeldSignContract : Godot.Node { }
#endif
