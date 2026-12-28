using System.Collections.Generic;
using Godot;

namespace Rewired;

/// Pad buttons pressed since the last frame. Godot only tells whether a button is down after all of a frame's events,
/// so on a long frame (a scene loading) a quick tap was up again before the game looked. A button let go within the
/// frame it was pressed in is still down for that frame, as a key is (NativeInputBackend.GetKey).
internal static class PadTaps
{
    static readonly HashSet<(int Device, JoyButton Button)> pressed = new();

    internal static bool Has(int device, JoyButton button) => pressed.Count > 0 && pressed.Contains((device, button));
    internal static void Press(InputEventJoypadButton press) { if (press.Pressed) pressed.Add((press.Device, press.ButtonIndex)); }

    // L2 and R2 come as axes: those pulled past half way since the last frame, and those that are past it.
    static readonly HashSet<(int Device, JoyAxis Trigger)> pulled = new(), past = new();

    internal static bool Pulled(int device, JoyAxis axis) => pulled.Count > 0 && pulled.Contains((device, axis));
    internal static void Pull(InputEventJoypadMotion motion)
    {
        var axis = motion.Axis;
        if (axis is not (JoyAxis.TriggerLeft or JoyAxis.TriggerRight)) return;
        var trigger = (motion.Device, axis);
        if (motion.AxisValue <= 0.5f) past.Remove(trigger);
        else if (past.Add(trigger)) pulled.Add(trigger);
    }
    /// The frame is over, or the host stops.
    internal static void Clear() { pressed.Clear(); pulled.Clear(); }
}
