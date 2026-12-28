// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public static class Time
    {
        public static float deltaTime => PlayerLoop.inFixedStep ? fixedDeltaTime : PlayerLoop.deltaTime;
        public static float unscaledDeltaTime => PlayerLoop.inFixedStep ? fixedUnscaledDeltaTime : PlayerLoop.unscaledDeltaTime;
        public static float smoothDeltaTime => PlayerLoop.smoothDeltaTime;
        public static float time => (float)PlayerLoop.Now;
        public static float unscaledTime => (float)PlayerLoop.unscaledTime;
        public static float fixedTime => (float)PlayerLoop.fixedTime;
        public static float fixedUnscaledDeltaTime => timeScale > 0f ? fixedDeltaTime / timeScale : fixedDeltaTime;
        public static float timeSinceLevelLoad => (float)(PlayerLoop.time - PlayerLoop.levelLoadTime);
        public static float realtimeSinceStartup => (float)PlayerLoop.Clock.Elapsed.TotalSeconds;
        public static int frameCount => PlayerLoop.frameCount;
        public static bool inFixedTimeStep => PlayerLoop.inFixedStep;
        public static float timeScale { get; set; } = 1f;
        public static float fixedDeltaTime { get; set; } = 0.02f;
        public static float maximumDeltaTime { get; set; } = 1f / 3f;
        public static float captureFramerate { get; set; }
    }

    /// Unity's frame order, driven once per Godot process frame:
    /// Start (pending) → FixedUpdate steps → Update → coroutines/Invoke →
    /// LateUpdate → delayed destroys → end-of-frame coroutines.
    public static class PlayerLoop
    {
        internal static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        internal static float deltaTime, unscaledDeltaTime, smoothDeltaTime = 1f / 60f;
        /// Double, as Unity's: a float that grows by a frame at a time runs fast or slow after some hours, and
        /// stands still after some days. Scripts read them rounded (Time).
        internal static double time, unscaledTime, fixedTime, levelLoadTime;
        /// Time.time before it is rounded: what timed waits go by.
        internal static double Now => inFixedStep ? fixedTime : time;
        internal static int frameCount;
        internal static bool inFixedStep;
        static float fixedAccumulator;

        static readonly Phase update = new(m => m.Update, "Update");
        static readonly Phase lateUpdate = new(m => m.LateUpdate, "LateUpdate");
        static readonly Phase fixedUpdate = new(m => m.FixedUpdate, "FixedUpdate");
        static readonly List<MonoBehaviour> pendingStart = new();
        static readonly List<(Object target, double at)> delayedDestroys = new();
        static readonly List<Object> destroyQueue = new();
        static readonly List<Func<bool>> tickers = new();

        /// Per-frame callbacks (UI tweens) run with coroutines; return false
        /// to stop ticking.
        internal static void AddTicker(Func<bool> ticker) => tickers.Add(ticker);

        static void RunTickers()
        {
            for (var i = tickers.Count - 1; i >= 0; i--)
            {
                bool keep;
                try
                {
                    keep = tickers[i]();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    keep = false;
                }
                if (!keep) tickers.RemoveAt(i);
            }
        }

        /// Script execution order per type (MonoManager table, then attribute).
        static readonly Dictionary<string, int> executionOrderTable = new();
        static readonly Dictionary<Type, int> executionOrderByType = new();

        public static void SetExecutionOrder(IDictionary<string, int> orderByFullTypeName)
        {
            executionOrderTable.Clear();
            executionOrderByType.Clear();
            foreach (var pair in orderByFullTypeName) executionOrderTable[pair.Key] = pair.Value;
        }

        internal static int ExecutionOrder(Type type)
        {
            if (executionOrderByType.TryGetValue(type, out var order)) return order;
            if (!executionOrderTable.TryGetValue(type.FullName ?? type.Name, out order))
                order = ((DefaultExecutionOrder)Attribute.GetCustomAttribute(type, typeof(DefaultExecutionOrder), true))?.order ?? 0;
            executionOrderByType.Add(type, order);
            return order;
        }

        static int nextEnableSequence;

        internal static void Register(MonoBehaviour b, BehaviourState s)
        {
            if (s.registered) return;
            s.registered = true;
            s.enableSequence = nextEnableSequence++;
            if (!s.started) pendingStart.Add(b);
            if (s.messages.HasUpdate) update.Add(b, s);
            if (s.messages.HasLateUpdate) lateUpdate.Add(b, s);
            if (s.messages.HasFixedUpdate) fixedUpdate.Add(b, s);
        }

        internal static void Unregister(MonoBehaviour b, BehaviourState s)
        {
            if (!s.registered) return;
            s.registered = false;
            if (s.messages.HasUpdate) update.Remove(b);
            if (s.messages.HasLateUpdate) lateUpdate.Remove(b);
            if (s.messages.HasFixedUpdate) fixedUpdate.Remove(b);
        }

        internal static void ScheduleDestroy(Object target, float delay)
        {
            if (delay > 0f) delayedDestroys.Add((target, time + delay));
            else if (!destroyQueue.Contains(target)) destroyQueue.Add(target);
        }

        internal static void MarkLevelLoaded() => levelLoadTime = time;

        /// Advance one rendered frame by `realDelta` seconds.
        public static Action BeforeLateUpdate;
        /// Runs before a batch of Start calls. Unity keeps RectTransform layout
        /// current, so scripts reading world positions in Start see laid-out canvases.
        public static Action BeforeStarts;

        public static void Frame(float realDelta)
        {
            frameCount++;
            // Unity: a capture frame rate steps game time by exactly 1/rate per frame, regardless of real time.
            if (Time.captureFramerate > 0) realDelta = 1f / Time.captureFramerate;
            unscaledDeltaTime = Math.Min(realDelta, Time.maximumDeltaTime);
            deltaTime = unscaledDeltaTime * Time.timeScale;
            smoothDeltaTime += (deltaTime - smoothDeltaTime) * 0.2f;
            unscaledTime += unscaledDeltaTime;
            var targetTime = time + deltaTime;

            bool profile = FrameProfile.Enabled;
            long mark = profile ? FrameProfile.Now : 0;
            SceneManagement.SceneManager.ProcessPending();
            if (profile) { FrameProfile.Section("scenes", mark); mark = FrameProfile.Now; }
            RunStarts();
            if (profile) { FrameProfile.Section("starts", mark); mark = FrameProfile.Now; }

            fixedAccumulator += deltaTime;
            while (fixedAccumulator >= Time.fixedDeltaTime && Time.fixedDeltaTime > 0f)
            {
                fixedAccumulator -= Time.fixedDeltaTime;
                fixedTime += Time.fixedDeltaTime;
                inFixedStep = true;
                fixedUpdate.Run();
                Physics.SyncAfterFixedStep();
                Physics2D.FixedStep();
                Coroutines.Resume(Coroutines.Wait.FixedUpdate);
                inFixedStep = false;
            }
            if (profile) { FrameProfile.Section("fixed", mark); mark = FrameProfile.Now; }

            time = targetTime;
            update.Run();
            if (profile) { FrameProfile.Section("update", mark); mark = FrameProfile.Now; }
            Coroutines.Resume(Coroutines.Wait.Update);
            Invokes.Run();
            RunTickers();
            RunStarts();
            if (profile) { FrameProfile.Section("coroutines", mark); mark = FrameProfile.Now; }
            BeforeLateUpdate?.Invoke();
            if (profile) { FrameProfile.Section("animator", mark); mark = FrameProfile.Now; }
            lateUpdate.Run();
            if (profile) { FrameProfile.Section("lateUpdate", mark); mark = FrameProfile.Now; }
            RunDestroys();
            if (profile) FrameProfile.Section("destroys", mark);
        }

        /// Called after rendering is submitted for the frame.
        public static void EndOfFrame()
        {
            Coroutines.Resume(Coroutines.Wait.EndOfFrame);
            RunDestroys();
        }

        static void RunStarts()
        {
            while (pendingStart.Count > 0)
            {
                BeforeStarts?.Invoke();
                var batch = pendingStart.ToArray();
                pendingStart.Clear();
                Array.Sort(batch, CompareOrder);
                foreach (var b in batch)
                {
                    if (b.destroyed) continue;
                    var s = Lifecycle.State(b);
                    if (s.started || !b.isActiveAndEnabled) continue;
                    s.started = true;
                    long mark = FrameProfile.Enabled ? FrameProfile.Now : 0;
                    if (s.messages.Start != null) Lifecycle.Safe(s.messages.Start, b);
                    else if (s.messages.StartCoroutine != null)
                    {
                        try
                        {
                            Coroutines.Start(b, s.messages.StartCoroutine(b), "Start");
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    }
                    if (mark != 0) FrameProfile.Script(b.GetType(), "Start", mark);
                }
            }
        }

        static void RunDestroys()
        {
            for (var i = delayedDestroys.Count - 1; i >= 0; i--)
            {
                if (delayedDestroys[i].at <= time)
                {
                    destroyQueue.Add(delayedDestroys[i].target);
                    delayedDestroys.RemoveAt(i);
                }
            }
            while (destroyQueue.Count > 0)
            {
                var batch = destroyQueue.ToArray();
                destroyQueue.Clear();
                foreach (var target in batch)
                    if (target) target.DestroyNow();
            }
        }

        internal static int CompareOrder(MonoBehaviour a, MonoBehaviour b)
        {
            var stateA = Lifecycle.State(a);
            var stateB = Lifecycle.State(b);
            if (stateA.order != stateB.order) return stateA.order.CompareTo(stateB.order);
            return stateA.sequence.CompareTo(stateB.sequence);
        }

        static int CompareUpdateOrder(MonoBehaviour a, MonoBehaviour b)
        {
            var stateA = Lifecycle.State(a);
            var stateB = Lifecycle.State(b);
            if (stateA.order != stateB.order) return stateA.order.CompareTo(stateB.order);
            return stateA.enableSequence.CompareTo(stateB.enableSequence);
        }

        /// One callback list kept in execution order. Iteration works on a
        /// snapshot rebuilt only after membership changes.
        sealed class Phase
        {
            readonly Func<MessageCache, Action<object>> select;
            static readonly Comparer<MonoBehaviour> comparer = Comparer<MonoBehaviour>.Create(CompareUpdateOrder);
            readonly List<MonoBehaviour> members = new();
            MonoBehaviour[] snapshot = Array.Empty<MonoBehaviour>();
            bool dirty;

            readonly string name;
            public Phase(Func<MessageCache, Action<object>> select, string name) { this.select = select; this.name = name; }

            public void Add(MonoBehaviour b, BehaviourState s)
            {
                var index = members.BinarySearch(b, comparer);
                members.Insert(index < 0 ? ~index : index, b);
                dirty = true;
            }

            public void Remove(MonoBehaviour b)
            {
                var index = members.BinarySearch(b, comparer);
                if (index < 0) return;
                members.RemoveAt(index);
                dirty = true;
            }

            public void Run()
            {
                if (dirty)
                {
                    snapshot = members.ToArray();
                    dirty = false;
                }
                foreach (var b in snapshot)
                {
                    if (b.destroyed) continue;
                    var s = b.lifecycle;
                    if (!s.registered || !s.started) continue;
                    var callback = select(s.messages);
                    long start = FrameProfile.Enabled ? FrameProfile.Now : 0;
                    try
                    {
                        callback(b);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                    if (start != 0) FrameProfile.Script(b.GetType(), name, start);
                }
            }
        }
    }
}
