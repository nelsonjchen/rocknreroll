// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Debug (`--report-static-stage FRAME`): counts the mesh draws that could be
/// merged per material as static stage geometry. A draw qualifies when it is
/// active with a mesh, is not skinned, has no property block, is not part of a
/// collectable prop (AttachableProp in its parents) or the see-through hole
/// check (BackgroundHole in its parents), uses no transparent material, and its
/// transform did not change between FRAME and FRAME+600. Prints per-material
/// surface counts once.
static class StaticStageReport
{
    static readonly int Frame = Read();
    static int Read()
    {
        var args = LaunchArgs.Get();
        int i = Array.IndexOf(args, "--report-static-stage");
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var f) ? f : -1;
    }
    static Dictionary<RendererBridge, int> versions;

    static bool Transparent(U.Material m)
    {
        if (m == null) return false;
        string name = m.shader?.name ?? "";
        return m.renderQueue >= 2500 || name.Contains("Transparent", StringComparison.OrdinalIgnoreCase) || name.Contains("Add", StringComparison.Ordinal)
            || name.Contains("Particle", StringComparison.OrdinalIgnoreCase) || name is "KatamariShadow" or "MonoHole" or "JungleInside" || name.StartsWith("Stencil", StringComparison.Ordinal);
    }

    public static void Tick(Dictionary<U.Renderer, RendererBridge> draws)
    {
        if (Frame < 0) return;
        long frame = (long)Engine.GetProcessFrames();
        if (frame == Frame)
        {
            versions = new();
            foreach (var draw in draws.Values) versions[draw] = draw.Source.transform.version;
            GD.Print($"[static-stage] sampled {versions.Count} draws at frame {frame}");
        }
        if (frame != Frame + 600 || versions == null) return;
        int total = 0, totalSurfaces = 0;
        var reasons = new Dictionary<string, int>();
        var groups = new Dictionary<U.Material, int>();
        void Reject(string why, int surfaces) => reasons[why] = (reasons.TryGetValue(why, out var n) ? n : 0) + surfaces;
        foreach (var (renderer, draw) in draws)
        {
            if (draw.Disposed || !renderer || draw.PublishedMesh == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            int surfaces = Math.Max(1, draw.SurfaceCount);
            total++; totalSurfaces += surfaces;
            if (renderer is U.SkinnedMeshRenderer) { Reject("skinned", surfaces); continue; }
            if (renderer.GetComponentInParent<AttachableProp>() != null) { Reject("collectable prop", surfaces); continue; }
            if (renderer.GetComponentInParent<BackgroundHole>() != null) { Reject("see-through hole check", surfaces); continue; }
            if (renderer.propertyBlock != null) { Reject("property block", surfaces); continue; }
            if (!versions.TryGetValue(draw, out var v) || v != renderer.transform.version) { Reject("moved or new", surfaces); continue; }
            var materials = renderer.m_Materials;
            if (materials.Any(Transparent)) { Reject("transparent", surfaces); continue; }
            for (int i = 0; i < surfaces; i++)
            {
                var m = i < materials.Length ? materials[i] : null;
                if (m == null) continue;
                groups[m] = (groups.TryGetValue(m, out var n) ? n : 0) + 1;
            }
        }
        // Material sharing estimate: distinct Godot materials against distinct published states.
        var rids = new HashSet<Godot.Material>(); var states = new HashSet<object>(); int unknown = 0, surfacesSeen = 0;
        foreach (var (renderer, draw) in draws)
        {
            if (draw.Disposed || !renderer || draw.PublishedMesh == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            foreach (var material in draw.PublishedResources)
            {
                if (material == null) continue;
                surfacesSeen++; rids.Add(material);
                var state = MaterialBridge.PublishedState(material);
                if (state == null) unknown++; else states.Add(state);
            }
        }
        GD.Print($"[static-stage] materials: {surfacesSeen} surfaces use {rids.Count} Godot materials with {states.Count} distinct published states ({unknown} surfaces with other publication: Standard/Emission/particles)");
        int qualifying = groups.Values.Sum();
        GD.Print($"[static-stage] scene {U.SceneManagement.SceneManager.GetActiveScene().name}: {total} active mesh draws, {totalSurfaces} surfaces; qualifying surfaces {qualifying} in {groups.Count} materials (merged: {groups.Count} draws, {qualifying - groups.Count} fewer)");
        foreach (var (why, n) in reasons.OrderByDescending(p => p.Value)) GD.Print($"[static-stage]   excluded {why}: {n} surfaces");
        foreach (var (m, n) in groups.OrderByDescending(p => p.Value).Take(20)) GD.Print($"[static-stage]   {n,5} x {m.name} ({m.shader?.name})");
        versions = null;
    }
}
