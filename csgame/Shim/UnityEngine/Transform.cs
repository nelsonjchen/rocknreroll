// SPDX-License-Identifier: MIT
using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;

namespace UnityEngine
{
    public enum Space { World, Self }

    /// Local TRS in Unity's left-handed space with a lazily composed world
    /// matrix. Invariant: a dirty transform has only dirty descendants.
    public class Transform : Component, IEnumerable
    {
        Vector3 localPosition_;
        Quaternion localRotation_ = Quaternion.identity;
        Vector3 localScale_ = Vector3.one;

        [NonSerialized] internal Transform parentInternal;
        internal readonly List<Transform> children = new();
        [NonSerialized] internal int siblingIndex;

        [NonSerialized] bool worldDirty = true;
        [NonSerialized] Matrix4x4 localToWorld_;
        [NonSerialized] Matrix4x4 worldToLocal_;
        [NonSerialized] bool inverseDirty = true;
        [NonSerialized] Quaternion worldRotation_;
        [NonSerialized] Vector3 worldScale_;

        // Godot-side bindings (renderers, cameras, lights) that need this
        // transform's world matrix when it changes.
        [NonSerialized] internal int hostBindings;
        /// Bumps whenever this transform's world matrix may have changed.
        [NonSerialized] internal int version;
        /// Bumps with any transform's version: when unchanged, no version moved.
        internal static int versionEpoch;
        /// Host ray queries (native candidate rows): the current version of each
        /// watched transform by watch id, so rows validate from one int array
        /// instead of visiting every transform. -1 when not watched.
        [NonSerialized] internal int queryWatch = -1;
        internal static int[] QueryWatchVersions = new int[256];
        static int queryWatchNext;
        static readonly Stack<int> queryWatchFree = new();
        internal int QueryWatch()
        {
            if (queryWatch < 0)
            {
                queryWatch = queryWatchFree.Count > 0 ? queryWatchFree.Pop() : queryWatchNext++;
                if (queryWatch >= QueryWatchVersions.Length) Array.Resize(ref QueryWatchVersions, QueryWatchVersions.Length * 2);
            }
            QueryWatchVersions[queryWatch] = version;
            return queryWatch;
        }
        internal override void HostDestroy()
        {
            if (queryWatch >= 0) { queryWatchFree.Push(queryWatch); queryWatch = -1; }
        }
        [NonSerialized] internal bool queuedForSync;
        /// Slot in the render host's tick interpolation, or -1.
        [NonSerialized] internal int interpolationSlot = -1;

        public bool hasChanged { get; set; } = true;

        internal Transform() { }

        void Invalidate()
        {
            hasChanged = true;
            if (worldDirty) return;
            worldDirty = true;
            version++;
            versionEpoch++;
            if (queryWatch >= 0) QueryWatchVersions[queryWatch] = version;
            if (hostBindings > 0) TransformSync.Queue(this);
            foreach (var child in children) child.Invalidate();
        }

        void UpdateWorld()
        {
            if (!worldDirty) return;
            var local = Matrix4x4.TRS(localPosition_, localRotation_, localScale_);
            if (parentInternal != null)
            {
                parentInternal.UpdateWorld();
                localToWorld_ = parentInternal.localToWorld_ * local;
                worldRotation_ = parentInternal.worldRotation_ * localRotation_;
                worldScale_ = Vector3.Scale(parentInternal.worldScale_, localScale_);
            }
            else
            {
                localToWorld_ = local;
                worldRotation_ = localRotation_;
                worldScale_ = localScale_;
            }
            worldDirty = false;
            inverseDirty = true;
        }

        // Bindings that lost their sync while clean must still be published once.
        internal void BindHost()
        {
            hostBindings++;
            TransformSync.Queue(this);
        }

        internal void UnbindHost() => hostBindings = Math.Max(0, hostBindings - 1);

        public Vector3 localPosition
        {
            get => localPosition_;
            set
            {
                localPosition_ = value;
                Invalidate();
                LocalPositionWritten();
            }
        }

        // RectTransform derives anchoredPosition from direct writes and
        // relayouts when reparented.
        internal virtual void LocalPositionWritten() { }
        internal virtual void ParentAssigned() { }

        public Quaternion localRotation
        {
            get => localRotation_;
            // Unity stores unit rotations; repeated q * rotation would otherwise drift in length.
            set { localRotation_ = Quaternion.Normalize(value); Invalidate(); }
        }

        public Vector3 localScale
        {
            get => localScale_;
            set { localScale_ = value; Invalidate(); }
        }

