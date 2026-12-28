#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using MyGame;
using MyGame.InputStatus;
using UnityEngine.SceneManagement;
using KeyCode = UnityEngine.KeyCode;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The bird's Tutorial row with the Simple control type and the player's own keys, played. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/tutorial_lessons_contract.tscn -- --start-mission planet
/// - shift: doing what box 8 of page 1 shows turns that box green.
/// - keys: page 2 shows the keys the player chose, with Simple and with Usual controls.
/// - look: with Simple controls, the key that box 2 of page 2 shows in the look-around view closes it, also when "look
///   around" is on a key that looks around there (W A S D).
/// - planet: after a tutorial left in the look-around view, the planet has REROLL's own keys again.
/// In a window, KATAMARI_SHOTS=folder also saves pictures of both pages.
public partial class TutorialLessonsContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const string Mask = "abcdefgh";
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static InputController Keys => SingletonMonoBehaviour<InputController>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);

    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Select") Work.siGame.firstOujiStar = 1; };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            Rewired.ReInput.ConnectTestJoystick(pad, "Xbox Wireless Controller");
            await Planet();

            Work.moveType[0] = 1; // Simple
            Keys.DefaultKeyboardMap();
            foreach (var (control, key) in new[] { (KeyMap.L1, KeyCode.E), (KeyMap.L3, KeyCode.G), (KeyMap.R3, KeyCode.H), (KeyMap.StickLeftUp, KeyCode.T), (KeyMap.StickRightDown, KeyCode.M), (KeyMap.StickRightLeft, KeyCode.N) })
                Keys.SetKeyboardMap((int)control, key);
            TutorialReplay.Begin();
            for (int i = 0; Work.siTutorial is not { u8Step: 1 } && i < 7200; i++) // the title, and what the King says on it
            {
                pad.EndFrame(); pad.SetButton(JoyButton.A, i % 30 < 4);
                await Frames(1);
            }
            pad.ReleaseAll();
            await Until(() => Work.siTutorial?.u8Step == 1 && Keys.Pad().Enabled && Ui() != null && Alpha(Page("objPage1")) >= 1, "the first page", 120);
            await Shift();
            await Lesson2();
            await LookBox();
            await Home();

            if (failures == 0) GD.Print($"tutorial-lessons-contract: PASS {checks}");
            else { GD.PrintErr($"tutorial-lessons-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("tutorial-lessons-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- Driving the game

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what, double seconds = 60)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Frames(1))
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name}, step {Work?.siTutorial?.u8Step})");
        await Frames(2);
    }
    Task Planet() => Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet", 120);

    static void Key(Key key, bool pressed)
    {
        using var press = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed };
        Input.ParseInputEvent(press);
    }
    async Task Press(Key key) { Key(key, true); await Frames(6); Key(key, false); await Frames(6); }
    async Task Hold(JoyButton button, int frames) { pad.SetButton(button, true); await Frames(frames); pad.SetButton(button, false); pad.EndFrame(); await Frames(20); }
    async Task Push(float left, int frames) { pad.SetAxis(JoyAxis.LeftX, left); await Frames(frames); pad.SetAxis(JoyAxis.LeftX, 0); await Frames(20); }

    static TutorialUI Ui() => U.Object.FindObjectOfType<TutorialUI>();
    static U.Transform Page(string field) => Get<U.GameObject[]>(Ui(), field).First(page => page != null && page.activeInHierarchy).transform;
    static float Alpha(U.Transform t) { float alpha = 1; for (; t != null; t = t.parent) if (t.GetComponent<U.CanvasGroup>() is { } group) alpha *= group.alpha; return alpha; }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    /// The King is let speak no further, as a player skips him.
    async Task Skip(int step)
    {
        await Press(Godot.Key.Tab);
        await Until(() => { if (Work.manGame != null && Work.manGame.sMsgSys.u8Job != 0) Work.manGame.sMsgSys.gYm_MessageForceEnd(); return Work.siTutorial.u8Step >= step; }, $"step {step}");
    }

    // ---- Page 1

    async Task Shift()
    {
        await Hold(JoyButton.X, 4); // the controller is in use
        await Frames(20);
        var box = Page("objPage1").Find("8");
        var arrows = box.GetComponentsInChildren<U.UI.Image>().Where(image => image.name == "EasyArrow").Select(image => Math.Round(image.transform.localEulerAngles.z)).OrderBy(angle => angle).ToArray();
        string words = string.Join(" ", box.GetComponentsInChildren<U.UI.Text>().Select(text => text.text));
        GD.Print($"  page 1, box 8: \"{words}\", arrows {string.Join(" ", arrows)}");
        await Shot("page1");
        Check(Page("objPage1").name == "TypeB", "the Simple pictures");
        bool green() => (Work.siTutorial.u8Page1Flag & 128) != 0;
        Check(!green(), "box 8 waits");
        bool stick = words.Split(' ').Contains("L") && arrows.SequenceEqual(new double[] { 90, 270 });
        if (stick) await Push(1, 60); else await Hold(JoyButton.LeftStick, 60);
        Check(green(), $"{(stick ? "the left stick to the side" : "L3")}, as box 8 shows, turns it green (green now: {new string(Mask.Where((_, i) => (Work.siTutorial.u8Page1Flag >> i & 1) != 0).ToArray())})");
        if (!stick) { await Push(1, 60); GD.Print($"  the left stick to the side: {(green() ? "green" : "not green")}"); }
    }

    // ---- Page 2

    async Task Lesson2()
    {
        await Press(Godot.Key.T); // the keyboard is in use
        await Skip(3);
        await Until(() => Alpha(Page("objPage2")) >= 1, "the second page");
        await Frames(30);
        foreach (var (type, name) in new[] { (1, "TypeB"), (0, "TypeA"), (1, "TypeB") })
        {
            Work.moveType[0] = type;
            await Frames(10);
            Check(Page("objPage2").name == name && Keys.Pad().IconType == IconType.Keybord, $"page 2, {name}, for the keyboard");
            await Shot("page2-" + name);
            if (type == 1)
            {
                // Also those that the port's own pictures (TutorialEasyArt) stand in for: REROLL's come back without them.
                var all = Page("objPage2").GetComponentsInChildren<KeyImageCheck>(true);
                var others = all.Where(check => Get<InputController.eKeyboradInputType>(check, "keyboradInputType") != InputController.eKeyboradInputType.Game).Select(check => check.transform.parent.name + "/" + check.name).ToArray();
                Check(all.Length > 0 && others.Length == 0, $"{name}: all {all.Length} key pictures, the hidden ones too, are for the player's keys ({string.Join(", ", others)})");
                var stands = Page("objPage2").transform.Find("1/EasyKeys/StickRightLeft").GetComponent<U.UI.Image>();
                Check(stands.isActiveAndEnabled && Keys.GetKeyboardMap(KeyMap.StickRightLeft) == KeyCode.N && stands.sprite.texture == Keys.GetIconKeyboard(KeyCode.N).texture, "the port's own picture of a dash shows N, chosen for the right stick to the left");
            }
            foreach (var check in Page("objPage2").GetComponentsInChildren<KeyImageCheck>())
            {
                if (check.GetComponent<U.UI.Image>() is not { isActiveAndEnabled: true } image) continue;
                var own = Keys.GetIconTextureKeyboard(check.IconKey, InputController.eKeyboradInputType.Game);
                string where = check.name; for (var t = check.transform.parent; t.name != name; t = t.parent) where = t.name + "/" + where;
                Check(image.sprite.texture == own, $"{name}/{where}: {check.IconKey} is the player's {Keys.GetKeyboardMap(check.IconKey)} (field {Get<InputController.eKeyboradInputType>(check, "keyboradInputType")}, {Get<KeyImageCheck.eVisibleType>(check, "visibleType")}, {Get<bool>(check, "changeIconType")})");
            }
        }
    }

    // ---- Page 2's box 2, in the look-around view

    async Task LookBox()
    {
        KeyImageCheck[] Shown() => Page("objPage2").Find("2").GetComponentsInChildren<KeyImageCheck>().Where(check => check.GetComponent<U.UI.Image>().isActiveAndEnabled).ToArray();
        string Names() => string.Join(" ", Shown().Select(check => check.IconKey));
        bool Picture(KeyMap key) => Shown() is [var one] && one.IconKey == key && one.GetComponent<U.UI.Image>().sprite.texture == Keys.GetIconTextureKeyboard(key, InputController.eKeyboradInputType.Game);
        Check(Page("objPage2").name == "TypeB", "page 2 with Simple controls");
        foreach (var (own, key) in new[] { (Godot.Key.W, KeyCode.W), (Godot.Key.E, KeyCode.E) })
        {
            Keys.SetKeyboardMap((int)KeyMap.L1, key);
            await Hold(JoyButton.LeftStick, 4); // the pictures are made anew
            await Press(Godot.Key.T);
            await Frames(10);
            await Press(own);
            await Until(() => Work.oujiViewMode[0] == 2, $"the look-around view with {own}");
            await Frames(20);
            await Shot("look-" + own);
            GD.Print($"  in the view opened with {own}, box 2 shows {Names()}; Cancel is {Keys.GetKeyboardMap(KeyMap.B)}");
            if (own == Godot.Key.W)
            {
                await Hold(JoyButton.LeftStick, 4);
                Check(Shown() is [{ IconKey: KeyMap.L1 }], $"the pad in hand: box 2 shows its L1 ({Names()})");
                await Press(Godot.Key.S);
            }
            if (own == Godot.Key.W)
            {
                // The pictures for Simple turned off in Settings: the word stays "Look around", and the key with it.
                var root = Page("objPage2");
                TutorialFixes.UpdateAlternateLabels(new[] { null, root.gameObject }, 0); await Frames(2);
                Check(Names() == "L1", $"without the word \"Down\" box 2 keeps the look key ({Names()})");
                TutorialFixes.UpdateAlternateLabels(new[] { null, root.gameObject }, 2); await Frames(2);
            }
            if (own == Godot.Key.E)
            {
                // Original REROLL, picked in this view, reads only its own look key there.
                GameSettings.Set("preset", "original"); await Frames(3);
                Check(Shown() is [{ IconKey: KeyMap.Cancel }], $"Original REROLL, picked in the view: box 2 shows Cancel ({Names()})");
                GameSettings.Set("preset", "chef"); await Frames(3);
            }
            var shown = Shown() is [var one] ? one.IconKey : KeyMap.Start;
            Check(Picture(shown), $"box 2 shows one key ({Names()})");
            await Press(shown == KeyMap.L1 ? own : Godot.Key.Escape);
            await Frames(20);
            Check(Work.oujiViewMode[0] == 0 && Work.u8Pause == 0, $"look around on {own}: the key box 2 shows ({shown}) closes the view (view {Work.oujiViewMode[0]})");
            if (Work.oujiViewMode[0] != 0) { await Press(Godot.Key.Escape); await Until(() => Work.oujiViewMode[0] == 0, "the view closed"); }
            await Frames(20);
            Check(Picture(KeyMap.L1), $"and out of it box 2 shows {own} again ({Names()})");
            // REROLL's scene has both words on this page; with the pictures for Simple off from the start nobody hides the second.
            var (word, box) = (Page("objPage2").Find("2/TextDown").gameObject, Page("objPage2").Find("2").GetComponents<U.MonoBehaviour>().First(one => one.GetType().Name == "LookBox"));
            bool stood = word.activeSelf;
            void Step() => box.GetType().GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(box, null);
            word.SetActive(true); Step();
            Check(Names() == "L1", $"nor does it with both words there ({Names()})");
            word.SetActive(stood); Step();
        }
    }

    // ---- The planet after it

    async Task Home()
    {
        await Press(Godot.Key.E);
        await Until(() => Work.oujiViewMode[0] == 2, "the look-around view");
        await Frames(20);
        foreach (var check in Page("objPage2").GetComponentsInChildren<KeyImageCheck>())
            GD.Print($"  in the view: {check.transform.parent.name}/{check.name} {check.IconKey}, field {Get<InputController.eKeyboradInputType>(check, "keyboradInputType")}, own {check.GetComponent<U.UI.Image>().sprite.texture == Keys.GetIconTextureKeyboard(check.IconKey, InputController.eKeyboradInputType.Game)}");
        await Skip(4);
        await Until(() => { if (Work.manGame != null && Work.manGame.sMsgSys.u8Job != 0) Work.manGame.sMsgSys.gYm_MessageForceEnd(); return !TutorialReplay.Active; }, "the tutorial's end");
        await Planet();
        await Frames(60);
        GD.Print($"  on the planet: view {Work.oujiViewMode[0]}, {Work.u8State}, manGame {(Work.manGame == null ? "gone" : "there")}");
        foreach (var (key, right) in new[] { (Godot.Key.E, KeyMap.R1), (Godot.Key.Q, KeyMap.L1) })
        {
            Key(key, true); await Frames(3);
            bool l1 = Keys.Pad().IsPush(KeyMap.L1), r1 = Keys.Pad().IsPush(KeyMap.R1);
            Key(key, false); await Frames(3);
            Check(l1 == (right == KeyMap.L1) && r1 == (right == KeyMap.R1), $"the planet after a tutorial left in the look-around view: {key} is {right} (L1 {l1}, R1 {r1})");
            await Frames(60);
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class TutorialLessonsContract : Godot.Node { }
#endif
