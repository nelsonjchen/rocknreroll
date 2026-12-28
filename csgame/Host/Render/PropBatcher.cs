// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Identical collectable props still in their placed pose are drawn as one
/// MultiMesh per mesh, materials, layer, scenario and area cell, instead of one
/// draw each. A prop joins once its draw has settled (DrawSchedule) and stayed
/// unchanged for a second; it leaves for its own draw at once when anything it
/// reads changes (its renderer, materials, block, layer, visibility, the shared
/// publication state: RendererBridge.Wake), when its transform changes (moved,
/// knocked, collected, attached), when it is hidden or destroyed, and when the
/// size cull would end it at the world camera's distance. Only opaque
/// materials batch (blended draws keep their depth order); skinned, sprite and
/// property-block renderers never batch. A batch of fewer than two props draws
/// them individually. `--no-prop-batching` (debug/test) turns it off;
/// `--verify-prop-batching` checks every batched prop each frame and logs any
/// that should have left.
static class PropBatcher
{
    // Opt-in measurement: `--prop-batching` (opaque props only) or
    // `--prop-batching=blended` (blended props too, which can reorder their
    // depth-sorted drawing and so change pixels: not done by default).
    static readonly bool batchBlended = Array.IndexOf(LaunchArgs.Get(), "--prop-batching=blended") >= 0;
    public static readonly bool Enabled = (Array.IndexOf(LaunchArgs.Get(), "--prop-batching") >= 0 || batchBlended) && Array.IndexOf(LaunchArgs.Get(), "--no-prop-batching") < 0;
    public static readonly bool Verify = Array.IndexOf(LaunchArgs.Get(), "--verify-prop-batching") >= 0;
    const int SettleFrames = 60, MaxSurfaces = 1;
    const float CellSize = 32f;

    // Mesh: identical mesh content (MeshIdentity); Material: the published state
    // (or the material itself when this bridge did not publish it).
    internal readonly record struct Key(int Mesh, object Material, uint Layer, Rid Scenario, int X, int Y, int Z);
    internal sealed class Batch
    {
        public Key Key; public Rid MultiMesh, Instance; public readonly List<RendererBridge> Members = new();
        // The first member's mesh and a fixed copy of its material: members' own
        // materials change on their own, and leave the batch when they do.
        public Godot.Mesh Mesh; public Godot.Material Material;
        public float[] Buffer = Array.Empty<float>(); public int Allocated; public bool Dirty, Drawing;
    }
    static readonly Dictionary<Key, Batch> batches = new();
    static readonly List<Batch> dirty = new();
    static readonly Queue<RendererBridge> candidates = new();
    static readonly HashSet<RendererBridge> queued = new();
    /// Props drawn through batches, and batches drawing, after the last Update.
    public static int BatchedProps, DrawingBatches;

    /// A draw settled: consider it after it has stayed so for a while.
    public static void Settled(RendererBridge draw, U.Transform transform)
    {
        if (!Enabled || draw.Batch != null || !draw.Plain || draw.Prop == null) return;
        draw.SettledFrame = (int)Engine.GetProcessFrames(); draw.SettledVersion = transform.version;
        if (queued.Add(draw)) candidates.Enqueue(draw);
    }

    public static void Leave(RendererBridge draw)
    {
        var batch = draw.Batch;
        if (batch == null) return;
        int slot = draw.BatchSlot, last = batch.Members.Count - 1;
        var moved = batch.Members[last];
        batch.Members[slot] = moved; moved.BatchSlot = slot;
        batch.Members.RemoveAt(last);
        draw.Batch = null; draw.SettledFrame = -1;
        draw.ShowOwn(true);
        MarkDirty(batch);
    }

    static void MarkDirty(Batch batch) { if (!batch.Dirty) { batch.Dirty = true; dirty.Add(batch); } }

