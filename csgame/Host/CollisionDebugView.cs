using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Godot;
using Vector2 = Godot.Vector2;
using Vector3 = Godot.Vector3;
using U = UnityEngine;
using RS = Godot.RenderingServer;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Host;

/// Opt-in (`--debug-collision`, or F12 under `--debug-keys`) collision view.
/// The host draws each prop's collision bounds near the katamari (the type's
/// slot-0 bounds from the mission .mono data, placed by the prop's simulation
/// matrix) and the katamari sphere. Colours: attached green, collectable at the
/// current size cyan, too big red, not currently shown by the game grey.
/// It also arms the simulation's own debug drawing (`SetDrawCollisionMesh(true)`
/// with host DrawDebugLine/DrawDebugSphere callbacks) and draws whatever that
/// sends; the retail simulation sends nothing. Off, it costs one static bool
/// read per Tick and per render flush.
public static class CollisionDebugView
{
    /// True while the view wants the simulation's debug draws.
    public static bool Active { get; private set; }
    static bool traceCounts;

    // The simulation keeps these function pointers; hold the delegates.
    static readonly SimulationNativeMethods.myCallbackDrawDebugLineDelegate LineCallback = OnLine;
    static readonly SimulationNativeMethods.myCallbackDrawDebugSphereDelegate SphereCallback = OnSphere;

    [StructLayout(LayoutKind.Sequential)]
    struct Line { public float ax, ay, az, bx, by, bz; public int type; }
    [StructLayout(LayoutKind.Sequential)]
    struct Sphere { public float x, y, z, r; }

    // Collected during the current Tick, as the sim sends them; drawn as Unity
    // world units (z negated), which no simulation has yet confirmed.
    static Line[] lines = new Line[1024];
    static Sphere[] spheres = new Sphere[256];
    static int lineCount, sphereCount;
    static bool collecting, dirty;
    static PS2KatamariSimulation armed;
    static long ticks, ignored, received;
    static int probeTicks;
    static bool simDraws;
    const int ProbeTicks = 30;

    public static void Configure(string[] args)
    {
        if (Array.IndexOf(args, "--debug-collision") >= 0) Active = true;
        traceCounts = Array.IndexOf(args, "--trace-collision") >= 0;
    }

    /// F12 under --debug-keys.
    public static void Toggle()
    {
        Active = !Active;
        GD.Print($"[debug-collision] {(Active ? "on" : "off")}");
        if (!Active)
        {
            if (armed && simDraws) SimulationNativeMethods.SetDrawCollisionMesh(false);
            armed = null; collecting = false; lineCount = sphereCount = 0; dirty = true;
        }
    }

    /// Called by PS2KatamariSimulation.DoTick before each simulation Tick (port patch).
    public static void BeginTick(PS2KatamariSimulation simulation)
    {
        if (!ReferenceEquals(armed, simulation))
        {
            // Each PS2KatamariSimulation.Awake registers REROLL's empty callbacks
            // and sends SetDrawCollisionMesh(false); the native side keeps the
            // latest registration. Registration may invoke the callback with the
            // zero arguments, so ignore anything it sends.
            collecting = false;
            SimulationNativeMethods.TakesCallbackDrawDebugLine(LineCallback, 0f, 0f, 0f, 0f, 0f, 0f, 0);
            SimulationNativeMethods.TakesCallbackDrawDebugSphere(SphereCallback, 0f, 0f, 0f, 0f);
            armed = simulation; received = 0; probeTicks = 0; simDraws = true;
            GD.Print($"[debug-collision] armed the simulation's collision drawing (registration echoed {ignored} callbacks)");
        }
        // The flag lives in sim state that Init resets; resend it every Tick.
        // A simulation that sends nothing within ProbeTicks (the retail one
        // never does, and its flag-on path still costs Tick time) is disarmed.
        if (simDraws)
        {
            if (received == 0 && ++probeTicks > ProbeTicks)
            {
                simDraws = false;
                SimulationNativeMethods.SetDrawCollisionMesh(false);
                GD.Print($"[debug-collision] the simulation sent no debug draws in {ProbeTicks} Ticks; drawing host-computed shapes only");
            }
            else SimulationNativeMethods.SetDrawCollisionMesh(true);
        }
        if (traceCounts && collecting && ticks % 150 == 0) Trace();
        lineCount = sphereCount = 0;
        collecting = true; dirty = true; ticks++;
    }

