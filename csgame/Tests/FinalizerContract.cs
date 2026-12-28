using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Setup;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// What the drawing code makes for engine calls is freed by its maker, never by .NET's
/// finalizer thread, which can corrupt the managed heap (Host/Render/EngineValues.cs).
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/finalizer_contract.tscn
/// GodotSharp tracks every live engine value it wraps; the ones a builder leaves
/// undisposed are exactly those the finalizer would free. The last checks collect inside
/// the engine's own free call and see whether the pointer it was given still holds, first
/// for bare values, then for those the materials and masks make while drawing. They need
/// the corrected GodotSharp.dll (docs/godotsharp-pin.md): uv run tools/godotsharp_pin.py
public unsafe partial class FinalizerContract : Node
{
    int checks;
    Texture2D shown; // a property with a class name, for PropertyNames
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    static readonly IDictionary tracked = (IDictionary)typeof(GodotObject).Assembly.GetType("Godot.DisposablesTracker", true)
        .GetProperty("OtherInstances", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

    static HashSet<object> Live() => tracked.Keys.Cast<object>().ToHashSet();

    static string[] Left(Action build)
    {
        build(); // once for what is kept for good: names, keys, shared empties
        // No collection between the two counts, so no finalizer can hide a value.
        GC.Collect(); GC.WaitForPendingFinalizers();
        if (!GC.TryStartNoGCRegion(64 << 20)) throw new Exception("No collection-free region");
        try
        {
            var before = Live();
            build();
            return Live().Where(entry => !before.Contains(entry))
                .Select(entry => ((WeakReference<IDisposable>)entry).TryGetTarget(out var value) ? value.GetType().Name : "collected")
                .GroupBy(name => name).Select(group => $"{group.Count()} {group.Key}").ToArray();
        }
        finally { GC.EndNoGCRegion(); }
    }

    void Clean(string label, Action build)
    {
        var left = Left(build);
        Check(left.Length == 0, left.Length == 0 ? $"{label} leaves nothing to the finalizer" : $"{label} leaves {string.Join(", ", left)} to the finalizer");
    }

    // Frees `count` values with a compacting collection inside each engine call.
    static int Stale(string call, Action make)
    {
        CollectInside.Stale = CollectInside.Calls = 0;
        var slot = CollectInside.Slot(call);
        CollectInside.Original = *slot; CollectInside.Thread = System.Environment.CurrentManagedThreadId;
        *slot = (nint)(delegate* unmanaged<nint*, void>)&CollectInside.Free;
        try { for (int i = 0; i < 300; i++) make(); }
        finally { *slot = CollectInside.Original; CollectInside.Holder = null; }
        GD.Print($"    {call}: {CollectInside.Stale} of {CollectInside.Calls} moved");
        return CollectInside.Calls < 300 ? -1 : CollectInside.Stale;
    }
    static object[] around = new object[64];
    static void Litter() { for (int i = 0; i < 400; i++) { var piece = new long[1 + i % 5]; if (i % 7 == 0) around[i % 64] = piece; } }
    static T Some<T>(Func<T> make) { Litter(); T value = make(); Litter(); CollectInside.Holder = value; return value; }
    static int name;
    // The same for the Variants a piece of drawing code frees itself. Each turn must free one.
    static int StaleIn(Action<int> draw)
    {
        int turn = 0;
        return Stale("godotsharp_variant_destroy", () => { Litter(); draw(turn++); });
    }
    static Variant SomeVariant()
    {
        Litter(); Variant value = "roll"; Litter();
        CollectInside.Holder = typeof(Variant).GetField("_disposer", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(value);
        return value;
    }

    static U.Mesh Quad() => new()
    {
        vertices = new[] { new U.Vector3(0, 0, 0), new U.Vector3(0, 1, 0), new U.Vector3(1, 1, 0), new U.Vector3(1, 0, 0) },
        normals = new U.Vector3[4], uv = new U.Vector2[4], colors = new U.Color[4], triangles = new[] { 0, 1, 2, 0, 2, 3 },
    };

    /// Mono, on Android, keeps a struct's fields in the order they are declared; this is a Variant's there.
    [StructLayout(LayoutKind.Explicit)]
    struct MonoVariant
    {
        [FieldOffset(0)] public long Type;
        [FieldOffset(8)] public long First;
        [FieldOffset(16)] public long Second;
        [FieldOffset(24)] public object Obj;
        [FieldOffset(32)] public object Disposer;
    }

    void Layouts()
    {
        var holder = new object();
        var mono = new MonoVariant { Type = 4, First = 12345, Second = -1, Obj = "other", Disposer = holder };
        Check(EngineValues.WordOf(ref mono, holder) == 4, "A Variant's holder is found where Mono (Android) has it");
        mono.Disposer = null;
        Check(EngineValues.WordOf(ref mono, holder) == -1, "and isn't found where there is none");
        int here = EngineValues.FindHolder("_disposer");
        Check(here is 0 or 1, $"here it is among the first two words ({here})");
        using (new EngineValues.Owned(null)) { }
        Check(EngineValues.FindHolder("_gone") == -1 && EngineValues.FindHolder("_obj") == -1, "a GodotSharp without it costs the saving, not the game");
    }

    // The root is still adding this scene during _Ready, and Settings joins the root.
    public override void _Ready() => Callable.From(Run).CallDeferred();

    void Run()
    {
        try
        {
            Check(Left(() => { using var array = new Godot.Collections.Array(); array.Resize(1); array[0] = new Vector3[3]; }).Length > 0,
                "A dropped Variant is seen");
            Clean("A mesh", () => MeshBridge.Build(Quad()));

            Layouts();

            var trailMaterial = new ShaderMaterial();
            Clean("A trail", () =>
            {
                using var trail = new TrailGeometry();
                trail.Begin();
                for (int i = 0; i < 4; i++) trail.Point(new U.Vector3(i, 0, 0), new U.Vector3(1, 0, 0), i, 1, new U.Color(1, 1, 1, 1));
                trail.Publish(trailMaterial, 1);
            });

            Clean("A trail's strip", () => TrailRibbon.Strip(3));

            var line = new U.GameObject("line").AddComponent<U.LineRenderer>();
            line.positionCount = 3;
            for (int i = 0; i < 3; i++) line.SetPosition(i, new U.Vector3(i, i, 0));
            Clean("A line", () => { var arrays = LineBridge.Geometry(line); using var own = arrays.Own(); using var mesh = new ArrayMesh(); mesh.AddSurface(arrays); });

            var font = ThemeDB.FallbackFont;
            var plain = new NativeTextLayout.Key("Roll it up", font, 24, 0, new Vector2(400, 100), true, false, 1, false, false, 8, 48);
            var coloured = plain with { Text = "Roll <color=#ff0000>it</color> <size=30>up</size>", Rich = true };
            Clean("A plain text layout", () => { using var layout = new NativeTextLayout(plain); });
            Clean("A coloured text layout", () => { using var layout = new NativeTextLayout(coloured); });

            var texture = ImageTexture.CreateFromImage(Image.CreateEmpty(4, 4, false, Image.Format.Rgba8));
            Clean("A material's texture", () => trailMaterial.SetTexture(ShaderUniforms.MainTexture, texture));

            var canvasItem = RenderingServer.CanvasItemCreate();
            foreach (int corners in new[] { 3, 4, 5 })
            {
                var points = Enumerable.Range(0, corners).Select(i => Vector2.FromAngle(Mathf.Tau * i / corners) * 9).ToArray();
                Clean($"A picture with {corners} corners", () => CanvasPrimitives.Submit(canvasItem, points, new[] { Colors.White }, points, texture.GetRid()));
            }
            RenderingServer.FreeRid(canvasItem);
            if (OS.HasFeature("macos"))
            {
                Clean("A program's output", () => { if (EngineValues.Execute("/bin/echo", ["roll", "it"], out var printed) != 0 || printed.Trim() != "roll it") throw new Exception("No output"); });
                Clean("A key picture's word", () => { using var rounded = MacKeycaps.Rounded(); MacKeycaps.Text("shift", rounded)?.Image.Dispose(); });
                Clean("A key picture's symbol", () => MacKeycaps.Glyph('\u21e7')?.Image.Dispose());
                Keyboard("The Mac keyboard picture", new("ANSI", default, new()));
            }

            foreach (var shape in new[] { "ANSI", "JIS " }) Keyboard($"A PC keyboard picture, {shape.Trim()}", new(shape, default, KeyLegends.Us(), KeyboardPicture.Maker.Windows));
            void Keyboard(string label, KeyboardPicture.Look look) => Clean(label, () => { foreach (var image in KeyboardPicture.Draw(look)) image.Dispose(); });

            // Lists the engine hands back.
            Clean("The pads' names, before Rewired is set up", () => new NativeInputBackend().GetJoystickNames());
            Clean("Whether a pad is connected, asked each frame", () => { Rewired.ReInput.ForgetConnectedPads(); Rewired.ReInput.IsJoypadConnected(0); });
            if (OS.HasFeature("macos")) Clean("The list of disk images", () => Platform.MoveToApplications.HdiutilInfo());

            // The Settings panel, each page opened and closed, with a player folder of its own.
            U.Application.UserRoot = System.IO.Directory.CreateTempSubdirectory("rocknreroll-finalizer-contract-").FullName;
            foreach (var page in new[] { "Play", "Presentation", "Controls", "Saves", "US disc extras", "Advanced", "About" })
                Clean($"Settings, {page}", () => { SettingsOverlay.Open(page); if (!SettingsOverlay.IsOpen) throw new Exception("Settings did not open"); SettingsOverlay.Close(); });
            System.IO.Directory.Delete(U.Application.UserRoot, true);
            Clean("A pad that connects", () => Rewired.ReInput.Connect(7));

            // GodotSharp's own Dispose, which its finalizers call too.
            Check(Stale("godotsharp_array_destroy", () => Some(() => { var array = new Godot.Collections.Array(); array.Resize(3); return array; }).Dispose()) == 0,
                "GodotSharp holds an array still while it frees it (if not: uv run tools/godotsharp_pin.py)");
            Check(Stale("godotsharp_dictionary_destroy", () => Some(() => new Godot.Collections.Dictionary { [1] = 2 }).Dispose()) == 0, "And a dictionary");
            Check(Stale("godotsharp_string_name_destroy", () => Some(() => new StringName("roll " + name++)).Dispose()) == 0, "And a StringName");
            Check(Stale("godotsharp_node_path_destroy", () => Some(() => new NodePath("roll/" + name++)).Dispose()) == 0, "And a NodePath");
            Check(Stale("godotsharp_variant_destroy", () => SomeVariant().Dispose()) == 0, "And a Variant");
            var (classNames, movable) = PropertyNames.Of(GetType());
            Check(classNames == "Texture2D" && movable == 0, $"A script's property list gives the engine its class names ({classNames}), {movable} of them inside objects that can move");
            // EngineValues.Own holds a value still on an editor that was not corrected too.
            Check(Stale("godotsharp_array_destroy", () => Some(() => { var array = new Godot.Collections.Array(); array.Resize(3); return array; }).Own().Dispose()) == 0, "An owned array is held still while it is freed");
            Check(Stale("godotsharp_variant_destroy", () => SomeVariant().Own().Dispose()) == 0, "An owned Variant is held still while it is freed");

            // Drawing code skips an unchanged texture, so each turn brings the other one.
            var other = ImageTexture.CreateFromImage(Image.CreateEmpty(4, 4, false, Image.Format.Rgba8));
            Texture2D Turn(int turn) => turn % 2 == 0 ? other : texture;
            var particleMaterial = new ShaderMaterial(); var particle = new ParticleMaterialPublication(); var particleShader = new Shader();
            var source = new U.Material(U.Shader.Find("Unlit/Texture"));
            var sourceTextures = new[] { U.Texture2D.FromGodot("other", other), U.Texture2D.FromGodot("texture", texture) };
            using var item = new NativeCanvas.GraphicItem(default);
            item.SetMaskShader(new Shader());
            var triangles = new Vector2[6];
            var sites = new (string Name, int Moved)[]
            {
                ("A mask's texture", StaleIn(turn => item.SetMaskTexture(ShaderUniforms.MainTexture, Turn(turn)))),
                ("A radial mask's triangle list", StaleIn(_ => item.ApplyMask(0, new NativeCanvas.MaskState { Triangles = triangles }))),
                ("A particle material's texture", StaleIn(turn => particle.Bind(particleMaterial, particleShader, Turn(turn)))),
                ("A scene material's texture", StaleIn(turn => { source.mainTexture = sourceTextures[turn % 2]; MaterialBridge.Material(source); })),
            };
            foreach (var (name, moved) in sites) Check(moved == 0, name + " is held still while it is freed");
            item.SetMaskTexture(ShaderUniforms.MainTexture, null); particle.Bind(particleMaterial, particleShader, null);
            Check(item.AlphaMask.GetShaderParameter(ShaderUniforms.MainTexture).VariantType == Variant.Type.Nil
                && particleMaterial.GetShaderParameter(ShaderUniforms.MainTexture).VariantType == Variant.Type.Nil, "Taking a texture away still clears it");
            GD.Print($"FinalizerContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr(error); GetTree().Quit(1); }
    }
}

/// Stands in for one of GodotSharp's free calls: collects first, as another thread may.
static unsafe class CollectInside
{
    internal static nint Original;
    internal static int Calls, Stale, Thread;
    internal static object Holder; // the managed object the freed value lives in, when the check knows it
    static nint inside; // where in that object the value is, learned while the check knows it

    static nint Address() { object holder = Holder; return *(nint*)Unsafe.AsPointer(ref holder); }

    // The place in GodotSharp's table that holds the engine's function of this name.
    internal static nint* Slot(string name)
    {
        var table = typeof(Godot.NativeInterop.NativeFuncs).GetField("_unmanagedCallbacks", BindingFlags.NonPublic | BindingFlags.Static);
        int index = Array.FindIndex(table.FieldType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), field => field.Name == name);
        if (index < 0) throw new Exception("GodotSharp has no " + name);
        var address = new DynamicMethod("address", typeof(nint), Type.EmptyTypes, table.Module, true);
        var code = address.GetILGenerator();
        code.Emit(OpCodes.Ldsflda, table); code.Emit(OpCodes.Conv_U); code.Emit(OpCodes.Ret);
        return (nint*)((Func<nint>)address.CreateDelegate(typeof(Func<nint>)))() + index;
    }

    [UnmanagedCallersOnly]
    internal static void Free(nint* value)
    {
        // An Array is one word, a Variant three; the engine frees a copy that cannot move.
        nint* copy = stackalloc nint[3]; copy[0] = value[0]; copy[1] = value[1]; copy[2] = value[2];
        bool onStack = (nuint)((byte*)value - (byte*)copy) < 1 << 20; // a caller's local cannot move
        if (System.Environment.CurrentManagedThreadId == Thread && !onStack)
        {
            Calls++;
            object known = Holder;
            if (known != null) inside = (nint)value - Address();
            else { nint start = (nint)value - inside; Holder = Unsafe.As<nint, object>(ref start); }
            nint before = Address();
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            if (Address() != before) Stale++;
            Holder = known;
        }
        ((delegate* unmanaged<nint*, void>)Original)(copy);
    }
}

/// Reads the property list GodotSharp hands the engine for a script class.
static unsafe class PropertyNames
{
    static string given;
    static int movable, stride, classNameAt;

    internal static (string Given, int Movable) Of(Type script)
    {
        var bridge = typeof(GodotObject).Assembly.GetType("Godot.Bridge.ScriptManagerBridge", true);
        var entry = bridge.GetNestedType("godotsharp_property_info", BindingFlags.NonPublic);
        stride = Marshal.SizeOf(entry); classNameAt = (int)Marshal.OffsetOf(entry, "ClassName");
        var list = bridge.GetMethod("GetPropertyInfoListForType", BindingFlags.NonPublic | BindingFlags.Static);
        var call = new DynamicMethod("list", typeof(void), new[] { typeof(Type), typeof(nint), typeof(nint) }, bridge.Module, true);
        var code = call.GetILGenerator();
        code.Emit(OpCodes.Ldarg_0); code.Emit(OpCodes.Ldarg_1); code.Emit(OpCodes.Ldarg_2); code.Emit(OpCodes.Call, list); code.Emit(OpCodes.Ret);
        given = ""; movable = 0;
        call.CreateDelegate<Action<Type, nint, nint>>()(script, 0, (nint)(delegate* unmanaged<nint, void*, byte*, int, void>)&Read);
        return (given, movable);
    }

    [UnmanagedCallersOnly]
    static void Read(nint script, void* name, byte* properties, int count)
    {
        byte here; // the caller's stack is just above, and cannot move
        for (int i = 0; i < count; i++)
        {
            nint className = *(nint*)(properties + i * stride + classNameAt);
            if (className == 0) continue;
            Godot.NativeInterop.NativeFuncs.godotsharp_string_name_as_string(out var text, in *(Godot.NativeInterop.godot_string_name*)className);
            using (text) given += Godot.NativeInterop.Marshaling.ConvertStringToManaged(text);
            if ((nuint)((byte*)className - &here) > 1 << 20) movable++;
        }
    }
}
