#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Smooth motion in play, at 60 frames a second: which ticks are drawn as motion and which as a jump. HOME must be a
/// scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/smooth_moves_contract.tscn -- --start-mission MIS_06
/// - The katamari, the Prince and the camera are drawn between their two ticks in every tick of a jump view, a look, a
///   Quick Turn and a dash from a standstill of a katamari of 1 m.
/// - So is the dash of Simple controls, and a jump view that cuts their wiggle off; no dash follows it.
/// - When the King puts a fallen katamari back, all three are drawn at the new place at once; a camera taken from its jump
///   view to the picture of the end is there at once.
/// - The streak of a prop knocked off starts at the prop as it is drawn.
/// - smooth_moves_sizes, MIS_05: the camera's moves at a size change and at the goal are motion; its return from the look
///   at the next area is a cut; the same when a size is lost and reached again (MissedSize); Retry's first tick is
///   drawn as it is; and the end of the mission in a jump view puts the Prince back at once, while the camera comes
///   down smoothly.
/// - smooth_moves_vs, VS_00: a size change, a dash, a katamari put back (it resets both cameras), and the winner's
///   picture, which is a cut from a look.
/// KATAMARI_MOVES_TRACE=1 prints every tick with a step a teleport could have. In a window, KATAMARI_SHOTS=folder saves
/// the first frames of the jump view, the dash, the streaks and the end of the mission in a jump view.
public partial class SmoothMovesContract : Node
{
    static readonly bool Trace = System.Environment.GetEnvironmentVariable("KATAMARI_MOVES_TRACE") == "1";
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new(), second = new();
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    [DllImport(SimulationLibrary.OriginalName, EntryPoint = "SetKatamariTranslation")]
    static extern void PutKatamari(int player, float x, float y, float z);

    // ---- What is drawn, tick by tick

    /// One tick of one thing. Smooth: every frame between the two ticks had it between its two places. Raw: at the new one.
    sealed class Step { public string Thing; public int Tick, Mode; public float Length, Last, Next; public bool Smooth = true, Raw = true, Seen; }

    sealed class Watched
    {
        public string Name; public Func<U.Transform> Of; public int Player;
        U.Transform transform; U.Vector3 before, now; float last; Step step;
        public void Frame(bool ticked, int tick, List<Step> steps)
        {
            var current = Of();
            if (!ReferenceEquals(current, transform)) { transform = current; now = current.position; step = null; last = 0; return; }
            if (ticked)
            {
                before = now; now = transform.position;
                float length = (now - before).magnitude;
                if (step != null) step.Next = length;
                step = new Step { Thing = Name, Tick = tick, Length = length, Last = last, Mode = Work.player[Player].oujiState[8] };
                last = length; steps.Add(step);
            }
            float alpha = RenderInterpolation.Alpha;
            if (step == null || alpha > .95f) return;
            RenderInterpolation.Drawn(transform, out var drawn, out _);
            float slack = .02f * step.Length + 1e-4f;
            step.Seen = true;
            step.Smooth &= (drawn - U.Vector3.LerpUnclamped(before, now, alpha)).magnitude < slack;
            step.Raw &= (drawn - now).magnitude < slack;
        }
    }

    readonly List<Watched> watched = new();
    List<Step> steps = new();
    int lastTick;

    void Watch(int player)
    {
        string who = Work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS ? $"player {player + 1}'s " : "the ";
        watched.Add(new Watched { Name = who + "katamari", Player = player, Of = () => Work.player[player].KatamariTransform });
        watched.Add(new Watched { Name = who + "Prince", Player = player, Of = () => Work.player[player].mCurrentCharacter });
        watched.Add(new Watched { Name = who + "camera", Player = player, Of = () => Work.player[player].mFollowCamera.transform });
    }

