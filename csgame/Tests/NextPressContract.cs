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
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Another button in the very frame after a question on the Home Planet is answered, with the game itself and a pad.
/// Original REROLL keeps its faults, Chef's choice has none of them. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/next_press_contract.tscn -- --start-mission planet
/// - "Quit Game?" No, then a shoulder button: the Prince flies off, and his planet still works when he is back.
/// - "Overwrite?" and "Load?" No, then cancel: the question whether to stop never stands over the live planet, and the page
///   opens and closes afterwards. Cancel, then confirm: the slots don't open under that question.
public partial class NextPressContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T The<T>() where T : U.Object => U.Object.FindObjectOfType<T>() ?? throw new Exception($"no {typeof(T).Name}");
    static bool Quitting => SceneManager.GetSceneByName("GameEnd2") is { } scene && scene.IsValid() && scene.isLoaded;

    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Select") Work.siGame.firstOujiStar = 1; };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet");
            if (!SaveFlow.TrySave(Work, SaveManager2.Slot.ONE)) throw new Exception("no game saved");
            foreach (bool chef in new[] { true, false })
            {
                foreach (int later in new[] { 6, 1 }) await Quit(chef, later);
                foreach (bool load in new[] { false, true }) { await StopFirst(chef, load); await SlotsUnder(chef, load); }
            }
            if (failures == 0) GD.Print($"next-press-contract: PASS {checks}");
            else { GD.PrintErr($"next-press-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("next-press-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- Driving the game

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, double seconds = 30)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            await Frames(1);
        }
    }

    async Task Press(JoyButton button)
    {
        pad.SetButton(button, true);
        await Frames(3);
        pad.SetButton(button, false); pad.EndFrame();
        await Frames(6);
    }

    /// `first` pressed, and `then` so many frames `later`. Returns the frame, counted from the first press, in which its answer was seen to be taken.
    async Task<int> Together(JoyButton first, Func<bool> taken, JoyButton then, int later)
    {
        int seen = -1;
        pad.SetButton(first, true);
        for (int i = 0; i < later + 4; i++)
        {
            if (seen < 0 && taken()) seen = i;
            if (i == 3) { pad.SetButton(first, false); pad.EndFrame(); }
            if (i == later) pad.SetButton(then, true);
            await Frames(1);
            if (Trace) GD.Print($"      frame {i}: {state()}, taken {taken()}");
        }
        pad.SetButton(first, false); pad.SetButton(then, false); pad.EndFrame();
        await Frames(3);
        if (seen < 0) throw new Exception($"{first} answers nothing");
        return seen;
    }
    static readonly bool Trace = System.Environment.GetEnvironmentVariable("KATAMARI_NEXT_PRESS_TRACE") == "1";
    Func<string> state = () => "";
    UIOujiStarSave page;
    SaveSlotSelector slots;

    /// The Home Planet anew, its Prince away from every spot.
    async Task<OujiStarCharacter> Planet(bool chef)
    {
        GameSettings.Set("preset", chef ? "chef" : "original");
        StartsMover.firstStarKind = StartsMover.STAR_KIND.OUJI_STAR;
        var old = U.Object.FindObjectOfType<StartsMover>();
        SceneManager.LoadScene("UI_MainMenu");
        await Until(() => U.Object.FindObjectOfType<StartsMover>() is { } mover && mover != old && mover.PortCanTravel && U.Object.FindObjectOfType<OujiStarCharacter>() is { PortMenuReady: true }, "the planet anew");
        await Frames(60);
        var prince = The<OujiStarCharacter>();
        if (prince.GetSelectedObjectType() != null) throw new Exception("he stands at a spot");
        return prince;
    }

    // ---- What is checked

    async Task Quit(bool chef, int later)
    {
        var prince = await Planet(chef);
        var mover = The<StartsMover>();
        if (!Get<U.GameObject[]>(mover, "_gObjects_oujiStar").Any(o => prince.transform.IsChildOf(o.transform))) throw new Exception("the Prince is not among what a flight switches off");
        await Press(JoyButton.Start);
        await Until(() => Quitting, "Quit Game?");
        await Frames(40);
        state = () => $"{mover.PortStarKind}, prince {prince.isActiveAndEnabled}, in the question {Get<bool>(prince, "_is_scene_gameend")}, asking {Quitting}";
        await Together(JoyButton.A, () => mover.gameObject.activeSelf, JoyButton.LeftShoulder, later);
        await Until(() => mover.PortStarKind != StartsMover.STAR_KIND.OUJI_STAR && mover.PortCanTravel, "the flight");
        await Frames(60);
        await Press(JoyButton.RightShoulder);
        await Until(() => mover.PortStarKind == StartsMover.STAR_KIND.OUJI_STAR && mover.PortCanTravel, "the way back");
        await Frames(60);
        bool ready = prince.PortMenuReady, stuck = Get<bool>(prince, "_is_scene_gameend");
        await Press(JoyButton.Start);
        await Frames(60);
        bool dead = !chef && later == 1;
        Check(ready == !dead && stuck == dead && Quitting == !dead,
            $"{Name(chef)}, Quit Game? No and L1 {later} frames later, there and back: ready {ready}, still in the question {stuck}, Start asks again {Quitting}");
    }

    static string Name(bool chef) => chef ? "Chef's choice" : "Original REROLL";

    /// The page as from the house, but he is not at it: as if he had walked on.
    async Task Question(bool chef, bool load)
    {
        var prince = await Planet(chef);
        page = Get<UIOujiStarSave>(prince, "_uiOujiStarSave");
        slots = Get<SaveSlotSelector>(page, "_saveSlotSelector");
        state = () => $"asking {page.ShowingDialog()}, page {page.Showing()}, slots {slots.Showing()}";
        Visit(prince, page);
        await Frames(30);
        if (load) await Press(JoyButton.DpadRight);
        await Press(JoyButton.A);
        await Until(() => Get<bool>(slots, "_canUpdate"), "the slots");
        await Frames(10);
        await Press(JoyButton.A);
        if (!page.ShowingDialog()) throw new Exception("no question");
        await Frames(20);
    }

    static void Visit(OujiStarCharacter prince, UIOujiStarSave page)
    {
        page.Show(prince);
        typeof(OujiStarCharacter).GetMethod("DisableMainMenu", Any).Invoke(prince, null);
    }

    async Task StopFirst(bool chef, bool load)
    {
        string who = $"{Name(chef)}, {(load ? "Load" : "Overwrite")}? No and cancel in the next frame";
        await Question(chef, load);
        await Together(JoyButton.A, () => !page.ShowingDialog(), JoyButton.B, 1);
        await Frames(10);
        bool stray = page.ShowingDialog() && !page.Showing();
        Check(page.ShowingDialog() && stray == !chef, $"{who}: whether to stop is asked {(page.Showing() ? "on the page" : "over the live planet")}");
        await Press(JoyButton.A); // No
        await Frames(180);
        Check(Get<bool>(slots, "_canUpdate") == chef, $"    No: the slots {(Get<bool>(slots, "_canUpdate") ? "are back" : "never come up")}");
        if (!page.Showing()) { Visit(The<OujiStarCharacter>(), page); await Frames(60); }
        for (int i = 0; i < 3 && page.Showing(); i++) { await Press(JoyButton.B); await Frames(60); }
        Check(page.Showing() == !chef, $"    cancel {(page.Showing() ? "no longer closes" : "closes")} the page");
    }

    async Task SlotsUnder(bool chef, bool load)
    {
        string who = $"{Name(chef)}, {(load ? "Load" : "Overwrite")}? cancel and confirm in the next frame";
        await Question(chef, load);
        await Together(JoyButton.B, () => !page.ShowingDialog(), JoyButton.A, 1);
        await Frames(120);
        if (!page.ShowingDialog()) throw new Exception("whether to stop is not asked");
        Check(slots.Showing() == !chef, $"{who}: under the question whether to stop {(slots.Showing() ? "the slots are open" : "is nothing")}");
        await Press(JoyButton.B); // stop
        await Frames(60);
        Check(!page.Showing() && slots.Showing() == !chef, $"    stopped: the slots {(slots.Showing() ? "still take input on the planet" : "are gone")}");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class NextPressContract : Godot.Node { }
#endif
