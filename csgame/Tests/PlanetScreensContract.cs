#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Home Planet's screens, with the game itself and a pad. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/planet_screens_contract.tscn -- --start-mission planet
/// - Presents opened from the quick menu: the first confirm puts on the present in the middle, the ring and the name
///   stay, and one sound plays, as when the Prince walks to the box. Just arrived, and back from the Earth.
/// - Presents closed while its ring turns, or as a turn begins, opened again and turned the other way: one picture grows, and the far one
///   is the right present. Original REROLL's old turn goes on into the new one.
/// - Controls opened from the quick menu: the first confirm makes the sounds it makes when opened at the bird.
/// - Original REROLL: a pad plugged in on the Space Mushroom beside a Player 1 on the keyboard, who then plays with it, also leaves the Mushroom.
/// - The bird's extra rows are there after the Tutorial switch changed over its 2P page.
/// - Keys chosen at the bird are kept when its Tutorial row or the closing window leaves it.
/// - Cancel on the Collection's menu, then confirm on one of its points: the Home Planet, and only that.
/// - The presents' ring marks one present as worn, also when the worn one has left it and comes back (Original REROLL: two).
/// - The controls picture there changes with the Control Type in the Settings panel over it.
/// - Volumes changed on REROLL's Sound screen show in the Settings panel over it.
/// - "Could not autosave" comes back when Autosave is turned off and on again and still fails.
/// - Save and Load with three empty slots: a click on Save opens the slots in Chef's choice (Original REROLL ignores
///   it), a click on Load does nothing, and with a game in a slot both pictures work as in REROLL.
public partial class PlanetScreensContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T Menu<T>(string name) => (T)typeof(PlanetQuickMenu).GetField(name, Any).GetValue(null);
    static T The<T>() where T : U.Object => U.Object.FindObjectOfType<T>() ?? throw new Exception($"no {typeof(T).Name}");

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
            SceneManager.sceneLoaded += (scene, _) =>
            {
                if (scene.name != "Select") return;
                Work.siGame.firstOujiStar = 1;
                Array.Fill(Work.siGame.u8SwItem, 1);
            };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet");
            await Frames(120);

            await Presents("just arrived, confirm tapped", 3);
            await Presents("a second time, confirm held", 60);
            await Presents("a third time, clicked", 3, click: true);
            await Presents("opened at the box", 3, byHand: true);
            await TurnedRing();
            await WornMark();
            await Fly();
            await Presents("back from the Earth", 3);
            await Controls();
            await Guest();
            await SoundScreen();
            await House();
            await FailingSaves();
            await Collection();

            if (failures == 0) GD.Print($"planet-screens-contract: PASS {checks}");
            else { GD.PrintErr($"planet-screens-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("planet-screens-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- Driving the game

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what, double seconds = 60)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            await Frames(1);
        }
        await Frames(2);
    }

    async Task Press(JoyButton button, int hold = 3)
    {
        pad.SetButton(button, true);
        await Frames(hold);
        pad.SetButton(button, false); pad.EndFrame();
        await Frames(6);
    }

    Task Click() => Click(GetTree().Root.GetVisibleRect().Size / 2);

    async Task Click(U.UI.Button button)
    {
        var rect = (U.RectTransform)button.transform;
        var canvas = button.GetComponentInParent<U.Canvas>().rootCanvas;
        var at = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, rect.TransformPoint(rect.rect.center));
        await Click(GetTree().Root.GetFinalTransform() * new Vector2(at.x, GetTree().Root.GetVisibleRect().Size.Y - at.y));
    }

    async Task Click(Vector2 at)
    {
        using (var move = new InputEventMouseMotion { Position = at, GlobalPosition = at }) Input.ParseInputEvent(move);
        await Frames(3);
        foreach (bool down in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down, Position = at, GlobalPosition = at });
            await Frames(3);
        }
        await Frames(3);
    }

    /// Sound effects started since the last call (REROLL takes its players for them in turn).
    int sounds;
    int Sounds()
    {
        var player = SingletonMonoBehaviour<SoundController>.Instance;
        int se = (int)SoundController.eChannel.SE, now = Get<int[]>(player, "channelCountIndex")[se], all = Get<int[]>(player, "channelCount")[se];
        int since = (now - sounds + all) % all;
        sounds = now;
        return since;
    }

    /// Opens the quick menu and confirms this spot of the Home Planet.
    async Task Choose(OujiStarRotator.OBJECT_TYPE spot, int hold)
    {
        await Until(() => The<OujiStarCharacter>().PortMenuReady && !PlanetQuickMenu.Blocking, "the planet at rest");
        await Frames(30);
        await Press(JoyButton.Back);
        if (!Menu<bool>("open")) throw new Exception("the quick menu did not open");
        object Row() => Menu<IList>("rows")[Menu<int>("cursor")];
        async Task Down(Func<object, bool> wanted)
        {
            for (int i = 0; !wanted(Row()); i++) { if (i > 20) throw new Exception($"no {spot} in the quick menu"); await Press(JoyButton.DpadDown); }
        }
        await Down(row => Get<IList>(row, "Children")?.Cast<object>().Any(c => Get<OujiStarObject>(c, "Home") != null) == true);
        await Press(JoyButton.A);
        await Down(row => Get<OujiStarObject>(row, "Home") is { } home && home.type == spot);
        await Frames(60); // he walks there meanwhile
        await Press(JoyButton.A, hold);
    }

    // ---- What is checked

    async Task Presents(string when, int hold, bool click = false, bool byHand = false)
    {
        var screen = The<UIOujiStarPresent>();
        var shown = Get<U.GameObject>(screen, "_go_present");
        if (byHand) await Press(JoyButton.A); else await Choose(OujiStarRotator.OBJECT_TYPE.PRESENT, hold);
        await Until(() => shown.activeSelf, $"Presents, {when}");
        await Frames(60);
        await Press(JoyButton.DpadRight);
        await Until(() => Get<bool>(screen, "_canAnimation"), "the ring at rest");
        await Frames(10);
        var name = Get<U.UI.Text>(screen, "_text_presentName");
        var middle = Get<U.UI.Image[]>(screen, "_image_ringMenu")[3]; // the ring has turned right once
        int present = Get<int>(screen, "_3dModelIndex");
        string called = name.text;
        if (present == Work.siGame.u8EquipItem) throw new Exception("the ring did not turn");
        Sounds();
        if (click) await Click(); else await Press(JoyButton.A);
        int played = Sounds();
        Check(Work.siGame.u8EquipItem == present, $"Presents, {when}: the first confirm puts on present {present} (he wears {Work.siGame.u8EquipItem})");
        Check(name.text == called, $"    the name stays \"{called}\" (\"{name.text}\")");
        Check(middle.color == U.Color.black, "    the picture in the middle is marked as worn");
        Check(played == 1, $"    one sound ({played})");
        await Press(JoyButton.B);
        Check(!shown.activeSelf, "    and cancel closes it");
        await Frames(60);
        Check(!shown.activeSelf, "    for good");
    }

    /// The Prince stands at the box.
    async Task TurnedRing()
    {
        var screen = The<UIOujiStarPresent>();
        var shown = Get<U.GameObject>(screen, "_go_present");
        var ring = Get<U.UI.Image[]>(screen, "_image_ringMenu");
        var pictures = Get<U.Sprite[]>(screen, "_sprite_present");
        async Task Open()
        {
            await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
            await Frames(60);
            await Press(JoyButton.A);
            await Until(() => shown.activeSelf, "Presents, for the ring");
            await Frames(60);
        }
        foreach (bool chef in new[] { false, true })
        {
            GameSettings.Set("preset", chef ? "chef" : "original");
            await Open();
            await Press(JoyButton.DpadLeft);
            if (Get<bool>(screen, "_canAnimation")) throw new Exception("the ring does not turn");
            await Press(JoyButton.B);
            if (shown.activeSelf) throw new Exception("cancel does not close a turning ring");
            await Open();
            Check(!chef || ring.All(i => i.canvasRenderer.GetAlpha() == 1), $"Presents closed while the ring turns, {(chef ? "Chef's choice" : "Original REROLL")}: opened again, its pictures are {string.Join(" ", ring.Select(i => i.canvasRenderer.GetAlpha().ToString("0.00")))} opaque");
            await Press(JoyButton.DpadRight);
            await Frames(60);
            string big = string.Join(" and ", Enumerable.Range(0, ring.Length).Where(i => ring[i].rectTransform.sizeDelta.x > 150));
            Check(big == (chef ? "3" : "3 and 5"), $"    turned the other way, the large pictures are {big}");
            int far = (Get<int>(screen, "_spriteIndex") - 4 + pictures.Length) % pictures.Length, seen = Array.IndexOf(pictures, ring[0].sprite);
            Check((seen == far) == chef, $"    the first picture is present {seen}, its place is {far}'s");
            await Press(JoyButton.B);

            // Cancel and a direction in the same frame: the page closes first, and the turn begins behind it.
            await Open();
            pad.SetButton(JoyButton.B, true);
            await Press(JoyButton.DpadLeft);
            pad.SetButton(JoyButton.B, false); pad.EndFrame();
            if (shown.activeSelf) throw new Exception("cancel with a direction does not close the page");
            await Open();
            await Press(JoyButton.DpadRight);
            await Frames(60);
            big = string.Join(" and ", Enumerable.Range(0, ring.Length).Where(i => ring[i].rectTransform.sizeDelta.x > 150));
            Check(big == (chef ? "3" : "3 and 5"), $"    closed as a turn begins, opened and turned the other way, the large pictures are {big}");
            await Press(JoyButton.B);
        }
    }

    /// The worn present is turned out of the ring and back in at its far end; then another one is put on.
    async Task WornMark()
    {
        var screen = The<UIOujiStarPresent>();
        var shown = Get<U.GameObject>(screen, "_go_present");
        var ring = Get<U.UI.Image[]>(screen, "_image_ringMenu");
        int before = Work.siGame.u8EquipItem;
        string Marked() => string.Join(",", Enumerable.Range(0, ring.Length).Where(n => ring[n].color == U.Color.black));
        async Task Turn(JoyButton way)
        {
            await Press(way);
            await Until(() => Get<bool>(screen, "_canAnimation"), "the ring at rest");
            await Frames(10);
        }
        foreach (bool chef in new[] { true, false })
            foreach (var (away, back, middle, far) in new[] { (JoyButton.DpadRight, JoyButton.DpadLeft, 5, 0), (JoyButton.DpadLeft, JoyButton.DpadRight, 3, 8) })
            {
                string who = $"{(chef ? "Chef's choice" : "Original REROLL")}, five turns {(middle == 5 ? "right" : "left")} and one back";
                GameSettings.Set("preset", chef ? "chef" : "original");
                Array.Fill(Work.siGame.u8ItemList, 0);
                Work.siGame.u8EquipItem = 7;
                await Press(JoyButton.A);
                await Until(() => shown.activeSelf, "Presents");
                await Frames(60);
                for (int i = 0; i < 5; i++) await Turn(away);
                string gone = Marked();
                await Turn(back);
                Check(gone == "" && Marked() == $"{far}", $"Presents, {who}: the worn one leaves the ring ({gone}) and comes back at place {Marked()}");
                await Press(JoyButton.A);
                Check(Work.siGame.u8EquipItem != 7 && Marked() == (chef ? $"{middle}" : middle < far ? $"{middle},{far}" : $"{far},{middle}"), $"    another put on: marked as worn are {Marked()}");
                if (chef)
                {
                    await Press(JoyButton.A);
                    Check(Work.siGame.u8EquipItem == -1 && Marked() == "", $"    taken off again: none ({Marked()})");
                }
                await Press(JoyButton.B);
                await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
                await Frames(60);
            }
        GameSettings.Set("preset", "chef");
        // Closed while the worn one is just coming back into the ring: opened again, only the first place is marked.
        foreach (var (away, back) in new[] { (JoyButton.DpadRight, JoyButton.DpadLeft), (JoyButton.DpadLeft, JoyButton.DpadRight) })
        {
            Work.siGame.u8EquipItem = 7;
            await Press(JoyButton.A);
            await Until(() => shown.activeSelf, "Presents");
            await Frames(60);
            for (int i = 0; i < 5; i++) await Turn(away);
            pad.SetButton(back, true);
            await Until(() => Marked() != "", "the worn one coming back");
            pad.SetButton(back, false); pad.EndFrame();
            if (Get<bool>(screen, "_canAnimation")) throw new Exception("the ring has stopped already");
            await Press(JoyButton.B);
            if (shown.activeSelf) throw new Exception("cancel does not close a turning ring");
            await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
            await Frames(60);
            await Press(JoyButton.A);
            await Until(() => shown.activeSelf, "Presents");
            await Frames(60);
            Check(Marked() == "4" && ring.All(i => i.canvasRenderer.GetAlpha() == 1), $"Presents, closed as the worn one came back: opened again, marked is {Marked()}");
            await Press(JoyButton.A);
            Check(Work.siGame.u8EquipItem == -1 && Marked() == "", $"    taken off: none ({Marked()})");
            await Press(JoyButton.A);
            await Turn(back);
            await Press(JoyButton.A);
            Check(Work.siGame.u8EquipItem is not (-1 or 7) && Marked().Length == 1, $"    another put on: marked is {Marked()}");
            await Press(JoyButton.B);
            await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
            await Frames(60);
        }
        Work.siGame.u8EquipItem = before;
    }

    async Task Fly()
    {
        var mover = The<StartsMover>();
        foreach (var there in new[] { StartsMover.STAR_KIND.EARCH, StartsMover.STAR_KIND.OUJI_STAR })
        {
            var next = mover.PortStarKind + 1 >= StartsMover.STAR_KIND.MAX ? StartsMover.STAR_KIND.EARCH : mover.PortStarKind + 1;
            await Until(() => mover.PortCanTravel, "the Prince at rest");
            await Frames(30);
            await Press(next == there ? JoyButton.LeftShoulder : JoyButton.RightShoulder);
            await Until(() => mover.PortStarKind == there && mover.PortCanTravel, $"{there}");
            await Frames(120);
        }
    }

    async Task Guest()
    {
        GameSettings.Set("preset", "original");
        var mover = The<StartsMover>();
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        async Task Rest() { await Until(() => mover.PortCanTravel, "the Prince at rest"); await Frames(60); }
        async Task Key(Key key)
        {
            foreach (bool down in new[] { true, false }) { Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = down }); await Frames(4); }
        }
        async Task There(StartsMover.STAR_KIND kind) { await Until(() => mover.PortStarKind == kind, $"{kind}"); await Rest(); }
        await Rest();
        await Press(JoyButton.LeftShoulder);
        await There(StartsMover.STAR_KIND.KINOKO);
        Rewired.ReInput.DisconnectTestJoystick(Rewired.ReInput.controllers.Joysticks.Single());
        await Key(Godot.Key.Left);
        Rewired.ReInput.ConnectTestJoystick(pad, "Friend's Pad", "friend");
        await Frames(6);
        Check(input.Pad(0).ConnectCount == 0 && input.Pad(1).ConnectCount == 1, "Original REROLL, the Mushroom: a pad plugged in beside the keyboard is Player 2's");
        await Press(JoyButton.RightShoulder);
        Check(mover.PortStarKind == StartsMover.STAR_KIND.KINOKO, "    and doesn't leave the Mushroom while Player 1 is on the keyboard");
        await Key(Godot.Key.E);
        await There(StartsMover.STAR_KIND.OUJI_STAR);
        await Press(JoyButton.LeftShoulder);
        Check(mover.PortStarKind == StartsMover.STAR_KIND.KINOKO, "    away from it Player 1 flies back with the pad");
        await There(StartsMover.STAR_KIND.KINOKO);
        await Key(Godot.Key.Left);
        await Press(JoyButton.RightShoulder);
        Check(mover.PortStarKind == StartsMover.STAR_KIND.KINOKO, "    there a key makes it Player 2's only");
        await Key(Godot.Key.E);
        await There(StartsMover.STAR_KIND.OUJI_STAR);
        await Press(JoyButton.LeftShoulder);
        await There(StartsMover.STAR_KIND.KINOKO);
        await Press(JoyButton.RightShoulder);
        Check(mover.PortStarKind == StartsMover.STAR_KIND.OUJI_STAR, "    and without one it flies away again");
        GameSettings.Set("preset", "chef");
        await Rest();
    }

    async Task Controls()
    {
        var played = new int[2];
        for (int i = 0; i < 2; i++)
        {
            if (i == 0) await Choose(OujiStarRotator.OBJECT_TYPE.BIRD, 3); else await Press(JoyButton.A);
            await Until(() => SceneManager.GetActiveScene().name == "Option", "Controls");
            await Frames(90);
            Sounds();
            await Press(JoyButton.A);
            played[i] = Sounds();
            if (i == 1) { await ControlsPicture(); await ExtraRows(); await ChosenKeys(); }
            for (int back = 0; SceneManager.GetSceneByName("Option").IsValid(); back++) { if (back > 6) throw new Exception("Controls stays open"); await Press(JoyButton.B); await Frames(60); }
            await Frames(60);
        }
        Check(played[0] == played[1], $"Controls: the first confirm makes {played[0]} sounds from the quick menu, {played[1]} at the bird");
    }

    /// The controls picture over the bird's page follows the Control Type chosen in the Settings panel on top of it.
    async Task ControlsPicture()
    {
        var bird = The<KatamariPauseController>();
        var pictures = Get<U.GameObject[]>(bird, "panelDescription");
        string Shown() => string.Join(",", Enumerable.Range(0, pictures.Length).Where(n => pictures[n].activeInHierarchy));
        int first = Work.moveType[0];
        Check(Shown() == "", "Controls: no controls picture yet");
        await Press(JoyButton.Back);
        Check(Shown() == $"{first}", $"    its button shows the picture of Control Type {first} ({Shown()})");
        foreach (int type in new[] { 1 - first, first })
        {
            Setup.SettingsOverlay.Open();
            await Frames(3);
            SettingsControls.Rows()[0].Set(type);
            Setup.SettingsOverlay.Close();
            await Frames(3);
            Check(Work.moveType[0] == type && Shown() == $"{type}", $"    Control Type {type} chosen in Settings: the picture is {Shown()}'s");
        }
        Setup.SettingsOverlay.Open();
        await Frames(3);
        SettingsControls.Rows()[0].Set(1 - first);
        Setup.SettingsOverlay.Close();
        await Press(JoyButton.B);
        Check(Shown() == "", $"    and cancel leaves none up ({Shown()})");
        Setup.SettingsOverlay.Open();
        await Frames(3);
        SettingsControls.Rows()[0].Set(first);
        Setup.SettingsOverlay.Close();
        await Frames(3);
        Check(Shown() == "", $"    nor does a change after it bring one ({Shown()})");
    }

    /// The Tutorial switch is changed in the Settings panel over the bird's 2P page, where REROLL hides the Keyboard row that the extra ones are copied from.
    async Task ExtraRows()
    {
        var panel = Get<MyGame.UguiUtility>(The<KatamariPauseController>(), "mainUguiUtility");
        string Shown() => string.Join(" ", new[] { 4, 5, 6 }.Where(n => new[] { $"TextItem{n}", $"TextItemExp{n}", $"Button{n}L" }.All(part => panel.transform.Find(part) is { } row && row.gameObject.activeInHierarchy)));
        async Task Switch(bool on)
        {
            Setup.SettingsOverlay.Open();
            await Frames(3);
            GameSettings.Set("tutorialReplay", on);
            Setup.SettingsOverlay.Close();
            await Frames(3);
        }
        Check(Shown() == "4 5 6", $"Controls, 1P: Keyboard, Tutorial and Rock and Reroll are there ({Shown()})");
        foreach (bool on in new[] { false, true })
        {
            await Press(JoyButton.DpadRight);
            string second = Shown();
            await Switch(on);
            Check(second.TrimStart('4', ' ') == (on ? "5" : "5 6") && Shown() == (on ? "5 6" : "5"), $"    2P, the Tutorial row turned {(on ? "on" : "off")}: rows {second}, then {Shown()}");
            await Press(JoyButton.DpadLeft);
            Check(Shown() == (on ? "4 5 6" : "4 5"), $"    and back on 1P {Shown()}");
        }
    }

    /// The keys are changed at once and written when REROLL's screen is left with cancel. The port has two more ways out.
    async Task ChosenKeys()
    {
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        const int up = (int)MyGame.InputStatus.KeyMap.StickLeftUp;
        var before = input.GetKeyboardMap(up);
        var game = (Work.playMission, Work.u8GameMode, Work.u8Destination);
        var open = TutorialReplay.Open;
        // What the next start of the game reads.
        U.KeyCode Next() { input.DefaultKeyboardMap(); input.LoadSetting(); return input.GetKeyboardMap(up); }
        try
        {
            string went = null;
            TutorialReplay.Open = scene => went = scene;
            input.SetKeyboardMap(up, U.KeyCode.T);
            TutorialReplay.Begin();
            var kept = Next();
            Check(went == "TutorialOpening" && kept == U.KeyCode.T, $"Controls: a key chosen, then the Tutorial row: the next start has {kept}");
            TutorialReplay.Finish(Work);
            foreach (bool chef in new[] { false, true })
            {
                input.SetKeyboardMap(up, U.KeyCode.T);
                input.SaveSetting();
                GameSettings.Set("preset", chef ? "chef" : "original");
                input.SetKeyboardMap(up, U.KeyCode.Y);
                SaveFlow.Closing();
                kept = Next();
                Check(kept == (chef ? U.KeyCode.Y : U.KeyCode.T), $"    a key chosen, then the window closed, {(chef ? "Chef's choice" : "Original REROLL")}: the next start has {kept}");
            }
        }
        finally
        {
            GameSettings.Set("preset", "chef");
            TutorialReplay.Open = open;
            TutorialReplay.Finish(Work);
            (Work.playMission, Work.u8GameMode, Work.u8Destination) = game;
            input.DefaultKeyboardMap();
            input.SetKeyboardMap(up, before);
            input.SaveSetting();
        }
        await Frames(6);
    }

    /// The Home Planet needs some frames to be ready after cancel; REROLL's was there in the next one.
    async Task Collection()
    {
        SceneManager.LoadScene("UI_Collection_Top");
        await Until(() => SceneManager.GetActiveScene().name == "UI_Collection_Top" && Get<bool>(The<NiceCollection>(), "_canUpdate"), "the Collection");
        var menu = The<NiceCollection>();
        var sizes = U.Object.FindObjectsOfType<SelectPoint>().First(point => point.type == SelectPoint.Type.SIZE);
        var opened = new System.Collections.Generic.List<string>();
        void Opened(Scene scene, LoadSceneMode mode) { if (mode == LoadSceneMode.Single) opened.Add(scene.name); }
        SceneManager.sceneLoaded += Opened;
        try
        {
            Sounds();
            pad.SetButton(JoyButton.B, true);
            await Frames(2);
            pad.SetButton(JoyButton.B, false); pad.EndFrame();
            await Frames(1);
            if (opened.Count > 0) throw new Exception("the Home Planet came at once: nothing to press in");
            for (int i = 0; i < 4 && opened.Count == 0; i++)
            {
                typeof(NiceCollection).GetField("_selectedPoint", Any).SetValue(menu, sizes);
                pad.SetButton(JoyButton.A, i < 2);
                await Frames(1);
            }
            pad.EndFrame();
            int played = Sounds();
            await Until(() => opened.Contains("UI_MainMenu"), "the Home Planet");
            await Frames(60);
            Check(string.Join(" ", opened) == "UI_MainMenu", $"Collection, cancel and then confirm on Sizes: opens {string.Join(", then ", opened)}");
            Check(played == 1, $"    {played} sounds");
        }
        finally { SceneManager.sceneLoaded -= Opened; }
    }

    /// REROLL's Sound screen keeps what is changed in it until it is left: the Settings panel over it shows that.
    async Task SoundScreen()
    {
        await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
        var screen = The<UIOujiStarSound>();
        (Work.bgmVolume, Work.seVolume) = (1, 1);
        screen.Show(The<OujiStarCharacter>());
        var (bgm, se) = (Get<U.UI.Slider>(screen, "_slider_bgm"), Get<U.UI.Slider>(screen, "_slider_se"));
        (bgm.value, se.value) = (.5f, .25f);
        await Frames(3);
        string Rows() => string.Join(" ", SettingsControls.Volumes().Select(row => row.Get().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        Check(Rows() == "0.50 0.25", $"BGM and SE changed on the Sound screen: Settings over it shows {Rows()}");
        SettingsControls.Volumes()[0].Set(.75f);
        Check(Rows() == "0.75 0.25" && Mathf.IsEqualApprox(bgm.value, .75f), $"    a change in Settings is the Sound screen's too ({Rows()}, {bgm.value})");
        typeof(UIOujiStarSound).GetMethod("Hide", Any).Invoke(screen, null);
        await Frames(3);
        Check(Rows() == "0.75 0.25" && Mathf.IsEqualApprox(Work.seVolume, .25f), $"    and both keep it when that is left ({Rows()})");
        bgm.value = .1f;
        Check(Rows() == "0.75 0.25", $"    the closed screen's sliders say nothing ({Rows()})");
        await Frames(60);
    }

    /// The save file can't be written, and the player turns Autosave off and on again to try.
    async Task FailingSaves()
    {
        for (int back = 0; !The<OujiStarCharacter>().PortMenuReady; back++) { if (back > 8) throw new Exception("the house stays open"); await Press(JoyButton.B); await Frames(90); }
        AutosaveSign Sign() => U.Object.FindObjectsOfType<AutosaveSign>().FirstOrDefault();
        async Task Panel(bool on)
        {
            Setup.SettingsOverlay.Open("Saves");
            await Frames(3);
            GameSettings.Set("autosave", on);
            Setup.SettingsOverlay.Close();
            await Frames(3);
            SaveFlow.FinishWrite(wait: true);
            await Frames(20);
        }
        SaveFlow.Saved(SaveManager2.Slot.TWO);
        var block = SafeSave.SlotPath(SaveManager2.Slot.TWO) + ".tmp";
        Directory.CreateDirectory(block);
        Work.moveType[0] = 1 - Work.moveType[0];
        await Panel(true);
        var first = Sign();
        Check(SaveFlow.AutosaveFailed && first != null, "a save that can't be written: the sign says so");
        await Panel(true);
        Check(Sign() == first, "    another try that fails leaves it as it is");
        await Panel(false);
        Check(Sign() == null && !SaveFlow.AutosaveFailed, "    with Autosave turned off it goes");
        await Panel(true);
        Check(SaveFlow.AutosaveFailed && Sign() != null, "    turned on again and still failing, it is back");
        Directory.Delete(block);
        await Panel(true);
        Check(!SaveFlow.AutosaveFailed, "    until a save works");

        // A slow disk: Autosave is turned off while a save is on its way, and that one fails.
        await Frames(200); // the last "Autosaved" is gone
        Directory.CreateDirectory(block);
        using var go = new System.Threading.ManualResetEventSlim();
        SaveFlow.BeforeWrite = () => go.Wait();
        try
        {
            Work.moveType[0] = 1 - Work.moveType[0];
            SaveFlow.SettingsClosed();
            await Frames(3);
            bool writing = SaveFlow.StillWriting();
            Setup.SettingsOverlay.Open("Saves");
            await Frames(3);
            GameSettings.Set("autosave", false);
            Setup.SettingsOverlay.Close();
            await Frames(3);
            go.Set();
            for (int i = 0; i < 300 && SaveFlow.StillWriting(); i++) await Frames(1);
            await Frames(5);
            Check(writing && Sign() == null, $"Autosave turned off during a save that fails: no sign ({(Sign() is { } sign ? sign.GetComponent<U.UI.Text>().text : "")})");
            await Panel(true);
            Check(SaveFlow.AutosaveFailed && Sign() != null, "    turned on again and still failing, the sign says so");
            Setup.SettingsOverlay.Open("Saves");
            await Frames(3);
            GameSettings.Set("autosave", false);
            await Frames(3);
            GameSettings.Set("autosave", true);
            Setup.SettingsOverlay.Close();
            SaveFlow.FinishWrite(wait: true);
            await Frames(20);
            Check(SaveFlow.AutosaveFailed && Sign() != null, "    and it stays when Autosave goes off and on without leaving Settings");
        }
        finally { SaveFlow.BeforeWrite = null; go.Set(); }
        Directory.Delete(block);
        await Panel(true);
        Check(!SaveFlow.AutosaveFailed, "    until a save works again");
    }

    async Task House()
    {
        await Choose(OujiStarRotator.OBJECT_TYPE.HOME, 3);
        var house = The<UIOujiStarSave>();
        var slots = Get<SaveSlotSelector>(house, "_saveSlotSelector");
        await Until(house.Showing, "Save and Load");
        await Frames(30);
        var clicks = house.GetComponent<VSButtonClick>();
        U.UI.Button Picture(string name) => U.Object.FindObjectsOfType<U.UI.Button>().First(b => b.name == name && b.onClick.GetPersistentEventCount() > 0 && ReferenceEquals(b.onClick.GetPersistentTarget(0), clicks));
        async Task Leave()
        {
            await Until(() => Get<bool>(slots, "_canUpdate"), "the slots");
            await Press(JoyButton.B);
            Check(house.ShowingDialog(), "    cancel asks whether to stop saving");
            await Press(JoyButton.B);
            await Frames(90);
            Check(!slots.Showing() && !house.Showing(), "    and once more leaves the house for good");
            await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
            await Frames(60);
            await Press(JoyButton.A);
            await Until(house.Showing, "Save and Load again");
            await Frames(30);
        }
        foreach (bool chef in new[] { false, true })
        {
            GameSettings.Set("preset", chef ? "chef" : "original");
            string who = chef ? "Chef's choice" : "Original REROLL";
            if (Get<bool>(house, "_existSaveData")) throw new Exception("a slot is not empty");
            Sounds();
            await Click(Picture("load"));
            await Frames(30);
            Check(!slots.Showing() && Sounds() == 0, $"Save and Load, three empty slots, {who}: a click on Load does nothing");
            await Click(Picture("save"));
            int played = Sounds();
            Check(slots.Showing() == chef, $"    a click on Save {(slots.Showing() ? "opens the slots" : "does nothing")}");
            Check(played == (chef ? 1 : 0), $"    {played} sounds");
            if (slots.Showing()) await Leave();
        }
        SaveManager2.Save(Work, SaveManager2.Slot.TWO);
        await Press(JoyButton.B);
        await Until(() => The<OujiStarCharacter>().PortMenuReady, "the planet at rest");
        await Frames(60);
        await Press(JoyButton.A);
        await Until(house.Showing, "Save and Load, one game");
        await Frames(30);
        await Click(Picture("load"));
        Check(!slots.Showing() && !Get<bool>(house, "_selectedSave"), "one game saved: a click on Load lights it");
        await Click(Picture("save"));
        Check(!slots.Showing() && Get<bool>(house, "_selectedSave"), "    a click on Save lights that");
        await Click(Picture("save"));
        Check(slots.Showing(), "    and a second one opens the slots");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PlanetScreensContract : Godot.Node { }
#endif