    async Task Frames(int count)
    {
        while (count-- > 0)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            pad.EndFrame(); second.EndFrame();
            int tick = RenderInterpolation.Ticks;
            if (Work?.player?[0] != null) foreach (var each in watched) each.Frame(tick != lastTick, tick, steps);
            lastTick = tick;
        }
    }

    /// The old test for a jump, which these moves also met.
    static bool LooksLikeJump(Step s) => s.Length > .25f && s.Length > 4 * s.Last;

    List<Step> Take() { var taken = steps; steps = new(); return taken.Where(s => s.Seen).ToList(); }

    /// Every tick since the last look is drawn as motion; `sudden`: at least one of them could be taken for a jump.
    void Moved(string what, string sudden = null)
    {
        var taken = Take();
        var suddenly = taken.Where(LooksLikeJump).ToArray();
        if (Trace) foreach (var s in suddenly) GD.Print($"    [step] {what}: {s.Thing} tick {s.Tick} mode {s.Mode}: {s.Last:0.000}, {s.Length:0.000}, {s.Next:0.000} m, {(s.Smooth ? "smooth" : s.Raw ? "raw" : "neither")}");
        var wrong = taken.Where(s => s.Length > .003f && !s.Smooth).ToArray();
        Check(wrong.Length == 0, $"{what}: {taken.Count(s => s.Length > .003f)} steps, up to {taken.Select(s => s.Length).DefaultIfEmpty().Max():0.00} m, {suddenly.Length} of them sudden (up to {suddenly.Select(s => s.Length).DefaultIfEmpty().Max():0.00} m); drawn as jumps: {(wrong.Length == 0 ? "none" : string.Join(", ", wrong.GroupBy(s => s.Thing).Select(g => $"{g.Key} {g.Count()} (up to {g.Max(s => s.Length):0.00} m)")))}");
        if (sudden != null) Check(suddenly.Any(s => s.Thing == sudden), $"    {sudden} started suddenly");
    }

    void Hold(params JoyButton[] buttons) { foreach (var button in buttons) pad.SetButton(button, true); }
    void Free(params JoyButton[] buttons) { foreach (var button in buttons) pad.SetButton(button, false); }
    static void Sticks(Rewired.TouchGamepad on, float left, float right) { on.SetAxis(JoyAxis.LeftY, left); on.SetAxis(JoyAxis.RightY, right); }

    async Task Until(Func<bool> done, string what, JoyButton? press = null, Rewired.TouchGamepad also = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 120) throw new Exception($"never: {what} (state {Work?.u8State})");
            if (press is { } button) { pad.SetButton(button, i % 30 < 4); also?.SetButton(button, i % 30 < 4); }
            await Frames(1);
        }
        if (press is { } last) { pad.SetButton(last, false); also?.SetButton(last, false); }
        await Frames(2);
    }

    static bool Playing => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY && Work.u8SwMapChange == 0;

    /// Rests until everything stands.
    async Task Stand()
    {
        Sticks(pad, 0, 0); Sticks(second, 0, 0);
        for (int i = 0, still = 0; still < 10; i++)
        {
            if (i > 900) throw new Exception($"it never stands still: {string.Join(", ", steps.TakeLast(watched.Count).Select(s => $"{s.Thing} {s.Length:0.000}"))} m a tick");
            await Frames(1);
            still = steps.TakeLast(watched.Count).All(s => s.Length < .002f) ? still + 1 : 0;
        }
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
            if (!RenderInterpolation.Enabled) throw new Exception("Smooth motion is off here");
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => Playing, "play", JoyButton.A);
            await Frames(120);
            Engine.MaxFps = 0;
            if (Work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS) await Versus(); else await Mission();
            if (failures == 0) GD.Print($"smooth-moves-contract: PASS {checks}");
            else { GD.PrintErr($"smooth-moves-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("smooth-moves-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- 1 player

    async Task Grow(float diameter) { SimulationNativeMethods.AddKatamariRadius(0, diameter - Work.katamariDiameterInt[0] / 10f); await Frames(150); }

    /// Both sticks to and fro, until the Prince shoots off.
    async Task Dash(Rewired.TouchGamepad on, int player)
    {
        for (int i = 0; i < 150; i++)
        {
            bool up = i / 6 % 2 == 0;
            Sticks(on, up ? -1 : 1, up ? 1 : -1);
            await Frames(1);
            if (i > 20) await Shot($"dash-{i:000}");
            if (steps.TakeLast(watched.Count).Any(s => s.Thing.EndsWith("katamari") && s.Length > .1f && Work.player[player].oujiState[2] != 0)) break;
        }
        Sticks(on, -1, -1);
        for (int i = 0; i < 20; i++) { await Frames(1); if (i < 8) await Shot($"dash-off-{i}"); }
    }

    async Task Mission()
    {
        Watch(0);
        GD.Print($"[moves] {Work.playMission}: {Work.katamariDiameterInt[0]} mm, area {Work.playArea}, sizes {string.Join(" ", Work.changeArea)}, goal {Work.f32ClearDiameter}");
        await Stand();
        if (Work.changeArea[0] > 0)
        {
            await MapChange("a size change", () => Work.changeArea[Work.playArea] + 1);
            await Stand();
            await MapChange("the goal", () => Work.f32ClearDiameter + 1);
            await Retry();
            await Stand();
            await Missed("a size reached and lost before the King looks", () => Work.changeArea[Work.playArea] + 1);
            await MapChange("    and reached again", () => Work.changeArea[Work.playArea] + 1);
            await Stand();
            await Missed("the goal reached and lost", () => Work.f32ClearDiameter + 1);
            await MapChange("    and reached again", () => Work.f32ClearDiameter + 1);
            await Stopped();
            return;
        }
        await Grow(100);
        await Stand();
        GD.Print($"[moves] now {Work.katamariDiameterInt[0]} mm at {Work.player[0].KatamariTransform.position}");

        Take();
        Hold(JoyButton.RightShoulder);
        for (int frame = 0; frame < 16; frame++) { if (frame == 4) Free(JoyButton.RightShoulder); await Frames(1); await Shot($"jump-{frame:00}"); }
        await Frames(68);
        Moved("a jump view", "the camera");
        Hold(JoyButton.RightShoulder); await Frames(4); Free(JoyButton.RightShoulder);
        await Frames(80);
        Moved("    and its end");
        Hold(JoyButton.LeftShoulder); await Frames(4); Free(JoyButton.LeftShoulder);
        await Frames(60);
        pad.SetAxis(JoyAxis.LeftX, 1); await Frames(30); pad.SetAxis(JoyAxis.LeftX, 0);
        Moved("a look around");
        Sticks(pad, -1, -1); await Frames(4); await Stand();
        Moved("    and its end");
        Hold(JoyButton.LeftStick, JoyButton.RightStick); await Frames(4); Free(JoyButton.LeftStick, JoyButton.RightStick);
        await Frames(90);
        Moved("a Quick Turn");
        await Stand();
        Take();
        await Dash(pad, 0);
        Moved("a dash from a standstill", "the katamari");

        Sticks(pad, -1, -1); await Frames(240);
        Moved("rolling");
        await Streaks();
        await Simple();
        await Stand();

        await Fallen("the King puts the katamari back");
        await Grow(290); // just under the size to make
        await Fallen("the King puts a large one back from close by", told: true);
        await Cleared();
    }

    /// Simple controls: the port wiggles by itself after two quick pinches. Its dash is motion, and so is a jump view that cuts the
    /// wiggle off, after which nothing goes on (Chef's choice).
    async Task Simple()
    {
        var player = Work.player[0]; var was = (GlobalWork.eMoveType)Work.moveType[0];
        int Wiggle() => (int)typeof(Player).GetField("StickSimulationState", Any).GetValue(player);
        async Task Pinch()
        {
            await Stand(); await Frames(60);
            for (int i = 0; Wiggle() != 1; i++)
            {
                if (i > 60) throw new Exception("two quick pinches start no wiggle");
                float push = i < 20 && i % 10 < 5 ? 1 : 0;
                pad.SetAxis(JoyAxis.LeftX, push); pad.SetAxis(JoyAxis.RightX, -push);
                await Frames(1);
            }
            pad.SetAxis(JoyAxis.LeftX, 0); pad.SetAxis(JoyAxis.RightX, 0);
        }
        player.PortMoveType = GlobalWork.eMoveType.Easy;
        await Pinch(); Take(); await Frames(120);
        Moved("a dash with Simple controls", "the katamari");
        await Pinch(); Take(); await Frames(5);
        Hold(JoyButton.RightShoulder); await Frames(4); Free(JoyButton.RightShoulder);
        await Frames(6); bool seen = Work.oujiViewMode[0] == 1; var at = player.KatamariTransform.position;
        await Frames(120);
        Hold(JoyButton.RightShoulder); await Frames(4); Free(JoyButton.RightShoulder);
        await Frames(80);
        Moved("a jump view that cuts the wiggle off", "the camera");
        float gone = (player.KatamariTransform.position - at).magnitude;
        Check(seen && Work.oujiViewMode[0] == 0 && gone < .1f, $"    with no dash after it (the katamari went {gone:0.00} m, view {(seen ? "seen" : "never seen")})");
        player.PortMoveType = was;
    }

    /// Make a constellation's end by the clock, reached while the camera is high above the katamari.
    async Task Cleared()
    {
        await Stand();
        Hold(JoyButton.RightShoulder); await Frames(4); Free(JoyButton.RightShoulder);
        await Frames(60);
        Take();
        var played = Work.playMission;
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_17;
        typeof(GameManager).GetMethod("gYm_GameStateInitGameClear", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Work.manGame, null);
        Work.playMission = played;
        await Frames(30);
        var taken = Take();
        var cut = taken.Where(s => s.Thing == "the camera").MaxBy(s => s.Length);
        Check(cut.Length > 5 && cut.Raw, $"cleared in a jump view: the camera cuts {cut.Length:0.00} m, {(cut.Raw ? "drawn as such" : "drawn on its way")}");
        var after = taken.Where(s => s.Tick > cut.Tick && s.Length > .003f && !s.Smooth).ToArray();
        Check(after.Length == 0, $"    and turns smoothly from there ({after.Length} are not)");
    }

    /// The mission's end stops a jump view: the Prince, lifted high with the camera, is back at the katamari in one
    /// tick, and the camera comes down.
    async Task Stopped()
    {
        await Stand();
        Hold(JoyButton.RightShoulder); await Frames(4); Free(JoyButton.RightShoulder);
        await Frames(60);
        Take();
        typeof(GameManager).GetMethod("gYm_GameStateInitGameClear", Any).Invoke(Work.manGame, null);
        for (int frame = 0; frame < 30; frame++) { await Frames(1); if (frame < 10) await Shot($"cleared-{frame:00}"); }
        var taken = Take();
        var back = taken.Where(s => s.Thing == "the Prince").MaxBy(s => s.Length);
        Check(back.Length > 5 && back.Raw, $"cleared in a jump view: the Prince is back from {back.Length:0.00} m above, {(back.Raw ? "drawn as such" : "drawn on his way")}");
        var others = taken.Where(s => s != back && s.Length > .003f && !s.Smooth).ToArray();
        Check(others.Length == 0 && taken.Any(s => s.Thing == "the camera" && LooksLikeJump(s)), $"    and the camera comes down smoothly ({string.Join(", ", others.Select(s => $"{s.Thing} {s.Length:0.00} m is not"))})");
    }

    /// Falls out of the world: the simulation puts it back within one tick.
    async Task Fallen(string what, bool told = false)
    {
        await Stand();
        if (DebugSnapshot.WarpPlane(Work) is not { } plane) throw new Exception("no warp plane");
        Take();
        var at = Work.player[0].KatamariTransform.position;
        PutKatamari(0, told ? at.x : 30, plane - (told ? .02f : .5f), told ? at.z : 30);
        await Frames(30);
        var taken = Take();
        var biggest = taken.Where(s => s.Thing.EndsWith("katamari")).MaxBy(s => s.Length);
        var there = taken.Where(s => s.Tick == biggest.Tick).ToArray();
        GD.Print($"[moves] {what}: {string.Join(", ", there.Select(s => $"{s.Thing} {s.Length:0.00} m"))}");
        // Under two diameters no step counts as a jump by itself: here only the simulation's word can tell.
        float diameter = Work.katamariDiameterInt[0] / 1000f;
        if (told) Check(biggest.Length > .25f && biggest.Length < 2 * diameter, $"    {biggest.Length:0.000} m, less than two diameters (of {diameter:0.000} m)");
        Check(there.Length == watched.Count && there.All(s => s.Raw), $"{what}: drawn at the new place at once ({string.Join(", ", there.Where(s => !s.Raw).Select(s => s.Thing + " is not"))})");
        var after = taken.Where(s => s.Tick > biggest.Tick && s.Length > .003f && !s.Smooth).ToArray();
        Check(after.Length == 0, $"    and smoothly from the next tick ({string.Join(", ", after.Select(s => $"{s.Thing} {s.Length:0.00} m is not"))})");
    }

    /// Grown to a size and knocked under it in its zoom trail: nothing opens, until the size is back (MissedSize).
    async Task Missed(string what, Func<float> size)
    {
        void Size(float cm) => SimulationNativeMethods.AddKatamariRadius(0, cm - Work.katamariDiameterInt[0] / 10f);
        Take();
        float at = size(); Size(at);
        for (int i = 0; Work.player[0].u8SwChange == 0; i++) { if (i > 60) throw new Exception($"{what}: no zoom trail"); await Frames(1); }
        await Frames(6);
        Size(at - 3);
        for (int i = 0; Work.player[0].u8SwChange != 0; i++) { if (i > 300) throw new Exception($"{what}: the zoom trail goes on"); await Frames(1); }
        await Frames(30);
        Check(Work.u8SwMapChange == 0, $"{what}: nothing opens");
        Moved($"    and the camera");
    }

    /// The camera's move from the size on to where the picture first really jumps (the next area) or the talk ends.
    async Task MapChange(string what, Func<float> size)
    {
        Take();
        int area = Work.playArea, frames = 0, during = 0;
        SimulationNativeMethods.AddKatamariRadius(0, size() - Work.katamariDiameterInt[0] / 10f);
        while (Work.u8SwMapChange == 0) { if (++frames > 300) throw new Exception($"{what}: no map change"); await Frames(1); }
        while (Work.player[0].u8SwChange != 0 && ++during < 300) await Frames(1);
        GD.Print($"[moves] {what}: the map change after {frames} frames, the camera at rest {during} later");
        Moved(what);
        if (what.Contains("goal"))
        {
            // No next area comes: the camera goes on round the katamari while the King talks.
            await Frames(260);
            var raw = Take().Where(s => s.Thing.EndsWith("camera") && s.Length > .003f && !s.Smooth).ToArray();
            Check(raw.Length == 0 && Work.u8SwMapChange != 0, $"{what}: the camera's way round while the King talks is drawn ({string.Join(", ", raw.Select(s => $"tick {s.Tick} {s.Length:0.000} m isn't"))})");
        }
        await Until(() => Work.u8SwMapChange == 0, "the talk's end", JoyButton.A);
        await Frames(10);
        var cuts = Take().Where(s => LooksLikeJump(s) && s.Next < .1f * s.Length).ToArray();
        Check(cuts.All(s => s.Raw), $"    then {cuts.Length} cuts, {cuts.Count(s => s.Raw)} drawn as such ({string.Join(", ", cuts.Select(s => $"{s.Thing} {s.Length:0.00} m"))})");
    }

    async Task Retry()
    {
        var old = Work.player[0];
        await Until(() => Work.u8Pause != 0, "the pause", JoyButton.Start);
        await Frames(20);
        var menu = U.Object.FindObjectOfType<PauseMenu>();
        menu.StartCoroutine((IEnumerator)typeof(PauseMenu).GetMethod("GoToOujiStar", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(menu, new object[] { true }));
        await Until(() => Work.player[0] == null || !ReferenceEquals(Work.player[0], old), "the old mission's end");
        Take();
        await Until(() => Playing, "play again", JoyButton.A);
        await Frames(60);
        var first = Take().Where(LooksLikeJump).ToArray();
        Check(first.Select(s => s.Thing).Distinct().Count() == watched.Count && first.All(s => s.Raw), $"Retry: the three are put in their places at once ({string.Join(", ", first.Select(s => $"{s.Thing} {s.Length:0.00} m"))})");
        await Frames(60);
        Moved("    and move smoothly from there");
    }

    // ---- Streaks

    static readonly FieldInfo trails = typeof(NativeRenderHost).GetField("trails", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo history = typeof(TrailBridge).GetField("history", BindingFlags.Instance | BindingFlags.NonPublic);

    async Task Streaks()
    {
        float worst = 0, travel = 0, between = 0; int samples = 0;
        for (int round = 0; round < 4; round++)
        {
            int lost = DebugSnapshot.DetachProps();
            GD.Print($"[moves] {lost} props knocked off");
            for (int frame = 0; frame < 40; frame++)
            {
                await Frames(1);
                foreach (DictionaryEntry pair in (IDictionary)trails.GetValue(U.RenderHost.Current))
                {
                    var trail = (U.TrailRenderer)pair.Key;
                    if (!trail || !trail.enabled || !trail.gameObject.activeInHierarchy || !trail.emitting) continue;
                    var visible = ((TrailHistory)history.GetValue(pair.Value)).Visible;
                    if (visible.Count < 2) continue;
                    RenderInterpolation.Drawn(trail.transform, out var drawn, out _);
                    samples++;
                    worst = Math.Max(worst, (visible[^1] - drawn).magnitude);
                    between = Math.Max(between, (trail.transform.position - drawn).magnitude);
                    travel = Math.Max(travel, (visible[^1] - visible[0]).magnitude);
                }
                if (round == 0) await Shot($"streak-{frame:00}");
            }
        }
        Check(samples > 20 && between > .02f && worst < .002f, $"streaks: the head is {worst:0.000} m from the prop as drawn at most, which is {between:0.000} from the tick's ({samples} samples, up to {travel:0.00} m long)");
    }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    // ---- 2 players

    async Task Versus()
    {
        Rewired.ReInput.ConnectTestJoystick(second, "Contract Pad 2");
        await Frames(30);
        Watch(0); Watch(1);
        GD.Print($"[moves] {Work.playMission}: {Work.katamariDiameterInt[0]} and {Work.katamariDiameterInt[1]} mm, sizes {string.Join(" ", Work.changeArea)}");
        await Grow(100); // through the next areas, which nothing stops for here
        await Stand();
        Moved("a size change");
        await Dash(pad, 0);
        Moved("a dash from a standstill", "player 1's Prince");
        await Fallen("the King puts one of them back");
        await Stand();
        SimulationNativeMethods.SetCameraMode(0, 2); // a look; the buttons do not start one here
        await Frames(60);
        Take();
        Winner();
        await Frames(30);
        var taken = Take();
        var cut = taken.Where(s => s.Thing == "player 1's camera").MaxBy(s => s.Length);
        Check(cut.Length > .25f && cut.Raw, $"the winner's picture from a look: the camera cuts {cut.Length:0.00} m, {(cut.Raw ? "drawn as such" : "drawn on its way")}");
        var after = taken.Where(s => s.Tick > cut.Tick && s.Length > .003f && !s.Smooth).ToArray();
        Check(after.Length == 0, $"    and turns smoothly from there ({after.Length} are not)");
        SimulationNativeMethods.SetCameraMode(0, 0);
        await Frames(60);
        Take();
        Winner();
        await Frames(60);
        Moved("    and from behind the katamari");
    }

    /// The King's greeting is over: the camera goes to player 1, the winner.
    static void Winner()
    {
        void Set(string field, object value) => typeof(GameManager).GetField(field, Any).SetValue(Work.manGame, value);
        Set("u8VSWinner", 0); Set("u8VSLoser", 1);
        var talk = typeof(GameManager).GetField("sMsgSys", Any).GetValue(Work.manGame);
        talk.GetType().GetField("u8SwTermKey", Any).SetValue(talk, Define.ON);
        var step = typeof(GameManager).GetField("vsResultStep", Any);
        step.SetValue(Work.manGame, Enum.Parse(step.FieldType, "_RE_STEP_GREETING"));
        typeof(GameManager).GetMethod("sResultMain", Any).Invoke(Work.manGame, null);
        if (step.GetValue(Work.manGame).ToString() == "_RE_STEP_GREETING") throw new Exception("the greeting is not over");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class SmoothMovesContract : Godot.Node { }
#endif
