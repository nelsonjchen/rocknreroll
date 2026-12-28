// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;

namespace UnityEngine
{
    public enum QueryTriggerInteraction { UseGlobal, Ignore, Collide }
    public enum ForceMode { Force = 0, Acceleration = 5, Impulse = 1, VelocityChange = 2 }
    public enum RigidbodyInterpolation { None, Interpolate, Extrapolate }
    public enum CollisionDetectionMode { Discrete, Continuous, ContinuousDynamic }
    [Flags] public enum RigidbodyConstraints { None = 0, FreezePositionX = 2, FreezePositionY = 4, FreezePositionZ = 8, FreezeRotationX = 16, FreezeRotationY = 32, FreezeRotationZ = 64, FreezePosition = 14, FreezeRotation = 112, FreezeAll = 126 }

    public struct RaycastHit
    {
        internal Vector3 m_Point, m_Normal;
        internal float m_Distance;
        internal Collider m_Collider;
        internal int m_FaceID;
        internal Vector2 m_UV;

        public Vector3 point { get => m_Point; set => m_Point = value; }
        public Vector3 normal { get => m_Normal; set => m_Normal = value; }
        public float distance { get => m_Distance; set => m_Distance = value; }
        public Collider collider => m_Collider;
        public Transform transform => m_Collider != null ? m_Collider.transform : null;
        public Rigidbody rigidbody => m_Collider != null ? m_Collider.attachedRigidbody : null;
        public int triangleIndex => m_FaceID;
        public Vector2 textureCoord => m_UV;
        public Vector3 barycentricCoordinate { get; set; }
    }

