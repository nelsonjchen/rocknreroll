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
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// What goes on during the look with the Prince's eyes (L1), in Make a Star 1. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/look_catch_contract.tscn -- --start-mission 1 --start-mission-direct
/// - The King's talk about the first photo stops the game: a clip of the Switch's rumble (water, dash) ends with it, and
///   what a last bump has left plays out. No real DualSense: a test pad whose coils are posed as open.
/// - A thing that comes to the katamari during the look is not in the picture either, and is back with the katamari
///   (Chef's choice; in Original REROLL it hangs in the empty air).
public partial class LookCatchContract : Node
{
    const BindingFlags In = BindingFlags.Static | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    async Task Frames(int count) { while (count-- > 0) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); pad.EndFrame(); } }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never: {what} (state {Work?.u8State}, view {Work?.oujiViewMode[0]})");
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        if (press is { } last) pad.SetButton(last, false);
        await Frames(2);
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
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            var stick = Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
            await Quiet();
            Engine.MaxFps = 0;
            foreach (bool chef in new[] { false, true }) await Catch(chef);
            await Catch(true, falls: true);
            foreach (int clip in new[] { 1, 10, 2 }) await FirstPhoto(stick, clip);
            if (failures == 0) GD.Print($"look-catch-contract: PASS {checks}");
            else { GD.PrintErr($"look-catch-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("look-catch-contract: FAIL " + e); code = 1; }
        typeof(DualSenseHaptics).GetField("backend", In).SetValue(null, Enum.Parse(typeof(DualSenseHaptics).GetField("backend", In).FieldType, "None"));
        GetTree().Quit(code);
    }

    async Task Quiet()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int still = 0; still < 60; still++)
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"the King never stops talking (state {Work.u8State}, freeze {Work.u8SwFreeze}, view {Work.oujiViewMode[0]})");
            var talk = Work.manGame.sMsgSys;
            if (talk.gYm_MessageCheckJob() != 0) { still = 0; typeof(MsgSys).GetField("isKeySkip", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(talk, true); }
            await Frames(1);
        }
    }

    static bool Looking => Work.oujiViewMode[0] == 2 && !Work.player[0].katamari.activeSelf;
    static bool Drawn(AttachableProp prop) => prop.GetComponentsInChildren<U.Renderer>().Any(r => r.enabled && !r.forceRenderingOff);

    async Task Catch(bool chef, bool falls = false)
    {
        GameSettings.Set("preset", chef ? "chef" : "original");
        Work.s32RemainTime = 9000; // the level goes on for five minutes
        string who = chef ? "Chef's choice" : "Original REROLL";
        await Until(() => Looking, "the look", JoyButton.LeftShoulder);
        await Frames(20);
        // Small and at rest: the katamari is let down on one after the other until one sticks.
        AttachableProp caught = null;
        foreach (var prop in Work.listProp.Where(p => p && p.isDisp && !p.IsAttachedToKatamari && p.parentPropID == -1 && p.s32KataCatchDiameter * 2 < Work.katamariDiameterInt[0]).Take(40).ToArray())
        {
            var at = prop.transform.position;
            if (!DebugSnapshot.Teleport(at.x, at.y + Work.katamariDiameterInt[0] * .0006f, at.z, out _)) continue;
            for (int i = 0; i < 40 && caught == null && Looking; i++) { await Frames(1); if (prop.IsAttachedToKatamari) caught = prop; }
            if (caught != null) break;
            if (!Looking) throw new Exception("the look ended");
        }
        if (caught == null) throw new Exception("nothing sticks during the look");
        await Frames(6);
        if (!Looking) throw new Exception("the look ended");
        Check(Drawn(caught) == !chef, $"{who}, the look: {caught.name}, caught in it, is {(Drawn(caught) ? "drawn in the empty air" : "not drawn")}");
        // Something runs into the katamari and knocks it off again, still during the look.
        if (falls && !DebugSnapshot.DetachProp(caught.monoControlIndex)) throw new Exception("it does not fall off");
        if (falls) { await Frames(20); if (!Looking) throw new Exception("the look ended"); }
        await Until(() => Work.oujiViewMode[0] == 0 && Work.player[0].katamari.activeSelf, "the look's end", JoyButton.LeftShoulder);
        await Frames(20);
        if (falls) Check(!caught.IsAttachedToKatamari && !caught.isForceDispOff && Drawn(caught), $"    knocked off again before its end: {(Drawn(caught) ? "drawn" : "not drawn")}, held back {caught.isForceDispOff}, on the katamari {caught.IsAttachedToKatamari}");
        var gone = Work.listProp.Where(p => p && p.IsAttachedToKatamari && !Drawn(p)).ToArray();
        Check((falls || caught.IsAttachedToKatamari) && gone.Length == 0, $"    after it, all that is on the katamari is there ({gone.Length} missing)");
        await Quiet();
    }

    async Task FirstPhoto(Rewired.Joystick stick, int clip)
    {
        Work.s32RemainTime = 9000;
        static FieldInfo F(string name) => typeof(DualSenseHaptics).GetField(name, In);
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        F("coilPadRevision").SetValue(null, Rewired.ReInput.ControllerRevision);
        F("coilPad").SetValue(null, stick);
        F("wanted").SetValue(null, false);
        F("nextLook").SetValue(null, long.MaxValue);
        F("backend").SetValue(null, Enum.Parse(F("backend").FieldType, "Usb"));
        Work.isVibration[0] = input.Pad(0).IsVibration = true;
        stick.used = ulong.MaxValue / 2;
        if (!input.Pad(0).SwitchRumble) throw new Exception("the posed coils take no clip");
        input.Pad(0).SwitchClip(clip);
        await Frames(2);
        float before = DualSenseHaptics.ClipLeft;
        if (before <= 0 || !input.Pad(0).PlayVibration) throw new Exception($"clip {clip} does not play");
        bool goesOn = before <= 2; // the bump of a last pickup
        Work.u8Sw1stPhoto = 0;
        var talk = Work.objMessage.GetComponent<MsgSys>();
        talk.gYm_GameMsg_1st(GAMEMSG_1ST.GAMEMSG_1ST_PHOTO);
        await Frames(2);
        if (Work.u8SwFreeze != Define.ON) throw new Exception("the King's first-photo talk does not stop the game");
        Check(goesOn ? DualSenseHaptics.ClipLeft > 0 : DualSenseHaptics.ClipLeft == 0 && !input.Pad(0).PlayVibration,
            $"The King's talk about the first photo, clip {clip} with {before:0.0} s left: {DualSenseHaptics.ClipLeft:0.0} s left under it, shaking {input.Pad(0).PlayVibration}");
        DualSenseHaptics.SetMotors(0, 0);
        talk.gYm_MessageForceEnd();
        Work.u8SwFreeze = Work.u8SwPauseDisable = 0; // as the talk's own end does
        await Frames(2);
        // Seen once: no stop, and the rumble goes on.
        input.Pad(0).SwitchClip(clip);
        talk.gYm_GameMsg_1st(GAMEMSG_1ST.GAMEMSG_1ST_PHOTO);
        await Frames(2);
        Check(Work.u8SwFreeze == 0 && DualSenseHaptics.ClipLeft > 0, "    the second photo stops nothing");
        PadRumble.GamePauses();
        await Frames(2);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class LookCatchContract : Godot.Node { }
#endif
