// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Home Planet uses mesh layouts and Standard variants that a material-only
/// warm-up cannot submit. Invisible geometry queues the surface pipelines.
/// Callers that need the specialized pipelines can also request a private draw.
/// It waits for a shader that is still compiling (seconds, with an empty shader
/// cache), so a caller can hold every draw back until the picture stands still.
sealed class HomePlanetPipelines : IDisposable
{
    readonly Node parent;
    readonly bool hole;
    /// The sample count of the cameras that will draw this: it selects the pipelines.
    readonly Viewport.Msaa msaa;
    readonly string tag;
    readonly bool drawSpecializations;
    readonly Func<bool> drawHeld;
    readonly List<(Rid Instance, Rid Skeleton, ShaderMaterial Material)> held = new();
    readonly Queue<(U.Renderer Renderer, U.Mesh Mesh, int Surface, U.Material Source)> queue = new();
    readonly HashSet<(Shader Shader, Mesh.ArrayFormat Format, Mesh.PrimitiveType Primitive, bool Skinned)> submitted = new();
    SubViewport viewport;
    Rid instance, skeleton;
    ShaderMaterial material;
    Func<bool> isActive;
    bool waitingForDraw;
    bool heldDrawn;
    bool queueComplete;
    /// The player has asked for the scene and is waiting: use more of each frame.
    internal bool Awaited;
    internal bool Idle => queue.Count == 0 && !instance.IsValid && held.Count == 0;
    internal int Pending => queue.Count;
    /// Objects submitted invisibly whose private draw hasn't been asked for.
    internal int Undrawn => heldDrawn ? 0 : held.Count;
    internal bool CanWarmCamera => queueComplete && Idle;

    internal HomePlanetPipelines(Node parent, bool hole = false, Viewport.Msaa msaa = Viewport.Msaa.Disabled,
        string tag = null, bool drawSpecializations = true, Func<bool> drawHeld = null)
    {
        this.parent = parent;
        this.hole = hole;
        this.msaa = msaa;
        this.tag = tag ?? (hole ? "prepared-pinhole" : "prepared");
        this.drawSpecializations = drawSpecializations;
        this.drawHeld = drawHeld;
    }

    internal void Begin(Func<bool> active)
    {
        Dispose();
        isActive = active;
    }

    internal void Queue(U.GameObject go)
    {
        foreach (var component in go.components)
        {
            if (component is not U.Renderer renderer) continue;
            var mesh = renderer switch
            {
                U.SkinnedMeshRenderer skin => skin.sharedMesh,
                U.MeshRenderer draw => draw.GetComponent<U.MeshFilter>()?.sharedMesh,
                _ => null,
            };
            if (!mesh || renderer.m_Materials.Length == 0) continue;
            for (int i = 0; i < Math.Min(mesh.subMeshCount, renderer.m_Materials.Length); i++)
            {
                Queue(renderer, mesh, i, renderer.m_Materials[i]);
            }
        }
    }

    internal void Queue(U.Renderer renderer, U.Mesh mesh, int surface, U.Material source)
    {
        if (source && source.shader && source.mainTexture is not U.RenderTexture)
            queue.Enqueue((renderer, mesh, surface, source));
    }

    internal void FinishQueue() => queueComplete = true;

