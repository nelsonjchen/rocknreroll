using System;
using System.Text.Json;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Logic-only rendering contracts; run with --headless (Dummy renderer).
public partial class RenderContractTest : Node
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static bool Near(float a, float b) => Math.Abs(a - b) < 0.0001f;
    public override void _Ready()
    {
        try
        {
            // CRC digit counts change encrypted JSON padding, so cover every
            // decimal width through the real recovered system-save codec.
            foreach (var crc in new[] { "0", "10", "100", "1000", "10000", "100000", "1000000", "10000000", "100000000", "4294967295" })
            {
                var saved = new SystemSaveData(); saved.SetData("crcSlot1", crc);
                var loaded = new SystemSaveData();
                Check(loaded.SetBytes(saved.GetBytes()) && loaded.GetData("crcSlot1") == crc, "zero-padded original system save roundtrip: " + crc);
            }
            var unity = U.Matrix4x4.TRS(new U.Vector3(2, 3, 4), U.Quaternion.Euler(17, 43, 9), new U.Vector3(2, 1, 3));
            var point = new U.Vector3(5, -2, 1);
            var expected = MeshBridge.Vector(unity.MultiplyPoint3x4(point));
            var observed = MeshBridge.Transform(unity) * MeshBridge.Vector(point);
            Check(expected.DistanceTo(observed) < 0.0001f, "C*M*C preserves transformed points");
            var mesh = new U.Mesh { vertices = new[] { U.Vector3.zero, U.Vector3.right, U.Vector3.up }, triangles = new[] { 0, 1, 2 }, uv = new[] { new U.Vector2(0, 0), new U.Vector2(1, 0), new U.Vector2(0, 1) } };
            var built = MeshBridge.Build(mesh);
            var arrays = built.SurfaceGetArrays(0);
            var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            // Mirroring Z already turns Unity's clockwise front faces into Godot's
            // counter-clockwise ones, so indices pass through unchanged
            // (the native CullContract draws both windings and checks the culling).
            Check(indices[0] == 0 && indices[1] == 1 && indices[2] == 2, "Z mirror keeps Unity triangle order");
            // Negative-scale (mirrored) objects keep a negative determinant through
            // C*M*C, so Godot flips their culling per instance as Unity does.
            var mirrored = U.Matrix4x4.TRS(new U.Vector3(1, 0, 0), U.Quaternion.Euler(0, 30, 0), new U.Vector3(-1, 1, 1));
            Check(MeshBridge.Transform(mirrored).Basis.Determinant() < 0 && MeshBridge.Transform(unity).Basis.Determinant() > 0, "mirrored transforms keep their handedness");
            Check(uvs[2] == new Vector2(0, 1), "mesh UV row convention unchanged");
            var empty = new U.Mesh(); Check(ReferenceEquals(MeshBridge.Build(empty), empty.godotMesh), "empty meshes cache resources");
            var clipJson = JsonDocument.Parse("""
            {"m_ClipBindingConstant":{"genericBindings":[{"path":0,"attribute":1,"typeID":4}]},
             "m_MuscleClip":{"m_Clip":{"data":{"m_StreamedClip":{"curveCount":0,"data":[]},
             "m_DenseClip":{"m_CurveCount":3,"m_FrameCount":2,"m_SampleRate":1,"m_BeginTime":0,"m_SampleArray":[0,2,4,10,4,8]},"m_ConstantClip":{"data":[]}}}}}
            """);
            var controllerJson = JsonDocument.Parse("""
            {"m_Controller":{"m_StateMachineArray":[{"data":{"m_DefaultState":0,"m_StateConstantArray":[{"data":{"m_NameID":1,"m_FullPathID":2,"m_PathID":2,"m_Speed":1,"m_BlendTreeConstantArray":[{"data":{"m_NodeArray":[{"data":{"m_ClipID":0}}]}}]}}]}}]}}
            """);
            var go = new U.GameObject("animation-contract");
            var animator = go.AddComponent<U.Animator>();
            animator.runtimeAnimatorController = new U.RuntimeAnimatorController { source = controllerJson.RootElement, animationClips = new[] { new U.AnimationClip { source = clipJson.RootElement, length = 1, isLooping = true } } };
            var backend = new NativeAnimator(); backend.Update(animator, 0.25f);
            Check(Near(go.transform.localPosition.x, 2.5f) && Near(go.transform.localPosition.y, 2.5f), "dense curves interpolate");
            backend.Update(animator, 1f);
            Check(Near(go.transform.localPosition.x, 2.5f), "looped clip sample wraps without resetting normalized time");
            Check(Near(backend.GetState(animator, 0, false).normalizedTime, 1.25f), "normalized time includes completed loops");
            backend.Play(animator, 1, 0, 0.5f);
            Check(Near(go.transform.localPosition.z, 6), "Play seeks and samples immediately");
            GD.Print("render-contract: PASS padded system-save roundtrips, coordinates, winding, UVs, empty mesh, dense clip interpolation, loop, seek");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
    }
}
