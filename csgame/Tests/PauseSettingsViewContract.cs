#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The paused mission stays in view behind the Settings page, with the game itself. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/pause_settings_view_contract.tscn -- --start-mission 1 --start-mission-direct
/// Before that: a window that changes its shape while the Settings panel, or another app, stops the game keeps the
/// mission in view.
/// The bird's page on the Home Planet keeps its own camera, light and active scene (-- --start-mission planet).
/// On both, the cursor runs while a direction is held, and answers a second direction pressed before the first is let go.
/// pause_settings_first_level_contract.tscn: the same in a new game's first level, REROLL's second tutorial mode, which
/// has Settings on its pause screen but no Retry.
/// pause_settings_narrow_contract.tscn: "Fill wide and tall windows" is off, and the window goes into full screen under Settings.
/// In a window, KATAMARI_SHOTS=folder also saves pictures of the pause, the page and the pause again.
public partial class PauseSettingsViewContract : Node
{
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            pad.EndFrame();
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        pad.EndFrame();
        if (press is { } last) pad.SetButton(last, false);
        await Frames(2);
        pad.EndFrame();
    }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        // macOS holds back the draws of a covered window. The interface draws in a deferred call; this comes after it.
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    static bool PageOpen => SceneManager.GetSceneByName(OptionsPage.SceneName) is { } scene && scene.IsValid() && scene.isLoaded;
    static U.Camera[] Cameras() => U.Camera.allCameras.Where(c => c.isActiveAndEnabled && c.gameObject.scene.name == OptionsPage.SceneName).ToArray();
    static U.Light[] Lights() => U.Object.FindObjectsOfType<U.Light>().Where(l => l.isActiveAndEnabled && l.gameObject.scene.name == OptionsPage.SceneName).ToArray();
    static string Ambient => $"{U.RenderSettings.ambientMode} {U.RenderSettings.ambientLight} {U.RenderSettings.fog}";

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), Narrow ? """{"preset":"chef","language":"english","wideScreen":false}""" : """{"preset":"chef","language":"english"}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            if (LaunchArgs.Get().Contains("planet")) await Planet(); else await Mission();
            if (failures == 0) GD.Print($"pause-settings-view-contract: PASS {checks}");
            else { GD.PrintErr($"pause-settings-view-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("pause-settings-view-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// The page's cursor with Down held for a second and a half, then Up pressed before Down is let go.
    async Task Cursor(string where)
    {
        var view = U.Object.FindObjectOfType<OptionsPageView>();
        var field = typeof(OptionsPageView).GetField("cursorLine", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        int Line() => (int)field.GetValue(view);
        async Task<int> Moves(int frames)
        {
            int moves = 0;
            for (int line = Line(); frames-- > 0; line = Line()) { pad.EndFrame(); await Frames(1); if (Line() != line) moves++; }
            return moves;
        }
        pad.SetButton(JoyButton.DpadDown, true);
        int held = await Moves(90);
        pad.SetButton(JoyButton.DpadDown, false);
        await Moves(10);
        // 0.4 s to the first repeat, then one every 0.05 s.
        Check(held is >= 15 and <= 25, $"{where}: Down held for 1.5 s moves the cursor {held} times");
        pad.SetButton(JoyButton.DpadDown, true);
        await Moves(3);
        int first = Line();
        pad.SetButton(JoyButton.DpadUp, true);
        await Moves(3);
        pad.SetButton(JoyButton.DpadDown, false);
        int second = await Moves(40);
        pad.SetButton(JoyButton.DpadUp, false);
        await Moves(10);
        Check(second > 0, $"{where}: Up pressed before Down is let go moves it too ({second} times from row {first})");
    }

    bool FirstLevel => Name == "FirstLevel";
    bool Narrow => Name == "Narrow";

    async Task Mission()
    {
        if (FirstLevel)
            await Until(() =>
            {
                if (Work?.siTutorial == null) return false;
                if (Work.u8GameMode == GI_GMODE.GI_GMODE_TUTORIAL_B) return true;
                Work.siTutorial.GoTutorialB = true; // as the film before the level leaves it
                return false;
            }, "the first level");
        await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
        await Frames(60);
        if (Narrow) { await FullScreen(); return; }
        await Resized();
        foreach (string preset in new[] { "chef", "original" })
        {
            GameSettings.Set("preset", preset);
            await Until(() => Work.u8Pause == Define.ON, "the pause", JoyButton.Start);
            await Frames(30);
            await Shot(preset + "-1pause");
            bool Prompt(string name) => U.Object.FindObjectsOfType<U.UI.Text>().Any(text => text.name == name && text.gameObject.activeInHierarchy);
            Check(Prompt("Text_Settings"), $"{preset}: the pause screen offers Settings");
            Check(Prompt("Text_Retry") == (preset == "chef" && !FirstLevel), $"{preset}: {(Prompt("Text_Retry") ? "and" : "but no")} Retry");
            var guide = (U.RectTransform)U.Object.FindObjectsOfType<U.UI.Text>().First(text => text.name == "Text_Settings").transform.parent;
            U.UI.Text Label(string name) => guide.Find(name).GetComponent<U.UI.Text>();
            float end = Label("Text_Settings").rectTransform.anchoredPosition.x + Label("Text_Settings").preferredWidth, back = Label("Text_Back").rectTransform.anchoredPosition.x;
            Check(end < back && Label("Text_Back").gameObject.activeInHierarchy, $"{preset}: Settings ends at {end:0}, before Back at {back:0} (shown: {string.Join(", ", Enumerable.Range(0, guide.childCount).Select(guide.GetChild).Where(child => child.gameObject.activeInHierarchy).Select(child => child.name))})");
            string active = SceneManager.GetActiveScene().name, ambient = Ambient;
            await Until(() => PageOpen, "the page", JoyButton.X);
            await Frames(30);
            Check(Cameras().Length == 0 && Lights().Length == 0, $"{preset}: the page adds {Cameras().Length} cameras and {Lights().Length} lights to the mission");
            Check(SceneManager.GetActiveScene().name == active && Ambient == ambient, $"{preset}: the active scene is {SceneManager.GetActiveScene().name}, its light {Ambient} (the pause had {active}, {ambient})");
            var view = U.Object.FindObjectOfType<OptionsPageView>();
            Check(view != null && view.isActiveAndEnabled && Work.u8Pause == Define.ON, $"{preset}: the page is up and the mission paused");
            await Shot(preset + "-2page");
            await Cursor(preset + ", over the pause");
            await Until(() => !SceneManager.GetSceneByName(OptionsPage.SceneName).IsValid() && !OptionsPage.Active, "the page's end", JoyButton.B);
            await Frames(30);
            Check(Work.u8Pause == Define.ON && SceneManager.GetActiveScene().name == active, $"{preset}: Back is the pause again");
            await Shot(preset + "-3pause");
            await Until(() => Work.u8Pause == Define.OFF, "play", JoyButton.Start);
            await Frames(30);
        }
    }

    /// The window changes its shape while Settings, or the app in front, stops the game: the still picture follows.
    async Task Resized()
    {
        var root = GetTree().Root;
        var before = root.Size;
        SubViewport View() => root.FindChildren("*", nameof(SubViewport), true, false).OfType<SubViewport>().FirstOrDefault(v => v.Size == new Vector2I(Work.renderTexture[0].width, Work.renderTexture[0].height) && v.FindChildren("*", nameof(Camera3D), true, false).Count > 0);
        foreach (bool settings in new[] { true, false })
        {
            string why = settings ? "Settings open" : "behind another app";
            root.Size = new Vector2I(1280, 720);
            await Frames(5);
            var at = (Work.renderTexture[0].width, Work.renderTexture[0].height);
            Check(View() != null, $"{why}: the mission is drawn at {at}");
            if (settings) Setup.SettingsOverlay.Open(); else GetTree().Paused = true;
            await Frames(3);
            foreach (var size in new[] { new Vector2I(1280, 960), new Vector2I(1720, 720) })
            {
                root.Size = size;
                await Frames(5);
                var now = (Work.renderTexture[0].width, Work.renderTexture[0].height);
                Check(now != at && View() != null, $"{why}, the window made {size}: the mission's picture is {now}, {(View() == null ? "without its view" : "with its view")}");
                Check(LaidOut == (U.Screen.width, U.Screen.height), $"    laid out for {LaidOut}, the screen is {U.Screen.width}x{U.Screen.height}");
                await Shot($"resized-{(settings ? "settings" : "away")}-{size.X}x{size.Y}");
            }
            string still = Pages();
            if (settings) Setup.SettingsOverlay.Close(); else GetTree().Paused = false;
            await Frames(5);
            await Shot($"resized-{(settings ? "settings" : "away")}-after");
            Check(Pages() == still, $"{why}: the interface stood as it does when the game goes on");
            if (Pages() != still) GD.Print($"      {still}\n      {Pages()}");
        }
        root.Size = before;
        await Frames(5);
        // The picture is drawn anew for each new size; the game's time doesn't go on for that.
        var puffs = U.Object.FindObjectsOfType<U.ParticleSystem>().Where(p => p.isPlaying && p.particleCount > 0).ToArray();
        if (puffs.Length == 0) throw new Exception("no effect plays in the mission");
        string Puffs() => string.Join(" ", puffs.Select(p => $"{p.name}:{p.time:0.0000}/{p.particleCount}"));
        GetTree().Paused = true;
        await Frames(3);
        string stood = Puffs();
        for (int i = 0; i < 30; i++) { root.Size = before + new Vector2I(8 * (i % 5 + 1), 0); await Frames(2); }
        Check(Puffs() == stood, $"30 new sizes under a stopped game: its {puffs.Length} effects stand still{(Puffs() == stood ? "" : $"\n      {stood}\n      {Puffs()}")}");
        GetTree().Paused = false;
        root.Size = before;
        await Frames(5);
    }

    sealed class FullWindow : WindowService.GameWindow
    {
        public override DisplayServer.WindowMode Mode { get; set; } = DisplayServer.WindowMode.Fullscreen;
    }

    /// The green button under Settings, with "Fill wide and tall windows" off. The mission's picture gets its size a
    /// second time once macOS says that the window is in full screen, and is empty until it is drawn again.
    async Task FullScreen()
    {
        var root = GetTree().Root;
        var (desktop, mac, presented) = (WindowService.Desktop, WindowService.MacFullScreen, Host.Render.RenderInterpolation.DebugPresented);
        var rows = (int[])typeof(MacFullScreen).GetField("chosen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var widths = (System.Collections.Generic.List<int>)typeof(SavedResolution).GetField("widths", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var heights = (System.Collections.Generic.List<int>)typeof(SavedResolution).GetField("heights", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        (int, int) Picture() => (Work.renderTexture[0].width, Work.renderTexture[0].height);
        var (row, first, drawn) = (rows[0], (widths[0], heights[0]), (0, 0));
        try
        {
            WindowService.MacFullScreen = true;
            Host.Render.RenderInterpolation.DebugPresented = () => drawn = Picture();
            (rows[0], widths[0], heights[0]) = (0, 1600, 900);
            Setup.SettingsOverlay.Open();
            await Frames(5);
            root.Size = new Vector2I(1728, 1080);
            await Frames(5);
            var moving = Picture();
            Check(moving == (1600, 900) && drawn == moving, $"while the window moves the picture is {moving}, drawn at {drawn}");
            WindowService.Desktop = new FullWindow();
            Host.MacFullScreen.Follow(true);
            await Frames(5);
            Check(Picture() == (1280, 720) && drawn == Picture(), $"in full screen it is {Picture()}, drawn at {drawn}");
            WindowService.Desktop = desktop;
            Host.MacFullScreen.Follow(false);
            await Frames(5);
            Check(Picture() == (1600, 900) && drawn == Picture(), $"and in the window again {Picture()}, drawn at {drawn}");
        }
        finally
        {
            Setup.SettingsOverlay.Close();
            (WindowService.Desktop, WindowService.MacFullScreen, Host.Render.RenderInterpolation.DebugPresented) = (desktop, mac, presented);
            (rows[0], (widths[0], heights[0])) = (row, first);
        }
    }

    /// Every page's size on the screen.
    static string Pages() => string.Join(" ", U.Object.FindObjectsOfType<U.Canvas>().Where(c => c.isActiveAndEnabled && c.isRootCanvas)
        .Select(c => $"{c.gameObject.scene.name}/{c.name}:{((U.RectTransform)c.transform).rect.size}@{((U.RectTransform)c.transform).lossyScale.x:0.0000}").Order());
    static (int, int) LaidOut => ((int)Last("lastWidth"), (int)Last("lastHeight"));
    static object Last(string name) => typeof(WideScreen).GetField(name, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

    async Task Planet()
    {
        await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded, "the planet");
        await Frames(60);
        await SceneManagerLoad("Option");
        var bird = U.Object.FindObjectOfType<KatamariPauseController>() ?? throw new Exception("no options page of the planet");
        await Frames(60);
        string active = SceneManager.GetActiveScene().name;
        OptionsPage.OpenFromBird(bird, OptionsPage.Play);
        await Until(() => PageOpen, "the page");
        await Frames(30);
        Check(Cameras().Length == 1 && SceneManager.GetActiveScene().name == OptionsPage.SceneName, $"the planet's page has its {Cameras().Length} camera and is the active scene ({SceneManager.GetActiveScene().name})");
        await Shot("planet-page");
        await Cursor("the bird's page");
        await Until(() => !SceneManager.GetSceneByName(OptionsPage.SceneName).IsValid() && !OptionsPage.Active, "the page's end", JoyButton.B);
        Check(SceneManager.GetActiveScene().name == active, $"and Back is {active} again ({SceneManager.GetActiveScene().name})");
    }

    async Task SceneManagerLoad(string name)
    {
        var load = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
        await Until(() => load.isDone, name);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PauseSettingsViewContract : Godot.Node { }
#endif
