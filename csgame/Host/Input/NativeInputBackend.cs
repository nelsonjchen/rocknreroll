using System;
using System.Text;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Window input for the recovered game's own keyboard mappings. Edges remain
/// readable by every callback until the rendered frame has finished.
public sealed class NativeInputBackend : U.IInputBackend
{
    readonly bool[] held = new bool[510], down = new bool[510], up = new bool[510];
    readonly StringBuilder text = new();
    string textSnapshot;
    int heldCount;
    bool pressed;
    U.Vector3 pointer;
    U.Vector2 scroll;

    static bool Valid(U.KeyCode key) => (int)key > 0 && (int)key < 510;
    /// A key let go within the frame it was pressed in is still down for that frame: REROLL takes a
    /// press from GetKey, and on a long frame (a scene loading) a quick tap would do nothing.
    public bool GetKey(U.KeyCode key) => Valid(key) && (held[(int)key] || down[(int)key]);
    public bool GetKeyDown(U.KeyCode key) => Valid(key) && down[(int)key];
    public bool GetKeyUp(U.KeyCode key) => Valid(key) && up[(int)key];
    public bool anyKey => heldCount > 0;
    public bool anyKeyDown => pressed;
    public U.Vector3 mousePosition => pointer;
    public U.Vector2 mouseScrollDelta => scroll;
    public string inputString => textSnapshot ??= text.ToString();
    public string[] GetJoystickNames()
    {
        if (Rewired.ReInput.isReady)
        {
            var controllers = Rewired.ReInput.controllers.Joysticks;
            var controllerNames = new string[controllers.Count];
            for (int i = 0; i < controllers.Count; i++) controllerNames[i] = controllers[i].name;
            return controllerNames;
        }
        var pads = Render.EngineValues.ConnectedPads();
        var names = new string[pads.Length];
        for (int i = 0; i < names.Length; i++) names[i] = Godot.Input.GetJoyName(pads[i]);
        return names;
    }
    public float GetAxis(string name, bool raw) => name switch
    {
        "Horizontal" => (GetKey(U.KeyCode.RightArrow) || GetKey(U.KeyCode.D) ? 1 : 0) - (GetKey(U.KeyCode.LeftArrow) || GetKey(U.KeyCode.A) ? 1 : 0),
        "Vertical" => (GetKey(U.KeyCode.UpArrow) || GetKey(U.KeyCode.W) ? 1 : 0) - (GetKey(U.KeyCode.DownArrow) || GetKey(U.KeyCode.S) ? 1 : 0),
        "Mouse ScrollWheel" => scroll.y,
        _ => 0
    };
    static U.KeyCode Button(string name) => name switch { "Submit" => U.KeyCode.Return, "Cancel" => U.KeyCode.Escape, "Jump" => U.KeyCode.Space, "Fire1" => U.KeyCode.Mouse0, "Fire2" => U.KeyCode.Mouse1, _ => U.KeyCode.None };
    public bool GetButton(string name) => GetKey(Button(name));
    public bool GetButtonDown(string name) => GetKeyDown(Button(name));
    public bool GetButtonUp(string name) => GetKeyUp(Button(name));

    void Set(U.KeyCode key, bool value)
    {
        if (!Valid(key) || held[(int)key] == value) return;
        held[(int)key] = value;
        heldCount += value ? 1 : -1;
        if (value) { down[(int)key] = true; pressed = true; }
        else up[(int)key] = true;
    }
    public void HandleEvent(InputEvent input, float viewportHeight)
    {
        if (input is InputEventKey key)
        {
            bool pressed = HeldKeys.Follow(key);
            if (pressed && IsAltGrsControl(key)) return;
            if (!pressed && Code(key) == U.KeyCode.LeftControl) controls = 0; // let go before EndFrame
            // Keycode follows the active keyboard layout, as Unity GetKey does;
            // PhysicalKeycode is only a fallback for events without a logical key.
            if (Mac) { if (!MacKey(key, pressed)) return; }
            else PcKey(key, pressed);
            if (pressed && key.Unicode > 0 && key.Unicode <= 0x10ffff && !(key.Unicode >= 0xd800 && key.Unicode <= 0xdfff))
            { text.Append(char.ConvertFromUtf32((int)key.Unicode)); textSnapshot = null; }
        }
        else if (input is InputEventJoypadButton padButton) Rewired.PadTaps.Press(padButton);
        else if (input is InputEventJoypadMotion padMotion) Rewired.PadTaps.Pull(padMotion);
        else if (input is InputEventMouse mouse)
        {
            pointer = new U.Vector3(mouse.Position.X, viewportHeight - mouse.Position.Y, 0);
            if (mouse is InputEventMouseButton button)
            {
                var code = button.ButtonIndex switch { MouseButton.Left => U.KeyCode.Mouse0, MouseButton.Right => U.KeyCode.Mouse1, MouseButton.Middle => U.KeyCode.Mouse2, MouseButton.Xbutton1 => U.KeyCode.Mouse3, MouseButton.Xbutton2 => U.KeyCode.Mouse4, _ => U.KeyCode.None };
                if (!button.Pressed || !BackgroundPause.CameBackBy(button) && !PlanetQuickMenu.Took(button)) Set(code, button.Pressed);
                if (button.Pressed)
                {
                    float amount = button.Factor == 0 ? 1 : button.Factor;
                    switch (button.ButtonIndex)
                    {
                        case MouseButton.WheelUp: scroll.y += amount; break;
                        case MouseButton.WheelDown: scroll.y -= amount; break;
                        case MouseButton.WheelLeft: scroll.x -= amount; break;
                        case MouseButton.WheelRight: scroll.x += amount; break;
                    }
                }
            }
        }
    }

