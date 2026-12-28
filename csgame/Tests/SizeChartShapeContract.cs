#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Collection > Size Chart, a tree chosen, the screen's shape changed on its page, and back: the row of trees stands
/// where it was, over the same ground and under the cursor. Collection > Locations the same way: the hand is back on its
/// area. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/size_chart_shape_contract.tscn
public partial class SizeChartShapeContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, Any).GetValue(o);
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static string Scene => SceneManager.GetActiveScene().name;
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never {what} (scene {Scene})");
            pad.EndFrame();
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        pad.ReleaseAll(); pad.EndFrame();
        await Frames(2);
    }
    async Task Shape(Vector2I size)
    {
        GetTree().Root.Size = size; // the window, as dragged or in full screen
        WindowService.SetExclusiveResolution(size.Y > 1000 ? size : null); // REROLL's exclusive full screen
        await Until(() => U.Screen.width == size.X && U.Screen.height == size.Y, $"a {size.X} x {size.Y} screen: {U.Screen.width} x {U.Screen.height}");
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false,"sound":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            Engine.MaxFps = 60; // headless frames are too short for a press otherwise
            AddChild(new UnityHost());
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => Scene == "Title2" && EventSystem.current != null, "reached the title");
            await Frames(30);
            var wide = new Vector2I(1280, 720);
            foreach (string preset in new[] { "chef", "original" })
            {
                await Row(preset, new Vector2I(1680, 720), new Vector2I(1680, 720)); // wide all the time
                foreach (var after in new[] { wide, new Vector2I(1280, 800), new Vector2I(1680, 720), new Vector2I(1920, 1080) })
                    await Row(preset, wide, after);
            }
            var tall = new Vector2I(1280, 960);
            foreach (string preset in new[] { "chef", "original" })
            {
                await Hand(preset, 0, wide, tall);
                await Hand(preset, 2, tall, wide);
                await Hand(preset, 1, wide, wide);
            }
            code = failures == 0 ? 0 : 1;
            GD.Print($"size-chart-shape-contract: {(code == 0 ? "PASS" : "FAIL")} {checks - failures} of {checks}");
        }
        catch (Exception e) { GD.PrintErr("size-chart-shape-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Row(string preset, Vector2I before, Vector2I after)
    {
        GameSettings.Set("preset", preset);
        await Shape(before);
        SceneManager.LoadScene("UI_Collection_Top");
        await Until(() => Scene == "UI_Collection_Top" && Work.assetNiceCollection != null, "opened the collection");
        Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
        await Frames(30);
        (SizeScene Scene, U.Transform Trees) Chart()
        {
            var scene = U.Object.FindObjectOfType<SizeScene>();
            return (scene, Get<U.GameObject>(scene, "_go_trees").transform);
        }
        SceneManager.LoadScene("UI_Collection_Size");
        await Until(() => Scene == "UI_Collection_Size" && U.Object.FindObjectOfType<SizeScene>() != null, "opened the Size Chart");
        await Frames(30);
        var (scene, trees) = Chart();
        // Scrolled a little, with a tree lit. REROLL's own code does the rest: the choice, the page and the way back.
        trees.localPosition = new U.Vector3(trees.localPosition.x - 200, trees.localPosition.y, trees.localPosition.z);
        await Frames(2);
        scene.SetSizePoint(Get<SizePoint[]>(scene, "_sizePoints")[3]);
        var was = trees.localPosition;
        await Until(() => Scene == "UI_Collection_Mono", "opened the tree's page", JoyButton.A);
        await Frames(60);
        await Shape(after);
        await Until(() => Scene == "UI_Collection_Size" && U.Object.FindObjectOfType<SizeScene>() != null, "came back", JoyButton.B);
        await Frames(10);
        var now = Chart().Trees.localPosition;
        Check((now - was).magnitude < .5f, $"{preset}, {before.X} x {before.Y} to {after.X} x {after.Y}: the trees stood at {was.x:0.0}, {was.y:0.0} and are back at {now.x:0.0}, {now.y:0.0}");
    }

    /// Locations: an area's list opened with the hand at rest on it, the shape changed on a place's page, and back to the map.
    async Task Hand(string preset, int area, Vector2I before, Vector2I after)
    {
        GameSettings.Set("preset", preset);
        await Shape(before);
        SpotScene._returnSelectedSpotPointIndex = -1;
        SceneManager.LoadScene("UI_Collection_Top");
        await Until(() => Scene == "UI_Collection_Top" && Work.assetNiceCollection != null, "opened the collection");
        Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
        foreach (var mission in Work.siMission) mission.u16ClearCount = 1;
        await Frames(30);
        SpotScene map = null;
        U.RectTransform hand = null;
        SpotPoint On() => Get<SpotPoint>(map, "_spotPointSelect");
        SpotPoint Area() => Get<SpotPoint[]>(map, "_spotPointS")[area];
        async Task Open(string what, JoyButton? press)
        {
            await Until(() => Scene == "UI_Collection_Spot" && (map = U.Object.FindObjectOfType<SpotScene>()) != null, what, press);
            hand = Get<U.RectTransform>(map, "_rectCursor");
        }
        SceneManager.LoadScene("UI_Collection_Spot");
        await Open("opened Locations", null);
        await Frames(30);
        var box = Area().GetComponent<U.BoxCollider2D>();
        var middle = Area().transform.TransformPoint(box.offset);
        hand.position = new U.Vector3(middle.x, middle.y, hand.position.z);
        await Until(() => On() == Area(), "put the hand on the area");
        await Frames(90); // it is drawn to the area's corner
        if (On() != Area()) throw new Exception("the hand did not stay on the area");
        var was = hand.localPosition;
        var main = Get<U.GameObject>(map, "_go_SpotSceneMain");
        await Until(() => !main.activeSelf, "opened the area's list", JoyButton.A);
        await Frames(30);
        await Until(() => Scene == "UI_Collection_Mono", "opened a place's page", JoyButton.A);
        await Frames(60);
        await Shape(after);
        await Open("came back to the list", JoyButton.B);
        await Frames(30);
        main = Get<U.GameObject>(map, "_go_SpotSceneMain");
        await Until(() => main.activeSelf, "came back to the map", JoyButton.B);
        await Frames(10);
        var now = hand.localPosition;
        Check((now - was).magnitude < 3 && On() == Area(), $"{preset}, Locations' area {area + 1}, {before.X} x {before.Y} to {after.X} x {after.Y}: the hand stood at {was.x:0.0}, {was.y:0.0} and is back at {now.x:0.0}, {now.y:0.0}, on {(On() is { } on ? on.name : "nothing")}");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class SizeChartShapeContract : Godot.Node { }
#endif
