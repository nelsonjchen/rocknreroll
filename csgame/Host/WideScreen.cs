using System;
using System.Collections.Generic;
using Godot;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Wide screens (desktop, `AspectSettings.WidePreview`): the game fills windows from 4:3 to 32:9
/// instead of REROLL's 16:9 pillarbox. Gameplay widens (Hor+) and below 16:9 grows taller (Vert+);
/// REROLL's full-screen fills, dims and backdrops widen (WideFill); the HUD keeps its 16:9 box,
/// with corner items pinned to the screen edges.
///
/// Player windows are held to that range: a resize past it is cut down to the nearest
/// supported shape. Full screen on a display outside the range keeps the nearest supported
/// picture with bars. Every layout here is redone when the screen size changes.
public static class WideScreen
{
    public const float MinAspect = 4f / 3f, MaxAspect = 32f / 9f;

    static Window root;
    static Vector2I baseSize;
    static int lastWidth, lastHeight;
    /// Scenes whose CameraAspectFixed 16:9 box is lifted (they fill the screen).
    static readonly string[] fullFrameScenes = { "Select", "Title2", "UI_MainMenu", "UI_OujiStar", "UI_Star" };
    /// The title after its film (Title3) too, on a screen taller than 16:9: the planets' cameras are off until its logo
    /// has landed. Wider it keeps the box, because the letters of REROLL wait just right of it before they roll in.
    static bool FullFrame(string scene) => Array.IndexOf(fullFrameScenes, scene) >= 0
        || scene == "Title3" && U.Screen.width * 9 < U.Screen.height * 16;
    /// HUD and menu items moved toward a screen edge on shapes taller than 16:9 (offset re-applied on resize).
    static readonly List<(U.RectTransform t, float direction, float applied)> edgePins = new();
    /// Photo mode's black bars, and how high REROLL has them.
    static readonly List<(U.RectTransform bar, float height)> photoBars = new();
    /// How much of the edge offset the HUD's Prince keeps: all of it, until he falls at Game Over.
    static float princeAtEdge = 1;
    /// How far the judging King has sunk out of the picture, of 1.
    static float kingSunk;
    static U.Animator sinkingKing;
    const string KingHolder = "WideKing";

    public static void Install(Node host, Func<(int width, int height)> screen)
    {
        if (!AspectSettings.WidePreview) return;
        root = host.GetTree().Root;
        baseSize = root.ContentScaleSize;
        FitAspect();
        root.SizeChanged += () => { ClampWindow(); FitAspect(); };
        screenSize = screen;

        U.Object.Instantiated = clone =>
        {
            var go = clone as U.GameObject ?? (clone as U.Component)?.gameObject;
            if (go != null) WideFill.Apply(go.GetComponentsInChildren<U.UI.Graphic>(true), "instantiated");
        };
        U.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
        {
            foreach (var go in scene.GetRootGameObjects())
            {
                var graphics = go.GetComponentsInChildren<U.UI.Graphic>(true);
                WideFill.Apply(graphics, scene.name);
                WideGround.Find(graphics);
                WidePage.Find(graphics, scene.name);
                if (scene.name is "UI_MainMenu" or "Title3") WideFill.MirrorSprites(go.GetComponentsInChildren<U.SpriteRenderer>(true), "back", scene.name);
                WideFill.MirrorBackPlanes(go.GetComponentsInChildren<U.MeshRenderer>(true), scene.name);
            }
            // Objects a scene moves to DontDestroyOnLoad while it wakes (REROLL's Obi mask canvas) are no longer
            // among its roots: catch them now, not at the next runtime pass up to 30 frames later.
            WideFill.Apply(U.Object.FindObjectsOfType<U.UI.Graphic>(), "loaded");
            FindEdgePins(scene);
            WideCredits.Find(scene);
            if (FullFrame(scene.name)) LiftFixedAspect(scene, hideMasks: scene.name != "Title3");
            WideFill.FindCornerPins(scene);
        };
        WideArt.Install();
        U.PlayerLoop.BeforeLateUpdate += WideFill.FixVsMask;
        U.PlayerLoop.BeforeLateUpdate += WideFill.PinCorners;
        U.PlayerLoop.BeforeLateUpdate += WideGround.Follow;
        U.PlayerLoop.BeforeLateUpdate += WideCredits.Follow;
        U.PlayerLoop.BeforeLateUpdate += SinkKing;
    }

