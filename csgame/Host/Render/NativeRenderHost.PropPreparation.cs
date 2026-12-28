// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using DefineEnum;
using Godot;
using U = UnityEngine;
using UManagement = UnityEngine.SceneManagement;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeRenderHost
{
    readonly Queue<RendererBridge> hiddenIntroDraws = new();
    readonly HashSet<AttachableProp> preparedIntroProps = new();
    readonly Dictionary<U.Renderer, RendererBridge> dormantIntroDraws = new();
    readonly Queue<U.AnimationClip> introClips = new();
    readonly HashSet<U.RuntimeAnimatorController> introControllers = new();
    HomePlanetPipelines introPropPipelines;
    U.UI.Text introCaption;
    int introCaptionPixels;

    public static void PrepareCaptionFont(U.UI.Text caption)
    {
        if (caption && U.RenderHost.Current is NativeRenderHost renderer)
        {
            renderer.introCaption = caption;
            renderer.introCaptionPixels = caption.resizeTextMaxSize;
        }
    }

    void PrepareCaptionFont()
    {
        if (!introCaption || !introCaption.gameObject.scene.IsValid() || introCaption.font?.godotFont is not { } font)
        {
            introCaption = null;
            return;
        }
        // Raster size depends on the current viewport. Spend only a short
        // slice warming the authored range; other sizes still use live metrics.
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
        while (introCaptionPixels > 0 && Stopwatch.GetTimestamp() < deadline)
            NativeTextLayout.PrepareHeight(font, introCaptionPixels--);
        if (introCaptionPixels <= 0) introCaption = null;
    }

    void QueueHiddenIntroDraw(RendererBridge draw)
    {
        if (!MeshWarm.ShadersEnabled || UManagement.SceneManager.IsUnloading ||
            !SingletonMonoBehaviour<GlobalWork>.IsGenerated()) return;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (IsIntro(work) && draw.Prop is { isSetup: false })
            hiddenIntroDraws.Enqueue(draw);
    }

    static bool IsIntro(GlobalWork work) => work?.u8State is
        GAMEINFO_STATE.GAMEINFO_STATE_PLAYDEMO or GAMEINFO_STATE.GAMEINFO_STATE_DEMO;

    void PrepareHiddenIntroDraws()
    {
        if (introCaption is not null) PrepareCaptionFont();
        if (hiddenIntroDraws.Count == 0 && introPropPipelines == null && preparedIntroProps.Count == 0 &&
            dormantIntroDraws.Count == 0) return;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (!IsIntro(work))
        {
            hiddenIntroDraws.Clear();
            preparedIntroProps.Clear();
            introClips.Clear();
            introControllers.Clear();
            introPropPipelines?.Dispose();
            introPropPipelines = null;
            if (work?.u8State is GAMEINFO_STATE.GAMEINFO_STATE_GAMECLEAR or GAMEINFO_STATE.GAMEINFO_STATE_GAMEOVER or
                GAMEINFO_STATE.GAMEINFO_STATE_VS_RESULT or GAMEINFO_STATE.GAMEINFO_STATE_VS_EXIT or
                GAMEINFO_STATE.GAMEINFO_STATE_1P_EXIT or GAMEINFO_STATE.GAMEINFO_STATE_EXIT)
                RetireDormantIntroDraws();
            return;
        }
        if (work.dicPropMaterial is not { } materials || work.mission == null) return;
        if (hiddenIntroDraws.Count == 0 && introClips.Count == 0 && introPropPipelines?.Idle != false)
        {
            introPropPipelines?.Dispose();
            introPropPipelines = null;
            return;
        }
        if (hiddenIntroDraws.Count != 0 && introPropPipelines == null && RenderPipelineWarm.Enabled &&
            work.camGame is { Length: > 0 } cameras && cameras[0] is { } camera && camera)
        {
            introPropPipelines = new HomePlanetPipelines(host.RenderRoot, msaa: CameraMsaa(camera), tag: "prepared-prop");
            introPropPipelines.Begin(() => IsIntro(work));
        }
        if (introPropPipelines?.Frame() == true) return;

        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
        var animator = U.Animator.backend as NativeAnimator;
        while (Stopwatch.GetTimestamp() < deadline && hiddenIntroDraws.TryDequeue(out var draw))
        {
            if (draw.Disposed || draw.Source.isVisible || draw.Prop is not { isSetup: false } prop) continue;
            string scope = work.mission.COMBINE_NAME.Length == 0 ? prop.gameObject.scene.name : string.Empty;
            PrepareHiddenDraw(draw, materials, scope);
            if (!preparedIntroProps.Add(prop)) continue;
            if (prop.anim && animator != null) PrepareIntroAnimator(animator, prop.anim);
            PrepareDormantDraws(prop.transform, materials, scope);
        }
        while (Stopwatch.GetTimestamp() < deadline && introClips.TryDequeue(out var clip))
            if (clip) animator?.PrepareClip(clip);
    }

    void PrepareIntroAnimator(NativeAnimator animator, U.Animator model)
    {
        animator.PrepareFirstBinding(model);
        var controller = model.runtimeAnimatorController;
        if (!controller || !introControllers.Add(controller)) return;
        if (controller is U.AnimatorOverrideController overrides)
        {
            if (overrides.runtimeAnimatorController is { } original)
                foreach (var clip in original.animationClips)
                    if (clip) introClips.Enqueue(overrides[clip]);
        }
        else
            foreach (var clip in controller.animationClips) introClips.Enqueue(clip);
    }

    void PrepareDormantDraws(U.Transform branch, Dictionary<string, U.Material> materials, string scope)
    {
        foreach (var component in branch.gameObject.components)
        {
            if (component is not (U.MeshRenderer or U.SkinnedMeshRenderer)) continue;
            var renderer = (U.Renderer)component;
            if (!renderer || renderer.isVisible || draws.ContainsKey(renderer) ||
                stagedDraws.ContainsKey(renderer) || dormantIntroDraws.ContainsKey(renderer)) continue;
            var draw = new RendererBridge(renderer, scenario, staged: true);
            dormantIntroDraws.Add(renderer, draw);
            PrepareHiddenDraw(draw, materials, scope);
        }
        foreach (var child in branch.children)
            if (!child.GetComponent<AttachableProp>()) PrepareDormantDraws(child, materials, scope);
    }

    void RetireDormantIntroDraws()
    {
        // A finish sequence also gives unused intro variants a chance to leave
        // before the stage unload. The normal enable path can recreate any
        // variant that subsequently becomes visible.
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
        foreach (var (renderer, draw) in dormantIntroDraws)
        {
            dormantIntroDraws.Remove(renderer);
            draw.Dispose(retiredDraws);
            if (Stopwatch.GetTimestamp() >= deadline) break;
        }
    }

    void PrepareHiddenDraw(RendererBridge draw, Dictionary<string, U.Material> materials, string scope)
    {
        var renderer = draw.Source;
        if (renderer.sharedMaterial is not { } material || !material) return;
        if (PropMaterialLookup.TryFind(materials, scope, material.name, out var stageMaterial))
            material = stageMaterial;
        var mesh = renderer is U.SkinnedMeshRenderer skin
            ? skin.sharedMesh : renderer.GetComponent<U.MeshFilter>()?.sharedMesh;
        if (!material || !mesh) return;

        introPropPipelines?.Queue(renderer, mesh, 0, material);
        if (PropMaterialLookup.TryFindVariant(materials, scope, "Get", material.name, renderer is U.SkinnedMeshRenderer, out var collected))
            introPropPipelines?.Queue(renderer, mesh, 0, collected);
        if (!material.name.StartsWith("Simple", StringComparison.Ordinal) &&
            PropMaterialLookup.TryFindVariant(materials, scope, "Simple", material.name, renderer is U.SkinnedMeshRenderer, out var simple))
        {
            material = simple;
            introPropPipelines?.Queue(renderer, mesh, 0, material);
        }
        if (!draw.Shown) draw.PrepareSurfaces(material);
    }

    // Keep the root assignment and descendant traversal order used by Define.SetLayer.
    public static void SetDescendantLayers(U.Transform parent, int layer)
    {
        foreach (var child in parent.children)
        {
            if (child) child.gameObject.layer = layer;
            SetDescendantLayers(child, layer);
        }
    }
}
