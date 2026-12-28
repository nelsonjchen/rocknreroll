using System;
using System.Collections.Generic;
using UnityEngine;
using Physics = UnityEngine.Physics;

namespace KatamariReroll.HostPhysics;

public sealed partial class QueryWorld
{
    readonly record struct StepCollider(Collider Collider, Rigidbody Body, int Index);
    readonly List<StepCollider> stepColliders = new(), bodyColliders = new();
    Dictionary<(Collider a, Collider b), (GameObject a, GameObject b)> previousTriggers = new(), currentTriggers = new();
    readonly HashSet<(Type, Type)> unsupportedTriggerShapes = new();

    void IPhysicsStepBackend.FixedStep()
    {
        stepColliders.Clear();
        bodyColliders.Clear();
        // Most gameplay colliders serve ray queries only. Without an active
        // body or a trigger, avoid walking every collider's rigidbody ancestry.
        // Reuse the scene's typed body query cache, but rescan live trigger
        // flags: isTrigger can change without a membership change, including
        // inside the previous step's callbacks.
        bool hasTrigger = false;
        if (UnityEngine.Object.FindObjectOfType<Rigidbody>() != null) foreach (var collider in Physics.active)
            if (collider.isTrigger) { hasTrigger = true; break; }
        if (hasTrigger) foreach (var collider in Physics.active)
        {
            var entry = new StepCollider(collider, collider.attachedRigidbody, stepColliders.Count);
            stepColliders.Add(entry);
            if (entry.Body != null && entry.Body.detectCollisions) bodyColliders.Add(entry);
        }
        currentTriggers.Clear();
        // Scan from triggers only: ordinary query-only level colliders never
        // cause a quadratic all-pairs scan or require a rigidbody simulation.
        for (int i = 0; i < stepColliders.Count; i++)
        {
            var a = stepColliders[i].Collider; var bodyA = stepColliders[i].Body;
            if (!a.isTrigger || bodyA is { detectCollisions: false }) continue;
            var candidates = bodyA == null ? bodyColliders : stepColliders;
            for (int j = 0; j < candidates.Count; j++)
            {
                var b = candidates[j].Collider; var bodyB = candidates[j].Body;
                if (a == b || b.isTrigger && candidates[j].Index <= i || Physics.Ignored(a, b)) continue;
                if (bodyA == null && bodyB == null || bodyA != null && bodyA == bodyB
                    || bodyA is { detectCollisions: false } || bodyB is { detectCollisions: false }) continue;
                if (!TriggerOverlap(a, b)) continue;
                var pair = a.GetInstanceID() < b.GetInstanceID() ? (a, b) : (b, a);
                currentTriggers[pair] = ReferenceEquals(pair.Item1, a)
                    ? (bodyA?.gameObject, bodyB?.gameObject) : (bodyB?.gameObject, bodyA?.gameObject);
            }
        }
        // Detection finishes before callbacks: original handlers disable and
        // reparent colliders, which must not invalidate the scan's enumerators.
        foreach (var entry in currentTriggers)
        {
            var pair = entry.Key; var owners = entry.Value;
            int phase = previousTriggers.ContainsKey(pair) ? 1 : 0;
            SendTrigger(pair.a, pair.b, owners.a, phase); SendTrigger(pair.b, pair.a, owners.b, phase);
        }
        foreach (var entry in previousTriggers)
        {
            var pair = entry.Key; var owners = entry.Value;
            if (!currentTriggers.ContainsKey(pair) && Live(pair.a) && Live(pair.b))
            { SendTrigger(pair.a, pair.b, owners.a, 2); SendTrigger(pair.b, pair.a, owners.b, 2); }
        }
        (previousTriggers, currentTriggers) = (currentTriggers, previousTriggers);
    }

    static bool Live(Collider collider) => collider != null && collider.enabled && collider.gameObject.activeInHierarchy;

    bool TriggerOverlap(Collider a, Collider b)
    {
        if (a is CapsuleCollider capsuleA && b is SphereCollider or BoxCollider or CapsuleCollider) return CapsuleOverlap(capsuleA, b);
        if (b is CapsuleCollider capsuleB && a is SphereCollider or BoxCollider) return CapsuleOverlap(capsuleB, a);
        if (a is SphereCollider sphereA && b is SphereCollider or BoxCollider) return SphereOverlap(sphereA, b);
        if (b is SphereCollider sphereB && a is SphereCollider or BoxCollider) return SphereOverlap(sphereB, a);
        if (unsupportedTriggerShapes.Add((a.GetType(), b.GetType())))
            Debug.LogWarning($"TRIGGER_UNSUPPORTED {a.GetType().Name}/{b.GetType().Name}: source overlap shape not implemented");
        return false;
    }

    static bool SphereOverlap(SphereCollider sphere, Collider other)
    {
        var center = sphere.transform.TransformPoint(sphere.center);
        var scale = sphere.transform.lossyScale;
        float radius = Math.Abs(sphere.radius) * Math.Max(Math.Abs(scale.x), Math.Max(Math.Abs(scale.y), Math.Abs(scale.z)));
        return (ClosestPoint(other, center) - center).sqrMagnitude <= radius * radius;
    }

    static void CapsuleGeometry(CapsuleCollider capsule, out Vector3 a, out Vector3 b, out float radius)
    {
        var scale = capsule.transform.lossyScale;
        int axis = capsule.direction;
        float radialScale = 0f;
        for (int i = 0; i < 3; i++) if (i != axis) radialScale = Math.Max(radialScale, Math.Abs(scale[i]));
        radius = Math.Abs(capsule.radius) * radialScale;
        float half = Math.Max(0f, Math.Abs(capsule.height * scale[axis]) * .5f - radius);
        var localAxis = Vector3.zero; localAxis[axis] = 1;
        var extent = capsule.transform.TransformDirection(localAxis).normalized * half;
        var center = capsule.transform.TransformPoint(capsule.center);
        a = center - extent; b = center + extent;
    }