    static readonly Dictionary<string,int> rejects = new();
    static void Reject(string why) { if (Verify) rejects[why] = rejects.TryGetValue(why, out var n) ? n + 1 : 1; }
    static bool Eligible(RendererBridge draw, U.Transform transform, out Key key, U.Vector3 eye)
    {
        key = default;
        if (Verify)
        {
            if (draw.Disposed) Reject("disposed"); else if (!draw.Quiet) Reject("not quiet"); else if (!draw.Shown) Reject("hidden"); else if (draw.PublishedMesh == null) Reject("no mesh");
            else if (!draw.Prop || draw.Prop.mIsAttachedToKatamari) Reject("attached"); else if (transform.version != draw.SettledVersion) Reject("moved");
            else if (draw.PublishedMaterialRids.Length == 0 || draw.PublishedMaterialRids.Length > MaxSurfaces) Reject("surfaces");
            else foreach (var m in draw.PublishedResources) if (m == null || MaterialBridge.Blended(m)) { Reject("blended"); break; }
        }
        if (draw.Disposed || !draw.Quiet || !draw.Shown || !draw.Plain || draw.PublishedMesh == null || draw.Prop == null) return false;
        var prop = draw.Prop;
        if (!prop || prop.mIsAttachedToKatamari || transform.version != draw.SettledVersion) return false;
        if (SeeThrough.Enabled) return false;
        var rids = draw.PublishedMaterialRids;
        int surfaces = rids.Length;
        if (surfaces == 0 || surfaces > MaxSurfaces) return false;
        foreach (var material in draw.PublishedResources) if (material == null || !batchBlended && MaterialBridge.Blended(material)) return false;
        var position = transform.position;
        if (!WithinCull(draw, position, eye, .9f)) return false;
        int meshId = MeshIdentity.Id(draw.PublishedMesh);
        if (meshId < 0) return false;
        var shader = draw.Source.sharedMaterial?.shader?.name;
        if (shader == null || MaterialBridge.IsStandard(shader) || shader == "CustomStandardEmission") return false;
        var first = draw.PublishedResources[0];
        key = new Key(meshId, MaterialBridge.PublishedState(first) ?? rids[0], draw.PublishedLayer, draw.Scenario,
            (int)MathF.Floor(position.x / CellSize), (int)MathF.Floor(position.y / CellSize), (int)MathF.Floor(position.z / CellSize));
        return true;
    }

    // Within the fraction of its size-cull range from the world camera (always, without the cull).
    static bool WithinCull(RendererBridge draw, U.Vector3 position, U.Vector3 eye, float fraction)
    {
        float end = draw.CullEnd;
        if (!SizeCull.Enabled || end <= 0) return true;
        return (position - eye).sqrMagnitude < end * end * fraction * fraction;
    }

    /// Once per frame, after transforms are published.
    public static void Update(Func<int, Rid> route)
    {
        if (!Enabled) return;
        // The size cull measures from the world camera (both eyes sit within centimetres of it).
        var camera = SingletonMonoBehaviour<GlobalWork>.Instance?.camGame is { Length: > 0 } cams && cams[0] ? cams[0] : null;
        var eye = camera ? camera.transform.position : U.Vector3.zero;
        int frame = (int)Engine.GetProcessFrames();
        // Joins: candidates that stayed settled long enough.
        int count = candidates.Count;
        for (int i = 0; i < count; i++)
        {
            var draw = candidates.Peek();
            if (draw.SettledFrame >= 0 && frame - draw.SettledFrame < SettleFrames && !draw.Disposed && draw.Quiet) break;
            candidates.Dequeue(); queued.Remove(draw);
            if (draw.Batch != null || draw.SettledFrame < 0) continue;
            var transform = draw.Source.transform;
            if (!Eligible(draw, transform, out var key, eye))
            {
                // Settled but out of the cull range: look again later.
                if (!draw.Disposed && draw.Quiet && draw.SettledFrame >= 0 && transform.version == draw.SettledVersion) { draw.SettledFrame = frame; if (queued.Add(draw)) candidates.Enqueue(draw); }
                continue;
            }
            if (!batches.TryGetValue(key, out var batch)) batches[key] = batch = Create(key, draw);
            draw.Batch = batch; draw.BatchSlot = batch.Members.Count; draw.BatchedVersion = transform.version;
            draw.BatchedTransform = MeshBridge.Transform(transform.localToWorldMatrix);
            batch.Members.Add(draw);
            MarkDirty(batch);
        }
        // Size-cull range: members near their range's end draw themselves.
        if (SizeCull.Enabled)
            foreach (var batch in batches.Values)
                for (int i = batch.Members.Count - 1; i >= 0; i--)
                {
                    var draw = batch.Members[i];
                    if (!WithinCull(draw, draw.Source.transform.position, eye, .95f)) { Leave(draw); Settled(draw, draw.Source.transform); }
                }
        if (Verify) VerifyMembers(frame);
        if (Verify && frame % 600 == 0 && rejects.Count > 0) { GD.Print($"[prop-batch] rejects: {string.Join(", ", rejects)}"); rejects.Clear(); }
        if (Verify && frame % 600 == 300) Potential();
        foreach (var batch in dirty) Rebuild(batch);
        dirty.Clear();
        int props = 0, drawing = 0;
        foreach (var batch in batches.Values) if (batch.Drawing) { props += batch.Members.Count; drawing++; }
        BatchedProps = props; DrawingBatches = drawing;
    }

