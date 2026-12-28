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

/// Screens taller than 16:9, with the game itself, from the planet through two starts of Mission 1. HOME must be a
/// scratch folder. The game is told that its window is full screen; nothing ever goes full screen.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/tall_screen_contract.tscn -- --start-mission planet
/// - Pause at 16:10 and 4:3: its Prince and katamari are drawn with the mission camera's angle in Chef's choice, with
///   REROLL's 40 and 48 degrees in Original REROLL. With KATAMARI_WIDE_PREVIEW=0 (this part only) the picture is
///   16:9 on every screen, and both have the mission's.
/// - The Earth in the King's talk, at Game Over and in the judgement reaches the lower edge; at 16:9 and wider it is REROLL's.
///   A square window has the 4:3 picture, with bars.
/// - The Prince of Game Over lands on the Earth, and the next mission has him at the screen's edge again.
/// In a window, KATAMARI_SHOTS=folder also saves a picture of each at 1728x1080 and 1440x1080.
public partial class TallScreenContract : Node
{
    static readonly Vector2I Wide = new(1920, 1080), Mac = new(1728, 1080), Old = new(1440, 1080), Ultra = new(2560, 1080), Square = new(1000, 1000);
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static bool Headless => DisplayServer.GetName() == "headless";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    /// Says that it is full screen, and never is.
    sealed class FullScreenWindow : WindowService.GameWindow
    {
        public override DisplayServer.WindowMode Mode { get => DisplayServer.WindowMode.Fullscreen; set { } }
        public override bool Focused => true;
        public override bool Minimized => false;
    }

    readonly Rewired.TouchGamepad pad = new();

    bool forced = true;

    public override void _Process(double delta)
    {
        // Nothing draws a headless game, and macOS stops drawing a covered window: a clear waits for the picture of its katamari.
        if (forced) Callable.From(() => RenderingServer.ForceDraw()).CallDeferred();
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            WindowService.AllowFullscreen = false;
            WindowService.Desktop = new FullScreenWindow();
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (Headless) Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");

            // Only now: starting up, the game gives its window the size saved in its settings.
            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded, "the planet");
            await Shape(Mac);
            await Talk();
            if (AspectSettings.WidePreview) await Ground("talk", "Select");
            await Shape(Mac);
            await Play();
            await Pause(AspectSettings.WidePreview ? 40 : 37);
            if (AspectSettings.WidePreview) await GameOver();
            else await TimeUp("GameOver");

