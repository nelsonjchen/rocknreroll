#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Depth of field keeps its focus through a look with the Prince's eyes (L1): while he looks, as the camera goes back
/// out, in a second look at once, and through a pause. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/look_focus_contract.tscn -- --start-mission 1 --start-mission-direct
public partial class LookFocusContract : Node
{
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    readonly List<float> focus = new(), real = new();

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    static float Distance => U.Vector3.Distance(Work.camGame[0].transform.position, Work.player[0].katamari.transform.position);

    async Task Frames(int count)
    {
        while (count-- > 0)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); pad.EndFrame();
            if (Work?.camGame?[0] == null || Work.player?[0]?.katamari == null) continue;
            focus.Add(DepthOfField.DebugFocus); real.Add(Distance);
        }
    }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception($"never: {what} (state {Work?.u8State}, view {Work?.oujiViewMode[0]})");
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        if (press is { } last) pad.SetButton(last, false);
    }

    void Steady(string when, float wanted, bool shorter)
    {
        float low = focus.Min(), high = focus.Max();
        Check(low > wanted * .95f && high < wanted * 1.05f, $"{when}: the focus is {low:0.000} to {high:0.000} ({wanted:0.000} before; the camera itself {real.Min():0.000} to {real.Max():0.000} away)");
        if (shorter) Check(real.Min() < wanted * .7f, "    the camera was much nearer meanwhile");
        focus.Clear(); real.Clear();
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            if (!DepthOfField.Supported) throw new Exception($"no depth of field with {RenderingServer.GetCurrentRenderingMethod()}: nothing to check");
            DepthOfField.Override = true;
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
            await Frames(240);
            Engine.MaxFps = 0;
            focus.Clear(); real.Clear();
            await Frames(10);
            float follow = Distance;
            Check(follow > 0, $"depth of field is on ({DepthOfField.DebugFocus:0.000})");
            Steady("standing still", follow, false);
            Func<bool> looking = () => Work.oujiViewMode[0] == 2, back = () => Work.oujiViewMode[0] == 0;

            await Until(looking, "the look", JoyButton.LeftShoulder);
            await Frames(60);
            Steady("looking", follow, true);
            await Until(back, "the look's end", JoyButton.LeftShoulder);
            await Frames(120);
            Steady("the look is over", follow, true);

            await Until(looking, "a look", JoyButton.LeftShoulder);
            await Frames(60);
            await Until(back, "its end", JoyButton.LeftShoulder);
            await Frames(4);
            await Until(looking, "a second look at once", JoyButton.LeftShoulder);
            focus.Clear(); real.Clear();
            await Frames(60);
            Steady("looking again at once", follow, true);

            await Until(() => Work.u8Pause == Define.ON, "the pause", JoyButton.Start);
            await Frames(150);
            await Until(() => Work.u8Pause == Define.OFF, "play", JoyButton.Start);
            await Frames(30);
            Steady("a pause during the look", follow, true);
            if (!back()) await Until(back, "the look's end", JoyButton.LeftShoulder);
            await Frames(180);
            focus.Clear(); real.Clear();

            // From here it follows the camera again, wherever that goes.
            foreach (var axis in new[] { JoyAxis.LeftY, JoyAxis.RightY }) pad.SetAxis(axis, -1);
            await Frames(120);
            float off = focus.Zip(real, (a, b) => Math.Abs(a - b) / b).Max();
            Check(real.Max() - real.Min() > follow * .01f && off < .15f, $"rolling: at most {off:P0} from the camera's own distance ({real.Min():0.000} to {real.Max():0.000})");
            if (failures == 0) GD.Print($"look-focus-contract: PASS {checks}");
            else { GD.PrintErr($"look-focus-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("look-focus-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class LookFocusContract : Godot.Node { }
#endif
