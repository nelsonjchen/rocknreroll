// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    bool dormantPrewarm;
    int preparedRevision = -1;

    internal static bool ActiveUnder(U.GameObject root, U.GameObject child)
    {
        var t = child.transform;
        while (t != root.transform && t.gameObject.activeSelf) t = t.parent;
        return t == root.transform;
    }

    // Prepare the authored inactive GameOver branch without enabling any of
    // its GameObjects or sending playback callbacks. The King still controls
    // when it appears.
    internal static IEnumerable<int> PrepareRain(U.GameObject root, Func<U.ParticleSystem, ParticleBridge> register,
        Action<Godot.Mesh> warmTrail, RenderPipelineWarm pipelineWarm)
    {
        var group = new List<ParticleBridge>();
        foreach (var particle in root.GetComponentsInChildren<U.ParticleSystem>(true))
        {
            if (!ActiveUnder(root, particle.gameObject)) continue;
            var bridge = register(particle);
            bridge.dormantPrewarm = true;
            bridge.trails?.WarmMaterial();
            if (pipelineWarm != null && particle.GetComponent<U.ParticleSystemRenderer>() is { } renderer)
                PreparePipeline(renderer, pipelineWarm);
            group.Add(bridge);
            yield return 0;
        }
        foreach (var bridge in group)
            if (bridge.system.m_Main is { prewarm: true, loop: true, playOnAwake: true } &&
                !bridges.GetOrCreateValue(bridge.system).SubEmitter)
                foreach (var step in bridge.Prewarm()) yield return step;
        foreach (var bridge in group)
        {
            if (bridge.trails != null)
            {
                foreach (var step in bridge.trails.PrepareStorage()) yield return step;
                if (warmTrail != null && bridge.trails.WarmMesh is { } mesh)
                {
                    warmTrail(mesh);
                    // Let the offscreen viewport submit one trail pipeline per frame.
                    yield return 1;
                }
            }
            bridge.preparedRevision = bridge.system.playbackRevision + (bridge.system.isStopped && bridge.system.m_Main.playOnAwake ? 1 : 0);
            yield return 0;
        }
    }

    // Unity's looping prewarm covers the longest particle life, not one cycle, so the
    // first frame is as full as any later one. Its clock starts where it will end at the start of a cycle. Integrate the
    // source simulation, collisions and trail history without publishing GPU
    // buffers for intermediate steps or running gameplay callbacks.
    const float LongLife = 10, LongestPrewarm = 1000;
    IEnumerable<int> Prewarm()
    {
        float duration = system.m_Main.duration;
        if (!float.IsFinite(duration) || duration <= 0) yield break;
        var group = new List<(ParticleBridge Bridge, float Start)>();
        var visited = new HashSet<ParticleBridge>();
        void Collect(ParticleBridge bridge)
        {
            if (!visited.Add(bridge) || !(bridge.dormantPrewarm || bridge.system.gameObject.activeInHierarchy) || bridge.system.isPaused) return;
            group.Add((bridge, bridge.system.time));
            bridge.ResetPlayback();
            bridge.prewarmRevision = bridge.revision;
            bridge.system.time = 0;
            foreach (var child in bridge.collisionEmitters)
                if (bridges.TryGetValue(child, out var reference) && reference.Bridge is { } emitter) Collect(emitter);
        }
        Collect(this);
        float length = 0;
        foreach (var (bridge, _) in group)
        {
            var life = bridge.system.m_Main.startLifetime;
            length = Math.Max(length, Math.Max(life.Evaluate(0, 0), life.Evaluate(0, 1)));
        }
        if (!(length > 0)) yield break;
        length = Math.Min(length, LongestPrewarm);
        float begin = Math.Max(0, MathF.Ceiling(length / duration) * duration - length);
        if (begin > 0) foreach (var (bridge, _) in group) bridge.system.time = bridge.publishedTime = begin;
        float interval = U.Time.fixedDeltaTime;
        if (!float.IsFinite(interval) || interval <= 0) interval = .02f;
        int steps = Math.Max(1, (int)Math.Ceiling(length / interval));
        float elapsed = 0;
        bool trace = MaterialBridge.TraceCompiles;
        long simulateTicks = 0, trailTicks = 0, totalCollisionTicks = 0;
        int totalCasts = 0;
        for (int i = 0; i < steps; i++)
        {
            // The Home Planet's stars live 1000 s and stand still: once all are there, more steps change nothing.
            if (length > LongLife && system.particleCount >= system.m_Main.maxParticles) break;
            float end = Math.Min(length, (i + 1) * interval);
            float dt = end - elapsed;
            elapsed = end;
            foreach (var (bridge, _) in group)
            {
                long mark = trace ? Stopwatch.GetTimestamp() : 0;
                traceCollide = trace;
                collideTicks = 0;
                collideCasts = 0;
                try { bridge.Simulate(dt); }
                finally { traceCollide = false; }
                if (trace)
                {
                    long now = Stopwatch.GetTimestamp();
                    simulateTicks += now - mark;
                    mark = now;
                    totalCollisionTicks += collideTicks;
                    totalCasts += collideCasts;
                }
                bridge.trails?.Sample(bridge.SimulationTransform(), bridge.ParticleSize);
                if (trace) trailTicks += Stopwatch.GetTimestamp() - mark;
                if (dormantPrewarm) yield return 0;
            }
        }
        if (trace)
        {
            double ms = 1000.0 / Stopwatch.Frequency;
            Godot.GD.Print($"[hitch] particle prewarm {system.name} ({group.Count} systems, {steps} steps): simulate {simulateTicks * ms:0.0} ms (collision {totalCasts} casts {totalCollisionTicks * ms:0.0} ms), trails {trailTicks * ms:0.0} ms, {string.Join(",", group.ConvertAll(g => g.Bridge.system.name + ":" + g.Bridge.system.particleCount))} frame {Godot.Engine.GetProcessFrames()}");
        }
        // Keep the public playback clocks at their original phase. History and
        // future child bursts move with them, so samples expire normally.
        foreach (var (bridge, start) in group)
        {
            float offset = start - bridge.system.time;
            bridge.system.time = start;
            bridge.publishedTime += offset;
            bridge.trails?.ShiftTime(offset);
            for (int i = 0; i < bridge.scheduled.Count; i++)
            {
                var e = bridge.scheduled[i];
                bridge.scheduled[i] = (e.Time + offset, e.Count, e.Position, e.Direction);
            }
            if (dormantPrewarm) yield return 0;
        }
    }
}
