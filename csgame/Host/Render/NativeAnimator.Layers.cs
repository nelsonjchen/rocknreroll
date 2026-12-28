// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using System.Text.Json;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Layers above the base one. REROLL has a single use for them: cousin Dipp's body
// lights, a looping clip in the default state of an override layer that no script
// ever addresses. So only that default state plays, on a clock of its own.
public sealed partial class NativeAnimator
{
    /// The further layers' default states; null for a controller without any, which
    /// is nearly every one. Synced, additive and partly weighted layers do not occur
    /// in REROLL's data and are left out.
    static StateData[] ParseLayers(JsonElement controller, JsonElement machines)
    {
        List<StateData> layers = null;
        var items = Items(controller, "m_LayerArray");
        for (int i = 1; i < items.Length; i++)
        {
            var layer = items[i].GetProperty("data");
            int machine = Id(layer, "m_StateMachineIndex");
            if (machine <= 0 || machine >= machines.GetArrayLength() || Id(layer, "m_StateMachineMotionSetIndex") != 0
                || Id(layer, "(int&)m_LayerBlendingMode") != 0 || Number(layer, "m_DefaultWeight") < 1) continue;
            var data = machines[machine].GetProperty("data");
            var states = Items(data, "m_StateConstantArray");
            int index = Id(data, "m_DefaultState");
            if (index >= 0 && index < states.Length) (layers ??= new()).Add(ParseState(states[index].GetProperty("data")));
        }
        return layers?.ToArray();
    }

    static void AdvanceLayers(U.Animator a, State s, float dt)
    {
        for (int i = 0; i < s.Layers.Length; i++) s.LayerTimes[i] += dt * a.speed * Speed(a, s.Layers[i]);
    }

    void ApplyLayers(State s)
    {
        for (int i = 0; i < s.Layers.Length; i++)
            if (ClipOf(s, s.Layers[i].ClipId) is { } clip)
                CurvesOf(clip).Apply(s.Paths, SampleTime(clip, s.LayerTimes[i]), 1, s.Detached);
    }
}
