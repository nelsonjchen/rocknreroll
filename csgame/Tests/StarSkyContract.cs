#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// View Constellations, with the game itself and a pad. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/star_sky_contract.tscn -- --start-mission planet
/// - After ten idle seconds the hand is hidden and the sky turns. In Chef's choice confirm and a click then only
///   bring the hand back; in Original REROLL they open what lies under it.
/// - The mouse moved out of the middle brings the hand back: in Chef's choice the sky then turns only as it steers, and a
///   click opens the star under the hand. Original REROLL turns it on by itself, without its buttons' line.
/// - Once the way out is chosen, no press changes it or opens anything while the planet loads, in both.
public partial class StarSkyContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static void Set(object of, string name, object value) => of.GetType().GetField(name, Any).SetValue(of, value);

    readonly Rewired.TouchGamepad pad = new();
    StarSky sky;
    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    IStarPoint Star => Get<IStarPoint>(sky, "_iStarPointSelected");
    bool Asking => Get<UIDialogYesNo2>(sky, "_uiDialogYesNo").gameObject.activeSelf;
    bool Card => Get<UIStarSky>(sky, "_uiStarSky").Showing();
    bool Hand => Get<U.RectTransform>(sky, "_rect_cursor").gameObject.activeSelf;
    bool Turning => Get<bool>(sky, "is_auto_ratation");
    static bool Here => SceneManager.GetActiveScene().name == "UI_Star";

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
            foreach (var mission in Work.siMission) mission.u16ClearCount = mission.u8FallenStarCount = 1;

            foreach (bool chef in new[] { false, true })
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                await HiddenHand(chef);
                await Steered(chef);
                foreach (var press in new JoyButton?[] { null, JoyButton.B, JoyButton.A }) await Leave("Cube_kinoko", press);
                await Leave("Cube_earch", JoyButton.B);
                await Leave(null, JoyButton.LeftShoulder);
                await Leave(null, JoyButton.LeftShoulder, atOnce: true);
            }

            if (failures == 0) GD.Print($"star-sky-contract: PASS {checks}");
            else { GD.PrintErr($"star-sky-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("star-sky-contract: FAIL " + e); code = 1; }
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
    }

    async Task Press(JoyButton button, int after = 6)
    {
        pad.SetButton(button, true);
        await Frames(2);
        pad.SetButton(button, false); pad.EndFrame();
        await Frames(after);
    }

    async Task Mouse(float x, float y)
    {
        var at = GetTree().Root.GetVisibleRect().Size * new Vector2(x, y);
        using (var move = new InputEventMouseMotion { Position = at, GlobalPosition = at }) Input.ParseInputEvent(move);
        await Frames(3);
    }

    async Task Click()
    {
        var at = GetTree().Root.GetVisibleRect().Size / 2;
        foreach (bool down in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down, Position = at, GlobalPosition = at });
            await Frames(3);
        }
        await Frames(3);
    }

    async Task Open()
    {
        await Until(() => U.Object.FindObjectOfType<StartsMover>() is { } mover && mover.PortCanTravel, "the planet at rest");
        await Frames(30);
        Work.visibleGuideMeteor = false;
        Work.playMission = DefineEnum.GAMEINFO_MIS.GAMEINFO_MIS_01;
        StartsMover.firstStarKind = StartsMover.STAR_KIND.OUJI_STAR;
        SceneManager.LoadScene("UI_Star");
        await Until(() => Here && U.Object.FindObjectOfType<StarSky>() != null, "the sky");
        sky = U.Object.FindObjectOfType<StarSky>();
        await Until(() => Get<int>(sky, "startWait") == 0, "the sky's first frames");
        await Frames(10);
    }

    /// Turns the sky so that this one lies under the hand (the angles StarSky gives them), or `ahead` degrees before it.
    void Aim(string name, float ahead = 0)
    {
        var (high, round) = name == "Cube_kinoko" ? (14.161f, 354.04f) : (22.88f, 114.77f);
        void Turn(string field, float angle)
        {
            var part = Get<U.Transform>(sky, field);
            var angles = part.localEulerAngles;
            angles.z = angle;
            part.localEulerAngles = angles;
        }
        Turn("_tran_tate", high);
        Turn("_tran_yoko", round + ahead);
    }

    // ---- What is checked

    async Task HiddenHand(bool chef)
    {
        string who = chef ? "Chef's choice" : "Original REROLL";
        await Open();
        foreach (bool click in new[] { false, true })
        {
            string press = click ? "a click" : "confirm";
            await Until(() => Turning && !Hand, "the sky turning by itself");
            Aim("Cube_kinoko", 10);
            await Until(() => Turning && !Hand && Star?.name == "Cube_kinoko", "the Space Mushroom under the hidden hand");
            if (click) await Click(); else await Press(JoyButton.A);
            Check(Asking == !chef, $"{who}: the hand hidden, {press} {(Asking ? "opens the question about the Space Mushroom" : "asks nothing")}");
            if (chef)
            {
                Check(Hand && !Card && Star?.name == "Cube_kinoko", $"    it brings the hand back, on the Space Mushroom ({Hand}, {Star?.name})");
                if (click) await Click(); else await Press(JoyButton.A);
                Check(Asking, "    and the next one opens the question");
            }
            await Press(JoyButton.B, 20);
            if (Asking) throw new Exception("the question stays open");
        }
        await Press(JoyButton.B, 0);
        await Until(() => !Here, "the planet");
    }

    async Task Steered(bool chef)
    {
        string who = chef ? "Chef's choice" : "Original REROLL";
        await Open();
        var guide = Get<U.GameObject>(sky, "_go_guide");
        await Until(() => Turning && !Hand, "the sky turning by itself");
        await Mouse(.51f, .5f);
        await Frames(30);
        Check(Turning && !Hand, $"{who}, the sky turning by itself: the mouse moved near the middle leaves it so");
        await Mouse(.95f, .5f);
        await Frames(60);
        Check(Hand && Turning == !chef && guide.activeSelf == chef, $"    moved to the side, the hand is back ({Hand}), the sky {(Turning ? "still turns by itself" : "is steered")}, its buttons' line {(guide.activeSelf ? "there" : "hidden")}");
        await Frames(720);
        Check(Hand && Turning == !chef, $"    left there for twelve seconds: {(Turning ? "it turns by itself too" : "only steered")}, the hand {Hand}");
        await Mouse(.5f, .5f);
        await Frames(120);
        Aim("Cube_kinoko");
        await Until(() => { Aim("Cube_kinoko"); Set(sky, "_beforeCursorPos", new U.Vector2(9, 9)); return Star?.name == "Cube_kinoko"; }, "the Space Mushroom under the hand", 5);
        await Click();
        Check(Asking, "    back in the middle, one click opens the star under the hand");
        await Press(JoyButton.B, 20);
        await Until(() => Turning && !Hand, "the sky turning by itself again");
        await Press(JoyButton.B, 0);
        await Until(() => !Here, "the planet");
    }

    /// Leaves for the Space Mushroom or the Earth by their question, or by cancel (null), and presses once more,
    /// a few frames later or in the very next one.
    async Task Leave(string to, JoyButton? press, bool atOnce = false)
    {
        await Open();
        var kind = to switch { "Cube_kinoko" => StartsMover.STAR_KIND.KINOKO, "Cube_earch" => StartsMover.STAR_KIND.EARCH, _ => StartsMover.STAR_KIND.OUJI_STAR };
        PlanetHold hold = null;
        if (to != null)
        {
            await Until(() =>
            {
                Aim(to); // the sky swings back to the star it opened on
                Set(sky, "_beforeCursorPos", new U.Vector2(9, 9)); // it looks under the hand again
                return Star?.name == to;
            }, to + " under the hand", 5);
            await Frames(5);
            if (Turning) throw new Exception("the sky turns by itself already");
            await Press(JoyButton.A);
            if (!Asking) throw new Exception("no question");
            await Press(JoyButton.DpadLeft);
            hold = new PlanetHold();
            pad.SetButton(JoyButton.A, true);
            await Until(() => !Asking, "the answer");
        }
        else { hold = new PlanetHold(); pad.SetButton(JoyButton.B, true); }
        await Frames(atOnce ? 1 : 2);
        pad.SetButton(JoyButton.A, false); pad.SetButton(JoyButton.B, false); pad.EndFrame();
        if (!atOnce) await Frames(1);
        string how = $"{kind} chosen, then {press?.ToString() ?? "nothing"}{(atOnce ? " in the next frame" : "")}";
        if (!Here) throw new Exception("no wait to press in");
        bool opened = false, comet = false;
        int waited = 0;
        if (press is { } button) pad.SetButton(button, true);
        for (; Here; waited++)
        {
            if (waited > 6000) throw new Exception("never: the planet");
            if (waited == 60) hold.Dispose();
            if (waited == 2 && press is { } held) { pad.SetButton(held, false); pad.EndFrame(); }
            await Frames(1);
            if (!Here || sky == null) break;
            opened |= Asking || Card;
            comet |= Get<MeteorMaker>(sky, "_meteorMaker").IsMeteorPlay;
        }
        pad.ReleaseAll();
        await Until(() => U.Object.FindObjectOfType<StartsMover>() != null, "the planet's mover");
        await Frames(3);
        var there = U.Object.FindObjectOfType<StartsMover>().PortStarKind;
        Check(there == kind, $"{how}: he lands on {there} ({waited} frames later)");
        Check(!opened && !comet, $"    and nothing opens or flies meanwhile ({opened}, {comet})");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class StarSkyContract : Godot.Node { }
#endif
