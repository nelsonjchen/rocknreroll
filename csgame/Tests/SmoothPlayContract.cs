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

/// Smooth motion in play, at 60 frames a second with both sticks forward: what belongs together is drawn at the same
/// moment between two ticks. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/smooth_play_contract.tscn -- --start-mission MIS_06
/// - A mission: the turning parts of things are drawn between their two ticks; the pause's cameras stand where the
///   mission's is drawn, also behind the question of the Home Planet.
/// - smooth_play_vs, VS_00: each half shows a copy of the other player's Prince, drawn where he is.
/// - smooth_play_credits, ENDING: the countries lie still on the turning globe.
/// In a window, KATAMARI_SHOTS=folder also saves pictures.
public partial class SmoothPlayContract : Node
{
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new(), second = new();
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); pad.EndFrame(); } }
    void Roll(float speed) { foreach (var each in new[] { pad, second }) { each.SetAxis(JoyAxis.LeftY, -speed); each.SetAxis(JoyAxis.RightY, -speed); } }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 120) throw new Exception($"never: {what} (state {Work?.u8State})");
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        if (press is { } last) pad.SetButton(last, false);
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
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            EndingController.skipMovieMode = true;
            AddChild(new UnityHost());
            if (!RenderInterpolation.Enabled) throw new Exception("Smooth motion is off here");
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            bool credits = LaunchArgs.Get().Contains("ENDING");
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && (credits ? Work.enableEndingGame : Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY), "play", JoyButton.A);
            await Frames(credits ? 300 : 120);
            Engine.MaxFps = 0;
            if (credits) await Credits();
            else if (Work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS) await Versus();
            else { await Parts(); await FirstSteps(); await Pause(); }
            if (failures == 0) GD.Print($"smooth-play-contract: PASS {checks}");
            else { GD.PrintErr($"smooth-play-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("smooth-play-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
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

    static (U.Vector3 Place, U.Quaternion Turn) Drawn(U.Transform t) { RenderInterpolation.Drawn(t, out var place, out var turn); return (place, turn); }
    static float Apart(U.Quaternion a, U.Quaternion b)
    {
        // Quaternion.Angle calls anything below 0.16 degrees nothing.
        var d = U.Quaternion.Inverse(a) * b;
        return 2 * MathF.Atan2(MathF.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z), Math.Abs(d.w)) * 180 / MathF.PI;
    }

    // ---- Windmills, wheels

    sealed class Part { public string Name; public U.Quaternion Before, Now; public bool Known; }

    /// Its model on the katamari is turned against the one beside it: it has no way from one to the other.
    static bool Turns(AttachableProp prop) => prop.isMultiMesh && prop.monoRotation is { Length: > 1 } turns && Math.Abs(U.Quaternion.Dot(turns[0], turns[1])) < .999f;

    /// A thing that stood still in sight: its first step (rolled up, bumped, hopping off) is drawn between its two ticks.
    async Task FirstSteps()
    {
        var things = new Dictionary<AttachableProp, (U.Vector3 Before, U.Vector3 Now, int Stood, bool Stuck, bool WasStuck)>();
        int tick = RenderInterpolation.Ticks, raw = 0, started = 0, several = 0, rode = 0;
        var ball = Work.player[0].katamari.transform;
        var wrong = new HashSet<string>();
        for (int frame = 0; frame < 900; frame++)
        {
            Roll(frame / 90 % 4 == 3 ? -1 : 1);
            await Frames(1);
            bool ticked = tick != RenderInterpolation.Ticks;
            tick = RenderInterpolation.Ticks;
            foreach (var prop in Work.listProp)
            {
                if (prop == null) continue;
                if (!prop.isDisp || Turns(prop)) { things.Remove(prop); continue; }
                var at = prop.transform.position;
                if (!things.TryGetValue(prop, out var seen)) { things[prop] = (at, at, 0, prop.mIsAttachedToKatamari, false); continue; }
                if (ticked) things[prop] = seen = (seen.Now, at, (at - seen.Now).magnitude < 1e-5f ? seen.Stood + 1 : seen.Stood >= 4 ? -1 : 0, prop.mIsAttachedToKatamari, seen.Stuck);
                float step = (seen.Now - seen.Before).magnitude;
                if (seen.Stood != -1 || step is < .001f or > .25f || RenderInterpolation.Alpha is < .05f or > .95f) continue;
                started++; if (prop.isMultiMesh) several++;
                // On a katamari that stood still: it turns with it.
                if (seen.WasStuck && Math.Abs((Drawn(prop.transform).Place - Drawn(ball).Place).magnitude / (at - ball.position).magnitude - 1) < .02f) { rode++; continue; }
                if ((Drawn(prop.transform).Place - U.Vector3.Lerp(seen.Before, seen.Now, RenderInterpolation.Alpha)).magnitude < .1f * step) continue;
                raw++; wrong.Add($"{prop.name} {(seen.WasStuck ? "on the katamari" : prop.mIsAttachedToKatamari ? "rolled up" : "loose")}");
            }
        }
        Roll(0);
        Check(started > 5 && several > 5 && raw == 0, $"{started} first steps of things that stood still, {several} of them with a second model for the katamari, {rode} already on it: {raw} not drawn on their way ({string.Join(", ", wrong.Take(8))})");
    }

    async Task Parts()
    {
        var parts = new Dictionary<U.Transform, Part>();
        int tick = RenderInterpolation.Ticks, samples = 0;
        float worst = 0, step = 0;
        string worstOf = "none";
        var turning = new HashSet<string>();
        for (int frame = 0; frame < 240; frame++)
        {
            await Frames(1);
            bool ticked = tick != RenderInterpolation.Ticks;
            tick = RenderInterpolation.Ticks;
            foreach (var prop in Work.listProp)
            {
                if (prop == null || !prop.isDisp || prop.subObjects == null) continue;
                foreach (var part in prop.subObjects)
                {
                    if (part == null) continue;
                    if (!parts.TryGetValue(part, out var seen)) { parts[part] = new Part { Name = prop.name, Now = part.localRotation }; continue; }
                    if (ticked) { seen.Before = seen.Now; seen.Now = part.localRotation; seen.Known = true; }
                    float turned = seen.Known ? Apart(seen.Before, seen.Now) : 0;
                    if (turned < .5f || RenderInterpolation.Alpha is < .05f or > .95f || frame < 10) continue;
                    var on = part.parent != null ? Drawn(part.parent).Turn : U.Quaternion.identity;
                    float off = Apart(U.Quaternion.Inverse(on) * Drawn(part).Turn, U.Quaternion.Slerp(seen.Before, seen.Now, RenderInterpolation.Alpha));
                    samples++; turning.Add(seen.Name); step = Math.Max(step, turned);
                    if (off > worst) { worst = off; worstOf = seen.Name; }
                }
            }
        }
        await Shot("parts");
        GD.Print($"[parts] {parts.Count} parts on show, turning: {string.Join(" ", turning.Order().Take(20))}; {RenderInterpolation.ActiveCount} transforms blended");
        Check(samples > 20 && worst < .1f, $"parts that turn up to {step:0.0} degrees a tick: {worst:0.00} degrees off their place between two ticks at most ({worstOf}, {samples} samples)");
    }

    // ---- The pause

    static bool PageOpen => U.SceneManagement.SceneManager.GetSceneByName(OptionsPage.SceneName) is { } scene && scene.IsValid() && scene.isLoaded;

    async Task Pause()
    {
        var menu = U.Object.FindObjectOfType<PauseMenu>() ?? throw new Exception("no pause menu");
        U.Transform Camera(string field) => ((U.GameObject)typeof(PauseMenu).GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(menu)).transform;
        var mission = Work.camGame[0].transform;
        float moving = 0;
        foreach (int frames in new[] { 90, 91, 92 })
        {
            Roll(1);
            await Frames(frames);
            pad.SetButton(JoyButton.Start, true);
            for (int i = 0; Work.u8Pause != Define.ON; i++) { if (i > 30) throw new Exception("no pause"); await Frames(1); }
            pad.SetButton(JoyButton.Start, false);
            Roll(0);
            await Frames(10);
            void Together(string when)
            {
                var (place, turn) = Drawn(mission);
                moving = Math.Max(moving, (place - mission.position).magnitude);
                foreach (string field in new[] { "objGameCamera", "objKatamariCamera" })
                {
                    var camera = Camera(field);
                    var (at, facing) = Drawn(camera);
                    Check(camera.gameObject.activeInHierarchy && (at - place).magnitude < 1e-4f && Apart(facing, turn) < .01f,
                        $"{when}, the pause's {camera.name}, {RenderInterpolation.Alpha:0.00} between two ticks: {(at - place).magnitude:0.0000} and {Apart(facing, turn):0.00} degrees from where the mission's camera is drawn");
                }
            }
            Together("paused");
            await Shot($"pause-{frames}");
            if (frames == 90)
            {
                await Until(() => PageOpen, "the Settings page", JoyButton.X);
                await Frames(10); // it hides the pause's cameras
                await Until(() => !PageOpen && !OptionsPage.Active, "the page's end", JoyButton.B);
                await Frames(30);
                Together("back from Settings");
                bool Asked() => (bool)typeof(PauseMenu).GetField("isActiveDialogReturn", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).GetValue(menu);
                await Until(Asked, "the question", JoyButton.Y);
                await Frames(10);
                Together("behind the question of the Home Planet");
                await Until(() => !Asked(), "the question's end", JoyButton.B);
                await Frames(10);
                Together("paused again");
            }
            await Until(() => Work.u8Pause == Define.OFF, "play", JoyButton.Start);
            await Frames(30);
        }
        Check(moving > 1e-3f, $"    the mission's camera is drawn up to {moving:0.0000} from the tick's");
    }

    // ---- 2 players

    async Task Versus()
    {
        Rewired.ReInput.ConnectTestJoystick(second, "Contract Pad 2");
        await Frames(30);
        var copies = U.Object.FindObjectsOfType<CharacterCloneController>();
        var gaps = new float[2]; var turns = new float[2]; var behind = new float[2];
        Roll(1);
        for (int frame = 0; frame < 240; frame++)
        {
            await Frames(1);
            foreach (int player in new[] { 0, 1 })
            {
                var prince = Work.player[player].mCurrentCharacter;
                var root = copies.First(c => c.gameObject.layer == U.LayerMask.NameToLayer(player == 0 ? "Player1PClone" : "Player2PClone")).transform;
                var copy = root.GetChild(root.childCount - 1);
                var (place, turn) = Drawn(prince); var (at, facing) = Drawn(copy);
                behind[player] = Math.Max(behind[player], (place - prince.position).magnitude);
                gaps[player] = Math.Max(gaps[player], (at - place).magnitude);
                turns[player] = Math.Max(turns[player], Apart(turn, facing));
            }
        }
        await Shot("versus");
        Roll(0);
        foreach (int player in new[] { 0, 1 })
            Check(behind[player] > 1e-3f && gaps[player] < 1e-4f && turns[player] < .1f,
                $"player {player + 1}'s Prince in the other half: {gaps[player]:0.0000} and {turns[player]:0.00} degrees from where he is drawn at most (which is {behind[player]:0.0000} from the tick's)");
    }

    // ---- The playable credits

    async Task Credits()
    {
        var globe = U.Object.FindObjectOfType<EndingEarthController>().transform;
        var countries = Work.listProp.Where(p => p != null && p.gameObject.activeInHierarchy && !p.IsAttachedToKatamari).ToArray();
        var drawn = new U.Vector3[countries.Length]; var raw = new U.Vector3[countries.Length];
        U.Quaternion last = globe.rotation, now = last;
        int tick = RenderInterpolation.Ticks, samples = 0;
        float drawnShift = 0, rawShift = 0, step = 0, off = 0, misplaced = 0;
        var rest = countries.Select(c => U.Quaternion.Inverse(globe.rotation) * (c.transform.position - globe.position)).ToArray();
        Roll(1);
        for (int frame = 0; frame < 300; frame++)
        {
            await Frames(1);
            var (place, turn) = Drawn(globe);
            bool ticked = tick != RenderInterpolation.Ticks;
            tick = RenderInterpolation.Ticks;
            if (ticked) { last = now; now = globe.rotation; }
            bool steady = frame > 90; // the roll has its full speed
            if (steady)
            {
                step = Math.Max(step, Apart(last, now));
                off = Math.Max(off, Apart(turn, U.Quaternion.Slerp(last, now, RenderInterpolation.Alpha)));
            }
            for (int i = 0; i < countries.Length; i++)
            {
                if (countries[i] == null || countries[i].IsAttachedToKatamari || !countries[i].isDisp) { countries[i] = null; continue; }
                var t = countries[i].transform;
                var onDrawn = U.Quaternion.Inverse(turn) * (Drawn(t).Place - place);
                var onRaw = U.Quaternion.Inverse(globe.rotation) * (t.position - globe.position);
                if (steady)
                {
                    samples++;
                    drawnShift = Math.Max(drawnShift, (onDrawn - drawn[i]).magnitude);
                    misplaced = Math.Max(misplaced, (onDrawn - rest[i]).magnitude);
                    if (ticked) rawShift = Math.Max(rawShift, (onRaw - raw[i]).magnitude);
                }
                drawn[i] = onDrawn;
                if (ticked || frame == 0) raw[i] = onRaw;
            }
        }
        await Shot("credits");
        Roll(0);
        float reach = countries.Where(c => c != null).Select(c => (c.transform.position - globe.position).magnitude).DefaultIfEmpty().Max();
        Check(step > .1f && off < .02f, $"the globe turns up to {step:0.00} degrees a tick and is drawn {off:0.000} degrees from its place between two ticks at most");
        Check(samples > 500 && drawnShift <= rawShift + reach * .0005f, $"countries slide {drawnShift:0.00000} on the drawn globe from frame to frame at most, {rawShift:0.00000} on the simulation's from tick to tick ({reach:0.00} from its middle, {samples} samples)");
        Check(misplaced < reach * .001f, $"    and lie up to {misplaced:0.00000} from where they lay at rest");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class SmoothPlayContract : Godot.Node { }
#endif
