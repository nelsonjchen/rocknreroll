#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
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

/// The Prince left alone on his planet and on the Earth, and the quick menu opened while he walks. With the game
/// itself and a pad; HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/planet_idle_contract.tscn -- --start-mission planet
/// - A short tap starts his 15 idle seconds again in Chef's choice. Original REROLL goes on counting from before it.
/// - He drifts off by himself after them, and a push ends that and shows the spot he is over, in both.
/// - Left for another planet while he drifts, the Earth shows its spots again on the return in Chef's choice.
/// - A direction still held from the walk does not move the quick menu's cursor; pressed again it does.
public partial class PlanetIdleContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T Menu<T>(string name) => (T)typeof(PlanetQuickMenu).GetField(name, Any).GetValue(null);
    static StartsMover Mover => U.Object.FindObjectOfType<StartsMover>() ?? throw new Exception("no StartsMover");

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
            await Frames(120);

            var (home, earth) = (StartsMover.STAR_KIND.OUJI_STAR, StartsMover.STAR_KIND.EARCH);
            await HeldIntoMenu(home, JoyButton.DpadDown);
            await HeldIntoMenu(home, JoyButton.DpadUp);
            await HeldIntoMenu(home, null);
            await HeldIntoMenu(earth, JoyButton.DpadUp);
            foreach (bool chef in new[] { false, true })
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                await Go(home);
                await Tap("his planet", chef, () => Mover.PortOujiStarRotator.IsAutoMove());
                await Go(earth);
                await Tap("the Earth", chef, Drifting);
                await Drift(chef);
            }

            if (failures == 0) GD.Print($"planet-idle-contract: PASS {checks}");
            else { GD.PrintErr($"planet-idle-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("planet-idle-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- Driving the game

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, double seconds = 60)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            await Frames(1);
        }
        await Frames(2);
    }

    async Task Press(JoyButton button, int hold = 3)
    {
        pad.SetButton(button, true);
        await Frames(hold);
        pad.SetButton(button, false); pad.EndFrame();
        await Frames(6);
    }

    async Task Go(StartsMover.STAR_KIND there)
    {
        await Until(() => Mover.PortCanTravel, "the Prince at rest");
        await Frames(30);
        if (Mover.PortStarKind == there) return;
        var next = Mover.PortStarKind + 1 >= StartsMover.STAR_KIND.MAX ? StartsMover.STAR_KIND.EARCH : Mover.PortStarKind + 1;
        await Press(next == there ? JoyButton.LeftShoulder : JoyButton.RightShoulder);
        await Until(() => Mover.PortStarKind == there && Mover.PortCanTravel, $"{there}");
    }

    static bool Drifting() => Get<bool>(Mover.PortEarth, "_autoMove");

    // ---- What is checked

    /// null: the left stick, held down.
    async Task HeldIntoMenu(StartsMover.STAR_KIND planet, JoyButton? held)
    {
        await Go(planet);
        await Until(() => !PlanetQuickMenu.Blocking, "the menu free");
        await Frames(30);
        string way = held?.ToString() ?? "the stick down";
        void Hold(bool on)
        {
            if (held is { } button) pad.SetButton(button, on); else pad.SetAxis(JoyAxis.LeftY, on ? 1 : 0);
            if (!on) pad.EndFrame();
        }
        Hold(true);
        await Frames(10);
        await Press(JoyButton.Back);
        if (!Menu<bool>("open")) throw new Exception("the quick menu did not open");
        int start = Menu<IList>("rows").Cast<object>().ToList().FindIndex(row => Get<IList>(row, "Children") is { } spots && Get<StartsMover.STAR_KIND>(spots[0], "Planet") == planet);
        await Frames(60);
        Check(Menu<int>("cursor") == start && Mover.PortStarKind == planet, $"{planet}, {way} held from the walk: the quick menu stays on row {start} ({Menu<int>("cursor")}) and he on the planet ({Mover.PortStarKind})");
        Hold(false);
        await Frames(6);
        int before = Menu<int>("cursor"), rows = Menu<IList>("rows").Count;
        await Press(JoyButton.DpadDown);
        Check(Menu<int>("cursor") == (before + 1) % rows, $"    let go, one press moves it one row ({before} to {Menu<int>("cursor")} of {rows})");
        await Press(JoyButton.Back);
        if (Menu<bool>("open")) throw new Exception("the quick menu stays open");
    }

    async Task Push(int frames)
    {
        pad.SetButton(JoyButton.DpadDown, true);
        await Frames(frames);
        pad.SetButton(JoyButton.DpadDown, false); pad.EndFrame();
    }

    /// The idle count looks at the pad once a second: the long push ends the counts running, so that the looks are
    /// 61 frames apart from its end, and the tap falls between two of them.
    async Task Tap(string planet, bool chef, Func<bool> drifting)
    {
        await Push(90);
        await Frames(625);
        if (drifting()) throw new Exception($"{planet}: he drifts after 10 s");
        await Push(12);
        int waited = 0;
        for (; !drifting() && waited < 1200; waited++) await Frames(1);
        Check(chef ? waited is > 880 and < 940 : waited < 400, $"{planet}, {(chef ? "Chef's choice" : "Original REROLL")}: tapped after 10 s, he drifts off {waited / 60f:0.0} s later");
        await Push(3);
        await Frames(3);
        Check(!drifting(), "    and a push ends that");
    }

    async Task Drift(bool chef)
    {
        string who = chef ? "Chef's choice" : "Original REROLL";
        var earth = Mover.PortEarth;
        var spot = earth.PortMissionSpots[1].GetComponent<EarchObject>(); // Make a Star 1, open from the start
        // Turns the globe until the spot lies `degrees` off the Prince's place.
        async Task Under(float degrees)
        {
            var center = earth.PortSphere.position;
            U.Vector3 from = spot.transform.position - center, to = earth.PortCharacter.position - center;
            earth.PortSphere.rotation = U.Quaternion.AngleAxis(degrees, U.Vector3.right) * U.Quaternion.FromToRotation(from, to) * earth.PortSphere.rotation;
            await Frames(6);
        }
        await Under(60);
        await Until(Drifting, "the drift");
        await Under(0);
        Check(earth.PortSelected == null && Get<EarchObject>(earth, "_autoMoveSelectEarchObject") == spot, $"the Earth, {who}: drifting over a spot shows nothing");
        await Push(2);
        await Frames(4);
        Check(earth.PortSelected == spot, "    a push shows it");

        await Under(60);
        await Until(Drifting, "the drift again");
        await Go(StartsMover.STAR_KIND.OUJI_STAR);
        await Go(StartsMover.STAR_KIND.EARCH);
        await Under(60);
        await Under(0);
        Check((earth.PortSelected == spot) == chef, $"    left while he drifted and back: the spot {(earth.PortSelected == spot ? "shows" : "shows nothing")}");
        await Push(90);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PlanetIdleContract : Godot.Node { }
#endif