        public Vector3 localEulerAngles
        {
            get => localRotation_.eulerAngles;
            set => localRotation = Quaternion.Euler(value);
        }

        public Vector3 position
        {
            get
            {
                UpdateWorld();
                return new Vector3(localToWorld_.m03, localToWorld_.m13, localToWorld_.m23);
            }
            set => localPosition = parentInternal != null ? parentInternal.InverseTransformPoint(value) : value;
        }

        public Quaternion rotation
        {
            get
            {
                UpdateWorld();
                return worldRotation_;
            }
            set => localRotation = parentInternal != null ? Quaternion.Inverse(parentInternal.rotation) * value : value;
        }

        public Vector3 eulerAngles
        {
            get => rotation.eulerAngles;
            set => rotation = Quaternion.Euler(value);
        }

        public Vector3 lossyScale
        {
            get
            {
                UpdateWorld();
                return worldScale_;
            }
        }

        public Matrix4x4 localToWorldMatrix
        {
            get
            {
                UpdateWorld();
                return localToWorld_;
            }
        }

        public Matrix4x4 worldToLocalMatrix
        {
            get
            {
                UpdateWorld();
                if (inverseDirty)
                {
                    worldToLocal_ = localToWorld_.inverse;
                    inverseDirty = false;
                }
                return worldToLocal_;
            }
        }

        public Vector3 right
        {
            get => rotation * Vector3.right;
            set => rotation = Quaternion.FromToRotation(Vector3.right, value);
        }

        public Vector3 up
        {
            get => rotation * Vector3.up;
            set => rotation = Quaternion.FromToRotation(Vector3.up, value);
        }

        public Vector3 forward
        {
            get => rotation * Vector3.forward;
            set => rotation = Quaternion.LookRotation(value);
        }

        public void SetPositionAndRotation(Vector3 position, Quaternion rotation)
        {
            this.position = position;
            this.rotation = rotation;
        }

        public Transform parent
        {
            get => parentInternal;
            set => SetParent(value, true);
        }

        public Transform root
        {
            get
            {
                var t = this;
                while (t.parentInternal != null) t = t.parentInternal;
                return t;
            }
        }

        public int childCount => children.Count;

        public Transform GetChild(int index)
        {
            if (index < 0 || index >= children.Count) throw new UnityException("Transform child out of bounds");
            return children[index];
        }

        public void SetParent(Transform parent) => SetParent(parent, true);

        /// Bumped by every SetParent, so watchers (NativeAnimator's bindings)
        /// can tell cheaply whether any parent changed since they last looked.
        internal static int ParentVersion;

        public void SetParent(Transform newParent, bool worldPositionStays)
        {
            if (newParent == parentInternal || destroyed) return;
            ParentVersion++;
            for (var t = newParent; t != null; t = t.parentInternal)
                if (t == this) throw new InvalidOperationException("Cannot parent a transform to its own descendant");

            var wasActive = gameObject.activeInHierarchy;
            Vector3 worldPosition = default, worldScale = default;
            Quaternion worldRotation = default;
            if (worldPositionStays)
            {
                worldPosition = position;
                worldRotation = rotation;
                worldScale = lossyScale;
            }

            if (parentInternal != null) parentInternal.children.Remove(this);
            else SceneManagement.SceneManager.DetachRoot(gameObject);
            parentInternal = newParent;
            SceneManagement.SceneManager.InvalidateHierarchyQueries(gameObject);
            if (newParent != null)
            {
                siblingIndex = newParent.children.Count;
                newParent.children.Add(this);
                SceneManagement.SceneManager.SetSceneRecursive(gameObject, newParent.gameObject.sceneRef);
            }
            else
            {
                SceneManagement.SceneManager.AttachRoot(gameObject, gameObject.sceneRef);
            }

            if (worldPositionStays)
            {
                localPosition_ = newParent != null ? newParent.InverseTransformPoint(worldPosition) : worldPosition;
                localRotation_ = newParent != null ? Quaternion.Inverse(newParent.rotation) * worldRotation : worldRotation;
                if (newParent != null)
                {
                    var parentScale = newParent.lossyScale;
                    localScale_ = new Vector3(
                        parentScale.x != 0f ? worldScale.x / parentScale.x : 0f,
                        parentScale.y != 0f ? worldScale.y / parentScale.y : 0f,
                        parentScale.z != 0f ? worldScale.z / parentScale.z : 0f);
                }
                else localScale_ = worldScale;
            }

            worldDirty = false;
            Invalidate();
            ParentAssigned();
            Lifecycle.ParentChanged(this, wasActive);
        }

