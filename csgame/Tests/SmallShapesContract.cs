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

/// The title after its film, and the King who sinks away after a judgement, at every shape from 4:3 to 32:9, with the
/// game's own scenes. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/small_shapes_contract.tscn -- --start-mission planet
/// - title: on a screen taller than 16:9, while the logo falls, its one camera fills the screen as the planet's camera
///   does right after, and no black mask stands on it. Wider it keeps its box. The film keeps its picture.
/// - judge: when the King has sunk away nothing of him, the Earth, the katamari and the Prince is left on the screen,
///   after a star, a star replaced, stardust, a constellation and the Moon. At 16:9 he goes as in REROLL.
/// The mission is not played: ResultController is told what was cleared and does the rest.
/// KATAMARI_PARTS picks some ("title,judge"), KATAMARI_SETTINGS is another settings.json. In a window, KATAMARI_SHOTS=folder also saves pictures.
public partial class SmallShapesContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly Vector2I Wide = new(1920, 1080), Mac = new(1728, 1080), Old = new(1440, 1080), Ultra = new(2560, 1080), Widest = new(1920, 540);
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static readonly string[] Parts = (System.Environment.GetEnvironmentVariable("KATAMARI_PARTS") is { Length: > 0 } parts ? parts : "title,judge").Split(',');
    static readonly string Settings = System.Environment.GetEnvironmentVariable("KATAMARI_SETTINGS") is { Length: > 0 } settings ? settings : """{"preset":"chef","language":"english","autosave":false,"sound":false}""";
    static bool Headless => DisplayServer.GetName() == "headless";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);

    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    // macOS stops drawing a covered window.
    public override void _Process(double delta) => Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), Settings);
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded && !Work.isInitGameState, "the planet");
            await Frames(30);
            if (Parts.Contains("title")) await Title();
            if (Parts.Contains("judge")) await Judgements();
            if (failures == 0) GD.Print($"small-shapes-contract: PASS {checks}");
            else { GD.PrintErr($"small-shapes-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("small-shapes-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, JoyButton? press = null, Action watch = null, double seconds = 90)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            pad.EndFrame();
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
            watch?.Invoke();
        }
        pad.EndFrame();
        if (press is { } last) pad.SetButton(last, false);
        await Frames(1);
    }

    async Task Shape(Vector2I size)
    {
        if (Headless) GetTree().Root.Size = size; else DisplayServer.WindowSetSize(size);
        await Frames(12);
        if (Math.Abs((float)U.Screen.width / U.Screen.height - (float)size.X / size.Y) > .003f) throw new Exception($"the screen is {U.Screen.width}x{U.Screen.height}, not {size}");
    }

    async Task Shot(string name)
    {
        if (Headless || string.IsNullOrEmpty(Shots)) return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, $"{name}-{picture.GetWidth()}x{picture.GetHeight()}.png"));
    }

    static string Name => $"{U.Screen.width}x{U.Screen.height}";
    /// Half the screen's height in the units of a canvas 1920 wide.
    static float Half => Math.Max(540, 960f * U.Screen.height / U.Screen.width);

    /// A picture's edges, from the middle of its canvas.
    static (float Left, float Right, float Bottom, float Top) Span(U.Component of)
    {
        var corners = new U.Vector3[4];
        ((U.RectTransform)of.transform).GetWorldCorners(corners);
        U.Transform root = of.transform;
        for (U.Transform at = root; at != null; at = at.parent) if (at.GetComponent<U.Canvas>() != null) root = at;
        U.Vector3 middle = ((U.RectTransform)root).rect.center;
        for (int i = 0; i < 4; i++) corners[i] = root.InverseTransformPoint(corners[i]) - middle;
        return (corners.Min(c => c.x), corners.Max(c => c.x), corners.Min(c => c.y), corners.Max(c => c.y));
    }

    static bool Drawn(U.UI.Graphic g)
    {
        if (!g.isActiveAndEnabled || g.color.a <= 0 || g.canvasRenderer.GetAlpha() <= 0) return false;
        for (U.Transform t = g.transform; t != null; t = t.parent)
            if (t.GetComponent<U.CanvasGroup>() is { alpha: <= 0 } || t.GetComponent<U.Canvas>() is { enabled: false }) return false;
        return true;
    }

    static string PathOf(U.Transform t) { string path = t.name; for (t = t.parent; t != null; t = t.parent) path = t.name + "/" + path; return path; }

    // ---- The title

    async Task Title()
    {
        await Shape(Old);
        // The King's first words here would stand on the pictures.
        await Until(() => U.Object.FindObjectOfType<StartsMover>() is { } mover && mover.PortCanTravel, "the planet at rest", JoyButton.A);
        SceneManager.LoadScene("Title3");
        await Until(() => SceneManager.GetSceneByName("Title3").isLoaded && U.Object.FindObjectOfType<Title3Manager>() != null, "the title");
        var title = U.Object.FindObjectOfType<Title3Manager>();
        var own = Field<U.Camera>(title, "_camera");
        var logo = Field<U.Animator>(title, "_animator_moji");
        var film = SceneManager.GetSceneByName("Title3").GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<U.UI.RawImage>(true)).Single(i => i.name == "RawImage_movie");
        var player = Field<UIMoviePlayer>(title, "_uiMoviePlayer");
        await Until(() => player.gameObject.activeInHierarchy && player.PlayingMovie(), "its film");
        Check(film.isActiveAndEnabled, "the film's picture is on");
        foreach (var size in Headless ? Array.Empty<Vector2I>() : new[] { Ultra, Old }) { await Shape(size); await Shot("title-film"); }
        await Until(() => !player.PlayingMovie(), "its end", JoyButton.Start);
        await Until(() => logo.isActiveAndEnabled && logo.GetCurrentAnimatorStateInfo(0).normalizedTime > .02f, "the falling logo");
        await Shot("title-falls");
        U.Time.timeScale = 0;
        foreach (var size in new[] { Old, Mac, Wide, Ultra, Widest, Old })
        {
            await Shape(size);
            Views("the logo falls", own);
            await Shot("title-falls");
        }
        U.Time.timeScale = 1;
        var words = Field<U.Animator>(title, Work.language == LANGUAGE.JAPANESE ? "_animator_title" : "_animator_titieEnglish");
        await Until(() => words.isActiveAndEnabled, "the title's words");
        // Around the moment the planet's cameras take over.
        for (int i = 0; i < 6 && !Headless; i++) { await Frames(4); await Shot($"title-words-{i}"); }
        await Until(() => words.GetCurrentAnimatorStateInfo(0).normalizedTime >= 1, "all of them");
        U.Time.timeScale = 0;
        foreach (var size in new[] { Old, Mac, Wide, Ultra, Widest, Old })
        {
            await Shape(size);
            Views("the title stands", own);
            await Shot("title-stands");
        }
        U.Time.timeScale = 1;
        int flight = 0;
        await Until(() => !SceneManager.GetSceneByName("Title3").isLoaded, "the planet after the title", JoyButton.Start, () => { if (!Headless && ++flight % 40 == 5) _ = Shot($"title-flight-{flight:000}"); });
        await Frames(60);
    }

    /// Every camera that draws straight to the screen fills it, and no black page stands on the picture.
    void Views(string when, U.Camera own)
    {
        var views = U.Object.FindObjectsOfType<U.Camera>().Where(c => c.isActiveAndEnabled && c.targetTexture == null).ToArray();
        var boxed = views.Where(c => c.rect is not { x: 0, y: 0, width: 1, height: 1 }).Select(c => $"{c.gameObject.scene.name}/{c.name} {c.rect}").ToArray();
        if (Half <= 540)
        {
            // The letters of REROLL wait just right of the 16:9 box before they roll in.
            float width = 16f / 9 * U.Screen.height / U.Screen.width;
            Check(views.Contains(own) && Math.Abs(own.rect.width - width) < .002f && Math.Abs(own.rect.x - (1 - width) / 2) < .002f && own.rect is { y: 0, height: 1 }, $"{when}, {Name}: the title keeps its 16:9 box ({own.rect})");
            return;
        }
        Check(views.Contains(own) && boxed.Length == 0, $"{when}, {Name}: {views.Length} views, {(boxed.Length == 0 ? "all of the whole screen" : "in a box: " + string.Join(", ", boxed))}");
        float side = Half * U.Screen.width / U.Screen.height;
        var masks = U.Object.FindObjectsOfType<U.UI.Graphic>().Where(g => g.color is { r: 0, g: 0, b: 0 } && g is not U.UI.Text && Drawn(g) && Span(g) is var s && s.Left < side && s.Right > -side && s.Bottom < Half && s.Top > -Half).Select(g => $"{PathOf(g.transform)} {Span(g)}").ToArray();
        Check(masks.Length == 0, $"    {(masks.Length == 0 ? "no black page" : "black: " + string.Join(", ", masks))}");
    }

    // ---- The judgement

    async Task Judgements()
    {
        foreach (var (name, mission, clears, dust, comet) in new[]
        {
            ("a first star", GAMEINFO_MIS.GAMEINFO_MIS_02, 1, false, 1),
            ("a star replaced", GAMEINFO_MIS.GAMEINFO_MIS_02, 2, false, 2),
            ("stardust", GAMEINFO_MIS.GAMEINFO_MIS_02, 2, true, 0),
            ("a first constellation", GAMEINFO_MIS.GAMEINFO_MIS_15, 1, false, 0),
            ("a constellation replaced", GAMEINFO_MIS.GAMEINFO_MIS_16, 2, false, 0),
            ("the moon", GAMEINFO_MIS.GAMEINFO_MIS_10, 1, false, 0),
        })
            await Judge(name, mission, clears, dust, comet);
    }

    async Task Judge(string name, GAMEINFO_MIS mission, int clears, bool dust, int comet)
    {
        await Shape(Wide);
        SceneManager.LoadScene("Result2");
        await Until(() => SceneManager.GetSceneByName("Result2").isLoaded && U.Object.FindObjectOfType<ResultController>() != null, "Result2");
        await Frames(5);
        var judge = U.Object.FindObjectOfType<ResultController>();
        Work.playMission = mission;
        ref var record = ref Work.siMission[(int)mission];
        record.u16ClearCount = (ushort)clears;
        record.u8Rating = (byte)GI_CLEVEL.GI_CLEVEL_D;
        record.u32FallenStarTime = comet == 2 ? 9000 : 0;
        Work.u32CurrentArriveTime = 3000;
        Work.u8SwFallenStar = (byte)(comet > 0 ? 1 : 0);
        Work.dicCollectedProps = new() { new() { [1242] = 1 }, new() };
        record.u8Name_A = 1242;
        record.u32CatchRanking[0] = 1;
        ResultController.choseToCreateAStarDust = dust;
        judge.StartFade();
        judge.Setup();
        var sinks = Field<U.Animator>(judge, "_animator_kingRankingOuji");
        var king = sinks.GetComponentsInChildren<U.UI.Graphic>(true).Single(g => g.name == "king talk");
        // He floats up and down until he sinks: here he is at his highest then.
        var floats = (U.RectTransform)sinks.GetComponentsInChildren<U.RectTransform>(true).Single(t => t.name == "King Transforms");
        var shape = name == "a star replaced" ? Mac : Old;
        await Shape(shape);
        float At() => sinks.isActiveAndEnabled ? sinks.GetCurrentAnimatorStateInfo(0).normalizedTime : 0;
        float last = float.MaxValue, up = 0;
        var place = Field<U.Animator>(judge, "_animator_kingRankingOuji").transform.parent;
        float moved = 0, drawn = 0;
        int frames = 0, held = 0, shots = 0;
        void Watch()
        {
            if (frames++ % 2 == 0) judge.UpdateStar(); // SelectManager's 30 steps a second, in 60 drawn frames
            float down = ((U.RectTransform)place).anchoredPosition.y;
            if (At() is > .2f and < .8f && down == drawn) held++;
            drawn = down;
            if (!Headless && shots < 5 && At() >= new[] { 0, .001f, .4f, .55f, .7f }[shots]) _ = Shot($"judge-{name.Replace(' ', '-')}-sinks-{shots++}");
            floats.anchoredPosition = new(floats.anchoredPosition.x, -97);
            float now = Span(king).Top;
            if (At() > 0) (up, last) = (Math.Max(up, now - last), now);
            else moved = Math.Max(moved, Math.Abs(((U.RectTransform)place).anchoredPosition.y));
        }
        await Until(() => At() >= 1, "the King's sinking", null, Watch);
        Check(moved == 0, $"{name}, {Name}: until he goes the King stands as at 16:9 ({moved:0.#})");
        Check(held == 0, $"{name}, {Name}: every drawn frame takes him further down, not one in two ({held} stood still)");
        Check(up < .01f, $"{name}, {Name}: the King only ever goes down");
        foreach (var size in new[] { shape, Mac, Old, Wide, Ultra, Widest, shape })
        {
            await Shape(size);
            var left = sinks.GetComponentsInChildren<U.UI.Graphic>().Where(g => Drawn(g) && Span(g) is var s && s.Top > -Half + .5f).Select(g => $"{g.name} to {Span(g).Top:0}").ToArray();
            // At 16:9 and wider the rows at the edge are REROLL's.
            Check(left.Length == 0 || Half <= 540, $"    {Name}, when he has sunk: the screen ends at {-Half:0}, his crown at {Span(king).Top:0.#}{(left.Length == 0 ? ", nothing is left" : ", left: " + string.Join(", ", left))}");
            await Shot($"judge-{name.Replace(' ', '-')}-sunk");
        }
        if (!Headless) for (int i = 0; i < 6; i++) { for (int f = 0; f < 60; f++) { Watch(); await Frames(1); } await Shot($"judge-{name.Replace(' ', '-')}-{i}"); }
        ResultController.choseToCreateAStarDust = false;
    }
}
#else
namespace KatamariReroll.Tests;
public partial class SmallShapesContract : Godot.Node { }
#endif