    static Batch Create(Key key, RendererBridge first)
    {
        var batch = new Batch { Key = key, MultiMesh = RS.MultimeshCreate(), Instance = RS.InstanceCreate(),
            Mesh = first.PublishedMesh.godotMesh, Material = (Godot.Material)first.PublishedResources[0].Duplicate() };
        RS.MultimeshSetMesh(batch.MultiMesh, batch.Mesh.GetRid());
        RS.InstanceSetBase(batch.Instance, batch.MultiMesh);
        RS.InstanceSetScenario(batch.Instance, key.Scenario);
        RS.InstanceSetLayerMask(batch.Instance, key.Layer);
        // A MultiMesh instance takes no per-surface overrides; batches are single-surface.
        RS.InstanceGeometrySetMaterialOverride(batch.Instance, batch.Material.GetRid());
        RS.InstanceSetVisible(batch.Instance, false);
        return batch;
    }

    static void Rebuild(Batch batch)
    {
        batch.Dirty = false;
        int n = batch.Members.Count;
        bool drawing = n >= 2;
        foreach (var member in batch.Members) member.ShowOwn(!drawing);
        if (!drawing)
        {
            if (batch.Drawing) { RS.InstanceSetVisible(batch.Instance, false); batch.Drawing = false; }
            if (n == 0)
            {
                batches.Remove(batch.Key);
                RS.FreeRid(batch.Instance); RS.FreeRid(batch.MultiMesh);
            }
            return;
        }
        if (batch.Allocated != n)
        {
            RS.MultimeshAllocateData(batch.MultiMesh, n, RS.MultimeshTransformFormat.Transform3D);
            batch.Allocated = n;
            batch.Buffer = new float[n * 12];
        }
        var buffer = batch.Buffer;
        for (int i = 0; i < n; i++)
        {
            var t = batch.Members[i].BatchedTransform;
            int o = i * 12;
            buffer[o] = t.Basis.X.X; buffer[o + 1] = t.Basis.Y.X; buffer[o + 2] = t.Basis.Z.X; buffer[o + 3] = t.Origin.X;
            buffer[o + 4] = t.Basis.X.Y; buffer[o + 5] = t.Basis.Y.Y; buffer[o + 6] = t.Basis.Z.Y; buffer[o + 7] = t.Origin.Y;
            buffer[o + 8] = t.Basis.X.Z; buffer[o + 9] = t.Basis.Y.Z; buffer[o + 10] = t.Basis.Z.Z; buffer[o + 11] = t.Origin.Z;
        }
        RS.MultimeshSetBuffer(batch.MultiMesh, buffer);
        if (!batch.Drawing) { RS.InstanceSetVisible(batch.Instance, true); batch.Drawing = true; }
    }

