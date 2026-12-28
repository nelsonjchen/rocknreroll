// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using KatamariReroll.Data;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Generic-transform clip playback from Unity's serialized runtime curves.
/// Base-layer conditions and crossfades are supported; further layers play
/// their default state (NativeAnimator.Layers.cs). Nested machines, blend
/// trees, transition interruption and humanoid retargeting remain open.
public sealed partial class NativeAnimator : U.IAnimatorBackend
{
    sealed class State
    {
        public U.RuntimeAnimatorController Controller;
        public StateData[] States;
        public TransitionData[] AnyState;
        public int Index;
        public float Time, NextTime, BlendTime, BlendDuration;
        public int Next = -1;
        public Dictionary<int, U.AnimatorControllerParameterType> ParameterTypes = new();
        /// The controller's default parameter values by id, read once at bind
        /// so a disable restores them without parsing the controller again.
        public (int Id, U.AnimatorControllerParameterType Type, float Float, int Int, bool Bool)[] ParameterDefaults;
        public Action RestoreDestinationDefaults;
        public Dictionary<int, Pose> Defaults = new();
        public Dictionary<int, U.Transform> Paths = new();
        // A bound transform moved away from the parent it had when bound
        // (REROLL's title katamari picks up the animated NAMCO (R) with
        // SetParent) keeps its new place: its Transform curves are no longer
        // written. Parents are checked only when some SetParent has run.
        public Dictionary<int, U.Transform> BindParents = new();
        public HashSet<int> Detached;
        public int ParentVersion = -1;
        public int LastTickFrame = -1, DefaultIndex;
        public Dictionary<(int Hash, int Layer), U.StateMachineBehaviour[]> Behaviours = new();
        public U.StateMachineBehaviour[] BehaviourInstances = Array.Empty<U.StateMachineBehaviour>();
        public bool CurrentEntered, NextEntered;
        public bool EventEntry=true,NextEventEntry;
        public int Revision;
        public List<(int Index, float Time)> PendingExits = new();
        public StateData[] Layers;
        public float[] LayerTimes;
    }
    readonly Dictionary<U.Animator, State> states = new();
    readonly ConditionalWeakTable<U.Animator, State> preparedStates = new();

    // Reserve the binding tables while this hierarchy is detached. Awake can
    // still change paths, controllers and defaults before the first sample.
    internal void PrepareBinding(U.Animator animator)
    {
        int count = TransformCount(animator.transform);
        var state = new State();
        state.Paths.EnsureCapacity(count);
        state.Defaults.EnsureCapacity(count);
        preparedStates.Add(animator, state);
    }

    internal void PrepareFirstBinding(U.Animator animator)
    {
        if (!states.ContainsKey(animator) && !preparedStates.TryGetValue(animator, out _))
            PrepareBinding(animator);
    }

