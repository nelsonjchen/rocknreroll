using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.HostPhysics;

public partial class CapsuleTriggerContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            var backend = new QueryWorld(); U.Physics.backend = backend;
            void Step() => ((U.IPhysicsStepBackend)backend).FixedStep();
            var root = new U.GameObject("rotatable fixture");
            var actor = new U.GameObject("hub prince"); actor.transform.SetParent(root.transform, false);
            actor.AddComponent<U.Rigidbody>().isKinematic = true;
            var capsule = actor.AddComponent<U.CapsuleCollider>(); capsule.isTrigger = true; capsule.radius = .25f; capsule.height = 4;
            var received = actor.AddComponent<TriggerRecorder>();
            var icon = new U.GameObject("mission icon"); icon.transform.SetParent(root.transform, false);
            var box = icon.AddComponent<U.BoxCollider>(); box.size = new U.Vector3(.5f, .5f, .5f);
            var sphere = icon.AddComponent<U.SphereCollider>(); sphere.radius = .25f; sphere.enabled = false;
            var second = icon.AddComponent<U.CapsuleCollider>(); second.radius = .25f; second.height = 4; second.direction = 0; second.enabled = false;
            void Check(bool expected, string label)
            {
                int before = received.enters + received.stays;
                Step(); bool overlaps = received.enters + received.stays > before;
                checks++; if (overlaps != expected) throw new Exception(label);
                icon.SetActive(false); Step(); icon.SetActive(true);
            }
            for (int rotation = 0; rotation < 8; rotation++)
            {
                root.transform.rotation = U.Quaternion.Euler(rotation * 17, rotation * 31, rotation * 11);
                icon.transform.localPosition = U.Vector3.zero; Check(true, "Long capsule intersects box between both distant endpoints");
                icon.transform.localPosition = new U.Vector3(.49f, 0, 0); Check(true, "Cylinder side overlaps box");
                icon.transform.localPosition = new U.Vector3(.51f, 0, 0); Check(false, "Cylinder side separated from box");
                icon.transform.localPosition = new U.Vector3(0, 2.24f, 0); Check(true, "End cap overlaps box");
                icon.transform.localPosition = new U.Vector3(0, 2.26f, 0); Check(false, "End cap separated");
                icon.transform.localPosition = new U.Vector3(.46f, 0, .46f); Check(false, "Rounded side rejects expanded-AABB corner false positive");
                box.enabled = false; sphere.enabled = true;
                icon.transform.localPosition = new U.Vector3(.49f, 0, 0); Check(true, "Sphere touches cylinder middle");
                icon.transform.localPosition = new U.Vector3(0, 2.26f, 0); Check(false, "Sphere beyond end cap");
                sphere.enabled = false; second.enabled = true;
                icon.transform.localPosition = new U.Vector3(0, 0, .49f); Check(true, "Perpendicular capsules closest at segment interiors");
                icon.transform.localPosition = new U.Vector3(0, 0, .51f); Check(false, "Perpendicular capsule separation");
                second.enabled = false; box.enabled = true;
            }
            root.transform.rotation = U.Quaternion.identity;
            actor.transform.localScale = new U.Vector3(-2, 3, .5f);
            icon.transform.localPosition = new U.Vector3(.74f, 0, 0); Check(true, "Mirrored nonuniform scale sets radial maximum");
            icon.transform.localPosition = new U.Vector3(.76f, 0, 0); Check(false, "Scaled radial separation");
            icon.transform.localPosition = new U.Vector3(0, 6.24f, 0); Check(true, "Scaled capsule height includes both caps");
            icon.transform.localPosition = new U.Vector3(0, 6.26f, 0); Check(false, "Scaled axial separation");
            actor.transform.localScale = U.Vector3.one; capsule.height = .1f;
            icon.transform.localPosition = new U.Vector3(0, .49f, 0); Check(true, "Short capsule collapses to sphere");
            icon.transform.localPosition = new U.Vector3(0, .51f, 0); Check(false, "Collapsed sphere separation");
            capsule.direction = 2; capsule.height = 4; capsule.center = new U.Vector3(2, 0, 0);
            icon.transform.localPosition = new U.Vector3(2, 0, 1.9f); Check(true, "Z-axis with offset center");
            icon.transform.localPosition = U.Vector3.zero; Check(false, "Offset center excludes origin");
            capsule.center = U.Vector3.zero; capsule.direction = 0; capsule.radius = .00001f; capsule.height = 2;
            box.enabled = false; second.enabled = true; second.radius = .00001f; second.height = 2;
            icon.transform.localRotation = U.Quaternion.Euler(0, 0, .00573f);
            Check(true, "Near-parallel thin capsules intersect at their segment middles");
            GD.Print($"CapsuleTriggerContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
