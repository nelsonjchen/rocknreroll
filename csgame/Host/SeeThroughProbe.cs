using System.IO;
using System.Linq;
using System.Text;
using DefineEnum;
using Godot;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in `--see-through-probe <dir> [kotatsu|roll]` (debug/test only) for
/// Render.SeeThrough and REROLL's PinHole. After a `--start-mission` level is
/// in play it taps A through the King's lines. Then:
///  - kotatsu: turns to face the MAS1 kotatsu's console-side opening, teleports
///    0.45 m out from it and rolls straight in (the PS2 footage's shot);
///    logs the pieces REROLL puts in hole mode and writes screenshots;
///  - roll: leaves the rolling to `--auto-roll` and logs every hole-mode
///    change (piece names) with a screenshot for the first few;
///  - pinhole-hold / pinhole-roll: frame-time measurements of REROLL's
///    PinHole (see HoldFrame and TimedRoll).
/// Results go to <dir>/see-through.log; the game quits when done.
public partial class SeeThroughProbe : Node
{
    readonly string directory, mode;
    readonly TouchGamepad pad = new();
    readonly StringBuilder log = new();
    int frame = -1, shots, lastHoles = -1;
    string lastNames = "";
    double time;
    bool connected;

    public SeeThroughProbe(string directory, string mode)
    {
        this.directory = Path.GetFullPath(directory, Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..")));
        this.mode = mode;
        Directory.CreateDirectory(this.directory);
        ProcessPriority = 1000;
    }

    public override void _Process(double delta)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (frame < 0)
        {
            // The King's intro waits for a button before play starts.
            if (mode is "kotatsu" or "spot" or "pinhole" or "pinhole-hold" or "pinhole-size")
            {
                if (!connected) { ReInput.ConnectTestJoystick(pad, "See-through Probe Pad"); connected = true; }
                time += delta; pad.EndFrame(); pad.SetButton(JoyButton.A, time % 1.0 < .1);
            }
            if (!DebugMission.Ready || global == null || global.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY) return;
            frame = 0; time = 0;
            log.Append($"ready mission={global.playMission} area={global.playArea} see_through={Render.SeeThrough.Enabled}\n");
        }
        frame++; time += delta;
        Uncap();
        if (mode is "kotatsu" or "pinhole" or "pinhole-hold" or "pinhole-size") Kotatsu(global); else if (mode == "spot") Spot(global); else if (mode == "pinhole-roll") TimedRoll(global); else Roll(global);
    }

    void Kotatsu(GlobalWork global)
    {
        pad.EndFrame();
        // Clear the King's opening lines (the sim pins the katamari meanwhile).
        pad.SetButton(JoyButton.A, frame < Taps && time % 1.0 < .1);
        // The PS2 shot (Tucker 6:02.8): the katamari rolls under the kotatsu
        // hem on the game-console side (-z), camera behind it outside. The
        // level starts facing -z, so turn in place until the heading reverses,
        // teleport about 1.35 m out on that side and roll straight in.
        var ball = global.player[0].katamari.transform.position;
        var eye = global.camGame[0].transform.position;
        var now = new U.Vector3(ball.x - eye.x, 0, ball.z - eye.z).normalized;
        if (frame == Taps + 60) { start = now; phase = 1; log.Append($"start heading={start}\n"); }
        if (phase == 1)
        {
            pad.SetAxis(JoyAxis.LeftY, -1); pad.SetAxis(JoyAxis.RightY, 1);   // turn in place
            if (U.Vector3.Dot(now, Inward) > 0.985f || frame > Taps + 60 + 1200)
            {
                pad.SetAxis(JoyAxis.LeftY, 0); pad.SetAxis(JoyAxis.RightY, 0);
                heading = now; phase = 2; phaseFrame = frame;
                log.Append($"turned heading={heading} at frame {frame}\n");
            }
        }
        else if (phase == 2 && frame == phaseFrame + 30)
        {
            // Start 0.45 m out from the opening, on the line of the heading.
            var target = Entrance - heading * 0.45f;
            bool ok = DebugSnapshot.Teleport(target.x, -0.60f, target.z, out var reason);
            log.Append($"teleport entrance={Entrance} heading={heading} target=({target.x:0.000},-0.600,{target.z:0.000}) ok={ok} {reason}\n");
        }
        else if (phase == 2 && mode == "pinhole-hold" && frame >= phaseFrame + 120) HoldFrame(global, frame - (phaseFrame + 120));
        else if (phase == 2 && mode == "pinhole-size" && frame >= phaseFrame + 120) SizeFrame(global, frame - (phaseFrame + 120));
        else if (phase == 2 && frame >= phaseFrame + 120)
        {
            // Roll straight in, as the PS2 player did.
            pad.SetAxis(JoyAxis.LeftY, -1); pad.SetAxis(JoyAxis.RightY, -1);
            int t = frame - (phaseFrame + 120);
            if (mode == "pinhole") { if (PinHoleFrame(global, t)) Finish(); }
            else { LogHoles(global, t % 6 == 0, "in-"); if (t >= 300) Finish(); }
        }
    }

