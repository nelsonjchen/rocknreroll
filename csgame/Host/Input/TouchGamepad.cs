using System;
using Godot;

namespace Rewired;

/// Explicit virtual controller state. It never registers or impersonates OS hardware.
public sealed class TouchGamepad
{
    readonly float[] axes = new float[(int)JoyAxis.Max];
    readonly bool[] buttons = new bool[(int)JoyButton.Max];
    readonly bool[] released = new bool[(int)JoyButton.Max];
    readonly bool[] releasedAxes = new bool[(int)JoyAxis.Max];
    public bool Active { get; internal set; }
    public float Axis(JoyAxis axis) => Active ? axes[(int)axis] : 0;
    public bool Button(JoyButton button) => Active && buttons[(int)button];
    public void SetAxis(JoyAxis axis, float value)
    {
        int i = (int)axis;
        value = Mathf.Clamp(value, axis >= JoyAxis.TriggerLeft ? 0 : -1, 1);
        if (axis >= JoyAxis.TriggerLeft && value == 0 && axes[i] > 0) releasedAxes[i] = true;
        else { axes[i] = value; releasedAxes[i] = false; }
    }
    public void SetButton(JoyButton button, bool pressed)
    {
        int i = (int)button;
        if (pressed) { buttons[i] = true; released[i] = false; }
        else released[i] = true;
    }
    // Godot can deliver a complete short tap before one original InputPad tick.
    // Retain releases until that frame has sampled held state, just like a pad pulse.
    public bool EndFrame()
    {
        bool changed = false;
        for (int i = 0; i < buttons.Length; i++) if (released[i]) { buttons[i] = false; changed = true; }
        for (int i = 0; i < axes.Length; i++) if (releasedAxes[i]) { axes[i] = 0; changed = true; }
        Array.Clear(released);
        Array.Clear(releasedAxes);
        return changed;
    }
    public void ReleaseAll() { Array.Clear(axes); Array.Clear(buttons); Array.Clear(released); Array.Clear(releasedAxes); }
}