    /// InputTouch.GetMousePositionScal: units a pixel of the screen spans in the centred 16:9 box the menus are
    /// laid out in. REROLL stretched the whole screen to the box, which only fits a 16:9 screen.
    public static float BoxScale(float width, float height) => Math.Max(width / U.Screen.width, height / U.Screen.height);

    static Func<(int width, int height)> screenSize;

    /// Each frame, before the game's frame: side bars follow their owners, new runtime UI widens, and
    /// a changed screen size lays everything out again.
    public static void Process()
    {
        if (!AspectSettings.WidePreview || screenSize == null) return;
        var (width, height) = screenSize();
        if (width != lastWidth || height != lastHeight)
        {
            bool first = lastWidth == 0;
            lastWidth = width; lastHeight = height;
            if (!first) Relayout();
        }
        WideFill.Update();
        if (Engine.GetProcessFrames() % 30 == 0) WideFill.Apply(U.Object.FindObjectsOfType<U.UI.Graphic>(), "runtime");
    }

    /// The same for one picture of a game that is stopped, whose own frames don't come (UnityHost.WindowChanged):
    /// with what REROLL's SetCanvasScaler does in its Update, and the hooks above that follow the canvases.
    public static void ProcessStill()
    {
        Process();
        foreach (var page in U.Object.FindObjectsOfType<SetCanvasScaler>())
            if (page.GetComponentInChildren<U.UI.CanvasScaler>() is { } scaler) scaler.matchWidthOrHeight = 1.7777778f < (float)U.Screen.width / U.Screen.height ? 1 : 0;
        if (!AspectSettings.WidePreview || screenSize == null) return;
        Render.NativeCanvas.PrepareRoots(lastWidth, lastHeight); // the hooks read their size
        WideFill.FixVsMask();
        WideFill.PinCorners();
        WideGround.Follow();
        WideCredits.Follow();
    }

    /// The root stretches to the window's shape inside the supported range; outside it (full screen on an
    /// unusual display, or a test window) the nearest supported shape shows with bars. Exclusive full screen
    /// stretches from the resolution the player chose, not the 1280x720 base.
    static void FitAspect()
    {
        var window = root.Size;
        if (window.X <= 0 || window.Y <= 0) return;
        float aspect = (float)window.X / window.Y;
        var baseSize = WindowService.ExclusiveResolution ?? WideScreen.baseSize;
        if (aspect < MinAspect)
        {
            root.ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
            root.ContentScaleSize = new Vector2I(baseSize.X, Mathf.RoundToInt(baseSize.X / MinAspect));
        }
        else if (aspect > MaxAspect)
        {
            root.ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
            root.ContentScaleSize = new Vector2I(Mathf.RoundToInt(baseSize.Y * MaxAspect), baseSize.Y);
        }
        else
        {
            root.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
            root.ContentScaleSize = baseSize;
        }
    }

    static readonly bool Trace = System.Environment.GetEnvironmentVariable("KATAMARI_TEST_WINDOW_CLAMP") == "1";
    static bool clamping;
    /// A player's window (not full screen, not a test window) stays between 4:3 and 32:9.
    static void ClampWindow()
    {
        if (clamping || DisplayServer.GetName() == "headless") return;
        // Test windows keep their exact size unless a test asks for the player clamp.
        if (!WindowService.AllowFullscreen && System.Environment.GetEnvironmentVariable("KATAMARI_TEST_WINDOW_CLAMP") != "1") return;
        if (DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Windowed) return;
        var size = DisplayServer.WindowGetSize();
        if (Trace) GD.Print($"[wide] clamp check {size} mode {DisplayServer.WindowGetMode()}");
        if (size.X <= 0 || size.Y <= 0) return;
        var clamped = Held(size);
        if (clamped == size) return;
        GD.Print($"[wide] window {size.X}x{size.Y} held to {clamped.X}x{clamped.Y}");
        clamping = true;
        try { DisplayServer.WindowSetSize(clamped); }
        finally { clamping = false; }
    }

