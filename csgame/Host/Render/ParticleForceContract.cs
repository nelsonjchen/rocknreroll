// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Source curve, acceleration and coordinate contracts. The existing per-step
// transport is not an original engine integration/RNG oracle.
public partial class ParticleForceContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;}
            bool Near(U.Vector3 a,U.Vector3 b)=>(a-b).sqrMagnitude<1e-8f;
            U.ParticleSystem Emitter(bool forceWorld,bool simulationWorld,bool ranges=false,bool enabled=true)
            {
                var go=new U.GameObject("force contract");go.transform.rotation=U.Quaternion.Euler(0,90,0);go.transform.localScale=new U.Vector3(2,3,4);
                var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                var main=ps.main;main.startSpeed=0;main.simulationSpace=simulationWorld?U.ParticleSystemSimulationSpace.World:U.ParticleSystemSimulationSpace.Local;
                var emission=ps.emission;emission.enabled=false;
                object Axis(float value,float min)=>new{scalar=value,minScalar=min,minMaxState=ranges?3:0};
                ps.source=JsonDocument.Parse(JsonSerializer.Serialize(new{ForceModule=new{enabled,x=Axis(2,1),y=Axis(4,-1),z=Axis(6,2),inWorldSpace=forceWorld,randomizePerFrame=false}})).RootElement.Clone();
                ps.SetParticles(new[]{new U.ParticleSystem.Particle{position=U.Vector3.zero,velocity=new U.Vector3(1,2,3),startLifetime=10,remainingLifetime=10,startSize=1,randomSeed=12345}},1);
                return ps;
            }
            void Step(ParticleBridge bridge,float dt){U.PlayerLoop.deltaTime=dt;U.PlayerLoop.unscaledDeltaTime=dt;bridge.Flush(1);}
            U.ParticleSystem.Particle Read(U.ParticleSystem ps){var p=new U.ParticleSystem.Particle[1];Check(ps.GetParticles(p)==1,"Force keeps live particle");return p[0];}
            foreach(bool forceWorld in new[]{false,true})foreach(bool simulationWorld in new[]{false,true})
            {
                var ps=Emitter(forceWorld,simulationWorld);using var bridge=new ParticleBridge(ps,scenario);
                var acceleration=new U.Vector3(2,4,6);
                if(forceWorld!=simulationWorld)acceleration=simulationWorld?ps.transform.rotation*acceleration:U.Quaternion.Inverse(ps.transform.rotation)*acceleration;
                Step(bridge,.25f);Step(bridge,.75f);var p=Read(ps);
                Check(Near(p.velocity,new U.Vector3(1,2,3)+acceleration),$"Force local/world velocity {forceWorld}/{simulationWorld}, scale independent");
                Check(Near(p.position,new U.Vector3(1,2,3)+acceleration*.5f),$"Force local/world position {forceWorld}/{simulationWorld}, unequal steps");
                var before=p;ps.Pause(false);Step(bridge,1);p=Read(ps);
                Check(Near(p.position,before.position)&&Near(p.velocity,before.velocity),"Paused force neither accelerates nor moves particles");
            }
            var ranged=Emitter(false,false,true);using(var bridge=new ParticleBridge(ranged,scenario))
            {
                var start=new U.Vector3(1,2,3);Step(bridge,.25f);var p=Read(ranged);var acceleration=(p.velocity-start)/.25f;
                Check(acceleration.x>=1&&acceleration.x<=2&&acceleration.y>=-1&&acceleration.y<=4&&acceleration.z>=2&&acceleration.z<=6,"TwoConstants force stays in authored axis ranges");
                Step(bridge,.75f);p=Read(ranged);
                Check(Near(p.velocity,start+acceleration)&&Near(p.position,start+acceleration*.5f),"TwoConstants force retains per-particle selection across unequal steps");
                Check(acceleration.x!=acceleration.z-1,"Force axis selections use separate stable channels");
            }
            var inert=Emitter(false,false,enabled:false);using(var bridge=new ParticleBridge(inert,scenario))
            {Step(bridge,1);var p=Read(inert);Check(Near(p.position,new U.Vector3(1,2,3))&&Near(p.velocity,new U.Vector3(1,2,3)),"Disabled source force retains ballistic motion");}
            var gravity=Emitter(true,true);var gravityMain=gravity.main;gravityMain.gravityModifier=2;
            using(var bridge=new ParticleBridge(gravity,scenario))
            {
                Step(bridge,1);var p=Read(gravity);var g=U.Physics.gravity*2;var force=new U.Vector3(2,4,6);
                Check(Near(p.velocity,new U.Vector3(1,2,3)+g+force)&&Near(p.position,new U.Vector3(1,2,3)+g+force*.5f),
                    "Force composes with gravity in the same integration step");
            }
            // Source-derived Chain07 controls: zero-tangent keys at ages0/.5,
            // local Z force0→-15 and gravity multiplier3*(1/65536→.1).
            object Key(float time,float value,float slope=0)=>new{time,value,inSlope=slope,outSlope=slope};
            object Curve(float scalar,object[] keys)=>new{minMaxState=1,scalar,maxCurve=new{m_Curve=keys}};
            object zero=Curve(1,new[]{Key(0,0),Key(1,0)});
            object chainZ=Curve(15,new[]{Key(0,0),Key(.5f,-1)});
            var chainGo=new U.GameObject("Chain07 lifetime force contract");
            try
            {
                var chain=chainGo.AddComponent<U.ParticleSystem>();chainGo.AddComponent<U.ParticleSystemRenderer>();
                var main=chain.main;main.simulationSpace=U.ParticleSystemSimulationSpace.World;
                main.gravityModifier=new U.MinMaxCurve(3,new U.AnimationCurve(new U.Keyframe(0,1f/65536,0,0),new U.Keyframe(.5f,.1f,0,0)));
                var emission=chain.emission;emission.enabled=false;
                chain.source=JsonDocument.Parse(JsonSerializer.Serialize(new{ForceModule=new{enabled=true,x=zero,y=zero,z=chainZ,inWorldSpace=false,randomizePerFrame=false}})).RootElement.Clone();
                using var bridge=new ParticleBridge(chain,scenario);
                var p=new U.ParticleSystem.Particle{startLifetime=1,remainingLifetime=1,startSize=1,randomSeed=12345};
                for(int i=0;i<=100;i++)
                {
                    float age=i/100f,t=Math.Min(age*2,1),smooth=t*t*(3-2*t);
                    p.remainingLifetime=1-age;
                    Check(Near(bridge.Force(p,true),new U.Vector3(0,0,-15*smooth)),"Original Chain07 force follows normalized particle age and clamps after last key");
                }
                p.remainingLifetime=1;chain.SetParticles(new[]{p},1);
                Step(bridge,.25f);var first=Read(chain);
                var g1=U.Physics.gravity*(3*(1f/65536+(.1f-1f/65536)*.5f));
                var force1=new U.Vector3(0,0,-7.5f);
                Check(Near(first.velocity,(g1+force1)*.25f)&&Near(first.position,g1*.0625f+force1*.03125f),
                    "Live step evaluates force and gravity at current particle age");
                Step(bridge,.25f);var second=Read(chain);
                var g2=U.Physics.gravity*.3f;var force2=new U.Vector3(0,0,-15);
                Check(Near(second.velocity,first.velocity+(g2+force2)*.25f)&&
                    Near(second.position,first.position+first.velocity*.25f+g2*.0625f+force2*.03125f),
                    "Lifetime acceleration changes after birth");
                chain.Pause(false);Step(bridge,1);var paused=Read(chain);
                Check(paused.position==second.position&&paused.velocity==second.velocity,"Paused lifetime force/gravity does not advance");
            }
            finally{U.Object.DestroyImmediate(chainGo);}
            var rangeGo=new U.GameObject("TwoCurves force contract");
            try
            {
                var ps=rangeGo.AddComponent<U.ParticleSystem>();
                object axis=new{minMaxState=2,scalar=2,minCurve=new{m_Curve=new[]{Key(0,-1,-2),Key(1,-3,-2)}},maxCurve=new{m_Curve=new[]{Key(0,1,4),Key(1,5,4)}}};
                ps.source=JsonDocument.Parse(JsonSerializer.Serialize(new{ForceModule=new{enabled=true,x=axis,y=axis,z=axis,inWorldSpace=false,randomizePerFrame=false}})).RootElement.Clone();
                using var bridge=new ParticleBridge(ps,scenario);
                for(uint seed=1;seed<=64;seed++)
                {
                    var p=new U.ParticleSystem.Particle{startLifetime=2,remainingLifetime=2,randomSeed=seed};
                    var first=bridge.Force(p,false);
                    var selection=(first+U.Vector3.one*2)/4;
                    foreach(float age in new[]{.1f,.37f,.8f,1f})
                    {
                        p.remainingLifetime=2*(1-age);
                        var expected=U.Vector3.one*(-2-4*age)+selection*(4+12*age);
                        Check(Near(bridge.Force(p,false),expected),"TwoCurves keeps each particle's axis selections across ages");
                    }
                }
            }
            finally{U.Object.DestroyImmediate(rangeGo);}
            GD.Print($"PARTICLE_FORCE_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