    /// `pinhole` (debug): the kotatsu roll-in, logging every frame where
    /// REROLL's PinHole mask centre was drawn on screen (through the drawn,
    /// interpolated game camera) next to the drawn katamari, and saving a run
    /// of consecutive frames from the moment the hole opens. A cutout that follows the
    /// 60 fps frame moves on every frame and keeps a steady offset from the
    /// katamari; one tied to 30 Hz ticks moves every other frame.
    bool PinHoleFrame(GlobalWork global, int t)
    {
        // Measure inside the frame's flush, once this frame's interpolation
        // corrections and pinhole plane are published.
        holeTime = t;
        if (!holeSubscribed) { holeSubscribed = true; Render.RenderInterpolation.DebugPresented += () => MeasureHole(global); }
        if (openFrame >= 0 && t < openFrame + 20) { RenderingServer.ForceDraw(); Snap($"pin-{t:00000}"); }
        return t >= 300 || openFrame >= 0 && t >= openFrame + 150;
    }
    bool holeWasOpen;
    void MeasureHole(GlobalWork global)
    {
        int t = holeTime;
        var camera = global.camGame[0];
        var r = Render.PinHoleBridge.PublishedRenderer;
        if (Render.PinHoleBridge.Active && r && !chainLogged)
        {
            chainLogged = true;
            var chain = new StringBuilder();
            for (var node = r.transform; node != null; node = node.parent) chain.Append($"{node.name}[slot {node.interpolationSlot}] <- ");
            log.Append($"pinhole chain at t={t}: {chain}\n");
        }
        // An opening in play, not the hole that was open before the roll.
        if (Render.PinHoleBridge.Active && !holeWasOpen && openFrame < 0 && t > 0) openFrame = t;
        holeWasOpen = Render.PinHoleBridge.Active;
        if (!camera) return;
        Render.RenderInterpolation.Drawn(camera.transform, out var eye, out var look);
        Render.RenderInterpolation.Drawn(global.player[0].katamari.transform, out var ball, out _);
        var holeScreen = Project(camera, eye, look, Render.PinHoleBridge.PublishedCenter); var ballScreen = Project(camera, eye, look, ball);
        log.Append(System.FormattableString.Invariant($"pin t={t} alpha={Render.RenderInterpolation.Alpha:0.000} active={Render.PinHoleBridge.Active} hole=({holeScreen.x:0.00},{holeScreen.y:0.00}) ball=({ballScreen.x:0.00},{ballScreen.y:0.00}) rel=({holeScreen.x - ballScreen.x:0.00},{holeScreen.y - ballScreen.y:0.00})\n"));
    }
    /// `pinhole-hold` (debug): frame-time A/B for REROLL's pinhole at one
    /// spot. Parks 0.45 m outside the MAS1 kotatsu opening, behind the game
    /// console, where REROLL opens the cutout, and holds still through
    /// HOLD_FRAMES windows: on, off (render side suppressed), on, off, then two
    /// windows flipping every FlipEvery frames. Writes per-frame intervals to
    /// pinhole-frames.tsv and p50/p95/p99/max per window to the log.
    void HoldFrame(GlobalWork global, int t)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double interval = lastStamp == 0 ? 0 : (now - lastStamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        lastStamp = now;
        int hold = int.TryParse(System.Environment.GetEnvironmentVariable("HOLD_FRAMES"), out var h) ? h : 600;
        const int Settle = 60;
        // Windows: on, off (render side suppressed), on again, off again.
        Uncap();
        int window = t < Settle ? -1 : (t - Settle) / hold;
        string tag = window < 0 ? "settle" : window switch { 0 => "on", 1 => "off", 2 => "on2", 3 => "off2", 4 or 5 => "flip", _ => "done" };
        // Flip windows: the render side's mask goes on and off every FlipEvery
        // frames; samples are tagged by frames since the last switch.
        int inFlip = tag == "flip" ? t - Settle - 4 * hold : -1;
        // PROBE_RESAMPLE=1: in the flip windows keep the mask up and instead
        // rebind the same mask texture to the global sampler every FlipEvery
        // frames (what a first open does), to time that alone.
        bool resample = System.Environment.GetEnvironmentVariable("PROBE_RESAMPLE") == "1";
        Render.PinHoleBridge.DebugSuppressed = tag is "off" or "off2" || !resample && inFlip >= 0 && inFlip / FlipEvery % 2 == 1;
        if (resample && inFlip >= 0 && inFlip % FlipEvery == 0 && Render.PinHoleBridge.PublishedRenderer is { } maskRenderer)
            RenderingServer.GlobalShaderParameterSet("reroll_hole_texture", maskRenderer.sharedMaterial.mainTexture.godotTexture);
        if (inFlip >= 0) tag = inFlip % FlipEvery < 3 ? "flip-switch" : "flip-steady";
        if (window >= 0 && (t - Settle) % hold == hold / 2 && window < 2) Snap($"hold-{tag}");
        if (tag == "done")
        {
            Render.PinHoleBridge.DebugSuppressed = false;
            foreach (var phaseName in new[] { "on", "off", "on2", "off2", "flip-switch", "flip-steady" })
            {
                var values = new System.Collections.Generic.List<double>(); int activeFrames = 0;
                // Leave out each window's first 10 frames (the switch) and the screenshot frame.
                foreach (var row in holdRows) if (row.Tag == phaseName && row.T >= 0) { values.Add(row.Ms); if (row.Active) activeFrames++; }
                values.Sort();
                double P(double f) => values.Count == 0 ? 0 : values[System.Math.Clamp((int)System.Math.Ceiling(f * values.Count) - 1, 0, values.Count - 1)];
                log.Append(System.FormattableString.Invariant($"phase {phaseName} frames={values.Count} active_frames={activeFrames} p50={P(.5):0.00} p95={P(.95):0.00} p99={P(.99):0.00} max={P(1):0.00}\n"));
            }
            var tsv = new StringBuilder("t\ttag\tactive\tholes\tms\n");
            foreach (var row in holdRows) tsv.Append(System.FormattableString.Invariant($"{row.T}\t{row.Tag}\t{(row.Active ? 1 : 0)}\t{row.Holes}\t{row.Ms:0.000}\n"));
            File.WriteAllText(Path.Combine(directory, "pinhole-frames.tsv"), tsv.ToString());
            Finish(); return;
        }
        if (tag != lastTag) { GD.Print($"[pinhole-hold] phase {tag} t={t} process_frame={Engine.GetProcessFrames()}"); lastTag = tag; }
        int inWindow = window < 0 ? 0 : (t - Settle) % hold;
        // The screenshot frame and the one after it, and each switch, are not samples.
        bool sample = window >= 0 && (inFlip >= 0 ? inFlip >= FlipEvery : inWindow >= 10 && System.Math.Abs(inWindow - hold / 2) > 2);
        holdRows.Add((sample ? t : -1, tag, Render.PinHoleBridge.Active, global.numHoleProps, interval));
    }