    /// The nearest supported shape inside a window of this size: less height, or less width. It never grows, since
    /// a window tiled to half the screen has the edge or another window beside it.
    internal static Vector2I Held(Vector2I size)
    {
        float aspect = (float)size.X / size.Y;
        float target = Math.Clamp(aspect, MinAspect, MaxAspect);
        if (Math.Abs(target - aspect) < 0.002f) return size;
        return aspect < target ? new Vector2I(size.X, Mathf.RoundToInt(size.X / target)) : new Vector2I(Mathf.RoundToInt(size.Y * target), size.Y);
    }

    static void Relayout()
    {
        GD.Print($"[wide] screen {lastWidth}x{lastHeight}: laying out again");
        // CameraAspectFixed boxes (title, pause) and the main render target follow the new shape.
        foreach (var fixedAspect in U.Object.FindObjectsOfType<CameraAspectFixed>())
            if (FullFrame(fixedAspect.gameObject.scene.name)) { fixedAspect.AspectX = lastWidth; fixedAspect.AspectY = lastHeight; }
            else if (fixedAspect.gameObject.scene.name == "Title3") { fixedAspect.AspectX = 16; fixedAspect.AspectY = 9; }
        AspectSettings.NotifyResized();
        for (int i = 0; i < U.SceneManagement.SceneManager.sceneCount; i++)
        {
            var scene = U.SceneManagement.SceneManager.GetSceneAt(i);
            if (FullFrame(scene.name)) LiftFixedAspect(scene, hideMasks: false);
        }
        ApplyEdgePins();
        HideFlownKing();
        WideFill.Relayout();
        WideGround.Fit();
        WidePage.Fit();
        WideCredits.Fit();
        WideConstellation.Fit();
        if (Trace)
            foreach (var cam in U.Object.FindObjectsOfType<U.Camera>())
                GD.Print($"[wide] camera {cam.gameObject.scene.name}/{cam.name} rect {cam.rect} target {cam.targetTexture?.name} box {(cam.GetComponent<CameraAspectFixed>() is { } f ? $"{f.AspectX}x{f.AspectY}" : "-")}");
    }

    /// A CameraAspectFixed waking in a full-frame scene takes the screen's shape (REROLL's Awake would box it
    /// to 16:9; cameras active at scene load are lifted by LiftFixedAspect, later ones here).
    public static void LiftIfFullFrame(CameraAspectFixed fixedAspect)
    {
        if (!AspectSettings.WidePreview || !FullFrame(fixedAspect.gameObject.scene.name)) return;
        fixedAspect.AspectX = U.Screen.width; fixedAspect.AspectY = U.Screen.height;
        if (Trace) GD.Print($"[wide] camera {fixedAspect.gameObject.scene.name}/{fixedAspect.name} lifted on wake");
    }

    /// Full-frame scenes drop REROLL's 16:9 CameraAspectFixed box; Unity's vertical FOV makes them Hor+.
    static void LiftFixedAspect(U.SceneManagement.Scene scene, bool hideMasks)
    {
        foreach (var fixedAspect in U.Object.FindObjectsOfType<CameraAspectFixed>())
        {
            if (fixedAspect.gameObject.scene != scene) continue;
            fixedAspect.AspectX = U.Screen.width; fixedAspect.AspectY = U.Screen.height;
            var cam = fixedAspect.GetComponent<U.Camera>();
            if (cam) cam.rect = new U.Rect(0, 0, 1, 1);
        }
        if (!hideMasks) return;
        // The black masks these scenes put beside their 16:9 box.
        foreach (var g in U.Object.FindObjectsOfType<U.UI.RawImage>())
            if (g.gameObject.scene == scene && g.texture == null && g.color == U.Color.black && g.transform.parent?.name == "Canvas" && g.gameObject.name.StartsWith("RawImage"))
                g.enabled = false;
    }