        // Loader-only: attach under a parent with no lifecycle or world-space fixup.
        internal void SetParentRaw(Transform newParent)
        {
            parentInternal?.children.Remove(this);
            parentInternal = newParent;
            if (newParent is not null)
            {
                siblingIndex = newParent.children.Count;
                newParent.children.Add(this);
            }
            if (gameObject.sceneRef.handle != 0 || newParent?.gameObject.sceneRef.handle > 0)
                SceneManagement.SceneManager.InvalidateHierarchyQueries(gameObject);
            worldDirty = false;
            Invalidate();
        }

        public void DetachChildren()
        {
            foreach (var child in children.ToArray()) child.SetParent(null, true);
        }

        public Transform Find(string n)
        {
            var path = n.AsSpan(0, n.Length);
            if (path.IndexOf('/') < 0)
            {
                if (path.IsEmpty) return this;
                foreach (var child in children)
                    if (child.gameObject.name == n) return child;
                return null;
            }
            var current = this;
            foreach (var range in path.Split('/'))
            {
                var segment = path[range];
                if (segment.IsEmpty) continue;
                Transform next = null;
                foreach (var child in current.children)
                {
                    if (child.gameObject.name.AsSpan().SequenceEqual(segment))
                    {
                        next = child;
                        break;
                    }
                }
                if (next == null) return null;
                current = next;
            }
            return current;
        }

        [Obsolete] public Transform FindChild(string n) => Find(n);

        public bool IsChildOf(Transform parent)
        {
            for (var t = this; t != null; t = t.parentInternal)
                if (t == parent) return true;
            return false;
        }

        public int GetSiblingIndex()
        {
            if (parentInternal == null) return SceneManagement.SceneManager.RootIndex(gameObject);
            var siblings = parentInternal.children;
            if (destroyed) return siblings.IndexOf(this);
            if ((uint)siblingIndex < (uint)siblings.Count && ReferenceEquals(siblings[siblingIndex], this))
                return siblingIndex;
            // A removal or reorder may shift many children. Repair their cached
            // positions together on the first lookup in the changed range.
            siblingIndex = -1;
            for (int i = 0; i < siblings.Count; i++) siblings[i].siblingIndex = i;
            return siblingIndex;
        }

        public void SetSiblingIndex(int index)
        {
            if (parentInternal == null)
            {
                SceneManagement.SceneManager.SetRootIndex(gameObject, index);
                return;
            }
            var siblings = parentInternal.children;
            siblings.Remove(this);
            siblings.Insert(Mathf.Clamp(index, 0, siblings.Count), this);
            SceneManagement.SceneManager.InvalidateHierarchyQueries(gameObject);
            Invalidate();
        }

        public void SetAsFirstSibling() => SetSiblingIndex(0);
        public void SetAsLastSibling() => SetSiblingIndex(int.MaxValue);

        public Vector3 TransformPoint(Vector3 p) => localToWorldMatrix.MultiplyPoint3x4(p);
        public Vector3 TransformPoint(float x, float y, float z) => TransformPoint(new Vector3(x, y, z));
        // Walks the chain instead of inverting the world matrix: exact for
        // TRS hierarchies and allocation-free.
        public Vector3 InverseTransformPoint(Vector3 p)
        {
            var local = parentInternal != null ? parentInternal.InverseTransformPoint(p) : p;
            local = Quaternion.Inverse(localRotation_) * (local - localPosition_);
            return new Vector3(
                localScale_.x != 0f ? local.x / localScale_.x : 0f,
                localScale_.y != 0f ? local.y / localScale_.y : 0f,
                localScale_.z != 0f ? local.z / localScale_.z : 0f);
        }

        public Vector3 InverseTransformPoint(float x, float y, float z) => InverseTransformPoint(new Vector3(x, y, z));
        public Vector3 TransformDirection(Vector3 d) => rotation * d;
        public Vector3 TransformDirection(float x, float y, float z) => TransformDirection(new Vector3(x, y, z));
        public Vector3 InverseTransformDirection(Vector3 d) => Quaternion.Inverse(rotation) * d;
        public Vector3 InverseTransformDirection(float x, float y, float z) => InverseTransformDirection(new Vector3(x, y, z));
        public Vector3 TransformVector(Vector3 v) => localToWorldMatrix.MultiplyVector(v);
        public Vector3 InverseTransformVector(Vector3 v) => worldToLocalMatrix.MultiplyVector(v);

        public void Translate(Vector3 translation) => Translate(translation, Space.Self);

