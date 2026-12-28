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
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The first visit's save card and the Collection's pages on screens taller than 16:9, with the game itself. HOME must
/// be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/tall_page_contract.tscn -- --start-mission planet
/// - The ground and the card reach the screen's lower edge, the great trees and the card its upper one.
/// - Only the added strip leaves the 16:9 box: the ground itself, which the prompts are on, is where it is at 16:9.
/// - What stands on a page's ground (tree, fire, flowers, Prince) stands on it at every shape.
/// - Where the bar goes to the screen's edge (the objects), what is on it goes along: the Prince, and the << and >> to click.
/// - A page opened at 4:3 looks the same after the window has been every other shape.
/// It logs where every picture of a page is, for comparing builds: at 16:9 and wider nothing may differ. With
/// KATAMARI_WIDE_PREVIEW=0 it only logs. In a window, KATAMARI_SHOTS=folder also saves the pages at
/// every shape.
public partial class TallPageContract : Node
{
    static readonly Vector2I Wide = new(1920, 1080), Mac = new(1728, 1080), Laptop = new(1620, 1080), Old = new(1440, 1080), Ultra = new(2560, 1080);
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static bool Headless => DisplayServer.GetName() == "headless";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;

    /// A page: the pictures that must fill the screen downward and upward, and the ones that stand on its ground.
    sealed record Page(string Name, string Scene, string[] Down, string[] Up, string[] Stand);

    static readonly Page[] pages =
    {
        new("menu", "UI_Collection_Top", new[] { "ground" }, new[] { "tree" }, new[] { "tree" }),
        new("album", "UI_Collection_Memory", new[] { "guide_bar" }, new[] { "tree" }, new[] { "tree", "fire" }),
        new("sizes", "UI_Collection_Size", new[] { "RawImage (1)" }, Array.Empty<string>(), new[] { "tree1" }),
        new("locations", "UI_Collection_Spot", new[] { "guide_bar" }, Array.Empty<string>(), new[] { "back_hana" }),
        new("location", "UI_Collection_Spot", new[] { "guide_bar" }, Array.Empty<string>(), new[] { "prince" }),
        new("names", "UI_Collection_Name", new[] { "guide_bar" }, Array.Empty<string>(), new[] { "prince" }),
    };

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    readonly Rewired.TouchGamepad pad = new();

    public override void _Process(double delta)
    {
        // Nothing draws a headless game, and macOS stops drawing a covered window.
        Callable.From(() => RenderingServer.ForceDraw()).CallDeferred();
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
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (Headless) Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");

            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded && House() != null, "the planet");
            await Frames(120);
            await Each("card", () => Card("card"));
            await Each("autosave card", AutosaveCard);
            Photos();
            foreach (var page in pages) await Each(page.Name, () => Collection(page));
            await Each("categories", Categories);
            await Each("objects", Objects);

