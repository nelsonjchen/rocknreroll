using System;
using System.Diagnostics;
using Godot;
using KatamariReroll.HostPhysics;
using U = UnityEngine;

namespace KatamariReroll.Host.Physics;

/// Opt-in checks for shared/lazily decoded mesh query geometry. Dummy renderer.
public partial class MeshQueryContract : Node
{
    static U.Mesh Plane(float height) => new()
    {
        vertices = new[] { new U.Vector3(-2, height, -2), new U.Vector3(-2, height, 2),
            new U.Vector3(2, height, -2), new U.Vector3(2, height, 2) },
        triangles = new[] { 0, 1, 2, 2, 1, 3 }
    };

    public override void _Ready()
    {
        try
        {
            int checks = 0, decodes = 0;
            void Check(bool value, string name) { checks++; if (!value) throw new Exception(name); }
            U.Physics.active.Clear();
            var world = new QueryWorld();
            var mesh = new U.Mesh();
            mesh.loadArrays = target =>
            {
                decodes++;
                var plane = Plane(0);
                target.vertices = plane.vertices;
                target.triangles = plane.triangles;
            };
            var collider = new U.GameObject("mesh-query").AddComponent<U.MeshCollider>();
            collider.sharedMesh = mesh;
            var hits = new U.RaycastHit[4];
            var overlaps = new U.Collider[4];
            void Ray(float x, float height, U.MeshCollider expected)
            {
                int count = world.Raycast(new U.Vector3(x + .25f, 10, .1f), U.Vector3.down,
                    20, -1, U.QueryTriggerInteraction.Ignore, hits);
                Check(count == 1 && hits[0].collider == expected, "Mesh ray collider");
                Check(Math.Abs(hits[0].distance - (10 - height)) < 1e-5f
                    && hits[0].normal.y > .999f, "Mesh ray distance and outward normal");
            }
            Ray(0, 0, collider);
            Check(decodes == 1, "Lazy mesh decoded once");
            Check(world.OverlapSphere(new U.Vector3(.25f, .1f, .1f), .2f, -1,
                U.QueryTriggerInteraction.Ignore, overlaps) == 1 && overlaps[0] == collider,
                "Closest-point query shares the decoded surface");
            collider.transform.position = new U.Vector3(0, 3, 0);
            Ray(0, 3, collider);
            collider.transform.localScale = new U.Vector3(-2, 2, .5f);
            Ray(0, 3, collider);

            var clone = U.Object.Instantiate(collider);
            clone.transform.position = new U.Vector3(10, 1, 0);
            Check(ReferenceEquals(clone.sharedMesh, mesh), "Collider clone retains shared mesh");
            Ray(10, 1, clone);
            collider.enabled = false;
            Check(world.Raycast(new U.Vector3(.25f, 10, .1f), U.Vector3.down, 20, -1,
                U.QueryTriggerInteraction.Ignore, hits) == 0, "Disabled mesh is excluded");
            collider.enabled = true;
            collider.sharedMesh = Plane(2);
            Ray(0, 7, collider);
            Ray(10, 1, clone); // Replacing one collider's mesh must not alter the other.
            Check(decodes == 1, "Shared queries do not decode again");
            collider.sharedMesh = null;
            Check(world.Raycast(new U.Vector3(.25f, 10, .1f), U.Vector3.down, 20, -1,
                U.QueryTriggerInteraction.Ignore, hits) == 0, "Null mesh removes query geometry");
            collider.sharedMesh = mesh;
            Ray(0, 3, collider);

            for (int i = 0; i < 100; i++) Ray(0, 3, collider);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
                world.Raycast(new U.Vector3(.25f, 10, .1f), U.Vector3.down, 20, -1,
                    U.QueryTriggerInteraction.Ignore, hits);
            Check(GC.GetAllocatedBytesForCurrentThread() == allocated, "Warm mesh rays allocate nothing");

            // No place on the triangle is nearer than the closest point, which lies on it; thin and empty triangles too.
            var random = new Random(1);
            U.Vector3 Any() => new((float)random.NextDouble() * 6 - 3, (float)random.NextDouble() * 6 - 3, (float)random.NextDouble() * 6 - 3);
            float nearer = 0, off = 0;
            for (int i = 0; i < 2000; i++)
            {
                U.Vector3 corner = Any(), e1 = Any(), e2 = i % 10 == 0 ? e1 * .5f : i % 10 == 1 ? U.Vector3.zero : Any(), p = Any();
                var closest = MeshBvh.ClosestOnTriangle(p, corner, e1, e2);
                float distance = (closest - p).magnitude, own = float.MaxValue;
                for (int a = 0; a <= 40; a++)
                    for (int b = 0; a + b <= 40; b++)
                    {
                        var place = corner + e1 * (a / 40f) + e2 * (b / 40f);
                        nearer = Math.Max(nearer, distance - (place - p).magnitude);
                        own = Math.Min(own, (place - closest).magnitude);
                    }
                off = Math.Max(off, own);
            }
            Check(nearer < 1e-4f, $"Closest point of a triangle: {nearer} nearer elsewhere");
            Check(off < .2f, $"Closest point is on the triangle: {off} off"); // the grid's places are up to .2 apart

            GD.Print($"MeshQueryContract PASS {checks}");
            if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--query-benchmark") >= 0) Benchmark(world);
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    // Synthetic query throughput only; never substitutes for native frame measurements.
    static void Benchmark(QueryWorld world)
    {
        U.Physics.active.Clear();
        var mesh = Plane(0);
        for (int i = 0; i < 64; i++)
        {
            var collider = new U.GameObject("query-benchmark").AddComponent<U.MeshCollider>();
            collider.sharedMesh = mesh;
            collider.transform.position = new U.Vector3(i * 5, 0, 0);
        }
        var hits = new U.RaycastHit[1];
        for (int pass = 0; pass < 8; pass++)
        {
            long begin = Stopwatch.GetTimestamp();
            ulong cpuBegin = ThreadCpuClock.Nanoseconds();
            int found = 0;
            for (int i = 0; i < 10000; i++)
                found += world.Raycast(new U.Vector3((i % 64) * 5 + .25f, 10, .1f),
                    U.Vector3.down, 20, -1, U.QueryTriggerInteraction.Ignore, hits);
            ulong cpuEnd = ThreadCpuClock.Nanoseconds();
            double wallMs = (Stopwatch.GetTimestamp() - begin) * 1000.0 / Stopwatch.Frequency;
            if (found != 10000) throw new Exception("Benchmark ray results changed");
            GD.Print($"MeshQueryBenchmark pass={pass} queries=10000 cpuMs={ThreadCpuClock.Milliseconds(cpuBegin, cpuEnd):F6} wallMs={wallMs:F6}");
        }
    }
}