    static int TransformCount(U.Transform transform)
    {
        int count = 1;
        foreach (var child in transform.children) count += TransformCount(child);
        return count;
    }
    readonly ConditionalWeakTable<U.AnimationClip, Curves> clips = new();
    static int Id(JsonElement e, string key) => e.TryGetProperty(key, out var v) ? unchecked((int)v.GetInt64()) : 0;
    State Get(U.Animator a)
    {
        if (states.TryGetValue(a, out var s) && ReferenceEquals(s.Controller, a.runtimeAnimatorController)) return s;
        long mark = U.FrameProfile.MountMark;
        if (s != null) DisposeBehaviours(s);
        var parsed = DataOf(a.runtimeAnimatorController);
        if (!preparedStates.TryGetValue(a, out s)) s = new State();
        else preparedStates.Remove(a);
        s.Controller = a.runtimeAnimatorController;
        s.States = parsed.States;
        s.AnyState = parsed.AnyState;
        s.Layers = parsed.Layers;
        s.LayerTimes = parsed.Layers == null ? null : new float[parsed.Layers.Length];
        states[a] = s;
        a.parameters = Array.Empty<U.AnimatorControllerParameter>();
        if (parsed.HasMachine && (s.Controller is U.AnimatorOverrideController overrideController ? overrideController.runtimeAnimatorController?.source : s.Controller?.source) is JsonElement data && data.TryGetProperty("m_Controller", out var controller))
        {
            s.Index = parsed.DefaultState;
            s.DefaultIndex = parsed.DefaultState;
            InitializeParameters(a, s, data, controller);
        }
        U.FrameProfile.MountSection("anim.controller", mark);
        mark = U.FrameProfile.MountMark;
        void Visit(U.Transform t, int pathHash, bool emptyPath)
        {
            // Resolve duplicate sibling names in hierarchy order, like Find.
            // Collected prop variants reuse the normal model's paths; a later
            // inactive variant must not replace the original binding. Prune
            // its subtree too, rather than merging children from both models.
            if (!s.Paths.TryAdd(pathHash, t)) return;
            int prefix = emptyPath ? pathHash : U.Animator.AppendHash(pathHash, "/");
            foreach (var child in t.children)
                Visit(child, U.Animator.AppendHash(prefix, child.name), emptyPath && child.name.Length == 0);
        }
        Visit(a.transform, 0, true);
        U.FrameProfile.MountSection("anim.bindPaths", mark);
        mark = U.FrameProfile.MountMark;
        s.Defaults.EnsureCapacity(s.Paths.Count);
        foreach (var pair in s.Paths) s.Defaults[pair.Key] = new Pose(pair.Value);
        s.BindParents.Clear();
        foreach (var pair in s.Paths) s.BindParents[pair.Key] = pair.Value.parent;
        s.Detached = null; s.ParentVersion = U.Transform.ParentVersion;
        U.FrameProfile.MountSection("anim.defaults", mark);
        mark = U.FrameProfile.MountMark;
        BindBehaviours(s);
        if (mark != 0)
        {
            U.FrameProfile.MountSection("anim.bindBehaviours", mark);
            U.FrameProfile.MountCount("anim.boundPaths", s.Paths.Count);
            U.FrameProfile.MountCount($"bound[{a.gameObject.name}:{s.Controller?.name}]", 1);
        }
        return s;
    }
    U.AnimationClip Clip(State s, int index = -1)
    {
        if (index < 0) index = s.Index;
        if (index < 0 || index >= s.States.Length) return null;
        return ClipOf(s, s.States[index].ClipId);
    }
    static U.AnimationClip ClipOf(State s, int clipIndex)
    {
        var controller = s.Controller is U.AnimatorOverrideController over ? over.runtimeAnimatorController : s.Controller;
        var clip = clipIndex >= 0 && clipIndex < controller.animationClips.Length ? controller.animationClips[clipIndex] : null;
        return clip != null && s.Controller is U.AnimatorOverrideController overrides ? overrides[clip] : clip;
    }
    public void Play(U.Animator a, int hash, int layer, float normalizedTime)
    {
        if (layer > 0) return;
        var s = Get(a); int index = hash == 0 ? s.Index : Find(s, hash);
        if (index < 0) return;
        s.Revision++;
        bool changed = s.Index != index;
        if (changed || s.Next >= 0) QueueActiveExits(s, changed);
        if (changed && s.States[index].WriteDefaults) CurvesOf(Clip(s))?.BlendUnsharedDefaults(s.Paths, CurvesOf(Clip(s, index)), s.Defaults, 1);
        s.Index = index; s.Next = -1; s.RestoreDestinationDefaults = null;
        s.EventEntry=true;
        if (float.IsFinite(normalizedTime)) s.Time = normalizedTime * (Clip(s)?.length ?? 1);
        else if (changed) s.Time = 0;
        // A disabled animator can receive a state request from Start, but
        // must leave its rendered pose alone until it is evaluated again.
        if (a.isActiveAndEnabled) Sample(a, s);
    }
    public void CrossFade(U.Animator a, int hash, float duration, int layer, float time, bool fixedTime)
    {
        if (layer > 0) return;
        var s = Get(a); int index = Find(s, hash); if (index < 0) return;
        float offset = float.IsFinite(time) ? time * (fixedTime ? 1 : Clip(s, index)?.length ?? 1) : index == s.Index ? s.Time : 0;
        BeginTransition(s, index, Math.Max(0, duration) * (fixedTime ? 1 : Clip(s)?.length ?? 1), offset);
        Sample(a, s);
        if (s.BlendDuration <= 0)
        { QueueActiveExits(s, true); s.Index = s.Next; s.Time = s.NextTime; s.Next = -1; s.RestoreDestinationDefaults = null; s.EventEntry=true; }
    }
    public U.AnimatorStateInfo GetState(U.Animator a, int layer, bool next)
    {
        if (layer > 0) return default;
        var s = Get(a); int index = next ? s.Next : s.Index;
        if (index < 0 || index >= s.States.Length) return default;
        return Info(a, s, index, next ? s.NextTime : s.Time);
    }
    /// Debug snapshots: current clip, time and any transition target.
    public string DebugDescribe(U.Animator a)
    {
        var s = Get(a);
        var text = $"{Clip(s)?.name ?? "-"} t={s.Time:0.00}";
        return s.Next >= 0 ? text + $" -> {Clip(s, s.Next)?.name ?? "-"} t={s.NextTime:0.00} blend={s.BlendTime:0.00}/{s.BlendDuration:0.00}" : text;
    }
    public bool IsInTransition(U.Animator a, int layer) => layer <= 0 && Get(a).Next >= 0;
    public bool HasState(U.Animator a, int layer, int hash) => layer <= 0 && Find(Get(a), hash) >= 0;
    /// keepAnimatorControllerStateOnDisable false (every REROLL Animator):
    /// an Animator whose GameObject was deactivated restarts in its default state
    /// at time zero, with the controller's default parameters, and enters that
    /// state again. Switching only the component off does not come here. The
    /// bindings, their captured defaults and bind-time parents are kept; the
    /// pose stays as it was until the Animator is evaluated again.
    public void Disabled(U.Animator a)
    {
        if (!states.TryGetValue(a, out var s) || !ReferenceEquals(s.Controller, a.runtimeAnimatorController)) return;
        s.Revision++;
        s.Index = s.DefaultIndex; s.Time = 0; s.Next = -1; s.NextTime = 0; s.BlendTime = 0; s.BlendDuration = 0;
        s.RestoreDestinationDefaults = null; s.PendingExits.Clear();
        if (s.LayerTimes != null) Array.Clear(s.LayerTimes);
        s.CurrentEntered = false; s.NextEntered = false; s.EventEntry = true; s.NextEventEntry = false;
        a.floats.Clear(); a.ints.Clear(); a.bools.Clear(); a.triggers.Clear();
        if (s.ParameterDefaults is { } defaults)
        {
            foreach (var p in defaults)
            {
                if (p.Type == U.AnimatorControllerParameterType.Float) a.floats[p.Id] = p.Float;
                else if (p.Type == U.AnimatorControllerParameterType.Int) a.ints[p.Id] = p.Int;
                else if (p.Type == U.AnimatorControllerParameterType.Bool) a.bools[p.Id] = p.Bool;
            }
        }
        else if ((s.Controller is U.AnimatorOverrideController overrideController ? overrideController.runtimeAnimatorController?.source : s.Controller?.source) is JsonElement data && data.TryGetProperty("m_Controller", out var controller))
            InitializeParameters(a, s, data, controller);
    }
    public void Rebind(U.Animator a) { if (states.Remove(a, out var previous)) DisposeBehaviours(previous); a.floats.Clear(); a.ints.Clear(); a.bools.Clear(); a.triggers.Clear(); Get(a); }
    // Event callbacks can replace or rebind the evaluated state. Carry the
    // existing revision directly instead of allocating a closure per update.
    bool IsCurrent(U.Animator a, State s, int revision) =>
        a && states.TryGetValue(a, out var current) && ReferenceEquals(current, s) && s.Revision == revision;

