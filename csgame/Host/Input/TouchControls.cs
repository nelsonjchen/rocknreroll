using System;
using System.Collections.Generic;
using Godot;
using Rewired;

namespace KatamariReroll.Host;

/// Mobile-only controller overlay; all actions pass through the original Rewired player.
public partial class TouchControls : Control
{
    public readonly TouchGamepad Gamepad = new();
    public readonly record struct Key(string Label, Vector2 Center, float Radius, JoyButton Button = JoyButton.Max, JoyAxis Axis = JoyAxis.Max);
    readonly List<Key> keys = new();
    // Each finger's target (key index, or -1/-2 for the sticks) and, for keys,
    // whether it is still on the key. A key is held while any of its fingers is.
    readonly Dictionary<int, int> fingers = new();
    readonly Dictionary<int, bool> onKey = new();
    readonly List<bool> keyHeld = new();
    // Drawing cached at Layout: label text, size and offset; the triangle's outline.
    readonly List<(string Text, int Size, Vector2 Offset)> labels = new();
    readonly List<Vector2[]> outlines = new();
    readonly Vector2[] sticks = new Vector2[2];
    readonly Vector2[] centers = new Vector2[2];
    // The stick knobs are their own nodes, moved without redrawing the overlay.
    readonly Knob[] knobs = { new(), new() };
    float stickRadius;
    double idle;
    float appliedOpacity = -1;
    public const double IdleSeconds = 3, FadeSeconds = .35;
    public float Opacity { get; private set; } = 1;
    public Vector2 LeftCenter => centers[0];
    public Vector2 RightCenter => centers[1];
    public float StickRadius => stickRadius;
    public IReadOnlyList<Key> Keys => keys;
    public int CapturedFingers => fingers.Count;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        foreach (var knob in knobs) AddChild(knob);
    }

    /// One stick's knob, drawn once and moved by Position.
    sealed partial class Knob : Node2D
    {
        float radius;
        public float Radius { get => radius; set { if (radius != value) { radius = value; QueueRedraw(); } } }
        public override void _Draw() => DrawCircle(Vector2.Zero, radius, new Color(1, 1, 1, .32f));
    }

    public void Layout(Rect2 safe, Rect2 game)
    {
        ReleaseAll(); keys.Clear(); keyHeld.Clear(); labels.Clear(); outlines.Clear();
        float gutter = game.Position.X - safe.Position.X;
        float scale = safe.Size.Y / 720f;
        bool sides = gutter >= 70 * scale;
        float left = sides ? (safe.Position.X + game.Position.X) / 2 : safe.Position.X + safe.Size.X * .2f;
        float right = sides ? (game.End.X + safe.End.X) / 2 : safe.Position.X + safe.Size.X * .8f;
        float top = sides ? safe.Position.Y : game.End.Y;
        float height = sides ? safe.Size.Y : safe.End.Y - top;
        if (height <= 0) { stickRadius = 0; Array.Clear(centers); PlaceKnobs(); QueueRedraw(); return; }
        float unit = Math.Min(sides ? gutter : safe.Size.X * .38f, height * .38f);
        stickRadius = Math.Max(18, Math.Min(unit * .41f, safe.Size.Y * .12f));
        centers[0] = new(left, top + height * .76f);
        centers[1] = new(right, top + height * .76f);
        float buttonRadius = Math.Max(13, Math.Min(unit * .15f, height * .044f));
        void KeyAt(string label, float x, float y, JoyButton button = JoyButton.Max, JoyAxis axis = JoyAxis.Max)
            => keys.Add(new(label, new Vector2(x, top + height * y), buttonRadius, button, axis));
        KeyAt("Share", left, .045f, JoyButton.Back); KeyAt("Pause", right, .045f, JoyButton.Start);
        KeyAt("L1", left, .14f, JoyButton.LeftShoulder); KeyAt("R1", right, .14f, JoyButton.RightShoulder);
        KeyAt("L2", left, .24f, axis: JoyAxis.TriggerLeft); KeyAt("R2", right, .24f, axis: JoyAxis.TriggerRight);
        float gap = buttonRadius * 2.35f;
        KeyAt("triangle", right, .40f - gap / height, JoyButton.Y);
        KeyAt("square", right - gap, .40f, JoyButton.X);
        KeyAt("circle", right + gap, .40f, JoyButton.B);
        KeyAt("cross", right, .40f + gap / height, JoyButton.A);
        KeyAt("up", left, .40f - gap / height, JoyButton.DpadUp);
        KeyAt("left", left - gap, .40f, JoyButton.DpadLeft);
        KeyAt("right", left + gap, .40f, JoyButton.DpadRight);
        KeyAt("down", left, .40f + gap / height, JoyButton.DpadDown);
        KeyAt("L3", left, .95f, JoyButton.LeftStick); KeyAt("R3", right, .95f, JoyButton.RightStick);
        var font = ThemeDB.FallbackFont;
        foreach (var key in keys)
        {
            keyHeld.Add(false);
            string text = key.Label switch { "up" => "^", "down" => "v", "left" => "<", "right" => ">", _ => key.Label };
            int size = (int)Math.Max(10, key.Radius * .65f);
            labels.Add((text, size, new Vector2(-font.GetStringSize(text, fontSize: size).X * .5f, size * .35f)));
            Vector2 p = key.Center; float r = key.Radius * .4f;
            outlines.Add(key.Label == "triangle" ? new[] { p + new Vector2(0, -r), p + new Vector2(r, r), p + new Vector2(-r, r), p + new Vector2(0, -r) } : null);
        }
        PlaceKnobs();
        QueueRedraw();
    }

    void PlaceKnobs()
    {
        for (int i = 0; i < 2; i++)
        {
            knobs[i].Radius = stickRadius * .35f;
            knobs[i].Position = centers[i] + sticks[i] * stickRadius * .65f;
        }
        bool shown = stickRadius > 0 && Gamepad.Active;
        foreach (var knob in knobs) if (knob.Visible != shown) knob.Visible = shown;
    }

    public bool HandleEvent(InputEvent e)
    {
        if (e is InputEventScreenTouch t)
        {
            if (!t.Pressed || t.Canceled) { Release(t.Index); return true; }
            if (!Gamepad.Active) return true;
            Wake();
            if (fingers.ContainsKey(t.Index)) Release(t.Index);
            // A second finger on a held key is tracked too, so the key stays held until both lift.
            for (int i = 0; i < keys.Count; i++)
                if (t.Position.DistanceTo(keys[i].Center) <= keys[i].Radius * 1.25f)
                { fingers[t.Index] = i; onKey[t.Index] = true; UpdateKey(i); return true; }
            for (int i = 0; i < 2; i++)
                if (t.Position.DistanceTo(centers[i]) <= stickRadius * 1.35f && !Owns(-i - 1))
                { fingers[t.Index] = -i - 1; MoveStick(i, t.Position); return true; }
            return true;
        }
        if (e is InputEventScreenDrag d)
        {
            if (!Gamepad.Active) return true;
            if (fingers.TryGetValue(d.Index, out int target))
            {
                Wake();
                if (target < 0) MoveStick(-target - 1, d.Position);
                else { onKey[d.Index] = d.Position.DistanceTo(keys[target].Center) <= keys[target].Radius * 1.4f; UpdateKey(target); }
            }
            return true;
        }
        return false;
    }

    bool Owns(int target) { foreach (int held in fingers.Values) if (held == target) return true; return false; }
    /// A key is held while any finger on it is still on it; the overlay redraws only when that changes.
    void UpdateKey(int i)
    {
        bool held = false;
        foreach (var (finger, target) in fingers) if (target == i && onKey[finger]) { held = true; break; }
        SetKey(i, held);
        if (keyHeld[i] != held) { keyHeld[i] = held; QueueRedraw(); }
    }
    void SetKey(int i, bool pressed)
    {
        var key = keys[i];
        if (key.Button != JoyButton.Max) Gamepad.SetButton(key.Button, pressed);
        if (key.Axis != JoyAxis.Max) Gamepad.SetAxis(key.Axis, pressed ? 1 : 0);
    }
    void MoveStick(int i, Vector2 position)
    {
        sticks[i] = ((position - centers[i]) / stickRadius).LimitLength();
        Gamepad.SetAxis(i == 0 ? JoyAxis.LeftX : JoyAxis.RightX, sticks[i].X);
        Gamepad.SetAxis(i == 0 ? JoyAxis.LeftY : JoyAxis.RightY, sticks[i].Y);
        knobs[i].Position = centers[i] + sticks[i] * stickRadius * .65f;
    }
    void Release(int id)
    {
        if (!fingers.Remove(id, out int target)) return;
        onKey.Remove(id);
        if (target < 0) MoveStick(-target - 1, centers[-target - 1]); else UpdateKey(target);
        Wake();
    }
    public void ReleaseAll()
    {
        fingers.Clear(); onKey.Clear(); Array.Clear(sticks); Gamepad.ReleaseAll();
        for (int i = 0; i < keyHeld.Count; i++) keyHeld[i] = false;
        PlaceKnobs(); QueueRedraw();
    }
    public void EndFrame() { if (Gamepad.EndFrame()) QueueRedraw(); }
    void Wake() { idle = 0; Opacity = 1; }
    public void AdvanceFade(double delta)
    {
        if (!Gamepad.Active) { Opacity = 0; idle = 0; }
        else if (fingers.Count > 0) Wake();
        else { idle += delta; Opacity = (float)Math.Clamp(1 - (idle - IdleSeconds) / FadeSeconds, 0, 1); }
        if (appliedOpacity != Opacity) { Modulate = new Color(1, 1, 1, Opacity); appliedOpacity = Opacity; }
        bool shown = stickRadius > 0 && Gamepad.Active;
        foreach (var knob in knobs) if (knob.Visible != shown) knob.Visible = shown;
    }

    public override void _Draw()
    {
        if (stickRadius <= 0 || !Gamepad.Active) return;
        Color edge = new(1, 1, 1, .55f), fill = new(.07f, .05f, .12f, .46f);
        for (int i = 0; i < 2; i++)
        {
            DrawCircle(centers[i], stickRadius, fill);
            DrawArc(centers[i], stickRadius, 0, Mathf.Tau, 64, edge, 2, true);
        }
        for (int k = 0; k < keys.Count; k++)
        {
            var key = keys[k];
            bool held = key.Button != JoyButton.Max ? Gamepad.Button(key.Button) : Gamepad.Axis(key.Axis) > .5f;
            DrawCircle(key.Center, key.Radius, held ? new Color(.6f, .75f, .3f, .7f) : fill);
            DrawArc(key.Center, key.Radius, 0, Mathf.Tau, 32, edge, 1.5f, true);
            Vector2 p = key.Center; float r = key.Radius * .4f;
            if (key.Label == "cross") { DrawLine(p + new Vector2(-r, -r), p + new Vector2(r, r), edge, 2, true); DrawLine(p + new Vector2(r, -r), p + new Vector2(-r, r), edge, 2, true); }
            else if (key.Label == "circle") DrawArc(p, r, 0, Mathf.Tau, 32, edge, 2, true);
            else if (key.Label == "square") DrawRect(new Rect2(p - Vector2.One * r, Vector2.One * r * 2), edge, false, 2);
            else if (key.Label == "triangle") DrawPolyline(outlines[k], edge, 2, true);
            else
            {
                var (text, size, offset) = labels[k];
                DrawString(ThemeDB.FallbackFont, p + offset, text, fontSize: size, modulate: edge);
            }
        }
    }
}
