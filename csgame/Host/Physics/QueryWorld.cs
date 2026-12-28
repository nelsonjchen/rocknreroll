using System;
using System.Collections.Generic;
using UnityEngine;
using Physics = UnityEngine.Physics;
using NativeCore = KatamariReroll.Host.NativeCore;

namespace KatamariReroll.HostPhysics;

/// Collision queries in Unity space with PhysX's observable rules: one
/// closest hit per collider, mesh triangles single-sided unless
/// queriesHitBackfaces, the triangle's face normal, and no hit when the ray
/// starts inside a primitive. Rays move into each collider's local space,
/// so scaled and moving colliders need no rebuilds.
///
/// Pragmatic choice, labelled: when more hits exist than the result array
/// holds, the nearest ones are returned in ascending distance (PhysX's
/// order is unspecified).
public sealed partial class QueryWorld : IPhysicsBackend, IPhysicsStepBackend
{
    readonly List<RaycastHit> scratch = new();
    sealed unsafe class CandidateBuffer
    {
        internal List<Collider> Members = new();
        internal bool Ready;
        // Ray broad phase over typed arrays parallel to Members (same order):
        // each candidate's transform, the transform and shape versions its
        // cached world bounds were made from, and the bounds themselves.
        internal Transform[] Transforms = Array.Empty<Transform>();
        internal int[] TransformVersions = Array.Empty<int>(), ShapeVersions = Array.Empty<int>();
        internal Vector3[] Min = Array.Empty<Vector3>(), Max = Array.Empty<Vector3>();
        internal bool[] Bounded = Array.Empty<bool>();
        internal bool BoundsReady;
        // Native ray kernel (NativeCore): one typed row per member, in unmanaged
        // memory, written whenever Refresh runs. The epochs are the transform and
        // shape epochs the rows were last validated at; while both hold, no
        // member's version moved and the per-ray version checks can be skipped.
        internal NativeCore.Row* Rows;
        int rowCapacity;
        internal NativeCore.Event[] Events = Array.Empty<NativeCore.Event>();
        /// Each member transform's watch id (Transform.QueryWatch), or -1 when it is null.
        int[] WatchIds = Array.Empty<int>();
        internal int TransformEpoch, ShapeEpoch;
        /// The registry generation and change-log position Members reflects.
        internal int Generation, Synced;
        internal void Reset()
        {
            Members.Clear(); Ready = false; BoundsReady = false; Array.Clear(Transforms);
        }
        // Merge targets, swapped with the arrays above (same capacity as them).
        List<Collider> spareMembers = new();
        Transform[] spareTransforms = Array.Empty<Transform>();
        int[] spareTransformVersions = Array.Empty<int>(), spareShapeVersions = Array.Empty<int>(), spareWatchIds = Array.Empty<int>();
        Vector3[] spareMin = Array.Empty<Vector3>(), spareMax = Array.Empty<Vector3>();
        bool[] spareBounded = Array.Empty<bool>();
        NativeCore.Row* spareRows;
        /// Applies logged membership changes without a rebuild: members marked
        /// with `stamp` (logged since the last sync) leave, `inserts` (logged,
        /// still members, in this mask; ascending registry slot) are filed at
        /// their slot. The result is the rebuild's list in the rebuild's order;
        /// kept members keep their rows, inserted ones are refreshed as
        /// PrepareBounds would.
        internal void Merge(int stamp, List<Collider> inserts)
        {
            var src = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Members);
            int oldCount = src.Length, insertCount = inserts.Count;
            bool bounds = BoundsReady;
            if (bounds) EnsureSpare(oldCount + insertCount);
            var dst = spareMembers; dst.Clear();
            int i = 0, j = 0, n = 0;
            while (true)
            {
                while (i < oldCount && src[i].queryStamp == stamp) i++;
                bool haveOld = i < oldCount, haveNew = j < insertCount;
                if (!haveOld && !haveNew) break;
                if (haveOld && (!haveNew || src[i].activeSlot1 < inserts[j].activeSlot1))
                {
                    dst.Add(src[i]);
                    if (bounds)
                    {
                        spareTransforms[n] = Transforms[i]; spareTransformVersions[n] = TransformVersions[i]; spareShapeVersions[n] = ShapeVersions[i];
                        spareMin[n] = Min[i]; spareMax[n] = Max[i]; spareBounded[n] = Bounded[i];
                        if (Rows != null) { spareRows[n] = Rows[i]; spareWatchIds[n] = WatchIds[i]; }
                    }
                    i++;
                }
                else
                {
                    dst.Add(inserts[j++]); // Its row is written after the swap, below.
                }
                n++;
            }
            (Members, spareMembers) = (dst, Members);
            spareMembers.Clear();
            if (!bounds) return;
            (Transforms, spareTransforms) = (spareTransforms, Transforms);
            (TransformVersions, spareTransformVersions) = (spareTransformVersions, TransformVersions);
            (ShapeVersions, spareShapeVersions) = (spareShapeVersions, ShapeVersions);
            (Min, spareMin) = (spareMin, Min); (Max, spareMax) = (spareMax, Max);
            (Bounded, spareBounded) = (spareBounded, Bounded);
            if (Rows != null) { var rows = Rows; Rows = spareRows; spareRows = rows; (WatchIds, spareWatchIds) = (spareWatchIds, WatchIds); }
            // Release references the old arrays held beyond the new count.
            Array.Clear(spareTransforms, 0, Math.Min(spareTransforms.Length, oldCount));
            var members = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Members);
            for (int k = 0, m = 0; k < n && m < insertCount; k++)
            {
                if (!ReferenceEquals(members[k], inserts[m])) continue;
                m++;
                Transforms[k] = members[k].transform;
                if (Rows != null) WatchIds[k] = Transforms[k] == null ? -1 : Transforms[k].QueryWatch();
                Refresh(k);
            }
        }
        void EnsureSpare(int count)
        {
            if (Transforms.Length < count)
            {
                int size = Math.Max(count, Transforms.Length * 2);
                Array.Resize(ref Transforms, size); Array.Resize(ref TransformVersions, size); Array.Resize(ref ShapeVersions, size);
                Array.Resize(ref Min, size); Array.Resize(ref Max, size); Array.Resize(ref Bounded, size);
            }
            // As PrepareBounds: native rows whenever the core is loaded (an empty
            // set prepared none), keeping the existing rows.
            if (NativeCore.Enabled && rowCapacity < Transforms.Length)
            {
                var grown = (NativeCore.Row*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)(Transforms.Length * sizeof(NativeCore.Row)), 16);
                if (Rows != null)
                {
                    Buffer.MemoryCopy(Rows, grown, (long)Transforms.Length * sizeof(NativeCore.Row), (long)Members.Count * sizeof(NativeCore.Row));
                    System.Runtime.InteropServices.NativeMemory.AlignedFree(Rows);
                }
                Rows = grown; rowCapacity = Transforms.Length;
                Events = new NativeCore.Event[rowCapacity];
                Array.Resize(ref WatchIds, rowCapacity);
            }
            int size2 = Transforms.Length;
            if (spareTransforms.Length != size2 || (Rows != null && spareRows == null))
            {
                spareTransforms = new Transform[size2]; spareTransformVersions = new int[size2]; spareShapeVersions = new int[size2];
                spareMin = new Vector3[size2]; spareMax = new Vector3[size2]; spareBounded = new bool[size2];
                spareWatchIds = new int[size2];
                if (spareRows != null) System.Runtime.InteropServices.NativeMemory.AlignedFree(spareRows);
                spareRows = Rows != null ? (NativeCore.Row*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)(size2 * sizeof(NativeCore.Row)), 16) : null;
            }
        }
        internal void PrepareBounds()
        {
            int count = Members.Count;
            if (Transforms.Length < count)
            {
                int size = Math.Max(count, Transforms.Length * 2);
                Transforms = new Transform[size]; TransformVersions = new int[size]; ShapeVersions = new int[size];
                Min = new Vector3[size]; Max = new Vector3[size]; Bounded = new bool[size];
            }
            if (NativeCore.Enabled && rowCapacity < Transforms.Length)
            {
                if (Rows != null) System.Runtime.InteropServices.NativeMemory.AlignedFree(Rows);
                rowCapacity = Transforms.Length;
                Rows = (NativeCore.Row*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)(rowCapacity * sizeof(NativeCore.Row)), 16);
                Events = new NativeCore.Event[rowCapacity];
                WatchIds = new int[rowCapacity];
            }
            TransformEpoch = Transform.versionEpoch; ShapeEpoch = Collider.shapeEpoch;
            if (UnityEngine.FrameProfile.Enabled) { PrepareProfiled(count); BoundsReady = true; return; }
            for (int i = 0; i < count; i++)
            {
                Transforms[i] = Members[i].transform;
                if (Rows != null) WatchIds[i] = Transforms[i] == null ? -1 : Transforms[i].QueryWatch();
                Refresh(i);
            }
            BoundsReady = true;
        }
        /// `--profile-frames`: PrepareBounds with its parts timed (physics.prepare.watch: the
        /// transform and its watch id; .bounds: world bounds; .row: the native row, with the
        /// world-to-local matrix and mesh tree). `--trace-hitches` logs a prepare over 2 ms
        /// with its member counts. The same work in the same order as the loop above.
        void PrepareProfiled(int count)
        {
            long watch = 0, bounds = 0, rows = 0, start = System.Diagnostics.Stopwatch.GetTimestamp();
            profilingPrepare = true; prepareMatrixTicks = 0; prepareRebuilds = 0;
            int meshes = 0, built = TreesBuiltByRays + TreesWaitedByRays;
            for (int i = 0; i < count; i++)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Transforms[i] = Members[i].transform;
                if (Rows != null) WatchIds[i] = Transforms[i] == null ? -1 : Transforms[i].QueryWatch();
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                var c = Members[i];
                TransformVersions[i] = Transforms[i]?.version ?? 0; ShapeVersions[i] = c.shapeVersion;
                Bounded[i] = Transforms[i] != null && WorldBounds(c, out Min[i], out Max[i]);
                long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (Rows != null) WriteRow(i);
                long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
                watch += t1 - t0; bounds += t2 - t1; rows += t3 - t2;
                if (c is MeshCollider) meshes++;
            }
            profilingPrepare = false;
            long now = UnityEngine.FrameProfile.Now;
            UnityEngine.FrameProfile.Section("physics.prepare.watch", now - watch);
            UnityEngine.FrameProfile.Section("physics.prepare.bounds", now - bounds);
            UnityEngine.FrameProfile.Section("physics.prepare.row", now - rows);
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (TraceBuilds && ms > 2)
                Godot.GD.Print($"[hitch] physics.prepare {ms:0.0} ms: {count} members ({meshes} mesh colliders), watch {Ms(watch):0.0} bounds {Ms(bounds):0.0} (rebuilt {prepareRebuilds}, world matrices {Ms(prepareMatrixTicks):0.0}) row {Ms(rows):0.0} ms, trees built or waited in it {TreesBuiltByRays + TreesWaitedByRays - built} frame {Godot.Engine.GetProcessFrames()}");
        }
        static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        internal void Refresh(int i)
        {
            var c = Members[i];
            TransformVersions[i] = Transforms[i]?.version ?? 0; ShapeVersions[i] = c.shapeVersion;
            Bounded[i] = Transforms[i] != null && WorldBounds(c, out Min[i], out Max[i]);
            if (Rows != null) WriteRow(i);
        }
        /// The row for member i, as CastArrays would treat it: mesh colliders
        /// without triangles never hit; unbounded members skip the slab; bounded
        /// meshes run natively with the world-to-local matrix RayMesh would use.
        void WriteRow(int i)
        {
            var c = Members[i];
            var row = Rows + i;
            row->min = Min[i]; row->max = Max[i]; row->mesh = null;
            if (c is MeshCollider mc && (mc.sharedMesh == null || MeshGeometry(mc.sharedMesh).TriangleCount == 0))
                // One whose file is away for now is asked again by each ray (RayMesh), and hit once it is back.
                row->kind = mc.sharedMesh is { Unread: true } ? NativeCore.KindManagedAlways : NativeCore.KindNever;
            else if (!Bounded[i]) row->kind = NativeCore.KindManagedAlways;
            else if (c is MeshCollider mesh)
            {
                row->kind = NativeCore.KindMesh;
                row->mesh = MeshGeometry(mesh.sharedMesh).NativeBlock;
                var m = Transforms[i].worldToLocalMatrix;
                row->m[0] = m.m00; row->m[1] = m.m01; row->m[2] = m.m02; row->m[3] = m.m03;
                row->m[4] = m.m10; row->m[5] = m.m11; row->m[6] = m.m12; row->m[7] = m.m13;
                row->m[8] = m.m20; row->m[9] = m.m21; row->m[10] = m.m22; row->m[11] = m.m23;
            }
            else row->kind = NativeCore.KindManagedAfterSlab;
        }
        /// Brings every row up to date, refreshing exactly the members CastArrays'
        /// per-member checks would. Transform versions come from the watch table
        /// (Transform.QueryWatchVersions mirrors each watched transform's version);
        /// shapes are checked per member only when some collider's shape changed.
        /// Members whose transform is null keep their unbounded row (Refresh of
        /// such a member always gives the same row). A destroyed transform's
        /// collider leaves Physics.active, which takes it out of the buffer first.
        internal void Validate()
        {
            int transformEpoch = Transform.versionEpoch, shapeEpoch = Collider.shapeEpoch;
            if (transformEpoch == TransformEpoch && shapeEpoch == ShapeEpoch) return;
            int count = Members.Count;
            var versions = Transform.QueryWatchVersions;
            var watch = WatchIds; var transformVersions = TransformVersions;
            if (shapeEpoch == ShapeEpoch)
            {
                for (int i = 0; i < count; i++)
                {
                    int id = watch[i];
                    if (id >= 0 && versions[id] != transformVersions[i]) Refresh(i);
                }
            }
            else
            {
                var members = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Members);
                var shapeVersions = ShapeVersions;
                for (int i = 0; i < count; i++)
                {
                    int id = watch[i];
                    if ((id >= 0 && versions[id] != transformVersions[i]) || members[i].shapeVersion != shapeVersions[i]) Refresh(i);
                }
            }
            TransformEpoch = transformEpoch; ShapeEpoch = shapeEpoch;
        }
        /// Debug/test: members whose row no longer matches what Refresh would
        /// write: a moved transform or shape (other than null transforms, which
        /// CastArrays refreshes every ray to the same row), or a never-hit mesh
        /// row whose collider now has triangles.
        internal int StaleRows()
        {
            int stale = 0;
            var members = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Members);
            for (int i = 0; i < members.Length; i++)
            {
                var c = members[i];
                var t = Transforms[i];
                if ((!(t is null) && t != null && t.version != TransformVersions[i]) || c.shapeVersion != ShapeVersions[i]) stale++;
                else if (Rows[i].kind == NativeCore.KindNever && !(c is MeshCollider mc && (mc.sharedMesh == null || MeshGeometry(mc.sharedMesh).TriangleCount == 0))) stale++;
            }
            return stale;
        }
        internal void Free()
        {
            if (Rows != null) System.Runtime.InteropServices.NativeMemory.AlignedFree(Rows);
            if (spareRows != null) System.Runtime.InteropServices.NativeMemory.AlignedFree(spareRows);
            Rows = null; spareRows = null; rowCapacity = 0;
            spareTransforms = Array.Empty<Transform>();
        }
        ~CandidateBuffer() => Free();
    }
    /// Debug/test: `--verify-rays` also runs every ray through the previous
    /// candidate loop and logs any difference in hits.
    static readonly bool verifyRays = Array.IndexOf(KatamariReroll.Host.LaunchArgs.Get(), "--verify-rays") >= 0;
    /// Debug/test: `--no-ray-arrays` uses the previous candidate loop.
    static readonly bool rayArrays = Array.IndexOf(KatamariReroll.Host.LaunchArgs.Get(), "--no-ray-arrays") < 0;
    readonly List<RaycastHit> verifyScratch = new();
    const int MaxCandidateMasks = 32;
    readonly Dictionary<int, CandidateBuffer> layerCandidates = new();
    /// Debug/test (`--query-full-rebuilds`, or set by a contract): rebuild every candidate set
    /// after any membership or layer change, as before incremental updates.
    internal bool FullRebuilds = Array.IndexOf(KatamariReroll.Host.LaunchArgs.Get(), "--query-full-rebuilds") >= 0;
    /// A set more than this many logged changes behind rebuilds instead of merging (scene loads).
    const int MaxMergeInserts = 512;
    static int mergeStamp;
    readonly List<Collider> mergeInserts = new();

    ReadOnlySpan<Collider> Candidates(int layerMask) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(CandidateSet(layerMask).Members);

    CandidateBuffer CandidateSet(int layerMask)
    {
        var registry = Physics.active;
        if (!layerCandidates.TryGetValue(layerMask, out var candidates))
        {
            // Masks can be arbitrary combinations. Bound retained capacities
            // even when a caller cycles through many distinct combinations.
            if (layerCandidates.Count >= MaxCandidateMasks)
            {
                foreach (var buffer in layerCandidates.Values) buffer.Free();
                layerCandidates.Clear();
            }
            layerCandidates[layerMask] = candidates = new CandidateBuffer();
        }
        int head = registry.ChangeHead;
        if (candidates.Ready && (candidates.Generation != registry.Generation || candidates.Synced < registry.ChangeBase
            || (candidates.Synced != head && (FullRebuilds || head - candidates.Synced > MaxMergeInserts))))
            candidates.Reset();
        if (!candidates.Ready)
        {
            // --profile-frames: membership rebuilds (and physics.prepare, their bounds and rows)
            // show in hitch lines; they follow scene loads.
            long rebuilt = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
            long traced = TraceBuilds ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            foreach (var collider in registry)
                if (!collider.destroyed && collider.gameObject != null && (layerMask & (1 << collider.gameObject.layer)) != 0)
                    candidates.Members.Add(collider);
            candidates.Ready = true;
            if (rebuilt != 0) UnityEngine.FrameProfile.Section("physics.candidates", rebuilt);
            if (traced != 0) NoteMaint(traced, candidates.Members.Count);
        }
        else if (candidates.Synced != head)
        {
            // Pickups disable colliders and re-layer props: file just those changes.
            long rebuilt = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
            long traced = TraceBuilds ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            int stamp = unchecked(++mergeStamp);
            var inserts = mergeInserts; inserts.Clear();
            for (int k = candidates.Synced; k < head; k++)
            {
                var c = registry.Change(k);
                if (c.queryStamp == stamp) continue;
                c.queryStamp = stamp;
                if (c.activeSlot1 != 0 && !c.destroyed && c.gameObject != null && (layerMask & (1 << c.gameObject.layer)) != 0)
                    inserts.Add(c);
            }
            // Ascending registry slot. Slots are unique; re-adds after a parent reactivates
            // arrive in descending order, so not an insertion sort (no allocation).
            if (inserts.Count > 1) System.Runtime.InteropServices.CollectionsMarshal.AsSpan(inserts).Sort(BySlot);
            candidates.Merge(stamp, inserts);
            inserts.Clear();
            if (rebuilt != 0) UnityEngine.FrameProfile.Section("physics.candidates", rebuilt);
            if (traced != 0) NoteMaint(traced, 0);
        }
        candidates.Generation = registry.Generation; candidates.Synced = head;
        if (registry.PendingChanges > 0) TrimChanges(registry, head);
        // Query shape tests do not invoke game callbacks or mutate membership.
        return candidates;
    }

    static readonly Comparison<UnityEngine.Collider> BySlot = static (x, y) => x.activeSlot1.CompareTo(y.activeSlot1);

    /// Test: differences between this world's candidate set for `layerMask` and
    /// `reference`'s (members and order; with both prepared, after validation,
    /// cached bounds and native rows bit for bit). Updates both sets first.
    internal unsafe int CandidateDifferences(QueryWorld reference, int layerMask)
    {
        var a = CandidateSet(layerMask); var b = reference.CandidateSet(layerMask);
        if (a.Members.Count != b.Members.Count) return Math.Max(1, Math.Abs(a.Members.Count - b.Members.Count));
        int differences = 0;
        for (int i = 0; i < a.Members.Count; i++) if (!ReferenceEquals(a.Members[i], b.Members[i])) differences++;
        if (differences != 0 || !a.BoundsReady || !b.BoundsReady) return differences;
        if (a.Rows != null) { a.Validate(); b.Validate(); }
        for (int i = 0; i < a.Members.Count; i++)
        {
            bool same = a.Bounded[i] == b.Bounded[i] && (!a.Bounded[i] || (a.Min[i] == b.Min[i] && a.Max[i] == b.Max[i]));
            if (same && a.Rows != null)
            {
                NativeCore.Row ra = a.Rows[i], rb = b.Rows[i];
                same = ra.kind == rb.kind && ra.mesh == rb.mesh && (ra.kind == NativeCore.KindManagedAlways || ra.kind == NativeCore.KindNever
                    || (ra.min == rb.min && ra.max == rb.max));
                if (same && ra.kind == NativeCore.KindMesh) for (int k = 0; k < 12; k++) same &= BitConverter.SingleToInt32Bits(ra.m[k]) == BitConverter.SingleToInt32Bits(rb.m[k]);
            }
            if (!same) differences++;
        }
        return differences;
    }

    /// Drops logged changes every set of this world has applied. A set left
    /// further behind than MaxMergeInserts would rebuild anyway: reset it now
    /// so it no longer holds the log.
    void TrimChanges(ColliderRegistry registry, int head)
    {
        int oldest = head;
        foreach (var buffer in layerCandidates.Values)
        {
            if (!buffer.Ready) continue;
            if (buffer.Generation != registry.Generation || head - buffer.Synced > MaxMergeInserts) { buffer.Reset(); continue; }
            if (buffer.Synced < oldest) oldest = buffer.Synced;
        }
        registry.TrimChanges(oldest);
    }

    public void SyncTransforms() { }

    static bool HitsTriggers(QueryTriggerInteraction q) =>
        q == QueryTriggerInteraction.Collide || (q == QueryTriggerInteraction.UseGlobal && Physics.queriesHitTriggers);

    static bool Eligible(Collider c, int layerMask, bool triggers)
    {
        if (c.destroyed || c.gameObject == null) return false;
        if ((layerMask & (1 << c.gameObject.layer)) == 0) return false;
        return triggers || !c.isTrigger;
    }

    /// Debug/test (`--trace-ray-hash`): a running hash of every ray's inputs and hits
    /// (count, distance, point, normal, collider instance id), logged every 300 frames,
    /// to compare two runs' ray results.
    static readonly bool traceRayHash = Array.IndexOf(KatamariReroll.Host.LaunchArgs.Get(), "--trace-ray-hash") >= 0;
    static ulong rayHash = 14695981039346656037UL; static long rayCount; static ulong rayHashFrame;
    static void Fold(float value) { rayHash = (rayHash ^ (uint)BitConverter.SingleToInt32Bits(value)) * 1099511628211UL; }
    static void Fold(int value) { rayHash = (rayHash ^ (uint)value) * 1099511628211UL; }
    static void HashRay(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, RaycastHit[] results, int count)
    {
        Fold(origin.x); Fold(origin.y); Fold(origin.z); Fold(direction.x); Fold(direction.y); Fold(direction.z); Fold(maxDistance); Fold(layerMask); Fold(count);
        for (int i = 0; i < count; i++)
        {
            var h = results[i];
            Fold(h.m_Distance); Fold(h.m_Point.x); Fold(h.m_Point.y); Fold(h.m_Point.z); Fold(h.m_Normal.x); Fold(h.m_Normal.y); Fold(h.m_Normal.z);
            Fold(h.m_Collider != null ? h.m_Collider.GetInstanceID() : 0);
        }
        rayCount++;
        ulong frame = Godot.Engine.GetProcessFrames();
        if (frame / 300 != rayHashFrame / 300) Godot.GD.Print($"[ray-hash] frame {frame} rays {rayCount} hash {rayHash:x16}");
        rayHashFrame = frame;
    }
    public int Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] results)
    {
        if (traceRayHash) { int hits = RaycastProfiled(origin, direction, maxDistance, layerMask, triggers, results); HashRay(origin, direction, maxDistance, layerMask, results, hits); return hits; }
        return RaycastProfiled(origin, direction, maxDistance, layerMask, triggers, results);
    }
    int RaycastProfiled(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] results)
    {
        if (!UnityEngine.FrameProfile.Enabled) return RaycastCore(origin, direction, maxDistance, layerMask, triggers, results);
        long start = UnityEngine.FrameProfile.Now;
        try { return RaycastCore(origin, direction, maxDistance, layerMask, triggers, results); }
        finally { UnityEngine.FrameProfile.Section("physics.raycast", start); }
    }

    /// `--trace-hitches`: per frame, time spent keeping layer candidate sets current
    /// (membership rebuilds or updates, and bounds and rows prepared for them), logged as
    /// `[query-maint]` with the frame's interval (first ray to the next frame's first ray).
    static long maintTicks, maintFrameStart; static int maintRebuilds, maintMembers; static ulong maintFrame;
    static void MaintFrame()
    {
        ulong frame = Godot.Engine.GetProcessFrames();
        if (frame == maintFrame) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (maintTicks != 0)
            Godot.GD.Print($"[query-maint] frame {maintFrame} maint {maintTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.000} ms sets {maintRebuilds} members {maintMembers} interval {(now - maintFrameStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms");
        maintTicks = 0; maintRebuilds = maintMembers = 0; maintFrame = frame; maintFrameStart = now;
    }
    static void NoteMaint(long start, int members)
    {
        maintTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start; maintRebuilds++; maintMembers += members;
    }

    int RaycastCore(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] results)
    {
        if (TraceBuilds) MaintFrame();
        if (results.Length == 0) return 0;
        var dir = direction.normalized;
        if (dir == Vector3.zero) return 0;
        var length = float.IsInfinity(maxDistance) ? 1E+08f : maxDistance;
        var hitTriggers = HitsTriggers(triggers);
        if (UnityEngine.FrameProfile.Enabled) ProfileRays++;
        scratch.Clear();
        var set = CandidateSet(layerMask);
        if (NativeCore.Enabled && rayArrays && broadPhase)
        {
            CastNative(set, origin, dir, length, layerMask, hitTriggers, scratch);
            if (NativeCore.Verify) VerifyNative(set, origin, dir, length, layerMask, hitTriggers);
        }
        else if (rayArrays && broadPhase) CastArrays(set, origin, dir, length, layerMask, hitTriggers, scratch);
        else CastList(set, origin, dir, length, layerMask, hitTriggers, scratch);
        if (verifyRays) VerifyRay(set, origin, dir, length, layerMask, hitTriggers);
        if (scratch.Count > 1) scratch.Sort(ByDistance);
        var count = Math.Min(scratch.Count, results.Length);
        for (var i = 0; i < count; i++) results[i] = scratch[i];
        return count;
    }

    static readonly Comparison<RaycastHit> ByDistance = (a, b) => a.distance.CompareTo(b.distance);

    /// The candidate loop as it was: per collider, eligibility, then bounds, then the exact test.
    static void CastList(CandidateBuffer set, Vector3 origin, Vector3 dir, float length, int layerMask, bool hitTriggers, List<RaycastHit> hits)
    {
        foreach (var c in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(set.Members))
        {
            if (!Eligible(c, layerMask, hitTriggers)) continue;
            if (UnityEngine.FrameProfile.Enabled) ProfileCandidates++;
            if (!MayHit(c, origin, dir, length)) continue;
            if (UnityEngine.FrameProfile.Enabled) ProfileExact++;
            if (Intersect(c, origin, dir, length, out var hit)) hits.Add(hit);
        }
    }

    /// The same hits in the same order: the slab test reads cached bounds from
    /// typed arrays, refreshed when a candidate's transform or shape version
    /// moved; eligibility (which only filters) is checked after it.
    static void CastArrays(CandidateBuffer set, Vector3 origin, Vector3 dir, float length, int layerMask, bool hitTriggers, List<RaycastHit> hits)
    {
        if (!set.BoundsReady) PrepareTimed(set);
        var members = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(set.Members);
        var transforms = set.Transforms; var transformVersions = set.TransformVersions; var shapeVersions = set.ShapeVersions;
        var min = set.Min; var max = set.Max; var bounded = set.Bounded;
        // Per-axis reciprocals once per ray (MayHit's slab test, unchanged arithmetic).
        float ox = origin.x, oy = origin.y, oz = origin.z, dx = dir.x, dy = dir.y, dz = dir.z;
        bool px = Math.Abs(dx) < 1e-12f, py = Math.Abs(dy) < 1e-12f, pz = Math.Abs(dz) < 1e-12f;
        float ix = 1f / dx, iy = 1f / dy, iz = 1f / dz;
        for (int i = 0; i < members.Length; i++)
        {
            var c = members[i];
            var t = transforms[i];
            if (t == null || t.version != transformVersions[i] || c.shapeVersion != shapeVersions[i]) set.Refresh(i);
            if (bounded[i])
            {
                float t0 = 0, t1 = length;
                if (!Slab(ox, dx, px, ix, min[i].x, max[i].x, ref t0, ref t1)
                    || !Slab(oy, dy, py, iy, min[i].y, max[i].y, ref t0, ref t1)
                    || !Slab(oz, dz, pz, iz, min[i].z, max[i].z, ref t0, ref t1)) continue;
            }
            if (!Eligible(c, layerMask, hitTriggers)) continue;
            if (UnityEngine.FrameProfile.Enabled) { ProfileCandidates++; ProfileExact++; }
            if (Intersect(c, origin, dir, length, out var hit)) hits.Add(hit);
        }
    }

    static void PrepareTimed(CandidateBuffer set)
    {
        long prepared = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
        long traced = TraceBuilds ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        set.PrepareBounds();
        if (prepared != 0) UnityEngine.FrameProfile.Section("physics.prepare", prepared);
        if (traced != 0) { NoteMaint(traced, 0); maintRebuilds--; }
    }

    /// A size change places the next area's props while the King talks and no ray is cast; the
    /// first ray of play then worked out every new collider's world bounds in one frame. Work
    /// them out before it instead, while the size change lasts and at most a millisecond a frame.
    /// The props are written once more as the screen fades back, 20 frames before that ray, so
    /// a pass follows every few frames until play goes on; what still has its bounds is skipped.
    /// A mesh whose collision tree is not there yet is left for a later pass: its bounds would
    /// wait for the worker building the tree, or build it here.
    /// WorldBounds keeps them on the collider with the transform version they belong to, so a
    /// prop that moves after the last pass is worked out by the ray, as before.
    public static System.Collections.IEnumerator WarmBounds(Func<bool> changing)
    {
        yield return null; // The props are placed after this call.
        if (Physics.backend is not QueryWorld world) yield break;
        var colliders = new List<Collider>(Physics.active.Count);
        while (changing())
        {
            int layers = 0;
            foreach (int mask in world.layerCandidates.Keys) layers |= mask;
            colliders.Clear();
            foreach (var collider in Physics.active) colliders.Add(collider);
            long end = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 1000;
            foreach (var collider in colliders)
            {
                if (collider.destroyed || collider.activeSlot1 == 0 || collider.broadVersion == collider.transform.version || (layers & (1 << collider.gameObject.layer)) == 0) continue;
                if (collider is MeshCollider { sharedMesh: { physicsQueryGeometry: null } }) continue;
                WorldBounds(collider, out _, out _);
                if (System.Diagnostics.Stopwatch.GetTimestamp() < end) continue;
                yield return null;
                if (!changing()) yield break;
                end = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 1000;
            }
            for (int wait = 0; wait < 5 && changing(); wait++) yield return null;
        }
    }

    /// CastArrays in native code (NativeCore): the same slab test, then the
    /// mesh BVH and triangle tests, over the buffer's typed rows. Rows are
    /// revalidated only when some transform or shape version moved, so the
    /// see-through check's 8 rays a frame validate once. Eligibility, the
    /// managed exact tests (boxes, spheres, capsules, unbounded members) and
    /// the hit itself stay here, in candidate order, so hits are identical.
    static unsafe void CastNative(CandidateBuffer set, Vector3 origin, Vector3 dir, float length, int layerMask, bool hitTriggers, List<RaycastHit> hits)
    {
        if (!set.BoundsReady) PrepareTimed(set);
        else set.Validate();
        var members = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(set.Members);
        int count;
        fixed (NativeCore.Event* events = set.Events)
            count = NativeCore.Raycast(set.Rows, members.Length, origin, dir, length, Physics.queriesHitBackfaces, events);
        var found = set.Events;
        for (int k = 0; k < count; k++)
        {
            var c = members[found[k].index];
            if (!Eligible(c, layerMask, hitTriggers)) continue;
            if (UnityEngine.FrameProfile.Enabled) { ProfileCandidates++; ProfileExact++; }
            if (found[k].kind == NativeCore.EventManaged)
            {
                if (Intersect(c, origin, dir, length, out var hit)) hits.Add(hit);
            }
            else
            {
                var hit = default(RaycastHit);
                var mc = (MeshCollider)c;
                var t = c.transform;
                var toLocal = t.worldToLocalMatrix;
                var localOrigin = toLocal.MultiplyPoint3x4(origin);
                var localEnd = toLocal.MultiplyPoint3x4(origin + dir * length);
                var bvh = MeshGeometry(mc.sharedMesh);
                MeshHit(mc, t, toLocal, bvh, origin, dir, length, localOrigin, localEnd, found[k].u, bvh.FacingNormal(found[k].triangle, localEnd - localOrigin), found[k].triangle, ref hit);
                hits.Add(hit);
            }
        }
    }

    readonly List<RaycastHit> verifyNativeScratch = new();
    static readonly Dictionary<string, long> verifiedNativeHits = new();
    static long verifiedNativeRays, nativeDiffs;
    /// Debug/test (`--verify-native-gm`): the C# reference over the same buffer,
    /// compared hit for hit (collider, distance, normal, point, face) before sorting.
    void VerifyNative(CandidateBuffer set, Vector3 origin, Vector3 dir, float length, int layerMask, bool hitTriggers)
    {
        // Rows CastArrays' own checks would still refresh were missed by
        // Validate (it would repair them below, hiding the miss).
        int stale = set.StaleRows();
        if (stale != 0)
        {
            nativeDiffs++;
            Godot.GD.Print($"[verify-native-gm] DIFF frame {Godot.Engine.GetProcessFrames()} mask {layerMask}: {stale} stale rows");
        }
        verifyNativeScratch.Clear();
        CastArrays(set, origin, dir, length, layerMask, hitTriggers, verifyNativeScratch);
        bool same = verifyNativeScratch.Count == scratch.Count;
        for (int i = 0; same && i < scratch.Count; i++)
        {
            RaycastHit a = scratch[i], b = verifyNativeScratch[i];
            same = ReferenceEquals(a.collider, b.collider) && BitEqual(a.distance, b.distance) && BitEqual(a.normal, b.normal)
                && BitEqual(a.point, b.point) && a.triangleIndex == b.triangleIndex;
        }
        verifiedNativeRays++;
        if (!same)
        {
            nativeDiffs++;
            Godot.GD.Print($"[verify-native-gm] DIFF frame {Godot.Engine.GetProcessFrames()} mask {layerMask} hits {scratch.Count} vs {verifyNativeScratch.Count}: "
                + string.Join("; ", scratch.ConvertAll(h => $"{h.collider?.name}@{h.distance:R}")) + " | "
                + string.Join("; ", verifyNativeScratch.ConvertAll(h => $"{h.collider?.name}@{h.distance:R}")));
        }
        else foreach (var hit in scratch)
        {
            var key = hit.collider?.GetType().Name ?? "null";
            verifiedNativeHits[key] = verifiedNativeHits.TryGetValue(key, out var n) ? n + 1 : 1;
        }
        if (verifiedNativeRays % 2000 == 0) Godot.GD.Print($"[verify-native-gm] {NativeVerifySummary()}");
    }
    /// `rays=N diffs=D hits Type=count ...` for the verify mode's log and exit line.
    public static string NativeVerifySummary()
    {
        var types = new List<string>();
        foreach (var pair in verifiedNativeHits) types.Add($"{pair.Key}={pair.Value}");
        types.Sort(StringComparer.Ordinal);
        return $"rays={verifiedNativeRays} diffs={nativeDiffs} hits {string.Join(' ', types)}";
    }
    static bool BitEqual(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    static bool BitEqual(Vector3 a, Vector3 b) => BitEqual(a.x, b.x) && BitEqual(a.y, b.y) && BitEqual(a.z, b.z);

    static bool Slab(float o, float d, bool parallel, float inv, float lo, float hi, ref float t0, ref float t1)
    {
        if (parallel) return !(o < lo || o > hi);
        float a = (lo - o) * inv, b = (hi - o) * inv;
        if (a > b) (a, b) = (b, a);
        if (a > t0) t0 = a;
        if (b < t1) t1 = b;
        return t0 <= t1;
    }

    void VerifyRay(CandidateBuffer set, Vector3 origin, Vector3 dir, float length, int layerMask, bool hitTriggers)
    {
        verifyScratch.Clear();
        CastList(set, origin, dir, length, layerMask, hitTriggers, verifyScratch);
        bool same = verifyScratch.Count == scratch.Count;
        for (int i = 0; same && i < scratch.Count; i++)
            same = ReferenceEquals(scratch[i].collider, verifyScratch[i].collider) && scratch[i].distance == verifyScratch[i].distance
                && scratch[i].normal == verifyScratch[i].normal && scratch[i].point == verifyScratch[i].point;
        if (!same) Godot.GD.Print($"[verify-rays] DIFF hits {scratch.Count} vs {verifyScratch.Count} frame {Godot.Engine.GetProcessFrames()}");
        else VerifiedRays++;
    }
    public static int VerifiedRays;

    public int OverlapSphere(Vector3 position, float radius, int layerMask, QueryTriggerInteraction triggers, Collider[] results)
    {
        var hitTriggers = HitsTriggers(triggers);
        var count = 0;
        foreach (var c in Candidates(layerMask))
        {
            if (count >= results.Length) break;
            if (!Eligible(c, layerMask, hitTriggers)) continue;
            var closest = ClosestPoint(c, position);
            if ((closest - position).sqrMagnitude <= radius * radius) results[count++] = c;
        }
        return count;
    }

    /// Swept capsule as the nearest hit among rays from the capsule's axis
    /// ends and surface extremes. Reroll calls this from the debug camera;
    /// particle collisions (Game Over rain) call it as a sphere cast.
    readonly RaycastHit[] capsuleHit = new RaycastHit[1];
    readonly Vector3[] capsuleOffsets = new Vector3[6];
    public int CapsuleCast(Vector3 point1, Vector3 point2, float radius, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] results)
    {
        var dir = direction.normalized;
        var side = Vector3.Cross(dir, Math.Abs(dir.y) < 0.99f ? Vector3.up : Vector3.right).normalized * radius;
        var up = Vector3.Cross(dir, side).normalized * radius;
        var best = default(RaycastHit);
        var found = false;
        var one = capsuleHit;
        var offsets = capsuleOffsets;
        offsets[0] = Vector3.zero; offsets[1] = side; offsets[2] = -side; offsets[3] = up; offsets[4] = -up; offsets[5] = dir * radius;
        // A sphere cast passes the same point twice: its second set of rays repeats
        // the first exactly and cannot replace the nearest hit (strictly nearer only).
        int starts = point1.x == point2.x && point1.y == point2.y && point1.z == point2.z ? 1 : 2;
        for (int s = 0; s < starts; s++)
        for (int o = 0; o < offsets.Length; o++)
        {
            if (Raycast((s == 0 ? point1 : point2) + offsets[o], dir, maxDistance, layerMask, triggers, one) == 0) continue;
            if (!found || one[0].distance < best.distance)
            {
                best = one[0];
                found = true;
            }
        }
        if (!found || results.Length == 0) return 0;
        results[0] = best;
        return 1;
    }

    // ------------------------------------------------------------ per shape

    /// Broad phase for rays: false only when the ray segment cannot touch the
    /// collider's conservative world bounds, so results are unchanged. Every
    /// collider was previously tested exactly (REROLL's see-through check
    /// casts 8 rays per frame against all stage objects and props).
    /// `--profile-frames` counters: raycast candidates, exact tests, bounds rebuilds, rays.
    public static int ProfileCandidates, ProfileExact, ProfileRebuilds, ProfileRays;
    /// Debug/test: `--no-ray-broadphase` tests every candidate exactly.
    static readonly bool broadPhase = Array.IndexOf(KatamariReroll.Host.LaunchArgs.Get(), "--no-ray-broadphase") < 0;
    static bool MayHit(Collider c, Vector3 origin, Vector3 dir, float length)
    {
        if (!broadPhase || !WorldBounds(c, out var min, out var max)) return true;
        float t0 = 0, t1 = length;
        for (int axis = 0; axis < 3; axis++)
        {
            float o = origin[axis], d = dir[axis], lo = min[axis], hi = max[axis];
            if (Math.Abs(d) < 1e-12f) { if (o < lo || o > hi) return false; continue; }
            float inv = 1f / d, a = (lo - o) * inv, b = (hi - o) * inv;
            if (a > b) (a, b) = (b, a);
            if (a > t0) t0 = a;
            if (b < t1) t1 = b;
            if (t0 > t1) return false;
        }
        return true;
    }

    /// PrepareProfiled: bounds rebuilt (not cached) and time in their world matrices.
    static bool profilingPrepare; static long prepareMatrixTicks; static int prepareRebuilds;
    static bool WorldBounds(Collider c, out Vector3 min, out Vector3 max)
    {
        min = max = default;
        var t = c.transform;
        Vector3 localMin, localMax;
        bool sphereLike = false;
        switch (c)
        {
            case BoxCollider box: localMin = box.center - box.size * .5f; localMax = box.center + box.size * .5f; break;
            case MeshCollider mc:
                if (mc.sharedMesh == null || !MeshGeometry(mc.sharedMesh).Bounds(out localMin, out localMax)) return false;
                break;
            case SphereCollider sphere:
                localMin = sphere.center - Vector3.one * sphere.radius; localMax = sphere.center + Vector3.one * sphere.radius; sphereLike = true; break;
            case CapsuleCollider capsule:
            {
                float r = capsule.radius, h = Math.Max(capsule.height * .5f, r);
                var half = new Vector3(capsule.direction == 0 ? h : r, capsule.direction == 1 ? h : r, capsule.direction == 2 ? h : r);
                localMin = capsule.center - half; localMax = capsule.center + half; sphereLike = true; break;
            }
            default: return false;
        }
        if (c.broadVersion == t.version && c.broadLocalMin == localMin && c.broadLocalMax == localMax)
        { min = c.broadMin; max = c.broadMax; return true; }
        if (UnityEngine.FrameProfile.Enabled) ProfileRebuilds++;
        long matrixStart = profilingPrepare ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var m = t.localToWorldMatrix;
        if (profilingPrepare) { prepareMatrixTicks += System.Diagnostics.Stopwatch.GetTimestamp() - matrixStart; prepareRebuilds++; }
        var center = m.MultiplyPoint3x4((localMin + localMax) * .5f);
        var extents = (localMax - localMin) * .5f;
        Vector3 reach;
        if (sphereLike)
        {
            // Sphere and capsule tests scale their radius by the largest axis;
            // bound them by a sphere so non-uniform scale stays conservative.
            var s = t.lossyScale;
            float radius = extents.magnitude * Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)));
            reach = new Vector3(radius, radius, radius);
        }
        else
            reach = new Vector3(
                Math.Abs(m.m00) * extents.x + Math.Abs(m.m01) * extents.y + Math.Abs(m.m02) * extents.z,
                Math.Abs(m.m10) * extents.x + Math.Abs(m.m11) * extents.y + Math.Abs(m.m12) * extents.z,
                Math.Abs(m.m20) * extents.x + Math.Abs(m.m21) * extents.y + Math.Abs(m.m22) * extents.z);
        float pad = 1e-4f * (1f + reach.magnitude);
        reach += new Vector3(pad, pad, pad);
        min = center - reach; max = center + reach;
        c.broadVersion = t.version; c.broadLocalMin = localMin; c.broadLocalMax = localMax; c.broadMin = min; c.broadMax = max;
        return true;
    }

    static bool Intersect(Collider c, Vector3 origin, Vector3 dir, float length, out RaycastHit hit)
    {
        hit = default;
        var t = c.transform;
        switch (c)
        {
            case MeshCollider mc:
                return mc.sharedMesh != null && RayMesh(mc, t, origin, dir, length, ref hit);
            case BoxCollider box:
                return RayBox(box, t, origin, dir, length, ref hit);
            case SphereCollider sphere:
            {
                var center = t.TransformPoint(sphere.center);
                var s = t.lossyScale;
                var r = sphere.radius * Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)));
                if (!RaySphere(origin, dir, center, r, length, out var distance, out var normal)) return false;
                Fill(ref hit, c, origin, dir, distance, normal);
                return true;
            }
            case CapsuleCollider capsule:
                return RayCapsule(capsule, t, origin, dir, length, ref hit);
        }
        return false;
    }

    static void Fill(ref RaycastHit hit, Collider c, Vector3 origin, Vector3 dir, float distance, Vector3 normal)
    {
        hit.m_Collider = c;
        hit.m_Distance = distance;
        hit.m_Point = origin + dir * distance;
        hit.m_Normal = normal;
    }

    static bool RayMesh(MeshCollider mc, Transform t, Vector3 origin, Vector3 dir, float length, ref RaycastHit hit)
    {
        var bvh = MeshGeometry(mc.sharedMesh);
        if (bvh.TriangleCount == 0) return false;
        var toLocal = t.worldToLocalMatrix;
        var localOrigin = toLocal.MultiplyPoint3x4(origin);
        var localEnd = toLocal.MultiplyPoint3x4(origin + dir * length);
        // Parameter u in [0,1] along the segment is the same in both spaces;
        // the inverse-transpose keeps the normal on the outward side even
        // under mirroring, matching PhysX's handling of negative scale.
        if (!bvh.Raycast(localOrigin, localEnd - localOrigin, Physics.queriesHitBackfaces, out var u, out var localNormal, out var triangle)) return false;
        MeshHit(mc, t, toLocal, bvh, origin, dir, length, localOrigin, localEnd, u, localNormal, triangle, ref hit);
        return true;
    }

    /// RayMesh's hit from the BVH's u, local normal and triangle.
    static void MeshHit(MeshCollider mc, Transform t, Matrix4x4 toLocal, MeshBvh bvh, Vector3 origin, Vector3 dir, float length,
        Vector3 localOrigin, Vector3 localEnd, float u, Vector3 localNormal, int triangle, ref RaycastHit hit)
    {
        var normal = toLocal.transpose.MultiplyVector(localNormal);
        Fill(ref hit, mc, origin, dir, u * length, normal.normalized);
        // PhysX intersects in shape space and maps the local hit back to world space.
        hit.m_Point = t.localToWorldMatrix.MultiplyPoint3x4(bvh.HitPoint(triangle, localOrigin, localEnd - localOrigin));
        hit.m_FaceID = triangle;
    }

    // The mesh already owns its decoded arrays and render geometry. Owning
    // its query geometry too avoids a weak-table lookup for every collider
    // on every ray, while preserving sharing and collection with the asset.
    static MeshBvh MeshGeometry(Mesh mesh) =>
        (MeshBvh)(mesh.physicsQueryGeometry ?? BuildGeometry(mesh));
    /// `--trace-hitches` logs trees built by a ray (Render.MeshWarm builds them ahead).
    internal static bool TraceBuilds;
    /// Render.MeshWarm: a tree already being built for this mesh on a worker (waits for it), or null.
    internal static Func<Mesh, MeshBvh> PendingTree;
    internal static int TreesBuiltByRays, TreesWaitedByRays;
    static MeshBvh BuildGeometry(Mesh mesh)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var waited = PendingTree?.Invoke(mesh);
        var tree = waited ?? new MeshBvh(mesh);
        if (waited == null) TreesBuiltByRays++; else TreesWaitedByRays++;
        if (!mesh.Unread) mesh.physicsQueryGeometry = tree;
        double traceMs = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        // Trees already finished on a worker cost nothing here; logging each one would (hundreds a frame).
        if (TraceBuilds && (waited == null || traceMs > 1)) Godot.GD.Print($"[hitch] collision tree {mesh.name} ({tree.TriangleCount} triangles) {(waited != null ? "waited for" : "built")} by a ray: {(System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms frame {Godot.Engine.GetProcessFrames()}");
        return tree;
    }

    static bool RayBox(BoxCollider box, Transform t, Vector3 origin, Vector3 dir, float length, ref RaycastHit hit)
    {
        var toLocal = t.worldToLocalMatrix;
        var o = toLocal.MultiplyPoint3x4(origin) - box.center;
        var e = toLocal.MultiplyPoint3x4(origin + dir * length) - box.center;
        var d = e - o;
        var half = box.size * 0.5f;
        var half3 = new Vector3(Math.Abs(half.x), Math.Abs(half.y), Math.Abs(half.z));
        if (Math.Abs(o.x) <= half3[0] && Math.Abs(o.y) <= half3[1] && Math.Abs(o.z) <= half3[2]) return false;
        var tMin = 0f;
        var tMax = 1f;
        var axis = -1;
        var sign = 0f;
        // Preserve x/y/z order and the first face on equal entry distances.
        // Direct fields avoid indexed Vector3 switches for every box candidate.
        if (!BoxSlabAxis(o.x, d.x, half3.x, 0, ref tMin, ref tMax, ref axis, ref sign)
            || !BoxSlabAxis(o.y, d.y, half3.y, 1, ref tMin, ref tMax, ref axis, ref sign)
            || !BoxSlabAxis(o.z, d.z, half3.z, 2, ref tMin, ref tMax, ref axis, ref sign)) return false;
        if (axis < 0) return false;
        var localNormal = Vector3.zero;
        localNormal[axis] = sign;
        var normal = toLocal.transpose.MultiplyVector(localNormal).normalized;
        Fill(ref hit, box, origin, dir, tMin * length, normal);
        return true;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    static bool BoxSlabAxis(float origin, float direction, float half, int index,
        ref float near, ref float far, ref int axis, ref float sign)
    {
        if (Math.Abs(direction) < 1E-12f)
            return !(Math.Abs(origin) > half);
        var inverse = 1f / direction;
        var entry = (-half - origin) * inverse;
        var exit = (half - origin) * inverse;
        var entrySign = -1f;
        if (entry > exit)
        {
            (entry, exit) = (exit, entry);
            entrySign = 1f;
        }
        if (entry > near)
        {
            near = entry;
            axis = index;
            sign = entrySign;
        }
        far = Math.Min(far, exit);
        return !(near > far);
    }

    static bool RaySphere(Vector3 origin, Vector3 dir, Vector3 center, float r, float length, out float distance, out Vector3 normal)
    {
        distance = 0f;
        normal = Vector3.zero;
        var m = origin - center;
        var c = Vector3.Dot(m, m) - r * r;
        if (c <= 0f) return false;
        var b = Vector3.Dot(m, dir);
        if (b > 0f) return false;
        var disc = b * b - c;
        if (disc < 0f) return false;
        distance = -b - (float)Math.Sqrt(disc);
        if (distance > length) return false;
        normal = (origin + dir * distance - center).normalized;
        return true;
    }

    static bool RayCapsule(CapsuleCollider capsule, Transform t, Vector3 origin, Vector3 dir, float length, ref RaycastHit hit)
    {
        var s = t.lossyScale;
        var axis = capsule.direction;
        float axisScale = Math.Abs(s[axis]), otherScale = 0f;
        for (var i = 0; i < 3; i++) if (i != axis) otherScale = Math.Max(otherScale, Math.Abs(s[i]));
        var radius = capsule.radius * otherScale;
        var half = Math.Max(0f, capsule.height * axisScale * 0.5f - radius);
        var center = t.TransformPoint(capsule.center);
        var localAxis = Vector3.zero;
        localAxis[axis] = 1f;
        var worldAxis = t.TransformDirection(localAxis).normalized;
        var a = center - worldAxis * half;
        var b = center + worldAxis * half;
        if (DistanceToSegment(origin, a, b) <= radius) return false;

        var best = float.MaxValue;
        var bestNormal = Vector3.zero;
        // Cylinder body.
        var ab = b - a;
        var abLen2 = Vector3.Dot(ab, ab);
        if (abLen2 > 0f)
        {
            var ao = origin - a;
            var dPerp = dir - ab * (Vector3.Dot(dir, ab) / abLen2);
            var oPerp = ao - ab * (Vector3.Dot(ao, ab) / abLen2);
            var qa = Vector3.Dot(dPerp, dPerp);
            var qb = 2f * Vector3.Dot(dPerp, oPerp);
            var qc = Vector3.Dot(oPerp, oPerp) - radius * radius;
            var disc = qb * qb - 4f * qa * qc;
            if (qa > 1E-12f && disc >= 0f)
            {
                var tc = (-qb - (float)Math.Sqrt(disc)) / (2f * qa);
                if (tc >= 0f && tc <= length)
                {
                    var p = origin + dir * tc;
                    var along = Vector3.Dot(p - a, ab) / abLen2;
                    if (along >= 0f && along <= 1f)
                    {
                        best = tc;
                        bestNormal = (p - (a + ab * along)).normalized;
                    }
                }
            }
        }
        for (int end = 0; end < 2; end++)
        {
            if (RaySphere(origin, dir, end == 0 ? a : b, radius, length, out var d, out var n) && d < best)
            {
                best = d;
                bestNormal = n;
            }
        }
        if (best == float.MaxValue) return false;
        Fill(ref hit, capsule, origin, dir, best, bestNormal);
        return true;
    }

    static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var len2 = Vector3.Dot(ab, ab);
        var u = len2 > 0f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2) : 0f;
        return (p - (a + ab * u)).magnitude;
    }

    static Vector3 ClosestPoint(Collider c, Vector3 p)
    {
        var t = c.transform;
        switch (c)
        {
            case SphereCollider sphere:
            {
                var center = t.TransformPoint(sphere.center);
                var s = t.lossyScale;
                var r = sphere.radius * Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)));
                var offset = p - center;
                return offset.magnitude <= r ? p : center + offset.normalized * r;
            }
            case BoxCollider box:
            {
                var local = t.InverseTransformPoint(p) - box.center;
                var half = box.size * 0.5f;
                var clamped = new Vector3(Mathf.Clamp(local.x, -Math.Abs(half.x), Math.Abs(half.x)), Mathf.Clamp(local.y, -Math.Abs(half.y), Math.Abs(half.y)), Mathf.Clamp(local.z, -Math.Abs(half.z), Math.Abs(half.z)));
                return t.TransformPoint(clamped + box.center);
            }
            case MeshCollider mc when mc.sharedMesh != null:
            {
                var bvh = MeshGeometry(mc.sharedMesh);
                var local = t.InverseTransformPoint(p);
                return t.TransformPoint(bvh.ClosestPoint(local));
            }
            case CapsuleCollider capsule:
            {
                var local = t.InverseTransformPoint(p) - capsule.center;
                var half = Math.Max(0f, capsule.height * 0.5f - capsule.radius);
                var axisPoint = Vector3.zero;
                axisPoint[capsule.direction] = Mathf.Clamp(local[capsule.direction], -half, half);
                var offset = local - axisPoint;
                var onSurface = offset.magnitude <= capsule.radius ? local : axisPoint + offset.normalized * capsule.radius;
                return t.TransformPoint(onSurface + capsule.center);
            }
        }
        return p;
    }
}
