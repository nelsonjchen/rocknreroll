using Godot;
using Rewired;

namespace KatamariReroll.Host;

/// Compose a real 4:3 game viewport beside touch controls; physical pads restore widescreen.
public partial class MobilePresentation : Node
{
    public readonly SubViewport GameViewport = new() { Name = "MobileGame", World2D = new World2D(), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
    public readonly TouchControls Controls = new();
    /// Quest builds show the game frame in the headset instead of on the display.
    public readonly QuestScreen Vr = QuestScreen.TryCreate();
    /// Stereo presentations (Quest, or the opt-in `--stereo-preview`): the
    /// right eye's frame. It shares the game's 2D world, so HUD, menus and
    /// movies draw once; only the world camera differs (Render.StereoEyes).
    public SubViewport RightEye { get; private set; }
    readonly TextureRect rightOutput = new() { MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
    bool stereoPreview, stereoFullFrame;
    // Opt-in Mac preview of the Quest's immersive shoulder-button views
    // (`--look-preview`, with `--stereo-preview`): one eye, a still head.
    SubViewport lookPreview;
    Camera3D lookCamera;
    readonly TextureRect lookOutput = new() { MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Visible = false };
    string stereoCapture;
    int stereoEvery = 120;
    int stereoFrame;
    readonly TextureRect output = new() { MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
    public Rect2 GameRect { get; private set; }
    Vector2 lastSize;
    bool lastTouch, measured;
    Rect2I lastPhysicalSafe;
    static readonly bool Android = OS.HasFeature("android");
    int safeAreaCheck;
    bool previousMouseEmulation;

    public override void _Ready()
    {
        previousMouseEmulation = Godot.Input.EmulateMouseFromTouch;
        Godot.Input.EmulateMouseFromTouch = false;
        // The headset room uses the root world; the game keeps its own.
        if (Vr != null) GameViewport.OwnWorld3D = true;
        AddChild(GameViewport);
        var args = LaunchArgs.Get();
        stereoPreview = Vr == null && System.Array.IndexOf(args, "--stereo-preview") >= 0;
        stereoFullFrame = System.Array.IndexOf(args, "--stereo-sbs") >= 0;
        int captureArg = System.Array.IndexOf(args, "--stereo-capture");
        if (stereoPreview && captureArg >= 0 && captureArg + 1 < args.Length) stereoCapture = args[captureArg + 1];
        int everyArg = System.Array.IndexOf(args, "--stereo-capture-every");
        if (everyArg >= 0 && everyArg + 1 < args.Length && int.TryParse(args[everyArg + 1], out var every) && every > 0) stereoEvery = every;
        // `--no-stereo` (test): the headset shows one flat frame to both eyes.
        if ((Vr != null || stereoPreview) && System.Array.IndexOf(args, "--no-stereo") < 0)
        {
            Render.StereoEyes.Enabled = true;
            GameViewport.CanvasCullMask &= ~Render.StereoEyes.RightLayer;
            RightEye = new SubViewport { Name = "MobileGameRight", World2D = GameViewport.World2D, Disable3D = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always, CanvasCullMask = ~Render.StereoEyes.LeftLayer };
            AddChild(RightEye);
        }
        if (stereoPreview && System.Array.IndexOf(args, "--look-preview") >= 0)
        {
            lookPreview = new SubViewport { World3D = GameViewport.FindWorld3D(), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            lookCamera = new Camera3D { Fov = 90, Current = true };
            lookPreview.AddChild(lookCamera); AddChild(lookPreview);
            lookOutput.Texture = lookPreview.GetTexture(); AddChild(lookOutput);
        }
        output.Texture = GameViewport.GetTexture(); AddChild(output);
        if (stereoPreview) { rightOutput.Texture = RightEye.GetTexture(); AddChild(rightOutput); }
        if (Vr != null) { output.Visible = false; AddChild(Vr); Vr.Present(GameViewport, RightEye); }
        var layer = new CanvasLayer { Layer = 126 }; AddChild(layer); layer.AddChild(Controls);
        ReInput.SetTouchGamepad(Controls.Gamepad);
        UpdateLayout();
    }

    public static Rect2 FitGame(Rect2 safe, bool touch)
    {
        if (!touch) return safe;
        float height = Mathf.Min(safe.Size.Y, safe.Size.X * .75f);
        // Narrow/portrait displays need a control shelf beneath the 4:3 picture.
        if ((safe.Size.X - height * 4 / 3) * .5f < safe.Size.Y * 70 / 720)
            height = Mathf.Min(safe.Size.Y * .64f, safe.Size.X * .75f);
        var size = new Vector2(height * 4 / 3, height);
        return new Rect2(new Vector2(safe.Position.X + (safe.Size.X - size.X) * .5f,
            safe.Position.Y + (safe.Size.Y - size.Y) * (safe.Size.X >= safe.Size.Y * 1.55f ? .5f : 0)), size);
    }

    public void UpdateLayout()
    {
        bool touch = ReInput.PhysicalJoystickCount == 0;
        ReInput.EnableTouchGamepad(touch);
        var size = Vr != null ? (Vector2)QuestScreen.FrameSize : GetViewport().GetVisibleRect().Size;
        // Cutout insets can arrive after the first layout without a resize: look again about once a second.
        bool insetsMoved = false;
        if (Android && Vr == null && ++safeAreaCheck >= 60)
        {
            safeAreaCheck = 0;
            var physicalSafe = DisplayServer.GetDisplaySafeArea();
            insetsMoved = physicalSafe != lastPhysicalSafe; lastPhysicalSafe = physicalSafe;
        }
        if (measured && size == lastSize && touch == lastTouch && !insetsMoved) return;
        measured = true; lastSize = size; lastTouch = touch;
        Controls.ReleaseAll();
        Controls.Visible = touch;
        var safe = new Rect2(Vector2.Zero, size);
        if (OS.HasFeature("android") && Vr == null)
        {
            var physical = DisplayServer.GetDisplaySafeArea();
            lastPhysicalSafe = physical;
            var window = DisplayServer.WindowGetSize();
            if (window.X > 0 && window.Y > 0 && physical.Size.X > 0 && physical.Size.Y > 0)
            {
                var scale = size / (Vector2)window;
                safe = safe.Intersection(new Rect2((Vector2)physical.Position * scale, (Vector2)physical.Size * scale));
            }
        }
        GameRect = touch ? FitGame(safe, true) : new Rect2(Vector2.Zero, size);
        GameViewport.Size = new Vector2I(Mathf.Max(1, Mathf.RoundToInt(GameRect.Size.X)), Mathf.Max(1, Mathf.RoundToInt(GameRect.Size.Y)));
        output.Position = GameRect.Position; output.Size = GameRect.Size;
        if (RightEye != null) RightEye.Size = GameViewport.Size;
        if (stereoPreview && stereoFullFrame)
        {
            // Half side-by-side 3D video: each eye squeezed into half the window.
            Controls.Visible = false;
            output.Position = Vector2.Zero; output.Size = rightOutput.Size = new Vector2(size.X * .5f, size.Y);
            rightOutput.Position = new Vector2(size.X * .5f, 0);
        }
        else if (stereoPreview)
        {
            // Side by side, left eye on the left (parallel viewing).
            output.Size = rightOutput.Size = GameRect.Size * .5f;
            output.Position = GameRect.Position + new Vector2(0, GameRect.Size.Y * .25f);
            rightOutput.Position = output.Position + new Vector2(GameRect.Size.X * .5f, 0);
        }
        Platform.AspectSettings.SetTouchMode(touch);
        if (touch) Controls.Layout(safe, GameRect);
        Controls.AdvanceFade(0);
        if (System.Array.IndexOf(LaunchArgs.Get(), "--trace-scenes") >= 0)
            GD.Print($"[mobile-layout] touch={touch} root={size} safe={safe} game={GameRect} viewport={GameViewport.Size} aspect={Platform.AspectSettings.Override}");
    }

    public override void _Process(double delta)
    {
        long profileStart = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
        UpdateLayout(); Controls.AdvanceFade(delta);
        if (profileStart != 0) UnityEngine.FrameProfile.Section("node.MobilePresentation", profileStart);
        if (lookPreview != null) UpdateLookPreview(delta);
        // Opt-in preview evidence: both eye frames every 120 frames (`--stereo-capture-every N`).
        if (stereoCapture != null && ++stereoFrame % stereoEvery == 0)
        {
            DirAccess.MakeDirRecursiveAbsolute(stereoCapture);
            KatamariReroll.Host.Render.ViewportImage.Read(GameViewport).SavePng($"{stereoCapture}/left-{stereoFrame:00000}.png");
            KatamariReroll.Host.Render.ViewportImage.Read(RightEye).SavePng($"{stereoCapture}/right-{stereoFrame:00000}.png");
            if (lookOutput.Visible) KatamariReroll.Host.Render.ViewportImage.Read(lookPreview).SavePng($"{stereoCapture}/look-{stereoFrame:00000}.png");
        }
    }
    int previewBackFrames;
    static void PreviewBack(bool pressed)
    {
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        var key = input != null ? input.GetKeyboardMap(MyGame.InputStatus.KeyMap.B) : UnityEngine.KeyCode.Escape;
        var godotKey = key == UnityEngine.KeyCode.Escape ? Key.Escape
            : key >= UnityEngine.KeyCode.A && key <= UnityEngine.KeyCode.Z ? Key.A + (key - UnityEngine.KeyCode.A) : (Key)(int)key;
        using var e = new InputEventKey { Keycode = godotKey, Pressed = pressed };
        Godot.Input.ParseInputEvent(e);
    }
    void UpdateLookPreview(double delta)
    {
        bool immersive = Render.ImmersiveView.Update(delta, Transform3D.Identity, out var pose, out var fade);
        Render.StereoEyes.Immersive = immersive;
        // No HUD in the immersive view.
        lookOutput.Visible = immersive; output.Visible = rightOutput.Visible = !immersive;
        // The stick's Back: the keyboard's Back key here (the headset uses the pad's B).
        if (Render.ImmersiveView.BackRequested) { previewBackFrames = 3; PreviewBack(true); }
        else if (previewBackFrames > 0 && --previewBackFrames == 0) PreviewBack(false);
        lookOutput.Position = output.Position; lookOutput.Size = output.Size;
        lookPreview.Size = GameViewport.Size;
        output.Modulate = lookOutput.Modulate = new Color(1 - fade, 1 - fade, 1 - fade);
        if (!immersive) return;
        lookCamera.GlobalTransform = pose;
        lookCamera.Environment = Render.StereoEyes.MainEnvironment; lookCamera.CullMask = Render.StereoEyes.MainCullMask;
        lookCamera.Near = .05f; lookCamera.Far = Mathf.Max(Render.StereoEyes.MainFar, 100);
    }
    public override void _Notification(int what)
    {
        if (what == NotificationApplicationResumed) Render.ViewMerge.Redraw();
        if (what == NotificationApplicationFocusOut || what == NotificationApplicationPaused || what == NotificationWMWindowFocusOut)
            Controls.ReleaseAll();
    }
    public override void _ExitTree()
    {
        Controls.ReleaseAll(); ReInput.SetTouchGamepad(null);
        Platform.AspectSettings.Disable();
        Godot.Input.EmulateMouseFromTouch = previousMouseEmulation;
    }
}