    /// `pinhole-roll` (debug): with `--auto-roll`, per-frame intervals tagged
    /// with REROLL's pinhole state and hole-mode prop count, for ROLL_FRAMES
    /// (default 7200). No screenshots or scene scans, so frames stay clean.
    /// Summarises by pinhole state, plus frames within 10 of a hole change.
    void TimedRoll(GlobalWork global)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double interval = lastStamp == 0 ? 0 : (now - lastStamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        lastStamp = now;
        Uncap();
        int total = int.TryParse(System.Environment.GetEnvironmentVariable("ROLL_FRAMES"), out var rf) ? rf : 7200;
        bool active = Render.PinHoleBridge.Active; int holes = global.numHoleProps;
        if (frame > 1) holdRows.Add((frame, holes != lastHoles || active != lastActive ? "change" : "", active, holes, interval));
        if (holes != lastHoles || active != lastActive)
            log.Append(System.FormattableString.Invariant($"change frame={frame} process_frame={Engine.GetProcessFrames()} pinhole={active} holes={holes} ms={interval:0.00}\n"));
        lastHoles = holes; lastActive = active;
        if (frame < total) return;
        var near = new System.Collections.Generic.HashSet<int>();
        foreach (var row in holdRows) if (row.Tag == "change") for (int d = -2; d <= 10; d++) near.Add(row.T + d);
        void Summary(string name, System.Func<(int T, string Tag, bool Active, int Holes, double Ms), bool> pick)
        {
            var values = new System.Collections.Generic.List<double>();
            foreach (var row in holdRows) if (pick(row)) values.Add(row.Ms);
            values.Sort();
            double P(double f) => values.Count == 0 ? 0 : values[System.Math.Clamp((int)System.Math.Ceiling(f * values.Count) - 1, 0, values.Count - 1)];
            int late = values.Count(v => v > 20.8);
            log.Append(System.FormattableString.Invariant($"summary {name} frames={values.Count} p50={P(.5):0.00} p95={P(.95):0.00} p99={P(.99):0.00} max={P(1):0.00} late={late}\n"));
        }
        Summary("pinhole_active", r => r.Active);
        Summary("pinhole_inactive", r => !r.Active);
        Summary("hole_props_present", r => r.Holes > 0);
        Summary("no_hole_props", r => r.Holes == 0 && !r.Active);
        Summary("near_change", r => near.Contains(r.T));
        Summary("away_from_change", r => !near.Contains(r.T));
        var tsv = new StringBuilder("t\ttag\tactive\tholes\tms\n");
        foreach (var row in holdRows) tsv.Append(System.FormattableString.Invariant($"{row.T}\t{row.Tag}\t{(row.Active ? 1 : 0)}\t{row.Holes}\t{row.Ms:0.000}\n"));
        File.WriteAllText(Path.Combine(directory, "pinhole-frames.tsv"), tsv.ToString());
        Finish();
    }
    /// `pinhole-size` (debug): REROLL's own hole size changes at the kotatsu.
    /// From the open spot, CYCLES times: roll in under the cover (the hole
    /// shrinks and closes) and back out (it opens and grows again); then
    /// three debug growth steps (+1 cm radius, as F1) with holds between.
    /// Per frame: interval, hole state, the mask's world scale, and material
    /// derivations, to pinhole-size.tsv; summaries per phase to the log.
    void SizeFrame(GlobalWork global, int t)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double interval = lastStamp == 0 ? 0 : (now - lastStamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        lastStamp = now;
        int cycles = int.TryParse(System.Environment.GetEnvironmentVariable("CYCLES"), out var c) ? c : 4;
        const int Settle = 60, Leg = 90, Hold = 150;
        string tag; float axis = 0;
        // Growth first, at the open spot (hole up), then the roll cycles.
        float growCm = float.TryParse(System.Environment.GetEnvironmentVariable("GROW_CM"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var g) ? g : 1f;
        int growEnd = Settle + 4 * Hold, rollEnd = growEnd + cycles * 2 * Leg;
        if (t < Settle) tag = "settle";
        else if (t < growEnd)
        {
            int step = (t - Settle) / Hold;
            tag = $"grow{step}";
            if (step >= 1 && (t - Settle) % Hold == 0)
            {
                SimulationNativeMethods.AddKatamariRadius(0, growCm);
                log.Append($"grow step {step} +{growCm}cm at t={t} process_frame={Engine.GetProcessFrames()}\n");
            }
        }
        else if (t < rollEnd) { int leg = (t - growEnd) / Leg; tag = leg % 2 == 0 ? "roll-in" : "roll-out"; axis = leg % 2 == 0 ? -1 : 1; }
        else tag = "done";
        pad.SetAxis(JoyAxis.LeftY, axis); pad.SetAxis(JoyAxis.RightY, axis);
        var mask = Render.PinHoleBridge.PublishedRenderer;
        float scale = mask ? mask.transform.lossyScale.x : 0;
        int derives = Render.MaterialBridge.Derives;
        if (tag == "done")
        {
            foreach (var name in new[] { "roll-in", "roll-out", "grow0", "grow1", "grow2", "grow3" })
            {
                var values = new System.Collections.Generic.List<double>(); int active = 0, derived = 0;
                foreach (var row in sizeRows) if (row.Tag == name) { values.Add(row.Ms); if (row.Active) active++; derived += row.Derives; }
                values.Sort();
                double P(double f) => values.Count == 0 ? 0 : values[System.Math.Clamp((int)System.Math.Ceiling(f * values.Count) - 1, 0, values.Count - 1)];
                log.Append(System.FormattableString.Invariant($"size {name} frames={values.Count} active_frames={active} derives={derived} p50={P(.5):0.00} p95={P(.95):0.00} p99={P(.99):0.00} max={P(1):0.00}\n"));
            }
            var tsv = new StringBuilder("t\tprocess_frame\ttag\tactive\tmask_scale\tdiameter_mm\tderives\tms\n");
            foreach (var row in sizeRows) tsv.Append(System.FormattableString.Invariant($"{row.T}\t{row.Frame}\t{row.Tag}\t{(row.Active ? 1 : 0)}\t{row.Scale:0.0000}\t{row.Diameter}\t{row.Derives}\t{row.Ms:0.000}\n"));
            File.WriteAllText(Path.Combine(directory, "pinhole-size.tsv"), tsv.ToString());
            if (sizeTrace.Length > 0) File.WriteAllText(Path.Combine(directory, "pinhole-size-trace.tsv"), sizeTrace.ToString());
            Finish(); return;
        }
        if (tag != lastTag) { GD.Print($"[pinhole-size] phase {tag} t={t} process_frame={Engine.GetProcessFrames()}"); lastTag = tag; }
        // STRIP_AT=t0: twelve consecutive screenshots from t0 (a frame strip).
        bool strip = int.TryParse(System.Environment.GetEnvironmentVariable("STRIP_AT"), out var s0) && t >= s0 && t < s0 + 12;
        if (strip) Snap($"strip-{t:00000}");
        bool sample = !strip;
        if (System.Environment.GetEnvironmentVariable("SIZE_TRACE") == "1") TraceSize(global, t, tag);
        if (sample && t > 0) sizeRows.Add((t, Engine.GetProcessFrames(), tag, Render.PinHoleBridge.Active, scale, global.katamariDiameterInt[0], derives - lastDerives, interval));
        lastDerives = derives;
    }
    int lastDerives;
    /// SIZE_TRACE=1: per frame, measured after the flush (DebugPresented):
    /// interpolation alpha, the published hole's world size and screen
    /// radius (px at 1280x720), and the mask's ancestors' local scales.
    void TraceSize(GlobalWork global, int t, string tag)
    {
        sizeTag = tag; sizeT = t;
        if (sizeSubscribed) return;
        Render.PinHoleBridge.DebugNoScaleBlend = System.Environment.GetEnvironmentVariable("SIZE_BLEND") == "0";
        sizeSubscribed = true;
        sizeTrace.Append("t\tprocess_frame\ttag\talpha\tactive\tsize_u\tsize_v\tscreen_radius\tchain\n");
        Render.RenderInterpolation.DebugPresented += () =>
        {
            var camera = global.camGame[0];
            var r = Render.PinHoleBridge.PublishedRenderer;
            if (!camera || !r) return;
            Render.RenderInterpolation.Drawn(camera.transform, out var eye, out var look);
            var c = Render.PinHoleBridge.PublishedCenter; var u = Render.PinHoleBridge.PublishedU;
            var a = Project(camera, eye, look, c); var b = Project(camera, eye, look, c + .5f * u);
            var chain = new StringBuilder();
            int depth = 0;
            for (var node = r.transform; node != null && depth < 5; node = node.parent, depth++) chain.Append(System.FormattableString.Invariant($"{node.name}:{node.localScale.x:0.00000};"));
            sizeTrace.Append(System.FormattableString.Invariant($"{sizeT}\t{Engine.GetProcessFrames()}\t{sizeTag}\t{Render.RenderInterpolation.Alpha:0.000}\t{(Render.PinHoleBridge.Active ? 1 : 0)}\t{u.magnitude:0.000000}\t{Render.PinHoleBridge.PublishedV.magnitude:0.000000}\t{(b - a).magnitude:0.000}\t{chain}\n"));
            if (sizeTrace.Length > 0 && sizeT % 60 == 0) File.WriteAllText(Path.Combine(directory, "pinhole-size-trace.tsv"), sizeTrace.ToString());
        };
    }
    bool sizeSubscribed; int sizeT; string sizeTag = "";
    readonly StringBuilder sizeTrace = new();
    readonly System.Collections.Generic.List<(int T, ulong Frame, string Tag, bool Active, float Scale, int Diameter, int Derives, double Ms)> sizeRows = new();
    const int FlipEvery = 30;
    bool uncapped;
    /// PROBE_UNCAP=1: no VSync and no frame cap (the game asks for 60), so
    /// intervals include GPU time beyond the 60 Hz budget's slack.
    void Uncap()
    {
        if (System.Environment.GetEnvironmentVariable("PROBE_UNCAP") != "1") return;
        if (!uncapped) { DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled); uncapped = true; }
        Engine.MaxFps = 0;
    }
    bool lastActive;
    long lastStamp;
    string lastTag = "";
    readonly System.Collections.Generic.List<(int T, string Tag, bool Active, int Holes, double Ms)> holdRows = new();
    bool holeSubscribed, chainLogged;
    int holeTime;
    int openFrame = -1;

