// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeRenderHost
{
    HomePlanetPipelines pinholePipelines;
    Dictionary<string, U.Material> pinholeTable;
    readonly List<U.Renderer> pinholeRenderers = new();
    int pinholeMaterialCount, pinholeScan;
    Godot.Viewport.Msaa pinholeMsaa;

    internal static void PreparePinHoleFrame(long deadline)
    {
        if (RenderPipelineWarm.Enabled && !StereoEyes.Enabled &&
            U.RenderHost.Current is NativeRenderHost renderer)
            renderer.PreparePinHolePipelines(deadline);
    }

    void PreparePinHolePipelines(long deadline)
    {
        var work = SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;
        var table = work?.manGame ? work.dicPropMaterial : null;
        // Forward+ pipelines are specific to the pass's sample count: prepare
        // the hole variants at the game camera's MSAA, or the first opening
        // still compiles its draw pipelines.
        var camera = table != null && work.camGame is { Length: > 0 } cameras ? cameras[0] : null;
        if (table != null && !camera) return;
        var msaa = camera ? CameraMsaa(camera) : pinholeMsaa;
        if (!ReferenceEquals(table, pinholeTable) || msaa != pinholeMsaa)
        {
            pinholePipelines?.Dispose();
            pinholePipelines = null;
            pinholeTable = table;
            pinholeMsaa = msaa;
            pinholeMaterialCount = pinholeScan = 0;
            pinholeRenderers.Clear();
        }
        if (table == null) return;
        if (table.Count != pinholeMaterialCount)
        {
            pinholeMaterialCount = table.Count;
            bool hasVariants = false;
            foreach (var material in table.Values)
                if (material.name.StartsWith("Hole", StringComparison.Ordinal) && PinHoleBridge.RejectsMask(material))
                {
                    hasVariants = true;
                    break;
                }
            if (!hasVariants) return;
            pinholePipelines ??= new HomePlanetPipelines(host.RenderRoot, hole: true, msaa: pinholeMsaa);
            pinholePipelines.Begin(() => work.manGame && ReferenceEquals(work.dicPropMaterial, table));
            pinholeRenderers.Clear();
            pinholeRenderers.AddRange(draws.Keys);
            pinholeScan = 0;
        }
        bool combined = !string.IsNullOrEmpty(work.mission?.COMBINE_NAME);
        while (pinholeScan < pinholeRenderers.Count && Stopwatch.GetTimestamp() < deadline)
        {
            var renderer = pinholeRenderers[pinholeScan++];
            if (!renderer) continue;
            var mesh = renderer is U.SkinnedMeshRenderer skin
                ? skin.sharedMesh : renderer.GetComponent<U.MeshFilter>()?.sharedMesh;
            if (mesh?.godotMesh == null || renderer.sharedMaterial is not { } source) continue;
            ReadOnlySpan<char> stem = source.name;
            if (stem.StartsWith("Transparent", StringComparison.Ordinal)) stem = stem["Transparent".Length..];
            else if (stem.StartsWith("Simple", StringComparison.Ordinal)) stem = stem["Simple".Length..];
            int cloneSuffix = stem.IndexOf('(');
            if (cloneSuffix >= 0) stem = stem[..cloneSuffix].TrimEnd();
            var scene = combined ? "" : renderer.gameObject.scene.name;
            if (table.TryGetValue(string.Concat(scene, "Hole", stem), out var hole) && PinHoleBridge.RejectsMask(hole))
                pinholePipelines.Queue(renderer, mesh, 0, hole);
        }
        if (pinholeScan == pinholeRenderers.Count) pinholeRenderers.Clear();
        pinholePipelines?.Frame();
    }
}