    static void OnLine(float p0x, float p0y, float p0z, float p1x, float p1y, float p1z, int type)
    {
        if (!collecting) { ignored++; return; }
        received++;
        if (lineCount == lines.Length) Array.Resize(ref lines, lines.Length * 2);
        lines[lineCount++] = new Line { ax = p0x, ay = p0y, az = p0z, bx = p1x, by = p1y, bz = p1z, type = type };
    }

    static void OnSphere(float x, float y, float z, float radius)
    {
        if (!collecting) { ignored++; return; }
        received++;
        if (sphereCount == spheres.Length) Array.Resize(ref spheres, spheres.Length * 2);
        spheres[sphereCount++] = new Sphere { x = x, y = y, z = z, r = radius };
    }

    /// `--trace-collision`: what the simulation sent in the last Tick.
    static void Trace()
    {
        var types = new SortedDictionary<int, int>();
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        for (int i = 0; i < lineCount; i++)
        {
            ref var l = ref lines[i];
            types[l.type] = types.GetValueOrDefault(l.type) + 1;
            minX = Math.Min(minX, Math.Min(l.ax, l.bx)); maxX = Math.Max(maxX, Math.Max(l.ax, l.bx));
            minY = Math.Min(minY, Math.Min(l.ay, l.by)); maxY = Math.Max(maxY, Math.Max(l.ay, l.by));
            minZ = Math.Min(minZ, Math.Min(l.az, l.bz)); maxZ = Math.Max(maxZ, Math.Max(l.az, l.bz));
        }
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        var k = global != null ? global.katamariPosition : U.Vector3.zero;
        var text = new System.Text.StringBuilder();
        text.Append($"[debug-collision] tick {ticks} received {received} since arming; last tick lines {lineCount} spheres {sphereCount} types {string.Join(",", types)}");
        if (lineCount > 0) text.Append($" bounds ({minX:F2},{minY:F2},{minZ:F2})..({maxX:F2},{maxY:F2},{maxZ:F2})");
        text.Append($" katamari ({k.x:F2},{k.y:F2},{k.z:F2}) diameter {(global != null ? global.katamariDiameterInt[0] : 0)} mm");
        for (int i = 0; i < Math.Min(sphereCount, 3); i++) text.Append($" sphere ({spheres[i].x:F2},{spheres[i].y:F2},{spheres[i].z:F2} r {spheres[i].r:F3})");
        for (int i = 0; i < Math.Min(lineCount, 2); i++) text.Append($" line ({lines[i].ax:F2},{lines[i].ay:F2},{lines[i].az:F2})-({lines[i].bx:F2},{lines[i].by:F2},{lines[i].bz:F2}) t{lines[i].type}");
        if (global?.listProp != null && lineCount > 0)
        {
            // The nearest prop to the first line's start, to check the coordinate space.
            float best = float.MaxValue; string name = null; U.Vector3 at = default;
            var p0 = new U.Vector3(lines[0].ax, lines[0].ay, lines[0].az);
            for (int i = 0; i < global.listProp.Length; i++)
            {
                var prop = global.listProp[i];
                if (prop == null || !global.activeProp[i]) continue;
                var position = prop.transform.position; float d = (position - p0).sqrMagnitude;
                if (d < best) { best = d; name = prop.name; at = position; }
            }
            if (name != null) text.Append($" nearest prop {name} ({at.x:F2},{at.y:F2},{at.z:F2}) at {Math.Sqrt(best):F2}");
        }
        text.Append($" | host boxes {hostBoxes}, sim katamari radius {SimulationNativeMethods.GetKatamariRadius(0):F3}");
        GD.Print(text.ToString());
        if (hiddenNear.Count > 0) GD.Print($"[debug-collision] hidden near the katamari (drawn grey): {string.Join(", ", hiddenNear)}");
    }

    // Host-drawn shapes. The retail simulation never calls its debug-draw
    // callbacks, so the host draws each nearby prop's collision bounds itself:
    // the type's slot-0 local bounds from the mission .mono data (the same
    // bytes the host hands to MonoInitStart), placed by the prop's current
    // simulation matrix, and the katamari sphere. Slot-1 subobject transforms
    // of articulated types are not applied (the union of the raw component
    // boxes is drawn instead).
    static byte[] boxSource;
    static Vector3[] boxMin = Array.Empty<Vector3>(), boxMax = Array.Empty<Vector3>();
    static sbyte[] boxState = Array.Empty<sbyte>(); // 0 unparsed, 1 box, -1 none
    static readonly int[] DummyCollisionTypes = { 137, 258, 499, 619, 631, 1438, 1448 };
    static readonly Color AttachedColor = new(.35f, 1f, .35f), CollectableColor = new(.2f, .85f, 1f),
        TooBigColor = new(1f, .25f, .2f), HiddenColor = new(.45f, .45f, .5f), KatamariColor = new(1f, .95f, .4f);
    const int MaxBoxes = 1500;
    static readonly List<string> hiddenNear = new();

