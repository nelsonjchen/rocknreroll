using System;
using System.Collections;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: a script's screen point (Camera.WorldToScreenPoint) is where the camera draws that
/// point, and a ray through it (Camera.ScreenPointToRay) goes back to it, on every shape of screen.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/screen_point_contract.tscn
/// The game's own picture (GameMainTexture0) has the window's pixels, so it is drawn at several sizes on each screen
/// (Platform/MobileRenderLayout): what it shows may not depend on that.
/// screen_point_original_contract.tscn is the same with wide screens off, as in Original REROLL: the setting is read
/// once a run, so each scene sets its own. What is drawn is asked of Godot's own camera.
public partial class ScreenPointContract : Node
{
    static readonly U.Vector3[] places = { new(0, 0, 10), new(1.5f, .8f, 10), new(-1.5f, -.8f, 10), new(-3, 1.6f, 20), new(.4f, -.3f, 2) };
    /// "Fill wide and tall windows", whatever KATAMARI_WIDE_PREVIEW says.
    [Export] public bool FillWide = true;
    NativeRenderHost renderer;
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    static U.Camera Eye(string name, float fov)
    {
        var camera = new U.GameObject(name).AddComponent<U.Camera>();
        camera.fieldOfView = fov;
        camera.transform.position = new U.Vector3(3, -2, 5);
        camera.transform.rotation = U.Quaternion.Euler(10, 30, 5);
        return camera;
    }

