// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Change-driven mesh-draw flush. A draw whose last Flush published nothing and
/// ended settled (inactive, no mesh, or unchanged surfaces: RendererBridge.Quiet)
/// is not visited again until something it reads changes:
/// - its renderer (materials, property block, enabled, sorting, forceRenderingOff),
///   its MeshFilter's mesh or its game object's layer wake it directly
///   (Renderer.hostWake); activation and re-enabling come through the host's
///   ComponentEnabled/Disabled;
/// - a material it uses changes (Material.HostChanged), or any texture's Godot
///   resource is replaced (then every watched material is rechecked);
/// - the shared publication state (MaterialBridge.Epoch) or the layer plan
///   changes: every draw is visited;
/// - its world scale changes: only its size-cull range is refreshed, when its
///   transform syncs.
/// Skinned and property-block renderers, and those with per-surface lighting,
/// never settle and are visited every frame, as before. The output is the same
/// as visiting every draw: `--no-draw-skip` (debug/test) visits every draw, and
/// `--verify-draw-skip` also flushes every skipped draw and logs any that would
/// have published something.
sealed class DrawSchedule
{
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-draw-skip") < 0;
    public static readonly bool Verify = Array.IndexOf(LaunchArgs.Get(), "--verify-draw-skip") >= 0;
    readonly List<RendererBridge> visit = new();
    sealed class Watch
    {
        public U.Material Material; public int Version; public object Texture, GodotTexture;
        public readonly HashSet<RendererBridge> Users = new();
        public bool Changed()
        {
            var tex = Material.MainTextureFast;
            if (Version == Material.version && ReferenceEquals(Texture, tex) && ReferenceEquals(GodotTexture, tex?.godotTexture)) return false;
            Record(); return true;
        }
        public void Record() { var tex = Material.MainTextureFast; Version = Material.version; Texture = tex; GodotTexture = tex?.godotTexture; }
    }
    readonly Dictionary<U.Material, Watch> watches = new();
    readonly List<Watch> watchList = new();
    int epoch = int.MinValue, cullExempt = int.MinValue, routes = int.MinValue;
    readonly uint[] layers = new uint[32];
    /// Draws flushed in the last frame, for --profile-frames.
    public int Visited, Settled;
    /// Frames that visited every draw, and draws visited, since the last profile report.
    public int WakeAllFrames, VisitsTotal, EpochPolls;
    public int Materials => watchList.Count;

    public DrawSchedule() { U.Material.HostChanged = MaterialChanged; }
    void MaterialChanged(U.Material material)
    {
        if (watches.TryGetValue(material, out var watch)) foreach (var user in watch.Users) user.Wake();
    }
    int godotEpoch = int.MinValue;
    public void Add(RendererBridge draw) { draw.Schedule = this; draw.Source.hostWake = draw; Visit(draw); }
    public void Visit(RendererBridge draw)
    {
        if (draw.Listed || draw.Disposed) return;
        draw.Listed = true; visit.Add(draw);
    }
    public void Forget(RendererBridge draw)
    {
        foreach (var material in draw.Watching)
            if (material != null && watches.TryGetValue(material, out var watch) && watch.Users.Remove(draw) && watch.Users.Count == 0)
            { watches.Remove(material); watchList.Remove(watch); }
        draw.Watching = Array.Empty<U.Material>();
    }

    /// Flush the draws that may have changed. `all`: every live draw, for waking all.
    public void Flush(Dictionary<U.Renderer, RendererBridge> all, Func<int, uint> layer, U.Light[] lights, Func<int, Godot.Rid> route, int routeVersion)
    {
        bool wakeAll = !Enabled || epoch != MaterialBridge.Epoch || cullExempt != SizeCull.ExemptVersion;
        bool routesChanged = routes != routeVersion;
        uint changedLayers = 0;
        epoch = MaterialBridge.Epoch; cullExempt = SizeCull.ExemptVersion; routes = routeVersion;
        for (int i = 0; i < layers.Length; i++)
        {
            uint mask = layer(i);
            if (layers[i] != mask) { layers[i] = mask; changedLayers |= 1u << i; }
        }
        // Material changes wake their users as they happen; a replaced Godot
        // texture (rare: loads, resized targets) rechecks every watched material.
        if (godotEpoch != U.Texture.GodotEpoch)
        {
            godotEpoch = U.Texture.GodotEpoch; EpochPolls++;
            foreach (var watch in watchList)
                if (watch.Changed()) foreach (var user in watch.Users) user.Wake();
        }
        if (wakeAll || changedLayers != 0 || routesChanged)
        {
            if (wakeAll) WakeAllFrames++;
            foreach (var draw in all.Values)
            {
                int sourceLayer = draw.Source.gameObject.layer & 31;
                if (!wakeAll && (changedLayers & (1u << sourceLayer)) == 0 &&
                    (!routesChanged || route(sourceLayer) == draw.Scenario)) continue;
                if (draw.Batch != null) PropBatcher.Leave(draw);
                draw.Quiet = false;
                Visit(draw);
            }
        }
        int kept = 0, settled = 0, count = visit.Count;
        for (int i = 0; i < count; i++)
        {
            var draw = visit[i];
            if (draw.Disposed) { draw.Listed = false; continue; }
            int unityLayer = draw.Source.gameObject.layer;
            draw.UseScenario(route(unityLayer));
            draw.Flush(layers[draw.Source.gameObject.layer & 31], lights);
            if (draw.Quiet && Enabled) { draw.Listed = false; settled++; Settle(draw); PropBatcher.Settled(draw, draw.Source.transform); }
            else visit[kept++] = draw;
        }
        visit.RemoveRange(kept, count - kept);
        Visited = count; Settled = settled; VisitsTotal += count;
    }

    // Watch the materials a settled draw reads, so a change to one wakes it.
    void Settle(RendererBridge draw)
    {
        var materials = draw.Source.m_Materials;
        bool same = materials.Length == draw.Watching.Length;
        for (int i = 0; same && i < materials.Length; i++) same = ReferenceEquals(materials[i], draw.Watching[i]);
        if (same) return;
        Forget(draw);
        draw.Watching = (U.Material[])materials.Clone();
        foreach (var material in draw.Watching)
        {
            if (material == null) continue;
            if (!watches.TryGetValue(material, out var watch))
            {
                watches[material] = watch = new Watch { Material = material };
                watch.Record(); watchList.Add(watch);
            }
            watch.Users.Add(draw);
        }
    }

    /// Debug (--verify-draw-skip): flush every draw that was skipped this frame
    /// and report any that published or did not stay settled.
    public void VerifySkipped(Dictionary<U.Renderer, RendererBridge> all, U.Light[] lights)
    {
        foreach (var draw in all.Values)
        {
            if (draw.Listed || !draw.Quiet) continue;
            int before = draw.Publishes;
            draw.Flush(layers[draw.Source.gameObject.layer & 31], lights);
            if (draw.Publishes != before || !draw.Quiet)
                Godot.GD.Print($"[draw-skip] MISSED {draw.Source.name} published={draw.Publishes - before} settled={draw.Quiet} frame={Godot.Engine.GetProcessFrames()}");
            if (!draw.Quiet) Visit(draw);
            else Settle(draw);
        }
    }
}