    /// A camera that keeps the 16:9 picture's width at its own shape (Vert+), gaining or losing height, where Unity
    /// keeps the height. NativeRenderHost draws it so, and Camera.projectionMatrix follows (screen points, rays).
    internal static bool KeepsWidth(U.Camera camera)
    {
        if (!AspectSettings.WidePreview || camera.orthographic) return false;
        // The constellation sky (UI_Star) is geometry framed for 16:9 behind letterbox bars: it keeps its 16:9
        // horizontal view at every shape, so wide screens crop top and bottom instead of showing black sides.
        if (camera.name is "Camera001" or "Camera_endingMode" && camera.gameObject.scene.name == "UI_Star") return true;
        // The game's own picture, known by its name: it has the window's pixels (MobileRenderLayout), so its size says
        // nothing, and rounded to them it may miss 16:9 by a pixel. The screen's shape decides.
        // A 2-player game keeps REROLL's angle to its end, when the winner's half grows over the whole picture.
        var target = camera.targetTexture;
        if (target != null)
            return target.name == "GameMainTexture0" && camera.rect is { width: 1, height: 1 }
                && U.Screen.width * 9 < U.Screen.height * 16 && !TwoPlayers();
        // Every other target is left alone: item pictures, the photo, and the pictures that show a canvas (RenderUI,
        // MainScreen, WorkTexture), whose cameras size their canvas planes from REROLL's own angle.
        // Straight to the screen: cameras whose 16:9 CameraAspectFixed box is lifted (the Home Planet), so that the
        // planets stay in frame.
        return camera.pixelWidth * 9 < camera.pixelHeight * 16 && camera.GetComponent<CameraAspectFixed>() != null;
    }

    // While the game quits, Instance is null although IsGenerated() says yes, and pictures are still drawn.
    static bool TwoPlayers() => SingletonMonoBehaviour<GlobalWork>.IsGenerated()
        && SingletonMonoBehaviour<GlobalWork>.Instance is { u8GameInfoMode: DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS };

    /// The vertical angle a camera shows. REROLL's own number (Camera.fieldOfView) is left as its scripts set it.
    internal static float VerticalFov(U.Camera camera)
    {
        float fov = camera.fieldOfView;
        if (!KeepsWidth(camera)) return fov;
        int width = camera.pixelWidth, height = camera.pixelHeight;
        if (width <= 0 || height <= 0 || width * 9 == height * 16) return fov; // 16:9: to the last bit
        return 2 * MathF.Atan(MathF.Tan(fov * .5f * MathF.PI / 180) * (16f / 9) * height / width) * 180 / MathF.PI;
    }

    /// The item-get dotted line's far end. REROLL maps the game camera's point into a 16:9 box fitted to the
    /// screen (HUDManager's 16:9 branch) and scales the line's length by the HUD camera's width over that box's
    /// width (`lineBoxWidth`). Wide screens draw the game view and the HUD camera over the whole screen, so the
    /// point is where the prop is drawn and the box is the screen (length scale 1, as at 16:9). No change without
    /// the wide preview.
    public static void ItemLinePoint(U.Camera game, U.Vector3 world, ref U.Vector2 screenPoint, ref float lineBoxWidth)
    {
        if (!AspectSettings.WidePreview || game == null) return;
        var viewport = game.WorldToViewportPoint(world);
        screenPoint = new U.Vector2(viewport.x * U.Screen.width, viewport.y * U.Screen.height);
        lineBoxWidth = U.Screen.width;
    }

    /// Extra height above and below the 16:9 HUD box, in canvas units: REROLL's HUD canvases are fixed
    /// 1920x1440 rects laid out for the 1920x1080 box fitted inside the screen.
    internal static float ExtraHeight() => Math.Max(540f, 960f * U.Screen.height / U.Screen.width) - 540f;

