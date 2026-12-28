// SPDX-License-Identifier: MIT
using System;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    U.Vector3 emitterPosition;
    float distanceFraction;
    readonly uint emissionSeed;
    uint emissionStep;

    void EmitTime(float previous,float now,float cycleStart,float duration,float selection)
    {
        float begin=Math.Max(previous,cycleStart);
        float end=Math.Min(now,cycleStart+duration);
        if(end<=begin)return;
        var curve=system.m_Emission.rateOverTime;
        float phase=(end-cycleStart)/duration;
        float amount=Math.Max(0,curve.Evaluate(phase,selection))*(end-begin);
        if(!float.IsFinite(amount) || amount<=0)return;
        float before=emissionFraction;
        emissionFraction+=amount;
        float due=MathF.Floor(emissionFraction);
        emissionFraction-=due;
        int count=due>=int.MaxValue?int.MaxValue:(int)due;
        for(int i=0;i<count && system.particleCount<system.m_Main.maxParticles;i++)
        {
            float birth=begin+(end-begin)*((i+1-before)/amount);
            Emit(1,Math.Max(0,now-birth));
        }
    }

    internal static (U.Vector3 Position,U.Vector3 Direction) SampleSphere(float radius,float thickness,float radial,float latitude,float azimuth)
    {
        // Uniform solid angle and shell volume; the retail RNG sequence is
        // unverified. Sphere's arc field is unused (it applies to circle/cone).
        radius=Math.Max(0,radius);float inner=radius*(1-Math.Clamp(thickness,0,1));
        float r=MathF.Cbrt(inner*inner*inner+(radius*radius*radius-inner*inner*inner)*Math.Clamp(radial,0,1));
        float z=1-2*Math.Clamp(latitude,0,1),ring=MathF.Sqrt(Math.Max(0,1-z*z)),theta=azimuth*2*MathF.PI;
        var direction=new U.Vector3(ring*MathF.Cos(theta),ring*MathF.Sin(theta),z);
        return(direction*r,direction);
    }

    void EmitDistance(U.Vector3 movement,float previous,float now,float delay,float duration)
    {
        var main=system.m_Main;
        // The shipped menu effects use World simulation and transform motion.
        // Distance emission in this engine version is World-only. Always
        // track motion, including paused/disabled-emission intervals, so Play
        // and re-enabling cannot turn a teleport into an accumulated trail.
        float dt=now-previous;
        if(main.simulationSpace!=U.ParticleSystemSimulationSpace.World || dt<=0)return;
        float begin=Math.Max(previous,delay),end=main.loop?now:Math.Min(now,delay+duration);
        if(end<=begin)return;
        float rate=Math.Max(0,system.m_Emission.rateOverDistance.Evaluate((now-delay)/duration));
        float distance=movement.magnitude,amount=distance*rate*(end-begin)/dt;
        if(!float.IsFinite(amount) || amount<=0)return;
        float before=distanceFraction;distanceFraction+=amount;
        int count=(int)Math.Min(MathF.Floor(distanceFraction),int.MaxValue);
        distanceFraction-=count;
        // Births span the travelled segment and retain their subframe ages;
        // depositing every particle at the endpoint leaves gaps at low fps.
        int available=Math.Max(0,main.maxParticles-system.particleCount);
        for(int i=0;i<Math.Min(count,available);i++)
        {
            float birth=begin+(end-begin)*(i+1-before)/amount;
            float age=now-birth;
            Emit(1,age,-movement*(age/dt));
        }
    }
}
