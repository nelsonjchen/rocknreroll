using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// The keys that are down, by their place on the keyboard: what the tutorial's keyboard picture lights up.
/// The game's own input goes by what a key types (NativeInputBackend, which feeds this and lets everything
/// go when the window loses focus or the game stops for the Settings panel).
internal static class HeldKeys
{
    static readonly List<(Key Place, KeyLocation Side)> held = new(16);
    // On a Mac: the Shifts and the like that were down when everything was let go, and may still be.
    static readonly List<(Key Place, KeyLocation Side)> unsure = new(8);
    static ulong leftControlFrame;

    /// Counts the changes, so that a picture is looked at only after one.
    internal static int Changes { get; private set; }

    internal static bool Has(Key place, KeyLocation side) => held.Contains((place, side));

    static bool Modifier(Key place) => place is Key.Shift or Key.Ctrl or Key.Alt or Key.Meta;

    /// Whether the key is down after this event.
    internal static bool Follow(InputEventKey key)
    {
        var place = key.PhysicalKeycode;
        bool down = key.Pressed, modifier = Modifier(place);
        if (place == Key.None) return down;
        // Windows gives Pause the scan code of Num Lock, and Godot's place for it is that.
        if (place == Key.Numlock && key.Keycode == Key.Pause) place = Key.Pause;
        var at = (place, !modifier ? KeyLocation.Unspecified : key.Location == KeyLocation.Right ? KeyLocation.Right : KeyLocation.Left);
        int index = held.IndexOf(at);
        // On a Mac, Godot 4.8 calls a Shift that is let go while the other one is held "pressed" again (the same
        // for Option, Control and Command): it looks only at whether either is down (flagsChanged).
        if (NativeInputBackend.Mac && modifier && !key.Echo)
        {
            if (down && index >= 0) down = false;
            // The same for one that was down when the window lost focus or Settings opened: the system knows.
            else if (down && unsure.Remove(at) && (Other(unsure) || Other(held))) down = MacDown(place, at.Item2);
            // "Released" is only said when neither is down.
            else if (!down) unsure.RemoveAll(other => other.Place == place);
            bool Other(List<(Key Place, KeyLocation Side)> keys) => keys.Exists(other => other.Place == place && other.Side != at.Item2);
        }
        if (down && index < 0)
        {
            bool windows = !NativeInputBackend.Mac;
            // Windows sends a left Ctrl of its own with every AltGr, and again when it repeats.
            if (windows && at == (Key.Ctrl, KeyLocation.Left)) { if (key.Echo) return true; leftControlFrame = Engine.GetProcessFrames(); }
            if (windows && at == (Key.Alt, KeyLocation.Right) && leftControlFrame == Engine.GetProcessFrames()) held.Remove((Key.Ctrl, KeyLocation.Left));
            held.Add(at);
            Changes++;
        }
        else if (!down && index >= 0) { held.RemoveAt(index); Changes++; }
        return down;
    }

    /// One kind of key, on both sides.
    internal static void LetGo(Key place) { if (held.RemoveAll(key => key.Place == place) > 0) Changes++; }

    internal static void LetGo()
    {
        if (held.Count == 0) return;
        if (NativeInputBackend.Mac) foreach (var key in held) if (Modifier(key.Place) && !unsure.Contains(key)) unsure.Add(key);
        held.Clear();
        Changes++;
    }

    /// Whether this key of a Mac is down now. Contracts stand in for it.
    internal static Func<Key, KeyLocation, bool> MacDown = (place, side) =>
    {
        bool right = side == KeyLocation.Right;
        const int session = 0; // kCGEventSourceStateCombinedSessionState
        return OperatingSystem.IsMacOS() && CGEventSourceKeyState(session, place switch
        {
            Key.Shift => right ? (ushort)60 : (ushort)56, Key.Ctrl => right ? (ushort)62 : (ushort)59,
            Key.Alt => right ? (ushort)61 : (ushort)58, _ => right ? (ushort)54 : (ushort)55,
        });
    };

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [return: MarshalAs(UnmanagedType.I1)] static extern bool CGEventSourceKeyState(int source, ushort key);
}