    static void FindEdgePins(U.SceneManagement.Scene scene)
    {
        if (scene.name == "UI_Star") PinStarGround(scene);
        if (scene.name == "Result2") PinSinkingKing(scene);
        bool hud = scene.name == "UI_HUD", collection = scene.name.StartsWith("UI_Collection_"), moon = scene.name == "UI_Moon",
            photo = scene.name == "UI_Camera", versus = scene.name == "UI_HUD_vs";
        if (!hud && !versus && !collection && !moon && !photo) return;
        if (hud) princeAtEdge = 1;
        foreach (var go in scene.GetRootGameObjects())
            foreach (var t in go.GetComponentsInChildren<U.RectTransform>(true))
            {
                float direction;
                if (hud)
                {
                    // Corner items (size meter, timer, item-get picture and its dotted line, Prince/Earth) move toward their edge.
                    if (t.parent == null || t.parent.parent != null) continue;
                    direction = (t.parent.name + "/" + t.name) switch
                    {
                        "Canvas/Katamari" or "Canvas/GameTimer" => 1,
                        "Canvas/CollectedProp" or "Canvas/line" or "CanvasTop/Prince" => -1,
                        _ => 0,
                    };
                }
                // VS: both size flowers and the timer at the top, each player's Prince and its wedge at the bottom.
                else if (versus)
                    direction = (t.parent?.name + "/" + t.name) switch
                    {
                        "Canvas/KatamariScale" or "Canvas/GameTimer" => 1,
                        "Prince/PrinceCanvas3D_1P" or "Prince/PrinceCanvas3D_2P" => -1,
                        _ => 0,
                    };
                // The Moon menu's moon (with the family hanging from it) is cut flat at the 16:9 top edge.
                else if (moon) direction = t.name == "Image_moon" ? 1 : 0;
                // Photo mode (UI_Camera, opened from look-up with the camera equipped): its black bars and what sits in
                // them (the photo slots and their thumbnail at the top, the prompts at the bottom) keep to the screen edges.
                else if (photo)
                {
                    if (t.parent?.name != "Canvas" || t.parent.parent?.name != "CameraObject") continue;
                    direction = t.name switch { "BG_Black" or "PhotoGuide" or "PhotoSmall" => 1, "BG_Black2" or "Guide" => -1, _ => 0 };
                    if (t.name is "BG_Black" or "BG_Black2") photoBars.Add((t, t.sizeDelta.y));
                }
                // Collection screens: the bottom guide bar and top page counter pin to the screen edges, unless something stands on the bar.
                // With the objects' bar go the Prince on it and the << and >> to click, which are a canvas of their own over the bar's.
                else if (t.name == "page_window") direction = 1;
                else direction = !WidePage.GroundStays(scene.name) && (t.name is "guide_bar" or "Guide" or "prince"
                    || t.parent?.name == "Canvas_Button" && t.name is ("Button_L1" or "Button_R1" or "Text_L1<<" or "Text_R1>>")) ? -1 : 0;
                if (direction != 0) edgePins.Add((t, direction, 0));
            }
        ApplyEdgePins();
    }

    /// The ground under the constellations, with the Prince on it, sinks out of the 16:9 box as the sky tilts, and
    /// REROLL's letterbox hides it there. It keeps to the screen's lower edge instead. StarSky writes the ground's own
    /// place, so what is pinned is a holder put around it.
    static void PinStarGround(U.SceneManagement.Scene scene)
    {
        foreach (var go in scene.GetRootGameObjects())
            foreach (var t in go.GetComponentsInChildren<U.RectTransform>(true))
            {
                if (t.name != "Image_backGround" || t.Find("RawImage_ouji") == null) continue;
                PinHolder(t, "WideStarGround");
                return;
            }
    }

