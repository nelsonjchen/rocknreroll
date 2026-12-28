// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;

namespace UnityEngine
{
    public partial class Component : Object
    {
        [NonSerialized] GameObject owner;

        internal virtual void Attach(GameObject gameObject) => owner = gameObject;

        public GameObject gameObject => owner;
        public Transform transform => owner?.transform;

        public override string name
        {
            get => owner?.name ?? base.name;
            set { if (owner != null) owner.name = value; else base.name = value; }
        }

        public string tag
        {
            get => owner.tag;
            set => owner.tag = value;
        }

        public bool CompareTag(string tag) => owner.CompareTag(tag);

        public T GetComponent<T>() => owner.GetComponent<T>();
        public Component GetComponent(Type type) => owner.GetComponent(type);
        public Component GetComponent(string type) => owner.GetComponent(type);
        public bool TryGetComponent<T>(out T component) => owner.TryGetComponent(out component);
        public T[] GetComponents<T>() => owner.GetComponents<T>();
        public void GetComponents<T>(List<T> results) => owner.GetComponents(results);
        public Component[] GetComponents(Type type) => owner.GetComponents(type);
        public T GetComponentInChildren<T>() => owner.GetComponentInChildren<T>();
        public T GetComponentInChildren<T>(bool includeInactive) => owner.GetComponentInChildren<T>(includeInactive);
        public Component GetComponentInChildren(Type type) => owner.GetComponentInChildren(type);
        public Component GetComponentInChildren(Type type, bool includeInactive) => owner.GetComponentInChildren(type, includeInactive);
        public T[] GetComponentsInChildren<T>() => owner.GetComponentsInChildren<T>();
        public T[] GetComponentsInChildren<T>(bool includeInactive) => owner.GetComponentsInChildren<T>(includeInactive);
        public void GetComponentsInChildren<T>(List<T> results) => owner.GetComponentsInChildren(results);
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> results) => owner.GetComponentsInChildren(includeInactive, results);
        public Component[] GetComponentsInChildren(Type type, bool includeInactive = false) => owner.GetComponentsInChildren(type, includeInactive);
        public T GetComponentInParent<T>() => owner.GetComponentInParent<T>();
        public Component GetComponentInParent(Type type) => owner.GetComponentInParent(type);
        public T[] GetComponentsInParent<T>(bool includeInactive = false) => owner.GetComponentsInParent<T>(includeInactive);

        public void SendMessage(string methodName) => owner.SendMessage(methodName);
        public void SendMessage(string methodName, object value) => owner.SendMessage(methodName, value);
        public void SendMessage(string methodName, object value, SendMessageOptions options) => owner.SendMessage(methodName, value, options);
        public void SendMessage(string methodName, SendMessageOptions options) => owner.SendMessage(methodName, options);
        public void BroadcastMessage(string methodName) => owner.BroadcastMessage(methodName);
        public void BroadcastMessage(string methodName, object parameter) => owner.BroadcastMessage(methodName, parameter);
        public void BroadcastMessage(string methodName, object parameter, SendMessageOptions options) => owner.BroadcastMessage(methodName, parameter, options);
        public void SendMessageUpwards(string methodName, object value = null, SendMessageOptions options = SendMessageOptions.RequireReceiver) =>
            owner.SendMessageUpwards(methodName, value, options);

        internal override void DestroyNow()
        {
            if (destroyed) return;
            if (this is Transform)
            {
                Debug.LogError("Destroying the transform component is not allowed.");
                return;
            }
            Lifecycle.DestroyComponent(this);
        }
    }

    public class Behaviour : Component
    {
        bool enabled_ = true;

        public bool enabled
        {
            get => enabled_;
            set
            {
                if (enabled_ == value) return;
                enabled_ = value;
                if (!destroyed && gameObject != null && gameObject.activeInHierarchy) Lifecycle.EnabledChanged(this, value);
            }
        }

        internal void SetEnabledRaw(bool value) => enabled_ = value;

        public bool isActiveAndEnabled => enabled_ && !destroyed && gameObject != null && gameObject.activeInHierarchy;
    }

    public class MonoBehaviour : Behaviour
    {
        [NonSerialized] internal BehaviourState lifecycle;

        public bool useGUILayout { get; set; } = true;

        public static void print(object message) => Debug.Log(message);

        public Coroutine StartCoroutine(IEnumerator routine)
        {
            if (routine == null) throw new NullReferenceException("routine is null");
            // Unity allows coroutines on disabled behaviours; only an inactive
            // GameObject refuses them.
            if (gameObject == null || !gameObject.activeInHierarchy)
            {
                Debug.LogError($"Coroutine couldn't be started because the game object '{name}' is inactive!");
                return null;
            }
            return Coroutines.Start(this, routine, null);
        }

        public Coroutine StartCoroutine(string methodName) => StartCoroutine(methodName, null);

        public Coroutine StartCoroutine(string methodName, object value)
        {
            var m = MessageCache.For(GetType()).Named(methodName);
            if (m == null || m.ReturnType != typeof(IEnumerator))
            {
                Debug.LogError($"Coroutine '{methodName}' couldn't be started!");
                return null;
            }
            if (!(gameObject != null && gameObject.activeInHierarchy))
            {
                Debug.LogError($"Coroutine couldn't be started because the game object '{name}' is inactive!");
                return null;
            }
            return Coroutines.Start(this, (IEnumerator)MessageCache.InvokeNamed(m, this, value), methodName);
        }

        [Obsolete] public Coroutine StartCoroutine_Auto(IEnumerator routine) => StartCoroutine(routine);

        public void StopCoroutine(IEnumerator routine) => Coroutines.Stop(this, routine);
        public void StopCoroutine(Coroutine routine) => Coroutines.Stop(this, routine);
        public void StopCoroutine(string methodName) => Coroutines.Stop(this, methodName);
        public void StopAllCoroutines() => Coroutines.StopAll(this);

        public void Invoke(string methodName, float time) => Invokes.Schedule(this, methodName, time, -1f);
        public void InvokeRepeating(string methodName, float time, float repeatRate) => Invokes.Schedule(this, methodName, time, repeatRate);
        public void CancelInvoke() => Invokes.Cancel(this, null);
        public void CancelInvoke(string methodName) => Invokes.Cancel(this, methodName);
        public bool IsInvoking() => Invokes.IsInvoking(this, null);
        public bool IsInvoking(string methodName) => Invokes.IsInvoking(this, methodName);
    }
}
