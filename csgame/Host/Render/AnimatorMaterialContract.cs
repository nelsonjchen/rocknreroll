// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Opt-in serialized material-curve, transition and publication checks.
public partial class AnimatorMaterialContract : Node
{
    static U.AnimationClip Clip(int[] components, float[] values, int custom = 22, string property = "_MainTex_ST", bool pointer = false, string path = "")
    {
        uint hash = unchecked((uint)U.Animator.StringToHash(property)) & 0x0fffffff;
        var bindings = new List<object>();
        foreach (int component in components)
            bindings.Add(new { path = U.Animator.StringToHash(path), typeID = 23, customType = custom, isPPtrCurve = pointer ? 1 : 0, attribute = unchecked((int)(hash | ((uint)component << 28))) });
        return new U.AnimationClip
        {
            length = 2, isLooping = true,
            source = JsonSerializer.SerializeToElement(new
            {
                m_ClipBindingConstant = new { genericBindings = bindings },
                m_MuscleClip = new { m_Clip = new { data = new
                {
                    m_StreamedClip = new { curveCount = 0, data = Array.Empty<uint>() },
                    m_DenseClip = new { m_CurveCount = 0, m_FrameCount = 0, m_SampleRate = 30, m_BeginTime = 0, m_SampleArray = Array.Empty<float>() },
                    m_ConstantClip = new { data = values }
                } } }
            })
        };
    }

    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool yes, string message) { checks++; if (!yes) throw new Exception(message); }
            bool Near(float a, float b) => Math.Abs(a - b) < .000001f;
            void Vector(U.Vector4 value, U.Vector4 expected, string message) => Check(
                Near(value.x, expected.x) && Near(value.y, expected.y) && Near(value.z, expected.z) && Near(value.w, expected.w), message);
            var source = new U.Material(U.Shader.Find("CustomStandardTransparent"));
            source.mainTextureScale = new U.Vector2(2, 3);
            source.mainTextureOffset = new U.Vector2(.2f, .4f);
            var go = new U.GameObject("material-curves");
            var renderer = go.AddComponent<U.MeshRenderer>(); renderer.sharedMaterial = source;
            var peer = new U.GameObject("shared-material-peer").AddComponent<U.MeshRenderer>(); peer.sharedMaterial = source;
            var paths = new Dictionary<int, U.Transform> { [0] = go.transform };
            var block = new U.MaterialPropertyBlock(); block.SetFloat("_AlphaRatio", .35f); block.SetFloat("unrelated", 17);
            renderer.SetPropertyBlock(block);
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var backend = new NativeAnimator();
            var curvesOf = typeof(NativeAnimator).GetMethod("CurvesOf", flags);
            var type = typeof(NativeAnimator).GetNestedType("Curves", BindingFlags.NonPublic);
            var apply = type.GetMethod("Apply", flags);
            var clips = new List<U.AnimationClip>();
            object Curves(U.AnimationClip clip) { clips.Add(clip); return curvesOf.Invoke(backend, new object[] { clip }); }
            var curves = Curves(Clip(new[] { 2, 0, 1, 3 }, new[] { .8f, 4f, 6f, .6f }));
            apply.Invoke(curves, new object[] { paths, 0f, .5f, null });
            renderer.GetPropertyBlock(block);
            Vector(block.GetVector("_MainTex_ST"), new U.Vector4(3, 4.5f, .5f, .5f), "Packed Z/X/Y/W channels sample and blend independently");
            Check(Near(block.GetFloat("_AlphaRatio"), .35f) && block.GetFloat("unrelated") == 17, "Existing script overrides survive");
            Check(source.mainTextureScale == new U.Vector2(2, 3) && source.mainTextureOffset == new U.Vector2(.2f, .4f), "Shared material remains unchanged");
            var peerBlock = new U.MaterialPropertyBlock(); peer.GetPropertyBlock(peerBlock);
            Check(peerBlock.isEmpty && ReferenceEquals(peer.sharedMaterial, source), "Unanimated shared-material peer stays isolated");
            var published = (ShaderMaterial)MaterialBridge.Material(source, block);
            Check(published.GetShaderParameter(ShaderUniforms.UvScale).AsVector2() == new Vector2(3, 4.5f), "Published UV scale");
            Check(published.GetShaderParameter(ShaderUniforms.UvOffset).AsVector2() == new Vector2(.5f, .5f), "Published UV offset");
            Check(Near(published.GetShaderParameter(ShaderUniforms.AlphaRatio).AsSingle(), .35f), "Published alpha override");
            published.Dispose();

            foreach (var ignored in new[] { Clip(new[] { 2 }, new[] { 9f }, custom: 0), Clip(new[] { 2 }, new[] { 9f }, property: "_Unknown_ST"), Clip(new[] { 2 }, new[] { 9f }, pointer: true) })
            {
                var before = block.GetVector("_MainTex_ST"); apply.Invoke(Curves(ignored), new object[] { paths, 0f, 1f, null }); renderer.GetPropertyBlock(block);
                Vector(block.GetVector("_MainTex_ST"), before, "Unrecognized material bindings do not alias texture ST");
            }

            renderer.SetPropertyBlock(null);
            var controller = AnimatorContract.Controller();
            controller.animationClips = new[] { Clip(new[] { 2 }, new[] { .8f }), Clip(new[] { 0 }, new[] { 3f }) };
            var animator = go.AddComponent<U.Animator>(); animator.runtimeAnimatorController = controller;
            backend.Play(animator, 1, 0, 0);
            renderer.GetPropertyBlock(block); Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2, 3, .8f, .4f), "Single-channel source pose");
            backend.CrossFade(animator, 2, 1, 0, 0, true); backend.Update(animator, .5f);
            renderer.GetPropertyBlock(block); Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2.5f, 3, .5f, .4f), "Crossfade uses captured destination and bind defaults");
            backend.Update(animator, 0); renderer.GetPropertyBlock(block);
            Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2.5f, 3, .5f, .4f), "Repeated sample has no blend feedback");
            backend.Update(animator, .5f); renderer.GetPropertyBlock(block);
            Vector(block.GetVector("_MainTex_ST"), new U.Vector4(3, 3, .2f, .4f), "Write defaults restore source-only material channel");
            backend.Play(animator, 1, 0, 0); renderer.GetPropertyBlock(block);
            Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2, 3, .8f, .4f), "Immediate transition restores destination-only channel");

            // WORKCAR04_F and TANK01_F contain normal/collected branches
            // with identical model and mesh names beneath one Animator.
            var duplicate = new U.GameObject("duplicate-models");
            U.MeshRenderer Model()
            {
                var model = new U.GameObject("model"); model.transform.SetParent(duplicate.transform, false);
                var tread = new U.GameObject("tread"); tread.transform.SetParent(model.transform, false);
                var result = tread.AddComponent<U.MeshRenderer>(); result.sharedMaterial = source;
                return result;
            }
            var normal = Model(); var collected = Model(); collected.transform.parent.gameObject.SetActive(false);
            var duplicateController = AnimatorContract.Controller();
            duplicateController.animationClips = new[]
            {
                Clip(new[] { 2 }, new[] { .8f }, path: "model/tread"),
                Clip(new[] { 0 }, new[] { 4f }, path: "model/tread")
            };
            var duplicateAnimator = duplicate.AddComponent<U.Animator>(); duplicateAnimator.runtimeAnimatorController = duplicateController;
            backend.Play(duplicateAnimator, 1, 0, 0);
            normal.GetPropertyBlock(block); Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2, 3, .8f, .4f), "Visible first model receives tread animation");
            collected.GetPropertyBlock(block); Check(block.isEmpty, "Inactive duplicate does not steal the binding");
            backend.CrossFade(duplicateAnimator, 2, 1, 0, 0, true); backend.Update(duplicateAnimator, .5f);
            normal.GetPropertyBlock(block); Vector(block.GetVector("_MainTex_ST"), new U.Vector4(3, 3, .5f, .4f), "Duplicate-path fade restores the selected model's defaults");
            normal.transform.parent.gameObject.SetActive(false); collected.transform.parent.gameObject.SetActive(true);
            backend.Play(duplicateAnimator, 1, 0, 0);
            collected.GetPropertyBlock(block); Check(block.isEmpty, "Activation change does not retarget an existing binding");
            normal.SetPropertyBlock(null); backend.Rebind(duplicateAnimator); backend.Play(duplicateAnimator, 1, 0, 0);
            normal.GetPropertyBlock(block); Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2, 3, .8f, .4f), "Inactive first model remains eligible after Rebind");
            collected.GetPropertyBlock(block); Check(block.isEmpty, "Rebind does not choose the active duplicate");
            // A later same-named branch is not a fallback for missing children
            // of the first branch (model/tread no longer exists there).
            normal.transform.name = "other";
            collected.SetPropertyBlock(null); backend.Rebind(duplicateAnimator); backend.Play(duplicateAnimator, 1, 0, 0);
            collected.GetPropertyBlock(block); Check(block.isEmpty, "Duplicate prefix does not merge a later model's descendants");
            collected.transform.parent.SetAsFirstSibling(); backend.Rebind(duplicateAnimator); backend.Play(duplicateAnimator, 1, 0, 0);
            collected.GetPropertyBlock(block); Vector(block.GetVector("_MainTex_ST"), new U.Vector4(2, 3, .8f, .4f), "Explicit Rebind observes new sibling order");

            U.Object.DestroyImmediate(duplicate);
            foreach (var clip in duplicateController.animationClips) U.Object.DestroyImmediate(clip);
            U.Object.DestroyImmediate(duplicateController);
            U.Object.DestroyImmediate(go); U.Object.DestroyImmediate(peer.gameObject); U.Object.DestroyImmediate(source);
            foreach (var clip in clips) U.Object.DestroyImmediate(clip);
            foreach (var clip in controller.animationClips) U.Object.DestroyImmediate(clip);
            U.Object.DestroyImmediate(controller);
            GD.Print("ANIMATOR_MATERIAL_CONTRACT_PASS " + checks);
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