    /// Screen pixels (1280x720, y down) of a world point through a camera pose.
    static U.Vector2 Project(U.Camera camera, U.Vector3 eye, U.Quaternion look, U.Vector3 point)
    {
        var v = U.Quaternion.Inverse(look) * (point - eye);
        if (v.z <= 1e-4f) return new U.Vector2(float.NaN, float.NaN);
        float f = 1f / (float)System.Math.Tan(camera.fieldOfView * System.Math.PI / 360.0);
        return new U.Vector2(640f + 360f * f * v.x / v.z, 360f - 360f * f * v.y / v.z);
    }

    // The quilt's console-side opening (REROLL st1 mesh: the hem bottom rises
    // from y -0.65 to -0.50 between -90 and -60 degrees around the cover).
    static readonly U.Vector3 Entrance = new(0.315f, -0.60f, -1.054f);
    static readonly U.Vector3 Inward = new U.Vector3(-0.225f, 0, 0.974f).normalized;
    int phase, phaseFrame;
    U.Vector3 heading, start;

    void Roll(GlobalWork global)
    {
        LogHoles(global, shots < 12);
        // Per-object flicker census: an object that leaves hole mode and comes
        // back within 15 frames would blink with whole-object fading.
        foreach (var prop in global.listProp ?? System.Array.Empty<AttachableProp>())
        {
            if (!prop) continue;
            bool on = prop.isHoleMode;
            states.TryGetValue(prop, out var state);
            if (on != state.On)
            {
                if (on && !state.On && state.OffFrame > 0 && frame - state.OffFrame < 15) { reToggles++; if (reToggleNames.Count < 20) reToggleNames.Add($"{prop.name}@{frame}"); }
                if (on) turnOns++;
                states[prop] = (on, on ? state.OffFrame : frame);
            }
        }
        // The same census for what SeeThrough actually fades.
        fadedNow.Clear();
        foreach (var r in Render.SeeThrough.Faded) if (r) fadedNow.Add(r);
        foreach (var r in fadedNow)
            if (!fadedBefore.Contains(r))
            {
                fadeOns++;
                if (fadeOff.TryGetValue(r, out var off) && frame - off < 15) { fadeReToggles++; if (fadeNames.Count < 20) fadeNames.Add($"{r.name}@{frame}"); }
            }
        foreach (var r in fadedBefore) if (!fadedNow.Contains(r)) fadeOff[r] = frame;
        (fadedBefore, fadedNow) = (fadedNow, fadedBefore);
        if (frame >= 60 * 150)
        {
            log.Append($"fade census fade_ons={fadeOns} re_fades_within_15f={fadeReToggles} examples=[{string.Join(",", fadeNames)}]\n");
            log.Append($"census turn_ons={turnOns} re_toggles_within_15f={reToggles} examples=[{string.Join(",", reToggleNames)}]\n");
            Finish();
        }
    }
    readonly System.Collections.Generic.Dictionary<AttachableProp, (bool On, int OffFrame)> states = new();
    readonly System.Collections.Generic.List<string> reToggleNames = new();
    int turnOns, reToggles, fadeOns, fadeReToggles;
    System.Collections.Generic.HashSet<U.Renderer> fadedNow = new(), fadedBefore = new();
    readonly System.Collections.Generic.Dictionary<U.Renderer, int> fadeOff = new();
    readonly System.Collections.Generic.List<string> fadeNames = new();