    // Debug: how many settled, unattached props share a mesh with others, by
    // material object and by published material state (ignoring cells).
    internal static Func<IEnumerable<RendererBridge>> AllDraws;
    static void Potential()
    {
        if (AllDraws == null) return;
        var byRid = new Dictionary<(Rid, Rid), int>(); var byState = new Dictionary<(Rid, object), int>(); var byName = new Dictionary<string, int>(); int props = 0;
        foreach (var draw in AllDraws())
        {
            if (draw.Disposed || !draw.Quiet || !draw.Shown || draw.PublishedMesh?.godotMesh == null || draw.Prop == null || !draw.Prop || draw.Prop.mIsAttachedToKatamari || draw.PublishedMaterialRids.Length != 1) continue;
            props++;
            var mesh = draw.PublishedMesh.godotMesh.GetRid();
            var k1 = (mesh, draw.PublishedMaterialRids[0]); byRid[k1] = byRid.TryGetValue(k1, out var a) ? a + 1 : 1;
            var k2 = (mesh, MaterialBridge.PublishedState(draw.PublishedResources[0]) ?? (object)draw.PublishedMaterialRids[0]); byState[k2] = byState.TryGetValue(k2, out var b) ? b + 1 : 1;
            var gm = draw.PublishedMesh.godotMesh;
            var k3 = draw.PublishedMesh.name + "|" + gm.GetAabb().ToString() + "|" + (gm is ArrayMesh am && am.GetSurfaceCount() > 0 ? am.SurfaceGetArrayLen(0) : -1) + "|" + (MaterialBridge.PublishedState(draw.PublishedResources[0])?.ToString() ?? draw.PublishedMaterialRids[0].ToString()); byName[k3] = byName.TryGetValue(k3, out var c) ? c + 1 : 1;
        }
        int Saved(Dictionary<(Rid, Rid), int> d) { int s = 0; foreach (var n in d.Values) if (n >= 2) s += n - 1; return s; }
        int SavedN(Dictionary<string, int> d) { int s = 0; foreach (var n in d.Values) if (n >= 2) s += n - 1; return s; }
        int Saved2(Dictionary<(Rid, object), int> d) { int s = 0; foreach (var n in d.Values) if (n >= 2) s += n - 1; return s; }
        if (Verify) { var top = new List<KeyValuePair<string,int>>(byName); top.Sort((x, y) => y.Value.CompareTo(x.Value)); for (int i = 0; i < Math.Min(5, top.Count); i++) GD.Print($"[prop-batch]   group {top[i].Value} x {top[i].Key.Substring(0, Math.Min(90, top[i].Key.Length))}"); }
        GD.Print($"[prop-batch] potential: {props} settled single-surface props; same mesh+material object: {byRid.Count} groups, {Saved(byRid)} draws saved; same mesh+material state: {byState.Count} groups, {Saved2(byState)} draws saved; same mesh name+material state: {byName.Count} groups, {SavedN(byName)} draws saved");
    }
    /// Debug (BatchOrbitProbe): groups of batched props whose bounding spheres
    /// overlap, as (centre, radius, count, mesh name), largest first.
    internal static List<(U.Vector3 Center, float Radius, int Count, string Name)> OverlapGroups()
    {
        var result = new List<(U.Vector3, float, int, string)>();
        foreach (var batch in batches.Values)
        {
            if (!batch.Drawing) continue;
            var members = batch.Members;
            var positions = new List<(U.Vector3 P, float R)>();
            foreach (var m in members)
            {
                var t = m.Source.transform; var s = t.lossyScale;
                positions.Add((t.position, m.PublishedMesh.bounds.extents.magnitude * Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)))));
            }
            var used = new bool[positions.Count];
            for (int i = 0; i < positions.Count; i++)
            {
                if (used[i]) continue;
                var cluster = new List<int> { i }; used[i] = true;
                for (int c = 0; c < cluster.Count; c++)
                    for (int j = 0; j < positions.Count; j++)
                        if (!used[j] && (positions[cluster[c]].P - positions[j].P).magnitude < positions[cluster[c]].R + positions[j].R) { used[j] = true; cluster.Add(j); }
                if (cluster.Count < 2) continue;
                var center = U.Vector3.zero; foreach (var k in cluster) center += positions[k].P; center /= cluster.Count;
                float radius = 0; foreach (var k in cluster) radius = Math.Max(radius, (positions[k].P - center).magnitude + positions[k].R);
                result.Add((center, radius, cluster.Count, members[0].PublishedMesh.name));
            }
        }
        result.Sort((x, y) => y.Item3.CompareTo(x.Item3));
        return result;
    }
    static void VerifyMembers(int frame)
    {
        foreach (var batch in batches.Values)
            for (int i = batch.Members.Count - 1; i >= 0; i--)
            {
                var draw = batch.Members[i];
                var t = draw.Source.transform;
                string why = draw.Disposed ? "disposed" : !draw.Quiet ? "not settled" : !draw.Shown ? "hidden"
                    : t.version != draw.BatchedVersion ? "moved" : draw.Prop == null || !draw.Prop || draw.Prop.mIsAttachedToKatamari ? "attached"
                    : !draw.Source.enabled || !draw.Source.gameObject.activeInHierarchy ? "inactive"
                    : draw.Scenario != batch.Key.Scenario || draw.PublishedLayer != batch.Key.Layer ? "layer or scenario"
                    : draw.PublishedResources.Length == 0 || !Equals(MaterialBridge.PublishedState(draw.PublishedResources[0]) ?? draw.PublishedMaterialRids[0], batch.Key.Material) ? "material" : null;
                if (why == null) continue;
                GD.Print($"[prop-batch] MISSED {draw.Source.name}: {why} frame {frame}");
                Leave(draw);
            }
    }
}

