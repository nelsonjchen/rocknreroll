using Godot;
using Rewired;
using DefineEnum;

namespace KatamariReroll.Host;

/// Opt-in `--auto-roll` (debug/test only): a virtual pad that taps A to get
/// through dialogue and, during play, rolls forward with regular turns, so a
/// headset or device can be measured under real simulation load unattended.
/// It does not aim for props; label results as debug-assisted.
/// With `--auto-look` (test only) it also stops every 20 s of play and opens
/// REROLL's shoulder-button views in turn: Look Around (L1, left by B) and the
/// jump overview (R1, left by a stick push), to exercise the Quest's immersive
/// views and their SpaceWarp switching unattended.
/// With `--auto-grow` (test only) it also uses the GameDebug growth action
/// during play to reach about 1.3x the mission's clear size over ~100 s of play,
/// then leaves 3 s on the clock, so a mission runs to its result unattended
/// through the game's own area changes. It logs state, area and size changes.
/// Results reached this way are debug-assisted.
public partial class AutoRoll : Node
{
    readonly bool grow = System.Array.IndexOf(LaunchArgs.Get(), "--auto-grow") >= 0;
    double growTimer, overTime, hubTime, countTimer;
    int lastAttached = -1;
    bool teleported;
    bool timeCut;
    string lastState;

    public AutoRoll()
    {
        // --auto-grow runs finish missions and save: keep them off the player's
        // own saves when the harness names an output folder.
        var args = LaunchArgs.Get();
        int output = System.Array.IndexOf(args, "--qa-output");
        if (grow && output >= 0 && output + 1 < args.Length)
        {
            UnityEngine.Application.UserRoot = System.IO.Path.Combine(args[output + 1], "user");
            System.IO.Directory.CreateDirectory(UnityEngine.Application.UserRoot);
            GD.Print($"[auto-grow] isolated saves in {UnityEngine.Application.UserRoot}");
        }
    }
    readonly TouchGamepad pad = new();
    readonly bool look = System.Array.IndexOf(LaunchArgs.Get(), "--auto-look") >= 0;
    bool connected;
    double time, playTime;
    int looks;

    public override void _Process(double delta)
    {
        if (!connected) { ReInput.ConnectTestJoystick(pad, "Auto Roll Pad"); connected = true; GD.Print("[auto-roll] connected"); }
        time += delta;
        pad.EndFrame();
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        bool playing = global != null && global.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY && global.u8Pause == 0;
        if (playing) playTime += delta;
        if (grow && global != null) Grow(global, playing, delta);
        // --auto-look: the last 6 s of every 20 s of play: stop, open a view, wait, leave.
        double phase = playTime % 20 - 14;
        bool looking = look && playing && phase >= 0;
        if (looking && phase < delta) GD.Print($"[auto-roll] look {++looks}: {(looks % 2 == 1 ? "Look Around" : "jump overview")}");
        bool lookAround = looks % 2 == 1;
        pad.SetButton(JoyButton.LeftShoulder, looking && lookAround && phase is >= 1 and < 1.2);
        pad.SetButton(JoyButton.RightShoulder, looking && !lookAround && phase is >= 1 and < 1.2);
        pad.SetButton(JoyButton.B, looking && lookAround && phase is >= 4.5 and < 4.7);
        // Tap A for 0.1 s every 1.5 s (dialogue, results), not while a view is open.
        pad.SetButton(JoyButton.A, !looking && time % 1.5 < .1);
        float cycle = (float)(time % 8);
        float left = 0, right = 0;
        if (looking) { if (!lookAround && phase is >= 4.5 and < 4.8) left = right = -1; }
        else if (playing)
        {
            if (cycle < 5.5f) { left = right = -1; }        // both sticks up: roll forward
            else if (cycle < 7) { left = -1; right = 1; }   // left up, right down: turn right
        }
        pad.SetAxis(JoyAxis.LeftY, left); pad.SetAxis(JoyAxis.RightY, right);
    }

    void Grow(GlobalWork global, bool playing, double delta)
    {
        string state = $"{global.playMission} area {global.playArea} state {global.u8State} pause {global.u8Pause}";
        if (state != lastState) { GD.Print($"[auto-grow] {state} diam {global.katamariDiameter[0]:0.0} cm goal {global.f32ClearDiameter:0.#} time {global.s32RemainTime / 30} s"); lastState = state; }
        // After the result, the King's verdict and the return to the hub: quit.
        if (timeCut && UnityEngine.SceneManagement.SceneManager.GetSceneByName("UI_MainMenu").isLoaded && (hubTime += delta) > 20)
        {
            GD.Print("[auto-grow] back at the hub; quitting");
            GetTree().Quit();
        }
        if (!playing || global.f32ClearDiameter <= 0) return;
        // KATAMARI_AUTOGROW_TELEPORT="seconds,x,y,z": move the ball once after that much play.
        if (!teleported && System.Environment.GetEnvironmentVariable("KATAMARI_AUTOGROW_TELEPORT") is { } spec)
        {
            var parts = System.Array.ConvertAll(spec.Split(','), v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            if (playTime >= parts[0])
            {
                teleported = true;
                bool moved = DebugSnapshot.Teleport(parts[1], parts[2], parts[3], out string reason);
                GD.Print($"[auto-grow] teleport t={playTime:0} -> ({parts[1]}, {parts[2]}, {parts[3]}) {(moved ? "ok" : reason)}");
            }
        }
        if ((countTimer += delta) >= 2 && global.listProp != null)
        {
            countTimer = 0;
            int attached = 0;
            foreach (var prop in global.listProp) if (prop != null && prop.IsAttachedToKatamari) attached++;
            int collected = 0;
            foreach (var pair in global.dicCollectedProps[0]) if (pair.Key != 0) collected += pair.Value;
            if (attached != lastAttached) GD.Print($"[auto-grow] t={playTime:0} attached {attached} collected {collected} diam {global.katamariDiameter[0]:0.0} cm at {global.player[0]?.katamari?.transform.position}");
            lastAttached = attached;
        }
        float target = global.f32ClearDiameter * 1.3f, diameter = global.katamariDiameter[0];
        growTimer += delta;
        if (diameter < target && growTimer >= 5)
        {
            growTimer = 0;
            // About 5% of the goal size every 5 s, so areas change at the game's own sizes.
            float add = Mathf.Min(target - diameter, global.f32ClearDiameter * .05f);
            SimulationNativeMethods.AddKatamariRadius(0, add);
        }
        if (diameter >= target) overTime += delta;
        if (!timeCut && overTime > 10 && global.s32RemainTime > 90)
        {
            timeCut = true;
            global.s32RemainTime = 90;
            GD.Print($"[auto-grow] time cut at diam {diameter:0.0} cm");
        }
    }
}
