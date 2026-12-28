using System;
using Godot;
using U = UnityEngine;
using KatamariReroll.HostPhysics;

namespace KatamariReroll.Host.Physics;

/// Reuse a warm layer index while mutating collider membership and geometry.
public partial class QueryCandidateContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
            Action<bool, string> check = Check;
            U.Physics.active.Clear();
            var world = new QueryWorld();
            var hits = new U.RaycastHit[16]; var overlaps = new U.Collider[16];
            var expectedHits = new U.RaycastHit[16]; var expectedOverlaps = new U.Collider[16];
            void Compare()
            {
                foreach (int mask in new[] { -1, 0, 1, 2, 4, 8, 6, int.MinValue })
                foreach (var triggers in new[] { U.QueryTriggerInteraction.Collide, U.QueryTriggerInteraction.Ignore, U.QueryTriggerInteraction.UseGlobal })
                {
                    // A fresh backend rebuilds candidates from the live registry.
                    var fresh = new QueryWorld();
                    int count = world.Raycast(U.Vector3.zero, U.Vector3.forward, 30, mask, triggers, hits);
                    int expected = fresh.Raycast(U.Vector3.zero, U.Vector3.forward, 30, mask, triggers, expectedHits);
                    Check(count == expected, "Ray count after mutation");
                    for (int i = 0; i < count; i++)
                        Check(hits[i].collider == expectedHits[i].collider && hits[i].distance == expectedHits[i].distance
                            && hits[i].normal == expectedHits[i].normal, "Ray geometry/order after mutation");
                    count = world.OverlapSphere(new U.Vector3(0, 0, 8), 5, mask, triggers, overlaps);
                    expected = fresh.OverlapSphere(new U.Vector3(0, 0, 8), 5, mask, triggers, expectedOverlaps);
                    Check(count == expected, "Overlap count after mutation");
                    for (int i = 0; i < count; i++) Check(overlaps[i] == expectedOverlaps[i], "Overlap order after mutation");
                }
            }
            Compare(); // Warm empty/negative results.
            var box = new U.GameObject("box").AddComponent<U.BoxCollider>();
            box.transform.position = new U.Vector3(0, 0, 5); box.gameObject.layer = 1;
            var sphere = new U.GameObject("sphere").AddComponent<U.SphereCollider>();
            sphere.transform.position = new U.Vector3(0, 0, 8); sphere.gameObject.layer = 2;
            var capsule = new U.GameObject("capsule").AddComponent<U.CapsuleCollider>();
            capsule.transform.position = new U.Vector3(0, 0, 12); capsule.gameObject.layer = 31;
            Compare();
            box.gameObject.layer = 2; Compare();
            box.enabled = false; Compare(); box.enabled = true; Compare();
            box.gameObject.SetActive(false); Compare(); box.gameObject.SetActive(true); Compare();
            box.isTrigger = true; Compare();
            U.Physics.queriesHitTriggers = false; Compare(); U.Physics.queriesHitTriggers = true; Compare();
            box.transform.position += U.Vector3.forward; box.size *= 2; Compare();
            var parent = new U.GameObject("scaled parent"); parent.transform.localScale = new U.Vector3(-2, 3, .5f);
            box.transform.SetParent(parent.transform, false); Compare();
            U.Object.DestroyImmediate(sphere); Compare();
            // Remove/add with unchanged count must still invalidate the index.
            U.Physics.active.Remove(box); U.Physics.active.Add(box); Compare();
            U.Physics.active.Clear(); Compare();
            U.Physics.active.Add(capsule); Compare();
            world.Raycast(U.Vector3.zero, U.Vector3.forward, 30, 1, U.QueryTriggerInteraction.Ignore, hits);
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) world.Raycast(U.Vector3.zero, U.Vector3.forward, 30, 1, U.QueryTriggerInteraction.Ignore, hits);
            Check(GC.GetAllocatedBytesForCurrentThread() == bytes, "Warm ray candidates allocate nothing");
            // Pickups repeatedly change collider membership and layers. After
            // both layers reach capacity, refreshing those masks must reuse it.
            U.Physics.active.Clear();
            var changing = new U.GameObject("changing query membership").AddComponent<U.BoxCollider>();
            changing.transform.position = new U.Vector3(0, 0, 5);
            var mutationMasks = new[] { 1, 2, 6, -1 };
            void RefreshMasks()
            {
                foreach (int mask in mutationMasks)
                {
                    world.Raycast(U.Vector3.zero, U.Vector3.forward, 30, mask, U.QueryTriggerInteraction.Ignore, hits);
                    world.OverlapSphere(new U.Vector3(0, 0, 5), 1, mask, U.QueryTriggerInteraction.Ignore, overlaps);
                }
            }
            for (int i = 0; i < 20; i++) { changing.gameObject.layer = 1 + i % 2; RefreshMasks(); }
            bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                changing.enabled = false; changing.enabled = true;
                changing.gameObject.layer = 1 + i % 2;
                RefreshMasks();
            }
            long mutationBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Check(mutationBytes == 0, "Warm membership and layer changes allocated " + mutationBytes + " bytes");
            U.Object.DestroyImmediate(changing.gameObject);
            RegistryOrder(check);
            IncrementalMatchesRebuild(check);
            WarmBoundsBeforeTheFirstRay(check);
            WarmBoundsLeavesTreesInFlight(check);
            SizeChangeWarmsBounds(check);
            GD.Print($"QueryCandidateContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    /// After a size change the new area's colliders have their bounds before play casts a
    /// ray: the ray works out none. What moved, changed layer or left since then is as in a
    /// world that was never warmed.
    static void WarmBoundsBeforeTheFirstRay(Action<bool, string> check)
    {
        U.Physics.active.Clear();
        var world = new QueryWorld(); U.Physics.backend = world;
        var hits = new U.RaycastHit[16]; var expected = new U.RaycastHit[16];
        int Ray(QueryWorld w, U.RaycastHit[] into) => w.Raycast(U.Vector3.zero, U.Vector3.forward, 5000, 1, U.QueryTriggerInteraction.Ignore, into);
        void Same(string label)
        {
            int count = Ray(world, hits);
            foreach (var collider in U.Physics.active) collider.broadVersion = int.MinValue; // the reference works every bound out itself
            int want = Ray(new QueryWorld(), expected);
            check(count == want && count > 0, label + ": hit count");
            for (int i = 0; i < count; i++) check(hits[i].collider == expected[i].collider && hits[i].distance == expected[i].distance && hits[i].normal == expected[i].normal, label + ": hit " + i);
        }
        var stage = new U.GameObject("old area").AddComponent<U.BoxCollider>(); stage.transform.position = new U.Vector3(0, 0, 4000);
        Ray(world, hits); // play so far: the mask is in use
        bool changing = true;
        var warm = QueryWorld.WarmBounds(() => changing);
        warm.MoveNext();
        var area = new U.Collider[2000];
        for (int i = 0; i < area.Length; i++)
        {
            area[i] = new U.GameObject("new area " + i).AddComponent<U.BoxCollider>();
            area[i].transform.position = new U.Vector3(i % 100 == 0 ? 0 : 50, 0, 5 + i);
        }
        int Cold()
        {
            int cold = 0;
            for (int i = 0; i < 1998; i++) if (area[i].broadVersion != area[i].transform.version) cold++;
            return cold;
        }
        check(Cold() == 1998, "The new area starts without bounds");
        for (int frame = 0; frame < 200; frame++)
        {
            check(warm.MoveNext(), "The warm-up lasts as long as the size change");
            if (frame == 0) { U.Object.DestroyImmediate(area[1999].gameObject); area[1998].enabled = false; } // gone meanwhile
            if (frame == 100)
            {
                check(Cold() == 0, "The first pass leaves no collider without bounds");
                foreach (var member in area) if (!member.destroyed) member.transform.position += new U.Vector3(0, 0, 1);
            }
        }
        changing = false;
        for (int frame = 0; frame < 10 && warm.MoveNext(); frame++) { }
        check(!warm.MoveNext(), "The warm-up ends with the size change");
        check(Cold() == 0, Cold() + " of the new area's colliders were left for the ray");
        Same("After the warm-up");
        area[0].transform.position = new U.Vector3(50, 0, 5); area[1].transform.position = new U.Vector3(0, 0, 6); area[100].gameObject.layer = 3;
        Same("Moved and re-layered after the warm-up");
        U.Physics.active.Clear();
    }

    /// A collider whose mesh has no collision tree yet is left for a later pass: the warm-up
    /// neither waits for the worker building the tree nor builds it on the main thread.
    static void WarmBoundsLeavesTreesInFlight(Action<bool, string> check)
    {
        U.Physics.active.Clear();
        var world = new QueryWorld(); U.Physics.backend = world;
        var hits = new U.RaycastHit[4];
        int Ray() => world.Raycast(U.Vector3.zero, U.Vector3.forward, 100, 1, U.QueryTriggerInteraction.Ignore, hits);
        var vertices = new[] { new U.Vector3(-1, -1, 0), new U.Vector3(1, -1, 0), new U.Vector3(0, 1, 0) };
        var triangles = new[] { 0, 2, 1 };
        var mesh = new U.Mesh { vertices = vertices, triangles = triangles };
        var pendingTree = QueryWorld.PendingTree;
        int asked = 0, built = QueryWorld.TreesBuiltByRays;
        try
        {
            QueryWorld.PendingTree = wanted => { asked++; return null; };
            Ray(); // the mask is in use
            var warm = QueryWorld.WarmBounds(() => true);
            warm.MoveNext();
            var prop = new U.GameObject("tree in flight").AddComponent<U.MeshCollider>();
            prop.sharedMesh = mesh; prop.transform.position = new U.Vector3(0, 0, 5);
            var box = new U.GameObject("behind it").AddComponent<U.BoxCollider>(); box.transform.position = new U.Vector3(0, 0, 9);
            mesh.physicsQueryGeometry = null; asked = 0; built = QueryWorld.TreesBuiltByRays;
            for (int frame = 0; frame < 20; frame++) check(warm.MoveNext(), "The warm-up goes on without the tree");
            check(asked == 0 && QueryWorld.TreesBuiltByRays == built && mesh.physicsQueryGeometry == null,
                $"The warm-up waits for no tree and builds none (asked {asked}, built {QueryWorld.TreesBuiltByRays - built})");
            check(prop.broadVersion != prop.transform.version, "The collider without a tree is left");
            check(box.broadVersion == box.transform.version, "The colliders after it are not");
            mesh.physicsQueryGeometry = new MeshBvh(vertices, triangles); // the worker is done
            for (int frame = 0; frame < 20; frame++) warm.MoveNext();
            check(prop.broadVersion == prop.transform.version, "A later pass takes the collider once its tree is there");
            check(asked == 0 && QueryWorld.TreesBuiltByRays == built, "Still no tree was waited for or built");
            check(Ray() == 2 && hits[0].collider == prop && hits[1].collider == box, "The ray hits both");
        }
        finally { QueryWorld.PendingTree = pendingTree; U.Physics.active.Clear(); }
    }

    /// The game's own call, DumpSceneSource.PrepareNextArea, starts the warm-up on a size
    /// change, and only then; it ends with the size change.
    static void SizeChangeWarmsBounds(Action<bool, string> check)
    {
        U.Physics.active.Clear();
        var world = new QueryWorld(); U.Physics.backend = world;
        var hits = new U.RaycastHit[4];
        world.Raycast(U.Vector3.zero, U.Vector3.forward, 100, 1, U.QueryTriggerInteraction.Ignore, hits);
        var holder = new U.GameObject("GameManager holder"); holder.SetActive(false);
        var owner = holder.AddComponent<GameManager>();
        // Coroutines need an active object; keep the scene's Awake and Start out of it.
        owner.enabled = false; U.Lifecycle.State(owner).awoken = true; holder.SetActive(true);
        var work = (GlobalWork)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        int frames = U.PlayerLoop.frameCount;
        void Frames(int count) { for (int i = 0; i < count; i++) { U.PlayerLoop.frameCount++; U.Coroutines.Resume(U.Coroutines.Wait.Update); } }
        try
        {
            var prop = new U.GameObject("placed prop").AddComponent<U.BoxCollider>();
            void Move() => prop.transform.position += U.Vector3.forward;
            bool Warm() => prop.broadVersion == prop.transform.version;
            Move(); Data.DumpSceneSource.PrepareNextArea(owner, work); Frames(10);
            check(!Warm(), "A mission's start needs no warm-up");
            work.u8SwMapChange = 1;
            Data.DumpSceneSource.PrepareNextArea(owner, work); Move(); Frames(10);
            check(Warm(), "The size change works out the placed props' bounds");
            work.u8SwMapChange = 0; Frames(10); Move(); Frames(10);
            check(!Warm(), "The warm-up ends with the size change");
        }
        finally { U.PlayerLoop.frameCount = frames; owner.lifecycle.awoken = false; U.Object.DestroyImmediate(holder); U.Physics.active.Clear(); }
    }

    /// The registry enumerates in the order the HashSet it replaced did, through
    /// adds, removes (slot reuse), clears and a clear of an emptied set.
    static void RegistryOrder(Action<bool, string> check)
    {
        var holder = new U.GameObject("registry order"); holder.SetActive(false);
        var pool = new U.Collider[300];
        for (int i = 0; i < pool.Length; i++) pool[i] = holder.AddComponent<U.BoxCollider>();
        var registry = new U.ColliderRegistry();
        var reference = new System.Collections.Generic.HashSet<U.Collider>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        var random = new Random(77);
        var order = new System.Collections.Generic.List<U.Collider>();
        for (int step = 0; step < 20000; step++)
        {
            int op = random.Next(100);
            var c = pool[random.Next(op < 50 ? pool.Length : Math.Max(1, pool.Length / 3))];
            if (op < 55) check(registry.Add(c) == reference.Add(c), "Registry add result");
            else if (op < 99) check(registry.Remove(c) == reference.Remove(c), "Registry remove result");
            else if (op == 99 && random.Next(4) == 0)
            {
                // Remove everything first now and then: Clear of an emptied set keeps its free slots.
                if (random.Next(2) == 0) foreach (var member in pool) { registry.Remove(member); reference.Remove(member); }
                registry.Clear(); if (reference.Count != 0) reference.Clear();
            }
            if (step % 7 != 0) continue;
            check(registry.Count == reference.Count, "Registry count");
            order.Clear(); foreach (var member in registry) order.Add(member);
            int k = 0; bool same = order.Count == reference.Count;
            foreach (var member in reference) { if (!same) break; same = ReferenceEquals(order[k++], member); }
            check(same, "Registry order matches HashSet order at step " + step);
        }
        registry.Clear();
        U.Object.DestroyImmediate(holder);
    }

    /// Pickup-style churn (collider enable/disable, re-layering, hierarchy
    /// activation, direct registry adds/removes, destroys, moves, bursts past
    /// the merge limit) against two worlds: incremental candidate updates and
    /// the full rebuild after every change (FullRebuilds). Masks are queried
    /// irregularly so some fall behind by several changes. Every ray's hits
    /// (collider, distance, normal, point, triangle, in order), every overlap
    /// list and every candidate set (members, order, bounds, native rows)
    /// must be identical.
    static void IncrementalMatchesRebuild(Action<bool, string> check)
    {
        U.Physics.active.Clear();
        var incremental = new QueryWorld();
        var rebuild = new QueryWorld { FullRebuilds = true };
        var random = new Random(20261206);
        var mesh = new U.Mesh
        {
            vertices = new[] { new U.Vector3(-1, -1, 0), new U.Vector3(-1, 1, 0), new U.Vector3(1, -1, 0), new U.Vector3(1, 1, 0) },
            triangles = new[] { 0, 1, 2, 2, 1, 3 }
        };
        int[] layers = { 0, 1, 2, 8, 10, 11, 31 };
        var parents = new System.Collections.Generic.List<U.GameObject>();
        var colliders = new System.Collections.Generic.List<U.Collider>();
        U.Collider Make(U.GameObject parent)
        {
            var go = new U.GameObject("churn");
            if (parent != null) go.transform.SetParent(parent.transform, false);
            go.transform.position = new U.Vector3((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 40);
            go.layer = layers[random.Next(layers.Length)];
            U.Collider c = random.Next(4) switch
            {
                0 => go.AddComponent<U.BoxCollider>(),
                1 => go.AddComponent<U.SphereCollider>(),
                2 => go.AddComponent<U.CapsuleCollider>(),
                _ => go.AddComponent<U.MeshCollider>(),
            };
            if (c is U.MeshCollider mc) mc.sharedMesh = mesh;
            // Some at equal distances, so the sort's tie order depends on candidate order.
            if (random.Next(5) == 0) go.transform.position = new U.Vector3(0, 0, 10);
            colliders.Add(c);
            return c;
        }
        for (int p = 0; p < 12; p++)
        {
            var parent = new U.GameObject("churn parent"); parents.Add(parent);
            for (int i = 0; i < 25; i++) Make(parent);
        }
        for (int i = 0; i < 60; i++) Make(null);
        int[] masks = { -1, 1 << 1, (1 << 1) | (1 << 2), 1 << 8, ~(1 << 4), (1 << 10) | (1 << 1), 1 << 31, 0 };
        var hitsA = new U.RaycastHit[64]; var hitsB = new U.RaycastHit[64];
        var overA = new U.Collider[64]; var overB = new U.Collider[64];
        var origins = new[] { new U.Vector3(0, 0, -1), new U.Vector3(.5f, .3f, -1), new U.Vector3(-.7f, -.2f, -1) };
        bool Bits(float x, float y) => BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y);
        bool BitsV(U.Vector3 x, U.Vector3 y) => Bits(x.x, y.x) && Bits(x.y, y.y) && Bits(x.z, y.z);
        int rays = 0, hitsCompared = 0;
        void Query(int mask, int step)
        {
            foreach (var origin in origins)
            foreach (var triggers in new[] { U.QueryTriggerInteraction.Collide, U.QueryTriggerInteraction.Ignore })
            {
                int a = incremental.Raycast(origin, U.Vector3.forward, 60, mask, triggers, hitsA);
                int b = rebuild.Raycast(origin, U.Vector3.forward, 60, mask, triggers, hitsB);
                check(a == b, $"Incremental ray count {a} vs {b}, mask {mask} step {step}");
                for (int i = 0; i < a; i++)
                    check(ReferenceEquals(hitsA[i].collider, hitsB[i].collider) && Bits(hitsA[i].distance, hitsB[i].distance)
                        && BitsV(hitsA[i].normal, hitsB[i].normal) && BitsV(hitsA[i].point, hitsB[i].point)
                        && hitsA[i].triangleIndex == hitsB[i].triangleIndex, $"Incremental ray hit {i}, mask {mask} step {step}");
                rays++; hitsCompared += a;
            }
            int oa = incremental.OverlapSphere(new U.Vector3(0, 0, 10), 6, mask, U.QueryTriggerInteraction.Collide, overA);
            int ob = rebuild.OverlapSphere(new U.Vector3(0, 0, 10), 6, mask, U.QueryTriggerInteraction.Collide, overB);
            check(oa == ob, $"Incremental overlap count, mask {mask} step {step}");
            for (int i = 0; i < oa; i++) check(ReferenceEquals(overA[i], overB[i]), $"Incremental overlap order, mask {mask} step {step}");
            check(incremental.CandidateDifferences(rebuild, mask) == 0, $"Incremental candidate set, mask {mask} step {step}");
        }
        foreach (int mask in masks) Query(mask, -1);
        for (int step = 0; step < 3000; step++)
        {
            var c = colliders[random.Next(colliders.Count)];
            int op = random.Next(100);
            if (c.destroyed) { colliders.Remove(c); continue; }
            if (op < 25) c.enabled = !c.enabled;
            else if (op < 50) c.gameObject.layer = layers[random.Next(layers.Length)];
            else if (op < 56) { var parent = parents[random.Next(parents.Count)]; parent.SetActive(!parent.activeSelf); }
            else if (op < 62) { var parent = parents[random.Next(parents.Count)]; parent.layer = layers[random.Next(layers.Length)];
                foreach (var t in parent.transform.children) t.gameObject.layer = parent.layer; }
            else if (op < 66) { if (!U.Physics.active.Remove(c)) U.Physics.active.Add(c); }
            else if (op < 70) { U.Object.DestroyImmediate(random.Next(2) == 0 ? c : c.gameObject); colliders.Remove(c); Make(random.Next(2) == 0 ? null : parents[random.Next(parents.Count)]); }
            else if (op < 78) c.transform.position += new U.Vector3(0, 0, (float)random.NextDouble() - .5f);
            else if (op < 80)
            {
                // A burst larger than the merge limit (a scene load's worth): sets reset.
                for (int k = 0; k < 600; k++) { var any = colliders[k % colliders.Count]; if (!any.destroyed) any.gameObject.layer = layers[(k + step) % layers.Length]; }
            }
            else if (op < 81 && random.Next(3) == 0) { U.Physics.active.Clear(); foreach (var any in colliders) if (!any.destroyed && any.enabled && any.gameObject.activeInHierarchy) U.Physics.active.Add(any); }
            // Query a random subset of masks: others fall behind and merge several changes later.
            if (random.Next(3) == 0) continue;
            foreach (int mask in masks) if (random.Next(3) != 0) Query(mask, step);
        }
        foreach (int mask in masks) Query(mask, 3000);
        check(rays > 10000 && hitsCompared > 10000, $"Incremental comparison exercised {rays} rays, {hitsCompared} hits");
        GD.Print($"QueryCandidateContract incremental vs rebuild: {rays} rays, {hitsCompared} hits identical, native rows {(KatamariReroll.Host.NativeCore.Enabled ? "on" : "off")}");
        foreach (var parent in parents) U.Object.DestroyImmediate(parent);
        foreach (var c in colliders) if (!c.destroyed) U.Object.DestroyImmediate(c.gameObject);
        U.Physics.active.Clear();
    }
}
