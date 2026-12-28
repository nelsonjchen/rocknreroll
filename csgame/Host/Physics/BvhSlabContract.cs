using System;
using System.Reflection;
using Godot;
using KatamariReroll.HostPhysics;
using U = UnityEngine;

namespace KatamariReroll.Host.Physics;

/// Opt-in numeric boundary and multi-level BVH traversal checks. Dummy renderer.
public partial class BvhSlabContract : Node
{
    // Retained loop oracle: preserve the old query's IEEE handling even for
    // parallel rays on a face (0 * infinity), NaN limits and reversed bounds.
    static bool Reference(U.Vector3 min, U.Vector3 max, U.Vector3 origin, U.Vector3 inverse, float limit)
    {
        float near = 0, far = limit;
        for (int axis = 0; axis < 3; axis++)
        {
            float a = (min[axis] - origin[axis]) * inverse[axis];
            float b = (max[axis] - origin[axis]) * inverse[axis];
            if (a > b) (a, b) = (b, a);
            if (float.IsNaN(a)) a = float.NegativeInfinity;
            if (float.IsNaN(b)) b = float.PositiveInfinity;
            near = Math.Max(near, a);
            far = Math.Min(far, b);
            if (near > far) return false;
        }
        return true;
    }

    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool condition, string detail)
            {
                checks++;
                if (!condition) throw new Exception($"BVH check {checks}: {detail}");
            }

            var nodeType = typeof(MeshBvh).GetNestedType("Node", BindingFlags.NonPublic);
            var slab = typeof(MeshBvh).GetMethod("SlabHit", BindingFlags.NonPublic | BindingFlags.Static);
            var nodeMin = nodeType.GetField("min");
            var nodeMax = nodeType.GetField("max");
            void Compare(U.Vector3 min, U.Vector3 max, U.Vector3 origin, U.Vector3 inverse, float limit)
            {
                object node = Activator.CreateInstance(nodeType);
                nodeMin.SetValue(node, min);
                nodeMax.SetValue(node, max);
                bool actual = (bool)slab.Invoke(null, new object[] { node, origin, inverse, limit });
                Check(actual == Reference(min, max, origin, inverse, limit), "slab interval equivalence");
            }

            float[] values = { 0, BitConverter.Int32BitsToSingle(int.MinValue), 1, -1,
                float.Epsilon, -float.Epsilon, float.MaxValue, -float.MaxValue,
                float.PositiveInfinity, float.NegativeInfinity, float.NaN };
            foreach (float min in values)
            foreach (float max in values)
            foreach (float origin in values)
            foreach (float inverse in values)
            foreach (float limit in new[] { 0f, 1f, -1f, float.PositiveInfinity, float.NegativeInfinity, float.NaN })
            for (int axis = 0; axis < 3; axis++)
            {
                var lo = -U.Vector3.one; var hi = U.Vector3.one;
                var o = U.Vector3.zero; var inv = U.Vector3.one;
                lo[axis] = min; hi[axis] = max; o[axis] = origin; inv[axis] = inverse;
                Compare(lo, hi, o, inv, limit);
            }

            var random = new System.Random(90125);
            float Bits() => BitConverter.Int32BitsToSingle((int)random.NextInt64(int.MinValue, (long)int.MaxValue + 1));
            U.Vector3 Any() => new(Bits(), Bits(), Bits());
            for (int i = 0; i < 10000; i++) Compare(Any(), Any(), Any(), Any(), Bits());

            // Separated floor tiles force internal nodes and hits on different
            // leaves, with vertical rays parallel to both horizontal slabs.
            var vertices = new U.Vector3[64 * 3];
            var indices = new int[vertices.Length];
            for (int i = 0; i < 64; i++)
            {
                float x = (i % 8) * 4, z = (i / 8) * 4, y = i * .125f;
                vertices[i * 3] = new(x, y, z);
                vertices[i * 3 + 1] = new(x, y, z + 2);
                vertices[i * 3 + 2] = new(x + 2, y, z);
                for (int j = 0; j < 3; j++) indices[i * 3 + j] = i * 3 + j;
            }
            var bvh = new MeshBvh(new U.Mesh { vertices = vertices, triangles = indices });
            for (int i = 0; i < 64; i++)
            {
                var origin = vertices[i * 3] + new U.Vector3(.25f, 10, .25f);
                Check(bvh.Raycast(origin, new(0, -20, 0), false, out float u, out var normal, out int face)
                    && u == .5f && face == i && normal == new U.Vector3(0, 4, 0), "parallel floor hit");
                var below = origin - new U.Vector3(0, 20, 0);
                Check(!bvh.Raycast(below, new(0, 20, 0), false, out _, out _, out _), "backface excluded");
                Check(bvh.Raycast(below, new(0, 20, 0), true, out u, out normal, out face)
                    && u == .5f && face == i && normal == new U.Vector3(0, -4, 0), "backface enabled");
                Check(!bvh.Raycast(origin, new(0, -5, 0), true, out _, out _, out _), "short segment excluded");
            }
            // Identical overlapping triangles span multiple leaves. Preserve
            // the old right-before-left winner when hit distances are tied.
            var tiedVertices = new U.Vector3[12 * 3];
            var tiedIndices = new int[tiedVertices.Length];
            for (int i = 0; i < 12; i++)
            {
                tiedVertices[i * 3] = new(-1, 0, -1);
                tiedVertices[i * 3 + 1] = new(-1, 0, 1);
                tiedVertices[i * 3 + 2] = new(1, 0, -1);
                for (int j = 0; j < 3; j++) tiedIndices[i * 3 + j] = i * 3 + j;
            }
            var tied = new MeshBvh(new U.Mesh { vertices = tiedVertices, triangles = tiedIndices });
            Check(tied.Raycast(new(-.25f, 1, -.25f), new(0, -2, 0), false,
                out float tiedU, out var tiedNormal, out int tiedFace)
                && tiedU == .5f && tiedFace == 9 && tiedNormal == new U.Vector3(0, 4, 0),
                "overlapping leaves retain the original triangle tie winner");

            // Exponentially separated planes produce a deep right-heavy tree.
            // The former fixed 64-entry traversal stack silently dropped the
            // subtree containing the only plane inside this short segment.
            var deepVertices = new U.Vector3[110 * 3];
            var deepIndices = new int[deepVertices.Length];
            for (int i = 0; i < 110; i++)
            {
                float x = -MathF.ScaleB(1f, i);
                deepVertices[i * 3] = new(x, 0, 0);
                deepVertices[i * 3 + 1] = new(x, 1, 0);
                deepVertices[i * 3 + 2] = new(x, 0, 1);
                for (int j = 0; j < 3; j++) deepIndices[i * 3 + j] = i * 3 + j;
            }
            var deep = new MeshBvh(new U.Mesh { vertices = deepVertices, triangles = deepIndices });
            Check(deep.Raycast(new(0, .25f, .25f), new(-2, 0, 0), false,
                out float deepU, out var deepNormal, out int deepFace)
                && deepU == .5f && deepFace == 0 && deepNormal == U.Vector3.right,
                "deep tree retains the nearest plane instead of dropping a subtree");
            GD.Print($"BvhSlabContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
