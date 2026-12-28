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

/// What a confirm or a click on the planets picks is what the screen shows, with the game itself. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/planet_picks_contract.tscn -- --start-mission planet
/// - Space Mushroom, flown away from and back: confirm never takes a cousin of the last visit that nothing shows
///   (Original REROLL does), and one who stands under the hand is shown and can be taken.
/// - Earth: Cancel on the Normal/Eternal question, asked just as the Prince swam off the place, leaves nothing chosen.
/// - Quick menu: the Prince stops in front of each place on his planet, not inside it.
/// - Quick menu: a double click on a group opens it and starts nothing; a click after it does.
public partial class PlanetPicksContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T Menu<T>(string name) => (T)typeof(PlanetQuickMenu).GetField(name, Any).GetValue(null);
    static T The<T>() where T : U.Object => U.Object.FindObjectOfType<T>() ?? throw new Exception($"no {typeof(T).Name}");

    readonly Rewired.TouchGamepad first = new(), second = new();
    Rewired.TouchGamepad pad; // the one in hand
    Rewired.Joystick ones;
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
                Array.Fill(Work.siGame.oujiArray, 1);
                foreach (int id in new[] { 1, 2, 3, 4, 10 }) Work.siMission[id].u16ClearCount = 1; // the Eternal level at Make a Star 4's place
                Work.siMission[3].u8SwAppear = 1;
                Work.siGame.explainedEternal = 1;
            };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            ones = Rewired.ReInput.ConnectTestJoystick(pad = first, "Contract Pad");
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet");
            await Frames(120);

            await Mushroom();
            await EternalCancel();
            await StandsOutside();
            await TakesBack();
            await Presents();
            await DoubleClick();

            if (failures == 0) GD.Print($"planet-picks-contract: PASS {checks}");
            else { GD.PrintErr($"planet-picks-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("planet-picks-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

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

    async Task Fly(StartsMover.STAR_KIND there)
    {
        var mover = The<StartsMover>();
        await Until(() => mover.PortCanTravel, "the Prince at rest");
        await Frames(30);
        await Press(there == StartsMover.STAR_KIND.KINOKO || mover.PortStarKind == StartsMover.STAR_KIND.EARCH ? JoyButton.LeftShoulder : JoyButton.RightShoulder);
        await Until(() => mover.PortStarKind == there && mover.PortCanTravel, $"{there}");
        await Frames(60);
    }

    async Task Mushroom()
    {
        await Fly(StartsMover.STAR_KIND.KINOKO);
        var ui = The<UIKinoko>();
        var selector = U.Object.FindObjectsOfType<KinokoItokoSelector>().Single(one => Get<bool>(one, "IsOnePlayer"));
        var name = Get<U.UI.Text>(ui, "_text_playerLName");
        var picture = Get<U.UI.RawImage>(ui, "_rImage_playerL");
        var home = ui.Get1PlayerCursor();
        bool Shown() => name.gameObject.activeSelf && picture.gameObject.activeSelf;
        string Said() => $"taken {UIKinoko.selectCharacter1Player}, {(Shown() ? $"shown \"{name.text}\"" : "nothing shown")}";

        // One cousin stands under the hand, as may happen on any arrival. The hand passes over the others: they count as the Mushroom's underside.
        var cousin = U.Object.FindObjectsOfType<KinokoItokoSelectable>().First(one => one.gameObject.activeInHierarchy && !one.isBack && one.indexOuji > 0 && one.kinokoMover != null);
        foreach (var one in U.Object.FindObjectsOfType<KinokoItokoSelectable>()) one.isBack = true;
        var body = cousin.GetComponent<U.BoxCollider>();
        async Task Stand()
        {
            cousin.kinokoMover.enabled = false;
            cousin.isBack = false;
            await Frames(2);
            var ray = Get<U.Camera>(selector, "_camera").ScreenPointToRay(home);
            var at = body.transform.TransformPoint(body.center);
            float along = U.Vector3.Dot(at - ray.origin, ray.direction);
            cousin.transform.position += ray.GetPoint(along) - at;
            U.Physics.SyncTransforms();
            typeof(KinokoItokoSelector).GetField("_beforeCursorPos", Any).SetValue(selector, new U.Vector3(-1, -1, -1)); // the hand's first look
            await Frames(5);
        }
        foreach (bool chef in new[] { false, true })
        {
            GameSettings.Set("preset", chef ? "chef" : "original");
            string who = chef ? "Chef's choice" : "Original REROLL";
            await Stand();
            Check(Shown() && UIKinoko.selectCharacter1Player == 0, $"{who}, the Mushroom: the cousin under the hand is shown ({Said()})");
            await Fly(StartsMover.STAR_KIND.OUJI_STAR);
            cousin.isBack = true; // he has walked on meanwhile
            await Fly(StartsMover.STAR_KIND.KINOKO);
            Check(!Shown(), $"    flown away and back: {Said()}");
            await Press(JoyButton.A);
            await Frames(10);
            int taken = UIKinoko.selectCharacter1Player;
            Check(chef ? taken == 0 : taken == cousin.indexOuji && !Shown(), $"    confirm: {Said()}{(chef ? "" : ", as in REROLL")}");
            if (taken != 0) await Press(JoyButton.B);
            if (!chef) { pad.SetAxis(JoyAxis.LeftX, 1f); await Frames(6); pad.SetAxis(JoyAxis.LeftX, 0f); await Frames(6); selectorHome(); }
        }
        await Stand();
        Check(Shown(), $"Chef's choice, a cousin under the hand after that: {Said()}");
        await Press(JoyButton.A);
        await Frames(10);
        Check(UIKinoko.selectCharacter1Player == cousin.indexOuji && Shown(), $"    confirm takes him: {Said()}");
        await Press(JoyButton.B);
        await Frames(10);
        Check(UIKinoko.selectCharacter1Player == 0, $"    and cancel lets him go: {Said()}");

        // Player 1's pad goes while a cousin stands under the hand, and Player 2 flies away and back with the one left.
        var twos = Rewired.ReInput.ConnectTestJoystick(second, "Second Pad");
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        await Frames(10);
        await Stand();
        Check(Shown(), $"Two pads, a cousin under Player 1's hand: {Said()}");
        Rewired.ReInput.DisconnectTestJoystick(ones);
        await Frames(10);
        Check(PadSharing.PlayerOneAway(input) && !Shown(), $"    Player 1's pad goes: {Said()}");
        pad = second;
        await Fly(StartsMover.STAR_KIND.OUJI_STAR);
        await Fly(StartsMover.STAR_KIND.KINOKO);
        await Press(JoyButton.A);
        Check(PadSharing.PlayerOneAway(input) && !Shown() && UIKinoko.selectCharacter1Player == 0, $"    Player 2 flies away and back: {Said()}");
        ones = Rewired.ReInput.ConnectTestJoystick(pad = first, "Contract Pad");
        await Frames(10);
        await Stand();
        await Press(JoyButton.A);
        await Frames(10);
        Check(!PadSharing.PlayerOneAway(input) && Shown() && UIKinoko.selectCharacter1Player == cousin.indexOuji, $"    Player 1's is back, and confirm takes the cousin under the hand: {Said()}");
        await Press(JoyButton.B);
        await Frames(10);
        Rewired.ReInput.DisconnectTestJoystick(twos);
        await Frames(10);
        await Fly(StartsMover.STAR_KIND.OUJI_STAR);

        void selectorHome() => ui.SetOnePlayerCursor(home);
    }

    async Task EternalCancel()
    {
        await Fly(StartsMover.STAR_KIND.EARCH);
        var earth = The<EarchRotator>();
        var ui = Get<UICommon>(earth, "_uiCommon");
        var spot = earth.PortMissionSpots.Where(one => one != null).Select(one => one.GetComponent<EarchObject>()).Single(one => one != null && one.missionNo == DefineEnum.GAMEINFO_MIS.GAMEINFO_MIS_03);
        U.Quaternion There() { var centre = earth.PortSphere.position; return U.Quaternion.FromToRotation(spot.transform.position - centre, earth.PortCharacter.position - centre) * earth.PortSphere.rotation; }
        var box = spot.GetComponent<U.Collider>();
        if (!box.enabled || !GlobalManager.IsEternal(Work, spot.missionNo)) throw new Exception($"Make a Star 4 is not open: collider {box.enabled}, bounds {box.bounds}, cleared {Work.siMission[3].u16ClearCount} {Work.siMission[10].u16ClearCount}, appear {Work.siMission[3].u8SwAppear}, selectable {earth.PortCanSelect}");
        // He leaves the place in a frame in which no physics step reports it (every other one), and confirm comes in the next.
        bool asked = false;
        for (int i = 0; i < 6 && !asked; i++)
        {
            earth.PortSphere.rotation = There();
            await Until(() => earth.PortSelected == spot, "Make a Star 4's place");
            await Frames(10 + i);
            pad.SetButton(JoyButton.A, true); // the Earth sees it in the second frame from here
            await Frames(1);
            if (!earth.PortCanSelect) throw new Exception("confirm came before he left the place");
            earth.PortSphere.rotation = U.Quaternion.AngleAxis(60, U.Vector3.right) * earth.PortSphere.rotation;
            await Frames(3);
            pad.SetButton(JoyButton.A, false); pad.EndFrame();
            await Frames(6);
            asked = ui.DisplaingEternalDialog();
        }
        if (!asked) throw new Exception("the question never opened as he left the place");
        await Frames(20);
        await Press(JoyButton.B);
        await Frames(20);
        Check(!ui.DisplaingEternalDialog() && earth.PortSelected == null, $"Earth, Cancel on the Eternal question after he has left the place: {(earth.PortSelected == null ? "nothing" : earth.PortSelected.missionNo.ToString())} is chosen");
        await Press(JoyButton.A);
        Check(!ui.DisplaingEternalDialog(), "    and confirm out at sea asks nothing");
        if (ui.DisplaingEternalDialog()) { await Frames(20); await Press(JoyButton.B); await Frames(20); }

        earth.PortSphere.rotation = There();
        await Until(() => earth.PortSelected == spot, "Make a Star 4's place again");
        await Frames(10);
        await Press(JoyButton.A);
        await Until(ui.DisplaingEternalDialog, "the question");
        await Frames(20);
        await Press(JoyButton.B);
        await Frames(20);
        Check(!ui.DisplaingEternalDialog() && earth.PortSelected == spot, "    Cancel while he is still there: the place stays chosen");
        await Fly(StartsMover.STAR_KIND.OUJI_STAR);
    }

    async Task StandsOutside()
    {
        var prince = The<OujiStarCharacter>();
        await Until(() => prince.PortMenuReady && !PlanetQuickMenu.Blocking, "the planet at rest");
        await Frames(60);
        await Press(JoyButton.Back);
        await Frames(20);
        await Press(JoyButton.A); // the Home Planet group
        await Frames(60);
        var rotator = The<OujiStarRotator>();
        int count = Menu<ICollection>("rows").Count;
        foreach (int fps in new[] { 60, 30 })
        {
            U.Time.captureFramerate = fps;
            foreach (var way in new[] { JoyButton.DpadDown, JoyButton.DpadUp })
                for (int i = 0; i < count; i++)
                {
                    await Press(way);
                    await Frames(fps * 3 / 2);
                    var item = ((IList)Menu<object>("rows"))[Menu<int>("cursor")];
                    var home = Get<OujiStarObject>(item, "Home");
                    var body = rotator.PortCharacter;
                    // REROLL's own walk keeps this ball, at his feet, out of things (his transform's up points down).
                    var inside = U.Physics.OverlapSphere(body.position + body.up * .1f, .04f).Where(c => !c.isTrigger && !c.transform.IsChildOf(body) && !(c is U.SphereCollider && c.transform == rotator.PortSphere) && c.name != "sphere").Select(c => c.name).ToArray();
                    var centre = rotator.PortSphere.position;
                    float angle = U.Vector3.Angle(home.transform.position - centre, body.position - centre);
                    Check(inside.Length == 0 && !PlanetQuickMenu.Walking && prince.GetSelectedObjectType() == home.type,
                        $"quick menu, {fps} fps, {way}: at {home.type} he stands {(inside.Length == 0 ? "outside" : "inside " + string.Join("+", inside))}, {angle:0.0} degrees from its middle; {prince.GetSelectedObjectType()?.ToString() ?? "nothing"} is lit{(PlanetQuickMenu.Walking ? ", and he still walks" : "")}");
                }
        }
        U.Time.captureFramerate = 60;
        await Press(JoyButton.Back);
        await Frames(30);
    }

    async Task Button(Vector2 at, bool down, bool twice = false)
    {
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down, DoubleClick = twice, Position = at, GlobalPosition = at });
        await Frames(2);
    }

    /// Cancel while the Prince is on his way to the row chosen: the menu is there again, and nothing opens.
    async Task TakesBack()
    {
        await Press(JoyButton.Back);
        await Frames(20);
        IList Rows() => (IList)Menu<object>("rows");
        for (int i = 0; i < 9 && Get<object>(Get<IList>(Rows()[Menu<int>("cursor")], "Children")[0], "Earth") == null; i++) await Press(JoyButton.DpadDown);
        await Press(JoyButton.A);
        var group = Menu<object>("group");
        await Press(JoyButton.A);
        if (group == null || Menu<object>("confirmed") == null) throw new Exception("no star is on its way");
        await Press(JoyButton.B);
        Check(Menu<object>("confirmed") == null && Menu<bool>("open") && Menu<object>("group") == group, "quick menu, Cancel on the way to a star: it is taken back, and the menu stays");
        // A click on a row while he was on the way is not kept for after the Cancel.
        foreach (int other in new[] { 0, 1 })
        {
            await Press(JoyButton.A);
            await Frames(40); // more than a double click
            var row = GetTree().Root.GetFinalTransform() * Menu<VBoxContainer>("rowBox").GetChild<Control>((Menu<int>("cursor") + other) % Rows().Count).GetGlobalRect().GetCenter();
            using (var move = new InputEventMouseMotion { Position = row, GlobalPosition = row }) Input.ParseInputEvent(move);
            await Frames(3);
            await Button(row, true); await Button(row, false);
            if (Menu<object>("confirmed") == null) throw new Exception("he is there before the Cancel");
            await Press(JoyButton.B);
            Check(Menu<object>("confirmed") == null && Menu<bool>("open") && Menu<object>("group") == group, $"    also after a click on {(other == 0 ? "the same" : "another")} row on the way");
            while (Menu<object>("confirmed") != null) await Press(JoyButton.B);
        }
        await Frames(240);
        Check(Menu<bool>("open") && The<EarchRotator>().isActiveAndEnabled && !Get<UICommon>(The<EarchRotator>(), "_uiCommon").DisplaingEternalDialog(), "    and nothing opens when he is there");
        if (Menu<bool>("open")) await Press(JoyButton.Back);
        await Fly(StartsMover.STAR_KIND.OUJI_STAR);
    }

    /// The Prince stands at the Presents: a double click on their row opens the page, and its second press wears nothing there.
    async Task Presents()
    {
        var (items, worn) = (Work.siGame.u8SwItem.ToArray(), Work.siGame.u8EquipItem);
        var fresh = Work.siGame.u8ItemList.ToArray();
        var page = Get<U.GameObject>(The<UIOujiStarPresent>(), "_go_present");
        foreach (int wears in new[] { 3, -1 })
        {
            Array.Fill(Work.siGame.u8SwItem, 1); Array.Fill(Work.siGame.u8ItemList, 0);
            Work.siGame.u8EquipItem = wears;
            if (wears < 0) Work.siGame.u8ItemList[5] = 1;
            await Until(() => The<OujiStarCharacter>().PortMenuReady && !PlanetQuickMenu.Blocking, "the planet at rest");
            await Frames(60);
            await Press(JoyButton.Back);
            await Frames(20);
            await Press(JoyButton.A);
            var rows = (IList)Menu<object>("rows");
            int at = Enumerable.Range(0, rows.Count).First(i => Get<OujiStarObject>(rows[i], "Home").type == OujiStarRotator.OBJECT_TYPE.PRESENT);
            for (int i = 0; Menu<int>("cursor") != at; i++) { if (i > 9) throw new Exception("the row can't be reached"); await Press(JoyButton.DpadDown); }
            await Frames(120);
            var row = GetTree().Root.GetFinalTransform() * Menu<VBoxContainer>("rowBox").GetChild<Control>(at).GetGlobalRect().GetCenter();
            using (var move = new InputEventMouseMotion { Position = row, GlobalPosition = row }) Input.ParseInputEvent(move);
            await Frames(3);
            await Button(row, true); await Button(row, false);
            await Frames(8);
            bool opened = page.activeInHierarchy;
            await Button(row, true, twice: true); await Button(row, false);
            await Frames(5);
            Check(opened && page.activeInHierarchy && Work.siGame.u8EquipItem == wears, $"quick menu, a double click on Presents: {(opened ? "the page opens" : "no page")}, {wears} was worn and {Work.siGame.u8EquipItem} is");
            await Frames(40);
            int before = Work.siGame.u8EquipItem;
            await Button(row, true); await Button(row, false);
            await Frames(5);
            Check(Work.siGame.u8EquipItem != before, "    a click after it does what it does there");
            await Press(JoyButton.B);
            await Frames(40);
        }
        items.CopyTo(Work.siGame.u8SwItem, 0); fresh.CopyTo(Work.siGame.u8ItemList, 0); Work.siGame.u8EquipItem = worn;
    }

    async Task DoubleClick()
    {
        await Until(() => The<OujiStarCharacter>().PortMenuReady && !PlanetQuickMenu.Blocking, "the planet at rest");
        await Frames(60);
        await Press(JoyButton.Back);
        if (!Menu<bool>("open")) throw new Exception("the quick menu did not open");
        await Frames(20);
        Vector2 Row(int at) => GetTree().Root.GetFinalTransform() * Menu<VBoxContainer>("rowBox").GetChild<Control>(at).GetGlobalRect().GetCenter();
        var row = Row(0);
        using (var move = new InputEventMouseMotion { Position = row, GlobalPosition = row }) Input.ParseInputEvent(move);
        await Frames(3);
        await Button(row, true); await Button(row, false);
        Check(Menu<object>("group") != null && Menu<object>("confirmed") == null, "quick menu: a click on Home Planet opens the group");
        await Button(row, true, twice: true); await Button(row, false);
        await Frames(3);
        bool still = Menu<bool>("open") && Menu<object>("group") != null && Menu<object>("confirmed") == null;
        Check(still, "    the second press of a double click chooses nothing in it");
        if (!still) return;
        await Frames(40);
        await Button(row, true); await Button(row, false);
        await Frames(2);
        Check(!Menu<bool>("open") || Menu<object>("confirmed") != null, "    a click after it does");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PlanetPicksContract : Godot.Node { }
#endif
