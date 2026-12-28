// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

public partial class ParticleLimitVelocityContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
            JsonElement Module(string extra="")=>JsonDocument.Parse("{\"enabled\":true,\"dampen\":1,\"separateAxis\":false,\"magnitude\":{\"scalar\":2},\"drag\":{\"scalar\":0}"+extra+"}").RootElement.Clone();
            Check(ParticleBridge.SupportsVelocityLimit(Module()),"Full-dampen magnitude cap supported");
            foreach(string extra in new[]{",\"dampen\":0.5",",\"separateAxis\":true",",\"drag\":{\"scalar\":1}",",\"drag\":{\"minMaxState\":3,\"minScalar\":1,\"scalar\":0}"})
                Check(!ParticleBridge.SupportsVelocityLimit(Module(extra)),"Unported damping/axis/drag remains rejected");
            foreach(bool world in new[]{false,true})foreach(bool enabled in new[]{false,true})
            {
                var go=new U.GameObject("velocity limit contract");
                try
                {
                    go.transform.rotation=U.Quaternion.Euler(20,70,15);go.transform.localScale=new U.Vector3(2,3,4);
                    var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                    var main=ps.main;main.startLifetime=10;main.gravityModifier=1;
                    main.simulationSpace=world?U.ParticleSystemSimulationSpace.World:U.ParticleSystemSimulationSpace.Local;
                    var emission=ps.emission;emission.enabled=false;
                    ps.source=JsonDocument.Parse("{\"ClampVelocityModule\":"+Module(",\"enabled\":"+(enabled?"true":"false")).GetRawText()+"}").RootElement.Clone();
                    using var bridge=new ParticleBridge(ps,scenario);
                    var p=new U.ParticleSystem.Particle{position=U.Vector3.zero,velocity=new U.Vector3(6,8,0),startLifetime=10,remainingLifetime=10,startSize=1,randomSeed=123};
                    if(enabled)
                    {
                        Check((bridge.LimitedVelocity(p.velocity,p)-new U.Vector3(1.2f,1.6f,0)).sqrMagnitude<1e-10f,"Cap preserves direction");
                        for(int i=0;i<100;i++)
                        {
                            var velocity=new U.Vector3(i-50,30-i,i%7);
                            var limited=bridge.LimitedVelocity(velocity,p);
                            Check(limited.magnitude<=2.000001f,"Magnitude cap bounds arbitrary directions");
                            Check(U.Vector3.Cross(limited,velocity).sqrMagnitude<1e-8f,"Magnitude cap does not rotate velocity");
                        }
                        Check(bridge.LimitedVelocity(U.Vector3.zero,p)==U.Vector3.zero,"Rest stays finite at zero speed");
                        Check(bridge.LimitedVelocity(U.Vector3.one,p)==U.Vector3.one,"Below-limit speed is unchanged");
                    }
                    ps.SetParticles(new[]{p},1);
                    U.PlayerLoop.deltaTime=.25f;U.PlayerLoop.unscaledDeltaTime=.25f;bridge.Flush(1);
                    var read=new U.ParticleSystem.Particle[1];Check(ps.GetParticles(read)==1,"Particle survives limit step");
                    if(enabled)
                    {
                        Check(read[0].velocity.magnitude<=2.000001f,"Gravity cannot exceed full-dampen cap");
                        Check((read[0].position-read[0].velocity*.25f).sqrMagnitude<1e-10f,"Limited transport uses bounded velocity");
                    }
                    else
                    {
                        var g=world?U.Physics.gravity:bridge.SimulationTransform().inverse.MultiplyVector(U.Physics.gravity);
                        Check((read[0].velocity-p.velocity-g*.25f).sqrMagnitude<1e-10f,"Disabled limit retains acceleration");
                        Check((read[0].position-read[0].velocity*.25f).sqrMagnitude<1e-10f,"Disabled limit transports the accelerated particle");
                    }
                    p=read[0];ps.Pause(false);bridge.Flush(1);ps.GetParticles(read);
                    Check(read[0].velocity==p.velocity&&read[0].position==p.position,"Paused limit does not change particles");
                }
                finally{U.Object.DestroyImmediate(go);}
            }
            GD.Print($"PARTICLE_LIMIT_VELOCITY_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
