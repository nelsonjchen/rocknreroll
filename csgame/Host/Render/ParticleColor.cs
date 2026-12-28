// SPDX-License-Identifier: MIT
using System;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    // The retail 2018 managed API evaluates RandomColor at its time argument.
    // The emitter supplies a random time; callers querying the API directly
    // still retain its original time/selection semantics.
    static U.Color EvaluateColor(U.MinMaxGradient gradient,float time,float selection)=>
        gradient.Evaluate(gradient.mode==U.ParticleSystemGradientMode.RandomColor?selection:time,selection);

    float BirthPhase(float age)
    {
        var main=system.m_Main;
        // Start gradients follow emitter time; lifetime gradients follow each
        // particle's age. Aged distance/burst births retain their birth phase.
        float elapsed=Math.Max(0,system.time-age-main.startDelay.Evaluate(0));
        float duration=Math.Max(.0001f,main.duration);
        return main.loop?(elapsed%duration)/duration:Math.Clamp(elapsed/duration,0,1);
    }
}
