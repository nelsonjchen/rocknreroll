using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Physics;

/// Opt-in headless checks for lazy inverse invalidation and collider query geometry.
public partial class TransformQueryContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
            var parent = new U.GameObject("query-parent").transform;
            var child = new U.GameObject("query-child").transform;
            child.SetParent(parent, false);
            void InverseMatches(string name)
            {
                var expected = child.localToWorldMatrix.inverse;
                var actual = child.worldToLocalMatrix;
                for (int i = 0; i < 16; i++) Check(Math.Abs(expected[i] - actual[i]) < 1e-5f, name + " matrix " + i);
            }
            InverseMatches("initial");
            child.localPosition = new U.Vector3(2, 3, 4); InverseMatches("local position");
            parent.localRotation = U.Quaternion.Euler(15, 35, 22);
            parent.localScale = new U.Vector3(-2, 3, .5f); InverseMatches("inherited mirrored nonuniform scale");
            parent.localPosition = new U.Vector3(9, 2, -5);
            _ = child.position; // A world read must not mark the old inverse clean.
            InverseMatches("world read before inverse");
            child.localScale = U.Vector3.zero; InverseMatches("singular");
            child.localScale = U.Vector3.one; InverseMatches("restored");
            child.SetParent(null, false); InverseMatches("reparent");
            child.SetParent(parent, true); InverseMatches("world preserving reparent");
            _ = child.worldToLocalMatrix;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) _ = child.worldToLocalMatrix;
            Check(GC.GetAllocatedBytesForCurrentThread() == before, "Repeated inverse reads allocate nothing");

            U.Physics.backend = new KatamariReroll.HostPhysics.QueryWorld();
            var box = child.gameObject.AddComponent<U.BoxCollider>(); box.size = new U.Vector3(2, 2, 2);
            child.SetParent(null, false); child.localPosition = new U.Vector3(0, 0, 5);
            child.localRotation = U.Quaternion.identity; child.localScale = U.Vector3.one;
            bool Ray(out U.RaycastHit hit) => U.Physics.Raycast(U.Vector3.zero, U.Vector3.forward, out hit, 100);
            Check(Ray(out var hit) && Math.Abs(hit.distance - 4) < 1e-5f, "Initial box distance");
            child.localPosition = new U.Vector3(0, 0, 8);
            Check(Ray(out hit) && Math.Abs(hit.distance - 7) < 1e-5f, "Moved box invalidates inverse");
            parent.localPosition = new U.Vector3(0, 0, 2); parent.localRotation = U.Quaternion.identity; parent.localScale = new U.Vector3(-2, 3, 2);
            child.SetParent(parent, false);
            Check(Ray(out hit) && Math.Abs(hit.distance - 16) < 1e-5f && hit.normal.z < -.99f, "Inherited mirrored box distance and normal");
            parent.localPosition = new U.Vector3(0, 0, 4);
            Check(Ray(out hit) && Math.Abs(hit.distance - 18) < 1e-5f, "Parent motion invalidates query inverse");
            GD.Print($"TransformQueryContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
