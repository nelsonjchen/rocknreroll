#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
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

/// The judgement's constellations on screens taller than 16:9, with the game's own Result2. HOME must be a scratch folder.
/// The mission is not played: the step of ResultController that shows the constellation is started by itself.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/constellation_contract.tscn -- --start-mission planet
/// - No star of Pisces, Virgo and Ursa Major stands on the name, in no language, in a window or in full screen, opened in that shape or changed
///   to it, the new constellation or the one of the last clear; the lines keep to their stars.
/// - At 16:9 and wider they have REROLL's size, and at 4:3 the size REROLL gives two of them in a 4:3 full screen; it forgot Virgo.
/// In a window, KATAMARI_SHOTS=folder saves the pictures.
public partial class ConstellationContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly Vector2I Wide = new(1920, 1080), Mac = new(1728, 1080), Surface = new(1620, 1080), Old = new(1440, 1080), Ultra = new(2560, 1080);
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

    /// Says that it is full screen when told to, and never is.
    sealed class Desk : WindowService.GameWindow
    {
        public bool Full;
        public override DisplayServer.WindowMode Mode { get => Full ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed; set { } }
        public override bool Focused => true;
        public override bool Minimized => false;
    }
    readonly Desk desk = new();

    // macOS stops drawing a covered window.
    public override void _Process(double delta) { if (!Headless) Callable.From(() => RenderingServer.ForceDraw()).CallDeferred(); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"sound":false}""");
            WindowService.AllowFullscreen = false;
            WindowService.Desktop = desk;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (Headless) Engine.MaxFps = 0;
            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded && !Work.isInitGameState, "the planet");
            await Frames(30);

            foreach (var (mission, name, rerolls) in new[] { (GAMEINFO_MIS.GAMEINFO_MIS_15, "Pisces", .75f), (GAMEINFO_MIS.GAMEINFO_MIS_16, "Virgo", .75f), (GAMEINFO_MIS.GAMEINFO_MIS_17, "Ursa Major", .85f) })
                foreach (bool before in new[] { false, true })
                {
                    string shown = before ? name + " of the last clear" : name;
                    await Shape(Old, false);
                    await Open(mission, before);
                    Look(shown + ", opened in a 4:3 window", rerolls);
                    await Shot($"{name}-{(before ? "before" : "new")}-opened");
                    await Shape(Wide, false);
                    Look(shown + ", then in a 16:9 one", 1);

                    // Lines still being drawn when the window changes, as they are for the new one.
                    await Open(mission, before, wait: false);
                    await Shape(Old, false);
                    await Drawn();
                    Look(shown + ", opened in a 16:9 window, changed to 4:3 at once", rerolls);
                    foreach (var (size, full, scale) in new[] { (Mac, false, 0f), (Surface, true, 0f), (Ultra, false, 1f), (Old, true, rerolls), (Wide, true, 1f) })
                    {
                        await Shape(size, full);
                        Look($"{shown}, then {size.X}x{size.Y} {(full ? "full screen" : "window")}", scale);
                    }
                    await Shape(Old, false);
                    await Shot($"{name}-{(before ? "before" : "new")}-changed");
                }
            if (failures == 0) GD.Print($"constellation-contract: PASS {checks}");
            else { GD.PrintErr($"constellation-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("constellation-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Frames(int count)
    {
        while (count-- > 0)
        {
            if (step != null) step.Invoke(updater, null);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; !done(); i++) { if (i > 20000) throw new Exception("never: " + what); await Frames(1); }
    }

    async Task Shape(Vector2I size, bool full)
    {
        desk.Full = full;
        if (Headless) GetTree().Root.Size = size; else DisplayServer.WindowSetSize(size);
        await Frames(12);
        if (Math.Abs((float)U.Screen.width / U.Screen.height - (float)size.X / size.Y) > .003f || U.Screen.fullScreen != full) throw new Exception($"the screen is {U.Screen.width}x{U.Screen.height}, not {size}");
    }

    async Task Shot(string name)
    {
        if (Headless || string.IsNullOrEmpty(Shots)) return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name.Replace(' ', '-') + ".png"));
    }

    // ---- The judgement

    ResultController judge;
    object updater;
    MethodInfo step;
    static object Get(object owner, string name) => owner.GetType().GetField(name, Any).GetValue(owner);
    static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Any).SetValue(owner, value);
    U.GameObject Constellation => (U.GameObject)Get(updater, "_go");

    async Task Open(GAMEINFO_MIS mission, bool before, bool wait = true)
    {
        step = null;
        SceneManager.LoadScene("Result2");
        await Frames(3);
        await Until(() => SceneManager.GetSceneByName("Result2").isLoaded && U.Object.FindObjectOfType<ResultController>() != null, "Result2");
        await Frames(5);
        judge = U.Object.FindObjectOfType<ResultController>();
        Work.playMission = mission;
        ref var record = ref Work.siMission[(int)mission];
        record.u16ClearCount = (ushort)(before ? 2 : 1);
        record.u8Rating = (byte)GI_CLEVEL.GI_CLEVEL_D;
        // The bear in the katamari, and the last clear's.
        const int Bear = 1242;
        Work.dicCollectedProps = new() { new() { [Bear] = 1 }, new() };
        record.u8Name_A = Bear;
        updater = Activator.CreateInstance(typeof(ResultController).GetNestedType(before ? "BeforeConstellationUpdater" : "ConstellationUpdater", BindingFlags.NonPublic));
        Set(updater, "result", judge);
        if (before) updater.GetType().GetMethod("SetUpBefore", Any).Invoke(updater, null);
        step = updater.GetType().GetMethod("UpdateInner", Any);
        await Until(() => Constellation is { activeInHierarchy: true } && judge.objDataWindow3.activeInHierarchy, "the constellation");
        await Frames(5);
        if (wait) await Drawn();
    }

    Task Drawn() => Until(() => ((IList)Get(updater, "_list")).Cast<StarLine>().All(line => line.IsEnd()), "all its lines");

    /// Of the name in any language.
    static float Widest(U.UI.Text name)
    {
        var (words, language) = (name.text, Work.language);
        float widest = name.preferredWidth;
        for (Work.language = LANGUAGE.JAPANESE; Work.language < LANGUAGE.MAX; Work.language++)
        {
            name.text = SelectManager.GetConstellationName(Work, Work.playMission);
            widest = Math.Max(widest, name.preferredWidth);
        }
        (name.text, Work.language) = (words, language);
        return widest;
    }

    void Look(string when, float scale)
    {
        var camera = U.Object.FindObjectsOfType<U.Camera>().Single(c => c.name == "End Screen Camera");
        var name = judge.objDataWindow3.transform.Find("Text_name").GetComponent<U.UI.Text>();
        // 1920 across; the letters are as high as their font.
        float height = 1920f * U.Screen.height / U.Screen.width;
        U.Vector2 Page(U.Vector3 world) { var v = camera.WorldToViewportPoint(world); return new((v.x - .5f) * 1920, (v.y - .5f) * height); }
        var text = Page(name.transform.position);
        var corner = Page(name.transform.TransformPoint(new(Math.Min(Widest(name), 500) / 2, name.fontSize / 2f, 0)));
        float half = corner.x - text.x, up = corner.y - text.y;
        var on = Constellation.GetComponentsInChildren<U.SpriteRenderer>().Where(star =>
        {
            var size = star.transform.lossyScale.x * star.sprite.rect.size / star.sprite.pixelsPerUnit / 2;
            U.Vector2 low = Page(star.transform.position - (U.Vector3)size), high = Page(star.transform.position + (U.Vector3)size);
            return low.x < text.x + half && high.x > text.x - half && low.y < text.y + up && high.y > text.y - up;
        }).Select(star => $"{star.name} at {Page(star.transform.position).y:0}").ToArray();
        float now = Constellation.transform.localScale.x;
        Check(on.Length == 0 && (scale == 0 ? now < 1 : Math.Abs(now - scale) < .0001f), $"{when}: \"{name.text}\" at {text.y:0}, size {now:0.###}, {(on.Length == 0 ? "clear of its stars" : "under " + string.Join(", ", on))}");
        var lines = Constellation.GetComponentsInChildren<StarLine>();
        float off = lines.Max(line =>
        {
            var drawn = (U.LineRenderer)Get(line, "_lineRenderer");
            return Math.Max(U.Vector3.Distance(drawn.GetPosition(0), ((U.Transform)Get(line, "_tran_start")).position), U.Vector3.Distance(drawn.GetPosition(1), ((U.Transform)Get(line, "_tran_end")).position));
        });
        Check(off < .001f, $"    its {lines.Length} lines end {off:0.###} from their stars");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class ConstellationContract : Godot.Node { }
#endif
