// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine
{
    /// Unity "magic" methods, discovered once per type (any access level,
    /// inherited included) and bound as delegates so the player loop does no
    /// reflection per frame.
    internal sealed class MessageCache
    {
        const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static readonly Dictionary<Type, MessageCache> cache = new();

        public readonly Action<object> Awake, OnEnable, OnDisable, OnDestroy;
        public readonly Action<object> Update, LateUpdate, FixedUpdate, OnGUI;
        public readonly Action<object> OnApplicationQuit, OnTransformParentChanged, OnRectTransformDimensionsChange;
        public readonly Action<object> OnPreRender, OnPostRender, OnBecameVisible, OnBecameInvisible;
        public readonly Action<object> OnParticleSystemStopped;
        public readonly Action<object, bool> OnApplicationPause, OnApplicationFocus;
        public readonly Action<object, RenderTexture, RenderTexture> OnRenderImage;
        public readonly Action<object, Collider> OnTriggerEnter, OnTriggerStay, OnTriggerExit;
        public readonly Action<object, Collider2D> OnTriggerEnter2D, OnTriggerStay2D, OnTriggerExit2D;
        public readonly Action<object> Start;
        public readonly Func<object, IEnumerator> StartCoroutine;

        readonly Type type;
        readonly Dictionary<string, MethodInfo> named = new();

        MessageCache(Type type)
        {
            this.type = type;
            Awake = Bind("Awake");
            OnEnable = Bind("OnEnable");
            OnDisable = Bind("OnDisable");
            OnDestroy = Bind("OnDestroy");
            Update = Bind("Update");
            LateUpdate = Bind("LateUpdate");
            FixedUpdate = Bind("FixedUpdate");
            OnGUI = Bind("OnGUI");
            OnApplicationQuit = Bind("OnApplicationQuit");
            OnTransformParentChanged = Bind("OnTransformParentChanged");
            OnRectTransformDimensionsChange = Bind("OnRectTransformDimensionsChange");
            OnPreRender = Bind("OnPreRender");
            OnPostRender = Bind("OnPostRender");
            OnParticleSystemStopped = Bind("OnParticleSystemStopped");
            OnBecameVisible = Bind("OnBecameVisible");
            OnBecameInvisible = Bind("OnBecameInvisible");
            OnApplicationPause = BindBool("OnApplicationPause");
            OnApplicationFocus = BindBool("OnApplicationFocus");
            OnTriggerEnter = BindCollider("OnTriggerEnter");
            OnTriggerStay = BindCollider("OnTriggerStay");
            OnTriggerExit = BindCollider("OnTriggerExit");
            OnTriggerEnter2D = BindCollider2D("OnTriggerEnter2D");
            OnTriggerStay2D = BindCollider2D("OnTriggerStay2D");
            OnTriggerExit2D = BindCollider2D("OnTriggerExit2D");

            var renderImage = Find("OnRenderImage", typeof(RenderTexture), typeof(RenderTexture));
            if (renderImage != null) OnRenderImage = (o, a, b) => renderImage.Invoke(o, new object[] { a, b });

            var start = Find("Start");
            if (start != null)
            {
                if (start.ReturnType == typeof(IEnumerator)) StartCoroutine = o => (IEnumerator)start.Invoke(o, null);
                else Start = Wrap(start);
            }
        }

        public static MessageCache For(Type type)
        {
            if (!cache.TryGetValue(type, out var messages)) cache[type] = messages = new MessageCache(type);
            return messages;
        }

        public bool HasUpdate => Update != null;
        public bool HasLateUpdate => LateUpdate != null;
        public bool HasFixedUpdate => FixedUpdate != null;

        MethodInfo Find(string methodName, params Type[] parameters)
        {
            for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType)
            {
                var m = t.GetMethod(methodName, InstanceAny | BindingFlags.DeclaredOnly, null, parameters, null);
                if (m != null) return m;
            }
            return null;
        }

        Action<object> Bind(string methodName)
        {
            var m = Find(methodName);
            return m != null && m.ReturnType == typeof(void) ? Wrap(m) : null;
        }

        Action<object, bool> BindBool(string methodName)
        {
            var m = Find(methodName, typeof(bool));
            if (m == null) return null;
            return (o, value) => m.Invoke(o, new object[] { value });
        }

        static Action<object> Wrap(MethodInfo m)
        {
            var wrap = typeof(MessageCache).GetMethod(nameof(WrapTyped), BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(m.DeclaringType);
            return (Action<object>)wrap.Invoke(null, new object[] { m });
        }

        Action<object, Collider> BindCollider(string methodName)
        {
            var method = Find(methodName, typeof(Collider));
            if (method == null || method.ReturnType != typeof(void)) return null;
            var wrapper = typeof(MessageCache).GetMethod(nameof(WrapCollider), BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(method.DeclaringType);
            return (Action<object, Collider>)wrapper.Invoke(null, new object[] { method });
        }

        Action<object, Collider2D> BindCollider2D(string methodName)
        {
            var method = Find(methodName, typeof(Collider2D));
            if (method == null || method.ReturnType != typeof(void)) return null;
            var wrapper = typeof(MessageCache).GetMethod(nameof(WrapCollider2D), BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(method.DeclaringType);
            return (Action<object, Collider2D>)wrapper.Invoke(null, new object[] { method });
        }

        static Action<object, Collider2D> WrapCollider2D<T>(MethodInfo method)
        {
            var callback = (Action<T, Collider2D>)method.CreateDelegate(typeof(Action<T, Collider2D>));
            return (target, collider) => callback((T)target, collider);
        }

        static Action<object, Collider> WrapCollider<T>(MethodInfo method)
        {
            var callback = (Action<T, Collider>)method.CreateDelegate(typeof(Action<T, Collider>));
            return (target, collider) => callback((T)target, collider);
        }

        static Action<object> WrapTyped<T>(MethodInfo m)
        {
            if (m.ReturnType != typeof(void)) return o => m.Invoke(o, null);
            var typed = (Action<T>)m.CreateDelegate(typeof(Action<T>));
            return o => typed((T)o);
        }

        /// A by-name method taking zero arguments or one, for SendMessage,
        /// Invoke and StartCoroutine(string).
        public MethodInfo Named(string methodName)
        {
            if (named.TryGetValue(methodName, out var m)) return m;
            for (var t = type; t != null && m == null; t = t.BaseType)
            {
                foreach (var candidate in t.GetMethods(InstanceAny | BindingFlags.DeclaredOnly))
                {
                    if (candidate.Name == methodName && candidate.GetParameters().Length <= 1)
                    {
                        m = candidate;
                        break;
                    }
                }
            }
            named[methodName] = m;
            return m;
        }

        public static object InvokeNamed(MethodInfo m, object target, object value)
        {
            var parameters = m.GetParameters();
            return m.Invoke(target, parameters.Length == 0 ? null : new[] { value });
        }
    }
}