    /// Windows presses a left Ctrl itself just before each AltGr, and again when it repeats. REROLL took the key for that
    /// Ctrl: AltGr could not be assigned, and was a right stick click in play. In Chef's choice AltGr takes the Ctrl of
    /// its own frame back. True for a repeat of it, which the game doesn't get.
    ///
    /// While AltGr is held the player's own left Ctrl is a repeat too, but no AltGr follows it in that frame (EndFrame).
    bool IsAltGrsControl(InputEventKey key)
    {
        if (Mac || Platform.GameSettings.Original) return false;
        const int control = (int)U.KeyCode.LeftControl;
        var code = Code(key);
        if (code == U.KeyCode.LeftControl) { controls++; return key.Echo && !held[control] && held[(int)U.KeyCode.RightAlt]; }
        if (code != U.KeyCode.RightAlt) return false;
        if (controls > 0) controls--;
        if (controls == 0 && held[control] && down[control]) { held[control] = down[control] = false; heldCount--; pressed = Array.IndexOf(down, true) >= 0; }
        return false;
    }
    // This frame's presses and repeats of the left Ctrl that no AltGr came after.
    int controls;

    /// Contracts set it.
    internal static bool Mac = OperatingSystem.IsMacOS();

    // What each place on the keyboard was pressed as; None: a press the game doesn't get (a Mac's shortcuts).
    readonly System.Collections.Generic.Dictionary<(Key, KeyLocation), U.KeyCode> pressedKeys = new();

    /// A PC's key is let go as what it was pressed as. With Num Lock on, Windows names the number pad's keys anew while
    /// a Shift is down: a 1 pressed before the Shift comes back as End, and would never be let go.
    void PcKey(InputEventKey key, bool pressed)
    {
        // Windows gives Pause the place of Num Lock (HeldKeys).
        var place = (key.PhysicalKeycode == Key.None || key.Keycode == Key.Pause ? key.Keycode : key.PhysicalKeycode, key.Location);
        if (!pressed) Set(pressedKeys.Remove(place, out var pressedAs) ? pressedAs : Code(key), false);
        else
        {
            bool known = pressedKeys.TryGetValue(place, out var code);
            if (!known || !key.Echo)
            {
                var named = Code(key);
                if (known && named != code) Set(code, false); // no release came under the old name, and none will
                pressedKeys[place] = code = named;
            }
            Set(code, true);
        }
    }

    /// A Mac's key. A key pressed with Command is a shortcut (Command-W, Command-Shift-4), never the
    /// game's, until it is let go. And macOS names a key by what it types with the modifiers held:
    /// while Control (REROLL's right-stick click) is down, a French keyboard's Z comes back as W, so a
    /// held Z would never be let go. A key is what it types on its own, and is let go as what it was
    /// pressed as. False for a shortcut.
    bool MacKey(InputEventKey key, bool pressed)
    {
        var place = (key.PhysicalKeycode != Key.None ? key.PhysicalKeycode : key.Keycode, key.Location);
        if (!pressed)
        {
            Set(pressedKeys.Remove(place, out var pressedAs) ? pressedAs : MacCode(key), false);
            return true;
        }
        if (!key.Echo || !pressedKeys.TryGetValue(place, out var code))
            pressedKeys[place] = code = key.MetaPressed ? U.KeyCode.None : MacCode(key);
        Set(code, true);
        return code != U.KeyCode.None;
    }

    /// The game's key for this event, also where the game itself doesn't get it (Settings).
    internal static U.KeyCode Code(InputEventKey key) =>
        Mac ? MacCode(key) : MapKey(key.Keycode != Key.None ? key.Keycode : key.PhysicalKeycode, key.Location);

