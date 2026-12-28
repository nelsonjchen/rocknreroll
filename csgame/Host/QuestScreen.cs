using Godot;
using KatamariReroll.Host.Render;
using Rewired;

namespace KatamariReroll.Host;

/// Quest export (`quest` feature): the finished game frame on a world-locked
/// virtual screen, with the Touch controllers as the original two-stick pad.
/// Each eye sees its own frame: the game world is rendered in stereo
/// (Render.StereoEyes), like a 3D film on the screen; the camera is the original.
public partial class QuestScreen : Node3D
{
    public static readonly Vector2I FrameSize = new(1280, 720);
    const float ScreenWidth = 3.2f, ScreenDistance = 2.6f;
    readonly TouchGamepad pad = new();
    readonly XRController3D left = new() { Tracker = "left_hand" }, right = new() { Tracker = "right_hand" };
    bool connected;
    OpenXRInterface openxr;
    bool sixtyHz, sessionRunning;
    double refreshTimer;
    // REROLL's shoulder-button views (Look Around, the jump overview) show the level
    // around the viewer instead of on the screen (Render.ImmersiveView).
    readonly XRCamera3D eyes = new() { Current = true };
    readonly XROrigin3D origin = new();
    MeshInstance3D screen;
    World3D roomWorld, gameWorld;
    // The immersive views show no HUD; they fade through black (ViewFade).
    ViewFade fade;
    // A stick push in Look Around presses REROLL's Back (B) for a few frames.
    int backFrames;
    // Application SpaceWarp (QuestSpaceWarp): the last view, to switch it with
    // the view and skip synthesizing across a jump.
    bool wasImmersive;
    Transform3D lastPose;
    // Frames to draw in the headset before QuestSpaceWarp.Settle (-1: not yet visible, 0: settled).
    int spaceWarpFrames = -1;
    // The session has input focus; losing it (the Meta system menu) pauses play (SystemPause).
    bool focused;
    // VrControllers.Profile is re-read every ProfileFrames frames, not every frame.
    const int ProfileFrames = 30;
    int profileFrames;
    static readonly StringName LeftHand = "left_hand", Primary = "primary", Trigger = "trigger", Grip = "grip",
        PrimaryClick = "primary_click", AxButton = "ax_button", ByButton = "by_button", MenuButton = "menu_button";

    public static QuestScreen TryCreate()
    {
        if (!OS.HasFeature("quest")) return null;
        var xr = XRServer.FindInterface("OpenXR");
        if (xr != null && xr.IsInitialized())
        {
            QuestSpaceWarp.Configure();
            return new QuestScreen { ProcessPriority = -100 };
        }
        GD.PrintErr("[quest] OpenXR did not initialize; using the flat display");
        return null;
    }