    static readonly bool reenableLog = System.Environment.GetEnvironmentVariable("KATAMARI_ANIM_REENABLE_LOG") == "1";
    public void Update(U.Animator a, float dt)
    {
        var s = Get(a);
        if (reenableLog)
        {
            int frame = U.Time.frameCount;
            if (s.LastTickFrame >= 0 && s.LastTickFrame < frame - 1 && !a.keepAnimatorControllerStateOnDisable && (s.Index != s.DefaultIndex || s.Time > 0))
                Godot.GD.Print($"[anim-reenable] scene={a.gameObject.scene.name} animator={a.name} path={PathOf(a.transform)} controller={s.Controller?.name} off={frame - s.LastTickFrame - 1}f continues={Clip(s)?.name} t={s.Time:0.00}/{Clip(s)?.length:0.00} loop={Clip(s)?.isLooping} default={Clip(s, s.DefaultIndex)?.name}");
            s.LastTickFrame = frame;
        }
        float previous = s.Time; int revision = s.Revision;
        int previousNextIndex=s.Next;float previousNext=s.NextTime;

        DrainExits(a, s);
        if (!IsCurrent(a, s, revision)) return;
        bool firstCurrent = !s.CurrentEntered, firstNext = !s.NextEntered;
        if (firstCurrent) { s.CurrentEntered = true; Notify(a, s, s.Index, s.Time, StateMessage.Enter); }
        if (!IsCurrent(a, s, revision)) return;
        s.Time += dt * a.speed * (s.Index < s.States.Length ? Speed(a, s.States[s.Index]) : 1);
        if (s.Layers != null) AdvanceLayers(a, s, dt);
        if (s.Next >= 0)
        {
            s.NextTime += dt * a.speed * Speed(a, s.States[s.Next]);
            s.BlendTime += Math.Abs(dt * a.speed);
        }
        else EvaluateTransitions(a, s, previous);
        revision = s.Revision;
        if (s.Next >= 0 && !s.NextEntered)
        { firstNext = true; s.NextEntered = true; Notify(a, s, s.Next, s.NextTime, StateMessage.Enter); }
        if (!IsCurrent(a, s, revision)) return;
        bool complete = s.Next >= 0 && s.BlendTime >= s.BlendDuration;
        if (!firstCurrent && !complete) Notify(a, s, s.Index, s.Time, StateMessage.Update);
        if (!IsCurrent(a, s, revision)) return;
        if (s.Next >= 0 && !firstNext) Notify(a, s, s.Next, s.NextTime, StateMessage.Update);
        if (!IsCurrent(a, s, revision)) return;
        Sample(a, s);
        bool eventEntry=s.EventEntry,nextEventEntry=s.NextEventEntry;s.EventEntry=false;s.NextEventEntry=false;
        if(a.fireEvents)
        {
            if(!FireEvents(a,s,s.Index,previous,s.Time,eventEntry,revision)) return;
            if(s.Next>=0 && !FireEvents(a,s,s.Next,previousNextIndex==s.Next?previousNext:s.NextTime,s.NextTime,nextEventEntry,revision)) return;
        }
        if (complete)
        {
            s.CurrentEntered = false;
            Notify(a, s, s.Index, s.Time, StateMessage.Exit);
            if (!IsCurrent(a, s, revision)) return;
            s.Index = s.Next; s.Time = s.NextTime; s.Next = -1; s.RestoreDestinationDefaults = null;
            s.CurrentEntered = s.NextEntered; s.NextEntered = false;
        }
    }
    static string PathOf(U.Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;
    readonly Stack<List<U.Animator>> tickSnapshots = new();
    public void Tick()
    {
        // A callback can change scene membership or recursively tick. Each
        // invocation owns its snapshot until finally returns the cleared list.
        var snapshot = tickSnapshots.Count > 0 ? tickSnapshots.Pop() : new List<U.Animator>();
        try
        {
            long mark = U.FrameProfile.MountMark;
            U.SceneManagement.SceneManager.FindLoadedObjects(typeof(U.Animator), snapshot);
            U.FrameProfile.MountSection("anim.find", mark);
            if (mark != 0) U.FrameProfile.MountCount("anim.found", snapshot.Count);
            foreach (var a in snapshot)
                if (a.isActiveAndEnabled)
                    Update(a, a.updateMode == U.AnimatorUpdateMode.UnscaledTime ? U.Time.unscaledDeltaTime : U.Time.deltaTime);

            snapshot.Clear();
            foreach (var a in states.Keys) if (!a) snapshot.Add(a);
            // Disposal can run callbacks too: freeze the dead keys first.
            foreach (var a in snapshot)
                if (states.Remove(a, out var state)) DisposeBehaviours(state);
        }
        finally
        {
            snapshot.Clear();
            tickSnapshots.Push(snapshot);
        }
    }
    Curves CurvesOf(U.AnimationClip clip)
    {
        if (clip == null) return null;
        if (!clips.TryGetValue(clip, out var curves))
        {
            long mark = U.FrameProfile.MountMark;
            if (clip.source is not CurveData data) clip.source = data = new CurveData(clip.source);
            curves = new Curves(data, clip.objectReferences);
            clips.Add(clip, curves);
            if (mark != 0)
            {
                U.FrameProfile.MountSection("anim.decode", mark);
                U.FrameProfile.MountCount($"decoded[{clip.name}#{clip.GetInstanceID()}]");
            }
        }
        return curves;
    }
    internal void PrepareClip(U.AnimationClip clip) => CurvesOf(clip);
    static float SampleTime(U.AnimationClip clip, float time) => clip.isLooping && clip.length > 0 ? ((time % clip.length) + clip.length) % clip.length : Math.Clamp(time, 0, clip.length);
    // Opt-in (KATAMARI_ANIM_REPARENT_LOG=1): report each binding that becomes
    // detached, and whether any of the controller's clips writes its Transform.
    static readonly bool reparentLog = System.Environment.GetEnvironmentVariable("KATAMARI_ANIM_REPARENT_LOG") == "1";
    readonly HashSet<(U.Animator, int)> reparentLogged = new();
    void CheckDetached(U.Animator a, State s)
    {
        if (s.ParentVersion == U.Transform.ParentVersion) return;
        s.ParentVersion = U.Transform.ParentVersion;
        s.Detached?.Clear();
        foreach (var pair in s.Paths)
            if (pair.Value && s.BindParents.TryGetValue(pair.Key, out var bound) && pair.Value.parent != bound)
            {
                (s.Detached ??= new HashSet<int>()).Add(pair.Key);
                if (reparentLog && reparentLogged.Add((a, pair.Key))) LogDetached(a, s, pair.Key, pair.Value, bound);
            }
        if (s.Detached is { Count: 0 }) s.Detached = null;
    }
    void LogDetached(U.Animator a, State s, int path, U.Transform t, U.Transform bound)
    {
        var writes = new List<string>();
        var controller = s.Controller is U.AnimatorOverrideController over ? over.runtimeAnimatorController : s.Controller;
        if (controller != null)
            foreach (var clip in controller.animationClips)
                if (clip != null && CurvesOf(clip) is { } curves && curves.WritesTransform(path)) writes.Add(clip.name);
        Godot.GD.Print($"[anim-reparent] scene={t.gameObject.scene.name} animator={a.name} controller={s.Controller?.name} path={(path == 0 ? "<root>" : t.name)} bound-under={bound?.name ?? "-"} now-under={t.parent?.name ?? "-"} state-clip={Clip(s)?.name} t={s.Time:0.00} clips-writing-transform=[{string.Join(",", writes.Distinct())}]");
    }
    // Opt-in (KATAMARI_ANIM_DEFAULTS_LOG=1): Transform channels a write-defaults
    // state leaves alone (another clip of the controller animates them) whose
    // value has drifted from the bound default. Unity rewrites the default
    // every frame there; the port only at state changes.
    static readonly bool defaultsLog = System.Environment.GetEnvironmentVariable("KATAMARI_ANIM_DEFAULTS_LOG") == "1";
    readonly HashSet<(U.Animator, int, int)> defaultsLogged = new();
    void LogUnwrittenDefaults(U.Animator a, State s)
    {
        if (s.Index < 0 || s.Index >= s.States.Length || !s.States[s.Index].WriteDefaults || s.Next >= 0) return;
        var current = CurvesOf(Clip(s));
        var controller = s.Controller is U.AnimatorOverrideController over ? over.runtimeAnimatorController : s.Controller;
        if (controller == null) return;
        foreach (var clip in controller.animationClips)
        {
            if (clip == null || clip == Clip(s)) continue;
            foreach (var (path, attribute) in CurvesOf(clip).TransformChannels())
            {
                if (current != null && current.WritesChannel(path, attribute)) continue;
                if (!s.Paths.TryGetValue(path, out var t) || !t || !s.Defaults.TryGetValue(path, out var pose)) continue;
                float drift = attribute == 1 ? (t.localPosition - pose.Position).magnitude : attribute == 3 ? (t.localScale - pose.Scale).magnitude : U.Quaternion.Angle(t.localRotation, pose.Rotation) / 90f;
                if (drift > 1e-3f && defaultsLogged.Add((a, path, attribute)))
                    Godot.GD.Print($"[anim-defaults] scene={t.gameObject.scene.name} animator={PathOf(a.transform)} controller={s.Controller?.name} state-clip={Clip(s)?.name} channel={(path == 0 ? "<root>" : t.name)}.{(attribute == 1 ? "position" : attribute == 3 ? "scale" : "rotation")} other-clip={clip.name} drift={drift:0.###}");
            }
        }
    }
    void Sample(U.Animator a, State s)
    {
        CheckDetached(a, s);
        if (defaultsLog) LogUnwrittenDefaults(a, s);
        long mark = U.FrameProfile.MountMark;
        var clip = Clip(s);
        U.AnimationClip next = null;
        s.RestoreDestinationDefaults?.Invoke();
        if (clip != null) CurvesOf(clip).Apply(s.Paths, SampleTime(s.States[s.Index], clip, s.Time), 1, s.Detached);
        if (s.Next >= 0)
        {
            next = Clip(s, s.Next);
            float weight = s.BlendDuration > 0 ? Math.Clamp(s.BlendTime / s.BlendDuration, 0, 1) : 1;
            // Destination write-default states fade source-only channels back to
            // the animator's initial binding values, rather than freezing them.
            if (s.States[s.Next].WriteDefaults) CurvesOf(clip)?.BlendUnsharedDefaults(s.Paths, CurvesOf(next), s.Defaults, weight);
            if (next != null) CurvesOf(next).Apply(s.Paths, SampleTime(s.States[s.Next], next, s.NextTime), weight, s.Detached);
        }
        if (mark != 0)
        {
            U.FrameProfile.MountSection("anim.sampleWithDecode", mark);
            if (clip != null) U.FrameProfile.MountCount($"sampled[{s.Controller?.name}:{clip.name}#{clip.GetInstanceID()}]");
            if (next != null) U.FrameProfile.MountCount($"sampled[{s.Controller?.name}:{next.name}#{next.GetInstanceID()}]");
        }
        if (s.Layers != null) ApplyLayers(s);
    }
    readonly struct Pose
    {
        public readonly U.Vector3 Position, Scale;
        public readonly U.Vector2 Anchored, SizeDelta, Pivot;
        public readonly U.Quaternion Rotation;
        public readonly U.Color Color;
        public readonly float Alpha;
        public readonly bool Active;
        public readonly U.Sprite Sprite;
        public readonly U.Vector4 TextureTransform;
        public readonly bool HasTextureTransform;
        public Pose(U.Transform t)
        {
            Position = t.localPosition; Scale = t.localScale; Rotation = t.localRotation;
            if (t is U.RectTransform rect) { Anchored = rect.anchoredPosition; SizeDelta = rect.sizeDelta; Pivot = rect.pivot; }
            Active = t.gameObject.activeSelf;
            // Bone-only objects have no component-backed animation defaults.
            if (t.gameObject.components.Count == 1)
            {
                Color = U.Color.white;
                Alpha = 1;
                return;
            }
            Color = t.GetComponent<U.UI.Graphic>()?.color ?? t.GetComponent<U.SpriteRenderer>()?.color ?? U.Color.white;
            Alpha = t.GetComponent<U.CanvasGroup>()?.alpha ?? 1;
            Sprite = t.GetComponent<U.UI.Image>()?.sprite;
            HasTextureTransform = TryTextureTransform(t.GetComponent<U.Renderer>(), out TextureTransform);
        }
    }
    readonly record struct Binding(int Path, int Type, int Attribute, bool PPtr, int CustomType);

    sealed partial class Curves
    {
        // The RectTransform curves in REROLL's clips, one float each: two components of three vectors.
        static readonly int[] rectChannels = { U.Animator.StringToHash("m_AnchoredPosition.x"), U.Animator.StringToHash("m_AnchoredPosition.y"),
            U.Animator.StringToHash("m_SizeDelta.x"), U.Animator.StringToHash("m_SizeDelta.y"), U.Animator.StringToHash("m_Pivot.x"), U.Animator.StringToHash("m_Pivot.y") };
        static int RectChannel(int attribute) => Array.IndexOf(rectChannels, attribute);
        static float RectValue(U.RectTransform rect, int channel) => (channel < 2 ? rect.anchoredPosition : channel < 4 ? rect.sizeDelta : rect.pivot)[channel & 1];
        static float RectValue(in Pose pose, int channel) => (channel < 2 ? pose.Anchored : channel < 4 ? pose.SizeDelta : pose.Pivot)[channel & 1];
        static void BlendRect(U.RectTransform rect, int channel, float value, float weight)
        {
            var vector = channel < 2 ? rect.anchoredPosition : channel < 4 ? rect.sizeDelta : rect.pivot;
            float current = vector[channel & 1];
            vector[channel & 1] = value = U.Mathf.Lerp(current, value, weight);
            if (channel < 2) rect.anchoredPosition = vector;
            // A new size or pivot lays the children out again: only when it changes.
            else if (value == current) return;
            else if (channel < 4) rect.sizeDelta = vector;
            else rect.pivot = vector;
        }
        readonly CurveData data;
        internal IEnumerable<(int, int)> TransformChannels() { foreach (var b in bindings) if (b.Type == 4) yield return (b.Path, b.Attribute == 4 ? 2 : b.Attribute); }
        internal bool WritesChannel(int path, int attribute) { foreach (var b in bindings) if (b.Path == path && b.Type == 4 && (b.Attribute == 4 ? 2 : b.Attribute) == attribute) return true; return false; }
        internal bool WritesTransform(int path) { foreach (var b in bindings) if (b.Path == path && b.Type == 4) return true; return false; }
        readonly U.Object[] references;
        Binding[] bindings => data.Bindings;
        HashSet<(int, int, int)> bindingIds => data.BindingIds;
        float Value(int index, float time) => data.Value(index, time);
        internal Curves(CurveData data, U.Object[] references)
        {
            this.data = data;
            this.references = references;
        }
        const int spriteRendererType = 212;
        static U.Color BlendChannel(U.Color color, int attribute, float value, float weight)
        {
            if (attribute == colorR) color.r = U.Mathf.Lerp(color.r, value, weight);
            else if (attribute == colorG) color.g = U.Mathf.Lerp(color.g, value, weight);
            else if (attribute == colorB) color.b = U.Mathf.Lerp(color.b, value, weight);
            else if (attribute == colorA) color.a = U.Mathf.Lerp(color.a, value, weight);
            return color;
        }
        static U.Color BlendColor(U.Color color, int attribute, U.Color pose, float weight) =>
            attribute == colorR ? BlendChannel(color, attribute, pose.r, weight) : attribute == colorG ? BlendChannel(color, attribute, pose.g, weight)
            : attribute == colorB ? BlendChannel(color, attribute, pose.b, weight) : BlendChannel(color, attribute, pose.a, weight); // BlendChannel ignores non-colour attributes
        static readonly int colorR=U.Animator.StringToHash("m_Color.r"),colorG=U.Animator.StringToHash("m_Color.g"),colorB=U.Animator.StringToHash("m_Color.b"),colorA=U.Animator.StringToHash("m_Color.a"),
            isActive=U.Animator.StringToHash("m_IsActive"),alphaId=U.Animator.StringToHash("m_Alpha"),spriteId=U.Animator.StringToHash("m_Sprite");
    }

    // Only numeric data is decoded by read-ahead. Runtime PPtrs and material
    // sample scratch belong to the main-thread playback wrapper.
    sealed class CurveData
    {
        readonly record struct Key(float Time, float A, float B, float C, float D);
        readonly Dictionary<int, List<Key>> streamed = new();
        internal readonly HashSet<(int, int, int)> BindingIds = new();
        internal readonly Binding[] Bindings = Array.Empty<Binding>();
        readonly float[] dense = Array.Empty<float>(), constant = Array.Empty<float>();
        readonly int streamedCount, denseCount, frameCount;
        readonly float rate, begin;
        internal CurveData(object clipSource)
        {
            if (clipSource is DumpRecord record) clipSource = record.Data;
            if (clipSource is not JsonElement source) return;
            Bindings = source.GetProperty("m_ClipBindingConstant").GetProperty("genericBindings").EnumerateArray()
                .Select(b => new Binding(Id(b, "path"), Id(b, "typeID"), Id(b, "attribute"), Id(b, "isPPtrCurve") != 0, Id(b, "customType"))).ToArray();
            foreach (var b in Bindings) BindingIds.Add(BindingKey(b.Path, b.Type, b.Attribute));
            var data = source.GetProperty("m_MuscleClip").GetProperty("m_Clip").GetProperty("data");
            var stream = data.GetProperty("m_StreamedClip"); streamedCount = Id(stream, "curveCount");
            var words = stream.GetProperty("data").EnumerateArray().Select(e => unchecked((uint)e.GetInt64())).ToArray();
            float F(int i) => BitConverter.UInt32BitsToSingle(words[i]);
            int offset = 0;
            while (offset + 2 <= words.Length)
            {
                float time = F(offset++); int count = (int)words[offset++];
                if (count < 0 || offset + count * 5 > words.Length) break;
                for (int i = 0; i < count; i++)
                {
                    int index = (int)words[offset++];
                    if (!streamed.TryGetValue(index, out var keys)) streamed[index] = keys = new();
                    keys.Add(new Key(time, F(offset), F(offset + 1), F(offset + 2), F(offset + 3))); offset += 4;
                }
            }
            var d = data.GetProperty("m_DenseClip"); denseCount = Id(d, "m_CurveCount"); frameCount = Id(d, "m_FrameCount"); rate = FieldReader.F(d, "m_SampleRate"); begin = FieldReader.F(d, "m_BeginTime");
            dense = d.GetProperty("m_SampleArray").EnumerateArray().Select(FieldReader.Float).ToArray();
            constant = data.GetProperty("m_ConstantClip").GetProperty("data").EnumerateArray().Select(FieldReader.Float).ToArray();
        }
        internal float Value(int index, float time)
        {
            if (index < streamedCount)
            {
                if (!streamed.TryGetValue(index, out var keys)) return 0;
                var key = keys[0]; foreach (var k in keys) { if (k.Time > time) break; key = k; }
                var dt = Math.Max(0, time - key.Time);
                if (!float.IsFinite(dt) || dt > 1e10f) return key.D;
                return ((key.A * dt + key.B) * dt + key.C) * dt + key.D;
            }
            index -= streamedCount;
            if (index < denseCount && frameCount > 0)
            {
                var f = Math.Clamp((time - begin) * rate, 0, frameCount - 1); int first = (int)f, second = Math.Min(first + 1, frameCount - 1);
                return dense[first * denseCount + index] * (1 - (f - first)) + dense[second * denseCount + index] * (f - first);
            }
            index -= denseCount; return index >= 0 && index < constant.Length ? constant[index] : 0;
        }
    }

    static (int, int, int) BindingKey(int path, int type, int attribute) => (path, type, type == 4 && attribute == 4 ? 2 : attribute);

    sealed partial class Curves
    {
        public void BlendUnsharedDefaults(Dictionary<int, U.Transform> paths, Curves destination, Dictionary<int, Pose> defaults, float weight)
        {
            var shared = destination?.bindingIds;
            foreach (var b in bindings)
            {
                int path = b.Path, type = b.Type, attribute = b.Attribute;
                if (shared?.Contains(BindingKey(path, type, attribute)) == true || !paths.TryGetValue(path, out var t) || !defaults.TryGetValue(path, out var pose)) continue;
                if (type == 4 && attribute == 1) t.localPosition = U.Vector3.Lerp(t.localPosition, pose.Position, weight);
                else if (type == 4 && attribute is 2 or 4) t.localRotation = U.Quaternion.Slerp(t.localRotation, pose.Rotation, weight);
                else if (type == 4 && attribute == 3) t.localScale = U.Vector3.Lerp(t.localScale, pose.Scale, weight);
                else if (type == 224 && t is U.RectTransform rect) { if (RectChannel(attribute) is >= 0 and var channel) BlendRect(rect, channel, RectValue(pose, channel), weight); }
                else if (type == 1 && weight >= .5f) t.gameObject.SetActive(pose.Active);
                else if (type == 225 && t.GetComponent<U.CanvasGroup>() is { } group) group.alpha = U.Mathf.Lerp(group.alpha, pose.Alpha, weight);
                else if (type == 114 && b.PPtr && weight >= .5f && t.GetComponent<U.UI.Image>() is { } image) image.sprite = pose.Sprite;
                else if (TextureComponent(b, out int component) && pose.HasTextureTransform) QueueTexture(t, b, TextureValue(pose.TextureTransform, component), weight);
                else if (type == 114 && t.GetComponent<U.UI.Graphic>() is { } graphic)
                    graphic.color = BlendColor(graphic.color, attribute, pose.Color, weight);
                else if (type == spriteRendererType && t.GetComponent<U.SpriteRenderer>() is { } sprite)
                    sprite.color = BlendColor(sprite.color, attribute, pose.Color, weight);
            }
            FlushTextures();
        }
        public Action CaptureUnshared(Dictionary<int, U.Transform> paths, Curves source)
        {
            var shared = source?.bindingIds;
            var restore = new List<Action>();
            foreach (var b in bindings)
            {
                int path = b.Path, type = b.Type, attribute = b.Attribute;
                if (shared?.Contains(BindingKey(path, type, attribute)) == true || !paths.TryGetValue(path, out var t)) continue;
                if (type == 4 && attribute == 1) { var v = t.localPosition; restore.Add(() => t.localPosition = v); }
                else if (type == 4 && attribute is 2 or 4) { var v = t.localRotation; restore.Add(() => t.localRotation = v); }
                else if (type == 4 && attribute == 3) { var v = t.localScale; restore.Add(() => t.localScale = v); }
                else if (type == 224 && t is U.RectTransform rect) { if (RectChannel(attribute) is >= 0 and var channel) { float v = RectValue(rect, channel); restore.Add(() => BlendRect(rect, channel, v, 1)); } }
                else if (type == 225 && t.GetComponent<U.CanvasGroup>() is { } group) { var v = group.alpha; restore.Add(() => group.alpha = v); }
                else if (type == 114 && t.GetComponent<U.UI.Graphic>() is { } graphic) { var v = graphic.color; restore.Add(() => graphic.color = v); }
                else if (type == spriteRendererType && t.GetComponent<U.SpriteRenderer>() is { } sprite) { var v = sprite.color; restore.Add(() => sprite.color = v); }
                else if (TextureComponent(b, out int component) && TryTextureTransform(t.GetComponent<U.Renderer>(), out var texture))
                { float v = TextureValue(texture, component); restore.Add(() => QueueTexture(t, b, v, 1)); }
            }
            return () => { foreach (var reset in restore) reset(); FlushTextures(); };
        }
        public void Apply(Dictionary<int, U.Transform> paths, float time, float weight = 1, HashSet<int> detached = null)
        {
            int cursor = 0;
            foreach (var binding in bindings)
            {
                int type = binding.Type, attribute = binding.Attribute;
                int count = type == 4 ? attribute == 2 ? 4 : attribute is 1 or 3 or 4 ? 3 : 1 : 1;
                if (paths.TryGetValue(binding.Path, out var t))
                {
                    if (type == 4)
                    {
                        if (detached != null && detached.Contains(binding.Path)) { cursor += count; continue; }
                        var vector = new U.Vector3(Value(cursor, time), Value(cursor + 1, time), Value(cursor + 2, time));
                        if (attribute == 1) t.localPosition = U.Vector3.Lerp(t.localPosition, vector, weight);
                        else if (attribute == 2) t.localRotation = U.Quaternion.Slerp(t.localRotation, new U.Quaternion(vector.x, vector.y, vector.z, Value(cursor + 3, time)).normalized, weight);
                        else if (attribute == 3) t.localScale = U.Vector3.Lerp(t.localScale, vector, weight);
                        else if (attribute == 4) t.localRotation = U.Quaternion.Slerp(t.localRotation, U.Quaternion.Euler(vector), weight);
                    }
                    else if (type == 224 && t is U.RectTransform rect) { if (RectChannel(attribute) is >= 0 and var channel) BlendRect(rect, channel, Value(cursor, time), weight); }
                    else if (type == 1 && attribute == isActive) { if (weight >= .5f) t.gameObject.SetActive(Value(cursor, time) > 0.5f); }
                    else if (type == 225 && attribute == alphaId && t.GetComponent<U.CanvasGroup>() is { } group) group.alpha = U.Mathf.Lerp(group.alpha, Value(cursor, time), weight);
                    else if (TextureComponent(binding, out _)) QueueTexture(t, binding, Value(cursor, time), weight);
                    else if (QueueColor(t, binding, Value(cursor, time), weight)) { }
                    else if (type == 114 && binding.PPtr && attribute == spriteId && t.GetComponent<U.UI.Image>() is { } image)
                    {
                        int index = (int)Value(cursor, time);
                        if (weight >= .5f && index >= 0 && index < references.Length) image.sprite = references[index] as U.Sprite;
                    }
                    else if (type == 114 && t.GetComponent<U.UI.Graphic>() is { } graphic)
                        graphic.color = BlendChannel(graphic.color, attribute, Value(cursor, time), weight);
                    // SpriteRenderer m_Color (e.g. the HUD panicSign's Blink clip).
                    else if (type == spriteRendererType && t.GetComponent<U.SpriteRenderer>() is { } sprite)
                        sprite.color = BlendChannel(sprite.color, attribute, Value(cursor, time), weight);
                }
                cursor += count;
            }
            FlushTextures();
        }
    }
}
