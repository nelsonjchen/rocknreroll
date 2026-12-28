using System;
using System.Linq;
using DefineEnum;
using Godot;
using MyGame.InputStatus;
using Rewired;

namespace KatamariReroll.Host;

/// Headless, no game data: Android Back's choice of REROLL input and its Rewired
/// press (SystemPause), a second finger on a held touch key (TouchControls),
/// the film clock after a suspension (FilmPlayer.Advance), and the North Star's X
/// (FinishPress): one press asks once, and none is lost.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/system_input_contract.tscn
public partial class SystemInputContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }
    SignalAwaiter Frame() => ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    public override async void _Ready()
    {
        try
        {
            BackMapping();
            await Pulse();
            TouchKeys();
            FilmClock();
            ReturnKey();
            FinishQuestion();
            GD.Print($"SystemInputContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    // The Mac's return key, named as Apple names it.
    void ReturnKey()
    {
        var table = new System.Collections.Generic.List<Entity_king_text.Param>
        {
            new() { TEXT_ID = "UI_SYS_245", TEXT_DATA = new() { "a", "b", "c", "d", "e", "f", "" } },
            new() { TEXT_ID = "UI_SYS_195", TEXT_DATA = new() { "a", "b", "c", "d", "e", "f", "" } },
            new() { TEXT_ID = "UI_SYS_243", TEXT_DATA = new() { "a", "b" } },
        };
        MacKeyNames.Rename(table, MacLegends.Words); MacKeyNames.Rename(table, MacLegends.Symbols);
        Check(string.Join("|", table[0].TEXT_DATA) == "PRESS RETURN KEY|Press Return Key|Appuyer sur la touche Retour|Return drücken|Premi Invio|Pulsa la tecla Retorno|", "The title names the return key");
        Check(string.Join("|", table[1].TEXT_DATA) == "Return|Return|Retour|Return|Invio|Retorno|", "The key's own name");
        MacKeyNames.Rename(table, MacLegends.Words);
        Check(table[0].TEXT_DATA[2] == "Appuyer sur la touche Return" && table[1].TEXT_DATA[4] == "Return", "A US keyboard says return in every language");
        Check(string.Join("|", table[2].TEXT_DATA) == "a|b", "Other texts stay");
        bool mac = OperatingSystem.IsMacOS();
        Check(MacKeyNames.KeyName(UnityEngine.KeyCode.Return, "Enter") == (mac ? "Return" : "Enter"), "Return in a message");
        Check(MacKeyNames.KeyName(UnityEngine.KeyCode.KeypadEnter, "Enter") == "Enter", "The keypad's key is enter everywhere");
        Check(MacKeyNames.KeyName(UnityEngine.KeyCode.LeftControl, "Ctrl", 1, MacLegends.Symbols) == "Control" && MacKeyNames.KeyName(UnityEngine.KeyCode.RightAlt, "RightAlt", 4, MacLegends.Symbols) == "Opzione"
            && MacKeyNames.KeyName(UnityEngine.KeyCode.Backspace, "BS", 2, MacLegends.Symbols) == "Supprimer" && MacKeyNames.KeyName(UnityEngine.KeyCode.Delete, "Delete", 1, MacLegends.Symbols) == "Forward Delete"
            && MacKeyNames.KeyName(UnityEngine.KeyCode.Return, "Enter", 4, MacLegends.Symbols) == "Invio", "The Mac's words, in the game's language");
        Check(MacKeyNames.KeyName(UnityEngine.KeyCode.LeftControl, "Ctrl") == (mac ? "Control" : "Ctrl"), "Ctrl stays off a Mac");
        Check(MacKeyNames.KeyName(UnityEngine.KeyCode.Q, "Q", 3, MacLegends.Symbols) == "Q" && MacKeyNames.KeyName(UnityEngine.KeyCode.LeftShift, "Shift", 3, MacLegends.Symbols) == "Shift", "REROLL's other names stay");
        Check(MacKeyNames.KeyName(UnityEngine.KeyCode.Backspace, "BS", 2, MacLegends.Words) == "Delete" && MacKeyNames.KeyName(UnityEngine.KeyCode.Return, "Enter", 4, MacLegends.Words) == "Return"
            && MacKeyNames.KeyName(UnityEngine.KeyCode.Delete, "Delete", 3, MacLegends.Words) == "Forward Delete", "A US keyboard's keys are named by the words on them");
    }

    sealed class ContractPad : MyGame.InputPadBase
    {
        public void Set(bool x) => PushButton(x ? 1u << (int)KeyMap.X : 0u);
    }

    // The North Star's X through REROLL's own pad window, in the mission's frame order: the player's steps end an
    // answered question, the game's steps read X and ask, the dialog takes the answer, the pad's next frame comes in.
    void FinishQuestion()
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        const float Step = 0.01666667f;
        var work = (GlobalWork)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        var player = (Player)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Player));
        work.u8GameType = GI_GAMETYPE.GI_GAMETYPE_E; work.player = new[] { player, null };
        var applying = typeof(Player).GetField("isEnableTypeE_Apply", Any);
        var instance = typeof(SingletonMonoBehaviour<MyGame.InputController>).GetField("instance", Any);
        var input = (MyGame.InputController)Activator.CreateInstance(typeof(MyGame.InputController), nonPublic: true);
        var before = instance.GetValue(null); float deltaBefore = UnityEngine.PlayerLoop.deltaTime; int frameBefore = UnityEngine.PlayerLoop.frameCount;
        instance.SetValue(null, input);

        // How often the question comes up. x: the frames X is down in. answer(frame, opened): whether the open question
        // is answered. pausedUntil: the pause screen is up before this frame. phase: where the 60 Hz step stands.
        int Asks(int fps, float phase, Func<int, bool> x, Func<int, int, bool> answer, int pausedUntil = 0)
        {
            var pad = new ContractPad { Enabled = true };
            typeof(MyGame.InputPadBase).GetMethod("Awake", Any).Invoke(pad, null);
            var late = typeof(MyGame.InputPadBase).GetMethod("LateUpdate", Any).CreateDelegate<Action>(pad);
            ((MyGame.InputPadBase[])typeof(MyGame.InputController).GetField("gamePad", Any).GetValue(input))[0] = pad;
            for (int i = 0; i < 4; i++) { pad.Set(false); late(); }
            applying.SetValue(player, false); UnityEngine.PlayerLoop.frameCount += 10;
            bool open = false; int asks = 0, opened = 0; float playerTime = phase * Step, gameTime = phase * Step, scale = 1;
            for (int frame = 0; frame < fps; frame++)
            {
                UnityEngine.PlayerLoop.frameCount++;
                bool paused = frame < pausedUntil;
                float delta = UnityEngine.PlayerLoop.deltaTime = paused ? 0 : scale / fps;
                for (playerTime += delta; playerTime > Step; playerTime -= Step) if (!open) applying.SetValue(player, false);
                if (!paused)
                {
                    gameTime += delta;
                    FinishPress.Poll(work, gameTime > Step);
                    for (; gameTime > Step; gameTime -= Step)
                        if (!(bool)applying.GetValue(player) && FinishPress.Down) { asks++; opened = frame; open = true; scale = 0; applying.SetValue(player, true); }
                }
                if (open && frame > opened && answer(frame, opened)) { open = false; scale = 1; }
                pad.Set(x(frame + 1)); late();
            }
            return asks;
        }
        try
        {
            foreach (int fps in new[] { 30, 60, 75, 120, 144, 240, 500 })
                for (int i = 0; i < 16; i++)
                {
                    float phase = i / 16f; string at = $" ({fps} fps, phase {i}/16)"; int tap = Math.Max(1, fps / 15), late = fps / 3;
                    bool Tap(int frame, int from) => frame >= from && frame < from + tap;
                    Check(Asks(fps, phase, f => Tap(f, 5), (f, o) => f == late + 5) == 1, "One press of X asks once" + at);
                    Check(Asks(fps, phase, f => f == 5, (f, o) => f == late + 5) == 1, "So does a press of one frame" + at);
                    Check(Asks(fps, phase, f => f >= 5, (f, o) => f == late + 5) == 1, "And X held through the question and after it" + at);
                    Check(Asks(fps, phase, f => Tap(f, 5), (f, o) => true) == 1, "And a question answered in its first frame" + at);
                    Check(Asks(fps, phase, f => Tap(f, 5) || (fps > 30 && Tap(f, 5 + tap * 2)), (f, o) => f == late + 15) == 1, "X while the question is up does nothing" + at);
                    for (int gap = 0; gap < 6; gap++)
                        Check(Asks(fps, phase, f => Tap(f, 5) || Tap(f, late + 5 + gap), (f, o) => f == late + 5) == 2, $"X {gap} frames after the answer asks again" + at);
                    Check(Asks(fps, phase, f => Tap(f, 5), (f, o) => f == late + 5, pausedUntil: 6) == 1, "X in the pause screen's last frame counts, as in REROLL" + at);
                }
        }
        finally
        {
            instance.SetValue(null, before); UnityEngine.PlayerLoop.deltaTime = deltaBefore; UnityEngine.PlayerLoop.frameCount = frameBefore;
        }
    }

    void BackMapping()
    {
        bool Allowed(GAMEINFO_STATE state = GAMEINFO_STATE.GAMEINFO_STATE_PLAY, GI_GMODE mode = GI_GMODE.GI_GMODE_NORMAL,
            GAMEINFO_MODE players = GAMEINFO_MODE.GAMEINFO_MODE_1P, int paused = 0, int disable = 0, int mapChange = 0,
            bool feedback = false, int blur = 0, int freeze = 0, bool menu = true, bool question = false) =>
            SystemPause.PauseAllowed(state, mode, players, paused, disable, mapChange, feedback, blur, freeze, menu, question);
        Check(Allowed(), "Mission play can pause");
        Check(Allowed(players: GAMEINFO_MODE.GAMEINFO_MODE_VS, feedback: true), "VS play can pause (feedback is a 1P gate)");
        Check(!Allowed(paused: 1), "Already paused: Start would unpause");
        Check(!Allowed(mode: GI_GMODE.GI_GMODE_TUTORIAL) && !Allowed(mode: GI_GMODE.GI_GMODE_ENDING) && !Allowed(mode: GI_GMODE.GI_GMODE_LOAD),
            "PauseMenu.sCheckPause modes");
        Check(Allowed(mode: GI_GMODE.GI_GMODE_TUTORIAL_B), "Tutorial B pauses (sCheckPause allows it)");
        Check(!Allowed(state: (GAMEINFO_STATE)1), "Not in play");
        Check(!Allowed(disable: 1) && !Allowed(mapChange: 1) && !Allowed(feedback: true), "PauseProc early returns");
        Check(!Allowed(players: GAMEINFO_MODE.GAMEINFO_MODE_VS, blur: 1) && !Allowed(players: GAMEINFO_MODE.GAMEINFO_MODE_VS, freeze: 1), "VS freeze");
        Check(!Allowed(menu: false), "No pause screen in this scene");
        Check(!Allowed(question: true), "A PauseMenu question (a self-finished mission's clear question) takes Start away unpaused");
        // FIX_START_HELD (spec/systempause.qnt).
        Check(SystemPause.InjectStart(true, false) && !SystemPause.InjectStart(true, true) && !SystemPause.InjectStart(false, false),
            "Start goes in only where pausing is allowed and the player's own Start is not already down");
        // FIX_DIALOG_GATE, FIX_PLAY_BACK_IDLE (spec/systempause.qnt).
        SystemPause.BackPress Back(bool mission = true, bool paused = false, bool question = false, bool allowed = false, bool startDown = false) =>
            SystemPause.BackAction(mission, paused, question, allowed, startDown);
        Check(Back(allowed: true) == SystemPause.BackPress.Start, "Back in play is Start");
        Check(Back(question: true) == SystemPause.BackPress.Cancel, "Back on the clear question is cancel (No), not an ignored Start");
        Check(Back(paused: true) == SystemPause.BackPress.Cancel, "Back on the pause screen is cancel (closes its question)");
        Check(Back() == SystemPause.BackPress.None, "Back in a mission where pausing is blocked presses nothing (cancel is a move there)");
        Check(Back(mission: false) == SystemPause.BackPress.Cancel, "Back in menus is cancel");
        Check(Back(paused: true, startDown: true) == SystemPause.BackPress.None,
            "Back on the pause screen while the player's Start is down (closing it this frame) presses nothing");
        Check(Back(question: true, startDown: true) == SystemPause.BackPress.Cancel, "A question still takes cancel with Start down");
        Check(Back(mission: false, startDown: true) == SystemPause.BackPress.Cancel, "Menus still take cancel with Start down");
        // FIX_CANCEL_SWAP: cancel is cross (A) exactly where InputPadRewired will swap.
        Check(!SystemPause.CancelIsCross(IconType.PC, false, true) && !SystemPause.CancelIsCross(IconType.PC, true, true),
            "Non-PlayStation prompts keep B as cancel");
        Check(!SystemPause.CancelIsCross(IconType.PS4, true, false), "PlayStation prompts, cross confirms: circle (B) cancels");
        Check(SystemPause.CancelIsCross(IconType.PS4, true, true), "PlayStation prompts, circle confirms: cross (A) cancels");
        Check(SystemPause.CancelIsCross(IconType.Keybord, true, true),
            "Keyboard last used with a DualShock-named pad: the press swaps to PlayStation first, so cross (A) cancels");
        Check(!SystemPause.CancelIsCross(IconType.Keybord, false, true), "Keyboard last used with another pad: B cancels");
    }

    async System.Threading.Tasks.Task Pulse()
    {
        var player = ReInput.players.GetPlayer(0);
        var other = ReInput.players.GetPlayer(1);
        await Frame();
        Check(!player.GetButton("Start") && !ReInput.PulsePending, "No press before the pulse");
        ReInput.PulseButton(JoyButton.Start, 3);
        Check(ReInput.PulsePending, "Pulse pending");
        var held = new bool[5];
        for (int i = 0; i < held.Length; i++)
        {
            held[i] = player.GetButton("Start") && player.GetButton("Start");
            Check(!player.GetButton("B") && !other.GetButton("Start"), "Only Player 1's pulsed button");
            await Frame();
        }
        Check(held.SequenceEqual(new[] { true, true, true, false, false }), $"Held for three read frames, then released: {string.Join(",", held)}");
        Check(!ReInput.PulsePending, "Released pulse is no longer pending");
        ReInput.PulseButton(JoyButton.B, 1);
        Check(player.GetButton("B"), "One-frame pulse presses the button");
        await Frame();
        Check(!player.GetButton("B"), "One-frame pulse released");
        // FIX_PULSE_CONTIGUOUS (spec/systempause.qnt): one unbroken hold.
        ReInput.PulseButton(JoyButton.Start, 3);
        Check(player.GetButton("Start"), "Gap: first read held");
        await Frame(); await Frame();
        Check(!player.GetButton("Start") && !ReInput.PulsePending, "A frame without a read ends the hold (no second press)");
        ReInput.PulseButton(JoyButton.Start, 3);
        await Frame();
        Check(ReInput.PulsePending && player.GetButton("Start"), "First read on the next frame still presses");
        ReInput.PulseButton(JoyButton.Start, 3);
        await Frame(); await Frame();
        Check(!ReInput.PulsePending && !player.GetButton("Start"), "A press unread for two frames lapses");
        await Frame();
    }

    void TouchKeys()
    {
        var touch = new TouchControls();
        AddChild(touch);
        ReInput.SetTouchGamepad(touch.Gamepad);
        ReInput.EnableTouchGamepad(true);
        Check(touch.Gamepad.Active, "Touch pad active without hardware pads");
        touch.Layout(new Rect2(0, 0, 1280, 720), new Rect2(160, 0, 960, 720));
        var cross = touch.Keys.First(k => k.Label == "cross");
        void Touch(int finger, Vector2 at, bool pressed)
        {
            using var e = new InputEventScreenTouch { Index = finger, Position = at, Pressed = pressed };
            touch.HandleEvent(e);
        }
        void Drag(int finger, Vector2 at)
        {
            using var e = new InputEventScreenDrag { Index = finger, Position = at };
            touch.HandleEvent(e);
        }
        bool Held() { touch.EndFrame(); return touch.Gamepad.Button(JoyButton.A); }
        Touch(0, cross.Center, true);
        Touch(1, cross.Center + new Vector2(2, 0), true);
        Check(touch.CapturedFingers == 2, "Second finger on a held key is tracked");
        Touch(0, cross.Center, false);
        Check(Held(), "Key stays held while the second finger is on it");
        Touch(1, cross.Center, false);
        Check(!Held(), "Key releases when the last finger lifts");
        Touch(0, cross.Center, true); Touch(1, cross.Center, true);
        Drag(0, cross.Center + new Vector2(cross.Radius * 3, 0));
        Check(Held(), "One finger sliding off leaves the key held by the other");
        Drag(1, cross.Center + new Vector2(0, cross.Radius * 3));
        Check(!Held(), "Both fingers off the key: released");
        Drag(0, cross.Center);
        Check(Held(), "Sliding back on presses again");
        touch.ReleaseAll(); Held();
        // The sticks stay one finger each.
        Touch(2, touch.LeftCenter, true); Touch(3, touch.LeftCenter, true);
        Check(touch.CapturedFingers == 1, "A stick takes one finger");
        Drag(2, touch.LeftCenter + new Vector2(touch.StickRadius, 0));
        Check(touch.Gamepad.Axis(JoyAxis.LeftX) > .99f, "Stick follows its finger");
        Touch(2, touch.LeftCenter, false);
        Check(touch.Gamepad.Axis(JoyAxis.LeftX) == 0, "Stick recentres on release");
        ReInput.EnableTouchGamepad(false);
        ReInput.SetTouchGamepad(null);
        touch.QueueFree();
    }

    void FilmClock()
    {
        Check(FilmPlayer.Advance(1, 1.0 / 60, null) == 1 + 1.0 / 60, "Ordinary frames advance by delta");
        Check(FilmPlayer.Advance(1, .2, 9) == 1.2, "Hitches under the limit are untouched (audio ignored)");
        Check(FilmPlayer.Advance(1, 30, null) == 1 + FilmPlayer.MaxStep, "A suspension without audio steps at most MaxStep");
        Check(FilmPlayer.Advance(1, 30, 1.02) == 1.02, "Audio stopped with the app: picture stays with it");
        Check(FilmPlayer.Advance(1, 1, 1.9) == 1.9, "A stall while audio played: picture catches up to the audio");
        Check(FilmPlayer.Advance(1, 1, 5) == 2, "Never past the delta");
    }
}
