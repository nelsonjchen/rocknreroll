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

/// The Collection's hand, which glides after the mouse pointer, in REROLL's own scenes. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/collection_hand_contract.tscn
/// - The menu, Locations and the Size Chart: in Chef's choice a click opens what lies under the pointer, also while the
///   hand is still on its way. In Original REROLL it opens what the hand is on.
/// - The Photo Album: the same for picking a photo up, putting it down and throwing it into the fire.
/// - Locations on a screen wider than 16:9: the hand is where it was after an area's page.
/// - An area's list left with a direction held: in Chef's choice a held direction runs along it again the next time.
public partial class CollectionHandContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T Find<T>() where T : U.Component => SceneManager.GetActiveScene().GetRootGameObjects()
        .Select(root => root.GetComponentInChildren<T>(true)).FirstOrDefault(found => found != null) ?? throw new Exception("no " + typeof(T).Name);

    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Frames(1))
            if (clock.Elapsed.TotalSeconds > 30) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
    }
    async Task Open(string scene)
    {
        SceneManager.LoadScene(scene);
        await Until(() => SceneManager.GetActiveScene().name == scene && EventSystem.current != null, "opened " + scene);
        await Frames(20);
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
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => SceneManager.GetActiveScene().name == "Title2" && EventSystem.current != null, "the title");
            await Frames(30);
            Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
            Work.siGame.u8GetAllItem = 1; Work.u8Sw1stPhoto = 1;
            foreach (var mission in Work.siMission) mission.u16ClearCount = 1;

            foreach (bool chef in new[] { true, false })
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                foreach (var page in new[] { "UI_Collection_Top", "UI_Collection_Spot", "UI_Collection_Size" })
                {
                    await Click(chef, page, Way.Waits);
                    await Click(chef, page, Way.Moving);
                    if (chef) await Click(chef, page, Way.AtOnce);
                    if (chef) await Click(chef, page, Way.Back);
                    await Click(chef, page, Way.Beside);
                    if (chef) await Click(chef, page, Way.Moving, rate: 240);
                    if (chef) await Click(chef, page, Way.Moving, rate: 25);
                    await Click(chef, page, Way.Stick);
                }
                await Edge(chef);
                if (chef) await Leave();
                if (chef) await Reshaped();
                foreach (var way in new[] { Way.Waits, Way.Moving, Way.Beside, Way.Stick }) await Album(chef, way);
                if (chef) foreach (var way in new[] { Way.AtOnce, Way.Back }) await Album(chef, way);
                if (chef) await Album(chef, Way.Moving, rate: 240);
                if (chef) await Album(chef, Way.Moving, rate: 25);
                await AreaBack(chef, new Vector2I(1680, 720));
                await AreaBack(chef, new Vector2I(1280, 720));
                await HeldBack(chef);
            }
            if (failures == 0) GD.Print($"collection-hand-contract: PASS {checks}");
            else { GD.PrintErr($"collection-hand-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("collection-hand-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- The mouse

    static void Send(InputEvent input) { using (input) Input.ParseInputEvent(input); Input.FlushBufferedEvents(); }
    Vector2 OnWindow(U.Vector2 point)
    {
        var size = GetViewport().GetVisibleRect().Size;
        return GetViewport().GetFinalTransform() * new Vector2(point.x / U.Screen.width * size.X, size.Y - point.y / U.Screen.height * size.Y); // the headless window is tiny
    }
    void Point(U.Vector2 point) { var at = OnWindow(point); Send(new InputEventMouseMotion { Position = at, GlobalPosition = at }); }
    async Task Button(U.Vector2 point)
    {
        var at = OnWindow(point);
        foreach (bool pressed in new[] { true, false })
        {
            Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = at, GlobalPosition = at }); await Frames(3);
        }
    }

    /// Waits: the hand has arrived. Moving: two frames after the pointer went there; Back: the same
    /// from right to left. AtOnce: the pointer goes there with the click, as a finger does. Beside: to a place with nothing.
    /// Stick: the hand was moved by the stick, and the pointer lies on something else.
    enum Way { Waits, Moving, AtOnce, Back, Beside, Stick }

    async Task Click(bool chef, string page, Way way, int rate = 60)
    {
        string label = $"{(chef ? "Chef's choice" : "Original REROLL")}, {page}, {way}{(rate == 60 ? "" : $" at {rate} fps")}";
        try
        {
            NiceCollection.isInitCursorPos = true;
            SpotScene._returnSelectedSpotPointIndex = SizeScene._returnSelectedSpotPointIndex = -1; SizeScene.selectSizePointName = "";
            await Open(page);
            U.MonoBehaviour scene = page switch { "UI_Collection_Top" => Find<NiceCollection>(), "UI_Collection_Spot" => Find<SpotScene>(), _ => Find<SizeScene>() };
            if (scene is NiceCollection) await Until(() => Get<bool>(scene, "_canUpdate"), "the menu ready");
            await Frames(60);
            IPoint On() => scene switch { NiceCollection => Get<SelectPoint>(scene, "_selectedPoint"), SpotScene => Get<SpotPoint>(scene, "_spotPointSelect"), _ => Get<SizePoint>(scene, "_sizePointSelect") };
            var hand = Get<U.RectTransform>(scene, scene is SizeScene ? "_cursor" : "_rectCursor");
            var canvas = hand.GetComponentInParent<U.Canvas>().rootCanvas;
            U.Vector2 Screen(IPoint point)
            {
                var box = point.GetComponent<U.BoxCollider2D>();
                var at = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, point.transform.TransformPoint(box.offset));
                return new(at.x, at.y);
            }
            // Those inside the screen, from left to right.
            var points = scene.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<IPoint>())
                .Where(point => point.GetComponent<U.BoxCollider2D>().enabled && Screen(point) is var at && at.x > U.Screen.width * .2f && at.x < U.Screen.width * .8f && at.y > U.Screen.height * .1f && at.y < U.Screen.height * .9f)
                .OrderBy(point => Screen(point).x).ToArray();
            if (points.Length < 2) throw new Exception($"only {points.Length} entries on the screen");
            IPoint from = points[way == Way.Back ? ^1 : 0], to = points[way == Way.Back ? 0 : ^1];
            Point(U.Vector2.one); await Frames(2); // the pointer has to move for the hand to come
            Point(Screen(from));
            await Until(() => On() == from, "the hand on " + from.name);
            await Frames(60);
            if (On() != from) throw new Exception("the hand left " + from.name);

            U.Time.captureFramerate = rate;
            var aim = Screen(to);
            if (way == Way.Stick)
            {
                // The pointer goes to the other one, the hand back to the first by the stick: a nudge there, then rest.
                Point(aim); await Frames(2);
                pad.SetAxis(JoyAxis.LeftX, .5f); await Frames(2); pad.SetAxis(JoyAxis.LeftX, 0);
                await Frames(20);
                if (On() != from) throw new Exception("the stick left " + from.name);
            }
            if (way == Way.Beside)
            {
                // A corner well away from every entry, by the hand's own size.
                aim = new[] { new U.Vector2(.97f, .97f), new(.97f, .03f), new(.5f, .03f), new(.5f, .97f) }.Select(at => new U.Vector2(at.x * U.Screen.width, at.y * U.Screen.height))
                    .OrderByDescending(at => points.Min(point => (Screen(point) - at).magnitude)).First();
            }
            if (way is not (Way.Stick or Way.AtOnce)) { Point(aim); await Frames(way == Way.Waits ? 180 : 2); }
            if (way == Way.Waits && On() != to) throw new Exception($"after three seconds the hand is on {On()?.name ?? "nothing"}, not on {to.name}");
            if (way is Way.Moving or Way.Back or Way.Beside && On() != from) throw new Exception("the hand is there already");

            // What it opens is what the page itself has chosen when it stops taking input.
            string chosen = null, at0 = from.name, at1 = to.name; // the page may be gone by then
            var watch = new U.GameObject("Watch").AddComponent<EachFrame>();
            watch.Run = () => { if (chosen == null && Get<bool>(scene, "isDecide")) chosen = (scene is SpotScene ? Get<SpotPoint>(scene, "_spotPointDecide") : On()).name; };
            await Button(aim);
            U.Time.captureFramerate = 60;
            await Frames(8);
            watch.Run = null;
            var wanted = way switch { Way.Waits => at1, Way.Moving or Way.Back or Way.AtOnce => chef ? at1 : at0, Way.Beside => chef ? null : at0, _ => at0 };
            Check(chosen == wanted, $"{label}: a click opens {chosen ?? "nothing"}, wanted {wanted ?? "nothing"}");
            if (chosen == null) Check(hand.GetComponent<Cursor>().enabled, $"{label}: the hand still follows");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        finally { U.Time.captureFramerate = 60; }
    }

    sealed class EachFrame : U.MonoBehaviour
    {
        public Action Run;
        void LateUpdate() => Run?.Invoke();
    }

    /// The Size Chart's trees go by while the pointer lies at the screen's edge, also after a click there.
    async Task Edge(bool chef)
    {
        string label = (chef ? "Chef's choice" : "Original REROLL") + ", the Size Chart's edge";
        try
        {
            SizeScene._returnSelectedSpotPointIndex = -1; SizeScene.selectSizePointName = "";
            await Open("UI_Collection_Size");
            var trees = Get<U.GameObject>(Find<SizeScene>(), "_go_trees").transform;
            var edge = new U.Vector2(U.Screen.width * .995f, U.Screen.height * .97f); // above the trees
            async Task<int> Moved() // in how many of 30 frames
            {
                int moved = 0;
                for (int i = 0; i < 30; i++) { float from = trees.position.x; await Frames(1); if (trees.position.x != from) moved++; }
                return moved;
            }
            Point(edge); await Frames(240);
            int before = await Moved();
            await Button(edge);
            int after = await Moved();
            Check(before > 25 && after > 25, $"{label}: the trees go by in {before} of 30 frames before a click and in {after} after it");

            // Further down the trees come by under the hand, which the page keeps a little inside the edge: the lit one opens.
            await Open("UI_Collection_Size");
            var scene = Find<SizeScene>();
            SizePoint Lit() => Get<SizePoint>(scene, "_sizePointSelect");
            var tree = scene.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<SizePoint>()).First(point => point.GetComponent<U.BoxCollider2D>().enabled);
            var canvas = tree.GetComponentInParent<U.Canvas>().rootCanvas;
            var height = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, tree.transform.TransformPoint(tree.GetComponent<U.BoxCollider2D>().offset)).y;
            var beside = new U.Vector2(U.Screen.width * .998f, height);
            Point(U.Vector2.one); await Frames(2);
            Point(beside); await Frames(180);
            await Until(() => Lit() == null, "a gap between the trees");
            await Until(() => Lit() != null, "a tree under the hand");
            string lit = Lit().name, chosen = null;
            var watch = new U.GameObject("Watch").AddComponent<EachFrame>();
            watch.Run = () => { if (chosen == null && Get<bool>(scene, "isDecide")) chosen = Lit()?.name; };
            await Button(beside);
            await Frames(8);
            watch.Run = null;
            Check(chosen == lit, $"{label}: a click there opens {chosen ?? "nothing"}, lit was {lit}");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
    }

    /// Cancel while a click still brings the hand to the pointer: the menu is left, once, and the click opens nothing.
    async Task Leave()
    {
        const string label = "Chef's choice, the menu left in the frame after a click";
        try
        {
            NiceCollection.isInitCursorPos = true;
            await Open("UI_Collection_Top");
            var scene = Find<NiceCollection>();
            await Until(() => Get<bool>(scene, "_canUpdate"), "the menu ready");
            await Frames(60);
            Point(U.Vector2.one); await Frames(180);
            var middle = new U.Vector2(U.Screen.width * .5f, U.Screen.height * .5f);
            bool opened = false;
            var watch = new U.GameObject("Watch").AddComponent<EachFrame>();
            watch.Run = () => opened |= Get<bool>(scene, "isDecide");
            var at = OnWindow(middle);
            Point(middle);
            Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = at, GlobalPosition = at });
            await Frames(1);
            bool coming = !Get<U.RectTransform>(scene, "_rectCursor").GetComponent<Cursor>().enabled;
            pad.SetButton(JoyButton.B, true);
            await Until(() => opened || !Get<bool>(scene, "_canUpdate"), "the menu left");
            Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at, GlobalPosition = at });
            pad.SetButton(JoyButton.B, false); pad.EndFrame();
            await Until(() => { opened |= scene != null && Get<bool>(scene, "isDecide"); return SceneManager.GetActiveScene().name != "UI_Collection_Top"; }, "the planet");
            Check(coming && !opened && SceneManager.GetActiveScene().name == "UI_MainMenu", $"{label}: it goes to {SceneManager.GetActiveScene().name}, the hand {(coming ? "on its way" : "at rest")}, an entry {(opened ? "opened" : "not opened")}");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        finally { pad.SetButton(JoyButton.B, false); }
    }

    /// A tree opened by a click at the screen's edge while the row goes by, and the window changed on its page: the row is back where it was.
    async Task Reshaped()
    {
        const string label = "Chef's choice, a tree clicked at the edge, the window changed on its page";
        var size = GetTree().Root.Size;
        try
        {
            SizeScene._returnSelectedSpotPointIndex = -1; SizeScene.selectSizePointName = "";
            await Open("UI_Collection_Size");
            var scene = Find<SizeScene>();
            var trees = Get<U.GameObject>(scene, "_go_trees").transform;
            SizePoint Lit() => Get<SizePoint>(scene, "_sizePointSelect");
            var tree = scene.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<SizePoint>()).First(point => point.GetComponent<U.BoxCollider2D>().enabled);
            var canvas = tree.GetComponentInParent<U.Canvas>().rootCanvas;
            var height = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, tree.transform.TransformPoint(tree.GetComponent<U.BoxCollider2D>().offset)).y;
            var beside = new U.Vector2(U.Screen.width * .998f, height);
            Point(U.Vector2.one); await Frames(2);
            Point(beside); await Frames(180);
            await Until(() => Lit() == null, "a gap between the trees");
            await Until(() => Lit() != null, "a tree under the hand");
            U.Vector3 was = default;
            var watch = new U.GameObject("Watch").AddComponent<EachFrame>();
            watch.Run = () => { if (scene != null && Get<bool>(scene, "isDecide")) was = trees.localPosition; };
            await Button(beside);
            await Until(() => SceneManager.GetActiveScene().name == "UI_Collection_Mono", "the tree's page");
            await Frames(60);
            GetTree().Root.Size = new Vector2I(1280, 800);
            WindowService.SetExclusiveResolution(null);
            await Frames(10);
            pad.SetButton(JoyButton.B, true); await Frames(4); pad.SetButton(JoyButton.B, false); pad.EndFrame();
            await Until(() => SceneManager.GetActiveScene().name == "UI_Collection_Size", "the way back");
            var now = Get<U.GameObject>(Find<SizeScene>(), "_go_trees").transform.localPosition; // before the pointer moves the row on
            Check(was != default && (now - was).magnitude < 30, $"{label}: the row stood at {was.x:0.0}, {was.y:0.0} and is back at {now.x:0.0}, {now.y:0.0}");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        finally { GetTree().Root.Size = size; await Frames(10); }
    }

    static void Photo(int at)
    {
        using var picture = Image.CreateEmpty(64, 36, false, Image.Format.Rgb8);
        picture.Fill(Colors.Blue);
        var bytes = picture.SaveJpgToBuffer(); var game = Work.siGame;
        Array.Clear(game.memoryPhoto[at]);
        if (at < 6) Array.Copy(bytes, game.memoryPhoto[at], bytes.Length);
        game.memoryPhotoSize[at] = at < 6 ? bytes.Length : 0;
        "261227".CopyTo(0, game.memoryPhotoDate[at], 0, 6);
    }

    /// A photo of the album picked up, put down on an empty place, picked up again and taken to the fire, a click each time.
    async Task Album(bool chef, Way way, int rate = 60)
    {
        string label = $"{(chef ? "Chef's choice" : "Original REROLL")}, the Photo Album, {way}{(rate == 60 ? "" : $" at {rate} fps")}";
        try
        {
            Array.Clear(Work.siGame.newPhotoSize);
            for (int i = 0; i < Work.siGame.memoryPhoto.Length; i++) Photo(i);
            await Open("UI_Collection_Memory");
            var scene = Find<MemoryScene>();
            await Frames(30);
            var hand = Get<U.RectTransform>(scene, "_rectCursor");
            var canvas = hand.GetComponentInParent<U.Canvas>().rootCanvas;
            var places = Get<MemoryPoint[]>(scene, "_memoryPoints");
            var fire = scene.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MemoryPoint>()).First(point => point.IsDeleter());
            var held = Get<U.UI.Image>(scene, "_image_attachPhoto");
            U.Vector2 Screen(MemoryPoint point)
            {
                var at = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, point.transform.TransformPoint(point.GetComponent<U.BoxCollider2D>().offset));
                return new(at.x, at.y);
            }
            // The hand rests on `from`, then a click at `to`.
            async Task Press(MemoryPoint from, MemoryPoint to)
            {
                U.Time.captureFramerate = 60;
                Point(U.Vector2.one); await Frames(2);
                Point(Screen(from)); await Frames(240);
                if (scene._memoryPointSelect != from) throw new Exception($"the hand is on {scene._memoryPointSelect?.name ?? "nothing"}, not on {from.name}");
                U.Time.captureFramerate = rate;
                var aim = to != null ? Screen(to) : new U.Vector2(U.Screen.width * .5f, U.Screen.height * .97f);
                if (way == Way.Stick)
                {
                    Point(aim); await Frames(2);
                    pad.SetAxis(JoyAxis.LeftX, .5f); await Frames(2); pad.SetAxis(JoyAxis.LeftX, 0);
                    await Frames(20);
                }
                else if (way != Way.AtOnce) { Point(aim); await Frames(way == Way.Waits ? 240 : rate < 60 ? 1 : 2); }
                if (way != Way.Waits && scene._memoryPointSelect != from) throw new Exception("the hand is there already");
                await Button(aim);
                await Frames(Math.Max(8, rate / 10)); // two physics steps, 30 a second
            }
            var full = places.Where(place => !place.IsEmpty()).OrderBy(place => Screen(place).x).ToArray();
            var free = places.Where(place => place.IsEmpty()).OrderByDescending(place => (Screen(place) - Screen(full[0])).magnitude).First();
            MemoryPoint first = full[way == Way.Back ? ^1 : 0], last = full[way == Way.Back ? 0 : ^1];
            bool there = way is Way.Waits || chef && way is not Way.Stick; // the click counts where the pointer is
            await Press(first, way == Way.Beside ? null : last);
            var taken = first.IsEmpty() ? first : last.IsEmpty() ? last : null;
            var wanted = way == Way.Beside && chef ? null : there ? last : first;
            Check(taken == wanted && held.enabled == (wanted != null), $"{label}: a click takes {taken?.name ?? "nothing"}, wanted {wanted?.name ?? "nothing"}");
            if (hand.GetComponent<Cursor>().enabled != true) Check(false, $"{label}: the hand no longer follows");
            if (taken == null || way is not (Way.Waits or Way.Moving)) return;
            // Held: put down on an empty place, from over another photo. Original REROLL changes it for the one under the hand.
            var other = full.First(place => place != taken);
            await Press(other, free);
            Check(free.IsEmpty() == !there && held.enabled == !there, $"{label}: a click with it in hand {(free.IsEmpty() ? "does not put it down there" : "puts it down there")}");
            if (!there) return;
            await Press(other, free);
            Check(free.IsEmpty() && held.enabled, $"{label}: taken up again");
            await Press(other, fire);
            bool asks = Get<UIDialogYesNo2>(scene, "_uiDialogYesNo_delete").gameObject.activeInHierarchy;
            Check(asks && !other.IsEmpty() && !hand.GetComponent<Cursor>().enabled, $"{label}: at the fire {(asks ? "the game asks, with the hand held still" : "nothing is asked")}");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        finally { U.Time.captureFramerate = 60; }
    }

    /// Locations: an area opened, then the page of one of its places and back.
    async Task AreaBack(bool chef, Vector2I shape)
    {
        string label = $"{(chef ? "Chef's choice" : "Original REROLL")}, Locations at {shape.X} x {shape.Y}";
        var size = GetTree().Root.Size;
        try
        {
            GetTree().Root.Size = shape; WindowService.SetExclusiveResolution(null);
            await Until(() => U.Screen.width * shape.Y == U.Screen.height * shape.X, "the shape");
            await Open("UI_Collection_Top"); // forgets the area
            await Open("UI_Collection_Spot");
            var map = Find<SpotScene>();
            var hand = Get<U.RectTransform>(map, "_rectCursor");
            var area = Get<SpotPoint[]>(map, "_spotPointS")[2];
            hand.position = area.transform.TransformPoint(area.GetComponent<U.BoxCollider2D>().offset);
            await Until(() => Get<SpotPoint>(map, "_spotPointSelect") == area, "the hand on the area");
            await Frames(30);
            U.Vector3 was = default;
            var watch = new U.GameObject("Watch").AddComponent<EachFrame>();
            watch.Run = () => { if (map != null && Get<bool>(map, "isDecide")) was = hand.localPosition; };
            pad.SetButton(JoyButton.A, true); await Frames(4); pad.SetButton(JoyButton.A, false); pad.EndFrame();
            await Until(() => SpotScene._returnSelectedSpotPointIndex == 2, "the area opened");
            await Open("UI_Collection_Mono");
            await Open("UI_Collection_Spot"); // as Back does there
            var now = Get<U.RectTransform>(Find<SpotScene>(), "_rectCursor").localPosition;
            Check(was != default && (now - was).magnitude < 3, $"{label}: the hand was at {was.x:0}, {was.y:0} and is back at {now.x:0}, {now.y:0}");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        finally { pad.SetButton(JoyButton.A, false); SpotScene._returnSelectedSpotPointIndex = -1; GetTree().Root.Size = size; WindowService.SetExclusiveResolution(null); await Frames(10); }
    }

    // ---- An area's list

    async Task HeldBack(bool chef)
    {
        string label = (chef ? "Chef's choice" : "Original REROLL") + ", an area's list";
        try
        {
            Array.Clear(SpotDetail.saveSelectable);
            SpotScene._returnSelectedSpotPointIndex = 2; // opens the last area, with the longest list
            await Open("UI_Collection_Spot");
            var map = Find<SpotScene>();
            var area = Get<U.GameObject[]>(map, "_goSpots")[2];
            var list = area.GetComponentInChildren<SpotDetail>(true);
            int number = Get<int>(list, "areaNo");
            async Task<int> Hold(int frames)
            {
                int moves = 0, last = SpotDetail.saveSelectable[number];
                pad.SetButton(JoyButton.DpadDown, true);
                for (int i = 0; i < frames; i++)
                {
                    await Frames(1);
                    if (SpotDetail.saveSelectable[number] != last) { moves++; last = SpotDetail.saveSelectable[number]; }
                }
                return moves;
            }
            async Task Release() { pad.SetButton(JoyButton.DpadDown, false); pad.EndFrame(); await Frames(10); }
            await Frames(30);
            int first = await Hold(90);
            Check(first >= 3, $"{label}: a held direction moves {first} places");
            pad.SetButton(JoyButton.B, true); await Frames(3); pad.SetButton(JoyButton.B, false); // Back, with the direction still held
            await Until(() => !area.activeSelf, "the list closed");
            await Release();
            Get<U.GameObject>(map, "_go_SpotSceneMain").SetActive(false); area.SetActive(true); // as ChangeEffect opens it
            await Frames(30);
            if (chef) Check(SpotDetail.saveSelectable[number] == 0, $"{label}: opened again, it starts at the top, and nothing moves by itself ({SpotDetail.saveSelectable[number]})");
            int again = await Hold(90);
            await Release();
            Check(chef ? again >= 3 : again == 1, $"{label}: opened again, it moves {again}");
        }
        catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
        finally { pad.SetButton(JoyButton.DpadDown, false); pad.SetButton(JoyButton.B, false); SpotScene._returnSelectedSpotPointIndex = -1; }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class CollectionHandContract : Godot.Node { }
#endif
