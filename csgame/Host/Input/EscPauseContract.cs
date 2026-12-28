using System;
using System.Reflection;
using Godot;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: Esc as the keyboard's pause key (EscPause). Key events go through the
/// host's keyboard, REROLL's own key table and pad buffer, to a small copy of PauseMenu: a question
/// or a page takes cancel, a view ends on cancel, and Start or EscPause opens and closes the pause.
/// Reflection keeps names only this test uses out of the names-only stub.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/esc_pause_contract.tscn
public partial class EscPauseContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }

    readonly NativeInputBackend keys = new();
    InputController input;
    InputPadRewired pad;
    U.KeyCode[] table;

    // The game's state, and what its scripts saw.
    bool paused, view, question, page, allowed, others;
    int toggles, cancels;

    void Reset(bool pausedNow = false)
    {
        foreach (var key in new[] { Key.Escape, Key.Tab, Key.Backspace }) Send(key, false);
        others = view = question = page = false; paused = pausedNow; allowed = true;
        Frames(3); toggles = cancels = 0;
    }

    void Send(Key key, bool pressed, bool echo = false)
    {
        using var e = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed, Echo = echo };
        keys.HandleEvent(e, 720);
    }

    void Frames(int count = 1)
    {
        while (count-- > 0)
        {
            typeof(InputPadRewired).GetMethod("Tick").Invoke(pad, null);
            Scripts();
            typeof(InputPadBase).GetMethod("LateUpdate", Inside).Invoke(pad, null);
            keys.EndFrame();
        }
    }

    void Scripts()
    {
        typeof(InputController).GetProperty("KeyboradInputType").SetValue(input, !paused && !view ? InputController.eKeyboradInputType.Game : InputController.eKeyboradInputType.Default);
        bool cancel = input.IsChancelDown();
        if (cancel) cancels++;
        if (question || page) { if (cancel) question = page = false; return; }
        if (!paused && view && cancel) view = false;
        if ((pad.IsDown(KeyMap.Start) || EscPause.Pressed(pad, paused ? 1 : 0)) && allowed && !others) { paused = !paused; toggles++; }
    }

    void Press(Key key, int held = 3) { Send(key, true); Frames(held); Send(key, false); Frames(3); }

    void Is(bool pausedNow, int toggled, int cancelled, string label) =>
        Check(paused == pausedNow && toggles == toggled && cancels == cancelled, $"{label}: paused {paused}, {toggles} times, cancel {cancels}");

    public override void _Ready()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-esc-pause-" + Guid.NewGuid().ToString("N"));
        try
        {
            System.IO.Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            U.Input.backend = keys;
            input = (InputController)Activator.CreateInstance(typeof(InputController), nonPublic: true);
            input.KeyboardInitialize();
            table = (U.KeyCode[])typeof(InputController).GetField("KeyMapKeybord", Inside).GetValue(input);
            typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Inside).SetValue(null, input);
            pad = new U.GameObject("pad").AddComponent<InputPadRewired>();
            typeof(InputPadRewired).GetMethod("Start", Inside).Invoke(pad, null);
            ((InputPadBase[])typeof(InputController).GetField("gamePad", Inside).GetValue(input))[0] = pad;
            EscPause.Look = () => new EscPause.Scene(paused, allowed && !paused && !question, view, !question && !page && !others);

            Check(Platform.GameSettings.EscPause, "On when nothing is saved");
            Play(); Held(); Quick(); Views(); Steps(); Blocked(); TwoKeys(); Assigned(); Pads();

            Platform.GameSettings.TrySet("preset", "original");
            Check(!Platform.GameSettings.EscPause, "Off in Original REROLL");
            Reset(); Press(Key.Escape); Is(false, 0, 1, "Original REROLL: Esc is cancel in play");
            Press(Key.Tab); Is(true, 1, 1, "Original REROLL: Tab pauses");
            Press(Key.Escape); Is(true, 1, 2, "Original REROLL: Esc does not continue");
            Platform.GameSettings.TrySet("preset", "chef");
            Reset(); Press(Key.Escape); Is(true, 1, 0, "Chef's choice: Esc pauses");

            GD.Print($"EscPauseContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { System.IO.Directory.Delete(folder, true); }
    }

    void Play()
    {
        Reset(); Press(Key.Escape); Is(true, 1, 0, "Esc pauses");
        Check(pad.PortKeyboardActive, "Esc shows the keyboard's prompts");
        Press(Key.Escape); Is(false, 2, 0, "Esc continues");
        Press(Key.Tab); Is(true, 3, 0, "Tab pauses");
        Press(Key.Escape); Is(false, 4, 0, "Esc continues after Tab");
        Press(Key.Escape); Press(Key.Tab); Is(false, 6, 0, "Tab continues after Esc");
    }

    void Held()
    {
        Reset(); Send(Key.Escape, true);
        for (int i = 0; i < 120; i++) { Send(Key.Escape, true, echo: true); Frames(); }
        Is(true, 1, 0, "A held Esc pauses once");
        Send(Key.Escape, false); Frames(3); Send(Key.Escape, true); Frames(120);
        Is(false, 2, 0, "A held Esc continues once and is never cancel in play");
        keys.ReleaseAll(); Frames(5); Is(false, 2, 0, "The window loses focus under a held Esc");
    }

    void Quick()
    {
        Reset();
        foreach (bool pressed in new[] { true, false, true, false }) { Send(Key.Escape, pressed); Frames(); }
        Frames(3); Is(false, 2, 0, "A quick double press pauses and continues");
        Send(Key.Escape, true); Send(Key.Escape, false); Frames(3); Is(true, 3, 0, "A tap shorter than a frame");
        Reset(); foreach (bool pressed in new[] { true, false, true, false }) Send(Key.Escape, pressed);
        Frames(4); Is(true, 1, 0, "A bounce within one frame is one press");
    }

    void Views()
    {
        Reset(); view = true; Send(Key.Escape, true); Frames(60);
        Check(!view, "Esc leaves the view"); Is(false, 0, 1, "and does not pause, however long it is held");
        Send(Key.Escape, false); Frames(2); Press(Key.Escape); Is(true, 1, 1, "The next Esc pauses");
        foreach (int held in new[] { 1, 60 })
        {
            Reset(); view = true; Frames(2); Press(Key.Tab); Check(paused && view, "Tab pauses in a view");
            Press(Key.Escape, held); Check(view, "The Esc that continues leaves the view on"); Is(false, 2, 0, "Esc continues over a view");
            Press(Key.Escape); Check(!view, "and the next Esc leaves it"); Is(false, 2, 1, "without a pause");
        }
    }

    void Steps()
    {
        foreach (bool asked in new[] { true, false })
        {
            string what = asked ? "a question" : "a page";
            Reset(pausedNow: true); question = asked; page = !asked;
            Send(Key.Escape, true); Frames(60); Check(!question && !page, "Esc closes " + what); Is(true, 0, 1, "and stays paused after " + what);
            Send(Key.Escape, false); Frames(2); Press(Key.Escape); Is(false, 1, 1, "The next Esc continues after " + what);
        }
        Reset(); question = true; Press(Key.Escape); Check(!question, "Esc answers a question in play"); Is(false, 0, 1, "and does not pause");
        // The question opens in the frame after the press: the press is not its answer.
        Reset(pausedNow: true); Send(Key.Escape, true); Frames(); question = true; Frames(30); Check(question, "A press made before the question does not answer it");
    }

    void Blocked()
    {
        Reset(); allowed = false; Send(Key.Escape, true); Frames(5); Is(false, 0, 1, "No pause where REROLL forbids it, and Esc is still cancel");
        allowed = true; Frames(30); Is(false, 0, 1, "nor when it is allowed again under a held Esc");
        // A VS game the other player paused.
        Reset(pausedNow: true); others = true; Press(Key.Escape); Is(true, 0, 1, "Only the player who paused continues");
    }

    void TwoKeys()
    {
        Reset(); Send(Key.Tab, true); Send(Key.Escape, true); Frames(10); Is(true, 1, 0, "Tab and Esc together pause once");
        foreach (bool start in new[] { false, true })
        {
            Reset(start); Send(Key.Tab, true); Frames(); Send(Key.Escape, true); Frames(10);
            Is(!start, 1, 0, "Esc a frame after Tab does not undo it");
        }
    }

    void Assigned()
    {
        int left = (int)KeyMap.L1, cancel = (int)KeyMap.B;
        var was = (U.KeyCode[])table.Clone();
        table[left] = U.KeyCode.Escape; table[cancel] = U.KeyCode.Backspace;
        Reset(); Send(Key.Escape, true); Frames(2);
        Check(pad.IsPush(KeyMap.L1), "Esc on another action is that action"); Is(false, 0, 0, "and does not pause");
        table[left] = was[left];
        Reset(); Press(Key.Escape, 60); Is(true, 1, 0, "Cancel on another key leaves Esc to pause");
        Press(Key.Escape, 60); Is(false, 2, 0, "and to continue");
        Press(Key.Backspace); Is(false, 2, 1, "The player's cancel key does not pause");
        Check(table[cancel] == U.KeyCode.Backspace && table[(int)KeyMap.Start] == was[(int)KeyMap.Start], "No key assignment changes");
        was.CopyTo(table, 0); Reset();
    }

    void Pads()
    {
        Rewired.ReInput.Initialize();
        var touch = new Rewired.TouchGamepad();
        var stick = Rewired.ReInput.ConnectTestJoystick(touch, "Xbox One Controller", "030000005e040000ea02000000000000");
        try
        {
            Rewired.ReInput.players.GetPlayer("Player0").controllers.AddController(stick, true);
            void Push(JoyButton button) { touch.SetButton(button, true); Frames(3); touch.SetButton(button, false); touch.EndFrame(); Frames(3); }
            Reset(); Push(JoyButton.B); Is(false, 0, 1, "B on a pad is cancel in play");
            Push(JoyButton.Start); Is(true, 1, 1, "Start on a pad pauses");
            Push(JoyButton.B); Is(true, 1, 2, "B on a pad does not continue");
            Push(JoyButton.Start); Is(false, 2, 2, "Start on a pad continues");
            Press(Key.Escape); Is(true, 3, 2, "Esc pauses with a pad connected");
        }
        finally { Rewired.ReInput.DisconnectTestJoystick(stick); }
    }
}
