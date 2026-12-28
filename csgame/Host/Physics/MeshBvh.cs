using System;
using UnityEngine;

namespace KatamariReroll.HostPhysics;

/// Bounding volume hierarchy over a mesh's triangles in mesh-local space.
/// A triangle's front face is the side its Unity winding normal
/// cross(v1 - v0, v2 - v0) points to.
public sealed class MeshBvh
{
    struct Node
    {
        public Vector3 min, max;
        public int firstChild, next; // right child first; next node after this subtree, or -1
        public int start, count; // triangle range for leaves
    }

    const int LeafSize = 4;

    struct Tri { public Vector3 v0, e1, e2, normal; }

    // One unmanaged block, freed with this tree: the RcMesh header that the ray kernel (NativeCore) reads, then
    // nodes, triangle order and triangles. The queries here read the same block, so a method that uses it
    // keeps this alive to its end. Meshes don't change their query geometry, so it never goes stale.
    readonly unsafe void* block;
    readonly unsafe Node* nodes;
    readonly unsafe int* order;
    readonly unsafe Tri* triangles;
    readonly int nodeCount;

    public int TriangleCount { get; }

    internal unsafe void* NativeBlock => block;

    unsafe ~MeshBvh()
    {
        if (block != null) System.Runtime.InteropServices.NativeMemory.AlignedFree(block);
    }

    /// The hit normal Raycast reports for triangle t along `segment`.
    internal unsafe Vector3 FacingNormal(int t, Vector3 segment)
    {
        var normal = triangles[t].normal;
        GC.KeepAlive(this);
        return Vector3.Dot(segment, normal) < 0f ? normal : -normal;
    }

    /// Local-space bounds of every triangle (the root node), for broad-phase culling.
    internal unsafe bool Bounds(out Vector3 min, out Vector3 max)
    {
        if (nodeCount == 0) { min = max = default; return false; }
        min = nodes[0].min; max = nodes[0].max;
        GC.KeepAlive(this);
        return true;
    }

    public MeshBvh(Mesh mesh) : this(mesh.vertices, mesh.triangles) { }

