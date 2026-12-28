// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Godot;
using KatamariReroll.Data;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

static class MeshBridge
{
    public static Vector3 Vector(U.Vector3 v) => new(v.x, v.y, -v.z);
    public static Color Color(U.Color c) => new(c.r, c.g, c.b, c.a);
    public static Transform3D Transform(U.Matrix4x4 m) => new(
        new Basis(new Vector3(m.m00, m.m10, -m.m20), new Vector3(m.m01, m.m11, -m.m21), new Vector3(-m.m02, -m.m12, m.m22)),
        new Vector3(m.m03, m.m13, -m.m23));

    /// `--profile-frames`: a mesh built when a draw first needs it shows as `mesh.build`
    /// in that frame's hitch line (MeshWarm builds ahead of use under its own section).
    public static Godot.Mesh Build(U.Mesh mesh, bool warm = false)
    {
        if (mesh.godotMesh != null) return mesh.godotMesh;
        long start = U.FrameProfile.Enabled && !warm ? U.FrameProfile.Now : 0;
        try { return BuildNew(mesh); }
        finally { if (start != 0) U.FrameProfile.Section("mesh.build", start); }
    }
    static Godot.Mesh BuildNew(U.Mesh mesh)
    {
        // Read the side file once: fill pending Unity arrays from the same bytes
        // that provide the index and skinning streams below.
        byte[] bytes = null;
        if (mesh.source is MeshSource pending && mesh.loadArrays != null)
        {
            if (!mesh.ReadsNow) return new ArrayMesh(); // not kept
            try { bytes = SideFiles.Read(pending.Path); }
            catch (Exception e)
            {
                mesh.ReadFailed(e);
                if (UnreadFiles.Unreadable(e)) return new ArrayMesh();
                throw;
            }
            mesh.loadArrays = null;
            if (bytes != null) MeshArrays.Fill(mesh, pending, bytes);
        }
        var result = new ArrayMesh();
        var vertices = mesh.vertices.Select(Vector).ToArray();
        if (vertices.Length == 0) { mesh.godotMesh = result; return result; }
        var arrays = EngineValues.SurfaceArrays(); using var own = arrays.Own();
        arrays.Put(Godot.Mesh.ArrayType.Vertex, vertices);
        if (mesh.normals.Length == vertices.Length) arrays.Put(Godot.Mesh.ArrayType.Normal, mesh.normals.Select(Vector).ToArray());
        if (mesh.uv.Length == vertices.Length) arrays.Put(Godot.Mesh.ArrayType.TexUV, mesh.uv.Select(v => new Vector2(v.x, v.y)).ToArray());
        if (mesh.colors.Length == vertices.Length) arrays.Put(Godot.Mesh.ArrayType.Color, mesh.colors.Select(Color).ToArray());
        // Mirroring Z (Vector) already maps Unity's clockwise front faces onto
        // Godot's front-face winding; reordering indices too would turn every
        // mesh inside out (see CullContract).
        void Surface(int[] indices)
        {
            arrays.Put(Godot.Mesh.ArrayType.Index, indices);
            if (indices.Length > 0) result.AddSurface(arrays);
        }
        if (mesh.source is MeshSource source)
        {
            bytes ??= SideFiles.Read(source.Path) ?? throw new FileNotFoundException("Mesh side data missing", source.Path);
            if (source.Weights is { } weights && source.Joints is { } joints)
            {
                arrays.Put(Godot.Mesh.ArrayType.Weights, MeshArrays.Floats(bytes, weights).ToArray());
                arrays.Put(Godot.Mesh.ArrayType.Bones, MemoryMarshal.Cast<byte, int>(bytes.AsSpan(joints.Offset, vertices.Length * 16)).ToArray());
            }
            foreach (var sub in source.Submeshes)
                Surface(MemoryMarshal.Cast<byte, int>(bytes.AsSpan(sub.Offset, sub.Count * 4)).ToArray());
        }
        else Surface((int[])mesh.triangles.Clone());
        mesh.godotMesh = result;
        return result;
    }

    public static Godot.Material Material(U.Material source) => MaterialBridge.Material(source);
}
