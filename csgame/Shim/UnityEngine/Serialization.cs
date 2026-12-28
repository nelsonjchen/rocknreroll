// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine
{
    /// Unity's serialized-field rules, per type: public or [SerializeField]
    /// instance fields that are not readonly, const or [NonSerialized], of a
    /// serializable type. Shim (engine) types serialize their private state too.
    /// Used by the scene loader and by Instantiate.
    public sealed class SerializedLayout
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        static readonly Dictionary<Type, SerializedLayout> cache = new();
        static readonly Assembly shimAssembly = typeof(Object).Assembly;

        public readonly Type type;
        public readonly FieldInfo[] fields;

        SerializedLayout(Type type)
        {
            this.type = type;
            var list = new List<FieldInfo>();
            var chain = new List<Type>();
            for (var t = type; t != null && t != typeof(Object) && t != typeof(object); t = t.BaseType) chain.Add(t);
            chain.Reverse();
            foreach (var t in chain)
            {
                var engine = IsEngineType(t);
                foreach (var f in t.GetFields(Fields))
                {
                    if (f.IsInitOnly || f.IsLiteral || f.IsNotSerialized) continue;
                    if (f.Name.Contains('<')) continue; // compiler-generated backing fields
                    if (!engine && !f.IsPublic && f.GetCustomAttribute<SerializeField>() == null) continue;
                    if (!IsSerializableType(f.FieldType)) continue;
                    list.Add(f);
                }
            }
            fields = list.ToArray();
        }

        public static SerializedLayout For(Type type)
        {
            if (!cache.TryGetValue(type, out var layout)) cache[type] = layout = new SerializedLayout(type);
            return layout;
        }

        static bool IsEngineType(Type t) =>
#if RECOVERED_ALC
            // Recovered UnityEngine.PostProcessing models were engine types
            // when they compiled into the shim's assembly; keep that.
            (t.Assembly == shimAssembly || t.Assembly == KatamariReroll.Host.RecoveredAssembly.EnsureLoaded()) &&
            t.Namespace != null
#else
            t.Assembly == shimAssembly && t.Namespace != null
#endif
            && t.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal);

        public static bool IsSerializableType(Type t)
        {
            if (t.IsArray) return t.GetArrayRank() == 1 && IsSerializableElement(t.GetElementType());
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) return IsSerializableElement(t.GetGenericArguments()[0]);
            return IsSerializableElement(t);
        }

        static bool IsSerializableElement(Type t)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string)) return true;
            if (typeof(Object).IsAssignableFrom(t)) return true;
            if (typeof(Delegate).IsAssignableFrom(t) || t.IsPointer || t == typeof(IntPtr)) return false;
            if (t.IsArray || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))) return false;
            if (t.IsGenericType) return IsEngineType(t) || t.IsDefined(typeof(SerializableAttribute), false);
            if (t.IsAbstract || t.IsInterface) return false;
            if (IsEngineType(t) && t.IsValueType) return true;
            return t.IsDefined(typeof(SerializableAttribute), false);
        }
    }

    /// Instantiate: clones a GameObject hierarchy, copying serialized fields
    /// and remapping references that point inside the cloned hierarchy.
    internal static class ObjectCloner
    {
        public static Object Clone(Object original, Transform parent, bool worldSpace, Vector3? position, Quaternion? rotation)
        {
            if (KatamariReroll.Host.FrameSpikeRecorder.Active is { } spikes) spikes.Instantiations++;
            switch (original)
            {
                case GameObject go:
                    return CloneHierarchy(go, parent, worldSpace, position, rotation);
                case Component component:
                    var clone = CloneHierarchy(component.gameObject, parent, worldSpace, position, rotation);
                    var index = component.gameObject.components.IndexOf(component);
                    return clone.components[index];
                default:
                    var copy = (Object)CreateInstance(original.GetType());
                    var map = new Dictionary<Object, Object>(ReferenceEqualityComparer.Instance) { [original] = copy };
                    CopyFields(original, copy, map);
                    copy.name = original.name + "(Clone)";
                    if (copy is ScriptableObject so) so.InvokeAwake();
                    return copy;
            }
        }

        static object CreateInstance(Type type) => Activator.CreateInstance(type, true);

        static GameObject CloneHierarchy(GameObject original, Transform parent, bool worldSpace, Vector3? position, Quaternion? rotation)
        {
            var map = new Dictionary<Object, Object>(ReferenceEqualityComparer.Instance);
            var root = CloneStructure(original, null, map);
            root.name = original.name + "(Clone)";
            foreach (var pair in map)
                if (pair.Key is Component source && pair.Value is Component target && source is not Transform)
                    CopyFields(source, target, map);

            var t = root.transform;
            if (position.HasValue)
            {
                t.localPosition = position.Value;
                t.localRotation = rotation ?? Quaternion.identity;
            }
            SceneManagement.SceneManager.AttachRoot(root, SceneManagement.SceneManager.GetActiveScene());
            if (parent != null)
            {
                if (position.HasValue || worldSpace)
                {
                    root.SetActiveSelfRaw(false);
                    t.SetParent(parent, true);
                    root.SetActiveSelfRaw(original.activeSelf);
                }
                else
                {
                    SceneManagement.SceneManager.DetachRoot(root);
                    t.SetParentRaw(parent);
                    SceneManagement.SceneManager.SetSceneRecursive(root, parent.gameObject.sceneRef);
                    if (t is RectTransform rootRect) rootRect.Relayout();
                }
            }
            if (root.activeInHierarchy) Lifecycle.Activated(root);
            return root;
        }

        static GameObject CloneStructure(GameObject source, Transform parent, Dictionary<Object, Object> map)
        {
            var clone = new GameObject(source.name, source.transform is RectTransform, false)
            {
                layer = source.layer,
                tag = source.tag,
                isStatic = source.isStatic,
            };
            clone.SetActiveSelfRaw(source.activeSelf);
            map[source] = clone;
            var sourceTransform = source.transform;
            var cloneTransform = clone.transform;
            map[sourceTransform] = cloneTransform;
            CopyFields(sourceTransform, cloneTransform, map);
            cloneTransform.localPosition = sourceTransform.localPosition;
            cloneTransform.localRotation = sourceTransform.localRotation;
            cloneTransform.localScale = sourceTransform.localScale;
            if (parent != null) cloneTransform.SetParentRaw(parent);
            // Local position writes during raw construction must not replace
            // the serialized RectTransform anchor offsets before parenting.
            if (sourceTransform is RectTransform sourceRect && cloneTransform is RectTransform cloneRect)
                cloneRect.anchoredPosition = sourceRect.anchoredPosition;

            foreach (var component in source.components)
            {
                if (component is Transform || component.destroyed) continue;
                var copy = (Component)CreateInstance(component.GetType());
                clone.AttachComponent(copy);
                if (component is Behaviour b) ((Behaviour)copy).SetEnabledRaw(b.enabled);
                map[component] = copy;
            }
            foreach (var child in sourceTransform.children)
                CloneStructure(child.gameObject, cloneTransform, map);
            return clone;
        }

        public static void CopyFields(object source, object target, Dictionary<Object, Object> map)
        {
            foreach (var f in SerializedLayout.For(source.GetType()).fields)
                f.SetValue(target, CopyValue(f.GetValue(source), f.FieldType, map));
        }

        static object CopyValue(object value, Type declared, Dictionary<Object, Object> map)
        {
            switch (value)
            {
                case null:
                    // Unity never leaves an inline serializable class null.
                    if (!declared.IsValueType && !declared.IsArray && declared != typeof(string) &&
                        !typeof(Object).IsAssignableFrom(declared) && !declared.IsGenericType && !declared.IsAbstract)
                        return CreateInstance(declared);
                    return null;
                case Object o:
                    return map.TryGetValue(o, out var remapped) ? remapped : o;
                case string:
                    return value;
                case Array array:
                {
                    var element = declared.GetElementType();
                    if (array is Object[] references && array.GetType() == declared)
                    {
                        // Asset references are shared. Only references into the cloned
                        // hierarchy need remapping (notably skinned-mesh bone arrays).
                        var remappedReferences = (Object[])references.Clone();
                        for (int i = 0; i < references.Length; i++)
                            if (references[i] is { } original && map.TryGetValue(original, out var target))
                                remappedReferences[i] = target;
                        return remappedReferences;
                    }
                    if (element == typeof(string) || element.IsValueType && IsPlainStruct(element))
                        return array.Clone();
                    var copy = Array.CreateInstance(element, array.Length);
                    for (var i = 0; i < array.Length; i++) copy.SetValue(CopyValue(array.GetValue(i), element, map), i);
                    return copy;
                }
                case IList list when declared.IsGenericType:
                {
                    var element = declared.GetGenericArguments()[0];
                    var copy = (IList)CreateInstance(declared);
                    foreach (var item in list) copy.Add(CopyValue(item, element, map));
                    return copy;
                }
            }
            var type = value.GetType();
            if (type.IsPrimitive || type.IsEnum) return value;
            if (type.IsValueType && IsPlainStruct(type)) return value;
            var instance = CreateInstance(type);
            CopyFields(value, instance, map);
            return instance;
        }

        // Structs without reference fields copy by value.
        static readonly Dictionary<Type, bool> plainStructs = new();

        static bool IsPlainStruct(Type type)
        {
            if (!plainStructs.TryGetValue(type, out var plain))
            {
                plain = !ContainsReferences(type);
                plainStructs[type] = plain;
            }
            return plain;
        }

        static bool ContainsReferences(Type type)
        {
            foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!f.FieldType.IsValueType) return true;
                if (!f.FieldType.IsPrimitive && !f.FieldType.IsEnum && ContainsReferences(f.FieldType)) return true;
            }
            return false;
        }
    }
}