    /// Collision queries are answered by the host (Godot physics over the
    /// imported level colliders).
    public interface IPhysicsBackend
    {
        int Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] results);
        int OverlapSphere(Vector3 position, float radius, int layerMask, QueryTriggerInteraction triggers, Collider[] results);
        int CapsuleCast(Vector3 point1, Vector3 point2, float radius, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction triggers, RaycastHit[] results);
        void SyncTransforms();
    }

    internal interface IPhysicsStepBackend
    {
        void FixedStep();
    }

    /// Host collider membership for the query backend. Enumeration order is
    /// HashSet<T>'s (the previous store, whose order query results follow):
    /// entries fill a slot array in order, a removal frees its slot, and the
    /// next add takes the most recently freed slot; Clear (of a non-empty set)
    /// starts over. Each collider knows its slot, so candidate caches can keep
    /// that order while updating incrementally from the change log: every add,
    /// remove and member layer change appends the collider. Clear, or a log
    /// past its cap, starts a new generation (caches rebuild).
    public sealed class ColliderRegistry : IReadOnlyCollection<Collider>
    {
        Collider[] slots = new Collider[16];
        int used, count;
        int[] freed = new int[16];
        int freedCount;
        readonly List<Collider> changes = new();
        /// More logged changes than this start a new generation.
        internal const int ChangeCap = 1 << 16;
        internal ColliderRegistry() { }
        internal int Generation { get; private set; }
        /// Absolute index of the first logged change still held.
        internal int ChangeBase { get; private set; }
        internal int ChangeHead => ChangeBase + changes.Count;
        internal int PendingChanges => changes.Count;
        /// The logged change at absolute index i (ChangeBase <= i < ChangeHead).
        internal Collider Change(int i) => changes[i - ChangeBase];
        /// Forget changes before `upTo` (every cache of interest has applied them).
        internal void TrimChanges(int upTo)
        {
            if (upTo <= ChangeBase) return;
            if (upTo >= ChangeHead) changes.Clear();
            else changes.RemoveRange(0, upTo - ChangeBase);
            ChangeBase = upTo;
        }
        void Log(Collider collider)
        {
            if (changes.Count >= ChangeCap) { NewGeneration(); return; }
            changes.Add(collider);
        }
        void NewGeneration()
        {
            unchecked { Generation++; }
            changes.Clear(); ChangeBase = 0;
        }
        /// A member's layer changed: caches filed it under the old one.
        internal void LayerChanged(Collider collider)
        {
            if (collider.activeSlot1 != 0) Log(collider);
        }
        public int Count => count;
        public bool Add(Collider collider)
        {
            if (collider is null || collider.activeSlot1 != 0) return false;
            int slot;
            if (freedCount > 0) slot = freed[--freedCount];
            else
            {
                if (used == slots.Length) Array.Resize(ref slots, slots.Length * 2);
                slot = used++;
            }
            slots[slot] = collider; collider.activeSlot1 = slot + 1; count++;
            Log(collider); return true;
        }
        public bool Remove(Collider collider)
        {
            if (collider is null) return false;
            int slot = collider.activeSlot1 - 1;
            if (slot < 0) return false;
            slots[slot] = null; collider.activeSlot1 = 0; count--;
            if (freedCount == freed.Length) Array.Resize(ref freed, freed.Length * 2);
            freed[freedCount++] = slot;
            Log(collider); return true;
        }
        public void Clear()
        {
            if (count == 0) return;
            for (int i = 0; i < used; i++) if (slots[i] != null) { slots[i].activeSlot1 = 0; slots[i] = null; }
            used = count = freedCount = 0;
            NewGeneration();
        }
        public bool Contains(Collider collider) => collider != null && collider.activeSlot1 != 0;
        public Enumerator GetEnumerator() => new(this);
        IEnumerator<Collider> IEnumerable<Collider>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public struct Enumerator : IEnumerator<Collider>
        {
            readonly ColliderRegistry owner;
            int index;
            Collider current;
            internal Enumerator(ColliderRegistry owner) { this.owner = owner; index = 0; current = null; }
            public bool MoveNext()
            {
                while (index < owner.used)
                {
                    var c = owner.slots[index++];
                    if (c != null) { current = c; return true; }
                }
                current = null; return false;
            }
            public Collider Current => current;
            object IEnumerator.Current => current;
            public void Reset() { index = 0; current = null; }
            public void Dispose() { }
        }
    }

    public static class Physics
    {
        public const int IgnoreRaycastLayer = 4;
        public const int DefaultRaycastLayers = -5;
        public const int AllLayers = -1;

        public static IPhysicsBackend backend;

        /// Enabled colliders in active hierarchies, for the query backend.
        public static readonly ColliderRegistry active = new();

        public static Vector3 gravity { get; set; } = new Vector3(0f, -9.81f, 0f);
        public static bool autoSyncTransforms { get; set; } = true;
        public static bool queriesHitTriggers { get; set; } = true;
        public static bool queriesHitBackfaces { get; set; }
        public static float defaultContactOffset { get; set; } = 0.01f;

        static readonly RaycastHit[] single = new RaycastHit[1];
        static readonly RaycastHit[] scratch = new RaycastHit[256];
        static readonly Collider[] scratchColliders = new Collider[256];

        internal static void SyncAfterFixedStep() => (backend as IPhysicsStepBackend)?.FixedStep();

        public static void SyncTransforms() => backend?.SyncTransforms();

        static int Query(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, QueryTriggerInteraction q, RaycastHit[] results)
        {
            if (backend == null) return 0;
            if (autoSyncTransforms) backend.SyncTransforms();
            return backend.Raycast(origin, direction, maxDistance, layerMask, q, results);
        }

        public static bool Raycast(Vector3 origin, Vector3 direction) =>
            Raycast(origin, direction, out _, Mathf.Infinity, DefaultRaycastLayers, QueryTriggerInteraction.UseGlobal);

        public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance) =>
            Raycast(origin, direction, out _, maxDistance, DefaultRaycastLayers, QueryTriggerInteraction.UseGlobal);

        public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask) =>
            Raycast(origin, direction, out _, maxDistance, layerMask, QueryTriggerInteraction.UseGlobal);

        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hitInfo) =>
            Raycast(origin, direction, out hitInfo, Mathf.Infinity, DefaultRaycastLayers, QueryTriggerInteraction.UseGlobal);

        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hitInfo, float maxDistance) =>
            Raycast(origin, direction, out hitInfo, maxDistance, DefaultRaycastLayers, QueryTriggerInteraction.UseGlobal);

        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hitInfo, float maxDistance, int layerMask) =>
            Raycast(origin, direction, out hitInfo, maxDistance, layerMask, QueryTriggerInteraction.UseGlobal);

        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hitInfo, float maxDistance, int layerMask, QueryTriggerInteraction queryTriggerInteraction)
        {
            var count = Query(origin, direction, maxDistance, layerMask, queryTriggerInteraction, scratch);
            hitInfo = default;
            if (count == 0) return false;
            hitInfo = scratch[0];
            for (var i = 1; i < count; i++)
                if (scratch[i].distance < hitInfo.distance) hitInfo = scratch[i];
            return true;
        }

        public static bool Raycast(Ray ray, out RaycastHit hitInfo, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
            Raycast(ray.origin, ray.direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);

        public static bool Raycast(Ray ray, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers) =>
            Raycast(ray.origin, ray.direction, out _, maxDistance, layerMask, QueryTriggerInteraction.UseGlobal);

        public static RaycastHit[] RaycastAll(Vector3 origin, Vector3 direction, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            var count = Query(origin, direction, maxDistance, layerMask, queryTriggerInteraction, scratch);
            var hits = new RaycastHit[count];
            Array.Copy(scratch, hits, count);
            return hits;
        }

        public static RaycastHit[] RaycastAll(Ray ray, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers) =>
            RaycastAll(ray.origin, ray.direction, maxDistance, layerMask);

        public static int RaycastNonAlloc(Vector3 origin, Vector3 direction, RaycastHit[] results, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
            Query(origin, direction, maxDistance, layerMask, queryTriggerInteraction, results);

        public static int RaycastNonAlloc(Ray ray, RaycastHit[] results, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
            Query(ray.origin, ray.direction, maxDistance, layerMask, queryTriggerInteraction, results);

        public static bool Linecast(Vector3 start, Vector3 end, int layerMask = DefaultRaycastLayers) =>
            Raycast(start, end - start, out _, (end - start).magnitude, layerMask, QueryTriggerInteraction.UseGlobal);

        public static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hitInfo, int layerMask = DefaultRaycastLayers) =>
            Raycast(start, end - start, out hitInfo, (end - start).magnitude, layerMask, QueryTriggerInteraction.UseGlobal);

        public static Collider[] OverlapSphere(Vector3 position, float radius, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            if (backend == null) return Array.Empty<Collider>();
            if (autoSyncTransforms) backend.SyncTransforms();
            var count = backend.OverlapSphere(position, radius, layerMask, queryTriggerInteraction, scratchColliders);
            var found = new Collider[count];
            Array.Copy(scratchColliders, found, count);
            return found;
        }

        public static int OverlapSphereNonAlloc(Vector3 position, float radius, Collider[] results, int layerMask = AllLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
            backend?.OverlapSphere(position, radius, layerMask, queryTriggerInteraction, results) ?? 0;

        public static bool CapsuleCast(Vector3 point1, Vector3 point2, float radius, Vector3 direction, out RaycastHit hitInfo, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            hitInfo = default;
            if (backend == null) return false;
            if (autoSyncTransforms) backend.SyncTransforms();
            var count = backend.CapsuleCast(point1, point2, radius, direction, maxDistance, layerMask, queryTriggerInteraction, single);
            if (count == 0) return false;
            hitInfo = single[0];
            return true;
        }

        public static bool CapsuleCast(Vector3 point1, Vector3 point2, float radius, Vector3 direction, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers) =>
            CapsuleCast(point1, point2, radius, direction, out _, maxDistance, layerMask);

        public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out RaycastHit hitInfo, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal) =>
            CapsuleCast(origin, origin, radius, direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);

        static readonly HashSet<(int, int)> ignoredPairs = new();
        static readonly uint[] ignoredLayers = new uint[32];
        internal static bool Ignored(Collider a, Collider b) => GetIgnoreLayerCollision(a.gameObject.layer, b.gameObject.layer)
            || ignoredPairs.Contains(Pair(a, b));
        static (int, int) Pair(Collider a, Collider b) => a.GetInstanceID() < b.GetInstanceID()
            ? (a.GetInstanceID(), b.GetInstanceID()) : (b.GetInstanceID(), a.GetInstanceID());
        public static void IgnoreCollision(Collider collider1, Collider collider2, bool ignore = true)
        {
            if (collider1 == null || collider2 == null) return;
            if (ignore) ignoredPairs.Add(Pair(collider1, collider2)); else ignoredPairs.Remove(Pair(collider1, collider2));
        }
        public static void IgnoreLayerCollision(int layer1, int layer2, bool ignore = true)
        {
            if ((uint)layer1 >= 32 || (uint)layer2 >= 32) return;
            if (ignore) { ignoredLayers[layer1] |= 1u << layer2; ignoredLayers[layer2] |= 1u << layer1; }
            else { ignoredLayers[layer1] &= ~(1u << layer2); ignoredLayers[layer2] &= ~(1u << layer1); }
        }
        public static bool GetIgnoreLayerCollision(int layer1, int layer2) =>
            (uint)layer1 < 32 && (uint)layer2 < 32 && (ignoredLayers[layer1] & (1u << layer2)) != 0;
    }

    public struct LayerMask
    {
        int m_Mask;

        public int value { get => m_Mask; set => m_Mask = value; }

        public static implicit operator int(LayerMask mask) => mask.m_Mask;
        public static implicit operator LayerMask(int intVal) => new() { m_Mask = intVal };

        /// Layer names from the retail TagManager; the host installs them.
        internal static readonly string[] names = Defaults();

        static string[] Defaults()
        {
            var n = new string[32];
            n[0] = "Default"; n[1] = "TransparentFX"; n[2] = "Ignore Raycast"; n[4] = "Water"; n[5] = "UI";
            for (var i = 0; i < 32; i++) n[i] ??= "";
            return n;
        }

        public static void SetLayerNames(string[] layerNames)
        {
            for (var i = 0; i < 32; i++) names[i] = i < layerNames.Length && layerNames[i] != null ? layerNames[i] : "";
        }

        public static string LayerToName(int layer) => layer >= 0 && layer < 32 ? names[layer] : "";

        public static int NameToLayer(string layerName)
        {
            for (var i = 0; i < 32; i++)
                if (names[i] == layerName && layerName.Length > 0) return i;
            return -1;
        }

        // GameManager resolves the same two layers for each pinhole ray.
        // Avoid the params array while still reading the current layer table.
        public static int GetMask(string first, string second)
        {
            var firstLayer = NameToLayer(first);
            var secondLayer = NameToLayer(second);
            return (firstLayer >= 0 ? 1 << firstLayer : 0) |
                (secondLayer >= 0 ? 1 << secondLayer : 0);
        }

        public static int GetMask(params string[] layerNames)
        {
            var mask = 0;
            foreach (var layerName in layerNames)
            {
                var layer = NameToLayer(layerName);
                if (layer >= 0) mask |= 1 << layer;
            }
            return mask;
        }
    }

    public class Collider : Component
    {
        bool enabled_ = true;
        [NonSerialized] public object hostData;
        // Host query broad phase: cached world-space bounds, valid while the
        // transform version and local shape bounds are unchanged.
        [NonSerialized] internal int broadVersion = int.MinValue;
        [NonSerialized] internal Vector3 broadLocalMin, broadLocalMax, broadMin, broadMax;
        /// Bumped by every shape setter (center, size, radius, height, direction, mesh),
        /// so the host's ray candidates revalidate cached bounds only after a change.
        [NonSerialized] internal int shapeVersion;
        /// Bumps with any collider's shapeVersion: when unchanged, no shape moved.
        internal static int shapeEpoch;
        internal void ShapeChanged() { shapeVersion++; shapeEpoch++; }
        /// Slot in Physics.active plus one (0: not a member); its enumeration position.
        [NonSerialized] internal int activeSlot1;
        /// QueryWorld's incremental candidate update marks colliders it has seen.
        [NonSerialized] internal int queryStamp;

        public bool enabled
        {
            get => enabled_;
            set
            {
                if (enabled_ == value) return;
                enabled_ = value;
                if (gameObject != null && gameObject.activeInHierarchy) SetActive(value);
            }
        }

        void SetActive(bool value)
        {
            if (value)
            {
                Physics.active.Add(this);
                RenderHost.Current?.ComponentEnabled(this);
            }
            else
            {
                Physics.active.Remove(this);
                RenderHost.Current?.ComponentDisabled(this);
            }
        }

        internal override void HostEnable() { if (enabled_) SetActive(true); }
        internal override void HostDisable() { if (enabled_) SetActive(false); }

        internal override void HostDestroy()
        {
            Physics.active.Remove(this);
            RenderHost.Current?.ComponentDestroyed(this);
        }

        // Engine state needs explicit fields: Instantiate intentionally skips
        // compiler-generated property storage and copies serialized fields.
        bool trigger_;
        PhysicMaterial sharedMaterial_;
        float contactOffset_=.01f;
        public bool isTrigger { get=>trigger_; set=>trigger_=value; }
        public Rigidbody attachedRigidbody => GetComponentInParent<Rigidbody>();
        public Bounds bounds { get; internal set; }
        public PhysicMaterial sharedMaterial { get=>sharedMaterial_; set=>sharedMaterial_=value; }
        public PhysicMaterial material { get; set; }
        public float contactOffset { get=>contactOffset_; set=>contactOffset_=value; }

        public Vector3 ClosestPoint(Vector3 position) => bounds.Contains(position) ? position : Vector3.Min(Vector3.Max(position, bounds.min), bounds.max);
        public Vector3 ClosestPointOnBounds(Vector3 position) => ClosestPoint(position);

        public bool Raycast(Ray ray, out RaycastHit hitInfo, float maxDistance)
        {
            var hits = Physics.RaycastAll(ray.origin, ray.direction, maxDistance);
            foreach (var hit in hits)
            {
                if (hit.collider != this) continue;
                hitInfo = hit;
                return true;
            }
            hitInfo = default;
            return false;
        }
    }

    public sealed class PhysicMaterial : Object
    {
        public float bounciness { get; set; }
        public float dynamicFriction { get; set; } = 0.6f;
        public float staticFriction { get; set; } = 0.6f;
    }

    public sealed class BoxCollider : Collider
    {
        Vector3 center_,size_=Vector3.one;
        public Vector3 center { get=>center_; set{center_=value;ShapeChanged();} }
        public Vector3 size { get=>size_; set{size_=value;ShapeChanged();} }
    }

    public sealed class SphereCollider : Collider
    {
        Vector3 center_;
        float radius_=.5f;
        public Vector3 center { get=>center_; set{center_=value;ShapeChanged();} }
        public float radius { get=>radius_; set{radius_=value;ShapeChanged();} }
    }

    public sealed class CapsuleCollider : Collider
    {
        Vector3 center_;
        float radius_=.5f,height_=2;
        int direction_=1;
        public Vector3 center { get=>center_; set{center_=value;ShapeChanged();} }
        public float radius { get=>radius_; set{radius_=value;ShapeChanged();} }
        public float height { get=>height_; set{height_=value;ShapeChanged();} }
        public int direction { get=>direction_; set{direction_=value;ShapeChanged();} }
    }

    public sealed class MeshCollider : Collider
    {
        Mesh mesh_;
        bool convex_;
        /// Host hook (Render.MeshWarm): a mesh was assigned, so its query tree can be built ahead of the first ray.
        internal static System.Action<Mesh> hostMeshAssigned;
        public Mesh sharedMesh { get=>mesh_; set{mesh_=value;ShapeChanged();if(value is not null)hostMeshAssigned?.Invoke(value);} }
        public bool convex { get=>convex_; set=>convex_=value; }

        // Scripts can retain a destroyed wrapper after the native collider
        // and its tree have been torn down.
        internal void ReleaseMesh() => mesh_ = null;
    }

    public sealed class Rigidbody : Component
    {
        public Vector3 velocity { get; set; }
        public Vector3 angularVelocity { get; set; }
        public float mass { get; set; } = 1f;
        public float maxAngularVelocity { get; set; } = 7f;
        public void AddRelativeTorque(Vector3 torque, ForceMode mode = ForceMode.Force) { }
        public void AddRelativeForce(Vector3 force, ForceMode mode = ForceMode.Force) { }
        public float drag { get; set; }
        public float angularDrag { get; set; } = 0.05f;
        public bool useGravity { get; set; } = true;
        public bool isKinematic { get; set; }
        public bool detectCollisions { get; set; } = true;
        public RigidbodyConstraints constraints { get; set; }
        public RigidbodyInterpolation interpolation { get; set; }
        public CollisionDetectionMode collisionDetectionMode { get; set; }
        public Vector3 position { get => transform.position; set => transform.position = value; }
        public Quaternion rotation { get => transform.rotation; set => transform.rotation = value; }
        public void MovePosition(Vector3 position) => transform.position = position;
        public void MoveRotation(Quaternion rot) => transform.rotation = rot;
        public void AddForce(Vector3 force, ForceMode mode = ForceMode.Force) { }
        public void AddTorque(Vector3 torque, ForceMode mode = ForceMode.Force) { }
        public void Sleep() { }
        public void WakeUp() { }
        public bool IsSleeping() => false;
    }

    public struct ContactPoint
    {
        public Vector3 point { get; internal set; }
        public Vector3 normal { get; internal set; }
        public Collider thisCollider { get; internal set; }
        public Collider otherCollider { get; internal set; }
        public float separation { get; internal set; }
    }

    public class Collision
    {
        public Collider collider { get; internal set; }
        public GameObject gameObject => collider?.gameObject;
        public Transform transform => collider?.transform;
        public Rigidbody rigidbody => collider?.attachedRigidbody;
        public Vector3 relativeVelocity { get; internal set; }
        public ContactPoint[] contacts { get; internal set; } = Array.Empty<ContactPoint>();
        public Vector3 impulse { get; internal set; }
    }

}
