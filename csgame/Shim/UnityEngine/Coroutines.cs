// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine
{
    public class YieldInstruction { }

    public sealed class WaitForSeconds : YieldInstruction
    {
        internal readonly float seconds;
        public WaitForSeconds(float seconds) { this.seconds = seconds; }
    }

    public sealed class WaitForEndOfFrame : YieldInstruction { }

    public sealed class WaitForFixedUpdate : YieldInstruction { }

    public abstract class CustomYieldInstruction : IEnumerator
    {
        public abstract bool keepWaiting { get; }
        public object Current => null;
        public bool MoveNext() => keepWaiting;
        public virtual void Reset() { }
    }

    public sealed class WaitForSecondsRealtime : CustomYieldInstruction
    {
        float waitUntil;

        public WaitForSecondsRealtime(float time)
        {
            waitTime = time;
            waitUntil = Time.realtimeSinceStartup + time;
        }

        public float waitTime { get; set; }

        public override bool keepWaiting => Time.realtimeSinceStartup < waitUntil;

        public override void Reset() => waitUntil = Time.realtimeSinceStartup + waitTime;
    }

    public sealed class WaitUntil : CustomYieldInstruction
    {
        readonly Func<bool> predicate;
        public WaitUntil(Func<bool> predicate) { this.predicate = predicate; }
        public override bool keepWaiting => !predicate();
    }

    public sealed class WaitWhile : CustomYieldInstruction
    {
        readonly Func<bool> predicate;
        public WaitWhile(Func<bool> predicate) { this.predicate = predicate; }
        public override bool keepWaiting => predicate();
    }

    public sealed class Coroutine : YieldInstruction
    {
        internal MonoBehaviour owner;
        internal string methodName;
        internal IEnumerator root;
        internal readonly Stack<IEnumerator> stack = new();
        internal Coroutines.Wait wait;
        internal double resumeAt;
        internal object awaited;
        internal int lastStepFrame = -1;
        internal bool done;

        internal Coroutine() { }
    }

    /// Coroutine scheduler. A coroutine runs synchronously to its first yield
    /// when started, then resumes in the phase its yield selects. Nested
    /// enumerators run in place; awaited coroutines and async operations are
    /// polled each frame. A coroutine resumes at most once per frame per phase.
    internal static class Coroutines
    {
        public enum Wait { Update, FixedUpdate, EndOfFrame }

        static readonly List<Coroutine> running = new();

        public static Coroutine Start(MonoBehaviour owner, IEnumerator routine, string methodName)
        {
            var c = new Coroutine { owner = owner, methodName = methodName, root = routine };
            c.stack.Push(routine);
            running.Add(c);
            Step(c);
            return c;
        }

        static void Step(Coroutine c)
        {
            c.lastStepFrame = Time.frameCount;
            c.awaited = null;
            c.wait = Wait.Update;
            c.resumeAt = 0;
            while (!c.done)
            {
                var top = c.stack.Peek();
                bool advanced;
                try
                {
                    advanced = top.MoveNext();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    Complete(c);
                    return;
                }
                // MoveNext can deactivate/destroy its owner or stop itself.
                // Finish has already cleared the stack in that case.
                if (c.done) return;
                if (!advanced)
                {
                    c.stack.Pop();
                    if (c.stack.Count == 0)
                    {
                        Complete(c);
                        return;
                    }
                    continue;
                }
                switch (top.Current)
                {
                    case null:
                        return;
                    case WaitForSeconds seconds:
                        c.resumeAt = PlayerLoop.Now + seconds.seconds;
                        return;
                    case WaitForFixedUpdate:
                        c.wait = Wait.FixedUpdate;
                        return;
                    case WaitForEndOfFrame:
                        c.wait = Wait.EndOfFrame;
                        return;
                    case Coroutine other:
                        if (!other.done) c.awaited = other;
                        else continue;
                        return;
                    case AsyncOperation operation:
                        if (!operation.isDone) c.awaited = operation;
                        else continue;
                        return;
                    case IEnumerator nested:
                        c.stack.Push(nested);
                        continue;
                    default:
                        return;
                }
            }
        }

        static void Finish(Coroutine c)
        {
            c.done = true;
            c.stack.Clear();
        }

        /// A coroutine that ran to its end continues every coroutine that yielded it
        /// right away, in the same frame and phase (Unity's ContinueCoroutine), instead
        /// of a frame later when the waiter is next polled. Stopped coroutines still
        /// release their waiters through polling.
        static void Complete(Coroutine c)
        {
            Finish(c);
            for (int i = 0; i < running.Count; i++)
            {
                var waiter = running[i];
                if (waiter.done || !ReferenceEquals(waiter.awaited, c)) continue;
                if (waiter.owner.destroyed) Finish(waiter);
                else Step(waiter);
            }
        }

        static bool Ready(Coroutine c, Wait phase)
        {
            if (c.wait != phase) return false;
            // Unity resumes a yielded wait in a later frame at the earliest, even
            // WaitForSeconds(0) or an already-elapsed wait.
            if (phase == Wait.Update && c.lastStepFrame >= Time.frameCount) return false;
            switch (c.awaited)
            {
                case Coroutine other: return other.done;
                case AsyncOperation operation: return operation.isDone;
            }
            if (c.resumeAt > 0) return PlayerLoop.Now >= c.resumeAt;
            return phase != Wait.Update || c.lastStepFrame < Time.frameCount;
        }

        public static void Resume(Wait phase)
        {
            if (running.Count == 0) return;
            using var snapshot = new PooledSnapshot<Coroutine>(running);
            foreach (var c in snapshot)
            {
                if (c.done) continue;
                if (c.owner.destroyed)
                {
                    Finish(c);
                    continue;
                }
                if (Ready(c, phase)) Step(c);
            }
            running.RemoveAll(c => c.done);
        }

        /// Unity resumes a coroutine awaiting a scene operation as the scene
        /// activates, before Start runs on the objects it loaded. Title3 relies
        /// on this to deactivate the menu canvas before UICommon starts.
        public static void ResumeAwaiting(AsyncOperation operation)
        {
            if (running.Count == 0) return;
            using var snapshot = new PooledSnapshot<Coroutine>(running);
            foreach (var c in snapshot)
            {
                if (c.done || !ReferenceEquals(c.awaited, operation)) continue;
                if (c.owner.destroyed) Finish(c);
                else Step(c);
            }
            running.RemoveAll(c => c.done);
        }

        public static void Stop(MonoBehaviour owner, IEnumerator routine)
        {
            foreach (var c in running)
                if (c.owner == owner && c.root == routine) Finish(c);
        }

        public static void Stop(MonoBehaviour owner, Coroutine routine)
        {
            if (routine != null && routine.owner == owner) Finish(routine);
        }

        public static void Stop(MonoBehaviour owner, string methodName)
        {
            foreach (var c in running)
                if (c.owner == owner && c.methodName == methodName) Finish(c);
        }

        public static void StopAll(MonoBehaviour owner)
        {
            foreach (var c in running)
                if (ReferenceEquals(c.owner, owner)) Finish(c);
        }
    }

    /// Invoke/InvokeRepeating timers in scaled time. They keep running while
    /// the behaviour is disabled and stop when it is destroyed.
    internal static class Invokes
    {
        sealed class Entry
        {
            public MonoBehaviour target;
            public string methodName;
            public MethodInfo method;
            public double at;
            public float repeat;
            public bool cancelled;
        }

        static readonly List<Entry> entries = new();

        public static void Schedule(MonoBehaviour target, string methodName, float delay, float repeat)
        {
            var method = MessageCache.For(target.GetType()).Named(methodName);
            if (method == null)
            {
                Debug.LogError($"Trying to Invoke method: {target.GetType().Name}.{methodName} couldn't be called.");
                return;
            }
            entries.Add(new Entry { target = target, methodName = methodName, method = method, at = PlayerLoop.Now + delay, repeat = repeat });
        }

        public static void Cancel(MonoBehaviour target, string methodName)
        {
            foreach (var e in entries)
                if (ReferenceEquals(e.target, target) && (methodName == null || e.methodName == methodName)) e.cancelled = true;
        }

        public static bool IsInvoking(MonoBehaviour target, string methodName)
        {
            foreach (var e in entries)
                if (!e.cancelled && ReferenceEquals(e.target, target) && (methodName == null || e.methodName == methodName)) return true;
            return false;
        }

        public static void Run()
        {
            if (entries.Count == 0) return;
            var now = PlayerLoop.Now;
            using var snapshot = new PooledSnapshot<Entry>(entries);
            foreach (var e in snapshot)
            {
                if (e.cancelled || e.at > now) continue;
                if (e.target.destroyed)
                {
                    e.cancelled = true;
                    continue;
                }
                if (e.repeat > 0f) e.at += e.repeat;
                else e.cancelled = true;
                try
                {
                    MessageCache.InvokeNamed(e.method, e.target, null);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex);
                }
            }
            entries.RemoveAll(e => e.cancelled);
        }
    }

    public class AsyncOperation : YieldInstruction
    {
        internal bool done;
        internal float progressValue;
        internal Action<AsyncOperation> onComplete;

        public bool isDone => done;
        public float progress => done ? 1f : progressValue;
        public int priority { get; set; }
        public bool allowSceneActivation { get; set; } = true;

        public event Action<AsyncOperation> completed
        {
            add
            {
                if (done) value(this);
                else onComplete += value;
            }
            remove => onComplete -= value;
        }

        internal void Complete()
        {
            if (done) return;
            done = true;
            progressValue = 1f;
            onComplete?.Invoke(this);
        }
    }
}
