using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// An Animator's second layer plays its default state beside the base layer, as the
/// lights on cousin Dipp's body do: a picture offset that steps every half second. Headless.
public partial class AnimatorLayerContract : Node
{
    static readonly float[] steps = { 0, .5f, 0, .5f, 0 };
    const float Loop = 2.5f;

    public override void _Ready()
    {
        int checks = 0, failures = 0;
        void Check(bool passed, string what)
        {
            checks++;
            if (passed) return;
            failures++;
            GD.PrintErr($"[animator-layer] {what}");
        }
        static bool Near(float a, float b) => Math.Abs(a - b) < .0001f;

        var backend = new NativeAnimator();
        U.Animator.backend = backend;
        (U.Animator Animator, U.Renderer Body) Dipp(float weight = 1, int blending = 0)
        {
            var go = new U.GameObject("cousin");
            var body = new U.GameObject("body");
            body.transform.SetParent(go.transform, false);
            var renderer = body.AddComponent<U.MeshRenderer>();
            renderer.sharedMaterial = new U.Material((U.Shader)null);
            var animator = go.AddComponent<U.Animator>();
            animator.runtimeAnimatorController = TwoLayers(weight, blending);
            return (animator, renderer);
        }
        static float Offset(U.Renderer body)
        {
            var block = new U.MaterialPropertyBlock();
            body.GetPropertyBlock(block);
            return block.GetVector("_MainTex_ST").z;
        }

        var (animator, body) = Dipp();
        var seen = new List<float>();
        for (int i = 0; i < 6; i++)
        {
            backend.Update(animator, i == 0 ? .25f : .5f);
            seen.Add(Offset(body));
        }
        Check(seen.SequenceEqual(new[] { 0, .5f, 0, .5f, 0, 0 }), "the lights step every half second and start again after 2.5 s: " + string.Join(" ", seen));
        backend.Update(animator, .5f); // 3.25 s: the loop's second step
        Check(Near(Offset(body), .5f), "the second loop goes like the first");

        animator.Play(2, 0, 0);
        Check(Near(Offset(body), .5f) && Near(animator.transform.localPosition.x, 10), "a new base state leaves the lights alone");
        backend.CrossFade(animator, 1, .2f, 0, 0, true);
        backend.Update(animator, .5f); // 3.75 s
        Check(Near(Offset(body), 0) && Near(animator.transform.localPosition.x, 0), "the lights go on through a fade of the base layer");

        backend.Update(animator, .5f); // 4.25 s
        animator.enabled = false; animator.enabled = true;
        backend.Update(animator, 0);
        Check(Near(Offset(body), .5f), "out of view and back, the lights go on where they were");
        animator.gameObject.SetActive(false); animator.gameObject.SetActive(true);
        backend.Update(animator, 0);
        Check(Near(Offset(body), 0), "a deactivated object starts its lights again");
        backend.Update(animator, .75f);
        animator.Rebind();
        backend.Update(animator, 0);
        Check(Near(Offset(body), 0), "Rebind starts the lights again");
        animator.speed = 2;
        backend.Update(animator, .3f);
        Check(Near(Offset(body), .5f), "the Animator's speed counts for the lights too");

        foreach (var (weight, blending) in new[] { (0f, 0), (1f, 1) })
        {
            var (other, plain) = Dipp(weight, blending);
            backend.Update(other, .75f);
            Check(Near(Offset(plain), 0), $"no lights at weight {weight}, blending {blending}");
        }

        GD.Print($"[animator-layer] {checks} checks, {failures} failed");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    /// The base contract's controller with a second machine whose default state is not its first.
    static U.RuntimeAnimatorController TwoLayers(float weight, int blending)
    {
        var controller = AnimatorContract.Controller();
        var root = JsonNode.Parse(((JsonElement)controller.source).GetRawText());
        var data = root["m_Controller"];
        var machines = data["m_StateMachineArray"].AsArray();
        var second = machines[0].DeepClone();
        second["data"]["m_DefaultState"] = 1;
        var states = second["data"]["m_StateConstantArray"].AsArray();
        states[1]["data"]["m_BlendTreeConstantArray"][0]["data"]["m_NodeArray"][0]["data"]["m_ClipID"] = 2;
        machines.Add(second);
        JsonNode Layer(int machine, float at, int mode) => new JsonObject { ["data"] = new JsonObject {
            ["m_StateMachineIndex"] = machine, ["m_StateMachineMotionSetIndex"] = 0, ["(int&)m_LayerBlendingMode"] = mode, ["m_DefaultWeight"] = at } };
        data["m_LayerArray"] = new JsonArray(Layer(0, 0, 0), Layer(1, weight, blending)); // Unity stores 0 for the base layer
        controller.source = JsonSerializer.SerializeToElement(root);
        controller.animationClips = controller.animationClips.Append(Lights()).ToArray();
        return controller;
    }

    static U.AnimationClip Lights()
    {
        const int offsetX = 2;
        uint property = unchecked((uint)U.Animator.StringToHash("_MainTex_ST")) & 0x0fffffff;
        var words = new List<uint>();
        for (int i = 0; i < steps.Length; i++)
            words.AddRange(new[] { BitConverter.SingleToUInt32Bits(i * .5f), 1u, 0u, 0u, 0u, 0u, BitConverter.SingleToUInt32Bits(steps[i]) });
        return new U.AnimationClip
        {
            length = Loop, isLooping = true,
            source = JsonSerializer.SerializeToElement(new
            {
                m_ClipBindingConstant = new { genericBindings = new[] { new { path = U.Animator.StringToHash("body"), typeID = 23, customType = 22, isPPtrCurve = 0, attribute = unchecked((int)(property | (uint)offsetX << 28)) } } },
                m_MuscleClip = new { m_Clip = new { data = new
                {
                    m_StreamedClip = new { curveCount = 1, data = words },
                    m_DenseClip = new { m_CurveCount = 0, m_FrameCount = 0, m_SampleRate = 60, m_BeginTime = 0, m_SampleArray = Array.Empty<float>() },
                    m_ConstantClip = new { data = Array.Empty<float>() }
                } } }
            })
        };
    }
}
