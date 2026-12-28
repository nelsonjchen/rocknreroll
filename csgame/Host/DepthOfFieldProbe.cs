using System.IO;
using System.Text;
using DefineEnum;
using Godot;
using KatamariReroll.Host.Render;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// Opt-in `--dof-probe <dir>` (debug/test only). Once a `--start-mission`
/// level is in play, it alternates depth of field on and off in equal
/// phases, recording the game camera viewport's GPU time and the frame
/// interval for each, and writes before/after screenshot pairs two frames
/// apart at each phase change. With `--dof-probe-quality` it instead opens
/// REROLL's Quality screen over the Prince's planet and captures it.
/// Results go to <dir>/dof-probe.json; the game quits when done.
public partial class DepthOfFieldProbe : Node
{
    const int Settle = 240, PhaseFrames = 360, Warmup = 60, Phases = 6;
    readonly string directory;
    readonly bool quality;
    int frame = -1, phase, phaseFrame, pairs;
    readonly double[] gpu = new double[Phases], interval = new double[Phases], worst = new double[Phases];
    readonly int[] samples = new int[Phases];
    Rid measured;
    int pairStep, switchesAtWarmup;
    readonly double[] rootGpu = new double[Phases];
    readonly StringBuilder log = new();

    public DepthOfFieldProbe(string directory, bool quality)
    {
        this.directory = Path.GetFullPath(directory, Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..")));
        this.quality = quality;
        Directory.CreateDirectory(this.directory);
        ProcessPriority = 1000;
    }

    public override void _Process(double delta)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (frame < 0)
        {
            if (!DebugMission.Ready || global == null) return;
            if (!quality && global.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY) return;
            frame = 0;
        }
        frame++;
        if (quality) { Quality(); return; }
        if (frame < Settle) return;
        if (pairStep > 0)
        {
            // Game time stands still for the pair, so both shots show the
            // same moment; each waits for the switch to reach the screen.
            pairStep++;
            if (pairStep == 5) { Snap($"pair{pairs}-on"); DepthOfField.Override = false; }
            if (pairStep == 9)
            {
                Snap($"pair{pairs}-off");
                pairs++; pairStep = 0;
                Engine.TimeScale = 1;
                DepthOfField.Override = phase % 2 == 0;
                if (phase >= Phases) { Write(); GetTree().Quit(); }
            }
            return;
        }
        var viewport = DepthOfField.GameViewport;
        if (viewport == null) return;
        var rid = viewport.GetViewportRid();
        var root = GetViewport().GetViewportRid();
        if (rid != measured)
        {
            RenderingServer.ViewportSetMeasureRenderTime(rid, true);
            RenderingServer.ViewportSetMeasureRenderTime(root, true);
            measured = rid;
        }
        if (phaseFrame == 0)
        {
            // Uncapped, so frame intervals show the real cost (vsync would
            // pin both phases to 16.7 ms).
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            Engine.MaxFps = 0;
            DepthOfField.Override = phase % 2 == 0;
            log.Append($"phase {phase} dof={DepthOfField.Override} frame={frame} mission={global.playMission} area={global.playArea} diameter_mm={global.katamariDiameterInt[0]}\n");
        }
        phaseFrame++;
        if (phaseFrame > Warmup)
        {
            gpu[phase] += RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid);
            rootGpu[phase] += RenderingServer.ViewportGetMeasuredRenderTimeGpu(root);
            interval[phase] += delta * 1000;
            if (delta * 1000 > worst[phase]) worst[phase] = delta * 1000;
            samples[phase]++;
        }
        if (phaseFrame == Warmup) switchesAtWarmup = DepthOfField.DebugSwitches;
        if (phaseFrame < PhaseFrames) return;
        log.Append($"phase {phase} unintended_switches={DepthOfField.DebugSwitches - switchesAtWarmup}\n");
        phaseFrame = 0;
        phase++;
        if (phase % 2 == 1 || phase >= Phases)
        {
            pairStep = 1;
            Engine.TimeScale = 0;
            DepthOfField.Override = true;
        }
    }

    void Quality()
    {
        if (frame == 60) SceneManager.LoadSceneAsync("Quality", LoadSceneMode.Additive);
        if (frame == 240) { Snap("quality"); Write(); GetTree().Quit(); }
    }

    void Snap(string name)
    {
        var image = KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        image.SavePng(Path.Combine(directory, name + ".png"));
        KatamariReroll.Host.Render.ViewportImage.Read(DepthOfField.GameViewport)?.SavePng(Path.Combine(directory, name + "-game.png"));
        var camera = DepthOfField.GameViewport?.GetCamera3D();
        var attributes = camera?.Attributes as CameraAttributesPractical;
        var vp = DepthOfField.GameViewport;
        if (vp != null) log.Append($"  viewport msaa={vp.Msaa3D} ssaa={vp.ScreenSpaceAA} taa={vp.UseTaa} scaling={vp.Scaling3DMode}/{vp.Scaling3DScale} transparent={vp.TransparentBg} hdr2d={vp.UseHdr2D} debug={vp.DebugDraw} disable3d={vp.Disable3D} own_world={vp.OwnWorld3D} world_env={vp.FindWorld3D()?.Environment != null} world_attrs={vp.FindWorld3D()?.CameraAttributes != null} cam_env={camera?.Environment != null} cam_attrs_id={camera?.Attributes?.GetInstanceId()} update={vp.RenderTargetUpdateMode} parent={vp.GetParent()?.Name} cameras_in_vp={vp.GetChildCount()} effects={RenderingServer.GetCurrentRenderingMethod()}\n");
        log.Append($"snapshot {name} frame={frame} focus={DepthOfField.DebugFocus:0.000} attributes={attributes != null} far={attributes?.DofBlurFarEnabled} start={attributes?.DofBlurFarDistance:0.000} transition={attributes?.DofBlurFarTransition:0.000} amount={attributes?.DofBlurAmount:0.000} viewport={DepthOfField.GameViewport?.Size} near={camera?.Near} far_clip={camera?.Far}\n");
    }

    void Write()
    {
        var json = new StringBuilder("{\n  \"phases\": [\n");
        for (int i = 0; i < Phases; i++)
        {
            int n = System.Math.Max(1, samples[i]);
            json.Append($"    {{\"dof\": {(i % 2 == 0 ? "true" : "false")}, \"samples\": {samples[i]}, \"game_viewport_gpu_ms\": {gpu[i] / n:0.000}, \"root_viewport_gpu_ms\": {rootGpu[i] / n:0.000}, \"frame_interval_ms\": {interval[i] / n:0.000}, \"worst_interval_ms\": {worst[i]:0.000}}}{(i + 1 < Phases ? "," : "")}\n");
        }
        json.Append($"  ],\n  \"uncapped\": true,\n  \"window\": \"{DisplayServer.WindowGetSize()}\",\n  \"renderer\": \"{RenderingServer.GetCurrentRenderingMethod()}\"\n}}\n");
        File.WriteAllText(Path.Combine(directory, "dof-probe.json"), json.ToString());
        File.WriteAllText(Path.Combine(directory, "dof-probe.log"), log.ToString());
        GD.Print($"[dof-probe] wrote {directory}");
    }
}
