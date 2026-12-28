// SPDX-License-Identifier: MIT
using System;
using System.Buffers;
using System.Collections.Generic;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    public enum SendMessageOptions { RequireReceiver, DontRequireReceiver }

    public sealed class GameObject : Object
    {
        internal readonly List<Component> components = new();
        bool activeSelf_ = true;
        internal Scene sceneRef;
        string tag_ = "Untagged";
        [NonSerialized] Type lastComponentType;
        [NonSerialized] Component lastComponent;
        /// Bumps whenever the component list changes or a component is
        /// destroyed (InvalidateComponentLookup). Host caches validate with it.
        [NonSerialized] internal int componentsVersion;
        /// The UI canvas's cached component lookups for this object (host-owned).
        [NonSerialized] internal object hostCanvasNode;

        public GameObject() : this("New Game Object") { }

        public GameObject(string name) : this(name, false) { }

        public GameObject(string name, params Type[] components) : this(name, false)
        {
            foreach (var type in components) AddComponent(type);
        }

        /// Loader and cloner construct with `rectTransform` chosen up front
        /// and attach to a scene themselves.
        internal GameObject(string name, bool rectTransform, bool registerInActiveScene = true)
        {
            this.name = name;
            var t = rectTransform ? new RectTransform() : new Transform();
            t.Attach(this);
            components.Add(t);
            transform = t;
            if (registerInActiveScene) SceneManager.AttachRoot(this, SceneManager.GetActiveScene());
        }

        public Transform transform { get; internal set; }
        public GameObject gameObject => this;
        int layer_;
        public int layer
        {
            get => layer_;
            set
            {
                if (layer_ == value) return;
                layer_ = value;
                // Query candidate sets are filed by layer: only member colliders need re-filing.
                foreach (var c in components)
                    if (c is Renderer r) r.HostWake();
                    else if (c is Collider collider) Physics.active.LayerChanged(collider);
            }
        }
        public bool isStatic { get; set; }
        public Scene scene => sceneRef;

        public string tag
        {
            get => tag_;
            set => tag_ = string.IsNullOrEmpty(value) ? "Untagged" : value;
        }

        public bool CompareTag(string tag) => tag_ == tag;

        public bool activeSelf => activeSelf_;

        /// Prefab and asset hierarchies belong to no scene and are never
        /// active, so loading them runs no lifecycle.
        public bool activeInHierarchy
        {
            get
            {
                var t = transform;
                while (true)
                {
                    if (!t.gameObject.activeSelf_) return false;
                    if (t.parentInternal == null) return t.gameObject.sceneRef.handle != 0;
                    t = t.parentInternal;
                }
            }
        }

        [Obsolete] public bool active { get => activeInHierarchy; set => SetActive(value); }

        public void SetActive(bool value)
        {
            if (activeSelf_ == value || destroyed) return;
            var parentActive = transform.parentInternal != null ? transform.parentInternal.gameObject.activeInHierarchy : sceneRef.handle != 0;
            activeSelf_ = value;
            if (!parentActive) return;
            if (value) Lifecycle.Activated(this);
            else Lifecycle.Deactivated(this);
        }

        // Internal flag set without lifecycle, used while building hierarchies.
        internal void SetActiveSelfRaw(bool value) => activeSelf_ = value;

        public T AddComponent<T>() where T : Component => (T)AddComponent(typeof(T));

        public Component AddComponent(Type componentType)
        {
            if (componentType == typeof(Transform)) return transform;
            if (componentType == typeof(RectTransform))
            {
                if (transform is RectTransform existing) return existing;
                throw new NotSupportedException("Replacing a Transform with a RectTransform after creation");
            }
            var component = (Component)Activator.CreateInstance(componentType, true);
            AttachComponent(component);
            // Unity resets a MeshCollider added at runtime to its object's
            // MeshFilter mesh; loaded or cloned colliders keep their own m_Mesh.
            // REROLL's GameManager relies on it for the "Hole" background walls.
            if (component is MeshCollider meshCollider && GetComponent<MeshFilter>() is { } meshFilter)
                meshCollider.sharedMesh = meshFilter.sharedMesh;
            foreach (RequireComponent require in componentType.GetCustomAttributes(typeof(RequireComponent), true))
            {
                foreach (var needed in new[] { require.m_Type0, require.m_Type1, require.m_Type2 })
                    if (needed != null && GetComponent(needed) == null) AddComponent(needed);
            }
            Lifecycle.ComponentAdded(component);
            return component;
        }

        internal void AttachComponent(Component component)
        {
            component.Attach(this);
            components.Add(component);
            InvalidateComponentLookup();
            if (sceneRef.handle != 0) SceneManager.InvalidateComponentQueries(component);
        }

        internal void InvalidateComponentLookup()
        {
            lastComponentType = null;
            lastComponent = null;
            componentsVersion++;
        }

        public T GetComponent<T>()
        {
            // Render publication repeatedly asks each prop for its MeshFilter.
            // Keep just the last query, including misses; membership edits
            // invalidate it, and destruction callbacks still see live entries.
            if (lastComponentType == typeof(T) && (ReferenceEquals(lastComponent, null) || !lastComponent.destroyed))
                return ReferenceEquals(lastComponent, null) ? default : (T)(object)lastComponent;
            foreach (var c in components)
                if (c is T typed && !c.destroyed)
                {
                    lastComponentType = typeof(T);
                    lastComponent = c;
                    return typed;
                }
            lastComponentType = typeof(T);
            lastComponent = null;
            return default;
        }

        public Component GetComponent(Type type)
        {
            foreach (var c in components)
                if (type.IsInstanceOfType(c) && !c.destroyed) return c;
            return null;
        }

        public Component GetComponent(string type)
        {
            foreach (var c in components)
                if (c.GetType().Name == type && !c.destroyed) return c;
            return null;
        }

        public bool TryGetComponent<T>(out T component)
        {
            component = GetComponent<T>();
            return component != null;
        }

        public T[] GetComponents<T>()
        {
            var found = new List<T>();
            GetComponents(found);
            return found.ToArray();
        }

        // Host callbacks may lazily attach components or destroy existing
        // ones during a walk. Freeze the same references/order as the public
        // array API, with explicitly returned storage for the frame hot path.
        internal ComponentSnapshot<T> SnapshotComponents<T>() where T : Component => new(components);
        internal readonly ref struct ComponentSnapshot<T> where T : Component
        {
            readonly T[] items;
            readonly int count;
            internal ComponentSnapshot(List<Component> components)
            {
                count=0;
                foreach(var component in components)
                    if(component is T && !component.destroyed) count++;
                if(count==0) { items=null; return; }
                items=ArrayPool<T>.Shared.Rent(count);
                int index=0;
                foreach(var component in components)
                    if(component is T typed && !component.destroyed) items[index++]=typed;
            }
            public ReadOnlySpan<T>.Enumerator GetEnumerator() => new ReadOnlySpan<T>(items,0,count).GetEnumerator();
            public void Dispose() { if(items!=null) ArrayPool<T>.Shared.Return(items,clearArray:true); }
        }

        public void GetComponents<T>(List<T> results)
        {
            results.Clear();
            foreach (var c in components)
                if (c is T typed && !c.destroyed) results.Add(typed);
        }

        public Component[] GetComponents(Type type)
        {
            var found = new List<Component>();
            foreach (var c in components)
                if (type.IsInstanceOfType(c) && !c.destroyed) found.Add(c);
            return found.ToArray();
        }

        public T GetComponentInChildren<T>() => GetComponentInChildren<T>(false);

        public T GetComponentInChildren<T>(bool includeInactive)
        {
            var own = GetComponent<T>();
            if (own != null) return own;
            foreach (var child in transform.children)
            {
                if (!includeInactive && !child.gameObject.activeSelf_) continue;
                var found = child.gameObject.GetComponentInChildren<T>(includeInactive);
                if (found != null) return found;
            }
            return default;
        }

        public Component GetComponentInChildren(Type type) => GetComponentInChildren(type, false);

        public Component GetComponentInChildren(Type type, bool includeInactive)
        {
            var own = GetComponent(type);
            if (own != null) return own;
            foreach (var child in transform.children)
            {
                if (!includeInactive && !child.gameObject.activeSelf_) continue;
                var found = child.gameObject.GetComponentInChildren(type, includeInactive);
                if (found != null) return found;
            }
            return null;
        }

        public T[] GetComponentsInChildren<T>() => GetComponentsInChildren<T>(false);

        public T[] GetComponentsInChildren<T>(bool includeInactive)
        {
            var found = new List<T>();
            GetComponentsInChildren(includeInactive, found);
            return found.ToArray();
        }

        public void GetComponentsInChildren<T>(List<T> results) => GetComponentsInChildren(false, results);

        public void GetComponentsInChildren<T>(bool includeInactive, List<T> results)
        {
            results.Clear();
            CollectInChildren(includeInactive, results);
        }

        void CollectInChildren<T>(bool includeInactive, List<T> results)
        {
            foreach (var c in components)
                if (c is T typed && !c.destroyed) results.Add(typed);
            foreach (var child in transform.children)
                if (includeInactive || child.gameObject.activeSelf_) child.gameObject.CollectInChildren(includeInactive, results);
        }

        public Component[] GetComponentsInChildren(Type type, bool includeInactive = false)
        {
            var found = new List<Component>();
            CollectInChildren(type, includeInactive, found);
            return found.ToArray();
        }

        void CollectInChildren(Type type, bool includeInactive, List<Component> results)
        {
            foreach (var c in components)
                if (type.IsInstanceOfType(c) && !c.destroyed) results.Add(c);
            foreach (var child in transform.children)
                if (includeInactive || child.gameObject.activeSelf_) child.gameObject.CollectInChildren(type, includeInactive, results);
        }

        public T GetComponentInParent<T>()
        {
            for (var t = transform; t != null; t = t.parentInternal)
            {
                if (!t.gameObject.activeInHierarchy) continue;
                var found = t.gameObject.GetComponent<T>();
                if (found != null) return found;
            }
            return default;
        }

        public Component GetComponentInParent(Type type)
        {
            for (var t = transform; t != null; t = t.parentInternal)
            {
                if (!t.gameObject.activeInHierarchy) continue;
                var found = t.gameObject.GetComponent(type);
                if (found != null) return found;
            }
            return null;
        }

        public T[] GetComponentsInParent<T>(bool includeInactive = false)
        {
            var found = new List<T>();
            for (var t = transform; t != null; t = t.parentInternal)
            {
                if (!includeInactive && !t.gameObject.activeInHierarchy) continue;
                foreach (var c in t.gameObject.components)
                    if (c is T typed && !c.destroyed) found.Add(typed);
            }
            return found.ToArray();
        }

        public void SendMessage(string methodName) => SendMessage(methodName, null, SendMessageOptions.RequireReceiver);
        public void SendMessage(string methodName, object value) => SendMessage(methodName, value, SendMessageOptions.RequireReceiver);
        public void SendMessage(string methodName, SendMessageOptions options) => SendMessage(methodName, null, options);

        public void SendMessage(string methodName, object value, SendMessageOptions options)
        {
            var received = false;
            foreach (var c in components.ToArray())
            {
                if (c is not MonoBehaviour behaviour || c.destroyed) continue;
                var m = MessageCache.For(c.GetType()).Named(methodName);
                if (m == null) continue;
                received = true;
                MessageCache.InvokeNamed(m, behaviour, value);
            }
            if (!received && options == SendMessageOptions.RequireReceiver)
                Debug.LogError($"SendMessage {methodName} has no receiver!");
        }

        public void SendMessageUpwards(string methodName, object value = null, SendMessageOptions options = SendMessageOptions.RequireReceiver)
        {
            for (var t = transform; t != null; t = t.parentInternal) t.gameObject.SendMessage(methodName, value, SendMessageOptions.DontRequireReceiver);
        }

        public void BroadcastMessage(string methodName) => BroadcastMessage(methodName, null, SendMessageOptions.RequireReceiver);
        public void BroadcastMessage(string methodName, object parameter) => BroadcastMessage(methodName, parameter, SendMessageOptions.RequireReceiver);
        public void BroadcastMessage(string methodName, SendMessageOptions options) => BroadcastMessage(methodName, null, options);

        public void BroadcastMessage(string methodName, object parameter, SendMessageOptions options)
        {
            if (!activeInHierarchy) return;
            SendMessage(methodName, parameter, SendMessageOptions.DontRequireReceiver);
            foreach (var child in transform.children.ToArray()) child.gameObject.BroadcastMessage(methodName, parameter, options);
        }

        public static GameObject Find(string name) => SceneManager.FindActiveGameObject(name);

        public static GameObject FindWithTag(string tag) => FindGameObjectWithTag(tag);

        public static GameObject FindGameObjectWithTag(string tag)
        {
            foreach (var go in SceneManager.EnumerateActiveGameObjects())
                if (go.tag_ == tag) return go;
            return null;
        }

        public static GameObject[] FindGameObjectsWithTag(string tag)
        {
            var found = new List<GameObject>();
            foreach (var go in SceneManager.EnumerateActiveGameObjects())
                if (go.tag_ == tag) found.Add(go);
            return found.ToArray();
        }

        public static GameObject CreatePrimitive(PrimitiveType type)
        {
            var go = new GameObject(type.ToString());
            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>();
            return go;
        }

        internal override void DestroyNow()
        {
            if (destroyed) return;
            Lifecycle.DestroyGameObject(this);
        }
    }

    public enum PrimitiveType { Sphere, Capsule, Cylinder, Cube, Plane, Quad }
}
