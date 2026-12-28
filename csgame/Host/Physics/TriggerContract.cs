using System;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.HostPhysics;

public class TriggerRecorder : U.MonoBehaviour
{
    public int enters, stays, exits;
    public U.Collider other;
    public bool disableOther;
    public U.Transform reparentOther;
    void OnTriggerEnter(U.Collider value) { enters++; other = value; if (reparentOther != null) value.transform.SetParent(reparentOther); if (disableOther) value.enabled = false; }
    void OnTriggerStay(U.Collider value) { stays++; }
    void OnTriggerExit(U.Collider value) { exits++; }
}
public partial class TriggerContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0; void Check(bool yes, string name) { checks++; if (!yes) throw new Exception(name); }
            var backend = new QueryWorld(); U.Physics.backend = backend;
            void Step() => ((U.IPhysicsStepBackend)backend).FixedStep();
            var ball = new U.GameObject("kinematic trigger"); var sphere = ball.AddComponent<U.SphereCollider>(); sphere.radius = .5f; sphere.isTrigger = true;
            var body = ball.AddComponent<U.Rigidbody>(); body.isKinematic = true;
            var received = ball.AddComponent<TriggerRecorder>(); received.enabled = false;
            var target = new U.GameObject("menu card"); var box = target.AddComponent<U.BoxCollider>(); box.size = new U.Vector3(1, 1, 1);
            target.transform.position = new U.Vector3(3, 0, 0); var counterpart = target.AddComponent<TriggerRecorder>();
            Step(); Check(received.enters == 0, "Separated shapes");
            target.transform.position = new U.Vector3(.9f, 0, 0); Step();
            Check(received.enters == 1 && counterpart.enters == 1 && received.other == box, "Kinematic sphere enters box; disabled scripts receive callback");
            Step(); Check(received.enters == 1 && received.stays == 1, "Persistent pair stays without repeating enter");
            target.transform.position = new U.Vector3(3, 0, 0); Step(); Check(received.exits == 1 && counterpart.exits == 1, "Separated pair exits");
            target.transform.position = new U.Vector3(.9f, 0, 0); U.Physics.IgnoreCollision(sphere, box); Step(); Check(received.enters == 1, "Ignored collider pair");
            U.Physics.IgnoreCollision(sphere, box, false); target.layer = 9; U.Physics.IgnoreLayerCollision(0, 9); Step(); Check(received.enters == 1, "Ignored layer pair");
            U.Physics.IgnoreLayerCollision(9, 0, false); body.detectCollisions = false; Step(); Check(received.enters == 1, "Rigidbody detectCollisions");
            body.detectCollisions = true; received.disableOther = true; Step(); Check(received.enters == 2 && counterpart.enters == 2 && !box.enabled, "Callback may disable other without corrupting pair dispatch");
            Step(); Check(received.exits == 1, "Disabled collider removal does not synthesize exit");
            received.disableOther = false; box.enabled = true; Step(); Check(received.enters == 3, "Reenabled collider reenters");
            var parent = new U.GameObject("compound body"); var compound = parent.AddComponent<U.Rigidbody>(); compound.isKinematic = true; var parentReceiver = parent.AddComponent<TriggerRecorder>();
            U.Object.DestroyImmediate(body); ball.transform.SetParent(parent.transform, false);
            target.transform.position = new U.Vector3(3, 0, 0); Step(); target.transform.position = new U.Vector3(.9f, 0, 0); Step();
            Check(parentReceiver.enters == 1 && received.enters == 4, "Collider child and rigidbody owner both receive trigger");
            target.transform.position = new U.Vector3(3, 0, 0); Step();
            received.reparentOther = ball.transform; target.transform.position = new U.Vector3(.9f, 0, 0); Step();
            Check(parentReceiver.enters == 2 && received.enters == 5, "Reparenting other in callback preserves detected body recipients");
            U.Object.DestroyImmediate(compound); Step(); Check(received.enters == 5, "Static-static pair produces no new enter");
            U.Object.DestroyImmediate(parent); U.Object.DestroyImmediate(target);

            var lastTrigger = new U.GameObject("last trigger");
            var lastSphere = lastTrigger.AddComponent<U.SphereCollider>(); lastSphere.isTrigger = true;
            lastTrigger.AddComponent<U.Rigidbody>().isKinematic = true;
            var lastRecorder = lastTrigger.AddComponent<TriggerRecorder>();
            var staticTarget = new U.GameObject("static target"); staticTarget.AddComponent<U.BoxCollider>();
            Step(); Check(lastRecorder.enters == 1, "Last trigger enters");
            lastSphere.isTrigger = false; Step();
            Check(lastRecorder.exits == 1, "Last live trigger becoming solid still dispatches exit");
            Step(); Check(lastRecorder.exits == 1 && lastRecorder.stays == 0, "No-trigger steps drain the old pair once");
            lastSphere.isTrigger = true; Step();
            Check(lastRecorder.enters == 2, "Trigger flag change without registry mutation reenters");
            lastSphere.enabled = false; Step();
            Check(lastRecorder.exits == 1, "Removing last active trigger preserves disabled exit rule");
            lastSphere.isTrigger = false; lastSphere.enabled = true; Step();
            Check(lastRecorder.enters == 2, "Reenabled solid collider remains silent");
            lastSphere.isTrigger = true; Step();
            Check(lastRecorder.enters == 3, "Solid-to-trigger change takes effect on next step");
            var newParent = new U.GameObject("new compound body");
            U.Object.DestroyImmediate(lastTrigger.GetComponent<U.Rigidbody>());
            lastTrigger.transform.SetParent(newParent.transform, false); Step();
            Check(lastRecorder.exits == 2, "Removing the only body ends overlap");
            newParent.AddComponent<U.Rigidbody>().isKinematic = true; Step();
            Check(lastRecorder.enters == 4, "New parent body is resolved when a trigger exists");
            U.Object.DestroyImmediate(newParent); U.Object.DestroyImmediate(staticTarget); Step();
            GD.Print($"TriggerContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