    static bool TypeBox(byte[] data, int type, out Vector3 min, out Vector3 max)
    {
        min = max = default;
        if (!ReferenceEquals(data, boxSource))
        {
            boxSource = data;
            int types = data.Length >= 4 ? (int)Math.Max(0, ((long)BitConverter.ToUInt32(data, 0) - 9) / 11) : 0;
            boxMin = new Vector3[types]; boxMax = new Vector3[types]; boxState = new sbyte[types];
        }
        if ((uint)type >= (uint)boxState.Length) return false;
        if (boxState[type] == 0) boxState[type] = ParseBox(data, type, out boxMin[type], out boxMax[type]) ? (sbyte)1 : (sbyte)-1;
        min = boxMin[type]; max = boxMax[type];
        return boxState[type] == 1;
    }

    // `.mono`: type directory at +0x28, stride 0x2c, eleven file-relative uint32
    // slot offsets; a slot whose bytes start "NIL nil " is empty. Slot 0 is a
    // bounds block (count byte, block-relative item offsets at +4+4i; item min
    // xyz at +0, max at +0x10, centimetres). Dummy-collision types use their
    // slot-7 mesh bounds (min +8, max +0x14); type 309 adds 50.32 cm to max Y.
    static bool ParseBox(byte[] d, int type, out Vector3 min, out Vector3 max)
    {
        min = max = Vector3.Zero;
        int directory = 0x28 + type * 0x2c;
        if (directory + 0x2c > d.Length) return false;
        bool Valid(long offset, int size) => offset > 0 && offset + size <= d.Length && !(offset + 8 <= d.Length && d[offset] == 'N' && d[offset + 1] == 'I' && d[offset + 2] == 'L' && d[offset + 3] == ' ');
        Vector3 Read(long offset) => new(BitConverter.ToSingle(d, (int)offset), BitConverter.ToSingle(d, (int)offset + 4), BitConverter.ToSingle(d, (int)offset + 8));
        if (Array.IndexOf(DummyCollisionTypes, type) >= 0)
        {
            long mesh = BitConverter.ToUInt32(d, directory + 7 * 4);
            if (!Valid(mesh, 0x20)) return false;
            min = Read(mesh + 8) * .01f; max = Read(mesh + 0x14) * .01f;
            return true;
        }
        long block = BitConverter.ToUInt32(d, directory);
        if (!Valid(block, 4)) return false;
        int count = d[block];
        if (count == 0 || block + 4 + 4 * count > d.Length) return false;
        for (int i = 0; i < count; i++)
        {
            long item = block + BitConverter.ToUInt32(d, (int)(block + 4 + 4 * i));
            if (item + 0x1c > d.Length) return false;
            min = min.Min(Read(item)); max = max.Max(Read(item + 0x10));
        }
        if (type == 309) max.Y += 50.32f;
        min *= .01f; max *= .01f;
        return true;
    }

