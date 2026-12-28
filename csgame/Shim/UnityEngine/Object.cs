// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    [Flags]
    public enum HideFlags
    {
        None = 0,
        HideInHierarchy = 1,
        HideInInspector = 2,
        DontSaveInEditor = 4,
        NotEditable = 8,
        DontSaveInBuild = 16,
        DontUnloadUnusedAsset = 32,
        DontSave = 52,
        HideAndDontSave = 61,
    }

    /// Base of every engine object. Like Unity, a destroyed object compares
    /// equal to null while the C# reference stays alive.
    public class Object
    {
        static int nextInstanceId = 1;

        readonly int instanceId = nextInstanceId++;
        string objectName = "";
        internal bool destroyed;

        public virtual string name
        {
            get => objectName;
            set => objectName = value ?? "";
        }

        public HideFlags hideFlags { get; set; }

        public int GetInstanceID() => instanceId;

        static bool IsNull(Object o) => ReferenceEquals(o, null) || o.destroyed;

        public static bool operator ==(Object x, Object y)
        {
            var xNull = IsNull(x);
            var yNull = IsNull(y);
            if (xNull || yNull) return xNull && yNull;
            return ReferenceEquals(x, y);
        }

        public static bool operator !=(Object x, Object y) => !(x == y);

        public static implicit operator bool(Object exists) => !IsNull(exists);

        public override bool Equals(object other) =>
            other is Object o ? this == o : other == null && IsNull(this);

        public override int GetHashCode() => instanceId;

        public override string ToString() => $"{name} ({GetType().Name})";

        public static void Destroy(Object obj) => Destroy(obj, 0f);

        public static void Destroy(Object obj, float t)
        {
            if (IsNull(obj)) return;
            PlayerLoop.ScheduleDestroy(obj, t);
        }

        public static void DestroyImmediate(Object obj) => DestroyImmediate(obj, false);

        public static void DestroyImmediate(Object obj, bool allowDestroyingAssets)
        {
            if (IsNull(obj)) return;
            obj.DestroyNow();
        }

        public static void DontDestroyOnLoad(Object target)
        {
            var go = target as GameObject ?? (target as Component)?.gameObject;
            if (go == null) return;
            var root = go.transform.root.gameObject;
            SceneManager.MoveToDontDestroyOnLoad(root);
        }

        /// Destroys now: components first, children with their GameObject.
        internal virtual void DestroyNow() => destroyed = true;

        public static T Instantiate<T>(T original) where T : Object => (T)Instantiate((Object)original);

        public static T Instantiate<T>(T original, Transform parent) where T : Object =>
            (T)Instantiate((Object)original, parent, false);

        public static T Instantiate<T>(T original, Transform parent, bool worldPositionStays) where T : Object =>
            (T)Instantiate((Object)original, parent, worldPositionStays);

        public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation) where T : Object =>
            (T)Instantiate((Object)original, position, rotation);

        public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation, Transform parent) where T : Object =>
            (T)Instantiate((Object)original, position, rotation, parent);

        public static Object Instantiate(Object original) => Instantiate(original, null, false);

        public static Object Instantiate(Object original, Transform parent) => Instantiate(original, parent, false);

        public static Object Instantiate(Object original, Transform parent, bool instantiateInWorldSpace)
        {
            if (IsNull(original)) throw new ArgumentException("The Object you want to instantiate is null.");
            var clone = ObjectCloner.Clone(original, parent, instantiateInWorldSpace, null, null);
            Instantiated?.Invoke(clone);
            return clone;
        }

        /// Host hook (wide preview): called with each new clone.
        public static Action<Object> Instantiated;

        public static Object Instantiate(Object original, Vector3 position, Quaternion rotation) =>
            Instantiate(original, position, rotation, null);

        public static Object Instantiate(Object original, Vector3 position, Quaternion rotation, Transform parent)
        {
            if (IsNull(original)) throw new ArgumentException("The Object you want to instantiate is null.");
            var clone = ObjectCloner.Clone(original, parent, false, position, rotation);
            Instantiated?.Invoke(clone);
            return clone;
        }

        public static T FindObjectOfType<T>() where T : Object => (T)FindObjectOfType(typeof(T));

        public static Object FindObjectOfType(Type type)
        {
            return SceneManager.FindLoadedObjects<Object>(type, null);
        }

        public static T[] FindObjectsOfType<T>() where T : Object => SceneManager.FindLoadedObjectArray<T>(typeof(T));

        public static Object[] FindObjectsOfType(Type type) => SceneManager.FindLoadedObjectArray<Object>(type);
    }

    public class ScriptableObject : Object
    {
        public static T CreateInstance<T>() where T : ScriptableObject => (T)CreateInstance(typeof(T));

        public static ScriptableObject CreateInstance(Type type)
        {
            var instance = (ScriptableObject)Activator.CreateInstance(type, true);
            instance.InvokeAwake();
            return instance;
        }

        internal void InvokeAwake()
        {
            var messages = MessageCache.For(GetType());
            messages.Awake?.Invoke(this);
            messages.OnEnable?.Invoke(this);
        }
    }
}
