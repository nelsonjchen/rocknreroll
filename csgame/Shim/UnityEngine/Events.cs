// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine.Events
{
    public delegate void UnityAction();
    public delegate void UnityAction<T0>(T0 arg0);
    public delegate void UnityAction<T0, T1>(T0 arg0, T1 arg1);
    public delegate void UnityAction<T0, T1, T2>(T0 arg0, T1 arg1, T2 arg2);
    public delegate void UnityAction<T0, T1, T2, T3>(T0 arg0, T1 arg1, T2 arg2, T3 arg3);

    public enum PersistentListenerMode { EventDefined, Void, Object, Int, Float, String, Bool }
    public enum UnityEventCallState { Off, EditorAndRuntime, RuntimeOnly }

    [Serializable]
    public class ArgumentCache
    {
        public Object m_ObjectArgument;
        public string m_ObjectArgumentAssemblyTypeName;
        public int m_IntArgument;
        public float m_FloatArgument;
        public string m_StringArgument;
        public bool m_BoolArgument;
    }

    /// An inspector-wired listener, read from the scene data.
    [Serializable]
    public class PersistentCall
    {
        public Object m_Target;
        public string m_MethodName;
        public PersistentListenerMode m_Mode;
        public ArgumentCache m_Arguments = new();
        public UnityEventCallState m_CallState = UnityEventCallState.RuntimeOnly;

        [NonSerialized] MethodInfo method;
        [NonSerialized] bool resolved;

        internal void Invoke(object[] eventArgs)
        {
            if (m_CallState == UnityEventCallState.Off || !m_Target || string.IsNullOrEmpty(m_MethodName)) return;
            if (!resolved)
            {
                resolved = true;
                method = Resolve();
            }
            if (method == null) return;
            object[] args = m_Mode switch
            {
                PersistentListenerMode.Void => null,
                PersistentListenerMode.Object => new object[] { m_Arguments.m_ObjectArgument },
                PersistentListenerMode.Int => new object[] { m_Arguments.m_IntArgument },
                PersistentListenerMode.Float => new object[] { m_Arguments.m_FloatArgument },
                PersistentListenerMode.String => new object[] { m_Arguments.m_StringArgument },
                PersistentListenerMode.Bool => new object[] { m_Arguments.m_BoolArgument },
                _ => eventArgs,
            };
            try
            {
                method.Invoke(m_Target, args);
            }
            catch (TargetInvocationException e)
            {
                Debug.LogException(e.InnerException ?? e);
            }
        }

        MethodInfo Resolve()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var expected = m_Mode switch
            {
                PersistentListenerMode.Void => 0,
                PersistentListenerMode.EventDefined => -1,
                _ => 1,
            };
            for (var t = m_Target.GetType(); t != null; t = t.BaseType)
            {
                foreach (var m in t.GetMethods(flags | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != m_MethodName) continue;
                    var count = m.GetParameters().Length;
                    if (expected < 0 || count == expected) return m;
                }
                foreach (var p in t.GetProperties(flags | BindingFlags.DeclaredOnly))
                    if ("set_" + p.Name == m_MethodName && p.SetMethod != null) return p.SetMethod;
            }
            return null;
        }
    }

    [Serializable]
    public class PersistentCallGroup
    {
        public List<PersistentCall> m_Calls = new();
    }

    [Serializable]
    public abstract class UnityEventBase : ISerializationCallbackReceiver
    {
        [SerializeField] PersistentCallGroup m_PersistentCalls = new();

        public int GetPersistentEventCount() => m_PersistentCalls.m_Calls.Count;
        public Object GetPersistentTarget(int index) => m_PersistentCalls.m_Calls[index].m_Target;
        public string GetPersistentMethodName(int index) => m_PersistentCalls.m_Calls[index].m_MethodName;

        public void SetPersistentListenerState(int index, UnityEventCallState state) => m_PersistentCalls.m_Calls[index].m_CallState = state;

        protected void InvokePersistent(object[] args)
        {
            foreach (var call in m_PersistentCalls.m_Calls.ToArray()) call.Invoke(args);
        }

        public abstract void RemoveAllListeners();

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }
        void ISerializationCallbackReceiver.OnAfterDeserialize() { }
    }

    [Serializable]
    public class UnityEvent : UnityEventBase
    {
        [NonSerialized] readonly List<UnityAction> listeners = new();

        public void AddListener(UnityAction call) => listeners.Add(call);
        public void RemoveListener(UnityAction call) => listeners.Remove(call);
        public override void RemoveAllListeners() => listeners.Clear();

        public void Invoke()
        {
            InvokePersistent(null);
            foreach (var l in listeners.ToArray()) l();
        }
    }

    [Serializable]
    public abstract class UnityEvent<T0> : UnityEventBase
    {
        [NonSerialized] readonly List<UnityAction<T0>> listeners = new();

        public void AddListener(UnityAction<T0> call) => listeners.Add(call);
        public void RemoveListener(UnityAction<T0> call) => listeners.Remove(call);
        public override void RemoveAllListeners() => listeners.Clear();

        public void Invoke(T0 arg0)
        {
            InvokePersistent(new object[] { arg0 });
            foreach (var l in listeners.ToArray()) l(arg0);
        }
    }

    [Serializable]
    public abstract class UnityEvent<T0, T1> : UnityEventBase
    {
        [NonSerialized] readonly List<UnityAction<T0, T1>> listeners = new();

        public void AddListener(UnityAction<T0, T1> call) => listeners.Add(call);
        public void RemoveListener(UnityAction<T0, T1> call) => listeners.Remove(call);
        public override void RemoveAllListeners() => listeners.Clear();

        public void Invoke(T0 arg0, T1 arg1)
        {
            InvokePersistent(new object[] { arg0, arg1 });
            foreach (var l in listeners.ToArray()) l(arg0, arg1);
        }
    }

    [Serializable]
    public abstract class UnityEvent<T0, T1, T2> : UnityEventBase
    {
        [NonSerialized] readonly List<UnityAction<T0, T1, T2>> listeners = new();

        public void AddListener(UnityAction<T0, T1, T2> call) => listeners.Add(call);
        public void RemoveListener(UnityAction<T0, T1, T2> call) => listeners.Remove(call);
        public override void RemoveAllListeners() => listeners.Clear();

        public void Invoke(T0 arg0, T1 arg1, T2 arg2)
        {
            InvokePersistent(new object[] { arg0, arg1, arg2 });
            foreach (var l in listeners.ToArray()) l(arg0, arg1, arg2);
        }
    }
}
