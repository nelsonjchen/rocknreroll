// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace UnityEngine;

// REROLL's collection pointers use kinematic 2D trigger bodies. Their motion
// stays owned by the recovered UI; this world detects contacts, not dynamics.
public class Collider2D : Component
{
    bool enabled_ = true, trigger_;
    Vector2 offset_;
    public bool enabled
    {
        get => enabled_;
        set
        {
            if (enabled_ == value) return;
            enabled_ = value;
            if (gameObject != null && gameObject.activeInHierarchy)
            { if (value) Physics2D.active.Add(this); else Physics2D.active.Remove(this); }
        }
    }
    public bool isTrigger { get => trigger_; set => trigger_ = value; }
    public Vector2 offset { get => offset_; set => offset_ = value; }
    public Rigidbody2D attachedRigidbody => GetComponentInParent<Rigidbody2D>();
    public bool OverlapPoint(Vector2 point) => enabled && gameObject.activeInHierarchy && Physics2D.Contains(this, point);
    internal override void HostEnable() { if (enabled_) Physics2D.active.Add(this); }
    internal override void HostDisable() => Physics2D.active.Remove(this);
    internal override void HostDestroy() => Physics2D.active.Remove(this);
}

public sealed class BoxCollider2D : Collider2D
{
    Vector2 size_ = Vector2.one;
    public Vector2 size { get => size_; set => size_ = value; }
}

public sealed class CircleCollider2D : Collider2D
{
    float radius_ = .5f;
    public float radius { get => radius_; set => radius_ = value; }
}

public enum RigidbodyType2D { Dynamic, Kinematic, Static }
public sealed class Rigidbody2D : Component
{
    Vector2 velocity_;
    RigidbodyType2D bodyType_;
    bool simulated_ = true;
    float gravityScale_ = 1;
    public Vector2 velocity { get => velocity_; set => velocity_ = value; }
    public RigidbodyType2D bodyType { get => bodyType_; set => bodyType_ = value; }
    public bool isKinematic { get => bodyType_ == RigidbodyType2D.Kinematic; set => bodyType_ = value ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic; }
    public bool simulated { get => simulated_; set => simulated_ = value; }
    public float gravityScale { get => gravityScale_; set => gravityScale_ = value; }
}

public struct RaycastHit2D
{
    public Collider2D collider { get; internal set; }
    public Vector2 point { get; internal set; }
    public Vector2 normal { get; internal set; }
    public float distance { get; internal set; }
    public Transform transform => collider?.transform;
    public static implicit operator bool(RaycastHit2D hit) => hit.collider != null;
}

public static class Physics2D
{
    internal static readonly HashSet<Collider2D> active = new(ReferenceEqualityComparer.Instance);
    readonly record struct Shape(Collider2D Collider, Rigidbody2D Body, Vector2 Center, Vector2 X, Vector2 Y, Vector2 Half, float Radius);
    readonly record struct Owners(GameObject A, GameObject B);
    static readonly List<Shape> shapes = new();
    static Dictionary<(Collider2D a, Collider2D b), Owners> previous = new(), current = new();

    static Shape Geometry(Collider2D collider)
    {
        var matrix = collider.transform.localToWorldMatrix;
        Vector2 x = matrix.MultiplyVector(Vector3.right), y = matrix.MultiplyVector(Vector3.up);
        var scale = new Vector2(x.magnitude, y.magnitude);
        return new(collider, collider.attachedRigidbody, matrix.MultiplyPoint3x4(collider.offset),
            x.normalized, y.normalized,
            collider is BoxCollider2D box ? new Vector2(Math.Abs(box.size.x) * scale.x * .5f, Math.Abs(box.size.y) * scale.y * .5f) : Vector2.zero,
            collider is CircleCollider2D circle ? Math.Abs(circle.radius) * Math.Max(scale.x, scale.y) : 0);
    }

    internal static bool Contains(Collider2D collider, Vector2 point)
    {
        var shape = Geometry(collider); var delta = point - shape.Center;
        if (collider is CircleCollider2D) return delta.sqrMagnitude <= shape.Radius * shape.Radius;
        return collider is BoxCollider2D && Math.Abs(Vector2.Dot(delta, shape.X)) <= shape.Half.x && Math.Abs(Vector2.Dot(delta, shape.Y)) <= shape.Half.y;
    }

    public static Collider2D OverlapPoint(Vector2 point, int layerMask = -5)
    {
        Collider2D closest = null;
        foreach (var collider in active)
            if ((layerMask & (1 << collider.gameObject.layer)) != 0 && collider.OverlapPoint(point)
                && (closest == null || collider.transform.position.z < closest.transform.position.z)) closest = collider;
        return closest;
    }
    public static RaycastHit2D Raycast(Vector2 origin, Vector2 direction, float distance = Mathf.Infinity, int layerMask = -5) => default;

