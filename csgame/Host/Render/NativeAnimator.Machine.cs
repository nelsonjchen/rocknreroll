// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KatamariReroll.Data;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

public sealed partial class NativeAnimator
{
    static JsonElement[] Items(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
    static bool Flag(JsonElement e, string key) => e.TryGetProperty(key, out var v) && FieldReader.Bool(v);
    static float Number(JsonElement e, string key, float fallback = 0) => e.TryGetProperty(key, out var v) ? FieldReader.Float(v) : fallback;
    static int Find(State s, int hash)
    {
        for (int i = 0; i < s.States.Length; i++)
        {
            var state = s.States[i];
            if (state.NameId == hash || state.FullPathId == hash || state.PathId == hash) return i;
        }
        return -1;
    }
    static float Speed(U.Animator a, StateData state)
    {
        int parameter = state.SpeedParam;
        return state.Speed * (parameter != 0 && parameter != -1 ? a.GetFloat(parameter) : 1);
    }
    static void InitializeParameters(U.Animator a, State s, JsonElement source, JsonElement controller)
    {
        if (!controller.TryGetProperty("m_Values", out var values) || !controller.TryGetProperty("m_DefaultValues", out var defaults)) return;
        var valuesData = values.GetProperty("data");
        if (valuesData.ValueKind != JsonValueKind.Object || !valuesData.TryGetProperty("m_ValueArray", out var entries)) return;
        int count = entries.GetArrayLength();
        if (count == 0) return;
        defaults = defaults.GetProperty("data");
        var names = Items(source, "m_TOS").ToDictionary(p => unchecked((int)p[0].GetInt64()), p => p[1].GetString());
        var parameters = new U.AnimatorControllerParameter[count];
        s.ParameterTypes.EnsureCapacity(count);
        int slot = 0;
        var parameterDefaults = new (int, U.AnimatorControllerParameterType, float, int, bool)[count];
        foreach (var value in entries.EnumerateArray())
        {
            int id = Id(value, "m_ID"), index = Id(value, "m_Index"); var type = (U.AnimatorControllerParameterType)Id(value, "m_Type");
            s.ParameterTypes[id] = type;
            var parameter = new U.AnimatorControllerParameter { name = names.TryGetValue(id, out var name) ? name : id.ToString(), type = type };
            if (type == U.AnimatorControllerParameterType.Float)
            { parameter.defaultFloat = defaults.GetProperty("m_FloatValues")[index].GetSingle(); if (!a.floats.ContainsKey(id)) a.floats[id] = parameter.defaultFloat; }
            else if (type == U.AnimatorControllerParameterType.Int)
            { parameter.defaultInt = defaults.GetProperty("m_IntValues")[index].GetInt32(); if (!a.ints.ContainsKey(id)) a.ints[id] = parameter.defaultInt; }
            else if (type is U.AnimatorControllerParameterType.Bool or U.AnimatorControllerParameterType.Trigger)
            { parameter.defaultBool = FieldReader.Bool(defaults.GetProperty("m_BoolValues")[index]); if (type == U.AnimatorControllerParameterType.Bool && !a.bools.ContainsKey(id)) a.bools[id] = parameter.defaultBool; }
            parameterDefaults[slot] = (id, type, parameter.defaultFloat, parameter.defaultInt, parameter.defaultBool);
            parameters[slot++] = parameter;
        }
        s.ParameterDefaults = parameterDefaults;
        a.parameters = parameters;
    }
    void BeginTransition(State s, int index, float duration, float time)
    {
        s.Revision++;
        QueueActiveExits(s, false);
        s.Next = index; s.NextTime = time; s.BlendTime = 0; s.BlendDuration = duration;
        s.NextEventEntry=true;
        var source = CurvesOf(Clip(s)); var destination = CurvesOf(Clip(s, index));
        // Destination-only channels blend from the transition-entry value, never
        // from the previous blended result (which would produce exponential drift).
        s.RestoreDestinationDefaults = destination?.CaptureUnshared(s.Paths, source);
    }
    bool Conditions(U.Animator a, State s, TransitionData transition)
    {
        foreach (var condition in transition.Conditions)
        {
            int id = condition.EventId, mode = condition.Mode;
            var type = s.ParameterTypes.GetValueOrDefault(id);
            bool flag = type == U.AnimatorControllerParameterType.Trigger ? a.triggers.Contains(id) : a.GetBool(id);
            float value = type == U.AnimatorControllerParameterType.Int ? a.GetInteger(id) : a.GetFloat(id);
            float threshold = condition.Threshold;
            bool pass = mode switch { 1 => flag, 2 => !flag, 3 => value > threshold, 4 => value < threshold, 6 => value == threshold, 7 => value != threshold, _ => false };
            if (!pass) return false;
        }
        return true;
    }
    void EvaluateTransitions(U.Animator a, State s, float previous)
    {
        if (s.Index < 0 || s.Index >= s.States.Length) return;
        for (int pass = 0; pass < 2; pass++)
        foreach (var transition in pass == 0 ? s.AnyState : s.States[s.Index].Transitions)
        {
            int destination = transition.Destination;
            // Encoded exit/selector destinations require nested-machine evaluation.
            if (destination < 0 || destination >= s.States.Length || destination == s.Index && !transition.CanTransitionToSelf) continue;
            if (transition.HasExitTime)
            {
                float length = Math.Max(.001f, Clip(s)?.length ?? 1), exit = transition.ExitTime, before = previous / length, after = s.Time / length;
                float target = exit < 1 ? MathF.Floor(before) + exit : exit;
                if (exit < 1 && target < before) target += 1;
                if (!(before <= target && after >= target && after > before)) continue;
            }
            if (!Conditions(a, s, transition)) continue;
            float duration = transition.Duration * (transition.HasFixedDuration ? 1 : Clip(s)?.length ?? 1);
            float time = transition.Offset * (Clip(s, destination)?.length ?? 1);
            foreach (var condition in transition.Conditions)
                if (s.ParameterTypes.GetValueOrDefault(condition.EventId) == U.AnimatorControllerParameterType.Trigger) a.triggers.Remove(condition.EventId);
            BeginTransition(s, destination, duration, time); return;
        }
    }
}
