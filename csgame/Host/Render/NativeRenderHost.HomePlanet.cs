// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeRenderHost
{
    static readonly bool homePlanetWarmEnabled = RenderPipelineWarm.Enabled &&
        Array.IndexOf(LaunchArgs.Get(), "--no-home-planet-render-warm") < 0;
    HomePlanetPipelines homePlanetPipelines;
    U.Camera preparedHomeCamera;
    Func<bool> homePlanetActive;

    internal static IEnumerable<int> PrepareHomePlanet(IReadOnlyList<U.GameObject> roots, Func<bool> isActive)
    {
        if (!homePlanetWarmEnabled || StereoEyes.Enabled || U.RenderHost.Current is not NativeRenderHost renderer)
            yield break;

        // Give Forward+ the authored surface variants while the outgoing scene
        // plays. A private draw could wait for the ubershader just queued by
        // that submission. The live hub requests its specializations later.
        var pipelines = renderer.homePlanetPipelines ??= new HomePlanetPipelines(renderer.host.RenderRoot, drawSpecializations: false);
        pipelines.Begin(isActive);
        renderer.homePlanetActive = isActive;
        var animator = U.Animator.backend as NativeAnimator;
        var controllers = new HashSet<U.RuntimeAnimatorController>();
        foreach (var root in roots)
        {
            foreach (var transform in root.GetComponentsInChildren<U.Transform>(true))
            {
                var go = transform.gameObject;
                if (go.GetComponent<StartsMover>() is { } starts && starts._cameraMain)
                {
                    EdgeSmoothing.Planet(starts._cameraMain);
                    renderer.preparedHomeCamera = starts._cameraMain;
                    yield return 0;
                }
                if (animator != null && go.GetComponent<U.Animator>() is { } animation)
                {
                    animator.PrepareFirstBinding(animation);
                    if (animation.runtimeAnimatorController is { } controller && controllers.Add(controller))
                        foreach (var clip in controller.animationClips)
                        {
                            animator.PrepareClip(clip);
                            yield return 0;
                        }
                }
                if (go.GetComponent<U.SpriteRenderer>() is { enabled: true } sprite)
                    SpriteBridge.PrepareGeometry(sprite);
                PrepareBuiltinMaterials(go);
                pipelines.Queue(go);
                yield return 0;
            }
        }
        // StartsMover clones unlocked cousins from these already loaded
        // prefabs. Their mesh and shader variants survive the clone.
        if (SingletonMonoBehaviour<GlobalWork>.IsGenerated())
        {
            var work = SingletonMonoBehaviour<GlobalWork>.Instance;
            if (work.objItoko != null && work.siGame?.oujiArray != null)
                for (int i = 0; i < Math.Min(work.objItoko.Length, work.siGame.oujiArray.Length); i++)
                {
                    if (work.siGame.oujiArray[i] != 1 || !work.objItoko[i]) continue;
                    foreach (var transform in work.objItoko[i].GetComponentsInChildren<U.Transform>(true))
                    {
                        PrepareBuiltinMaterials(transform.gameObject);
                        pipelines.Queue(transform.gameObject);
                        yield return 0;
                    }
                }
        }
        pipelines.FinishQueue();
    }

    static void PrepareBuiltinMaterials(U.GameObject go)
    {
        foreach (var component in go.components)
            if (component is U.MeshRenderer or U.SkinnedMeshRenderer && component is U.Renderer renderer &&
                renderer.propertyBlock == null)
                foreach (var material in renderer.m_Materials)
                    MaterialBridge.PrepareBuiltinLayer(material, go.layer);
    }

    static bool CanWarmHomeCamera(U.Camera camera) =>
        camera.targetTexture == null && camera.clearFlags == U.CameraClearFlags.Color;

    internal static bool HomePlanetRenderReady()
    {
        if (!homePlanetWarmEnabled || StereoEyes.Enabled || U.RenderHost.Current is not NativeRenderHost renderer)
            return true;
        if (renderer.homePlanetPipelines is { } pipelines) pipelines.Awaited = true;
        return renderer.homePlanetPipelines is { CanWarmCamera: true } &&
            (renderer.preparedHomeCamera is not { } camera || !CanWarmHomeCamera(camera) ||
                renderer.views.ContainsKey(camera));
    }

    internal static bool CameraPreparationReady(PreparedCameraPasses passes) => passes == null ||
        U.RenderHost.Current is not NativeRenderHost renderer || !renderer.cameraPassPreparations.Contains(passes);

    bool PrepareHomePlanetRenderFrame()
    {
        var source = preparedHomeCamera;
        if (source != null)
        {
            if (source.gameObject.scene.IsValid())
            {
                preparedHomeCamera = null; // The normal camera path now owns the view.
                homePlanetActive = null;
            }
            else if (homePlanetActive?.Invoke() != true)
            {
                if (views.Remove(source, out var unused)) unused.Dispose();
                preparedHomeCamera = null;
                homePlanetActive = null;
            }
            else if (homePlanetPipelines.CanWarmCamera && !views.ContainsKey(source) &&
                CanWarmHomeCamera(source))
            {
                // Allocate the actual camera's render textures at their final
                // size while the outgoing scene plays. The hidden camera sees
                // no layers until the original scene activates it.
                var view = CreateView(source, hidden: true);
                WarmCameraView(view, source);
                if (RenderPipelineTrace.Enabled)
                    GD.Print($"[hub-viewport-prepared] frame={Engine.GetProcessFrames()} size={view.LastSize} msaa={view.LastMsaa}");
                return true; // Submit the full-size allocation on its own frame.
            }
        }
        else if (homePlanetActive?.Invoke() != true) homePlanetActive = null;
        return homePlanetPipelines?.Frame() == true;
    }
}