    static float Projection(Shape box, Vector2 axis) => Math.Abs(Vector2.Dot(box.X, axis)) * box.Half.x + Math.Abs(Vector2.Dot(box.Y, axis)) * box.Half.y;
    static bool Separated(Shape a, Shape b, Vector2 axis) => Math.Abs(Vector2.Dot(b.Center - a.Center, axis)) > Projection(a, axis) + Projection(b, axis);
    static bool CircleBox(Shape circle, Shape box)
    {
        var delta = circle.Center - box.Center;
        float dx = Math.Max(0, Math.Abs(Vector2.Dot(delta, box.X)) - box.Half.x);
        float dy = Math.Max(0, Math.Abs(Vector2.Dot(delta, box.Y)) - box.Half.y);
        return dx * dx + dy * dy <= circle.Radius * circle.Radius;
    }
    static bool Overlap(Shape a, Shape b)
    {
        if (a.Collider is CircleCollider2D)
            return b.Collider is CircleCollider2D ? (a.Center - b.Center).sqrMagnitude <= (a.Radius + b.Radius) * (a.Radius + b.Radius) : CircleBox(a, b);
        if (b.Collider is CircleCollider2D) return CircleBox(b, a);
        return !Separated(a, b, a.X) && !Separated(a, b, a.Y) && !Separated(a, b, b.X) && !Separated(a, b, b.Y);
    }

    internal static void FixedStep()
    {
        // No scene scan or allocations on ordinary 3D gameplay frames.
        if (active.Count == 0 && previous.Count == 0) return;
        shapes.Clear(); current.Clear();
        foreach (var collider in active)
        {
            var shape = Geometry(collider);
            if (shape.Body is not { simulated: false }) shapes.Add(shape);
        }
        for (int i = 0; i < shapes.Count; i++) for (int j = i + 1; j < shapes.Count; j++)
        {
            var a = shapes[i]; var b = shapes[j];
            if (!a.Collider.isTrigger && !b.Collider.isTrigger || a.Body == b.Body) continue;
            if ((a.Body == null || a.Body.bodyType == RigidbodyType2D.Static) && (b.Body == null || b.Body.bodyType == RigidbodyType2D.Static)) continue;
            if (!Overlap(a, b)) continue;
            var pair = a.Collider.GetInstanceID() < b.Collider.GetInstanceID() ? (a.Collider, b.Collider) : (b.Collider, a.Collider);
            current[pair] = ReferenceEquals(pair.Item1, a.Collider) ? new(a.Body?.gameObject, b.Body?.gameObject) : new(b.Body?.gameObject, a.Body?.gameObject);
        }
        // Snapshot all contacts before recovered handlers disable/reparent UI. Exits go first:
        // a cursor that crosses from one point to the next in a single step must end up
        // selecting the new one, not have the old one's NotSelect clear it.
        // A collider that was disabled or switched off is left too (Physics2D.callbacksOnDisable, on in REROLL's
        // settings). Send passes over what is switched off itself, and over destroyed ones.
        foreach (var entry in previous)
            if (!current.ContainsKey(entry.Key))
            {
                Send(entry.Key.a, entry.Key.b, entry.Value.A, 2);
                Send(entry.Key.b, entry.Key.a, entry.Value.B, 2);
            }
        foreach (var entry in current)
        {
            int phase = previous.ContainsKey(entry.Key) ? 1 : 0;
            Send(entry.Key.a, entry.Key.b, entry.Value.A, phase);
            Send(entry.Key.b, entry.Key.a, entry.Value.B, phase);
        }
        (previous, current) = (current, previous);
    }

    static void Send(Collider2D recipient, Collider2D other, GameObject owner, int phase)
    {
        if (recipient == null || other == null || !recipient.gameObject.activeInHierarchy) return;
        Dispatch(recipient.gameObject, other, phase);
        if (owner != null && owner != recipient.gameObject) Dispatch(owner, other, phase);
    }
    static void Dispatch(GameObject target, Collider2D other, int phase)
    {
        foreach (var behaviour in target.GetComponents<MonoBehaviour>())
        {
            // Unity also delivers trigger messages to disabled behaviours.
            if (behaviour == null || !target.activeInHierarchy) continue;
            var messages = MessageCache.For(behaviour.GetType());
            var callback = phase == 0 ? messages.OnTriggerEnter2D : phase == 1 ? messages.OnTriggerStay2D : messages.OnTriggerExit2D;
            try { callback?.Invoke(behaviour, other); }
            catch (Exception error) { Debug.LogException(error); }
        }
    }
}