/// Identical mesh content shared by different mesh objects (each placed prop
/// carries its own copy). Meshes with the same name, bounds and vertex count
/// are compared array by array once; equal ones get the same id.
static class MeshIdentity
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<U.Mesh, System.Runtime.CompilerServices.StrongBox<int>> ids = new();
    static readonly Dictionary<(string, Aabb, int), List<(Godot.Collections.Array Arrays, int Id)>> groups = new();
    static int next;
    public static int Id(U.Mesh mesh)
    {
        if (ids.TryGetValue(mesh, out var known)) return known.Value;
        int id = -1;
        if (mesh.godotMesh is ArrayMesh godot && godot.GetSurfaceCount() == 1 && godot.GetBlendShapeCount() == 0)
        {
            var arrays = godot.SurfaceGetArrays(0);
            var key = (mesh.name ?? "", godot.GetAabb(), godot.SurfaceGetArrayLen(0));
            if (!groups.TryGetValue(key, out var reps)) groups[key] = reps = new();
            foreach (var rep in reps) if (Same(rep.Arrays, arrays)) { id = rep.Id; break; }
            if (id < 0) { id = next++; reps.Add((arrays, id)); } else arrays.Own().Dispose(); // not left to the finalizer: EngineValues
        }
        ids.AddOrUpdate(mesh, new System.Runtime.CompilerServices.StrongBox<int>(id));
        return id;
    }
    static bool Same(Godot.Collections.Array a, Godot.Collections.Array b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            Variant x = a[i], y = b[i];
            using var ownX = x.Own();
            using var ownY = y.Own();
            if (x.VariantType != y.VariantType) return false;
            bool same = x.VariantType switch
            {
                Variant.Type.Nil => true,
                Variant.Type.PackedVector3Array => x.AsVector3Array().AsSpan().SequenceEqual(y.AsVector3Array()),
                Variant.Type.PackedVector2Array => x.AsVector2Array().AsSpan().SequenceEqual(y.AsVector2Array()),
                Variant.Type.PackedColorArray => x.AsColorArray().AsSpan().SequenceEqual(y.AsColorArray()),
                Variant.Type.PackedFloat32Array => x.AsFloat32Array().AsSpan().SequenceEqual(y.AsFloat32Array()),
                Variant.Type.PackedInt32Array => x.AsInt32Array().AsSpan().SequenceEqual(y.AsInt32Array()),
                Variant.Type.PackedByteArray => x.AsByteArray().AsSpan().SequenceEqual(y.AsByteArray()),
                _ => false,
            };
            if (!same) return false;
        }
        return true;
    }
}
