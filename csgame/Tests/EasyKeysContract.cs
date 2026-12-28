#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using MyGame.InputStatus;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The tutorial's pictures of the moves on a keyboard, with the game itself: what a box shows is pressed, and must light
/// that box. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/easy_keys_contract.tscn -- --start-mission planet
/// - Simple controls with "Easy-controls tutorial pictures" off: REROLL's keys, of which most do something else.
/// - Simple controls with them on: every box is right. Usual controls: REROLL's own, before and after.
/// - A controller with Simple controls: the left stick sideways is box 8's move, as its picture says.
/// In a window, KATAMARI_SHOTS=folder saves the pages.
public partial class EasyKeysContract : Node
{
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static MyGame.InputController Input => SingletonMonoBehaviour<MyGame.InputController>.Instance;

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    public override void _Process(double delta)
    {
        // macOS stops drawing a covered window.
        if (!string.IsNullOrEmpty(Shots)) Callable.From(() => RenderingServer.ForceDraw()).CallDeferred();
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"sound":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") Engine.MaxFps = 0;
            for (int i = 0; !(SceneManager.GetSceneByName("UI_MainMenu").isLoaded && !Work.isInitGameState); i++) { if (i > 20000) throw new Exception("no planet"); await Frames(1); }
            await Frames(60);
            await Tutorial();
            if (failures == 0) GD.Print($"easy-keys-contract: PASS {checks}");
            else { GD.PrintErr($"easy-keys-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("easy-keys-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    static void Send(Key key, bool down)
    {
        using var press = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = down };
        Godot.Input.ParseInputEvent(press);
        Godot.Input.FlushBufferedEvents();
    }

    /// The key of this control in the game's own table.
    static Key Of(KeyMap control) => Input.GetKeyboardMap(control) switch
    {
        U.KeyCode.LeftShift => Key.Shift, U.KeyCode.LeftControl => Key.Ctrl, var key => Enum.Parse<Key>(key.ToString()),
    };

    async Task Reach(int step)
    {
        var next = step == 1 ? Key.Enter : Key.Tab;
        for (int i = 0; Work.siTutorial.u8Step != step; i++)
        {
            if (i > 8000) throw new Exception($"never at the tutorial's step {step}, still at {Work.siTutorial.u8Step}");
            if (Work.manGame?.sMsgSys is { } talk && talk.u8Job != 0) talk.gYm_MessageForceEnd();
            if (i % 60 is 0 or 4) Send(next, i % 60 == 0);
            await Frames(1);
        }
        Send(next, false);
        await Frames(120);
    }

    /// The boxes (from 1) of page 1 or 2 that light up while `hold` runs and the katamari comes to rest.
    async Task<string> Lit(int page, Func<Task> hold)
    {
        int bits = 0;
        bool done = false;
        async Task Watch() { while (!done) { bits |= Work.siTutorial.u8Trigger[page - 1]; await Frames(1); } }
        var watch = Watch();
        await hold();
        await Frames(100);
        done = true;
        await watch;
        return string.Join(",", Enumerable.Range(0, 8).Where(i => (bits >> i & 1) != 0).Select(i => i + 1));
    }

    Task<string> Press(int page, int times, int frames, params KeyMap[] controls) => Lit(page, async () =>
    {
        for (int i = 0; i < times; i++)
            foreach (bool down in new[] { true, false })
            {
                foreach (var control in controls) Send(Of(control), down);
                await Frames(down ? frames : 6);
            }
    });

    static U.Transform Box(int page, int box) =>
        ((U.GameObject[])typeof(TutorialUI).GetField($"objPage{page}", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(U.Object.FindObjectOfType<TutorialUI>()))
            .Single(shown => shown != null && shown.activeInHierarchy).transform.Find(box.ToString());

    /// The controls whose keys a box shows.
    static KeyMap[] Shown(int page, int box) => Box(page, box).GetComponentsInChildren<KeyImageCheck>().Where(key => key.GetComponent<U.UI.Image>().enabled).Select(key => key.IconKey).ToArray();
    static string Words(int page, int box) => string.Join(" ", Box(page, box).GetComponentsInChildren<U.UI.Text>().Select(text => text.text.Replace('\n', ' ')));
    static string Names(IEnumerable<KeyMap> controls) => string.Join("+", controls.Select(control => Of(control)));

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    async Task Tutorial()
    {
        var manager = SingletonMonoBehaviour<GlobalManager>.Instance;
        (Work.moveType[0], TutorialFixes.EasyArt) = (1, false);
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL;
        Work.LoadMissionData();
        manager.gYm_Game2dInit();
        IEnumerator Load() { yield return manager.StartCoroutine(manager.LoadSinglePlayerGame(true)); yield return SceneManager.UnloadSceneAsync("UI_MainMenu"); }
        manager.StartCoroutine(Load());
        await Reach(1);

        // Page 1, REROLL's: with both hands the right one only turns him.
        foreach (int box in new[] { 1, 2, 3, 4, 7 })
        {
            var keys = Shown(1, box);
            string lit = await Press(1, 1, 60, keys);
            Check(lit == "6", $"Simple, REROLL's pictures: {Names(keys)} for \"{Words(1, box)}\" lights {lit}");
        }
        await Shot("page1-rerolls");
        TutorialFixes.EasyArt = true;
        await Frames(5);
        await Shot("page1");
        foreach (var (box, shows, each) in new[]
        {
            (1, new[] { KeyMap.StickLeftUp }, false), (2, new[] { KeyMap.StickLeftUp, KeyMap.StickLeftRight }, false), (3, new[] { KeyMap.StickLeftUp, KeyMap.StickLeftLeft }, false),
            (4, new[] { KeyMap.StickLeftDown }, false), (6, new[] { KeyMap.StickRightUp, KeyMap.StickRightDown }, true),
            (7, new[] { KeyMap.L2, KeyMap.StickRightUp, KeyMap.StickRightDown }, true), (8, new[] { KeyMap.StickLeftLeft, KeyMap.StickLeftRight }, true),
        })
        {
            var keys = Shown(1, box);
            var ways = !each ? new[] { keys } : keys[0] == KeyMap.L2 ? keys.Skip(1).Select(key => new[] { KeyMap.L2, key }).ToArray() : keys.Select(key => new[] { key }).ToArray();
            foreach (var way in ways)
            {
                string lit = await Press(1, 1, 60, way);
                Check(keys.SequenceEqual(shows) && lit == $"{box}", $"Simple: {Names(way)} for \"{Words(1, box)}\" lights {lit}");
            }
        }

        // Control Type changed in Settings meanwhile.
        SettingsControls.Rows()[0].Set(0);
        await Frames(5);
        await Shot("page1-usual");
        foreach (int box in new[] { 1, 2, 3, 4, 7, 8 })
        {
            var keys = Shown(1, box);
            string lit = await Press(1, 1, 60, keys);
            Check(lit.Split(',').Contains($"{box}"), $"Usual: {Names(keys)} for \"{Words(1, box)}\" lights {lit}");
        }
        SettingsControls.Rows()[0].Set(1);
        await Frames(5);
        Check(Names(Shown(1, 1)) == "W" && Names(Shown(1, 6)) == "I+K", "    and Simple again has its own");

        // A controller.
        var pad = new Rewired.TouchGamepad();
        var joystick = Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        async Task<string> Stick(float x, bool click) => await Lit(1, async () =>
        {
            for (int i = 0; i < 60; i++) { pad.SetAxis(JoyAxis.LeftX, x); pad.SetButton(JoyButton.LeftStick, click); await Frames(1); }
            pad.ReleaseAll(); pad.EndFrame();
        });
        string side = await Stick(-1, false), other = await Stick(1, false), clicked = await Stick(0, true);
        Check(side == "8" && other == "8" && clicked == "7", $"a controller: the left stick sideways lights {side} and {other}, its click {clicked}");
        Check(!Words(1, 8).Contains("L3") && Words(1, 8).Contains('L'), $"    and its box 8 says \"{Words(1, 8)}\"");
        await Shot("page1-pad");
        Rewired.ReInput.DisconnectTestJoystick(joystick);
        Send(Key.W, true); await Frames(4); Send(Key.W, false);
        await Frames(60);

        // Page 2.
        await Reach(3);
        await Shot("page2");
        foreach (int box in new[] { 1, 3 })
        {
            var keys = Shown(2, box);
            Check(keys.Length == 2 && Words(2, box).Contains("×2"), $"Simple, page 2: \"{Words(2, box)}\" shows {Names(keys)}");
            string lit = await Press(2, 2, 6, keys);
            Check(lit == $"{box}", $"    which, pressed twice, lights {lit}");
            await Frames(180);
        }
        joystick = Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        pad.SetAxis(JoyAxis.LeftY, -1); await Frames(10); pad.ReleaseAll(); pad.EndFrame(); await Frames(10);
        Check(Shown(2, 1).Length == 0 && Shown(2, 3).Length == 0 && Box(2, 1).Find("EasyDiagram").gameObject.activeInHierarchy, "    and a controller has its sticks there");
        await Shot("page2-pad");
        async Task Keyboard() { Send(Key.W, true); await Frames(4); Send(Key.W, false); await Frames(10); }
        void Keys(string when)
        {
            foreach (int box in new[] { 1, 3 })
            {
                var sticks = new[] { "window3", "window1", "EasyDiagram" }.Where(name => Box(2, box).Find(name) is { } shown && shown.gameObject.activeInHierarchy).ToArray();
                Check(Shown(2, box).Length > 0 && sticks.Length == 0, $"    {when}, box {box} shows {Names(Shown(2, box))}{(sticks.Length == 0 ? "" : " and the sticks of " + string.Join(", ", sticks))}");
            }
        }
        await Keyboard();
        Keys("back on the keyboard");
        // The controller is picked up while Control Type is Usual.
        SettingsControls.Rows()[0].Set(0);
        await Frames(10);
        pad.SetAxis(JoyAxis.LeftY, -1); await Frames(10); pad.ReleaseAll(); pad.EndFrame(); await Frames(10);
        SettingsControls.Rows()[0].Set(1);
        await Frames(10);
        Check(Shown(2, 1).Length == 0 && Box(2, 1).Find("EasyDiagram").gameObject.activeInHierarchy, "    Usual, a controller, Simple again: its sticks");
        await Keyboard();
        Keys("and then on the keyboard");
        Rewired.ReInput.DisconnectTestJoystick(joystick);
        await Frames(5);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class EasyKeysContract : Godot.Node { }
#endif
