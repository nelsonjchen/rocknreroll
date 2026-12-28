#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using MyGame;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Collection's School page by mouse, in REROLL's own scene: it holds a set and has a second page. With the set
/// lit, only a second click on it (or Enter) opens it. In Original REROLL a press anywhere opens it.
/// The things show while the right stick is held as their page opens; in Original REROLL only 5 s after it is let go.
/// Then the heads of sets in the Size Chart and Locations, and the size screen's row of trees, which is as fast at 3840x2160 as in a window. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/collection_clicks_contract.tscn
public partial class CollectionClicksContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, Any).GetValue(o);
    static void Put(object o, string name, object value) => o.GetType().GetField(name, Any).SetValue(o, value);
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Find<T>() where T : U.Component => SceneManager.GetActiveScene().GetRootGameObjects()
        .Select(root => root.GetComponentInChildren<T>(true)).FirstOrDefault(found => found != null) ?? throw new Exception("no " + typeof(T).Name);

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Frames(1))
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception("never " + what);
    }
    async Task Open(string scene)
    {
        SceneManager.LoadScene(scene);
        await Until(() => SceneManager.GetActiveScene().name == scene && EventSystem.current != null, "opened " + scene);
        await Frames(20);
    }
    static void Send(InputEvent input) { using (input) Input.ParseInputEvent(input); Input.FlushBufferedEvents(); }
    async Task Press(Key key)
    {
        foreach (bool pressed in new[] { true, false }) { Send(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed }); await Frames(5); }
    }

    static List<U.GameObject> Hits(U.Vector2 point)
    {
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
        return hits.Select(hit => hit.gameObject).ToList();
    }
    /// The left button at a point of the game's screen, as from the window.
    async Task Click(U.Vector2 point)
    {
        var size = GetViewport().GetVisibleRect().Size;
        var at = GetViewport().GetFinalTransform() * new Vector2(point.x / U.Screen.width * size.X, size.Y - point.y / U.Screen.height * size.Y); // the headless window is tiny
        Send(new InputEventMouseMotion { Position = at, GlobalPosition = at }); await Frames(3);
        foreach (bool pressed in new[] { true, false })
        {
            Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = at, GlobalPosition = at }); await Frames(3);
        }
        await Until(() => !Get<bool>(things, "_loadedMode"), "loaded the page");
        await Frames(20);
    }
    async Task Click(string name)
    {
        var button = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<U.UI.Button>()).First(found => found.name == name);
        var area = (U.RectTransform)button.transform;
        var canvas = button.GetComponentInParent<U.Canvas>().rootCanvas;
        var point = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, area.TransformPoint(area.rect.center));
        int heard = 0; void Hear() => heard++;
        button.onClick.AddListener(Hear);
        await Click(new U.Vector2(point.x, point.y));
        button.onClick.RemoveListener(Hear);
        if (heard != 1) throw new Exception($"{name} heard {heard} clicks at {point}, over {string.Join(" ", Hits(point).Select(hit => hit.name))}");
    }

    MonoScene things;
    static string Frame(int index) => $"Button{index / 5}_{index % 5}";
    string Shown() => $"{(Get<bool>(things, "isChildCategory") ? "set" : "page")} {Get<int>(Get<LRPageEffecter>(things, "_lrPageEffecter"), "_pageCount")} item {Get<int>(things, "_frameIndex")}";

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
            await Until(() => SceneManager.GetActiveScene().name == "Title2" && EventSystem.current != null, "reached the title");
            await Frames(30);
            await Sets();
            await HeldDirection();
            await HeldLook();
            await Heads();
            await Trees();
            code = failures == 0 ? 0 : 1;
            GD.Print($"collection-clicks-contract: {(code == 0 ? "PASS" : "FAIL")} {checks - failures} of {checks}");
        }
        catch (Exception e) { GD.PrintErr("collection-clicks-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Sets()
    {
        int set = 0;
        // The set is lit by a click first, as the player does it.
        async Task School(bool chef, int caught = 3)
        {
            GameSettings.Set("preset", chef ? "chef" : "original");
            await Open("UI_Collection_Top");
            await Until(() => Work.assetNiceCollection != null, "opened the collection"); await Frames(30);
            int head = Work.monoName.list.FindIndex(thing => thing.MONO_ID == "MIX01_D");
            Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
            var pieces = Enumerable.Range(0, Define.MONO_IDX_COUNT).Where(i => i != head && SimulationNativeMethods.GetMonoDataConstParent(i) == head).ToArray();
            foreach (int piece in pieces.Skip(caught)) Work.siGame.u8SwMonoCatch[piece] = 0;
            if (caught == 0) Work.siGame.u8SwMonoCatch[head] = 0;
            MonoScene.type = MonoScene.Type.CATEGORY; MonoScene.targetID = "OT_CTG_049";
            await Open("UI_Collection_Mono"); things = Find<MonoScene>();
            await Until(() => Get<int>(things, "_frameMaxIndex") > 5 && !Get<bool>(things, "_loadedMode"), "showed the school things"); await Frames(30);
            set = Array.FindIndex(Get<Array>(things, "_frameMonoS").Cast<object>().ToArray(), frame => Get<string>(frame, "monoID") == "MIX01_D");
            await Click(Frame(set));
            if (Shown() != $"page 1 item {set}") throw new Exception($"the set {set} is not lit: {Shown()}");
        }
        async Task Case(bool chef, string name, Func<Task> act, Func<string> wanted, int caught = 3)
        {
            var label = (chef ? "Chef's choice: " : "Original REROLL: ") + name;
            try
            {
                await School(chef, caught);
                await act();
                Check(Shown() == wanted(), $"{label}: {Shown()}, wanted {wanted()}");
            }
            catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        }
        async Task Beside()
        {
            var point = new U.Vector2(3, U.Screen.height - 3);
            if (Hits(point).Any(hit => hit.GetComponentInParent<U.UI.Button>())) throw new Exception("a button lies there");
            await Click(point);
        }
        await Case(true, "a click on another thing lights it", () => Click(Frame(1)), () => "page 1 item 1");
        await Case(true, "a click on the arrow turns the page", () => Click("Button_R1"), () => "page 2 item 0");
        await Case(true, "a click beside everything does nothing", Beside, () => $"page 1 item {set}");
        await Case(true, "a second click opens the set", () => Click(Frame(set)), () => "set 1 item 0");
        await Case(true, "a click elsewhere, back to the set, and a second one opens it", async () => { await Click(Frame(1)); await Click(Frame(set)); await Click(Frame(set)); }, () => "set 1 item 0");
        await Case(true, "in the open set a click lights a piece", async () => { await Click(Frame(set)); await Click(Frame(2)); await Click(Frame(2)); }, () => "set 1 item 2");
        await Case(true, "Enter opens the set", () => Press(Key.Enter), () => "set 1 item 0");
        await Case(true, "lit by the arrow keys, one click opens the set", async () => { await Click(Frame(set - 1)); await Press(Key.Right); await Click(Frame(set)); }, () => "set 1 item 0");
        await Case(true, "after a click on the set, an arrow key and Enter do not open it", async () => { await Press(Key.Right); await Press(Key.Enter); }, () => $"page 1 item {set + 1}");
        await Case(true, "after a click on another thing, an arrow key and Enter open the set", async () => { await Click(Frame(set - 1)); await Press(Key.Right); await Press(Key.Enter); }, () => "set 1 item 0");
        await Case(true, "of a set with no piece found, nothing opens", async () => { await Click(Frame(set)); await Press(Key.Enter); }, () => $"page 1 item {set}", caught: 0);
        await Case(false, "a click beside everything opens the set", Beside, () => "set 1 item 0");
        await Case(false, "a click on another thing opens the set and lights its piece", () => Click(Frame(1)), () => "set 1 item 1");
        await Case(false, "Enter opens the set", () => Press(Key.Enter), () => "set 1 item 0");
    }

    /// A direction held while the page turns, or a set opens or closes: the cursor goes on. In REROLL it stands still until
    /// every button is let go.
    async Task HeldDirection()
    {
        var pad = new Rewired.TouchGamepad();
        var joystick = Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        async Task Held(int frames, params JoyButton[] buttons)
        {
            while (frames-- > 0) { foreach (var button in buttons) pad.SetButton(button, true); await Frames(1); }
        }
        void Let(JoyButton button) { pad.SetButton(button, false); pad.EndFrame(); }
        async Task Turn(bool chef, string name, JoyButton press, bool set, string wanted)
        {
            var label = $"{(chef ? "Chef's choice" : "Original REROLL")}, Right held: {name}";
            try
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                await Open("UI_Collection_Top");
                await Until(() => Work.assetNiceCollection != null, "opened the collection"); await Frames(30);
                Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
                MonoScene.type = MonoScene.Type.CATEGORY; MonoScene.targetID = "OT_CTG_049";
                await Open("UI_Collection_Mono"); things = Find<MonoScene>();
                await Until(() => Get<int>(things, "_frameMaxIndex") > 5 && !Get<bool>(things, "_loadedMode"), "showed the school things"); await Frames(30);
                int At() => Get<int>(things, "_frameIndex");
                int head = Array.FindIndex(Get<Array>(things, "_frameMonoS").Cast<object>().ToArray(), frame => Get<string>(frame, "monoID") == "MIX01_D");
                if (set || press == JoyButton.B)
                    for (int i = 0; i < 600 && At() != head; i++) await Held(1, JoyButton.DpadRight);
                if (press == JoyButton.B)
                {
                    Let(JoyButton.DpadRight); await Frames(20);
                    await Held(4, JoyButton.A); Let(JoyButton.A); await Until(() => Shown().StartsWith("set") && !Get<bool>(things, "_loadedMode"), "opened the set"); await Frames(30);
                }
                int start = At();
                if (!set) { await Held(40, JoyButton.DpadRight); if (At() == start) throw new Exception("the cursor doesn't run"); }
                await Held(4, JoyButton.DpadRight, press); Let(press);
                await Held(10, JoyButton.DpadRight);
                for (int i = 0; i < 600 && Get<bool>(things, "_loadedMode"); i++) await Held(1, JoyButton.DpadRight);
                string there = Shown()[..Shown().IndexOf(" item")];
                int first = At();
                bool moved = false;
                for (int i = 0; i < 60; i++) { await Held(1, JoyButton.DpadRight); moved |= At() != first; }
                Check(there == wanted && moved == chef, $"{label}: {there}, and the cursor {(moved ? "goes on" : "stands still")}");
                Let(JoyButton.DpadRight); await Frames(20);
                await Held(4, JoyButton.DpadRight); Let(JoyButton.DpadRight); await Frames(20);
            }
            catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
            pad.ReleaseAll(); await Frames(20);
        }
        foreach (bool chef in new[] { true, false })
        {
            await Turn(chef, "the page turned with R1", JoyButton.RightShoulder, false, "page 2");
            await Turn(chef, "a set opened", JoyButton.A, true, "set 1");
            await Turn(chef, "a set left", JoyButton.B, false, "page 1");
        }
        Rewired.ReInput.DisconnectTestJoystick(joystick);
        await Frames(5);
    }

    /// The right stick, which turns the thing in the viewer, held from before the page opens.
    async Task HeldLook()
    {
        var pad = new Rewired.TouchGamepad();
        var joystick = Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        async Task Held(int frames, bool look) { while (frames-- > 0) { pad.SetAxis(JoyAxis.RightX, look ? 1 : 0); await Frames(1); } }
        foreach (var (chef, look) in new[] { (true, true), (true, false), (false, true) })
        {
            var label = $"{(chef ? "Chef's choice" : "Original REROLL")}, the page opened with the right stick {(look ? "held" : "at rest")}";
            try
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                await Open("UI_Collection_Top");
                await Until(() => Work.assetNiceCollection != null, "opened the collection"); await Frames(30);
                Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
                MonoScene.type = MonoScene.Type.CATEGORY; MonoScene.targetID = "OT_CTG_049";
                await Held(5, look);
                SceneManager.LoadScene("UI_Collection_Mono");
                for (int i = 0; i < 600 && SceneManager.GetActiveScene().name != "UI_Collection_Mono"; i++) await Held(1, look);
                things = Find<MonoScene>();
                for (int i = 0; i < 600 && (Get<int>(things, "_frameMaxIndex") < 6 || Get<bool>(things, "_loadedMode")); i++) await Held(1, look);
                await Held(60, look);
                var view = Get<U.UI.RawImage>(things, "_rImage_view");
                bool Shows() => view.texture != null && view.color.a == 1 && Get<FrameMono[]>(things, "_frameMonoS").All(frame => frame._rImage.enabled && frame._rImage.color.a == 1);
                var model = Get<U.GameObject>(things, "_viewerModel").transform;
                var turned = model.rotation;
                await Held(10, look);
                Check(Shows() == (chef || !look) && U.Quaternion.Angle(turned, model.rotation) > 5, $"{label}: the things are {(Shows() ? "shown" : "not shown")} after a second, and the viewer turns");
                await Held(10, false);
                float ago = U.Time.time;
                if (!Shows()) { await Until(Shows, "shown"); GD.Print($"    shown {U.Time.time - ago:0.0} s after the stick was let go"); }
            }
            catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
            pad.ReleaseAll(); await Frames(20);
        }
        Rewired.ReInput.DisconnectTestJoystick(joystick);
        await Frames(5);
    }

    /// The Size Chart and Locations: an object that is the head of a set is shown once it is caught itself. REROLL waits
    /// for its whole set, as in Categories, where the entry stands for the set.
    async Task Heads()
    {
        async Task Shows(bool chef, MonoScene.Type type, string id, bool caught, bool rest, bool wanted)
        {
            var label = $"{(chef ? "Chef's choice" : "Original REROLL")}, {type}: {id} {(caught ? "caught" : "not caught")}, the rest of its set {(rest ? "caught" : "not")}";
            try
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                await Open("UI_Collection_Top");
                await Until(() => Work.assetNiceCollection != null, "opened the collection"); await Frames(30);
                int head = Work.monoName.list.FindIndex(thing => thing.MONO_ID == id);
                Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
                for (int i = 0; i < Define.MONO_IDX_COUNT; i++)
                    if (!rest && SimulationNativeMethods.GetMonoDataConstParent(i) == head) Work.siGame.u8SwMonoCatch[i] = 0;
                Work.siGame.u8SwMonoCatch[head] = (byte)(caught ? 1 : 0);
                MonoScene.type = type;
                MonoScene.targetID = type == MonoScene.Type.SIZE ? $"UI_NIC_{MonoGroup.MonoGroupTable[head * 6 + 2] + 9:D3}" : $"UI_NIC_{MonoGroup.MonoGroupTable[head * 6 + 1] + 32:D3}";
                MonoScene.spotID_display = MonoScene.targetID;
                await Open("UI_Collection_Mono"); things = Find<MonoScene>();
                await Until(() => Get<int>(things, "_frameMaxIndex") > 0 && !Get<bool>(things, "_loadedMode"), "showed the things"); await Frames(30);
                var ids = Get<System.Collections.IList>(things, "_listMonoDisplay").Cast<object>().Select(thing => Get<string>(thing, "monoID")).ToList();
                int place = ids.IndexOf(id);
                if (place < 0) throw new Exception($"not among the {ids.Count} things of {MonoScene.targetID}");
                for (int page = 0; page < place / 20; page++) await Click("Button_R1");
                await Click(Frame(place % 20));
                var frame = Get<FrameMono[]>(things, "_frameMonoS")[place % 20];
                if (frame.monoID != id) throw new Exception($"{frame.monoID} stands at its place");
                var comment = Get<U.UI.Text>(things, type == MonoScene.Type.SIZE ? "_text_comment2" : "_text_comment").text;
                bool notYet = comment == Work.localKingText.GetLocaliseText("OT_CMM_1459", (int)Work.language);
                Check(frame.isSecretModel == !wanted && notYet == !wanted && (frame.nameMono != "") == wanted, $"{label}: {(frame.isSecretModel ? "?" : frame.nameMono)}, \"{comment.ReplaceLineEndings(" ")}\"");
            }
            catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        }
        foreach (var (type, id) in new[] { (MonoScene.Type.SIZE, "CRAYON14_B"), (MonoScene.Type.SPOT, "CRAYON14_B"), (MonoScene.Type.SPOT, "SHOGIBAN_C"), (MonoScene.Type.SPOT, "KOUGUBOX01_C") })
        {
            await Shows(true, type, id, caught: true, rest: false, wanted: true);
            await Shows(false, type, id, caught: true, rest: false, wanted: false);
        }
        await Shows(true, MonoScene.Type.SPOT, "KOUGUBOX01_C", caught: false, rest: true, wanted: false);
        await Shows(true, MonoScene.Type.SPOT, "KOUGUBOX01_C", caught: true, rest: true, wanted: true);
        // The other heads only stand for their set, and lie in neither list.
        var heads = Enumerable.Range(0, Define.MONO_IDX_COUNT).Select(SimulationNativeMethods.GetMonoDataConstParent).Where(head => head != 0).Distinct()
            .Where(head => MonoGroup.MonoGroupTable[head * 6 + 1] > 0 || MonoGroup.MonoGroupTable[head * 6 + 2] > 0).Select(head => Work.monoName.list[head].MONO_ID).OrderBy(name => name, StringComparer.Ordinal);
        Check(string.Join(" ", heads) == "CRAYON14_B KOUGUBOX01_C SHOGIBAN_C", "these three are all the heads in the Size Chart and Locations: " + string.Join(" ", heads));
    }

    /// The row of trees on the size screen: canvas units a second, and where it comes back on the other side.
    async Task Trees()
    {
        async Task<(float speed, float limit)> Row(bool chef, Vector2I? resolution, int way = 1)
        {
            GameSettings.Set("preset", chef ? "chef" : "original");
            WindowService.SetExclusiveResolution(resolution);
            try
            {
                await Open("UI_Collection_Size");
                if (resolution is { } wanted && U.Screen.width != wanted.X) throw new Exception($"the game's screen is {U.Screen.width} wide");
                var scene = Find<SizeScene>(); var trees = Get<U.GameObject>(scene, "_go_trees").transform; var hand = Get<U.RectTransform>(scene, "_cursor");
                var probe = new U.GameObject("Probe").AddComponent<EachFrame>();
                float moved = 0, seconds = 0, last = float.NaN, limit = float.NaN;
                probe.Run = () =>
                {
                    float x = trees.localPosition.x;
                    if ((x - last) * way < -100) limit = last * way; // it came back on the other side
                    else if (!float.IsNaN(last)) { moved += (x - last) * way; seconds += U.Time.deltaTime; }
                    last = x;
                    hand.localPosition = new U.Vector3(-3000 * way, hand.localPosition.y, 0); // held at the left edge, or the right
                };
                await Frames(60);
                float speed = moved / seconds;
                trees.localPosition = new U.Vector3(3000 * way, trees.localPosition.y, trees.localPosition.z); last = float.NaN;
                await Until(() => !float.IsNaN(limit), "came round");
                probe.Run = null;
                return (speed, limit);
            }
            finally { WindowService.SetExclusiveResolution(null); await Frames(5); }
        }
        static bool Near(float a, float b, float by) => Math.Abs(a - b) <= Math.Abs(b) * by;
        foreach (bool chef in new[] { true, false })
        {
            var small = await Row(chef, new Vector2I(1280, 720)); var large = await Row(chef, new Vector2I(3840, 2160));
            Check(chef ? Near(large.speed, small.speed, .05f) : Near(large.speed * 3, small.speed, .05f), $"{(chef ? "Chef's choice" : "Original REROLL")}: the trees run {small.speed:0} 1280 wide and {large.speed:0} 3840 wide");
            Check(chef ? Near(large.limit, small.limit, .03f) : large.limit > small.limit + 1100, $"{(chef ? "Chef's choice" : "Original REROLL")}: they come round at {small.limit:0} and {large.limit:0}");
            if (!chef) continue;
            var back = await Row(chef, new Vector2I(3840, 2160), -1);
            Check(Near(back.speed, small.speed, .05f) && Near(back.limit, small.limit, .03f), $"Chef's choice: the other way they run {back.speed:0} 3840 wide and come round at {back.limit:0}");
        }
    }

    sealed class EachFrame : U.MonoBehaviour
    {
        public Action Run;
        void Update() => Run?.Invoke();
    }
}
#else
namespace KatamariReroll.Tests;
public partial class CollectionClicksContract : Godot.Node { }
#endif
