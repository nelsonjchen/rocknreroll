// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    bool limitVelocityEnabled;
    U.MinMaxCurve speedLimit=0;

    internal static bool SupportsVelocityLimit(JsonElement module)
    {
        // All shipped chain sparks use complete damping of excess speed.
        // Partial damping, per-axis limits and drag need separate integration.
        if(F(module,"dampen")!=1 || (module.TryGetProperty("separateAxis",out var axes) && axes.GetBoolean()))return false;
        if(!module.TryGetProperty("magnitude",out _))return false;
        if(!module.TryGetProperty("drag",out var drag))return true;
        var curve=Curve(drag);
        return Constant(curve) && curve.constantMin==0 && curve.constantMax==0;
    }

    void ConfigureVelocityLimit(JsonElement source)
    {
        if(!source.TryGetProperty("ClampVelocityModule",out var module) || !Enabled(module) || !SupportsVelocityLimit(module))return;
        // The shipped sources have no Velocity-over-Lifetime module. Its
        // additive velocity and limit composition must be recovered first.
        if(source.TryGetProperty("VelocityModule",out var velocity) && Enabled(velocity))return;
        speedLimit=Curve(module.GetProperty("magnitude"));
        limitVelocityEnabled=true;
    }

    internal U.Vector3 LimitedVelocity(U.Vector3 velocity,in U.ParticleSystem.Particle particle)
    {
        float age=1-particle.remainingLifetime/Math.Max(.0001f,particle.startLifetime);
        float limit=Math.Max(0,speedLimit.Evaluate(age,ParticleRandom(particle.randomSeed,27)));
        float speed=velocity.magnitude;
        return speed>limit?velocity*(limit/speed):velocity;
    }
}