    /// Pure over the arrays (no Unity or Godot calls), so it can be built on a
    /// worker from arrays the main thread read (Render.MeshWarm).
    public unsafe MeshBvh(Vector3[] vertices, int[] indices)
    {
        int count = TriangleCount = indices.Length / 3;
        var work = new Builder(count);
        for (var i = 0; i < count; i++)
        {
            var a = vertices[indices[i * 3]];
            var b = vertices[indices[i * 3 + 1]];
            var c = vertices[indices[i * 3 + 2]];
            work.order[i] = i;
            work.centroid[i] = (a + b + c) / 3f;
            work.bmin[i] = Vector3.Min(a, Vector3.Min(b, c));
            work.bmax[i] = Vector3.Max(a, Vector3.Max(b, c));
        }
        if (count > 0) work.Build(0, count, -1);
        nodeCount = work.nodeCount;

        long header = 32, nodeBytes = (long)nodeCount * sizeof(Node), orderBytes = ((long)count * 4 + 15) & ~15L;
        block = System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)(header + nodeBytes + orderBytes + (long)count * sizeof(Tri)), 16);
        nodes = (Node*)((byte*)block + header);
        order = (int*)((byte*)nodes + nodeBytes);
        triangles = (Tri*)((byte*)order + orderBytes);
        *(int*)block = count;
        *(int*)((byte*)block + 4) = nodeCount;
        *(void**)((byte*)block + 8) = nodes;
        *(void**)((byte*)block + 16) = order;
        *(void**)((byte*)block + 24) = triangles;
        work.nodes.AsSpan(0, nodeCount).CopyTo(new Span<Node>(nodes, nodeCount));
        work.order.CopyTo(new Span<int>(order, count));
        for (var i = 0; i < count; i++)
        {
            var a = vertices[indices[i * 3]];
            var e1 = vertices[indices[i * 3 + 1]] - a;
            var e2 = vertices[indices[i * 3 + 2]] - a;
            triangles[i] = new Tri { v0 = a, e1 = e1, e2 = e2, normal = Vector3.Cross(e1, e2) };
        }
    }

    // Only while a tree is built. The nodes allow for worst-case splits; the tree keeps those used.
    sealed class Builder(int count)
    {
        internal readonly Node[] nodes = new Node[Math.Max(1, 2 * count)];
        internal readonly int[] order = new int[count];
        internal readonly Vector3[] centroid = new Vector3[count], bmin = new Vector3[count], bmax = new Vector3[count];
        internal int nodeCount;

        internal int Build(int start, int count, int next)
        {
            var index = nodeCount++;
            var min = bmin[order[start]];
            var max = bmax[order[start]];
            var cmin = centroid[order[start]];
            var cmax = cmin;
            for (var i = start + 1; i < start + count; i++)
            {
                var t = order[i];
                min = Vector3.Min(min, bmin[t]);
                max = Vector3.Max(max, bmax[t]);
                cmin = Vector3.Min(cmin, centroid[t]);
                cmax = Vector3.Max(cmax, centroid[t]);
            }
            nodes[index] = new Node { min = min, max = max, firstChild = -1, next = next, start = start, count = count };
            if (count <= LeafSize) return index;
            var extent = cmax - cmin;
            var axis = extent.x > extent.y ? (extent.x > extent.z ? 0 : 2) : (extent.y > extent.z ? 1 : 2);
            var split = (cmin[axis] + cmax[axis]) * 0.5f;
            var mid = start;
            for (var i = start; i < start + count; i++)
            {
                if (centroid[order[i]][axis] < split)
                {
                    (order[i], order[mid]) = (order[mid], order[i]);
                    mid++;
                }
            }
            if (mid == start || mid == start + count) mid = start + count / 2;
            // Thread the original right-before-left traversal into the immutable
            // nodes. A missed/completed right subtree continues at its left sibling;
            // a completed left subtree continues after their parent. Raycasts need
            // no per-query traversal stack and keep the same triangle tie order.
            var left = Build(start, mid - start, next);
            var right = Build(mid, start + count - mid, left);
            nodes[index].firstChild = right;
            return index;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    static bool SlabHit(in Node n, Vector3 o, Vector3 invD, float tMax)
    {
        // Named fields avoid Vector3's indexed-axis switches at every BVH
        // node. Preserve axis order and the parallel/on-face NaN rules.
        float t0 = 0f, t1 = tMax;
        return SlabAxis(n.min.x, n.max.x, o.x, invD.x, ref t0, ref t1)
            && SlabAxis(n.min.y, n.max.y, o.y, invD.y, ref t0, ref t1)
            && SlabAxis(n.min.z, n.max.z, o.z, invD.z, ref t0, ref t1);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    static bool SlabAxis(float min, float max, float origin, float inverseDirection, ref float t0, ref float t1)
    {
        var ta = (min - origin) * inverseDirection;
        var tb = (max - origin) * inverseDirection;
        if (ta > tb) (ta, tb) = (tb, ta);
        if (float.IsNaN(ta)) ta = float.NegativeInfinity;
        if (float.IsNaN(tb)) tb = float.PositiveInfinity;
        // ta/tb have no NaNs after the replacements above. Only interval
        // comparisons observe these limits, so signed-zero selection need
        // not run through Math.Min/Max at every node. An initial NaN t1
        // remains NaN, preserving the existing unordered comparison rule.
        if (ta > t0) t0 = ta;
        if (tb < t1) t1 = tb;
        return !(t0 > t1);
    }

    /// Nearest hit along origin + u * segment, u in [0, 1].
    public unsafe bool Raycast(Vector3 origin, Vector3 segment, bool backfaces, out float u, out Vector3 hitNormal, out int triangle)
    {
        u = 1f;
        hitNormal = Vector3.zero;
        triangle = -1;
        if (TriangleCount == 0) return false;
        var invD = new Vector3(1f / segment.x, 1f / segment.y, 1f / segment.z);
        var next = 0;
        var best = 1f;
        var found = false;
        while (next >= 0)
        {
            ref readonly var n = ref nodes[next];
            next = n.next;
            if (!SlabHit(n, origin, invD, best)) continue;
            if (n.firstChild < 0)
            {
                for (var i = n.start; i < n.start + n.count; i++)
                {
                    var t = order[i];
                    var facing = Vector3.Dot(segment, triangles[t].normal);
                    if (!backfaces && facing >= 0f) continue;
                    // A hit exactly at the segment's end counts, as in PhysX (t <= maxDistance): the sim's
                    // landing rays end on the ground they rest on.
                    if (!Triangle(origin, segment, t, out var hitU) || (found ? hitU >= best : hitU > best)) continue;
                    best = hitU;
                    found = true;
                    triangle = t;
                    hitNormal = facing < 0f ? triangles[t].normal : -triangles[t].normal;
                }
            }
            else next = n.firstChild;
        }
        u = best;
        GC.KeepAlive(this);
        return found;
    }

    /// Point on triangle t where origin + u * segment crosses it, from the triangle's barycentric
    /// coordinates (PhysX reports mesh hit points from the triangle, not from the ray).
    public unsafe Vector3 HitPoint(int t, Vector3 o, Vector3 d)
    {
        var tri = triangles[t];
        GC.KeepAlive(this);
        var p = Vector3.Cross(d, tri.e2);
        var inv = 1f / Vector3.Dot(tri.e1, p);
        var s = o - tri.v0;
        var bu = Vector3.Dot(s, p) * inv;
        var bv = Vector3.Dot(d, Vector3.Cross(s, tri.e1)) * inv;
        return tri.v0 + tri.e1 * bu + tri.e2 * bv;
    }

    // Möller–Trumbore, two-sided arithmetic (culling is decided above).
    unsafe bool Triangle(Vector3 o, Vector3 d, int t, out float u)
    {
        ref readonly var tri = ref triangles[t];
        u = 0f;
        var p = Vector3.Cross(d, tri.e2);
        var det = Vector3.Dot(tri.e1, p);
        if (Math.Abs(det) < 1E-12f) return false;
        var inv = 1f / det;
        var s = o - tri.v0;
        var bu = Vector3.Dot(s, p) * inv;
        if (bu < 0f || bu > 1f) return false;
        var q = Vector3.Cross(s, tri.e1);
        var bv = Vector3.Dot(d, q) * inv;
        if (bv < 0f || bu + bv > 1f) return false;
        u = Vector3.Dot(tri.e2, q) * inv;
        return u >= 0f && u <= 1f;
    }

    public unsafe Vector3 ClosestPoint(Vector3 p)
    {
        var best = p;
        var bestDistance = float.MaxValue;
        for (var t = 0; t < TriangleCount; t++)
        {
            var c = ClosestOnTriangle(p, triangles[t].v0, triangles[t].e1, triangles[t].e2);
            var d = (c - p).sqrMagnitude;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = c;
            }
        }
        GC.KeepAlive(this);
        return best;
    }

    /// The nearest point of the triangle with a corner and the two sides from it: straight down onto it where that lies inside,
    /// else on the nearest of its sides.
    internal static Vector3 ClosestOnTriangle(Vector3 p, Vector3 corner, Vector3 e1, Vector3 e2)
    {
        var normal = Vector3.Cross(e1, e2);
        float square = normal.sqrMagnitude;
        if (square > 0f)
        {
            float along1 = Vector3.Dot(Vector3.Cross(p - corner, e2), normal) / square, along2 = Vector3.Dot(Vector3.Cross(e1, p - corner), normal) / square;
            if (along1 >= 0f && along2 >= 0f && along1 + along2 <= 1f) return corner + e1 * along1 + e2 * along2;
        }
        var nearest = OnSide(p, corner, e1);
        foreach (var other in stackalloc[] { OnSide(p, corner, e2), OnSide(p, corner + e1, e2 - e1) })
            if ((other - p).sqrMagnitude < (nearest - p).sqrMagnitude) nearest = other;
        return nearest;
    }

    static Vector3 OnSide(Vector3 p, Vector3 from, Vector3 side)
    {
        float length = side.sqrMagnitude;
        return length > 0f ? from + side * Math.Clamp(Vector3.Dot(p - from, side) / length, 0f, 1f) : from;
    }
}