    void LogHoles(GlobalWork global, bool snapOnChange, string prefix = "")
    {
        var names = string.Join(",", U.Object.FindObjectsOfType<BackgroundHole>().Where(h => h && h.isHoleMode).Select(h => h.name).OrderBy(n => n))
            + " | faded: " + string.Join(",", Render.SeeThrough.Faded.Where(r => r).Select(r => r.name).Distinct().OrderBy(n => n));
        int holes = global.numHoleProps;
        bool changed = holes != lastHoles || names != lastNames;
        if (changed)
        {
            var ball = global.player[0].katamari.transform.position;
            log.Append($"frame {frame} holes={holes} pinhole={Render.PinHoleBridge.Active} ball=({ball.x:0.00},{ball.y:0.00},{ball.z:0.00}) diameter_mm={global.katamariDiameterInt[0]} stage_pieces=[{names}]\n");
            lastHoles = holes; lastNames = names;
        }
        if (mode == "kotatsu" ? snapOnChange : changed && snapOnChange && holes > 0) Snap($"{prefix}f{frame:00000}");
        if (mode == "kotatsu" && snapOnChange) LogCamera(global, $"{prefix}f{frame:00000}");
    }

    /// `spot` (debug): clears the King's lines, optionally rolls forward
    /// SPOT_ROLL frames (after an optional SPOT_TELEPORT), then places the camera from SPOT_EYE/SPOT_TARGET (Unity
    /// "x,y,z"; game camera otherwise) and takes one screenshot with its camera
    /// logged, for projecting collision overlays onto it afterwards.
    void Spot(GlobalWork global)
    {
        pad.EndFrame();
        pad.SetButton(JoyButton.A, frame < Taps && time % 1.0 < .1);
        int roll = int.TryParse(System.Environment.GetEnvironmentVariable("SPOT_ROLL"), out var r) ? r : 0;
        if (frame == Taps + 10 && Vector("SPOT_TELEPORT") is { } spot)
            log.Append($"teleport {spot} ok={DebugSnapshot.Teleport(spot.x, spot.y, spot.z, out var why)} {why}\n");
        if (frame == Taps && Vector("SPOT_EYE") is { } eye && Vector("SPOT_TARGET") is { } target)
            DebugSnapshot.CameraOverride = () => (eye, target);
        if (frame > Taps + 60 && frame <= Taps + 60 + roll) { pad.SetAxis(JoyAxis.LeftY, -1); pad.SetAxis(JoyAxis.RightY, -1); }
        else { pad.SetAxis(JoyAxis.LeftY, 0); pad.SetAxis(JoyAxis.RightY, 0); }
        if (frame > Taps + 10 && Ps2Contact.Touched != lastTouched)
        {
            var ball = global.player[0].katamari.transform.position;
            log.Append(System.FormattableString.Invariant($"frame {frame} kotatsu_contact={Ps2Contact.Touched} ball=({ball.x:0.000},{ball.y:0.000},{ball.z:0.000})\n"));
            lastTouched = Ps2Contact.Touched;
        }
        if (frame == Taps + 70) { Snap("spot-start"); LogCamera(global, "spot-start"); }
        if (frame == Taps + 120 + roll) { Snap("spot"); LogCamera(global, "spot"); Finish(); }
    }

