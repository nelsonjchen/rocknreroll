#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Prince's camera on screens taller than 16:9: what is seen between its two black bars is in the photo, which is
/// 16:9 on every screen and has the edge smoothing of that view, and the black disc behind the clock stays with the
/// clock. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/photo_frame_contract.tscn -- --start-mission 1 --start-mission-direct
/// In a window, KATAMARI_SHOTS=folder also saves the screen.
public partial class PhotoFrameContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static bool Headless => DisplayServer.GetName() == "headless";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); pad.EndFrame(); } }

    /// An edge of a bar on the screen, 0 to 1 from below.
    static float Edge(U.RectTransform bar, bool top)
    {
        var canvas = bar.GetComponentInParent<U.Canvas>().rootCanvas;
        var corners = new U.Vector3[4];
        bar.GetWorldCorners(corners);
        var ys = corners.Select(c => U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, c).y / U.Screen.height);
        return top ? ys.Max() : ys.Min();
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
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; !(Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY); i++)
            {
                if (clock.Elapsed.TotalSeconds > 120) throw new Exception("never in play");
                pad.SetButton(JoyButton.A, i % 30 < 4);
                await Frames(1);
            }
            pad.SetButton(JoyButton.A, false);
            await Frames(60);

            var page = SceneManager.GetSceneByName("UI_Camera").GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<OujiCameraController>(true)).First();
            Work.u8Sw1stPhoto = 1; // the King has explained it
            page.Show();
            ((U.GameObject)typeof(OujiCameraController).GetField("_go_parent", Any).GetValue(page)).SetActive(true);
            page.enabled = false; // it would close: the Prince does not look up here
            var shooter = (CameraShooter)typeof(OujiCameraController).GetField("cameraShooter", Any).GetValue(page);
            var photo = (U.Camera)typeof(CameraShooter).GetField("_camera", Any).GetValue(shooter);
            var game = (U.Camera)typeof(CameraShooter).GetField("_camera_target", Any).GetValue(shooter);
            U.RectTransform Bar(string name) => page.gameObject.scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<U.RectTransform>(true)).First(t => t.name == name && t.parent.name == "Canvas");
            var (above, below) = (Bar("BG_Black"), Bar("BG_Black2"));
            var disc = above.Find("timer_back").GetComponent<U.RectTransform>();
            // Its middle below the bar's top, in canvas units: the clock hangs from the screen's top edge.
            float Disc() => above.InverseTransformPoint(above.TransformPoint(new U.Vector3(0, above.rect.yMax, 0))).y - above.InverseTransformPoint(disc.TransformPoint(disc.rect.center)).y;
            var samples = typeof(KatamariReroll.Host.Render.NativeRenderHost).GetMethod("CameraMsaa", BindingFlags.Static | BindingFlags.NonPublic);
            var (framed, taken) = (samples.Invoke(null, new object[] { game }), samples.Invoke(null, new object[] { photo }));
            Check(Equals(framed, taken) && !Equals(taken, Viewport.Msaa.Disabled), $"the photo is drawn with {taken}, what he frames with {framed}");
            float rerolls = 0;
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1728, 1080), new Vector2I(1440, 1080), new Vector2I(1920, 1080), new Vector2I(1440, 1080) })
            {
                if (Headless) GetTree().Root.Size = size; else DisplayServer.WindowSetSize(size);
                await Frames(12);
                string shape = $"{U.Screen.width}x{U.Screen.height}";
                shooter.SetTransfrom();
                float low = Edge(below, true), high = Edge(above, false);
                // The same place in the photo, 0 to 1 from below.
                float Photo(float y) => photo.WorldToViewportPoint(game.ViewportToWorldPoint(new U.Vector3(.5f, y, 5))).y;
                float bottom = Photo(low), top = Photo(high);
                Check(bottom > -.002f && top < 1.002f, $"{shape}: between the bars the photo's {bottom:0.000} to {top:0.000} are seen (the photo is 0 to 1)");
                if (size.X == 1440) Check(bottom < .002f && top > .998f, "    and all of it");
                Check(Edge(above, true) > .999f && Edge(below, false) < .001f, "    the bars reach the screen's edges");
                if (size.X == 1920) { if (rerolls == 0) rerolls = low; Check(Math.Abs(low - 140 / 1080f) < .002f && Math.Abs(1 - high - low) < .002f && low == rerolls, $"    REROLL's bars, {low * 1080:0.#} of 1080"); }
                Check(Math.Abs(Disc() - 140) < .5f, $"    the disc behind the clock is {Disc():0.#} below the top edge (140 in REROLL)");
                if (Headless || string.IsNullOrEmpty(Shots)) continue;
                Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var picture = GetViewport().GetTexture().GetImage();
                picture.SavePng(Path.Combine(Shots, $"photo-frame-{shape}.png"));
            }
            if (failures == 0) GD.Print($"photo-frame-contract: PASS {checks}");
            else { GD.PrintErr($"photo-frame-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("photo-frame-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PhotoFrameContract : Godot.Node { }
#endif
