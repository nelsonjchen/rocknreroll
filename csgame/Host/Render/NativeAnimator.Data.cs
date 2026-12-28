// SPDX-License-Identifier: MIT
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using KatamariReroll.Data;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

// Typed state-machine constants, parsed once per controller. Animators then
// evaluate states, transitions and conditions without per-frame JSON lookups.
public sealed partial class NativeAnimator
{
    readonly record struct ConditionData(int EventId, int Mode, float Threshold);
    sealed class TransitionData
    {
        public int Destination;
        public bool CanTransitionToSelf, HasExitTime, HasFixedDuration;
        public float ExitTime, Duration, Offset;
        public ConditionData[] Conditions = Array.Empty<ConditionData>();
    }
    sealed class StateData
    {
        public int NameId, FullPathId, PathId, TagId, ClipId = -1, SpeedParam;
        public float Speed = 1, CycleOffset;
        public bool WriteDefaults;
        public TransitionData[] Transitions = Array.Empty<TransitionData>();
    }
    sealed class ControllerData
    {
        public StateData[] States = Array.Empty<StateData>();
        public TransitionData[] AnyState = Array.Empty<TransitionData>();
        public int DefaultState;
        public bool HasMachine;
        public StateData[] Layers;
    }
    // Weak: a controller names its clips, and a clip the whole parsed file it came from.
    readonly ConditionalWeakTable<U.RuntimeAnimatorController, ControllerData> controllers = new();

    // Workers own only parsed asset data. A source that is later released must
    // not stay alive solely because a scene preparation reached its animation.
    sealed class PreparedAssets
    {
        internal readonly ConcurrentDictionary<long, CurveData> Clips = new();
        internal readonly ConcurrentDictionary<long, ControllerData> Controllers = new();
    }
    static readonly ConditionalWeakTable<SerializedFileData, PreparedAssets> preparedAssets = new();

    internal static void PrepareAsset(SerializedFileData file, long id, int classId, JsonElement source)
    {
        var assets = preparedAssets.GetOrCreateValue(file);
        if (classId == 74)
            assets.Clips.GetOrAdd(id, _ => new CurveData(source));
        else
            assets.Controllers.GetOrAdd(id, _ => ParseController(source));
    }

    /// AnimationClip.source: the curves a worker decoded, or where the clip's data is, to decode at first use.
    internal static object ClipSource(LoadContext context, long id, JsonElement data) =>
        preparedAssets.TryGetValue(context.File, out var prepared) && prepared.Clips.TryGetValue(id, out var curves) ? curves
        : context.IsScene ? data.Clone() : new DumpRecord(context.File, id);

    internal void UsePreparedAsset(SerializedFileData file, long id, U.Object asset)
    {
        if (!preparedAssets.TryGetValue(file, out var prepared)) return;
        if (asset is U.AnimationClip { source: CurveData curves } clip)
            clips.TryAdd(clip, new Curves(curves, clip.objectReferences));
        else if (asset is U.RuntimeAnimatorController controller && prepared.Controllers.TryGetValue(id, out var data))
            controllers.TryAdd(controller, data);
    }

    ControllerData DataOf(U.RuntimeAnimatorController controller)
    {
        var baseController = controller is U.AnimatorOverrideController over ? over.runtimeAnimatorController : controller;
        if (baseController == null) return new ControllerData();
        if (controllers.TryGetValue(baseController, out var data)) return data;
        controllers.Add(baseController, data = ParseController(baseController.source));
        return data;
    }

    static ControllerData ParseController(object controllerSource)
    {
        var data = new ControllerData();
        if (controllerSource is not JsonElement source || !source.TryGetProperty("m_Controller", out var root)) return data;
        var machines = root.GetProperty("m_StateMachineArray");
        if (machines.GetArrayLength() == 0) return data;
        var machine = machines[0].GetProperty("data");
        data.HasMachine = true;
        data.Layers = ParseLayers(root, machines);
        data.DefaultState = Id(machine, "m_DefaultState");
        data.States = machine.GetProperty("m_StateConstantArray").EnumerateArray().Select(e => ParseState(e.GetProperty("data"))).ToArray();
        data.AnyState = Items(machine, "m_AnyStateTransitionConstantArray").Select(ParseTransition).ToArray();
        return data;
    }
    /// Where in its clip a looping state is at `time`: its cycle offset shifts the picture, not the state's own clock.
    static float SampleTime(StateData state, U.AnimationClip clip, float time) =>
        SampleTime(clip, clip.isLooping ? time + state.CycleOffset * clip.length : time);
    static StateData ParseState(JsonElement state)
    {
        var parsed = new StateData
        {
            NameId = Id(state, "m_NameID"), FullPathId = Id(state, "m_FullPathID"), PathId = Id(state, "m_PathID"), TagId = Id(state, "m_TagID"),
            Speed = Number(state, "m_Speed", 1), CycleOffset = Number(state, "m_CycleOffset"), SpeedParam = Id(state, "m_SpeedParamID"), WriteDefaults = Flag(state, "m_WriteDefaultValues"),
            Transitions = Items(state, "m_TransitionConstantArray").Select(ParseTransition).ToArray(),
        };
        var trees = state.GetProperty("m_BlendTreeConstantArray");
        if (trees.GetArrayLength() > 0)
        {
            var nodes = trees[0].GetProperty("data").GetProperty("m_NodeArray");
            if (nodes.GetArrayLength() > 0) parsed.ClipId = Id(nodes[0].GetProperty("data"), "m_ClipID");
        }
        return parsed;
    }
    static TransitionData ParseTransition(JsonElement item)
    {
        var transition = item.GetProperty("data");
        return new TransitionData
        {
            Destination = Id(transition, "m_DestinationState"),
            CanTransitionToSelf = Flag(transition, "m_CanTransitionToSelf"), HasExitTime = Flag(transition, "m_HasExitTime"), HasFixedDuration = Flag(transition, "m_HasFixedDuration"),
            ExitTime = Number(transition, "m_ExitTime"), Duration = Number(transition, "m_TransitionDuration"), Offset = Number(transition, "m_TransitionOffset"),
            Conditions = Items(transition, "m_ConditionConstantArray").Select(c =>
            {
                var condition = c.GetProperty("data");
                return new ConditionData(Id(condition, "m_EventID"), Id(condition, "m_ConditionMode"), Number(condition, "m_EventThreshold"));
            }).ToArray(),
        };
    }
}
