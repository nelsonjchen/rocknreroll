// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;

namespace KatamariReroll.Host.Render;

// CanvasItemClear retires the polygon's native buffers. Keep an exact snapshot
// of each ordered command so unchanged images can retain their GPU geometry.
// Texture pixels and material uniforms remain live resources, independent of
// these commands. Compare the current drawing RID, not just the texture object.
internal sealed class CanvasPolygonCommands
{
    internal sealed class Polygon
    {
        internal Vector2[] Points = Array.Empty<Vector2>();
        internal Color[] Colors = Array.Empty<Color>();
        internal Vector2[] Uvs = Array.Empty<Vector2>();
        internal Rid Texture;
        internal Texture2D Resource;
    }
    readonly List<Polygon> commands = new();
    internal IReadOnlyList<Polygon> Commands => commands;
    int written;
    bool changed, initialized;

    internal void Begin() { written=0; changed=!initialized; }
    static void Copy<T>(T[] source,ref T[] target)
    {
        if(target.Length!=source.Length) target=new T[source.Length];
        source.CopyTo(target,0);
    }
    internal void Add(Vector2[] points,Color[] colors,Vector2[] uvs,Rid texture,Texture2D resource)
    {
        if(written==commands.Count) { commands.Add(new Polygon()); changed=true; }
        var command=commands[written++];
        if(!points.AsSpan().SequenceEqual(command.Points) || !colors.AsSpan().SequenceEqual(command.Colors)
            || !uvs.AsSpan().SequenceEqual(command.Uvs) || command.Texture!=texture)
        {
            changed=true;
            Copy(points,ref command.Points); Copy(colors,ref command.Colors); Copy(uvs,ref command.Uvs);
            command.Texture=texture;
        }
        // Retain the resource backing the submitted RID even if a different
        // wrapper supplies the same native texture on a subsequent frame.
        command.Resource=resource;
    }
    internal bool Finish()
    {
        if(written!=commands.Count) { commands.RemoveRange(written,commands.Count-written); changed=true; }
        initialized=true;
        return changed;
    }
    internal void Reset() { commands.Clear(); initialized=false; }
    internal void Publish(Rid item)
    {
        RenderingServer.CanvasItemClear(item);
        foreach(var command in commands)
            CanvasPrimitives.Submit(item,command.Points,command.Colors,command.Uvs,command.Texture);
    }
}
