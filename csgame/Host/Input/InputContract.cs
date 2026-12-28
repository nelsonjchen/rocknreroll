using System;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host;

public partial class InputContract : Node
{
    public override void _Ready()
    {
        try
        {
            var input = new NativeInputBackend(); int checks = 0;
            void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
            void KeyEvent(Key key, bool pressed, bool echo = false, KeyLocation location = KeyLocation.Unspecified, uint unicode = 0)
            {
                using var e = new InputEventKey { Keycode = key, Pressed = pressed, Echo = echo, Location = location, Unicode = unicode };
                input.HandleEvent(e, 720);
            }
            KeyEvent(Key.W, true, unicode: 'w'); KeyEvent(Key.I, true);
            Check(input.GetKey(U.KeyCode.W) && input.GetKey(U.KeyCode.I), "Independent dual-stick keys held");
            Check(input.GetKeyDown(U.KeyCode.W) && input.GetKeyDown(U.KeyCode.W) && input.anyKeyDown, "Edges are not consumed by queries");
            Check(input.inputString == "w", "Typed text"); input.EndFrame();
            Check(input.GetKey(U.KeyCode.W) && !input.GetKeyDown(U.KeyCode.W) && !input.anyKeyDown && input.inputString == "", "Frame clears edges and text, retains held state");
            KeyEvent(Key.W, true, true, unicode: 'w');
            Check(!input.GetKeyDown(U.KeyCode.W) && input.inputString == "w", "Repeat generates text without new key edge");
            KeyEvent(Key.W, false); Check(input.GetKeyUp(U.KeyCode.W) && !input.GetKey(U.KeyCode.W) && input.GetKey(U.KeyCode.I), "Independent release");
            KeyEvent(Key.Enter, true);
            input.EndFrame(); input.ReleaseAll();
            Check(!input.anyKey && input.GetKeyUp(U.KeyCode.I) && input.GetKeyUp(U.KeyCode.Return), "Focus loss releases held input");
            input.EndFrame(); KeyEvent(Key.A, true); KeyEvent(Key.A, false);
            Check(input.GetKey(U.KeyCode.A) && input.GetKeyDown(U.KeyCode.A) && input.GetKeyUp(U.KeyCode.A), "A press shorter than a frame is held for that frame, with both edges");
            input.EndFrame(); Check(!input.GetKey(U.KeyCode.A), "and let go in the next");
            // Tab and Cmd+, within one frame: Settings opens and the host stops before the frame has ended.
            KeyEvent(Key.Tab, true); KeyEvent(Key.Tab, false); KeyEvent(Key.S, true); input.Pause();
            Check(!input.GetKey(U.KeyCode.Tab) && !input.GetKeyDown(U.KeyCode.Tab) && !input.GetKey(U.KeyCode.S) && !input.anyKey && !input.anyKeyDown, "A key pressed as Settings opens does nothing when it closes");
            input.EndFrame();
            KeyEvent(Key.Shift, true, location: KeyLocation.Right);
            Check(input.GetKey(U.KeyCode.RightShift) && !input.GetKey(U.KeyCode.LeftShift), "Modifier side");
            KeyEvent(Key.KpEnter, true); Check(input.GetKey(U.KeyCode.KeypadEnter), "Keypad enter distinct");
            using var mouse = new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = new Vector2(23, 50) };
            input.HandleEvent(mouse, 720);
            Check(input.GetKeyDown(U.KeyCode.Mouse1) && input.mousePosition == new U.Vector3(23, 670, 0), "Mouse button and bottom-origin position");
            using var wheel = new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true, Factor = .5f };
            input.HandleEvent(wheel, 720); input.HandleEvent(wheel, 720);
            Check(input.mouseScrollDelta.y == 1, "Wheel accumulates"); input.EndFrame();
            Check(input.mouseScrollDelta == U.Vector2.zero, "Wheel clears each frame");
            KeyEvent(Key.None, true); Check(!input.GetKey(U.KeyCode.None), "Unmapped key remains unpressed");
            for (int i = 0; i < 26; i++) Check(NativeInputBackend.MapKey(Key.A + i, KeyLocation.Unspecified) == U.KeyCode.A + i, "Letter map " + i);
            // Android "Sony Interactive ..." pads: raw b8 (R3) must reach RightStick only.
            var sony = AndroidPadMapping.Sony.Split(',');
            Check(sony[0] == "536f6e7920496e746572616374697665", "Godot's Android GUID for Sony Interactive pads");
            Check(Array.FindAll(sony, b => b.EndsWith(":b8")) is [ "rightstick:b8" ], "R3 binds only RightStick");
            Check(Array.IndexOf(sony, "leftstick:b7") > 0 && Array.IndexOf(sony, "back:b4") > 0 && !Array.Exists(sony, b => b.StartsWith("misc1")), "L3, Back and no Misc1");
            // Settings' tab keys are REROLL's L1/R1 keys after its layout swap: Q/E on
            // QWERTY, A/E on AZERTY (InputController.ChangeKeyCode_KeyboardType).
            var pads = (MyGame.InputController)Activator.CreateInstance(typeof(MyGame.InputController), nonPublic: true);
            pads.KeyboardInitialize();
            bool Tab(string prompt, Key key) { using var e = new InputEventKey { Keycode = key, Pressed = true }; return SettingsControls.IsPromptKey(pads, prompt, e); }
            Check(Tab("L1", Key.Q) && Tab("R1", Key.E) && !Tab("L1", Key.A) && !Tab("R1", Key.Q), "QWERTY tab keys Q/E");
            typeof(MyGame.InputController).GetField("keyboardLayout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(pads, MyGame.InputController.eKeyboardLayout.AZERTY);
            Check(Tab("L1", Key.A) && !Tab("L1", Key.Q) && Tab("R1", Key.E), "AZERTY tab keys A/E");
            // On a Mac with a Hebrew layout Q types a slash; Settings shows Q.
            if (OperatingSystem.IsMacOS())
            {
                var (mac, layout) = (NativeInputBackend.Mac, MacKeyLayout.Layout);
                (NativeInputBackend.Mac, MacKeyLayout.Layout) = (true, "com.apple.keylayout.Hebrew");
                typeof(MyGame.InputController).GetField("keyboardLayout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(pads, MyGame.InputController.eKeyboardLayout.QWERTY);
                using var q = new InputEventKey { Keycode = Key.Slash, PhysicalKeycode = Key.Q, KeyLabel = Key.Slash, Pressed = true };
                try { Check(SettingsControls.IsPromptKey(pads, "L1", q) && !SettingsControls.IsPromptKey(pads, "R1", q), "Hebrew on a Mac: Q changes the tab"); }
                finally { (NativeInputBackend.Mac, MacKeyLayout.Layout) = (mac, layout); }
            }
            PadTaps(Check);
            GD.Print($"InputContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    /// A pad's button pressed and let go within one long frame acts as a key's does. The events go to Godot's own pad state and
    /// to the host's input, as in the game.
    static void PadTaps(Action<bool, string> check)
    {
        const int Device = 15;
        var input = new NativeInputBackend();
        Rewired.ReInput.Connect(Device, "", "Xbox One Controller");
        var player = Rewired.ReInput.players.GetPlayer(0); var other = Rewired.ReInput.players.GetPlayer(1);
        void Send(JoyButton button, bool pressed, int device = Device)
        {
            using var e = new InputEventJoypadButton { Device = device, ButtonIndex = button, Pressed = pressed };
            Input.ParseInputEvent(e); Input.FlushBufferedEvents(); input.HandleEvent(e, 720);
        }
        foreach (var (name, button) in new[] { ("A", JoyButton.A), ("Start", JoyButton.Start), ("LB", JoyButton.LeftShoulder), ("Dpad Up", JoyButton.DpadUp), ("L3", JoyButton.LeftStick) })
        {
            Send(button, true); Send(button, false);
            check(player.GetButton(name) && player.GetButton(name), $"pad {name}: a tap shorter than a frame is held for that frame");
            check(!other.GetButton(name) && !player.GetButton("B"), $"pad {name}: for that pad's player and that button only");
            input.EndFrame(); check(!player.GetButton(name), $"pad {name}: and let go in the next");
            Send(button, true);
            for (int i = 0; i < 3; i++) { check(player.GetButton(name), $"pad {name}: held is held"); input.EndFrame(); }
            Send(button, false); check(!player.GetButton(name), $"pad {name}: let go is let go at once"); input.EndFrame();
        }
        // L2 and R2 come as axes, and travel through values on their way.
        void Pull(JoyAxis axis, params float[] values)
        {
            foreach (float value in values)
            {
                using var e = new InputEventJoypadMotion { Device = Device, Axis = axis, AxisValue = value };
                Input.ParseInputEvent(e); Input.FlushBufferedEvents(); input.HandleEvent(e, 720);
            }
        }
        foreach (var (name, axis, both) in new[] { ("LT", JoyAxis.TriggerLeft, "RT"), ("RT", JoyAxis.TriggerRight, "LT") })
        {
            Pull(axis, .3f, .8f, 1f, .6f, 0f);
            check(player.GetAxis(name) > .5f && player.GetButton(name), $"pad {name}: a pull shorter than a frame is held for that frame");
            check(!other.GetButton(name) && !player.GetButton(both), $"pad {name}: for that pad's player and that trigger only");
            input.EndFrame(); check(player.GetAxis(name) == 0f, $"pad {name}: and let go in the next");
            Pull(axis, .4f, 0f); check(!player.GetButton(name), $"pad {name}: a touch is no pull"); input.EndFrame();
            Pull(axis, .7f, 1f);
            for (int i = 0; i < 3; i++) { check(player.GetButton(name), $"pad {name}: held is held"); input.EndFrame(); }
            Pull(axis, .9f, .2f); check(!player.GetButton(name), $"pad {name}: let go is let go at once");
            Pull(axis, 0f); input.EndFrame();
            Pull(axis, 1f, 0f); input.Pause(); check(!player.GetButton(name), $"pad {name}: a pull as Settings opens does nothing when it closes"); input.EndFrame();
        }
        Send(JoyButton.A, true); Send(JoyButton.A, false); input.Pause();
        check(!player.GetButton("A"), "a pad's tap as Settings opens does nothing when it closes"); input.EndFrame();
        Send(JoyButton.A, true, Device + 1); Send(JoyButton.A, false, Device + 1);
        check(!player.GetButton("A"), "another device's tap is not this pad's"); input.EndFrame();
        Rewired.ReInput.Disconnect(Device);
    }
}