    internal bool Frame()
    {
        if (isActive?.Invoke() != true)
        {
            bool released = instance.IsValid;
            if (isActive != null) Dispose();
            return released;
        }
        if (waitingForDraw)
        {
            // An invisible instance has already let Forward+ enqueue the
            // surface pipelines. This draw only requests the specializations.
            RS.InstanceSetVisible(instance, true);
            viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            waitingForDraw = false;
            return true;
        }
        bool retired = instance.IsValid;
        ReleaseDraw();
        bool drawAll = drawHeld?.Invoke() == true;
        if (held.Count != 0 && queue.Count == 0)
        {
            if (heldDrawn) ReleaseHeld();
            else if (!drawAll || !queueComplete) return false;
            else
            {
                // One render for all of them: the scene may take over in a few frames.
                foreach (var draw in held) RS.InstanceSetVisible(draw.Instance, true);
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                heldDrawn = true;
            }
            return true;
        }
        // Limit per-frame preparation even when many authored renderers
        // share a pipeline. The result animation provides the lead time; a
        // player's Back does not, so an awaited queue (~1,100 renderers, nearly
        // all sharing a submitted pipeline) goes by time instead.
        long end = Awaited || drawAll ? Stopwatch.GetTimestamp() + Stopwatch.Frequency * 8 / 1000 : 0;
        for (int i = 0; (i < 4 || Stopwatch.GetTimestamp() < end) && queue.TryDequeue(out var next); i++)
        {
            var (renderer, sourceMesh, surface, source) = next;
            if (!renderer || !sourceMesh || !source) continue;
            if (MeshBridge.Build(sourceMesh, warm: true) is not ArrayMesh mesh || surface >= mesh.GetSurfaceCount()) continue;
            var shader = MaterialBridge.PipelineShader(source, source.shader.name, source.mainTexture, hole);
            int bones = renderer is U.SkinnedMeshRenderer skin ? skin.bones?.Length ?? 0 : 0;
            if (!submitted.Add((shader, mesh.SurfaceGetFormat(surface), mesh.SurfaceGetPrimitiveType(surface), bones != 0))) continue;

            // The private viewport warms the shader and vertex layout. The
            // live material's uniform values do not select the pipeline.
            material = new ShaderMaterial { Shader = shader };
            instance = RS.InstanceCreate();
            RS.InstanceSetVisible(instance, false);
            RS.InstanceGeometrySetCastShadowsSetting(instance, RS.ShadowCastingSetting.Off);
            var world = drawSpecializations ? (viewport ??= CreateViewport()).FindWorld3D() : parent.GetViewport().FindWorld3D();
            RS.InstanceSetScenario(instance, world.Scenario);
            RS.InstanceSetBase(instance, mesh.GetRid());
            RS.InstanceSetSurfaceOverrideMaterial(instance, surface, material.GetRid());
            if (bones != 0)
            {
                skeleton = RS.SkeletonCreate();
                RS.SkeletonAllocateData(skeleton, bones);
                for (int bone = 0; bone < bones; bone++) RS.SkeletonBoneSetTransform(skeleton, bone, Transform3D.Identity);
                RS.InstanceAttachSkeleton(instance, skeleton);
            }
            if (drawSpecializations)
            {
                var bounds = mesh.GetAabb();
                float scale = 1f / Math.Max(.001f, bounds.Size.Length());
                RS.InstanceSetTransform(instance, new Transform3D(Basis.Identity.Scaled(Vector3.One * scale), -bounds.GetCenter() * scale));
                // Render the private viewport empty first so its initial buffers
                // and queued surfaces are separate from the specialized draw.
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                waitingForDraw = drawHeld == null;
            }
            if (RenderPipelineTrace.Enabled)
                RenderPipelineTrace.SubmitHub(tag, renderer, sourceMesh, surface, source, material);
            if (drawHeld == null) return true;
            held.Add((instance, skeleton, material));
            instance = skeleton = default;
            material = null;
            retired = true;
            if (!drawAll) return true;
        }
        return retired;
    }

    SubViewport CreateViewport()
    {
        var target = new SubViewport
        {
            Size = new Vector2I(64, 64), Msaa3D = msaa, OwnWorld3D = true, UseHdr2D = NativeRenderHost.LinearUi,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
        };
        parent.AddChild(target);
        target.AddChild(new Camera3D
        {
            Position = new Vector3(0, 0, 3), Current = true,
            Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color }
        });
        return target;
    }

    void ReleaseDraw()
    {
        if (!instance.IsValid) return;
        RS.FreeRid(instance);
        if (skeleton.IsValid) RS.FreeRid(skeleton);
        instance = skeleton = default;
        material.Dispose();
        material = null;
    }

    void ReleaseHeld()
    {
        foreach (var draw in held)
        {
            RS.FreeRid(draw.Instance);
            if (draw.Skeleton.IsValid) RS.FreeRid(draw.Skeleton);
            draw.Material.Dispose();
        }
        held.Clear();
        heldDrawn = false;
    }

    public void Dispose()
    {
        ReleaseDraw();
        ReleaseHeld();
        viewport?.QueueFree();
        viewport = null;
        waitingForDraw = false;
        queueComplete = Awaited = false;
        isActive = null;
        queue.Clear();
        submitted.Clear();
    }
}
