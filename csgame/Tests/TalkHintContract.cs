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
using MyGame;
using MyGame.InputStatus;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The button that joins the star when the King waits (Host/TalkHint), in Make a Star 1 with the game itself. Headless;
/// HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/talk_hint_contract.tscn -- --start-mission 1 --start-mission-direct
/// REROLL's star comes and goes once a second, up to half there. The button comes after two and a half seconds, is the
/// one of the device in use that really moves the talk on, and goes with the line. It is not there in lines that go on by
/// themselves, in 2-player games, in Original REROLL, US mode and PS2-faithful mode, nor after three lines moved on.
public partial class TalkHintContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const string Long = "@TUTO_A_1", Either = "@COM_HOSHIKUZU";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static InputController Input => SingletonMonoBehaviour<InputController>.Instance;
    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);

    TouchGamepad pad;
    Joystick plugged;
    MsgSys talk;
    U.GameObject star;
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count, JoyButton? held = null)
    {
        while (count-- > 0)
        {
            pad?.EndFrame();
            if (held is { } button) pad?.SetButton(button, true);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (held is { } was) pad?.SetButton(was, false);
        }
    }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception("never: " + what);
            await Frames(1, i % 20 < 3 ? press : null);
        }
    }

    async Task Press(JoyButton button) { await Frames(3, button); await Frames(2); }

    async Task Press(Key key)
    {
        foreach (bool down in new[] { true, false })
        {
            using var press = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = down };
            Godot.Input.ParseInputEvent(press);
            await Frames(3);
        }
    }

    /// One controller at a time, taken into the hands with a button that does nothing here.
    async Task Hold(string name, string guid)
    {
        if (plugged != null) ReInput.DisconnectTestJoystick(plugged);
        plugged = ReInput.ConnectTestJoystick(pad = new TouchGamepad(), name, guid);
        await Frames(5);
        await Press(JoyButton.LeftShoulder);
    }
    Task Xbox() => Hold("Xbox 360 Controller", "030000005e0400008e02000000010000");
    Task SwitchPro() => Hold("Nintendo Switch Pro Controller", "030000007e0500000920000000010000");
    Task DualSense() => Hold("PS5 Controller", "030000004c050000e60c000000010000");

    static void Forget() => typeof(TalkHint).GetField("movedOn", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, 0);

    /// How much of the button is there; 0 for none.
    float Hint() => star.transform.Find("TalkHint") is { } hint && hint.gameObject.activeInHierarchy && hint.GetComponent<U.UI.Image>() is { enabled: true, sprite: not null } image ? image.color.a : 0;
    U.Texture2D Picture() => star.transform.Find("TalkHint").GetComponent<U.UI.Image>().sprite.texture;
    static U.Texture2D Button(IconType icons, KeyMap key, PadType pad) => PadPrompts.Apply(0, key, icons, Input.keyImage.GetPadTexture(icons, key, pad));

    /// The King begins a talk, and its first page is cut short to wait for the player.
    async Task Say(string id)
    {
        talk.gYm_MessageForceEnd();
        talk.gYm_MessageSystemEnable();
        await Frames(5);
        talk.gYm_MessageRequest(id);
        await Waits();
    }

    async Task Waits()
    {
        for (int i = 0; !star.activeInHierarchy; i++)
        {
            if (i > 3000) throw new Exception("the page never waits");
            talk.GetType().GetField("isSelectDown", Any).SetValue(talk, !star.activeInHierarchy && i % 20 == 19);
            await Frames(1);
        }
        talk.GetType().GetField("isSelectDown", Any).SetValue(talk, false);
    }

    /// Frames until the button begins to show, up to `most`; -1 if it doesn't.
    async Task<int> Comes(int most = 260)
    {
        for (int frame = 0; frame < most; frame++) { if (Hint() > 0) return frame; await Frames(1); }
        return -1;
    }

    public override async void _Ready()
    {
        int code = 0;
        string us = System.Environment.GetEnvironmentVariable("KATAMARI_US_MODE"), faithful = System.Environment.GetEnvironmentVariable("KATAMARI_FAITHFUL_MODE");
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", null);
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            await Xbox();
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
            talk = Work.objMessage.GetComponent<MsgSys>();
            star = Field<U.GameObject>(talk, "objSkipMark");
            await Until(() => { talk.gYm_MessageForceEnd(); return Work.u8SwFreeze == 0; }, "the end of the opening talk");
            Forget(); // the opening's lines, moved on above
            foreach (var first in typeof(GlobalWork).GetFields(Any).Where(field => field.Name.StartsWith("u8Sw1st"))) first.SetValue(Work, Convert.ChangeType(1, first.FieldType)); // his first-time lines are over
            Work.u8SwReduceTime = Define.OFF; // the clock stands still
            await Star();
            await Devices();
            await Silent();
            await Known();
            if (failures == 0) GD.Print($"talk-hint-contract: PASS {checks}");
            else { GD.PrintErr($"talk-hint-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("talk-hint-contract: FAIL " + e); code = 1; }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", us); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", faithful); }
        GetTree().Quit(code);
    }

    async Task Star()
    {
        await Say(Long);
        var image = star.GetComponent<U.UI.Image>();
        var seen = new float[61];
        for (int i = 0; i < seen.Length; i++) { seen[i] = image.color.a; await Frames(1); }
        Check(((U.RectTransform)star.transform).sizeDelta.x == 24 && seen.Max() is > .49f and < .51f && seen.Min() < .02f && seen[60] < .02f && Array.IndexOf(seen, seen.Max()) is > 25 and < 35,
            $"REROLL's star, 24 units: from {seen.Min():0.00} to {seen.Max():0.00} there and back in a second");
    }

    async Task Devices()
    {
        await Say(Long);
        int came = await Comes();
        Check(came is >= 145 and <= 160, $"an Xbox pad: a button after {came} frames");
        if (came < 0) throw new Exception("no button");
        Check(Hint() < .2f, $"    which fades in ({Hint():0.00})");
        await Frames(25);
        Check(Hint() == 1, $"    ({Hint():0.00})");
        Check(Picture() == Button(IconType.PC, KeyMap.A, PadType.XInput), "    A");
        await DualSense();
        Check(Picture() == Button(IconType.PS4, KeyMap.A, PadType.PS4), "a DualSense taken up meanwhile: Cross");
        GameSettings.Set(PadPrompts.ConfirmSetting, "circle");
        await Frames(2);
        Check(Picture() == Button(IconType.PS4, KeyMap.B, PadType.PS4), "    Circle, when Settings says Circle confirms");
        GameSettings.Set(PadPrompts.ConfirmSetting, "auto");
        await Frames(2);
        Check(Picture() == Button(IconType.PS4, KeyMap.A, PadType.PS4), "    and Cross again");
        await Press(Key.J);
        Check(Picture() == Input.keyImage.GetKeyTexture(U.KeyCode.Return), "the keyboard: Return (Enter)");
        var place = (U.RectTransform)star.transform.Find("TalkHint");
        var window = (U.RectTransform)Field<U.GameObject>(talk, "objWindow").transform;
        U.Vector3 At(float x, float y) => window.InverseTransformPoint(place.TransformPoint(new U.Vector3(x, y, 0)));
        float words = Field<U.GameObject[]>(talk, "objTextOne").Where(letter => letter != null && letter.activeInHierarchy).Max(letter => window.InverseTransformPoint(letter.transform.position).x);
        float left = At(-35, 0).x, bottom = At(0, -35).y; // Return is the widest picture
        Check(left > words + 20 && left > window.InverseTransformPoint(star.transform.TransformPoint(((U.RectTransform)star.transform).rect.center)).x + 8 && bottom > window.rect.yMin && place.lossyScale.x > 0,
            $"it stands right of the star and of every word ({left:0}, the last letter at {words:0}), above the balloon's lower edge ({bottom:0} of {window.rect.yMin:0})");
        talk.gYm_MessageForceEnd();
        await Frames(10);
        Check(Hint() == 0, "it goes with the talk");

        // A balloon that reaches past the screen takes the star with it (the result, in German). Within one frame: the talk puts the star back.
        await Say(Long);
        var screen = (U.RectTransform)star.GetComponentInParent<U.Canvas>().rootCanvas.transform;
        star.transform.position = screen.TransformPoint(new U.Vector3(screen.rect.xMax + 10, 0, 0));
        for (int i = 0; i < 260; i++) TalkHint.Step(talk, star, true, 0, Field<int>(talk, "u16DispStartPoint"));
        place = (U.RectTransform)star.transform.Find("TalkHint");
        float right = screen.InverseTransformPoint(place.TransformPoint(new U.Vector3(35, 0, 0))).x;
        Check(Hint() > 0 && right < screen.rect.xMax && right > screen.rect.xMax - 30, $"it stays on the screen when the star doesn't ({right:0} of {screen.rect.xMax:0})");

        await Say(Long);
        await Xbox();
        for (int i = 0; i < 5; i++) { await Press(JoyButton.X); await Frames(20); }
        Check(await Comes() >= 0, "a wrong button does not put it off for long");
        await Say(Long);
        await Frames(60);
        Work.u8Pause = Define.ON;
        await Frames(200);
        bool over = Hint() > 0;
        Work.u8Pause = Define.OFF;
        came = await Comes();
        Check(!over && came is > 80 and < 100, $"a pause does not count ({came} frames after it)");
    }

    async Task Silent()
    {
        async Task None(string label, string id = Long)
        {
            await Say(id);
            Check(await Comes() < 0, $"{label}: the star alone");
            talk.gYm_MessageForceEnd();
        }
        GameSettings.Set("preset", "original");
        await None("Original REROLL");
        GameSettings.Set("preset", "chef");
        foreach (var mode in new[] { "KATAMARI_US_MODE", "KATAMARI_FAITHFUL_MODE" })
        {
            System.Environment.SetEnvironmentVariable(mode, "1");
            await None(mode);
            System.Environment.SetEnvironmentVariable(mode, null);
        }
        // Within one frame: this level has no second player for the rest of the game to find.
        foreach (var (mode, comes) in new[] { (GAMEINFO_MODE.GAMEINFO_MODE_VS, false), (GAMEINFO_MODE.GAMEINFO_MODE_1P, true) })
        {
            await Say(Long);
            Work.u8GameInfoMode = mode;
            for (int i = 0; i < 260; i++) TalkHint.Step(talk, star, true, 0, Field<int>(talk, "u16DispStartPoint"));
            Work.u8GameInfoMode = GAMEINFO_MODE.GAMEINFO_MODE_1P;
            Check(Hint() > 0 == comes, comes ? "    and the button in a 1-player game" : "a 2-player game: the star alone");
        }

        // A line that goes on by itself, or by a press as well, shows REROLL's star until its time is over.
        await Say(Either);
        int auto = Field<int>(talk, "u8Auto"), shown = 0, frames = 0;
        for (; talk.gYm_MessageCheckJob() != 0 && star.activeInHierarchy && frames < 2000; frames++) { if (Hint() > 0) shown++; await Frames(1); }
        Check(auto == 2 && shown == 0, $"a line that goes on by itself after {frames} frames: the star alone");
    }

    async Task Known()
    {
        for (int i = 0; i < 4; i++) { await Say(Long); talk.gYm_MessageForceEnd(); await Frames(3); } // what his talks do at Start
        await Say(Long);
        Check(await Comes() >= 0, "after four talks taken away, as Start does, it still comes");
        int Page() => Field<int>(talk, "u16DispStartPoint");
        async Task Moves(string label, Func<Task> press)
        {
            int before = Page();
            await press();
            await Frames(3);
            Check(Page() > before && Hint() == 0, $"{label} moves the line on, and the button goes");
            await Waits();
        }
        await Moves("A on the Xbox pad", () => Press(JoyButton.A));
        Check(await Comes() >= 0, "one line moved on: it comes");
        await DualSense();
        await Moves("Cross on the DualSense", () => Press(JoyButton.A));
        Check(await Comes() >= 0, "two: it comes");
        await Moves("Return", () => Press(Key.Enter));
        Check(await Comes() < 0, "three: it is known");
        await Say(Long);
        Check(await Comes() < 0, "    in the next talk too");
        talk.gYm_MessageForceEnd();

        Forget();
        await SwitchPro();
        await Say(Long);
        bool came = await Comes() >= 0;
        Check(came && Picture() == Button(IconType.PC, KeyMap.A, PadType.XInput), $"a Switch Pro pad: REROLL's PC picture of the lower button, as in all its prompts ({(came ? Picture().name : "none")})");
        await Moves("that button", () => Press(JoyButton.A));
        talk.gYm_MessageForceEnd();
    }
}
#else
namespace KatamariReroll.Tests;
public partial class TalkHintContract : Godot.Node { }
#endif
