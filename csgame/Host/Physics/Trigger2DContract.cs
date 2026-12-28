using System;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.HostPhysics;

public class Trigger2DRecorder : U.MonoBehaviour
{
    public int enters, stays, exits;
    public U.Collider2D other;
    public bool disableOther;
    public string order = "";
    void OnTriggerEnter2D(U.Collider2D value) { enters++; order += "+" + value.name; other = value; if (disableOther) value.enabled = false; }
    void OnTriggerStay2D(U.Collider2D value) { stays++; }
    void OnTriggerExit2D(U.Collider2D value) { exits++; order += "-" + value.name; }
}

public partial class Trigger2DContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool yes, string label) { checks++; if (!yes) throw new Exception(label); }
            void Step() => U.Physics2D.FixedStep();
            // Source-shaped cursor and link under a scaled, rotated Canvas.
            var canvas = new U.GameObject("canvas"); canvas.transform.localScale = new(.02f, .02f, 1);
            canvas.transform.rotation = U.Quaternion.Euler(0, 0, 30);
            var cursor = new U.GameObject("cursor"); cursor.transform.SetParent(canvas.transform, false);
            var trigger = cursor.AddComponent<U.BoxCollider2D>(); trigger.isTrigger = true; trigger.size = new(96.6f, 147.4f); trigger.offset = new(0, -44.4f);
            var body = cursor.AddComponent<U.Rigidbody2D>(); body.isKinematic = true; body.gravityScale = 0;
            var received = cursor.AddComponent<Trigger2DRecorder>(); received.enabled = false;
            var link = new U.GameObject("category link"); link.transform.SetParent(canvas.transform, false);
            var box = link.AddComponent<U.BoxCollider2D>(); box.size = new(100, 107); box.offset = new(0, -25);
            var counterpart = link.AddComponent<Trigger2DRecorder>();
            link.transform.localPosition = new(0, 385, 50); Step();
            Check(received.enters == 0, "Separated collection link");
            cursor.transform.localPosition = new(0, 385, -90); Step();
            Check(received.enters == 1 && counterpart.enters == 1 && received.other == box, "Scaled/rotated offset boxes enter in XY despite different Z; disabled script receives trigger");
            Step(); Check(received.enters == 1 && received.stays == 1, "Persistent overlap stays");
            cursor.transform.localPosition = U.Vector3.zero; Step();
            Check(received.exits == 1 && counterpart.exits == 1, "Pointer leaving link exits");
            // Rotated thin boxes whose AABBs overlap but oriented shapes do not.
            trigger.size = box.size = new(200, 10); trigger.offset = box.offset = U.Vector2.zero;
            link.transform.localPosition = new(0, 20, 0); Step();
            Check(received.enters == 1, "Oriented separation avoids false highlight from world AABB");
            link.transform.localPosition = U.Vector3.zero; body.simulated = false; Step();
            Check(received.enters == 1, "Unsimulated body does not produce contacts");
            body.simulated = true; body.bodyType = U.RigidbodyType2D.Static; Step();
            Check(received.enters == 1, "Static-static pair is silent");
            body.isKinematic = true; received.disableOther = true; Step();
            Check(received.enters == 2 && counterpart.enters == 2 && !box.enabled, "Callback can disable link without corrupting dispatch");
            int left = counterpart.exits;
            Step(); Check(received.exits == 2 && counterpart.exits == left + 1, "A link that is disabled is left (REROLL's Physics2DSettings: callbacks on disable)");
            Step(); Check(received.exits == 2, "    once");
            box.enabled = true; received.disableOther = false; Step();
            Check(received.enters == 3, "Reenabled link reenters");
            link.SetActive(false); Step();
            Check(received.exits == 3 && counterpart.exits == left + 1, "A link whose object is switched off is left; it hears nothing itself");
            link.SetActive(true); Step();
            Check(received.enters == 4, "Inactive hierarchy leaves registry and can reenter");
            var next = new U.GameObject("next link"); next.transform.SetParent(canvas.transform, false);
            next.AddComponent<U.BoxCollider2D>().size = new(200, 10); next.transform.localPosition = new(0, 300, 0); Step();
            received.order = ""; cursor.transform.localPosition = new(0, 300, 0); Step();
            Check(received.order == "-category link+next link", "Crossing to the next link in one step leaves the old one first");
            U.Object.DestroyImmediate(next); received.enters--; cursor.transform.localPosition = U.Vector3.zero; Step(); received.enters--;
            var cloned = U.Object.Instantiate(cursor); cloned.transform.position = new(1000, 0, 0);
            var cloneBox = cloned.GetComponent<U.BoxCollider2D>(); var cloneBody = cloned.GetComponent<U.Rigidbody2D>();
            Check(cloneBox.isTrigger && cloneBox.size == trigger.size && cloneBody.isKinematic && cloneBody.simulated && cloneBody.gravityScale == 0, "Instantiate preserves serialized 2D collider/body state");
            var parent = new U.GameObject("compound body"); parent.AddComponent<U.Rigidbody2D>().isKinematic = true;
            var parentReceiver = parent.AddComponent<Trigger2DRecorder>();
            link.transform.localPosition = new(0, 400, 0); Step();
            U.Object.DestroyImmediate(body); cursor.transform.SetParent(parent.transform, true);
            link.transform.localPosition = U.Vector3.zero; Step();
            Check(parentReceiver.enters == 1 && received.enters == 5, "Child collider dispatches to attached parent body");
            U.Object.DestroyImmediate(canvas); U.Object.DestroyImmediate(parent); U.Object.DestroyImmediate(cloned); Step();
            Check(U.Physics2D.active.Count == 0, "Scene teardown removes all 2D contacts/colliders");
            GD.Print($"Trigger2DContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