    /// Frames of A taps to clear the King's lines (PROBE_TAPS; area changes
    /// add lines that pin the katamari longer).
    static readonly int Taps = int.TryParse(System.Environment.GetEnvironmentVariable("PROBE_TAPS"), out var taps) ? taps : 900;

    bool lastTouched;

    static U.Vector3? Vector(string name)
    {
        var parts = System.Environment.GetEnvironmentVariable(name)?.Split(',');
        if (parts is not { Length: 3 }) return null;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return new U.Vector3(float.Parse(parts[0], c), float.Parse(parts[1], c), float.Parse(parts[2], c));
    }

    /// The game camera for a screenshot: pose, field of view and viewport rect,
    /// plus how it sits relative to the katamari and the --ps2-house-camera count.
    void LogCamera(GlobalWork global, string name)
    {
        var camera = global.camGame[0];
        if (!camera) return;
        var t = camera.transform; var ball = global.player[0].katamari.transform.position;
        var offset = t.position - ball;
        var size = GetViewport().GetVisibleRect().Size;
        log.Append(System.FormattableString.Invariant($"camera {name} eye=({t.position.x:0.0000},{t.position.y:0.0000},{t.position.z:0.0000}) forward=({t.forward.x:0.00000},{t.forward.y:0.00000},{t.forward.z:0.00000}) up=({t.up.x:0.00000},{t.up.y:0.00000},{t.up.z:0.00000}) fov={camera.fieldOfView:0.000} rect=({camera.rect.x},{camera.rect.y},{camera.rect.width},{camera.rect.height}) screen={size.X}x{size.Y} ball=({ball.x:0.000},{ball.y:0.000},{ball.z:0.000}) eye_above_ball={offset.y:0.000} eye_horizontal={new U.Vector2(offset.x, offset.z).magnitude:0.000} house_camera_hits={Ps2HouseCamera.Reported} kotatsu_contact={Ps2Contact.Touched}\n"));
    }

    void Snap(string name)
    {
        var image = GetViewport().GetTexture().GetImage();
        if (image.GetWidth() > 1280) image.Resize(1280, image.GetHeight() * 1280 / image.GetWidth(), Image.Interpolation.Bilinear);
        image.SavePng(Path.Combine(directory, name + ".png"));
        log.Append($"snapshot {name}\n");
        shots++;
    }

    void Finish()
    {
        File.WriteAllText(Path.Combine(directory, "see-through.log"), log.ToString());
        GD.Print($"[see-through-probe] wrote {directory}");
        GetTree().Quit();
    }
}
