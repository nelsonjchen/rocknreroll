// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeRenderHost
{
    // Detached scene preparation used to build the mesh and shader resources,
    // but Forward+ still first saw each mesh/material layout in the visible
    // mount frame. Keep a small private viewport per prepared scene so that
    // submission (and its driver pipeline compilation) happens while the
    // outgoing scene is still on screen.
    readonly List<PreparedScenePipelines> scenePipelinePreparations = new();

    internal sealed class PreparedScenePipelines : IDisposable
    {
        readonly NativeRenderHost host;
        readonly Func<bool> loading;
        HomePlanetPipelines pipelines;
        bool disposed;

        PreparedScenePipelines(NativeRenderHost host, Func<bool> loading)
        {
            this.host = host;
            this.loading = loading;
        }

        // Walk the detached hierarchy (inactive objects too: the scene can
        // switch them on later) one object per step, under the scene
        // preparation budget. The private viewport matches the sample count of
        // the cameras that will draw the scene, which selects the Forward+ render pass.
        internal IEnumerable<int> Queue(IReadOnlyList<U.GameObject> roots)
        {
            var drawn = new List<(U.Renderer Renderer, U.Mesh Mesh, int Surface, U.Material Material)>();
            var unique = new HashSet<(U.Mesh, int, U.Material, bool)>();
            var samples = new SceneSamples();
            var branches = new Stack<U.GameObject>();
            foreach (var root in roots) branches.Push(root);
            while (branches.TryPop(out var go))
            {
                if (disposed) yield break;
                foreach (var component in go.components)
                {
                    samples.See(component);
                    if (component is not U.Renderer renderer || renderer.m_Materials.Length == 0) continue;
                    var mesh = renderer switch
                    {
                        U.SkinnedMeshRenderer skin => skin.sharedMesh,
                        U.MeshRenderer => go.GetComponent<U.MeshFilter>()?.sharedMesh,
                        _ => null,
                    };
                    if (!mesh) continue;
                    // Many authored renderers share a mesh and material; one
                    // submission covers them (the pipeline also ignores bones' count).
                    bool skinned = renderer is U.SkinnedMeshRenderer;
                    for (int i = 0; i < Math.Min(mesh.subMeshCount, renderer.m_Materials.Length); i++)
                        if (unique.Add((mesh, i, renderer.m_Materials[i], skinned)))
                            drawn.Add((renderer, mesh, i, renderer.m_Materials[i]));
                }
                foreach (var child in go.transform.children) branches.Push(child.gameObject);
                yield return 0;
            }
            if (disposed) yield break;
            pipelines = new HomePlanetPipelines(host.host.RenderRoot, msaa: samples.Count(mission: loading != null), tag: "prepared-scene", drawHeld: loading);
            pipelines.Begin(static () => true);
            foreach (var (renderer, mesh, surface, material) in drawn) pipelines.Queue(renderer, mesh, surface, material);
            pipelines.FinishQueue();
        }

        /// Its load has begun: what is held goes with the other scenes' in one frame.
        internal bool Loading => loading?.Invoke() == true;
        internal bool Ready => disposed || pipelines is { CanWarmCamera: true };
        internal bool Frame() => !disposed && pipelines != null && pipelines.Frame();

        // Once the original scene owns its renderers, it owns all future
        // presentation. The hidden viewport only exists to prime Forward+.
        // The original loads synchronously (UI_Star: OujiStarCharacter and
        // ResultController call SceneManager.LoadScene), so activation never
        // waits for this work; whatever has not drained is dropped.
        internal void Activate()
        {
            if (MaterialBridge.TraceCompiles)
                GD.Print($"[scene-pipelines] at activation: {(pipelines == null ? "walk unfinished" : $"{pipelines.Pending} queued, {pipelines.Undrawn} undrawn, idle {pipelines.Idle}")} frame {Engine.GetProcessFrames()}");
            Dispose();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            host.scenePipelinePreparations.Remove(this);
            pipelines?.Dispose();
        }

        // `loading`: a mission's scenes are prepared while the King talks, where
        // a draw that waits for its shader stops the picture. Theirs are held
        // until the load begins, behind the loading picture.
        internal static PreparedScenePipelines Create(Func<bool> loading = null)
        {
            if (!RenderPipelineWarm.Enabled || StereoEyes.Enabled || U.RenderHost.Current is not NativeRenderHost renderer)
                return null;
            var preparation = new PreparedScenePipelines(renderer, loading);
            renderer.scenePipelinePreparations.Add(preparation);
            return preparation;
        }
    }

    /// The sample count of the cameras that will draw a prepared scene. A mission's stage and props have no camera:
    /// the game's draws them, from GameMain, which is built after them (a Retry and a talk cut short don't wait for it).
    internal struct SceneSamples
    {
        bool cameras, game;
        Viewport.Msaa own;

        internal void See(U.Component component)
        {
            if (component is SetupRenderTexture) game = true;
            if (component is not U.Camera camera) return;
            cameras = true;
            if (camera.enabled && CameraMsaa(camera) > own) own = CameraMsaa(camera);
        }

        internal readonly Viewport.Msaa Count(bool mission) =>
            mission && (game || !cameras) ? Msaa(EdgeSmoothing.NextStage(StereoTarget(), U.QualitySettings.antiAliasing)) : own;
    }

    bool PrepareScenePipelinesFrame()
    {
        // One hidden submission per frame. A preparation still walking its
        // hierarchy has nothing queued yet and does not hold up the others.
        // The scenes of a mission that is loading mount one per frame: all go at once.
        bool submitted = false;
        foreach (var preparation in scenePipelinePreparations)
        {
            if (preparation.Ready) continue;
            if (preparation.Frame())
            {
                submitted = true;
                if (!preparation.Loading) break;
            }
        }
        return submitted;
    }
}