    Camera3D Drawn(U.Camera camera)
    {
        var views = (IDictionary)typeof(NativeRenderHost).GetField("views", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(renderer);
        var view = views[camera];
        // The view of a camera with nothing to draw, as these have, may be kept tiny (ViewMerge).
        ((SubViewport)view.GetType().GetField("Viewport").GetValue(view)).Size = new Vector2I(camera.pixelWidth, camera.pixelHeight);
        return (Camera3D)view.GetType().GetField("Camera").GetValue(view);
    }

    public override async void _Ready()
    {
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_WIDE_PREVIEW", FillWide ? "1" : "0"); // before AspectSettings is first used
            bool wide = AspectSettings.WidePreview;
            Check(wide == FillWide, $"wide screens are {(FillWide ? "on" : "off")}");
            var host = new RenderTextureContractHost(); AddChild(host);
            renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
            // Until Host/WideScreen lets the game fill its window, the project keeps 16:9 in every window, with bars.
            GetTree().Root.Size = new Vector2I(1280, 960);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(U.Screen.width == 1280 && U.Screen.height == 720, "the project's own stretch keeps 16:9");
            GetTree().Root.ContentScaleMode = Window.ContentScaleModeEnum.Disabled;

            var state = new U.GameObject("the game's state"); state.SetActive(false);
            var work = state.AddComponent<GlobalWork>();
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, work);

            var game = Eye("the game's camera", 40);
            var part = Eye("one player's half", 40); part.rect = new U.Rect(0, 0, .5f, 1);
            var small = Eye("a picture in the interface", 30); small.targetTexture = new U.RenderTexture(300, 400, 24);
            var plain = Eye("a camera on the screen", 36);
            var planet = Eye("the Home Planet", 30); planet.gameObject.AddComponent<CameraAspectFixed>();
            var flat = Eye("a flat camera", 30); flat.orthographic = true; flat.orthographicSize = 4;
            var skyScene = U.SceneManagement.SceneManager.CreateScene("UI_Star");
            var stars = Eye("Camera001", 24); U.SceneManagement.SceneManager.MoveGameObjectToScene(stars.gameObject, skyScene);
            var cameras = new[] { game, part, small, plain, planet, flat, stars };

            // The interface's own pictures, which Host/WideFill makes the screen's shape, 1920 wide: as large as the screen
            // of exclusive full screen at 1920x1080 on a taller monitor. They show a canvas, so they keep REROLL's angle.
            string[] pictureNames = { "RenderUI", "MainScreen", "WorkTexture" };
            var pictures = Array.ConvertAll(pictureNames, name => Eye("the camera of " + name, 60));

            foreach (var (width, height) in new[] { (1280, 720), (1280, 800), (1280, 853), (1280, 960), (1680, 720), (2560, 720), (1920, 1200), (1920, 1280), (1920, 1440) })
            {
                GetTree().Root.Size = new Vector2I(width, height);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(U.Screen.width == width && U.Screen.height == height, $"the screen is {width}x{height}");
                bool tall = wide && width * 9 < height * 16;
                game.targetTexture = part.targetTexture = new U.RenderTexture(width, height, 24) { name = "GameMainTexture0" };
                planet.rect = new U.Rect(0, 0, 1, 1); // Host/WideScreen lifts its 16:9 box
                for (int i = 0; i < pictures.Length; i++)
                    pictures[i].targetTexture = new U.RenderTexture(1920, Math.Max(1080, (int)Math.Round(1920.0 * height / width)), 24) { name = pictureNames[i] };
                renderer.Flush();
                foreach (var picture in pictures)
                    Check(!WideScreen.KeepsWidth(picture) && WideScreen.VerticalFov(picture) == 60 && Math.Abs(Drawn(picture).Fov - 60) < .001f && Drawn(picture).KeepAspect == Camera3D.KeepAspectEnum.Height,
                        $"{width}x{height} {picture.name}: its canvas fills the picture ({Drawn(picture).Fov:0.00} degrees, {Drawn(picture).KeepAspect})");
                Pictures(1);
                // Scales of a player's window: a 1446, 1728 or 1920 wide one, a Retina one. REROLL's plain angle shows the same height at every size.
                foreach (float scale in new[] { 1.13f, 1.35f, 1.5f, 2f })
                {
                    game.targetTexture = part.targetTexture = new U.RenderTexture((int)MathF.Round(width * scale), (int)MathF.Round(height * scale), 24) { name = "GameMainTexture0" };
                    renderer.Flush();
                    Pictures(scale);
                }
                void Pictures(float scale)
                {
                    Check(WideScreen.KeepsWidth(game) == tall && Drawn(game).KeepAspect == (tall ? Camera3D.KeepAspectEnum.Width : Camera3D.KeepAspectEnum.Height),
                        $"{width}x{height} at {scale}x: the game's own picture {(tall ? "keeps its width" : "is REROLL's")} ({Drawn(game).KeepAspect})");
                    if (tall)
                    {
                        // The horizontal half angle of REROLL's 16:9 picture, from what Godot draws.
                        float side = MathF.Tan(Mathf.DegToRad(Drawn(game).Fov) / 2), wanted = MathF.Tan(40 * MathF.PI / 360) * 16 / 9;
                        Check(MathF.Abs(side - wanted) < .0001f, $"{width}x{height} at {scale}x: it shows as much to the sides as at 16:9 ({side:0.0000}, {wanted:0.0000})");
                    }
                    Check(!WideScreen.KeepsWidth(part) && Drawn(part).KeepAspect == Camera3D.KeepAspectEnum.Height, $"{width}x{height} at {scale}x: one player's half is REROLL's");
                    // The end of a 2-player game: the winner's half has grown over the whole picture, and must not jump then.
                    work.u8GameInfoMode = GAMEINFO_MODE.GAMEINFO_MODE_VS;
                    Check(!WideScreen.KeepsWidth(game), $"{width}x{height} at {scale}x: a 2-player winner's whole picture stays as the half was");
                    work.u8GameInfoMode = GAMEINFO_MODE.GAMEINFO_MODE_1P;
                }
                foreach (var camera in cameras)
                {
                    var drawn = Drawn(camera);
                    var size = drawn.GetViewport().GetVisibleRect().Size;
                    float off = 0, miss = 0;
                    foreach (var place in places)
                    {
                        var world = camera.transform.position + camera.transform.rotation * place;
                        var at = drawn.UnprojectPosition(new Vector3(world.x, world.y, -world.z));
                        var box = camera.pixelRect;
                        var seen = new U.Vector2(box.x + at.X / size.X * box.width, box.y + (1 - at.Y / size.Y) * box.height);
                        off = Math.Max(off, ((U.Vector2)camera.WorldToScreenPoint(world) - seen).magnitude);
                        var ray = camera.ScreenPointToRay(seen);
                        miss = Math.Max(miss, U.Vector3.Cross(ray.direction.normalized, world - ray.origin).magnitude);
                    }
                    Check(off < .05f && miss < .005f, $"{width}x{height} {camera.name}: {off:0.00} pixels off, its ray {miss:0.000} m beside");
                    // At 16:9, and with the setting off, nothing about REROLL's projection changes, to the last bit.
                    if ((!wide || width * 9 == height * 16) && !camera.orthographic)
                        Check(camera.projectionMatrix.Equals(U.Matrix4x4.Perspective(camera.fieldOfView, camera.aspect, camera.nearClipPlane, camera.farClipPlane)), $"{width}x{height} {camera.name}: REROLL's own projection");
                }
            }
            // While the game quits, its singletons give nothing any more, and the last pictures are still drawn.
            var quitting = typeof(SingletonMonoBehaviour<GlobalWork>).GetField("applicationIsQuitting", BindingFlags.Static | BindingFlags.NonPublic);
            GetTree().Root.Size = new Vector2I(1280, 960);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            quitting.SetValue(null, true);
            try { Check(WideScreen.KeepsWidth(game) == wide, "1280x960, the game is quitting: its picture stays as it was"); }
            catch (NullReferenceException) { Check(false, "1280x960, the game is quitting: its picture stays as it was (no GlobalWork)"); }
            finally { quitting.SetValue(null, false); }
            if (failures == 0) GD.Print($"screen-point-contract: PASS {checks} (wide {wide})");
            else GD.PrintErr($"screen-point-contract: FAIL {failures} of {checks} (wide {wide})");
        }
        catch (Exception e) { failures++; GD.PrintErr("screen-point-contract: FAIL " + e); }
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
