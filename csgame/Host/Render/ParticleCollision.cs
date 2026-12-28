// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Text.Json;
using KatamariReroll.Data;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    sealed class BridgeReference {public ParticleBridge Bridge;public bool SubEmitter;}
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<U.ParticleSystem,BridgeReference> bridges=new();
    readonly List<(float Time,int Count,U.Vector3 Position,U.Vector3 Direction)> scheduled=new();
    bool collisionEnabled,subEmittersEnabled;
    int collisionMask=-1;
    float collisionRadius=1,minKillSpeed,maxKillSpeed=float.MaxValue;
    U.MinMaxCurve dampen=0,bounce=1,loss=0;
    readonly List<U.ParticleSystem> collisionEmitters=new(),birthEmitters=new();
    void ConfigureCollision(JsonElement source)
    {
        if(source.TryGetProperty("CollisionModule",out var c) && Enabled(c))
        {
            collisionEnabled=F(c,"type")==1 && F(c,"collisionMode")==0 && F(c,"colliderForce")==0;
            if(c.TryGetProperty("collidesWith",out var mask))collisionMask=unchecked((int)mask.GetProperty("m_Bits").GetUInt32());
            collisionRadius=F(c,"radiusScale",1);minKillSpeed=F(c,"minKillSpeed");maxKillSpeed=F(c,"maxKillSpeed",float.MaxValue);
            if(c.TryGetProperty("m_Dampen",out var v))dampen=Curve(v);
            if(c.TryGetProperty("m_Bounce",out v))bounce=Curve(v);
            if(c.TryGetProperty("m_EnergyLossOnCollision",out v))loss=Curve(v);
        }
        if(source.TryGetProperty("SubModule",out var sub) && Enabled(sub))
        {
            subEmittersEnabled=system.m_SubEmitters.Length==sub.GetProperty("subEmitters").GetArrayLength();
            foreach(var entry in system.m_SubEmitters)
            {
                // Birth (0) and Collision (1) with no inherited properties.
                if(entry.type is not (0 or 1) || entry.properties!=0 || !entry.emitter){subEmittersEnabled=false;continue;}
                (entry.type==0?birthEmitters:collisionEmitters).Add(entry.emitter);bridges.GetOrCreateValue(entry.emitter).SubEmitter=true;
            }
        }
    }
    /// --trace-hitches prewarm split: time and count of collision casts.
    static bool traceCollide;static long collideTicks;static int collideCasts;
    void Collide(ref U.ParticleSystem.Particle p,U.Vector3 before)
    {
        if(!collisionEnabled)return;
        if(traceCollide){long start=System.Diagnostics.Stopwatch.GetTimestamp();try{CollideCore(ref p,before);}finally{collideTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-start;collideCasts++;}return;}
        CollideCore(ref p,before);
    }
    void CollideCore(ref U.ParticleSystem.Particle p,U.Vector3 before)
    {
        var transform=SimulationTransform();bool world=system.m_Main.simulationSpace==U.ParticleSystemSimulationSpace.World;
        var from=world?before:transform.MultiplyPoint3x4(before);var to=world?p.position:transform.MultiplyPoint3x4(p.position);
        var motion=to-from;float distance=motion.magnitude;if(distance<1e-7f)return;
        float scale=world?1:transform.MultiplyVector(U.Vector3.right).magnitude;
        float radius=Math.Max(.00001f,ParticleSize(p)*scale*.5f*collisionRadius);
        if(!U.Physics.SphereCast(from,radius,motion/distance,out var hit,distance,collisionMask,U.QueryTriggerInteraction.Ignore))return;
        var center=hit.point+hit.normal*radius;
        float rebound=1+bounce.Evaluate(0,ParticleRandom(p.randomSeed,10)),kept=1-dampen.Evaluate(0,ParticleRandom(p.randomSeed,11));
        U.Vector3 Bounce(U.Vector3 v)=>(v-rebound*U.Vector3.Dot(v,hit.normal)*hit.normal)*kept;
        var velocity=Bounce(world?p.velocity:transform.MultiplyVector(p.velocity));
        // What was left of the step carries on after the bounce, before a
        // sub-emitter fires as in Unity.
        center+=Bounce(to-from-motion*(hit.distance/distance));
        p.position=world?center:transform.inverse.MultiplyPoint3x4(center);
        p.velocity=world?velocity:transform.inverse.MultiplyVector(velocity);
        p.remainingLifetime-=p.startLifetime*loss.Evaluate(0,ParticleRandom(p.randomSeed,12));
        if(velocity.magnitude<minKillSpeed || velocity.magnitude>maxKillSpeed)p.remainingLifetime=0;
        if(!subEmittersEnabled)return;
        foreach(var child in collisionEmitters)
        {
            if(!child || !bridges.TryGetValue(child,out var reference) || reference.Bridge is not {} childBridge)continue;
            if(child.gameObject.activeInHierarchy || dormantPrewarm && childBridge.dormantPrewarm)childBridge.Schedule(center,Bounce(motion));
        }
    }
    // Birth sub-emitters: every live parent particle acts as an emitter for the
    // child at the child's own rate over time, from the particle's position.
    // The count due over a step is derived from the parent particle's age, so
    // no accumulator is kept per child.
    void EmitBirth(in U.ParticleSystem.Particle p,float dt)
    {
        if(!subEmittersEnabled || birthEmitters.Count==0)return;
        bool world=system.m_Main.simulationSpace==U.ParticleSystemSimulationSpace.World;
        var position=world?p.position:SimulationTransform().MultiplyPoint3x4(p.position);
        // Its own clock: the angels live 300000 s, where the remaining lifetime moves
        // in steps of 1/32 s (never, at 120 fps). A boundary within rounding of this
        // step counts in it, and so not again in the next.
        float age=p.elapsed;
        static int Births(float at,float rate)=>(int)MathF.Floor(at*rate+1e-4f);
        for(int i=0;i<birthEmitters.Count;i++)
        {
            var child=birthEmitters[i];
            if(!child || !child.m_Emission.enabled)continue;
            if(!bridges.TryGetValue(child,out var reference) || reference.Bridge is not {} bridge)continue;
            if(!child.gameObject.activeInHierarchy && !(dormantPrewarm && bridge.dormantPrewarm))continue;
            float rate=child.m_Emission.rateOverTime.Evaluate(0,ParticleRandom(p.randomSeed,13+(uint)i));
            int count=Births(age,rate)-Births(Math.Max(0,age-dt),rate);
            // A birth sub-emitter's shape starts advancing with its own
            // emissions, after the first particle interval on its parent.
            if(count>0)bridge.EmitFrom(position,count,Math.Max(0,age-1/rate+dt));
        }
    }
    // From the emitter's own place to a world position, in simulation space.
    U.Vector3 OffsetFromEmitter(U.Vector3 position)
    {
        if(system.m_Main.simulationSpace==U.ParticleSystemSimulationSpace.World)return position-system.transform.position;
        var toSpace=SimulationTransform().inverse;
        return CustomSpace?toSpace.MultiplyVector(position-system.transform.position):toSpace.MultiplyPoint3x4(position);
    }
    void EmitFrom(U.Vector3 position,int count,float shapeTime)
    {
        int first=system.particleCount;Emit(count,0,birthShapeTime:shapeTime);
        var offset=OffsetFromEmitter(position);
        for(int p=first;p<system.particleCount;p++)system.particles[p].position+=offset;
    }
    // Unity aims a sub-emitter along its parent particle's velocity after the
    // bounce, then turns it by the emitter's own local rotation
    // (2018.1.9f2): rain that hits the road splashes back up.
    U.Quaternion AimAlong(U.Vector3 direction)
    {
        var look=U.Quaternion.identity;
        if(direction.sqrMagnitude>1e-10f)
        {
            direction=direction.normalized;float z=Math.Abs(direction.z);
            look=U.Quaternion.LookRotation(direction,new U.Vector3(0,z,1-z));
        }
        return U.Quaternion.Inverse(system.transform.rotation)*look*system.transform.localRotation;
    }
    internal void Schedule(U.Vector3 position,U.Vector3 direction)
    {
        // A collision takes its count from the first burst, once: neither the
        // burst's time and cycles nor any later burst counts.
        if(bursts.Count>0)scheduled.Add((system.time,BurstCount(bursts[0].Count),position,direction));
    }
    void EmitScheduled()
    {
        for(int i=scheduled.Count-1;i>=0;i--)
        {
            var e=scheduled[i];if(e.Time>system.time)continue;
            int first=system.particleCount;Emit(e.Count,system.time-e.Time,aim:AimAlong(e.Direction));
            var offset=OffsetFromEmitter(e.Position);
            for(int p=first;p<system.particleCount;p++)system.particles[p].position+=offset;
            scheduled.RemoveAt(i);
        }
    }
}
