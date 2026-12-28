using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using KatamariReroll.Platform;
using MyGame;

namespace KatamariReroll.Host;

/// Alt+Enter on Windows: full screen and back, anywhere in the app. It sets REROLL's own "Window Type"
/// and saves it, as the Display Settings row does. Out of a window it goes to the full screen used last,
/// or at first to the borderless one, which is drawn at the screen's own pixels.
///
/// Godot's own shortcut stays off (project.godot): it goes past the setting, and its Enter still presses OK.
///
/// Every key event comes through the window's signal first, also with Settings open, in a dropdown or in
/// setup. SetInputAsHandled does nothing there, so a key that isn't the game's is emptied (Hide). That is
/// the Enter until it comes up, whatever happens to Alt or to the window's focus meanwhile, and the Alt.
///
/// Alt alone stays the player's. REROLL lets it be a game control, and in play such an Alt is only that:
/// the other one still switches. Where REROLL waits for the key to give a control, an Alt counts once it
/// is let go without an Enter.
public static class WindowsFullScreen
{
    /// Contracts set it.
    internal static bool Windows = OS.GetName() == "Windows";

    static Window hooked;
    // Keys whose repeats and release nothing else gets. A key is what it is and, for Alt, its side.
    static readonly HashSet<(Key, KeyLocation)> hidden = new();
    static readonly List<KeyLocation> alts = new(2);
    // An Alt that is AltGr, and one that REROLL's key setup waits for.
    static bool altGr;
    static KeyLocation? waiting;

    /// Before any other listener of this window: the launcher calls it first, and the game when it starts by itself.
    public static void Install(Window window)
    {
        if (!Windows || hooked == window) return;
        hooked = window;
        window.WindowInput += Follow;
        // A full screen that moves to a display of another shape stays one: the planets' camera is fitted again, once
        // the game has the size. On a Mac, MacFullScreen.Follow sees it. Chef's choice: REROLL never does, and only widens
        // the view, so there and back again would leave the planets too small.
        window.SizeChanged += () => { if (WindowService.FullScreen && RerollFixes.On) window.GetTree().CreateTimer(0.25, processAlways: true).Timeout += () => { if (WindowService.FullScreen) MacFullScreen.Resized(); }; };
        // What comes up in another window isn't told. The hidden keys stay hidden: they may still be down.
        window.FocusExited += () => { alts.Clear(); altGr = false; waiting = null; };
    }

    static void Follow(InputEvent input)
    {
        if (input is not InputEventKey key) return;
        var code = key.Keycode != Key.None ? key.Keycode : key.PhysicalKeycode;
        if (code is not (Key.Alt or Key.Enter or Key.KpEnter)) return;
        var side = code == Key.Alt ? key.Location == KeyLocation.Right ? KeyLocation.Right : KeyLocation.Left : KeyLocation.Unspecified;
        bool press = key.Pressed && !key.Echo;
        // A new press is a new decision, also when the last release went to another window.
        if (press) hidden.Remove((code, side));
        if (code == Key.Alt) Alt(key, side, press);
        else if (press && Switches(key))
        {
            hidden.Add((code, side));
            foreach (var alt in alts) hidden.Add((Key.Alt, alt));
            waiting = null;
            Keyboard?.LetGo(Key.Alt);
            // After this event: the window changes, and may lose focus, while nothing is half done.
            Callable.From(Switch).CallDeferred();
        }
        if (!hidden.Contains((code, side))) return;
        if (!key.Pressed) hidden.Remove((code, side));
        Hide(key);
    }

    static void Alt(InputEventKey key, KeyLocation side, bool press)
    {
        if (press)
        {
            if (!alts.Contains(side)) alts.Add(side);
            if (side == KeyLocation.Right) altGr = Control(key);
            waiting = null;
            if (!Control(key) && KeyWanted()) { waiting = side; hidden.Add((Key.Alt, side)); }
        }
        else if (!key.Pressed)
        {
            alts.Remove(side);
            if (side == KeyLocation.Right) altGr = false;
            if (waiting != side) return;
            waiting = null;
            if (!KeyWanted()) return;
            // Let go without an Enter: it is the key the player chose.
            foreach (bool down in new[] { true, false })
            {
                using var chosen = new InputEventKey { Keycode = Key.Alt, PhysicalKeycode = Key.Alt, Location = side, Pressed = down };
                Keyboard?.HandleEvent(chosen, 0);
            }
        }
    }

    // AltGr is a right Alt with a left Control that Windows presses itself.
    static bool Control(InputEventKey key) => key.CtrlPressed || Input.IsKeyPressed(Key.Ctrl);

    static bool Switches(InputEventKey key) =>
        key.AltPressed && !key.ShiftPressed && !key.MetaPressed && !Control(key) && !(altGr && alts.Contains(KeyLocation.Right))
        // None: its press went to another window.
        && (alts.Count == 0 || alts.Exists(alt => !IsControl(alt)));

    static void Hide(InputEventKey key)
    {
        key.Keycode = key.PhysicalKeycode = key.KeyLabel = Key.None;
        key.Unicode = 0;
        key.Pressed = key.Echo = key.AltPressed = false;
    }

    static NativeInputBackend Keyboard => UnityEngine.Input.backend as NativeInputBackend;

    static void Switch()
    {
        if (!WindowService.AllowFullscreen || !WindowService.Desktop.Present || Engine.GetMainLoop() is not SceneTree tree) return;
        MacFullScreen.Switch();
        // A window that changes gets its size, and may lose focus, a moment later. Windows doesn't always say that it is back.
        foreach (double wait in new[] { 0.25, 1 }) tree.CreateTimer(wait, processAlways: true).Timeout += () => { MacFullScreen.Resized(); BackgroundPause.Recheck(tree); };
    }

    // The two questions below name REROLL's own code, which setup runs without: asked only once the game has its settings.

    /// The player gave this Alt to a game control, and the game reads those now.
    static bool IsControl(KeyLocation alt) => !hooked.GetTree().Paused && IsControl(alt == KeyLocation.Right ? UnityEngine.KeyCode.RightAlt : UnityEngine.KeyCode.LeftAlt);

    /// The same for any key, and on every system.
    internal static bool IsControl(UnityEngine.KeyCode code) => MacFullScreen.Bound && InPlay(code);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool InPlay(UnityEngine.KeyCode code)
    {
        var input = SingletonMonoBehaviour<InputController>.Instance;
        // By the key it is on this keyboard: a French one's comma is kept as "M", and its M as "Comma" (KeyChoices.Kept).
        return input != null && OptionsPage.ReadsGameKeys(input) && input.CheckKeyboardMap(-1, code) >= 0;
    }

    static bool KeyWanted() => MacFullScreen.Bound && !hooked.GetTree().Paused && InKeySetup();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool InKeySetup() => OptionsPage.WaitsForKey();
}
