// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;

namespace KatamariReroll.Host.Render;

/// A UI Text's canvas commands, kept between frames like CanvasPolygonCommands.
/// The text path records what it would draw (its shaped layout, position,
/// colour and offset per pass, and any transform); the canvas item is cleared
/// and redrawn only when that list differs from the last frame's. An unchanged
/// Text then keeps Godot's retained glyph commands instead of re-emitting them
/// every frame, as Godot's own Label does. The layout is compared by identity:
/// any change to its text, font, size, box or wrapping makes a new one.
/// `--no-canvas-retain` (debug/test) redraws every Text every frame, and sets
/// every mask uniform every frame (NativeCanvas.GraphicItem.SetMaskParameter).
internal sealed class CanvasTextCommands
{
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-canvas-retain") < 0;
    /// Texts redrawn and kept since the last profile report.
    public static int Redrawn, Kept;
    readonly record struct Command(NativeTextLayout Layout, Vector2 Position, Color Color, Vector2 Offset, Transform2D Transform);
    List<Command> commands = new(), previous = new();
    bool initialized;
    int publishedEpoch;

    internal void Begin() => commands.Clear();
    /// Later draws use this transform (CanvasItemAddSetTransform).
    internal void SetTransform(Transform2D transform) => commands.Add(new Command(null, default, default, default, transform));
    internal void Draw(NativeTextLayout layout, Vector2 position, Color color, Vector2 offset) =>
        commands.Add(new Command(layout, position, color, offset, default));
    /// True when the commands differ from the last published ones, or the
    /// canvas's raster epoch moved (NativeCanvas.TextEpoch: a size or scale
    /// change can re-rasterize glyphs, so kept glyph commands are redrawn).
    internal bool Finish(int epoch)
    {
        bool changed = !Enabled || !initialized || epoch != publishedEpoch || commands.Count != previous.Count;
        publishedEpoch = epoch;
        for (int i = 0; !changed && i < commands.Count; i++) changed = commands[i] != previous[i];
        (previous, commands) = (commands, previous);
        initialized = true;
        if (changed) Redrawn++; else Kept++;
        return changed;
    }
    internal void Reset() { commands.Clear(); previous.Clear(); initialized = false; }
    internal void Publish(Rid item)
    {
        RenderingServer.CanvasItemClear(item);
        foreach (var command in previous)
            if (command.Layout == null) RenderingServer.CanvasItemAddSetTransform(item, command.Transform);
            else command.Layout.Draw(item, command.Position, command.Color, command.Offset);
    }
}
