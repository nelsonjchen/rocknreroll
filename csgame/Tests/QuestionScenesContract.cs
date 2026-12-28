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

/// The rest of what QuestionKeysContract checks: every other screen whose answers can be clicked and also chosen by
/// keys, in REROLL's own scenes with their own buttons. An answer is clicked, an arrow key lights another, and Enter
/// must act on the lit one. Original REROLL keeps acting on the clicked one. The mouse alone and a pad work in both. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/question_scenes_contract.tscn
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/question_scenes_vs_contract.tscn -- --start-mission VS_00
public partial class QuestionScenesContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static FieldInfo Field(object o, string name)
    {
        for (var type = o as Type ?? o.GetType(); type != null; type = type.BaseType)
            if (type.GetField(name, Any | BindingFlags.DeclaredOnly) is { } field) return field;
        throw new MissingFieldException(o.ToString(), name);
    }
    static T Get<T>(object o, string name) => (T)Field(o, name).GetValue(o);
    static void Put(object o, string name, object value) => Field(o, name).SetValue(o, value);
    static void Call(object o, string name, params object[] arguments) => o.GetType().GetMethod(name, Any).Invoke(o, arguments);
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Find<T>() where T : U.Component =>
        Enumerable.Range(0, SceneManager.sceneCount).SelectMany(i => SceneManager.GetSceneAt(i).GetRootGameObjects())
            .Select(root => root.GetComponentInChildren<T>(true)).FirstOrDefault(found => found != null) ?? throw new Exception("no " + typeof(T).Name);
    static U.UI.Button Named(U.Component near, string name) =>
        near.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<U.UI.Button>(true)).FirstOrDefault(button => button.name == name)
        ?? throw new Exception("no button " + name);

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
    async Task Press(Key key)
    {
        foreach (bool pressed in new[] { true, false })
        {
            using (var press = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed }) Input.ParseInputEvent(press);
            await Frames(5);
        }
    }
    static void Send(InputEventMouse mouse, Vector2 at)
    {
        using (mouse) { mouse.Position = mouse.GlobalPosition = at; Input.ParseInputEvent(mouse); }
        Input.FlushBufferedEvents();
    }
    U.UI.Button clickedLast;
    /// The mouse goes to an answer and its left button is pressed there, as from the window; `click` false: let go elsewhere.
    async Task Mouse(U.UI.Button button, bool click = true)
    {
        if (!button.gameObject.activeInHierarchy) throw new Exception(button.name + " is not shown");
        clickedLast = button;
        var area = (U.RectTransform)button.transform;
        var canvas = button.GetComponentInParent<U.Canvas>().rootCanvas;
        var point = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, area.TransformPoint(area.rect.center));
        var size = GetViewport().GetVisibleRect().Size;
        var at = GetViewport().GetFinalTransform() * new Vector2(point.x / U.Screen.width * size.X, size.Y - point.y / U.Screen.height * size.Y); // the headless window is tiny
        int heard = 0; void Hear() => heard++;
        button.onClick.AddListener(Hear);
        Send(new InputEventMouseMotion(), at); await Frames(3);
        Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true }, at); await Frames(3);
        if (!click) { at = Vector2.Zero; Send(new InputEventMouseMotion(), at); await Frames(3); }
        Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false }, at); await Frames(3);
        button.onClick.RemoveListener(Hear);
        if (heard != (click ? 1 : 0)) throw new Exception($"{button.name} heard {heard} clicks at {at}; the game saw {U.Input.mousePosition} of {U.Screen.width}x{U.Screen.height}, view {size}, over {string.Join(" ", Hits(point))}");
    }

    static IEnumerable<string> Hits(U.Vector2 point)
    {
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
        return hits.Select(hit => hit.gameObject.name);
    }

    async Task<Rewired.Joystick> Connect(Rewired.TouchGamepad pad, int player)
    {
        var joystick = Rewired.ReInput.ConnectTestJoystick(pad, "Xbox 360 Controller");
        Rewired.ReInput.players.GetPlayer(player).controllers.AddController(joystick, true);
        await Frames(10);
        return joystick;
    }

    /// A key, or the same on `pad`.
    async Task Press(Key key, Rewired.TouchGamepad pad)
    {
        if (pad == null) { await Press(key); return; }
        var button = key switch { Godot.Key.Left => JoyButton.DpadLeft, Godot.Key.Right => JoyButton.DpadRight, Godot.Key.Up => JoyButton.DpadUp, Godot.Key.Down => JoyButton.DpadDown, _ => JoyButton.A };
        pad.SetButton(button, true); await Frames(5);
        pad.SetButton(button, false); pad.EndFrame(); await Frames(5);
    }

    /// `click` picks an answer, `away` is the arrow key that lights another. Then Enter must act on the lit one.
    /// Without `away` the lit one is what the click left. A pad has no part in the fault: its A acts on the lit one in
    /// both presets. `twice`: a second click takes the answer.
    Task Case(string name, Func<Task> open, Func<Task> click, Key? away, Func<string> lit, Func<string> taken, bool twice = false) =>
        Case(name, open, async () => { await click(); return away; }, lit, taken, twice, away);
    async Task Case(string name, Func<Task> open, Func<Task<Key?>> click, Func<string> lit, Func<string> taken, bool twice = false, Key? alone = null)
    {
        foreach (var (chef, how) in new[] { (true, "keys"), (true, "Enter alone"), (false, "keys"), (true, "pad"), (false, "pad"), (true, "mouse alone"), (false, "mouse alone"), (true, "keys alone"), (false, "keys alone"), (true, "pad alone"), (false, "pad alone") })
        {
            bool unclicked = how is "keys alone" or "pad alone";
            if (how == "mouse alone" && !twice || unclicked && alone == null) continue;
            var label = (chef ? "Chef's choice, " : "Original REROLL, ") + name + ", " + how;
            Rewired.Joystick joystick = null;
            try
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                Rewired.TouchGamepad pad = null;
                if (how is "pad" or "pad alone") { joystick = await Connect(pad = new Rewired.TouchGamepad(), 0); }
                await open();
                if (!chef && EventSystem.current.currentSelectedGameObject is { } first) throw new Exception(first.name + " is selected from the start");
                var away = unclicked ? alone : await click();
                var clicked = lit();
                if (how is not ("Enter alone" or "mouse alone") && away is { } key)
                {
                    await Press(key, pad);
                    if (lit() == clicked) throw new Exception($"the light never left {clicked}");
                }
                var wanted = lit();
                if (how == "mouse alone") await Mouse(clickedLast); else await Press(Godot.Key.Enter, pad);
                var got = taken();
                Check(chef || how != "keys" ? got == wanted : got != wanted && got != "nothing", $"{label}: {clicked} {(unclicked ? "at first" : "clicked")}, {wanted} lit, {got} taken");
            }
            catch (Exception e) { Check(false, label + ": " + (e.InnerException ?? e)); }
            if (joystick != null) { Rewired.ReInput.DisconnectTestJoystick(joystick); await Frames(10); }
        }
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
            Engine.MaxFps = 60; // headless frames are too short for a press otherwise
            AddChild(new UnityHost());
            if (OS.GetCmdlineUserArgs().Contains("VS_00")) await Versus(); else await Menus();
            code = failures == 0 ? 0 : 1;
            GD.Print($"question-scenes-contract: {(code == 0 ? "PASS" : "FAIL")} {checks - failures} of {checks}");
        }
        catch (Exception e) { GD.PrintErr("question-scenes-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Menus()
    {
        await Until(() => SceneManager.GetActiveScene().name == "Title2" && EventSystem.current != null, "reached the title");
        await Frames(30);
        Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
        foreach (var slot in new[] { SaveManager2.Slot.ONE, SaveManager2.Slot.TWO, SaveManager2.Slot.THREE }) SaveFlow.TrySave(Work, slot);

        // The planet under a question would take the keys too.
        static void Still()
        {
            foreach (var root in SceneManager.GetSceneByName("UI_MainMenu").GetRootGameObjects())
                foreach (var script in root.GetComponentsInChildren<U.MonoBehaviour>(true))
                    if (script is EarchRotator or StartsMover or OujiStarCharacter or OujiStarRotator) { script.StopAllCoroutines(); script.enabled = false; }
        }

        // Normal / Eternal. Only the question runs, as the planet's own coroutine runs it.
        UICommon planet = null; UICommon.Type answer = default;
        await Case("Normal / Eternal", async () =>
        {
            await Open("UI_MainMenu");
            planet = Find<UICommon>(); answer = UICommon.Type.WAIT;
            Still();
            planet.DisplayEternalDialog();
            for (var part = Named(planet, "Text_eternal").transform; part != null; part = part.parent) part.gameObject.SetActive(true); // the panel of a level
            new U.GameObject("Question").AddComponent<EachFrame>().Run = () => { if (answer == UICommon.Type.WAIT) answer = planet.UpdateEternalDialog(); };
            await Frames(3);
        }, () => Mouse(Named(planet, "Text_eternal")), Godot.Key.Right,
        () => Get<U.UI.Text>(planet, "_text_normal").color.Equals(Get<U.Color>(planet, "_color_enable")) ? "NORMAL" : "ETERNAL", () => answer.ToString(), twice: true);

        // The save star.
        UIOujiStarSave star = null; SaveSlotSelector slots = null;
        async Task Star()
        {
            await Open("UI_MainMenu");
            if (!SceneManager.GetSceneByName("UI_OujiStar").IsValid()) SceneManager.LoadScene("UI_OujiStar", LoadSceneMode.Additive);
            await Until(() => SceneManager.GetSceneByName("UI_OujiStar").isLoaded, "loaded the save star"); await Frames(20);
            Still();
            Work.saveSlotIndex = 0;
            star = Find<UIOujiStarSave>(); slots = Find<SaveSlotSelector>();
            star.Show(Find<OujiStarCharacter>());
            await Frames(10);
        }
        await Case("Save / Load", Star, () => Mouse(Named(star, "load")), Godot.Key.Right,
            () => Get<bool>(star, "_selectedSave") ? "Save" : "Load", () => !slots.Showing() ? "nothing" : Get<bool>(slots, "_selectedSave") ? "Save" : "Load", twice: true);
        async Task Slots(bool save)
        {
            await Star();
            star.EnableProcessOnly();
            slots.Show(save);
            await Until(() => Get<bool>(slots, "_canUpdate"), "opened the slots");
        }
        await Case("the slot to save in", () => Slots(true), () => Mouse(Named(star, "data3")), Godot.Key.Right,
            () => Get<SaveManager2.Slot>(slots, "_selectedSlot").ToString(), () => Get<bool>(slots, "_canUpdate") ? "nothing" : Get<SaveManager2.Slot>(slots, "_selectedSlot").ToString(), twice: true);
        await Case("the slot to load", () => Slots(false), () => Mouse(Named(star, "data3")), Godot.Key.Right,
            () => Get<int>(slots, "_listIndex").ToString(), () => Get<bool>(slots, "_canUpdate") ? "nothing" : Get<int>(slots, "_listIndex").ToString(), twice: true);

        // The tutorial's 'once more?'.
        TutorialC tutorial = null;
        await Case("the tutorial's question", async () =>
        {
            Work.InitObjMessage();
            await Open("TutorialC");
            tutorial = Find<TutorialC>();
            tutorial.StopAllCoroutines();
            Put(tutorial, "pross", 1); Put(tutorial, "cursor", 1);
            Get<U.GameObject>(tutorial, "dialog").SetActive(true);
        }, () => Mouse(Named(tutorial, "TextYes")), Godot.Key.Left,
        () => Get<int>(tutorial, "cursor") == 0 ? "Yes" : "No", () => !tutorial.gameObject.activeSelf ? "No" : Get<int>(tutorial, "pross") == 0 ? "Yes" : "nothing", twice: true);

        // The collection. A click on a page arrow, then Enter.
        async Task Top()
        {
            await Open("UI_Collection_Top");
            await Until(() => Work.assetNiceCollection != null, "opened the collection"); await Frames(30);
            Array.Fill(Work.siGame.u8SwMonoCatch, (byte)1);
        }
        await Top();
        CategorySelector categories = null; LRPageEffecter arrows = null;
        await Case("the collection's categories, after a click on the next page's arrow", async () => { await Open("UI_Collection_Category"); categories = Find<CategorySelector>(); arrows = Find<LRPageEffecter>(); },
            async () => { await Mouse(Named(categories, "Button_R1")); await Frames(60); }, null,
            () => Work.selectedCategoryID + " on page " + Get<int>(arrows, "_pageCount"),
            () => (Get<bool>(categories, "isDecide") ? "" : "not opened: ") + Work.selectedCategoryID + " on page " + Get<int>(arrows, "_pageCount"));
        NameSelector names = null;
        string Page() => "page " + Get<int>(Find<LRPageEffecter>(), "_pageCount");
        await Case("the cousins and names, after a click on the next page's arrow", async () => { await Open("UI_Collection_Name"); names = Find<NameSelector>(); },
            async () => { await Mouse(Named(names, "Button_R1")); await Frames(60); }, null, Page, Page);
        string Name() => Get<ISelectable>(names, "_iSelectable").name;
        await Case("a name", async () => { await Open("UI_Collection_Name"); names = Find<NameSelector>(); },
            () => Edge(Get<List<NameSelectable>>(names, "_list_selectables").Cast<ISelectable>()), Name, Name);
        MonoScene things = null;
        string Thing() => $"thing {Get<int>(things, "_frameIndex")} on {Page()}";
        await Case("a thing in the collection", async () =>
        {
            await Top(); // the names page let go of the models
            MonoScene.type = MonoScene.Type.CATEGORY; MonoScene.targetID = "OT_CTG_002";
            await Open("UI_Collection_Mono"); things = Find<MonoScene>();
            await Until(() => Get<int>(things, "_frameMaxIndex") > 5 && !Get<bool>(things, "_loadedMode"), "showed two rows of things"); await Frames(30);
        }, () => Mouse(Named(things, "Button0_0")), Godot.Key.Up, Thing, Thing);
        SpotDetail spots = null;
        await Case("a place in the collection", async () =>
        {
            Put(typeof(SpotScene), "_returnSelectedSpotPointIndex", 1); MonoScene.targetID = "none";
            await Open("UI_Collection_Spot");
            spots = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<SpotDetail>()).First();
        }, () => Edge(Get<SpotDetailSelectable[]>(spots, "_selectables").Where(spot => !spot.locked && spot != Get<SpotDetailSelectable>(spots, "_nowSelectable"))),
        () => Get<SpotDetailSelectable>(spots, "_nowSelectable").name, () => Get<bool>(spots, "_startedNextScene") ? Get<SpotDetailSelectable>(spots, "_nowSelectable").name : "nothing", twice: true);

        // The bird's screens: Enter must leave the row that was clicked before alone.
        QualityManager display = null;
        string Rows() => Get<int>(display, "cursorLine") + " " + string.Join(",", Enumerable.Range(0, QualitySetting.Instance.ItemMax).Select(QualitySetting.Instance.GetItemName));
        await Case("REROLL's Display Settings, the mouse let go beside the button", async () => { await Open("Quality"); display = Find<QualityManager>(); },
            () => Mouse(Named(display, "Button7R"), click: false), Godot.Key.Down, Rows, Rows);
        KatamariPauseController bird = null;
        string Bird() => Get<int>(bird, "cursorLine") + " " + string.Join(",", Work.moveType);
        await Case("the bird's options, the mouse let go beside the button", async () => { await Open("Option"); bird = Find<KatamariPauseController>(); await Frames(60); },
            () => Mouse(Named(bird, "Button1R"), click: false), Godot.Key.Down, Bird, Bird);
        // The keyboard settings go by the EventSystem's selection themselves, and must keep it.
        SubSceneKeyboardConfig keyboard = null;
        foreach (var chef in new[] { true, false })
            foreach (var mouse in new[] { false, true })
            {
                GameSettings.Set("preset", chef ? "chef" : "original");
                await Open("Option"); bird = Find<KatamariPauseController>(); await Frames(60);
                await Mouse(Named(bird, "Button4L")); await Frames(30);
                keyboard = Find<SubSceneKeyboardConfig>();
                if (mouse) await Mouse(Named(keyboard, "TextItem2"));
                int before = Get<int>(keyboard, "cursorIndex");
                await Press(Godot.Key.Down);
                int row = Get<int>(keyboard, "cursorIndex");
                var selected = EventSystem.current.currentSelectedGameObject;
                await Press(Godot.Key.Enter);
                int asked = Array.FindIndex(Get<U.GameObject[]>(keyboard, "window0Object"), item => item.activeInHierarchy);
                Check(before == (mouse ? 2 : 0) && row != before && asked == row && selected != null && selected.name == "TextItem" + row, $"{(chef ? "Chef's choice" : "Original REROLL")}, the keyboard settings, {(mouse ? "mouse and keys" : "keys alone")}: row {before}, then {row} lit, {(selected == null ? "nothing" : selected.name)} selected, {asked} asked");
            }
        OptionsPageView page = null;
        string Shown() => Get<int>(page, "cursorLine") + " " + string.Join(",", page.GetComponentsInChildren<U.UI.Text>().Where(text => text.name.StartsWith("TextItemExp")).Select(text => text.text));
        await Case("the port's options, the mouse let go beside the button", async () =>
        {
            await Open("Option"); bird = Find<KatamariPauseController>(); await Frames(60);
            typeof(OptionsPage).GetProperty("Active").SetValue(null, false); // the page before went with its scene
            OptionsPage.OpenFromBird(bird, OptionsPage.Pages[0]);
            await Until(() => SceneManager.GetSceneByName("Quality").IsValid(), "opened the page"); await Frames(30);
            page = Find<OptionsPageView>();
        }, () => Mouse(Named(page, "Button3R"), click: false), Godot.Key.Up, Shown, Shown);
    }

    /// Clicks an item from which an arrow key (returned) takes the light elsewhere than the EventSystem's selection.
    async Task<Key?> Edge(IEnumerable<ISelectable> items)
    {
        foreach (var item in items)
        {
            var button = item.GetComponent<U.UI.Button>();
            if (button == null || !button.gameObject.activeInHierarchy) continue;
            foreach (var (key, lit, selected) in new (Key, ISelectable, U.UI.Selectable)[]
            {
                (Godot.Key.Left, item.getLeft(), button.FindSelectableOnLeft()), (Godot.Key.Right, item.getRight(), button.FindSelectableOnRight()),
                (Godot.Key.Up, item.getUp(), button.FindSelectableOnUp()), (Godot.Key.Down, item.getDown(), button.FindSelectableOnDown()),
            })
                if (lit != null && lit != item && !(lit is SpotDetailSelectable { locked: true }) && (selected == null || selected.gameObject != lit.gameObject))
                {
                    await Mouse(button); await Frames(30);
                    GD.Print($"    clicked {item.name}, {key}: {lit.name} next, {(selected == null ? "nothing" : selected.name)} for the EventSystem");
                    return key;
                }
        }
        throw new Exception("the EventSystem's selection follows the light everywhere");
    }

    async Task Versus()
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); Work == null || Work.manGame == null || Work.isInitGameState || Work.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY; await Frames(1))
        {
            if (clock.Elapsed.TotalSeconds > 150) throw new Exception("the match never began");
            if (Work?.manGame?.sMsgSys is { } talk) Put(talk, "isKeySkip", true);
        }
        await Frames(120);
        var game = Work.manGame; var pause = Find<PauseMenu>(); var question = Work.manHUD.objVSContinue;
        string Lit() => question.transform.Find("continue/window_on").gameObject.activeSelf ? "Continue" : "Quit";

        // Quit begins a fade: it is stopped here, before the match goes.
        void Resume() { pause.StopAllCoroutines(); Put(pause, "isGoToOujiStar", false); Call(pause, "sContinue"); }
        async Task Paused(int by)
        {
            Resume();
            await Frames(10);
            Call(pause, "Pause"); Work.u8Pause = Define.ON; Call(pause, "sPauseSound"); Call(pause, "sInit", by); Work.u8PauseEntryPlayer = by; // as PauseProc does
            await Until(() => Work.u8Pause == Define.ON && question.activeSelf, "paused");
            await Frames(10);
        }
        string Answer() => Get<bool>(pause, "isGoToOujiStar") ? "Quit" : Work.u8Pause == Define.ON ? "nothing" : "Continue";
        await Case("the 2-player pause", () => Paused(0), () => Mouse(Named(question.transform, "quit")), Godot.Key.Right, Lit, Answer, twice: true);

        // With two pads, Player 2's pause is Player 2's to answer, or the mouse's.
        var pads = new[] { new Rewired.TouchGamepad(), new Rewired.TouchGamepad() };
        for (int player = 0; player < 2; player++) await Connect(pads[player], player);
        foreach (var chef in new[] { true, false })
        {
            var label = (chef ? "Chef's choice" : "Original REROLL") + ", Player 2's pause, two pads";
            GameSettings.Set("preset", chef ? "chef" : "original");
            await Paused(1); await Mouse(Named(question.transform, "quit"));
            await Press(Godot.Key.Right, pads[1]); var lit = Lit(); await Press(Godot.Key.Enter, pads[1]);
            Check(lit == "Continue" && Answer() == lit, $"{label}: Quit clicked, {lit} lit by their pad, {Answer()} taken by it");
            await Paused(1); await Mouse(Named(question.transform, "quit"));
            await Press(Godot.Key.Right, pads[0]); await Press(Godot.Key.Enter, pads[0]);
            Check(Lit() == "Quit" && Answer() == "nothing", $"{label}: Player 1's pad: {Lit()} lit, {Answer()} taken");
            await Press(Godot.Key.Right, pads[1]); await Press(Godot.Key.Enter);
            Check(Answer() == "nothing" && Lit() == (chef ? "Continue" : "Quit"), $"{label}: Quit clicked, Continue lit by their pad, {Lit()} lit after Player 1's Enter, {Answer()} taken");
            await Paused(1); await Mouse(Named(question.transform, "quit")); await Mouse(Named(question.transform, "quit"));
            Check(Answer() == "Quit", $"{label}: Quit clicked twice, {Answer()} taken");
        }

        GameSettings.Set("preset", "chef");
        Resume();
        await Frames(10);
        var step = Field(game, "vsResultStep");
        string Step() => step.GetValue(game).ToString();
        // Player 2 won. The match ends with the answer, so it is asked once.
        Put(game, "u8VSWinner", 1); Put(game, "u8VSContinue", 0);
        step.SetValue(game, Enum.Parse(step.FieldType, "_RE_STEP_RETRY"));
        Put(game, "isVSResultMain", true);
        await Until(() => question.activeSelf, "asked for a rematch");
        await Frames(10);
        await Mouse(Named(question.transform, "quit"));
        await Press(Godot.Key.Right, pads[1]);
        await Press(Godot.Key.Enter);
        Check(Lit() == "Continue" && Step() == "_RE_STEP_RETRY", $"the 2-player rematch: Quit clicked, {Lit()} lit by the winner's pad, Player 1's Enter leaves it open");
        await Press(Godot.Key.Enter, pads[1]);
        Check(Step() != "_RE_STEP_RETRY" && Get<int>(game, "u8VSContinue") == 0, "the 2-player rematch: the winner's A takes Continue");
    }

    class EachFrame : U.MonoBehaviour
    {
        public Action Run;
        void Update() => Run?.Invoke();
    }
}
#else
namespace KatamariReroll.Tests;
public partial class QuestionScenesContract : Godot.Node { }
#endif