    static int AppendHostShapes(int v, ref Vector3 lo, ref Vector3 hi)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        var simulation = armed;
        hiddenNear.Clear();
        if (global == null || !simulation || global.listProp == null) return v;
        var k = global.katamariPosition;
        int diameterMm = global.katamariDiameterInt[0];
        float radius = diameterMm / 2000f;
        // Katamari sphere.
        uint katamariColor = KatamariColor.ToAbgr32();
        var center = MeshBridge.Vector(k);
        for (int axis = 0; axis < 3; axis++)
            for (int j = 0; j < CircleSegments; j++)
            {
                Put(ref v, center + CirclePoint(axis, Circle[j]) * radius, katamariColor, ref lo, ref hi);
                Put(ref v, center + CirclePoint(axis, Circle[j + 1]) * radius, katamariColor, ref lo, ref hi);
            }
        var data = global.monoData?[(int)global.playMission];
        if (data == null) return v;
        float range = Math.Max(2.5f, diameterMm / 1000f * 8f), range2 = range * range;
        uint attached = AttachedColor.ToAbgr32(), collectable = CollectableColor.ToAbgr32(), tooBig = TooBigColor.ToAbgr32(), hidden = HiddenColor.ToAbgr32();
        int boxes = 0;
        for (int i = 0; i < global.listProp.Length && boxes < MaxBoxes; i++)
        {
            var prop = global.listProp[i];
            if (prop is null || prop.monoControlIndex < 0) continue;
            simulation.GetPropMatrixFromSimulation(prop.monoControlIndex, out var m);
            var position = new U.Vector3(m.m30, m.m31, m.m32);
            if ((position - k).sqrMagnitude > range2) continue;
            if (!TypeBox(data, prop.u16MonoNameIdx, out var min, out var max)) continue;
            bool shown = global.activeProp[i] && prop && prop.gameObject.activeInHierarchy && prop.isDisp;
            uint color = !shown ? hidden : prop.mIsAttachedToKatamari ? attached : prop.s32KataCatchDiameter <= diameterMm ? collectable : tooBig;
            if (!shown && traceCounts && hiddenNear.Count < 12)
                hiddenNear.Add($"{prop.name}#{prop.monoControlIndex}({(!global.activeProp[i] ? "inactive slot" : !prop.gameObject.activeInHierarchy ? "inactive object" : "isDisp off")})");
            var rotation = MatrixHelper.ExtractRotationFromMatrix(m);
            for (int c = 0; c < 8; c++)
            {
                var local = new U.Vector3((c & 1) != 0 ? max.X : min.X, (c & 2) != 0 ? max.Y : min.Y, (c & 4) != 0 ? max.Z : min.Z);
                corners[c] = MeshBridge.Vector(position + rotation * local);
            }
            for (int e = 0; e < BoxEdges.Length; e += 2)
            {
                Put(ref v, corners[BoxEdges[e]], color, ref lo, ref hi);
                Put(ref v, corners[BoxEdges[e + 1]], color, ref lo, ref hi);
            }
            boxes++;
        }
        hostBoxes = boxes;
        return v;
    }
    static readonly Vector3[] corners = new Vector3[8];
    static readonly int[] BoxEdges = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };
    static int hostBoxes;

    // Rendering: one line-list surface with a fixed capacity, updated by region
    // from reused buffers. Unused vertices repeat the first vertex (degenerate).
    // Lines draw solid where visible and faint through occluding geometry.
    const int CircleSegments = 16;
    static readonly Vector2[] Circle = MakeCircle();
    static readonly Color[] Palette =
    {
        new(1f, .2f, .2f), new(.2f, 1f, .2f), new(.3f, .5f, 1f), new(1f, 1f, .2f),
        new(1f, .3f, 1f), new(.2f, 1f, 1f), new(1f, .6f, .1f), new(1f, 1f, 1f),
    };
    static readonly Color SphereColor = new(1f, .6f, .1f);
    static Rid instance, mesh;
    static StandardMaterial3D material, throughMaterial;
    static int capacity, published;
    static Vector3[] positions = new Vector3[8192];
    static uint[] colors = new uint[8192];
    static uint layer;
    static bool visible;

    static Vector2[] MakeCircle()
    {
        var circle = new Vector2[CircleSegments + 1];
        for (int i = 0; i <= CircleSegments; i++) { float a = Mathf.Tau * i / CircleSegments; circle[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)); }
        return circle;
    }

    /// Whether the renderer needs to call Flush this frame.
    public static bool Visible => Active || visible;

    /// Called from NativeRenderHost.Flush with the game camera's layer bit.
    internal static void Flush(Rid scenario, uint cameraMask)
    {
        if (armed is not null && !armed) { armed = null; lineCount = sphereCount = 0; dirty = true; }
        bool show = Active && cameraMask != 0 && armed is not null;
        if (!instance.IsValid)
        {
            if (!show) return;
            instance = RS.InstanceCreate(); RS.InstanceSetScenario(instance, scenario);
            RS.InstanceGeometrySetCastShadowsSetting(instance, RS.ShadowCastingSetting.Off);
            throughMaterial = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true,
                NoDepthTest = true,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1, 1, 1, .3f),
                RenderPriority = (int)Material.RenderPriorityMax,
            };
            material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true,
                NextPass = throughMaterial,
            };
            RS.InstanceGeometrySetMaterialOverride(instance, material.GetRid());
        }
        if (visible != show) { RS.InstanceSetVisible(instance, show); visible = show; }
        if (!show) return;
        if (layer != cameraMask) { RS.InstanceSetLayerMask(instance, cameraMask); layer = cameraMask; }
        if (!dirty) return;
        dirty = false;
        var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); var max = -min;
        int v = 0;
        for (int i = 0; i < lineCount; i++)
        {
            ref var l = ref lines[i];
            uint color = Palette[(l.type % Palette.Length + Palette.Length) % Palette.Length].ToAbgr32();
            Put(ref v, new Vector3(l.ax, l.ay, -l.az), color, ref min, ref max);
            Put(ref v, new Vector3(l.bx, l.by, -l.bz), color, ref min, ref max);
        }
        uint sphereColor = SphereColor.ToAbgr32();
        for (int i = 0; i < sphereCount; i++)
        {
            ref var s = ref spheres[i];
            var center = new Vector3(s.x, s.y, -s.z);
            for (int axis = 0; axis < 3; axis++)
                for (int j = 0; j < CircleSegments; j++)
                {
                    Put(ref v, center + CirclePoint(axis, Circle[j]) * s.r, sphereColor, ref min, ref max);
                    Put(ref v, center + CirclePoint(axis, Circle[j + 1]) * s.r, sphereColor, ref min, ref max);
                }
        }
        v = AppendHostShapes(v, ref min, ref max);
        if (v == 0) { Put(ref v, Vector3.Zero, 0, ref min, ref max); Put(ref v, Vector3.Zero, 0, ref min, ref max); }
        if (v > capacity) Grow(v);
        // Collapse the tail the previous update used onto the first vertex.
        for (int i = v; i < published; i++) { positions[i] = positions[0]; colors[i] = colors[0]; }
        int extent = Math.Max(v, published);
        RS.MeshSurfaceUpdateVertexRegion(mesh, 0, 0, MemoryMarshal.AsBytes(positions.AsSpan(0, extent)));
        RS.MeshSurfaceUpdateAttributeRegion(mesh, 0, 0, MemoryMarshal.AsBytes(colors.AsSpan(0, extent)));
        published = v;
        RS.InstanceSetCustomAabb(instance, new Aabb(min, max - min));
    }

    internal static void Dispose()
    {
        if (instance.IsValid) RS.FreeRid(instance);
        if (mesh.IsValid) RS.FreeRid(mesh);
        material?.Dispose(); throughMaterial?.Dispose();
        instance = mesh = default; material = throughMaterial = null; capacity = published = 0; layer = 0; visible = false;
    }

    static Vector3 CirclePoint(int axis, Vector2 p) => axis switch
    {
        0 => new Vector3(0, p.X, p.Y),
        1 => new Vector3(p.X, 0, p.Y),
        _ => new Vector3(p.X, p.Y, 0),
    };

    static void Put(ref int v, Vector3 position, uint color, ref Vector3 min, ref Vector3 max)
    {
        if (v == positions.Length) { Array.Resize(ref positions, v * 2); Array.Resize(ref colors, v * 2); }
        positions[v] = position; colors[v] = color; v++;
        min = min.Min(position); max = max.Max(position);
    }

    static void Grow(int needed)
    {
        capacity = Math.Max(8192, (int)BitOperations.RoundUpToPowerOf2((uint)needed));
        if (positions.Length < capacity) { Array.Resize(ref positions, capacity); Array.Resize(ref colors, capacity); }
        // The new surface starts as zeros at the origin; the first update collapses all of it.
        published = capacity;
        var format = RS.ArrayFormat.FormatVertex | RS.ArrayFormat.FormatColor;
        int vertexStride = (int)RS.MeshSurfaceGetFormatVertexStride(format, capacity);
        int attributeStride = (int)RS.MeshSurfaceGetFormatAttributeStride(format, capacity);
        if (vertexStride != 12 || attributeStride != 4)
            throw new InvalidOperationException($"collision view expects 12-byte positions and 4-byte colors, got {vertexStride}/{attributeStride}");
        if (mesh.IsValid) RS.MeshClear(mesh); else { mesh = RS.MeshCreate(); RS.InstanceSetBase(instance, mesh); }
        var arrays = EngineValues.SurfaceArrays(); using var own = arrays.Own();
        arrays.Put(Mesh.ArrayType.Vertex, new Vector3[capacity]);
        arrays.Put(Mesh.ArrayType.Color, new Color[capacity]);
        RS.MeshAddSurfaceFromArrays(mesh, RS.PrimitiveType.Lines, arrays);
        GD.Print($"[debug-collision] line buffer {capacity} vertices");
    }
}