    /// What REROLL moves itself is pinned to the lower edge by a holder put around it.
    static void PinHolder(U.RectTransform t, string name)
    {
        var holder = (U.RectTransform)new U.GameObject(name, true) { layer = t.gameObject.layer }.transform;
        holder.SetParent(t.parent, false);
        holder.SetSiblingIndex(t.GetSiblingIndex());
        holder.sizeDelta = U.Vector2.zero;
        t.SetParent(holder, false);
        edgePins.Add((holder, -1, 0));
        ApplyEdgePins();
    }

    /// After a judgement the King sinks out of the 16:9 box, with the Earth and the Prince, and stops just below it. He
    /// floats up and down until then: from the top of that his crown stood on a 4:3 screen for the rest of the page.
    /// So he sinks by the taller screen's extra height more, at the same pace (SinkKing).
    static void PinSinkingKing(U.SceneManagement.Scene scene)
    {
        kingSunk = 0;
        foreach (var go in scene.GetRootGameObjects())
            foreach (var t in go.GetComponentsInChildren<U.RectTransform>(true))
                if (t.name == "GO_kingRankingOuji") { PinHolder(t, KingHolder); sinkingKing = t.GetComponent<U.Animator>(); return; }
    }

    /// Each drawn frame of the King's way down, after the animators: ResultController's own steps are 30 a second, and he
    /// would go by fits and starts. His clip is off until he sinks.
    static void SinkKing()
    {
        if (sinkingKing == null || !sinkingKing.isActiveAndEnabled) return;
        float played = Math.Clamp(sinkingKing.GetCurrentAnimatorStateInfo(0).normalizedTime, 0, 1);
        float sunk = played * played * (3 - 2 * played); // as the clip starts and stops
        if (sunk == kingSunk) return;
        kingSunk = sunk;
        ApplyEdgePins();
    }

    /// HUDManager, each step of the fallen Prince's 120-step drop at Game Over: he lands on the Earth, which stays
    /// where it is in the 16:9 box, so he leaves the screen's edge on the way.
    public static void PrinceFalls(int step)
    {
        float left = 1 - Math.Clamp(step / 120f, 0, 1);
        if (left == princeAtEdge) return;
        princeAtEdge = left;
        ApplyEdgePins();
    }

    /// The King has flown across the judgement, or Game Over's or a broken off mission's stardust. REROLL leaves his
    /// picture standing where the flight ends: just outside the 16:9 box, but still on a taller screen.
    public static void KingHasFlown(U.Animator king)
    {
        if (!AspectSettings.WidePreview) return;
        flownKing = king.GetComponent<U.UI.Image>();
        HideFlownKing();
    }

    /// His picture once he has flown, until its page closes.
    static U.UI.Image flownKing;
    static void HideFlownKing() { if (flownKing != null) flownKing.enabled = ExtraHeight() <= 0; }

    static void ApplyEdgePins()
    {
        float extra = ExtraHeight();
        for (int i = edgePins.Count - 1; i >= 0; i--)
        {
            var (t, direction, applied) = edgePins[i];
            if (t == null) { edgePins.RemoveAt(i); continue; }
            float offset = direction * extra * (t.name switch { "Prince" => princeAtEdge, KingHolder => kingSunk, _ => 1 });
            if (offset == applied) continue;
            t.anchoredPosition += new U.Vector2(0, offset - applied);
            edgePins[i] = (t, direction, offset);
        }
        // The photo is the 16:9 picture on every screen. The bars hang from the screen's edges; on
        // a screen so tall that they would leave open what the photo does not have (4:3), they grow to its edge.
        photoBars.RemoveAll(p => p.bar == null);
        foreach (var (bar, height) in photoBars)
        {
            float grown = Math.Max(height, extra) - bar.sizeDelta.y;
            if (grown == 0) continue;
            bar.sizeDelta += new U.Vector2(0, grown);
            // What hangs on a bar's middle, the disc behind the clock, stays at the screen's edge.
            foreach (U.Transform part in bar)
                if (part is U.RectTransform { anchorMin.y: .5f, anchorMax.y: .5f } child) child.anchoredPosition += new U.Vector2(0, (bar.pivot.y - .5f) * grown);
        }
    }
}