        public void Translate(Vector3 translation, Space relativeTo)
        {
            if (relativeTo == Space.World) position += translation;
            else position += TransformDirection(translation);
        }

        public void Translate(float x, float y, float z) => Translate(new Vector3(x, y, z), Space.Self);
        public void Translate(float x, float y, float z, Space relativeTo) => Translate(new Vector3(x, y, z), relativeTo);
        public void Translate(Vector3 translation, Transform relativeTo) =>
            position += relativeTo != null ? relativeTo.TransformDirection(translation) : translation;

        public void Rotate(Vector3 eulers) => Rotate(eulers, Space.Self);

        public void Rotate(Vector3 eulers, Space relativeTo)
        {
            var delta = Quaternion.Euler(eulers);
            if (relativeTo == Space.Self) localRotation = localRotation_ * delta;
            else rotation = delta * rotation;
        }

        public void Rotate(float xAngle, float yAngle, float zAngle) => Rotate(new Vector3(xAngle, yAngle, zAngle), Space.Self);
        public void Rotate(float xAngle, float yAngle, float zAngle, Space relativeTo) => Rotate(new Vector3(xAngle, yAngle, zAngle), relativeTo);
        public void Rotate(Vector3 axis, float angle) => Rotate(axis, angle, Space.Self);

        public void Rotate(Vector3 axis, float angle, Space relativeTo)
        {
            if (relativeTo == Space.Self) localRotation = localRotation_ * Quaternion.AngleAxis(angle, axis);
            else rotation = Quaternion.AngleAxis(angle, axis) * rotation;
        }

        // The obsolete two-argument overload forwards straight to the engine's
        // internal RotateAround, which takes radians (the save-select katamari
        // rolls at 5-10 rad/s).
        [Obsolete] public void RotateAround(Vector3 axis, float angle) => Rotate(axis, angle * Mathf.Rad2Deg, Space.World);

        public void RotateAround(Vector3 point, Vector3 axis, float angle)
        {
            var q = Quaternion.AngleAxis(angle, axis);
            position = point + q * (position - point);
            rotation = q * rotation;
        }

        public void LookAt(Transform target) => LookAt(target.position, Vector3.up);
        public void LookAt(Transform target, Vector3 worldUp) => LookAt(target.position, worldUp);
        public void LookAt(Vector3 worldPosition) => LookAt(worldPosition, Vector3.up);

        public void LookAt(Vector3 worldPosition, Vector3 worldUp)
        {
            var forwardDirection = worldPosition - position;
            if (forwardDirection.sqrMagnitude > 1E-12f) rotation = Quaternion.LookRotation(forwardDirection, worldUp);
        }

        public IEnumerator GetEnumerator() => children.ToArray().GetEnumerator();

        // Host traversal keeps the same snapshot semantics across callbacks,
        // but can explicitly return its temporary storage after the walk.
        internal ChildSnapshot SnapshotChildren() => new(children);
        internal readonly ref struct ChildSnapshot
        {
            readonly Transform[] items;
            readonly int count;
            internal ChildSnapshot(List<Transform> children)
            {
                count=children.Count;
                items=count==0?null:ArrayPool<Transform>.Shared.Rent(count);
                if(count>0) children.CopyTo(items);
            }
            public ReadOnlySpan<Transform>.Enumerator GetEnumerator() => new ReadOnlySpan<Transform>(items,0,count).GetEnumerator();
            public void Dispose() { if(items!=null) ArrayPool<Transform>.Shared.Return(items,clearArray:true); }
        }
    }

    internal static class TransformSync
    {
        static readonly List<Transform> queued = new();

        public static void Queue(Transform t)
        {
            if (t.queuedForSync) return;
            t.queuedForSync = true;
            queued.Add(t);
        }

        /// Hands every changed host-bound transform to `publish` once.
        public static void Flush(Action<Transform> publish)
        {
            for (var i = 0; i < queued.Count; i++)
            {
                var t = queued[i];
                t.queuedForSync = false;
                if (!t.destroyed && t.hostBindings > 0) publish(t);
            }
            queued.Clear();
        }
    }

    public class UnityException : Exception
    {
        public UnityException() { }
        public UnityException(string message) : base(message) { }
    }

    public class MissingReferenceException : Exception
    {
        public MissingReferenceException() { }
        public MissingReferenceException(string message) : base(message) { }
    }

    public class MissingComponentException : Exception
    {
        public MissingComponentException() { }
        public MissingComponentException(string message) : base(message) { }
    }
}