    public override void _Ready()
    {
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Platform.WindowService.XrPaced = true; Engine.MaxFps = 0;
        // REROLL runs at 60 fps (frame-counted animation); match the headset's
        // refresh so every refresh gets a new frame instead of ~12 repeats a second.
        // The runtime accepts the request only once the session is running, and
        // a single request at session start did not always stick (Quest 2), so
        // UpdateRefresh repeats it every two seconds; re-requesting the current
        // rate is a no-op.
        if (XRServer.FindInterface("OpenXR") is OpenXRInterface openxr)
        {
            this.openxr = openxr;
            // Count drawn headset frames from the first time the session is visible.
            // Visible also follows Focused when focus is lost (OpenXR's FOCUSED -> VISIBLE):
            // then open REROLL's pause screen where pausing is allowed, as if Start were pressed.
            openxr.SessionVisible += () =>
            {
                if (spaceWarpFrames < 0) spaceWarpFrames = 60;
                if (focused) { focused = false; SystemPause.FocusLost("headset focus lost"); }
            };
            openxr.SessionFocussed += () => focused = true;
            openxr.SessionBegun += () =>
            {
                var rates = openxr.GetAvailableDisplayRefreshRates();
                foreach (var rate in rates) if (Mathf.IsEqualApprox(rate.AsSingle(), 60f)) sixtyHz = true;
                // Without a 60 Hz mode the game must cap itself, as on a flat display.
                if (!sixtyHz) { Platform.WindowService.XrPaced = false; Platform.WindowService.RefreshFrameLimit(); }
                sessionRunning = true; refreshTimer = 0;
                ApplyPerformanceLevels(openxr);
                GD.Print($"[quest] refresh rates {string.Join(",", rates)}; requesting 60 Hz: {sixtyHz}");
            };
        }
        GetViewport().UseXR = true;
        AddChild(origin);
        origin.AddChild(eyes);
        roomWorld = GetViewport().FindWorld3D();
        origin.AddChild(left); origin.AddChild(right);
        AddChild(new WorldEnvironment { Environment = new Godot.Environment
            { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.04f, .04f, .05f) } });
    }

    /// CPU and GPU performance levels (OpenXR XR_EXT_performance_settings).
    /// `--xr-cpu-level` / `--xr-gpu-level` take `default` (the runtime's own
    /// dynamic levels), `low`, `high` or `boost`.
    static void ApplyPerformanceLevels(OpenXRInterface openxr)
    {
        var args = LaunchArgs.Get();
        static OpenXRInterface.PerfSettingsLevel? Level(string[] args, string name)
        {
            int index = System.Array.IndexOf(args, name);
            return index < 0 || index + 1 >= args.Length ? null : args[index + 1] switch
            {
                "low" => OpenXRInterface.PerfSettingsLevel.SustainedLow,
                "high" => OpenXRInterface.PerfSettingsLevel.SustainedHigh,
                "boost" => OpenXRInterface.PerfSettingsLevel.Boost,
                _ => null,
            };
        }
        var cpu = Level(args, "--xr-cpu-level");
        var gpu = Level(args, "--xr-gpu-level");
        if (cpu is { } cpuLevel) openxr.SetCpuLevel(cpuLevel);
        if (gpu is { } gpuLevel) openxr.SetGpuLevel(gpuLevel);
        GD.Print($"[quest] performance levels: cpu {cpu?.ToString() ?? "default"}, gpu {gpu?.ToString() ?? "default"}");
    }

    static readonly Shader eyeShader = new() { Code = """
shader_type spatial;
render_mode unshaded, cull_back;
uniform sampler2D left_eye : source_color, filter_linear, repeat_disable;
uniform sampler2D right_eye : source_color, filter_linear, repeat_disable;
void fragment() {
    ALBEDO = (VIEW_INDEX == VIEW_RIGHT ? texture(right_eye, UV) : texture(left_eye, UV)).rgb;
}
""" };

    /// Show the game's composited frames (HUD included), one per eye.
    public void Present(SubViewport left, SubViewport right)
    {
        left.Size = FrameSize;
        gameWorld = left.FindWorld3D();
        fade = new ViewFade(eyes);
        var material = new ShaderMaterial { Shader = eyeShader };
        material.SetTexture(Render.EngineValues.Keep("left_eye"), left.GetTexture());
        material.SetTexture(Render.EngineValues.Keep("right_eye"), (right ?? left).GetTexture());
        screen = new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = new Vector2(ScreenWidth, ScreenWidth * FrameSize.Y / FrameSize.X) },
            MaterialOverride = material, Position = new Vector3(0, 0, -ScreenDistance),
        };
        AddChild(screen);
    }

    void UpdateView(double delta)
    {
        float black = 0; Transform3D pose = default;
        bool immersive = gameWorld != null && Render.ImmersiveView.Update(delta, eyes.Transform, out pose, out black);
        if (Render.ImmersiveView.BackRequested) backFrames = 3;
        // SpaceWarp follows the view (QuestSpaceWarp): switched here, at full black.
        if (immersive != wasImmersive) QuestSpaceWarp.SetImmersive(immersive);
        // A jump in view (screen <-> immersive, or a camera cut while immersive)
        // has no meaningful motion vectors.
        if (immersive != wasImmersive || immersive && (pose.Origin.DistanceTo(lastPose.Origin) > 2
            || pose.Basis.GetRotationQuaternion().AngleTo(lastPose.Basis.GetRotationQuaternion()) > .5f))
            QuestSpaceWarp.SkipFrame();
        wasImmersive = immersive; lastPose = pose;
        var world = immersive ? gameWorld : roomWorld;
        if (GetViewport().World3D != world) GetViewport().World3D = world;
        if (screen != null) screen.Visible = !immersive;
        Render.StereoEyes.Immersive = immersive;
        fade?.Update(black);
        if (immersive)
        {
            origin.GlobalTransform = pose;
            eyes.Environment = Render.StereoEyes.MainEnvironment;
            eyes.CullMask = Render.StereoEyes.MainCullMask | ViewFade.Layer;
            eyes.Near = .05f; eyes.Far = Mathf.Max(Render.StereoEyes.MainFar, 100);
        }
        else
        {
            origin.Transform = Transform3D.Identity;
            eyes.Environment = null; eyes.CullMask = 0xFFFFF; eyes.Near = .05f; eyes.Far = 4000;
        }
    }

    public override void _Process(double delta)
    {
        long profileStart = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
        try { ProcessQuest(delta); }
        finally { if (profileStart != 0) UnityEngine.FrameProfile.Section("node.QuestScreen", profileStart); }
    }

    void ProcessQuest(double delta)
    {
        // Rewired rescans pads during boot; connect once the game is running.
        if (!connected) { ReInput.ConnectTestJoystick(pad, "Meta Quest Touch Controllers"); connected = true; }
        pad.EndFrame();
        if (--profileFrames <= 0)
        {
            profileFrames = ProfileFrames;
            VrControllers.Profile = (XRServer.GetTracker(LeftHand) as XRPositionalTracker)?.Profile ?? "";
        }
        Vector2 leftStick = left.GetVector2(Primary), rightStick = right.GetVector2(Primary);
        pad.SetAxis(JoyAxis.LeftX, leftStick.X); pad.SetAxis(JoyAxis.LeftY, -leftStick.Y);
        pad.SetAxis(JoyAxis.RightX, rightStick.X); pad.SetAxis(JoyAxis.RightY, -rightStick.Y);
        pad.SetAxis(JoyAxis.TriggerLeft, left.GetFloat(Trigger));
        pad.SetAxis(JoyAxis.TriggerRight, right.GetFloat(Trigger));
        pad.SetButton(JoyButton.LeftShoulder, left.GetFloat(Grip) > .5f);
        pad.SetButton(JoyButton.RightShoulder, right.GetFloat(Grip) > .5f);
        pad.SetButton(JoyButton.LeftStick, left.IsButtonPressed(PrimaryClick));
        pad.SetButton(JoyButton.RightStick, right.IsButtonPressed(PrimaryClick));
        pad.SetButton(JoyButton.A, right.IsButtonPressed(AxButton));
        UpdateView(delta);
        pad.SetButton(JoyButton.B, right.IsButtonPressed(ByButton) || backFrames > 0);
        if (backFrames > 0) backFrames--;
        if (sixtyHz && sessionRunning && (refreshTimer -= delta) <= 0) { openxr.DisplayRefreshRate = 60f; refreshTimer = 2; }
        if (spaceWarpFrames > 0 && --spaceWarpFrames == 0) QuestSpaceWarp.Settle();
        pad.SetButton(JoyButton.X, left.IsButtonPressed(AxButton));
        pad.SetButton(JoyButton.Y, left.IsButtonPressed(ByButton));
        pad.SetButton(JoyButton.Start, left.IsButtonPressed(MenuButton));
    }
}
