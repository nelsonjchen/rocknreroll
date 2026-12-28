// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Opt-in alongside --profile-frames. Correlates first submissions with Godot's
/// cumulative pipeline monitors and the render interval in FrameTimeline.
static class RenderPipelineTrace
{
    internal static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--trace-render-pipelines") >= 0;
    static readonly HashSet<(string Kind, string Mesh, string Material, string Texture, ulong Shader)> seen = new();
    static readonly HashSet<(string Kind, ulong Mesh, int Surface, string Material, string Texture, ulong Shader)> hubSeen = new();
    static readonly RS.RenderingInfo[] monitors =
    {
        RS.RenderingInfo.PipelineCompilationsCanvas,
        RS.RenderingInfo.PipelineCompilationsMesh,
        RS.RenderingInfo.PipelineCompilationsSurface,
        RS.RenderingInfo.PipelineCompilationsDraw,
        RS.RenderingInfo.PipelineCompilationsSpecialization,
    };
    static readonly ulong[] counts = new ulong[monitors.Length];
    static readonly ulong[] deltas = new ulong[monitors.Length];
    static ulong textureBytes, bufferBytes;

    internal static void Submit(string kind, U.Component component, string mesh, U.Material source, U.Texture texture, Material material)
    {
        var name = source?.name ?? "";
        var textureName = texture?.name ?? "";
        var shader = (material as ShaderMaterial)?.Shader?.GetRid().Id ?? 0;
        if (seen.Add((kind, mesh, name, textureName, shader)))
            GD.Print($"[render-submit] frame={Engine.GetProcessFrames()} kind={kind} object={component.name} mesh={mesh} material={name} texture={textureName} shader={source?.shader?.name} rid={shader}");
    }

    internal static void SubmitHub(string kind, U.Renderer renderer, U.Mesh mesh, int surface, U.Material source, Material material)
    {
        var geometry = mesh.godotMesh;
        var block = renderer.propertyBlock;
        var texture = block?.properties.TryGetValue(U.Shader.PropertyToID("_MainTex"), out var value) == true
            ? value as U.Texture : source?.mainTexture;
        string textureName = texture?.name ?? "";
        string materialName = source?.name ?? "";
        ulong meshRid = geometry.GetRid().Id;
        ulong shader = (material as ShaderMaterial)?.Shader?.GetRid().Id ?? 0;
        if (hubSeen.Add((kind, meshRid, surface, materialName, textureName, shader)))
        {
            var format = (geometry as ArrayMesh)?.SurfaceGetFormat(surface);
            GD.Print($"[hub-submit] frame={Engine.GetProcessFrames()} kind={kind} object={renderer.name} mesh={mesh.name} meshRid={meshRid} surface={surface} format={format:X} material={materialName} texture={textureName} shader={source?.shader?.name} rid={shader}");
        }
    }

    internal static void EndFrame(double renderMs)
    {
        bool compiled = false;
        for (int i = 0; i < monitors.Length; i++)
        {
            ulong total = RS.GetRenderingInfo(monitors[i]);
            deltas[i] = total - counts[i];
            counts[i] = total;
            compiled |= deltas[i] != 0;
        }
        ulong textures = RS.GetRenderingInfo(RS.RenderingInfo.TextureMemUsed);
        ulong buffers = RS.GetRenderingInfo(RS.RenderingInfo.BufferMemUsed);
        long newTextures = (long)textures - (long)textureBytes;
        long newBuffers = (long)buffers - (long)bufferBytes;
        textureBytes = textures;
        bufferBytes = buffers;
        if (compiled || renderMs >= 24 || newTextures >= 1_048_576 || newBuffers >= 1_048_576)
            GD.Print($"[render-pipelines] frame={Engine.GetProcessFrames()} render={renderMs:0.0} canvas={deltas[0]} mesh={deltas[1]} surface={deltas[2]} draw={deltas[3]} specialization={deltas[4]} textureBytes={newTextures} bufferBytes={newBuffers} calls={RS.GetRenderingInfo(RS.RenderingInfo.TotalDrawCallsInFrame)}");
    }
}