    static bool CapsuleOverlap(CapsuleCollider capsule, Collider other)
    {
        CapsuleGeometry(capsule, out var a, out var b, out float radius);
        if (other is SphereCollider sphere)
        {
            var scale = sphere.transform.lossyScale;
            radius += Math.Abs(sphere.radius) * Math.Max(Math.Abs(scale.x), Math.Max(Math.Abs(scale.y), Math.Abs(scale.z)));
            return DistanceToSegment(sphere.transform.TransformPoint(sphere.center), a, b) <= radius;
        }
        if (other is CapsuleCollider second)
        {
            CapsuleGeometry(second, out var c, out var d, out float secondRadius);
            radius += secondRadius;
            return SegmentDistanceSquared(a, b, c, d) <= radius * radius;
        }
        var box = (BoxCollider)other;
        var inverseRotation = Quaternion.Inverse(box.transform.rotation);
        var center = box.transform.TransformPoint(box.center);
        var half = Vector3.Scale(box.size, box.transform.lossyScale) * .5f;
        half = new Vector3(Math.Abs(half.x), Math.Abs(half.y), Math.Abs(half.z));
        return SegmentBoxDistanceSquared(inverseRotation * (a - center), inverseRotation * (b - center), half) <= radius * radius;
    }

    static float SegmentDistanceSquared(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        float distance = Math.Min(Math.Min(DistanceToSegment(a, c, d), DistanceToSegment(b, c, d)),
            Math.Min(DistanceToSegment(c, a, b), DistanceToSegment(d, a, b)));
        float best = distance * distance;
        var u = b - a; var v = d - c; var w = a - c;
        // Cross products avoid subtracting nearly equal squared dot products
        // for almost-parallel segments, which can still cross at their middles.
        double nx = (double)u.y * v.z - (double)u.z * v.y;
        double ny = (double)u.z * v.x - (double)u.x * v.z;
        double nz = (double)u.x * v.y - (double)u.y * v.x;
        double determinant = nx * nx + ny * ny + nz * nz;
        if (determinant > 0)
        {
            double Parameter(Vector3 direction) =>
                (((double)direction.y * w.z - (double)direction.z * w.y) * nx +
                 ((double)direction.z * w.x - (double)direction.x * w.z) * ny +
                 ((double)direction.x * w.y - (double)direction.y * w.x) * nz) / determinant;
            double s = Parameter(v), t = Parameter(u);
            if (s >= 0 && s <= 1 && t >= 0 && t <= 1) best = Math.Min(best, (w + u * (float)s - v * (float)t).sqrMagnitude);
        }
        return best;
    }

    // Squared distance from a segment to an axis-aligned box is piecewise
    // quadratic. Split at the six face crossings and minimize each interval;
    // endpoint-only tests miss a long capsule passing through a small icon.
    static float SegmentBoxDistanceSquared(Vector3 a, Vector3 b, Vector3 half)
    {
        var direction = b - a;
        Span<float> cuts = stackalloc float[8]; int count = 2; cuts[0] = 0; cuts[1] = 1;
        for (int axis = 0; axis < 3; axis++)
        {
            if (direction[axis] == 0) continue;
            float lo = (-half[axis] - a[axis]) / direction[axis], hi = (half[axis] - a[axis]) / direction[axis];
            if (lo > 0 && lo < 1) cuts[count++] = lo;
            if (hi > 0 && hi < 1) cuts[count++] = hi;
        }
        cuts.Slice(0, count).Sort();
        float best = float.PositiveInfinity;
        for (int i = 0; i < count - 1; i++)
        {
            float lo = cuts[i], hi = cuts[i + 1], midpoint = (lo + hi) * .5f;
            float quadratic = 0, linear = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                float value = a[axis] + direction[axis] * midpoint;
                if (value >= -half[axis] && value <= half[axis]) continue;
                float offset = a[axis] - (value < 0 ? -half[axis] : half[axis]);
                quadratic += direction[axis] * direction[axis]; linear += offset * direction[axis];
            }
            float t = quadratic > 0 ? Mathf.Clamp(-linear / quadratic, lo, hi) : midpoint;
            var point = a + direction * t; float squared = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                float outside = Math.Max(0, Math.Abs(point[axis]) - half[axis]); squared += outside * outside;
            }
            best = Math.Min(best, squared);
        }
        return best;
    }

    static void SendTrigger(Collider recipient, Collider other, GameObject bodyOwner, int phase)
    {
        if (recipient == null || other == null || !recipient.gameObject.activeInHierarchy) return;
        SendToObject(recipient.gameObject, other, phase);
        if (bodyOwner != null && bodyOwner != recipient.gameObject) SendToObject(bodyOwner, other, phase);
    }

    static void SendToObject(GameObject target, Collider other, int phase)
    {
        foreach (var behaviour in target.GetComponents<MonoBehaviour>())
        {
            // Unity sends trigger messages to disabled behaviours as well.
            if (behaviour == null || !target.activeInHierarchy) continue;
            var messages = MessageCache.For(behaviour.GetType());
            var callback = phase == 0 ? messages.OnTriggerEnter : phase == 1 ? messages.OnTriggerStay : messages.OnTriggerExit;
            try { callback?.Invoke(behaviour, other); }
            catch (Exception error) { Debug.LogException(error); }
        }
    }
}