    static U.KeyCode MacCode(InputEventKey key)
    {
        var place = key.PhysicalKeycode;
        if ((long)place is <= 32 or >= 127) return MapKey(key.Keycode != Key.None ? key.Keycode : place, key.Location);
        // The label is what the key types without modifiers. DisplayServer.KeyboardGetKeycodeFromPhysical says
        // the same, but Godot 4.7.2 answers it for the keypad's , and = instead of the main ones: Dvorak's W.
        var typed = key.KeyLabel != Key.None ? key.KeyLabel : key.Keycode;
        if ((long)typed is <= 32 or >= 127) typed = place; // é, or a Cyrillic letter
        // Hebrew types / on the Q key, Greek ; and Bulgarian a comma: a layout without Latin letters is a US keyboard
        // here, as in the pictures (KeyLegends.Latin). Asked each time, 0.02 ms, since players switch layouts.
        else if (typed != place && !MacKeyLayout.Latin) typed = place;
        // A French keyboard's number row types & and é; its keys are still 1 and 2, as on Windows.
        if (place is >= Key.Key0 and <= Key.Key9 && typed is not (>= Key.Key0 and <= Key.Key9)) typed = place;
        return MapKey(typed, key.Location);
    }

    public void EndFrame()
    {
        Array.Clear(down); Array.Clear(up); pressed = false;
        scroll = U.Vector2.zero; text.Clear(); textSnapshot = "";
        Rewired.PadTaps.Clear();
        // The player's Ctrl beside a held AltGr goes down in the next frame. If AltGr's repeat only comes there, it takes it back.
        if (controls > 0 && held[(int)U.KeyCode.RightAlt]) Set(U.KeyCode.LeftControl, true);
        controls = 0;
    }
    public void ReleaseAll()
    {
        controls = 0;
        HeldKeys.LetGo();
        for (int i = 1; i < held.Length; i++) if (held[i]) Set((U.KeyCode)i, false);
    }
    /// An Alt turned out to be part of a shortcut: the game lets go of it.
    internal void LetGo(Key key)
    {
        HeldKeys.LetGo(key);
        Set(MapKey(key, KeyLocation.Left), false);
        Set(MapKey(key, KeyLocation.Right), false);
    }
    /// The host stops, for the Settings panel, and gets no EndFrame until it goes on: a key pressed in
    /// this same frame must not act when the panel closes.
    public void Pause()
    {
        ReleaseAll();
        Array.Clear(down); pressed = false;
        Rewired.PadTaps.Clear();
    }
    internal static U.KeyCode MapKey(Key key, KeyLocation location)
    {
        if (key >= Key.A && key <= Key.Z) return U.KeyCode.A + (int)(key - Key.A);
        if ((long)key >= 32 && (long)key <= 126) return (U.KeyCode)(int)key;
        if (key >= Key.F1 && key <= Key.F15) return U.KeyCode.F1 + (int)(key - Key.F1);
        if (key >= Key.Kp0 && key <= Key.Kp9) return U.KeyCode.Keypad0 + (int)(key - Key.Kp0);
        bool right = location == KeyLocation.Right;
        return key switch
        {
            Key.Escape => U.KeyCode.Escape, Key.Tab or Key.Backtab => U.KeyCode.Tab,
            Key.Backspace => U.KeyCode.Backspace, Key.Enter => U.KeyCode.Return, Key.KpEnter => U.KeyCode.KeypadEnter,
            Key.Insert => U.KeyCode.Insert, Key.Delete => U.KeyCode.Delete, Key.Pause => U.KeyCode.Pause,
            Key.Home => U.KeyCode.Home, Key.End => U.KeyCode.End, Key.Pageup => U.KeyCode.PageUp, Key.Pagedown => U.KeyCode.PageDown,
            Key.Left => U.KeyCode.LeftArrow, Key.Right => U.KeyCode.RightArrow, Key.Up => U.KeyCode.UpArrow, Key.Down => U.KeyCode.DownArrow,
            Key.Shift => right ? U.KeyCode.RightShift : U.KeyCode.LeftShift,
            Key.Ctrl => right ? U.KeyCode.RightControl : U.KeyCode.LeftControl,
            Key.Alt => right ? U.KeyCode.RightAlt : U.KeyCode.LeftAlt,
            Key.Meta => right ? U.KeyCode.RightCommand : U.KeyCode.LeftCommand,
            Key.Capslock => U.KeyCode.CapsLock, Key.Numlock => U.KeyCode.Numlock, Key.Scrolllock => U.KeyCode.ScrollLock,
            Key.KpMultiply => U.KeyCode.KeypadMultiply, Key.KpDivide => U.KeyCode.KeypadDivide, Key.KpSubtract => U.KeyCode.KeypadMinus,
            Key.KpAdd => U.KeyCode.KeypadPlus, Key.KpPeriod => U.KeyCode.KeypadPeriod,
            Key.Menu => U.KeyCode.Menu, Key.Print => U.KeyCode.Print, Key.Help => U.KeyCode.Help,
            _ => U.KeyCode.None
        };
    }
}