            if (failures == 0) GD.Print($"tall-page-contract: PASS {checks}");
            else { GD.PrintErr($"tall-page-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("tall-page-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// One page that breaks must not cost the others.
    async Task Each(string name, Func<Task> page)
    {
        try { await page(); }
        catch (Exception e) { Check(false, $"{name}: {e.Message}"); }
    }

    // ---- Driving the game

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, double seconds = 90)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            await Frames(1);
        }
        await Frames(2);
    }

    /// The desktop may refuse a window the size: that is said, and the page is checked at the size it has.
    async Task Shape(Vector2I size)
    {
        if (Headless) GetTree().Root.Size = size; else DisplayServer.WindowSetSize(size);
        await Frames(12);
        if (!Headless) GD.Print($"[window] asked for {size}, has {DisplayServer.WindowGetSize()}");
        else if (AspectSettings.WidePreview && Math.Abs((float)U.Screen.width / U.Screen.height - (float)size.X / size.Y) > .003f)
            throw new Exception($"the screen is {U.Screen.width}x{U.Screen.height}, not {size}");
    }

    async Task Shot(string name)
    {
        if (Headless || string.IsNullOrEmpty(Shots)) return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, $"{name}-{picture.GetWidth()}x{picture.GetHeight()}.png"));
    }

    /// Plain coloured pictures in every place of the album, and three new ones.
    static void Photos()
    {
        var game = Work.siGame;
        Work.u8Sw1stPhoto = 1;
        for (int i = 0; i < game.newPhotoSize.Length + game.memoryPhotoSize.Length; i++)
        {
            bool fresh = i < game.newPhotoSize.Length;
            int at = fresh ? i : i - game.newPhotoSize.Length;
            using var image = Image.CreateEmpty(CameraShooter.WIDTH, CameraShooter.HEIGHT, false, Image.Format.Rgb8);
            image.Fill(Color.FromHsv(i / 15f, .5f, .9f));
            var data = image.SaveJpgToBuffer(.8f);
            Array.Copy(data, fresh ? game.newPhoto[at] : game.memoryPhoto[at], data.Length);
            (fresh ? game.newPhotoSize : game.memoryPhotoSize)[at] = data.Length;
            $"2612{i + 1:00}".CopyTo(0, fresh ? game.newPhotoDate[at] : game.memoryPhotoDate[at], 0, 6);
        }
    }

    // ---- What is where

    /// How far the screen reaches up and down from its middle, in the canvas's units: wider ones keep REROLL's 1080.
    static float Edge => Math.Max(540, 960f * U.Screen.height / U.Screen.width);
    /// REROLL's own bar in the size chart ends .2 above the edge at 16:9.
    const float Near = .25f;

    static (float Left, float Bottom, float Right, float Top) Span(U.RectTransform t)
    {
        var corners = new U.Vector3[4];
        t.GetWorldCorners(corners);
        var root = t.GetComponentInParent<U.Canvas>().rootCanvas.transform;
        U.Vector3 low = root.InverseTransformPoint(corners[0]), high = root.InverseTransformPoint(corners[2]);
        return (low.x, low.y, high.x, high.y);
    }

    /// A picture with what the port adds to its edges.
    static (float Bottom, float Top) Whole(U.RectTransform picture)
    {
        var parts = picture.GetComponentsInChildren<U.UI.RawImage>().Where(i => i.name == "WideStrip").Select(i => Span(i.rectTransform)).Append(Span(picture)).OrderBy(s => s.Bottom).ToArray();
        for (int i = 1; i < parts.Length; i++)
            if (Math.Abs(parts[i].Bottom - parts[i - 1].Top) > .5f) throw new Exception($"{picture.name} has a gap at {parts[i - 1].Top:0.#} to {parts[i].Bottom:0.#}");
        return (parts[0].Bottom, parts[^1].Top);
    }

    /// Where every picture and text of a scene is, but for what moves by itself or with the player.
    static string[] Places(U.Transform under) => under.GetComponentsInChildren<U.UI.Graphic>()
        .Where(g => g.isActiveAndEnabled && !Name(g.transform).Contains("ursor") && g.name != "hana_window" && g.GetComponentInParent<U.Animator>() == null)
        .Select(g => { var s = Span(g.rectTransform); return $"{Name(g.transform)} {s.Left:0.#},{s.Bottom:0.#} {s.Right:0.#},{s.Top:0.#}"; }).ToArray();

    static string Name(U.Transform t) => t.parent == null ? t.name : Name(t.parent) + "/" + t.name;

    static void Log(string page, string[] places)
    {
        foreach (var place in places) GD.Print($"[place] {page} {U.Screen.width}x{U.Screen.height} {place}");
    }

    /// The page at every shape, opened at 4:3 and back there at the end.
    async Task Shapes(string name, U.Transform under, Action<string> check)
    {
        string[] opened = null;
        foreach (var size in new[] { Old, Laptop, Mac, Ultra, Wide, Old })
        {
            await Shape(size);
            var places = Places(under);
            var has = Headless ? size : DisplayServer.WindowGetSize();
            string at = $"{name} {has.X}x{has.Y}";
            if (opened != null && size == Old)
            {
                var moved = places.Except(opened).Select(p => p.Split('/').Last()).ToArray();
                Check(places.Length == opened.Length && moved.Length == 0, $"{at}: as it was opened, after the other shapes {string.Join("; ", moved)}");
                continue;
            }
            opened ??= places;
            Log(name, places);
            if (!AspectSettings.WidePreview) { Check(places.All(p => !p.Contains("WideStrip")), $"{at}: REROLL's page"); continue; }
            if (size.X * 9 >= size.Y * 16) Check(places.All(p => !p.Contains("WideStrip")), $"{at}: nothing is added");
            check(at);
            await Shot(name);
        }
    }

    // ---- The pages

    static UIOujiStar House() => SceneManager.GetSceneByName("UI_OujiStar") is { isLoaded: true } scene
        ? scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<UIOujiStar>(true)).FirstOrDefault() : null;

    /// The card while autosave has a slot: it tells of autosave.
    async Task AutosaveCard()
    {
        var slot = typeof(SaveFlow).GetField("playedSlot", BindingFlags.Static | BindingFlags.NonPublic);
        var before = slot.GetValue(null);
        slot.SetValue(null, 0);
        try
        {
            if (SaveFlow.AutosaveSlot != 0) throw new Exception("autosave is off");
            await Card("autosave card");
        }
        finally { slot.SetValue(null, before); }
    }

    async Task Card(string name)
    {
        await Shape(Old);
        var house = House();
        var card = (U.GameObject)typeof(UIOujiStar).GetField("_save_caution", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(house);
        // OujiStarCharacter, on the first visit.
        SingletonMonoBehaviour<GlobalWork>.Instance.StartCoroutine(house.SaveLoadDescription());
        await Until(() => card.activeInHierarchy, "the save card");
        Check(name == "card" == (card.transform.Find("Text_flower") == null), $"{name}: its own words");
        await Shapes(name, card.transform, at =>
        {
            var (bottom, top) = Whole((U.RectTransform)card.transform.Find("Image"));
            Check(bottom <= -Edge + Near && top >= Edge - Near, $"{at}: the card is {bottom:0.#} to {top:0.#}, the screen {-Edge:0.#} to {Edge:0.#}");
        });
        card.SetActive(false);
    }

    async Task Collection(Page page)
    {
        await Shape(Old);
        // SpotScene opens a location's own page itself, as after a look at one of its objects.
        SpotScene._returnSelectedSpotPointIndex = page.Name == "location" ? 0 : -1;
        SceneManager.LoadScene(page.Scene);
        await Until(() => SceneManager.GetActiveScene().name == page.Scene, page.Scene);
        await Frames(90);
        // The planet's talk was never held, so its empty box and dim are still up: not in the pictures.
        if (Work.objMessage != null) Work.objMessage.SetActive(false);
        var under = SceneManager.GetActiveScene().GetRootGameObjects().First(o => o.name == "Canvas").transform;
        var grounds = new List<(string At, string Place)>();
        await Shapes(page.Name, under, at =>
        {
            U.RectTransform Find(string name) => under.GetComponentsInChildren<U.RectTransform>().FirstOrDefault(t => t.name == name);
            foreach (var name in page.Down)
            {
                float bottom = Whole(Find(name)).Bottom;
                Check(bottom <= -Edge + Near, $"{at}: {name} goes down to {bottom:0.#}, the screen to {-Edge:0.#}");
            }
            // The menu's hill: rows of its own, which go on round its rings, not its last one pulled down into stripes.
            if (page.Name == "menu" && Find("WideStrip") is { } below)
                Check(below.GetComponent<U.UI.RawImage>() is { texture.name: "colle_ground_below", uvRect.height: > .1f }, $"{at}: below the hill its rings go on");
            foreach (var name in page.Up)
            {
                float top = Span(Find(name)).Top;
                Check(top >= Edge - Near, $"{at}: {name} goes up to {top:0.#}, the screen to {Edge:0.#}");
            }
            var own = Span(Find(page.Down[0]));
            grounds.Add((at, $"{own.Left:0.#},{own.Bottom:0.#} {own.Right:0.#},{own.Top:0.#}"));
            float ground = own.Top;
            foreach (var name in page.Stand)
            {
                float foot = Span(Find(name)).Bottom;
                Check(foot < ground, $"{at}: {name}'s foot is at {foot:0.#}, the ground at {ground:0.#}");
            }
        });
        var home = grounds.FirstOrDefault(g => g.At.EndsWith($" {Wide.X}x{Wide.Y}")).Place;
        foreach (var (at, place) in grounds) Check(place == home, $"{at}: {page.Down[0]} itself is at {place}, at 16:9 {home}");
    }

    /// The categories: their guide bar goes to the screen's edge, and the Prince on it too.
    async Task Categories()
    {
        await Shape(Old);
        SceneManager.LoadScene("UI_Collection_Category");
        await Until(() => SceneManager.GetActiveScene().name == "UI_Collection_Category", "the categories");
        await Frames(120);
        if (Work.objMessage != null) Work.objMessage.SetActive(false);
        U.RectTransform Find(string name) => SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<U.RectTransform>()).First(t => t.name == name);
        U.RectTransform prince = Find("prince"), bar = Find("guide_bar"), left = Find("Button_L1"), word = Find("Text_L1<<");
        var stands = new List<(string At, float Foot, float Button)>();
        foreach (var size in new[] { Wide, Laptop, Mac, Old })
        {
            await Shape(size);
            stands.Add(($"categories {size.X}x{size.Y}", Span(prince).Bottom - Span(bar).Top, Span(left).Bottom - Span(word).Bottom));
            Check(Span(bar).Bottom <= -Edge + Near, $"{stands[^1].At}: the bar goes down to {Span(bar).Bottom:0.#}, the screen to {-Edge:0.#}");
            await Shot("categories");
        }
        foreach (var (at, foot, button) in stands)
            Check(Math.Abs(foot - stands[0].Foot) < 1 && Math.Abs(button - stands[0].Button) < 1, $"{at}: the Prince's foot is {foot:0.#} from the bar's top and << {button:0.#} from its word, at 16:9 {stands[0].Foot:0.#} and {stands[0].Button:0.#}");
    }

    /// The objects of a category, whose guide bar goes to the screen's edge: the << and >> buttons go with the ones it shows.
    async Task Objects()
    {
        await Shape(Old);
        // The names' page opened the models' bundle again and so closed the one the pages share. The way from there leads
        // through the menu, which opens it.
        SceneManager.LoadScene("UI_Collection_Top");
        await Until(() => SceneManager.GetActiveScene().name == "UI_Collection_Top" && Work.assetNiceCollection != null, "the Collection's models");
        var named = Work.assetNiceCollection.GetAllAssetNames().Select(n => Path.GetFileNameWithoutExtension(n).ToLowerInvariant()).ToHashSet();
        var without = Work.monoName.list.Where(m => m.CATEGORY_ID != "" && !named.Contains(m.MONO_ID.ToLowerInvariant())).Select(m => m.MONO_ID).ToArray();
        Check(named.Contains("secret") && without.Length == 0, $"objects: each has its model, {named.Count} in all {string.Join(" ", without.Take(8))}");
        (MonoScene.type, MonoScene.targetID, MonoScene.monoCount) = (MonoScene.Type.CATEGORY, "OT_CTG_049", 0);
        SceneManager.LoadScene("UI_Collection_Mono");
        await Until(() => SceneManager.GetActiveScene().name == "UI_Collection_Mono", "the objects");
        await Frames(120);
        var frames = (System.Collections.IEnumerable)typeof(MonoScene).GetField("_frameMonoS", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(U.Object.FindObjectOfType<MonoScene>());
        int models = frames.Cast<object>().Count(f => f.GetType().GetField("go_model").GetValue(f) is U.GameObject { } model && model);
        Check(models > 0, $"objects: the page shows {models} things, from the Collection's models ({(Work.assetNiceCollection != null ? "open" : "not open")})");
        if (Work.objMessage != null) Work.objMessage.SetActive(false);
        var roots = SceneManager.GetActiveScene().GetRootGameObjects();
        U.RectTransform Find(string canvas, string name) => roots.SelectMany(r => r.GetComponentsInChildren<U.RectTransform>()).First(t => t.name == name && Name(t).StartsWith(canvas + "/"));
        var shown = new[] { "Text_L1<<", "Text_R1>>" }.Select(n => Find("Canvas", n)).ToArray();
        var buttons = new[] { "Button_L1", "Button_R1" }.Select(n => Find("Canvas_Button", n)).ToArray();
        var words = new[] { "Text_L1<<", "Text_R1>>" }.Select(n => Find("Canvas_Button", n)).ToArray();
        U.RectTransform prince = Find("Canvas", "prince"), bar = Find("Canvas", "guide_bar");
        string[] opened = null;
        foreach (var size in new[] { Old, Laptop, Mac, Ultra, Wide, Old })
        {
            await Shape(size);
            string at = $"objects {size.X}x{size.Y}";
            if (Headless && AspectSettings.WidePreview) Check(Span(bar).Bottom <= -Edge + Near, $"{at}: the bar goes down to {Span(bar).Bottom:0.#}, the screen to {-Edge:0.#}");
            for (int i = 0; i < 2; i++)
            {
                float word = Middle(shown[i]), button = Middle(buttons[i]);
                Check(Math.Abs(word - button) < 4 && Math.Abs(Middle(words[i]) - word) < 4, $"{at}: {buttons[i].name} is at {button:0.#}, the bar's own word at {word:0.#}");
                // A click where it is seen, through the game's own rays.
                static U.Vector2 Seen(U.RectTransform t) => U.RectTransformUtility.WorldToScreenPoint(t.GetComponentInParent<U.Canvas>().rootCanvas is { renderMode: not U.RenderMode.ScreenSpaceOverlay } canvas ? canvas.worldCamera : null, t.TransformPoint(t.rect.center));
                var spot = new U.EventSystems.PointerEventData(U.EventSystems.EventSystem.current) { position = new U.Vector2(Seen(buttons[i]).x, Seen(shown[i]).y) };
                var hits = new List<U.EventSystems.RaycastResult>();
                U.EventSystems.EventSystem.current.RaycastAll(spot, hits);
                Check(hits.Count > 0 && hits[0].gameObject.GetComponentInParent<U.UI.Button>() is { } hit && hit.name == buttons[i].name, $"{at}: a click there is {buttons[i].name}'s ({(hits.Count > 0 ? hits[0].gameObject.name : "nothing")})");
            }
            float foot = Span(prince).Bottom, ground = Span(bar).Top;
            Check(foot < ground && foot > Span(bar).Bottom, $"{at}: the Prince's foot is at {foot:0.#}, the ground at {ground:0.#}");
            var places = roots.SelectMany(r => Places(r.transform)).ToArray();
            if (opened == null) opened = places;
            else if (size == Old) Check(places.SequenceEqual(opened), $"{at}: as it was opened, after the other shapes {string.Join("; ", places.Except(opened).Take(4))}");
            await Shot("objects");
        }
        static float Middle(U.RectTransform t) { var s = Span(t); return (s.Bottom + s.Top) / 2; }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class TallPageContract : Godot.Node { }
#endif
