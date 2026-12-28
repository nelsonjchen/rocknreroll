// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;

namespace KatamariReroll.Host.Render;

/// Frees the engine values made for a call at once, on the calling thread, held still.
///
/// GodotSharp as shipped (4.7.2 and 4.8) frees an Array, Dictionary, StringName or Variant by handing
/// the engine an unpinned pointer into the managed object. A collection can move that object
/// meanwhile; the engine then reads the old place and writes a zero there, into whatever has
/// moved in: a crash at some later collection or finalizer (compare godotengine/godot#125385).
/// The finalizer thread frees every dropped value this way, and a scene load dropped tens of
/// thousands. A plain Dispose has the same gap, only shorter, so `Own` also pins the object.
/// Our builds correct GodotSharp.dll itself (docs/godotsharp-pin.md); freeing values here
/// still spares the finalizer thread, and holds on an editor that was not corrected.
/// Tests/FinalizerContract.cs checks the library, and that drawing leaves nothing behind.
static class EngineValues
{
    // AddSurfaceFromArrays makes (and drops) empty ones when these are left out.
    static readonly Godot.Collections.Array<Godot.Collections.Array> noBlendShapes = new();
    static readonly Godot.Collections.Dictionary noLods = new();

    /// `using var own = value.Own();` frees the value at the end of the block.
    public static Owned Own(this Godot.Collections.Array value) => new(value);
    public static Owned Own(this Godot.Collections.Dictionary value) => new(value);
    public static Owned Own(this Variant value) => new(NativeHolder(ref value));

    /// Disposes on the main thread what the engine may still hold: a song's playback, or an Image given to a texture
    /// (with OpenGL and headless; on Metal the engine keeps no reference to it).
    /// GodotSharp drops our reference and then looks at the object once more, holding none. The engine drops its own
    /// on the main thread; when that came in between, the object was gone, or another in its place lost its wrapper:
    /// "mutex lock failed", there or later on the finalizer thread. With a third reference, as a playing song can have, both
    /// can also free one GCHandle: the next two wrappers get the same one, the first of their objects to go tells the
    /// wrong wrapper, and the finalizer later asks an object that is gone. On one thread neither can come in between.
    public static void DisposeOnMain(RefCounted shared)
    {
        if (shared == null) return;
        if (OS.GetThreadCallerId() == OS.GetMainThreadId()) shared.Dispose();
        else Callable.From(shared.Dispose).CallDeferred();
    }

    /// A theme, action or parameter name, kept for good: written as plain text it would be one more
    /// StringName for the finalizer thread at each call. Only for names from a small fixed set.
    public static StringName Keep(string name) => names.GetOrAdd(name, static text => new StringName(text));
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, StringName> names = new();

    public readonly struct Owned(IDisposable holder) : IDisposable
    {
        public unsafe void Dispose()
        {
            if (holder == null) return;
            fixed (byte* still = &Unsafe.As<FirstField>(holder).Data) holder.Dispose();
        }
    }

    // Any object seen as one with a byte first: its address is what `fixed` needs.
    sealed class FirstField { public byte Data; }

    // A Variant keeps its engine value in a private object, null for plain numbers.
    static IDisposable NativeHolder(ref Variant value) =>
        holderWord < 0 ? null : Unsafe.Add(ref Unsafe.As<Variant, IDisposable>(ref value), holderWord);
    static readonly int holderWord = FindHolder("_disposer");

    /// Which word of a Variant that object is in, or -1: then Variants wait for the finalizer, and the
    /// game goes on. Never throws: this whole class would be unusable with it.
    internal static int FindHolder(string name)
    {
        string trouble = "it isn't where it is looked for";
        try
        {
            Variant text = "probe", number = 1;
            var field = typeof(Variant).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            int word = field?.GetValue(text) is IDisposable holder ? WordOf(ref text, holder) : -1;
            if (word >= 0 && Unsafe.Add(ref Unsafe.As<Variant, nint>(ref number), word) == 0) return word;
        }
        catch (Exception e) { trouble = e.Message; }
        GD.Print($"[engine-values] {name} of a Variant not found ({trouble}): the finalizer frees them");
        return -1;
    }

    /// The word of a struct that refers to `held`, or -1. The Mac's and Windows' .NET lays a struct's references
    /// first; Mono, on Android, leaves them where they are declared: in a Variant after its three-word value.
    internal static unsafe int WordOf<T>(ref T value, object held) where T : struct
    {
        fixed (byte* still = &Unsafe.As<FirstField>(held).Data)
        {
            // As numbers: a word of the engine's value isn't a reference the collector may see.
            nint address = Unsafe.As<object, nint>(ref held);
            for (int word = 0; word < Unsafe.SizeOf<T>() / IntPtr.Size; word++)
                if (Unsafe.Add(ref Unsafe.As<T, nint>(ref value), word) == address) return word;
        }
        return -1;
    }

    /// Empty surface arrays; the caller owns them (`Own`).
    public static Godot.Collections.Array SurfaceArrays()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        return arrays;
    }

    /// Stores a packed array and frees the Variant made to pass it.
    public static void Put(this Godot.Collections.Array arrays, Mesh.ArrayType slot, Variant value)
    {
        using (value.Own()) arrays[(int)slot] = value;
    }

    public static void AddSurface(this ArrayMesh mesh, Godot.Collections.Array arrays, Mesh.ArrayFormat flags = 0) =>
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, noBlendShapes, noLods, flags);

    public static void SetTexture(this ShaderMaterial material, StringName name, Texture value)
    {
        Variant texture = value;
        using var own = texture.Own();
        material.SetShaderParameter(name, texture);
    }

    /// A node's children; GetChildren would leave its list to the finalizer.
    public static Node[] Children(this Node node)
    {
        var children = node.GetChildren();
        using var own = ((Godot.Collections.Array)children).Own();
        var nodes = new Node[children.Count];
        for (int i = 0; i < nodes.Length; i++) nodes[i] = children[i];
        return nodes;
    }

    /// The connected pads; GetConnectedJoypads would leave its list to the finalizer.
    public static int[] ConnectedPads()
    {
        var pads = Input.GetConnectedJoypads();
        using var own = ((Godot.Collections.Array)pads).Own();
        var ids = pads.Count == 0 ? [] : new int[pads.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = pads[i];
        return ids;
    }

    /// Runs a program to its end; its exit code, and what it printed.
    public static int Execute(string program, string[] arguments, out string printed)
    {
        var output = new Godot.Collections.Array();
        using var own = output.Own();
        int code = OS.Execute(program, arguments, output);
        printed = "";
        if (output.Count == 0) return code;
        var text = output[0];
        using (text.Own()) printed = text.AsString();
        return code;
    }

    /// Adds plain text to a shaped line. Left out, the font features are one more dropped dictionary.
    public static void AddText(this TextServer server, Rid shaped, string text, Font font, int size)
    {
        var faces = font.GetRids();
        using var own = ((Godot.Collections.Array)faces).Own();
        server.ShapedTextAddString(shaped, text, faces, size, noFeatures);
    }
    static readonly Godot.Collections.Dictionary noFeatures = new();

    /// A shaped line's glyphs. Each dictionary is valid for its own turn of the loop.
    public static IEnumerable<Godot.Collections.Dictionary> Glyphs(this TextServer server, Rid shaped)
    {
        var glyphs = server.ShapedTextGetGlyphs(shaped);
        try { foreach (var glyph in glyphs) using (glyph.Own()) yield return glyph; }
        finally { ((Godot.Collections.Array)glyphs).Own().Dispose(); }
    }
}
