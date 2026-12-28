// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Gives Forward+ the real VFX shader/geometry combinations ahead of gameplay.
/// Hidden instances let Godot queue its surface pipelines on workers without
/// drawing them or waiting for their first-use ubershaders on the main thread.
sealed class RenderPipelineWarm : IDisposable
{
    internal static readonly bool Enabled = MeshWarm.ShadersEnabled
        && DisplayServer.GetName() != "headless" && RS.GetCurrentRenderingMethod() == "forward_plus";
    readonly Rid scenario;
    readonly Queue<U.Renderer> effects = new();
    readonly Queue<(U.Mesh Mesh, U.Material Material, string Shader)> fades = new();
    readonly HashSet<(Rid Shader, Rid Mesh, bool Instanced)> submitted = new();
    readonly Queue<(Rid Instance, IDisposable Resource, ShaderMaterial Material, ulong Frame)> pending = new();

    internal RenderPipelineWarm(Rid scenario)
    {
        this.scenario = scenario;
        U.SceneManagement.SceneManager.sceneLoaded += QueuePlayerFade;
    }

    // By HUD mount Player.Start has built the Prince and the katamari. At
    // clear Player.Update switches these same meshes to its two fade shaders.
    void QueuePlayerFade(U.SceneManagement.Scene scene, U.SceneManagement.LoadSceneMode mode)
    {
        if (scene.name != "UI_HUD" || !SingletonMonoBehaviour<GlobalWork>.IsGenerated() ||
            !SingletonMonoBehaviour<GlobalManager>.IsGenerated()) return;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        var manager = SingletonMonoBehaviour<GlobalManager>.Instance;
        fades.Clear();
        var queued = new HashSet<(U.Mesh, U.Material, string)>();
        foreach (var player in global.player)
        {
            if (!player) continue;
            foreach (var skin in player.GetComponentsInChildren<U.SkinnedMeshRenderer>(true))
                Queue(skin, skin.sharedMesh, manager.shaderOujiTransparent);
            if (player.katamari && player.katamari.GetComponent<U.MeshRenderer>() is { } ball)
                Queue(ball, ball.GetComponent<U.MeshFilter>()?.sharedMesh, manager.shaderKatamariTransparent);
        }
        void Queue(U.Renderer renderer, U.Mesh mesh, U.Shader shader)
        {
            if (!mesh || !shader) return;
            foreach (var source in renderer.m_Materials)
                if (source && queued.Add((mesh, source, shader.name))) fades.Enqueue((mesh, source, shader.name));
        }
    }

    internal void QueueEffects(ParticleManager manager)
    {
        if (manager.VisualFXMapping != null)
            foreach (var effect in manager.VisualFXMapping)
                if (effect.VisualFXPrefab)
                    foreach (var renderer in effect.VisualFXPrefab.GetComponentsInChildren<U.ParticleSystemRenderer>(true))
                        effects.Enqueue(renderer);
        if (manager.monoTrailObject)
            foreach (var renderer in manager.monoTrailObject.GetComponentsInChildren<U.TrailRenderer>(true))
                effects.Enqueue(renderer);
    }

    internal void QueueEffect(U.Renderer effect) => effects.Enqueue(effect);

    internal void Frame(bool canSubmit)
    {
        ulong frame = Engine.GetProcessFrames();
        while (pending.Count > 0 && pending.Peek().Frame + 2 <= frame) Release();
        if (!canSubmit) return;
        if (fades.TryDequeue(out var fade))
        {
            long fadeMark = U.FrameProfile.Enabled ? U.FrameProfile.Now : 0;
            if (fade.Mesh && MaterialBridge.CreateWarmMaterial(fade.Material, fade.Shader) is { } material)
            {
                // An expression on the Prince's face can first become visible
                // during the clear. Its source mesh is already loaded at HUD mount.
                var geometry = MeshBridge.Build(fade.Mesh, warm: true);
                if (Claim(material.Shader, geometry)) Submit(geometry.GetRid(), null, material);
                else material.Dispose();
            }
            if (fadeMark != 0) U.FrameProfile.Section("warm.fade", fadeMark);
            return;
        }
        if (!effects.TryDequeue(out var effect) || !effect) return;
        long mark = U.FrameProfile.Enabled ? U.FrameProfile.Now : 0;
        if (effect is U.TrailRenderer trail) TrailBridge.PreparePipeline(trail, this);
        else ParticleBridge.PreparePipeline((U.ParticleSystemRenderer)effect, this);
        if (mark != 0) U.FrameProfile.Section(effect is U.TrailRenderer ? "warm.trail" : "warm.particle", mark);
    }

    internal bool Claim(Shader shader, Mesh mesh = null, bool instanced = false) =>
        submitted.Add((shader.GetRid(), mesh?.GetRid() ?? default, instanced));

    internal void Submit(Rid mesh, IDisposable resource, ShaderMaterial material)
    {
        var instance = RS.InstanceCreate();
        RS.InstanceSetVisible(instance, false);
        RS.InstanceGeometrySetCastShadowsSetting(instance, RS.ShadowCastingSetting.Off);
        RS.InstanceSetScenario(instance, scenario);
        RS.InstanceSetBase(instance, mesh);
        RS.InstanceGeometrySetMaterialOverride(instance, material.GetRid());
        pending.Enqueue((instance, resource, material, Engine.GetProcessFrames()));
    }

    void Release()
    {
        var (instance, resource, material, _) = pending.Dequeue();
        RS.FreeRid(instance);
        resource?.Dispose(); // Player fade warm-up borrows the live mesh.
        material.Dispose();
    }

    public void Dispose()
    {
        U.SceneManagement.SceneManager.sceneLoaded -= QueuePlayerFade;
        while (pending.Count > 0) Release();
        fades.Clear();
        effects.Clear();
        submitted.Clear();
    }
}
