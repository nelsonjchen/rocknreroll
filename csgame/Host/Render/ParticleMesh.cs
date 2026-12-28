// SPDX-License-Identifier: MIT
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    static readonly StringName meshPivotUniform=new("mesh_pivot");

    internal static U.Vector3 MeshPivot(U.Bounds bounds,U.Vector3 pivot)=>
        U.Vector3.Scale(bounds.size,new U.Vector3(pivot.x,pivot.y,-pivot.z));

    // World, View and Facing alignment retain emitter-transformed centers and
    // scales. Orientation is relative to world axes or, for View and Facing,
    // the per-camera basis applied in the vertex shader.
    internal static U.Matrix4x4 AlignedMeshTransform(U.Vector3 position,U.Quaternion rotation,U.Vector3 size,U.Matrix4x4 simulation,bool world)
    {
        var scale=new U.Vector3(simulation.MultiplyVector(U.Vector3.right).magnitude,
            simulation.MultiplyVector(U.Vector3.up).magnitude,simulation.MultiplyVector(U.Vector3.forward).magnitude);
        return U.Matrix4x4.TRS(world?position:simulation.MultiplyPoint3x4(position),rotation,U.Vector3.Scale(size,scale));
    }
}
