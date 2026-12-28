// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    /// Lifecycle state per behaviour. Kept off MonoBehaviour's public surface.
    internal sealed class BehaviourState
    {
        public bool awoken, started, registered;
        public int sequence, order;
        /// Position in the update lists. Unity appends a behaviour to its
        /// execution-order list each time it is enabled, so a behaviour
        /// re-enabled mid-play updates after its peers.
        public int enableSequence;
        public MessageCache messages;
    }

    /// Awake/OnEnable/OnDisable/OnDestroy dispatch, following Unity's rules:
    /// Awake runs once when the GameObject is first active in the hierarchy
    /// (even if the behaviour is disabled), OnEnable/OnDisable follow
    /// isActiveAndEnabled edges, deactivation stops coroutines, and Start runs
    /// before the next update after the first enable.
    internal static class Lifecycle
    {
        static readonly HashSet<MonoBehaviour> live = new(ReferenceEqualityComparer.Instance);
        static int nextSequence;

        public static BehaviourState State(MonoBehaviour b) => State(b, null);

        static BehaviourState State(MonoBehaviour b, BehaviourState prepared)
        {
            var s = b.lifecycle;
            if (s != null) return s;
            var type = b.GetType();
            s = b.lifecycle = prepared ?? new BehaviourState();
            s.sequence = nextSequence++;
            s.order = PlayerLoop.ExecutionOrder(type);
            s.messages = MessageCache.For(type);
            live.Add(b);
            return s;
        }

        public static void ComponentAdded(Component c)
        {
            if (c.gameObject.activeInHierarchy) Wake(c);
        }

        static void Wake(Component c)
        {
            if (c.destroyed) return;
            if (c is MonoBehaviour b)
            {
                var s = State(b);
                if (!s.awoken)
                {
                    s.awoken = true;
                    Safe(s.messages.Awake, b);
                    if (b.destroyed) return;
                }
                if (b.enabled && b.gameObject.activeInHierarchy) Enable(b, s);
            }
            else if (c is Behaviour host)
            {
                if (host.enabled) host.HostEnable();
            }
            else c.HostEnable();
        }

        static void Enable(MonoBehaviour b, BehaviourState s)
        {
            Safe(s.messages.OnEnable, b);
            if (b.destroyed || !b.isActiveAndEnabled) return;
            PlayerLoop.Register(b, s);
        }

        static void Disable(Component c)
        {
            if (c is MonoBehaviour b)
            {
                var s = State(b);
                if (s.awoken && b.enabled)
                {
                    PlayerLoop.Unregister(b, s);
                    Safe(s.messages.OnDisable, b);
                }
            }
            else if (c is Behaviour host)
            {
                // An Animator loses its state with its object, also when it was off.
                if (host.enabled || host is Animator) host.HostDisable();
            }
            else c.HostDisable();
        }

        public static void Activated(GameObject go)
        {
            foreach (var c in go.components.ToArray()) Wake(c);
            foreach (var child in go.transform.children.ToArray())
                if (child.gameObject.activeSelf && !child.destroyed) Activated(child.gameObject);
        }

        /// Scene load: every component in the scene's active hierarchy wakes
        /// in script execution order (engine components first), each getting
        /// Awake then OnEnable.
        internal sealed class PreparedActivation
        {
            internal readonly List<Component> Engine = new();
            internal readonly List<MonoBehaviour> Scripts = new();
            internal readonly List<BehaviourState> States = new();

            internal void Add(GameObject go)
            {
                AddComponents(go, Engine, Scripts);
                while (States.Count < Scripts.Count) States.Add(new BehaviourState());
            }

            internal void Reserve()
            {
                int required = live.Count + Scripts.Count;
                int capacity = live.EnsureCapacity(0);
                // Keep the usual geometric growth so ordinary activations
                // between preparation and mount can still use the spare slots.
                if (required > capacity) live.EnsureCapacity(Math.Max(required, capacity * 2));
            }
        }

        public static void ActivateLoaded(IReadOnlyList<GameObject> roots, PreparedActivation prepared = null)
        {
            long mark = FrameProfile.MountMark;
            var engine = prepared?.Engine ?? new List<Component>();
            var scripts = prepared?.Scripts ?? new List<MonoBehaviour>();
            if (prepared == null)
                foreach (var root in roots)
                    if (root.activeSelf) Collect(root, engine, scripts);
            if (mark != 0)
            {
                FrameProfile.MountSection("scene.collect", mark);
                FrameProfile.MountCount("scene.engineComponents", engine.Count);
                FrameProfile.MountCount("scene.scripts", scripts.Count);
                mark = FrameProfile.MountMark;
            }
            foreach (var c in engine) Wake(c);
            FrameProfile.MountSection("scene.engineWake", mark);
            mark = FrameProfile.MountMark;
            for (int i = 0; i < scripts.Count; i++) State(scripts[i], prepared?.States[i]);
            scripts.Sort(static (a, b) =>
            {
                var oa = a.lifecycle.order;
                var ob = b.lifecycle.order;
                return oa != ob ? oa.CompareTo(ob) : a.lifecycle.sequence.CompareTo(b.lifecycle.sequence);
            });
            FrameProfile.MountSection("scene.orderScripts", mark);
            mark = FrameProfile.MountMark;
            foreach (var b in scripts)
                if (!b.destroyed && b.gameObject.activeInHierarchy) Wake(b);
            FrameProfile.MountSection("scene.scriptWake", mark);
        }

        static void Collect(GameObject go, List<Component> engine, List<MonoBehaviour> scripts)
        {
            AddComponents(go, engine, scripts);
            foreach (var child in go.transform.children)
                if (child.gameObject.activeSelf) Collect(child.gameObject, engine, scripts);
        }

        static void AddComponents(GameObject go, List<Component> engine, List<MonoBehaviour> scripts)
        {
            foreach (var c in go.components)
            {
                if (c is MonoBehaviour b) scripts.Add(b);
                else engine.Add(c);
            }
        }

        public static void Deactivated(GameObject go)
        {
            // A bare Transform has no disable hook. Bone hierarchies make up
            // most of a stage and do not need a component snapshot here.
            if (go.components.Count != 1 || go.components[0] is not Transform)
            {
                using var snapshot = go.SnapshotComponents<Component>();
                foreach (var c in snapshot)
                {
                    if (c.destroyed) continue;
                    Disable(c);
                    if (c is MonoBehaviour b) Coroutines.StopAll(b);
                }
            }
            var children = go.transform.children;
            if (children.Count == 1)
            {
                var child = children[0];
                if (child.gameObject.activeSelf) Deactivated(child.gameObject);
            }
            else if (children.Count > 1)
            {
                using var snapshot = go.transform.SnapshotChildren();
                foreach (var child in snapshot)
                    if (child.gameObject.activeSelf) Deactivated(child.gameObject);
            }
        }

        public static void EnabledChanged(Behaviour behaviour, bool enabled)
        {
            if (behaviour is MonoBehaviour b)
            {
                var s = State(b);
                if (!s.awoken) return;
                if (enabled) Enable(b, s);
                else
                {
                    PlayerLoop.Unregister(b, s);
                    Safe(s.messages.OnDisable, b);
                }
            }
            else if (enabled) behaviour.HostEnable();
            else behaviour.HostDisable();
        }

        public static void ParentChanged(Transform t, bool wasActive)
        {
            var nowActive = t.gameObject.activeInHierarchy;
            if (wasActive && !nowActive) Deactivated(t.gameObject);
            else if (!wasActive && nowActive) Activated(t.gameObject);
            NotifyParentChanged(t);
        }

        static void NotifyParentChanged(Transform t)
        {
            foreach (var c in t.gameObject.components.ToArray())
                if (c is MonoBehaviour b && !b.destroyed) Safe(State(b).messages.OnTransformParentChanged, b);
            foreach (var child in t.children.ToArray()) NotifyParentChanged(child);
        }

        public static void DestroyGameObject(GameObject go)
        {
            if (go.activeInHierarchy) Deactivated(go);
            List<MeshCollider> colliders = null;
            DestroyTree(go, ref colliders);
            // A sibling's OnDestroy can still read the collider's sharedMesh.
            if (colliders != null)
                foreach (var collider in colliders) collider.ReleaseMesh();
            var t = go.transform;
            if (t.parentInternal != null) t.parentInternal.children.Remove(t);
            else SceneManagement.SceneManager.DetachRoot(go);
            t.parentInternal = null;
            DetachDestroyedChildren(t);
            SceneManagement.SceneManager.InvalidateDestroyedObjectQueries();
        }

        // Keep the original hierarchy visible throughout OnDestroy. Once the
        // callbacks finish, a retained wrapper must not own its dead siblings.
        static void DetachDestroyedChildren(Transform parent)
        {
            var children = parent.children;
            int survivors = 0;
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (!child.destroyed)
                {
                    if (survivors != i) children[survivors] = child;
                    survivors++;
                    continue;
                }
                if (child.children.Count != 0) DetachDestroyedChildren(child);
                child.parentInternal = null;
            }
            children.RemoveRange(survivors, children.Count - survivors);
        }

        static void DestroyTree(GameObject go, ref List<MeshCollider> colliders)
        {
            var children = go.transform.children;
            if (children.Count == 1) DestroyTree(children[0].gameObject, ref colliders);
            else if (children.Count > 1)
            {
                using var snapshot = go.transform.SnapshotChildren();
                foreach (var child in snapshot) DestroyTree(child.gameObject, ref colliders);
            }
            if (go.components.Count == 1 && go.components[0] is Transform transform) Finalize(transform);
            else
                foreach (var c in go.components.ToArray())
                {
                    Finalize(c);
                    if (c is MeshCollider collider) (colliders ??= new()).Add(collider);
                }
            go.components.Clear();
            go.InvalidateComponentLookup();
            go.destroyed = true;
        }

        static void Finalize(Component c)
        {
            if (c.destroyed) return;
            if (c is MonoBehaviour b)
            {
                var s = State(b);
                Coroutines.StopAll(b);
                Invokes.Cancel(b, null);
                if (s.awoken) Safe(s.messages.OnDestroy, b);
                PlayerLoop.Unregister(b, s);
                live.Remove(b);
            }
            c.HostDestroy();
            c.destroyed = true;
        }

        public static void DestroyComponent(Component c)
        {
            if (c.gameObject.activeInHierarchy) Disable(c);
            Finalize(c);
            if (c is MeshCollider collider) collider.ReleaseMesh();
            c.gameObject.components.Remove(c);
            c.gameObject.InvalidateComponentLookup();
            SceneManagement.SceneManager.InvalidateComponentQueries(c);
        }

        public static void Quit()
        {
            foreach (var b in new List<MonoBehaviour>(live))
                if (!b.destroyed) Safe(b.lifecycle.messages.OnApplicationQuit, b);
        }

        internal static void Safe(System.Action<object> message, object target)
        {
            if (message == null) return;
            try
            {
                message(target);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
            }
        }
    }

    public partial class Component
    {
        // Hooks for shim components backed by Godot nodes (renderers, cameras,
        // lights, colliders). Script components never override these.
        internal virtual void HostEnable() { }
        internal virtual void HostDisable() { }
        internal virtual void HostDestroy() { }
    }
}
