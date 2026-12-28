// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

public sealed class BehaviourProbe : U.StateMachineBehaviour
{
    public int token;
    [NonSerialized] public List<string> calls = new();
    public static Action<U.Animator> EnterAction, ExitAction;
    public override void OnStateEnter(U.Animator a, U.AnimatorStateInfo info, int layer)
    { calls.Add($"enter:{info.shortNameHash}"); var action = EnterAction; EnterAction = null; action?.Invoke(a); }
    public override void OnStateUpdate(U.Animator a, U.AnimatorStateInfo info, int layer) => calls.Add($"update:{info.shortNameHash}");
    public override void OnStateExit(U.Animator a, U.AnimatorStateInfo info, int layer)
    { calls.Add($"exit:{info.shortNameHash}"); var action = ExitAction; ExitAction = null; action?.Invoke(a); }
}

/// Authored scrambled range/index/PPtr fixture. This is not a retail replay.
public partial class BehaviourContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
            var c = AnimatorContract.Controller();
            var json = JsonNode.Parse(((JsonElement)c.source).GetRawText());
            json["m_StateMachineBehaviourVectorDescription"] = JsonNode.Parse("""
            {"m_StateMachineBehaviourRanges":[[{"m_StateID":11,"m_LayerIndex":0},{"m_StartIndex":0,"m_Count":1}],[{"m_StateID":12,"m_LayerIndex":0},{"m_StartIndex":1,"m_Count":1}]],"m_StateMachineBehaviourIndices":[1,0]}
            """);
            json["m_StateMachineBehaviours"] = JsonNode.Parse("""[{"m_FileID":0,"m_PathID":201},{"m_FileID":0,"m_PathID":202}]""");
            c.source = JsonSerializer.SerializeToElement(json);
            var first = new BehaviourProbe { token = 11 }; var second = new BehaviourProbe { token = 22 };
            var backend = new NativeAnimator(controller => reference => reference.GetProperty("m_PathID").GetInt64() == 201 ? first : second); U.Animator.backend = backend;
            U.Animator Make(U.RuntimeAnimatorController controller) { var go = new U.GameObject("behaviour-fixture"); var a = go.AddComponent<U.Animator>(); a.runtimeAnimatorController = controller; return a; }
            var a = Make(c); var probes = a.GetBehaviours<BehaviourProbe>();
            Check(probes.Length == 2 && probes.All(p => p != first && p != second), "Per-animator cloned behaviours");
            var source = probes.Single(p => p.token == 22); var destination = probes.Single(p => p.token == 11);
            Check(source.calls.Count == 0, "Controller binding and getters do not enter a state");
            backend.Update(a, 0); Check(source.calls.SequenceEqual(new[] { "enter:1" }), "Range start/index indirection binds correct source behaviour and enters once");
            backend.Update(a, .1f); Check(source.calls.SequenceEqual(new[] { "enter:1", "update:1" }), "State updates exclude first frame");
            a.SetBool(101, true); backend.Update(a, .1f);
            Check(destination.calls.SequenceEqual(new[] { "enter:2" }) && !source.calls.Contains("exit:1"), "Destination enters at transition start; source stays active");
            backend.Update(a, 1);
            Check(source.calls.Last() == "exit:1" && source.calls.Count(x => x == "update:1") == 2 && destination.calls.Last() == "update:2", "Source exits on completion without last-frame update; destination continues");
            backend.Update(a, .1f); Check(destination.calls.Count(x => x == "enter:2") == 1, "Completing transition does not reenter destination");
            var b = Make(c); backend.Update(b, 0); var bSource = b.GetBehaviours<BehaviourProbe>().Single(p => p.token == 22);
            Check(bSource != source && bSource.calls.Count == 1 && first.calls.Count == 0 && second.calls.Count == 0, "Animator mutable state isolated from peer and asset templates");
            backend.Play(b, 2, 0, 0); Check(bSource.calls.Last() != "exit:1", "Play callback work waits for evaluation");
            backend.Update(b, 0); Check(bSource.calls.Last() == "exit:1" && b.GetBehaviours<BehaviourProbe>().Single(p => p.token == 11).calls.Single() == "enter:2", "Play drains exit before new enter");
            var over = new U.AnimatorOverrideController { runtimeAnimatorController = c }; var o = Make(over); backend.Update(o, 0);
            Check(o.GetBehaviours<BehaviourProbe>().Single(p => p.token == 22).calls.Single() == "enter:1", "Override graph uses base controller behaviour provenance");
            var reentrant = Make(c); BehaviourProbe.EnterAction = actor => backend.Play(actor, 2, 0, 0); backend.Update(reentrant, 0);
            Check(backend.GetState(reentrant, 0, false).shortNameHash == 2, "Enter callback Play is not overwritten by stale evaluation");
            backend.Update(reentrant, 0); Check(reentrant.GetBehaviours<BehaviourProbe>().Single(p => p.token == 11).calls.Single() == "enter:2", "Reentrant target enters on next evaluation");
            var destroy = Make(c); BehaviourProbe.EnterAction = actor => U.Object.DestroyImmediate(actor.gameObject); backend.Update(destroy, 0);
            Check(!destroy, "Enter callback may destroy animator safely");
            var exitPlay = Make(c); backend.Update(exitPlay, 0); exitPlay.SetBool(101, true); backend.Update(exitPlay, .1f);
            var exitSource = exitPlay.GetBehaviours<BehaviourProbe>().Single(p => p.token == 22);
            BehaviourProbe.ExitAction = actor => { actor.SetBool(101, false); backend.Play(actor, 1, 0, 0); };
            backend.Update(exitPlay, 1); backend.Update(exitPlay, 0);
            Check(exitSource.calls.Count(x => x == "exit:1") == 1, "Completion Exit->Play does not queue duplicate source exit");
            GD.Print($"BEHAVIOUR_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