            await Shape(Old);
            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded, "the planet after Game Over", KeyA);
            await Talk();
            await Play();
            if (AspectSettings.WidePreview) Check(Math.Abs(PrinceEdge() + 720) < 1, $"4:3, the next mission: the Prince's corner is at the screen's edge again ({PrinceEdge():0.#})");
            await Pause(AspectSettings.WidePreview ? 48 : 37);
            if (AspectSettings.WidePreview)
            {
                SimulationNativeMethods.AddKatamariRadius(0, 10);
                await TimeUp("Result2");
                await Until(() => Earth("Result2") != null, "the judgement's Earth");
                await Frames(150);
                await Ground("judgement", "Result2");
            }
            if (failures == 0) GD.Print($"tall-screen-contract: PASS {checks}");
            else { GD.PrintErr($"tall-screen-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("tall-screen-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- Driving the game

    const JoyButton KeyA = JoyButton.A;
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, JoyButton? press = null, double seconds = 90)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name}, {Work?.u8State})");
            pad.EndFrame();
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        pad.EndFrame();
        if (press is { } last) pad.SetButton(last, false);
        await Frames(2);
    }

    async Task Shape(Vector2I size)
    {
        if (Headless) GetTree().Root.Size = size; else DisplayServer.WindowSetSize(size);
        await Frames(12);
        if (AspectSettings.WidePreview && Math.Abs((float)U.Screen.width / U.Screen.height - Math.Max(WideScreen.MinAspect, (float)size.X / size.Y)) > .003f) throw new Exception($"the screen is {U.Screen.width}x{U.Screen.height}, not {size}");
    }

    async Task Shot(string name)
    {
        GD.Print($"[shot] {name} scene={SceneManager.GetActiveScene().name} screen={U.Screen.width}x{U.Screen.height} full={U.Screen.fullScreen}");
        if (Headless || string.IsNullOrEmpty(Shots)) return;
        // In pictures of an extra draw the King's face was missing from his talk, and not in one of the window's own
        // draws: this waits for those. macOS often holds them back for a covered window, and the log then says so.
        int drawn = 0;
        void Count() => drawn++;
        forced = false;
        RenderingServer.Singleton.FramePostDraw += Count;
        for (int i = 0; i < 90 && drawn < 10; i++) await Frames(1);
        RenderingServer.Singleton.FramePostDraw -= Count;
        forced = true;
        if (drawn == 0)
        {
            GD.Print($"[shot] {name}: the window is covered, so this picture is of an extra draw");
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, $"{name}-{picture.GetWidth()}x{picture.GetHeight()}.png"));
    }

    /// EarchRotator, once a mission is picked on the Earth: the King gives it with his arms crossed.
    async Task Talk()
    {
        var load = SceneManager.LoadSceneAsync("Select", LoadSceneMode.Additive);
        await Until(() => load.isDone, "Select");
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_01;
        Work.LoadMissionData();
        U.GameObject.Find("Select").GetComponent<SelectManager>().gTj_InitLecture();
        SceneManager.SetActiveScene(SceneManager.GetSceneByName("Select"));
        SceneManager.UnloadSceneAsync("UI_MainMenu");
        await Frames(260); // the King is there
    }

    async Task Play()
    {
        await Until(() => Work.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", KeyA);
        await Frames(60);
    }

    async Task TimeUp(string scene)
    {
        Work.s32RemainTime = 60;
        await Until(() => SceneManager.GetSceneByName(scene).isLoaded, scene, KeyA);
    }

    // ---- The pause

    async Task Pause(float rerolls)
    {
        string shape = $"{U.Screen.width}x{U.Screen.height}";
        foreach (bool chef in new[] { false, true })
        {
            GameSettings.Set("preset", chef ? "chef" : "original");
            await Until(() => Work.u8Pause == Define.ON, "the pause", JoyButton.Start);
            await Frames(30);
            float mission = Work.camGame[0].fieldOfView, expected = chef ? mission : rerolls;
            var cameras = U.Object.FindObjectsOfType<U.Camera>().Where(c => c.gameObject.scene.name == "UI_Pause" && c.name is "Game Camera" or "KatamariCamera").ToArray();
            Check(cameras.Length == 2 && mission == 37 && cameras.All(c => c.fieldOfView == expected),
                $"pause {shape}, {(chef ? "Chef's choice" : "Original REROLL")}: mission camera {mission}, pause cameras {string.Join(" and ", cameras.Select(c => c.fieldOfView))} ({expected} wanted)");
            await Shot($"pause-{(chef ? "chef" : "original")}");
            await Until(() => Work.u8Pause == Define.OFF, "play after the pause", JoyButton.Start);
            await Frames(30);
        }
    }

    // ---- The Earth

    static float Height => 1920f * U.Screen.height / U.Screen.width;

    static U.UI.Image Earth(string scene) => U.Object.FindObjectsOfType<U.UI.Image>().FirstOrDefault(i =>
        i.gameObject.scene.name == scene && i.isActiveAndEnabled && i.sprite?.name is "earth_back2" or "earth_back3");

    static (float Bottom, float Top) Span(U.UI.Graphic g)
    {
        var corners = new U.Vector3[4];
        g.rectTransform.GetWorldCorners(corners);
        var root = g.canvas.rootCanvas.transform;
        return (root.InverseTransformPoint(corners[0]).y, root.InverseTransformPoint(corners[1]).y);
    }

    async Task Ground(string name, string scene)
    {
        foreach (var size in new[] { Wide, Ultra, Mac, Old, Square })
        {
            await Shape(size);
            var earth = Earth(scene);
            var (bottom, top) = Span(earth);
            var ground = earth.GetComponentsInChildren<U.UI.Image>().FirstOrDefault(i => i.name == "WideGround");
            float edge = -Height / 2;
            if (size.X * 9 >= size.Y * 16)
            {
                Check(ground == null && bottom <= edge && earth.fillAmount == 1 && earth.type == U.UI.Image.Type.Simple, $"{name} {size.X}x{size.Y}: REROLL's Earth alone, down to {bottom:0.#} of {edge:0.#}");
                continue;
            }
            float low = ground == null ? bottom : Span(ground).Bottom, joint = ground == null ? 0 : Span(ground).Top;
            Check(low <= edge, $"{name} {size.X}x{size.Y}: the Earth goes down to {low:0.#}, the screen to {edge:0.#}");
            // A row drawn twice shows as a brighter line in the glow, a row left out as a gap.
            var kept = earth.sprite.textureRect;
            float drawn = earth.type == U.UI.Image.Type.Filled ? bottom + (top - bottom) * (earth.sprite.textureRectOffset.y + kept.height * (1 - earth.fillAmount)) / earth.sprite.rect.height : bottom;
            if (ground != null) Check(Math.Abs(joint - drawn) < .01f, $"    and no row is drawn twice or left out: added from {joint:0.##}, the picture ends at {drawn:0.##}");
            if (ground != null) Check(joint >= bottom && joint < bottom + 4 && ground.color == earth.color, $"    and joins its picture at {joint:0.#} ({bottom:0.#}), in its colour {ground.color}");
            await Shot(name);
        }
    }

    // ---- Game Over

    static HUDManager Hud => U.Object.FindObjectOfType<PS2KatamariSimulation>().HUDManager[0];

    /// The lower edge that the HUD's Prince hangs from, in canvas units from the screen's middle.
    static float PrinceEdge()
    {
        var prince = (U.RectTransform)Hud.mCharacterClone[0].GetComponentInParent<U.Canvas>().rootCanvas.transform.Find("Prince");
        return prince.GetComponentInParent<U.Canvas>().rootCanvas.transform.InverseTransformPoint(prince.position).y;
    }

    static float Feet()
    {
        var camera = Hud.mCharacterClone[0].GetComponentInParent<U.Canvas>().rootCanvas.worldCamera;
        return (camera.WorldToViewportPoint(Hud.mCharacterClone[0].transform.position).y - .5f) * Height;
    }

    async Task GameOver()
    {
        await TimeUp("GameOver");
        await Until(() => Hud.isGameOver, "the Prince's fall");
        await Frames(200);
        foreach (var size in new[] { Mac, Old, Wide })
        {
            await Shape(size);
            float feet = Feet(), horizon = Span(Earth("GameOver")).Top;
            Check(feet > -545 && feet < horizon, $"Game Over {size.X}x{size.Y}: the Prince lies at {feet:0.#}, on the Earth (its picture is {Span(Earth("GameOver")).Bottom:0.#} to {horizon:0.#})");
            if (size == Wide) Check(Math.Abs(feet + 507.5f) < 1, $"    at 16:9 where REROLL has him ({feet:0.#})");
        }
        await Ground("gameover", "GameOver");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class TallScreenContract : Godot.Node { }
#endif
