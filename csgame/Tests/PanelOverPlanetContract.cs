#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using KatamariReroll.Setup;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Settings panel over the Home Planet: what REROLL shows of a setting follows a change made in it. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/panel_over_planet_contract.tscn -- --start-mission planet
/// - Vibration: the bird moves while it is on and stands still while it is off.
/// - Autosave, with the house's SAVE cards open: "Autosave" stands under the slot it writes to, and nowhere with it off.
public partial class PanelOverPlanetContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T The<T>() where T : U.Object => U.Object.FindObjectOfType<T>() ?? throw new Exception($"no {typeof(T).Name}");
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            await Frames(1);
        }
        await Frames(2);
    }

    /// The panel open over the game while something is changed in it.
    async Task Panel(string tab, Action change)
    {
        SettingsOverlay.Open(tab);
        await Frames(5);
        if (!SettingsOverlay.IsOpen || !GetTree().Paused) throw new Exception("the panel is not open");
        change();
        await Frames(5);
        SettingsOverlay.Close();
        await Frames(10);
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":true}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Select") Work.siGame.firstOujiStar = 1; };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet");
            await Frames(120);
            await Reshaped();
            await FullScreen();
            await Bird();
            await Cards();
            if (failures == 0) GD.Print($"panel-over-planet-contract: PASS {checks}");
            else { GD.PrintErr($"panel-over-planet-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("panel-over-planet-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// The window takes another shape under a stopped game: the quick menu and its hint stand as they do when it goes on.
    async Task Reshaped()
    {
        var root = GetTree().Root;
        string Stands(string layer) => typeof(PlanetQuickMenu).GetField(layer.EndsWith("Hint") ? "hintLayer" : "layer", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null) is not CanvasLayer shown
            || !IsInstanceValid(shown) || shown.IsQueuedForDeletion() || shown.GetChildCount() == 0 ? "nothing"
            : string.Join(" ", shown.GetChildren().OfType<Control>().Select(c => $"{c.GetGlobalRect()}"));
        foreach (var layer in new[] { "RockAndRerollPlanetMenuHint", "RockAndRerollPlanetMenu" })
        {
            bool menu = layer == "RockAndRerollPlanetMenu";
            async Task Back() { pad.SetButton(JoyButton.Back, true); await Frames(3); pad.SetButton(JoyButton.Back, false); pad.EndFrame(); await Frames(20); }
            if (menu) await Back();
            string wide = Stands(layer);
            GetTree().Paused = true;
            await Frames(2);
            root.Size = new Vector2I(1280, 960);
            await Frames(5);
            string still = Stands(layer);
            GetTree().Paused = false;
            await Frames(5);
            Check(wide != "nothing" && Stands(layer) != wide && still == Stands(layer), $"{layer}: at {wide}; the window made 4:3 under a stopped game, at {still}; when it goes on, at {Stands(layer)}");
            root.Size = new Vector2I(1280, 720);
            await Frames(5);
            if (menu) await Back();
        }
        await Frames(30);
    }

    sealed class FullWindow : WindowService.GameWindow
    {
        public override DisplayServer.WindowMode Mode { get; set; } = DisplayServer.WindowMode.Fullscreen;
    }

    /// macOS has moved the window into its full screen while Settings stops the game: the planet is drawn as it is then.
    async Task FullScreen()
    {
        var root = GetTree().Root;
        var (desktop, mac) = (WindowService.Desktop, WindowService.MacFullScreen);
        string Drawn() => string.Join(" ", root.FindChildren("*", nameof(Camera3D), true, false).OfType<Camera3D>().Select(c => $"{c.Fov:0.0}"));
        if (!KatamariReroll.Host.MacFullScreen.Bound) throw new Exception("the game has no display settings yet");
        string window = Drawn();
        try
        {
            WindowService.MacFullScreen = true;
            SettingsOverlay.Open();
            await Frames(5);
            root.Size = new Vector2I(1280, 800);
            await Frames(5);
            WindowService.Desktop = new FullWindow();
            KatamariReroll.Host.MacFullScreen.Follow(true);
            await Frames(5);
            string still = Drawn();
            SettingsOverlay.Close();
            await Frames(5);
            Check(window != Drawn() && still == Drawn(), $"a 16:10 full screen under Settings: the planet is drawn with {still}, and with {Drawn()} when the game goes on ({window} in the window)");
        }
        finally
        {
            WindowService.Desktop = desktop;
            root.Size = new Vector2I(1280, 720);
            KatamariReroll.Host.MacFullScreen.Follow(false);
            WindowService.MacFullScreen = mac;
        }
        await Frames(10);
    }

    async Task Bird()
    {
        var bird = Get<U.Animator>(The<OujiStarCharacter>(), "_animator_bird");
        SetupScreen.GameChoice Vibration() => SettingsControls.Rows()[1];
        if (!Vibration().Enabled()) throw new Exception("no pad for Vibration");
        Work.isVibration[0] = true;
        The<OujiStarCharacter>().UpdateBirdAnimator(); // as the planet shows it on arrival
        Check(bird.speed == 1f, $"Vibration on: the bird moves ({bird.speed})");
        foreach (string preset in new[] { "chef", "original" })
        {
            await Panel("Controls", () => { GameSettings.Set("preset", preset); Vibration().Set(1); });
            Check(!Work.isVibration[0] && bird.speed == 0f, $"{preset}: Vibration turned off in the panel, the bird stands still ({bird.speed})");
            await Panel("Controls", () => Vibration().Set(0));
            Check(Work.isVibration[0] && bird.speed == 1f, $"{preset}: turned on again, it moves ({bird.speed})");
        }
        GameSettings.Set("preset", "chef");
    }

    async Task Cards()
    {
        GameSettings.Set("autosave", true);
        SaveManager2.Save(Work, SaveManager2.Slot.TWO);
        SaveFlow.Saved(SaveManager2.Slot.TWO);
        if (SaveFlow.AutosaveSlot != 1) throw new Exception($"autosave writes slot {SaveFlow.AutosaveSlot}");
        var house = The<UIOujiStarSave>();
        var slots = Get<SaveSlotSelector>(house, "_saveSlotSelector");
        var description = Get<U.UI.Text>(slots, "_text_description");
        var cards = Get<U.GameObject[]>(slots, "_go_saveDataDetail");
        U.UI.Text Mark() => description.transform.parent.Find("Text_Autosave") is { } mark && mark.gameObject.activeInHierarchy ? mark.GetComponent<U.UI.Text>() : null;
        bool Under(int slot) => Mark() is { } mark && mark.rectTransform.anchoredPosition.x == ((U.RectTransform)cards[slot].transform).anchoredPosition.x;
        // SAVE chosen in the house.
        async Task Show()
        {
            await Frames(30);
            pad.SetButton(JoyButton.A, true);
            await Frames(3);
            pad.SetButton(JoyButton.A, false); pad.EndFrame();
            await Until(() => Get<bool>(slots, "_canUpdate"), "the cards");
        }
        house.Show(The<OujiStarCharacter>());
        await Show();
        Check(Under(1), "Autosave on: the word stands under the second card");
        await Panel("Saves", () => GameSettings.Set("autosave", false));
        Check(Get<bool>(slots, "_canUpdate") && Mark() == null, "turned off in the panel over the cards: no word");
        await Panel("Saves", () => GameSettings.Set("autosave", true));
        Check(Under(1), "turned on again: the word is back");
        GameSettings.Set("autosave", false);
        slots.Hide();
        await Show();
        Check(Mark() == null, "cards opened with autosave off: no word");
        await Panel("Saves", () => GameSettings.Set("autosave", true));
        Check(Under(1), "turned on over them: the word stands there");
        slots.Hide();
        await Panel("Saves", () => { });
        Check(Mark() == null, "the cards closed: the panel brings no word back");
        // The planet left with the cards open, then the panel elsewhere: no cards and no bird to change.
        await Show();
        SceneManager.LoadScene("UI_Collection_Top");
        await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() == null, "the planet's end");
        await Panel("Saves", () => { GameSettings.Set("autosave", false); SettingsControls.Rows()[1].Set(1); });
        Check(description == null && !GetTree().Paused && !Work.isVibration[0], "both changed in the panel away from the planet");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PanelOverPlanetContract : Godot.Node { }
#endif
