// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    bool forceEnabled,forceWorld;
    U.MinMaxCurve forceX=0,forceY=0,forceZ=0;

    void ConfigureForce(JsonElement source)
    {
        if(!source.TryGetProperty("ForceModule",out var force) || !Enabled(force))return;
        forceX=Curve(force.GetProperty("x"));forceY=Curve(force.GetProperty("y"));forceZ=Curve(force.GetProperty("z"));
        forceWorld=force.TryGetProperty("inWorldSpace",out var world) && world.GetBoolean();
        // Chimney smoke uses constant ranges; the HUD's Chain07 uses lifetime
        // curves. Keep range selections stable across ages. Per-frame random
        // forces still require a separate random stream and remain unsupported.
        bool randomized=force.TryGetProperty("randomizePerFrame",out var randomize) && randomize.GetBoolean();
        forceEnabled=!randomized;
    }

    internal U.Vector3 Force(in U.ParticleSystem.Particle particle,bool simulationWorld)
    {
        float age=1-particle.remainingLifetime/Math.Max(.0001f,particle.startLifetime);
        uint seed=particle.randomSeed;
        var force=new U.Vector3(forceX.Evaluate(age,ParticleRandom(seed,20)),forceY.Evaluate(age,ParticleRandom(seed,21)),forceZ.Evaluate(age,ParticleRandom(seed,22)));
        // Directions use rotation, independently of emitter/ancestor scale,
        // exactly as gravity and Velocity-over-Lifetime already do.
        if(forceWorld!=simulationWorld)
            force=simulationWorld?system.transform.rotation*force:U.Quaternion.Inverse(system.transform.rotation)*force;
        return force;
    }
}
