// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeAnimator
{
    readonly Func<U.RuntimeAnimatorController, Func<JsonElement, U.Object>> resolveReferences;
    public NativeAnimator(Func<U.RuntimeAnimatorController, Func<JsonElement, U.Object>> resolveReferences = null)
    {
        this.resolveReferences = resolveReferences ?? (controller => UnityHost.Instance?.Loader?.RenderReferenceResolver(controller));
    }
    void BindBehaviours(State state)
    {
        var controller = state.Controller is U.AnimatorOverrideController over ? over.runtimeAnimatorController : state.Controller;
        if (controller?.source is not JsonElement data || !data.TryGetProperty("m_StateMachineBehaviourVectorDescription", out var description)) return;
        var ranges = Items(description, "m_StateMachineBehaviourRanges");
        if (ranges.Length == 0) return;
        var resolve = resolveReferences(controller);
        if (resolve == null) { Godot.GD.PushWarning($"Animator {controller.name}: behaviour asset context unavailable; no PPtr file guessed"); return; }
        var references = Items(data, "m_StateMachineBehaviours");
        var indices = Items(description, "m_StateMachineBehaviourIndices");
        var copies = new Dictionary<int, U.StateMachineBehaviour>();
        var templates = new Dictionary<U.StateMachineBehaviour, U.StateMachineBehaviour>();
        foreach (var pair in ranges)
        {
            int layer = Id(pair[0], "m_LayerIndex"), hash = Id(pair[0], "m_StateID");
            if (layer != 0) continue; // Additional layers are not evaluated yet.
            int start = Id(pair[1], "m_StartIndex"), count = Id(pair[1], "m_Count");
            if (start < 0 || count < 0 || start > indices.Length - count) throw new InvalidOperationException("Animator behaviour range outside serialized index array");
            var list = new List<U.StateMachineBehaviour>();
            for (int i = start; i < start + count; i++)
            {
                int index = indices[i].GetInt32();
                if (index < 0 || index >= references.Length) throw new InvalidOperationException("Animator behaviour index outside PPtr array");
                if (!copies.TryGetValue(index, out var copy))
                {
                    if (resolve(references[index]) is not U.StateMachineBehaviour template) continue;
                    if (!templates.TryGetValue(template, out copy)) templates[template] = copy = U.Object.Instantiate(template);
                    copies[index] = copy;
                }
                list.Add(copy);
            }
            state.Behaviours[(hash, layer)] = list.ToArray();
        }
        state.BehaviourInstances = templates.Values.ToArray();
    }
    public U.StateMachineBehaviour[] GetBehaviours(U.Animator animator) => (U.StateMachineBehaviour[])Get(animator).BehaviourInstances.Clone();
    enum StateMessage { Enter, Update, Exit }
    U.AnimatorStateInfo Info(U.Animator a, State s, int index, float time)
    {
        if (index < 0 || index >= s.States.Length) return default;
        var state = s.States[index]; var clip = Clip(s, index);
        return new U.AnimatorStateInfo { m_Name = state.NameId, m_FullPath = state.FullPathId, m_Path = state.PathId, m_Tag = state.TagId, m_NormalizedTime = time / Math.Max(.001f, clip?.length ?? 1), m_Length = clip?.length ?? 0, m_Loop = clip?.isLooping ?? false, m_Speed = state.Speed, m_SpeedMultiplier = state.SpeedParam is not (0 or -1) ? a.GetFloat(state.SpeedParam) : 1 };
    }
    void Notify(U.Animator a, State s, int index, float time, StateMessage message)
    {
        if (index < 0 || index >= s.States.Length) return;
        var state = s.States[index];
        if (!s.Behaviours.TryGetValue((state.FullPathId, 0), out var behaviours)
            && !s.Behaviours.TryGetValue((state.PathId, 0), out behaviours)) return;
        var info = Info(a, s, index, time);
        int revision = s.Revision;
        foreach (var behaviour in behaviours)
        {
            if (!a || s.Revision != revision || !states.TryGetValue(a, out var current) || !ReferenceEquals(current, s)) break;
            try
            {
                switch (message)
                {
                    case StateMessage.Enter: behaviour.OnStateEnter(a, info, 0); break;
                    case StateMessage.Update: behaviour.OnStateUpdate(a, info, 0); break;
                    case StateMessage.Exit: behaviour.OnStateExit(a, info, 0); break;
                }
            }
            catch (Exception e) { U.Debug.LogException(e); }
        }
    }
    static void QueueActiveExits(State s, bool includeCurrent)
    {
        if (includeCurrent && s.CurrentEntered) s.PendingExits.Add((s.Index, s.Time));
        if (s.NextEntered) s.PendingExits.Add((s.Next, s.NextTime));
        if (includeCurrent) s.CurrentEntered = false;
        s.NextEntered = false;
    }
    void DrainExits(U.Animator a, State s)
    {
        // A callback can queue another state change; drain the original batch.
        var exits = s.PendingExits.ToArray(); s.PendingExits.Clear();
        foreach (var exit in exits) Notify(a, s, exit.Index, exit.Time, StateMessage.Exit);
    }
    static void DisposeBehaviours(State s)
    {
        foreach (var behaviour in s.BehaviourInstances) U.Object.DestroyImmediate(behaviour);
    }
}
