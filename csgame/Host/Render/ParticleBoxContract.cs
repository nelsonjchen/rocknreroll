// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Boundary topology and source transform checks, not an original RNG oracle.
public partial class ParticleBoxContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
            int BoundaryAxes(U.Vector3 p)
            {
                int count=0;
                foreach(float v in new[]{p.x,p.y,p.z})if(Math.Abs(Math.Abs(v)-.5f)<.00001f)count++;
                return count;
            }
            foreach(int type in new[]{15,16})
            {
                for(int boundary=0;boundary<(type==15?6:12);boundary++)
                {
                    var p=ParticleBridge.SampleBox(type,.2f,.4f,.8f,boundary);
                    Check(BoundaryAxes(p)==(type==15?1:2),$"Every box boundary {type}/{boundary} has the correct dimension");
                }
            }
            Check(ParticleBridge.SampleBox(5,.2f,.4f,.8f,0)==new U.Vector3(.2f-.5f,.4f-.5f,.8f-.5f),"Existing volume coordinates retained");
            foreach(int type in new[]{5,15,16})foreach(bool world in new[]{false,true})
            {
                var go=new U.GameObject("box boundary contract");
                go.transform.position=new U.Vector3(10,20,30);go.transform.rotation=U.Quaternion.Euler(10,70,0);go.transform.localScale=new U.Vector3(4,5,6);
                var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                var main=ps.main;main.startLifetime=100;main.startSpeed=2;main.maxParticles=128;
                main.simulationSpace=world?U.ParticleSystemSimulationSpace.World:U.ParticleSystemSimulationSpace.Local;
                var emission=ps.emission;emission.enabled=false;
                ps.source=JsonDocument.Parse(JsonSerializer.Serialize(new{ShapeModule=new{enabled=true,type,radius=new{value=1},boxThickness=new{x=0,y=0,z=0},m_Position=new{x=3,y=4,z=5},m_Rotation=new{x=20,y=35,z=15},m_Scale=new{x=2,y=3,z=4}}})).RootElement.Clone();
                using(var bridge=new ParticleBridge(ps,scenario))
                {
                    ps.Emit(64);var read=new U.ParticleSystem.Particle[64];Check(ps.GetParticles(read)==64,"Boundary emission reaches original particle API");
                    var shape=U.Matrix4x4.TRS(new U.Vector3(3,4,5),U.Quaternion.Euler(20,35,15),new U.Vector3(2,3,4));
                    var inverse=(world?bridge.SimulationTransform()*shape:shape).inverse;
                    var direction=U.Quaternion.Euler(20,35,15)*U.Vector3.forward*2;
                    if(world)direction=bridge.SimulationTransform().MultiplyVector(direction);
                    bool topology=true,velocity=true;
                    foreach(var p in read)
                    {
                        var local=inverse.MultiplyPoint3x4(p.position);
                        topology&=Math.Abs(local.x)<=.50001f&&Math.Abs(local.y)<=.50001f&&Math.Abs(local.z)<=.50001f;
                        if(type!=5)topology&=BoundaryAxes(local)>=(type==15?1:2);
                        velocity&=(p.velocity-direction).sqrMagnitude<1e-6f;
                    }
                    Check(topology,$"Source boundary survives shape/emitter TRS {type}/{world}");
                    Check(velocity,$"Box direction stays forward, without the shape's scale and with a World emitter's {type}/{world}");
                    var before=read[0];U.PlayerLoop.deltaTime=.25f;U.PlayerLoop.unscaledDeltaTime=.25f;bridge.Flush(1);ps.GetParticles(read);
                    Check((read[0].position-before.position-direction*.25f).sqrMagnitude<1e-8f,"Boundary births use existing particle integrator");
                }
                U.Object.DestroyImmediate(go);
            }
            JsonElement Shape(string extra)=>JsonDocument.Parse("{\"type\":16,"+extra+"}").RootElement.Clone();
            Check(!ParticleBridge.SupportsBox(Shape("\"boxThickness\":{\"x\":0.1}")),"Nonzero boundary thickness stays unsupported");
            Check(!ParticleBridge.SupportsBox(Shape("\"alignToDirection\":true")),"Boundary alignment stays unsupported");
            Check(!ParticleBridge.SupportsBox(Shape("\"m_Texture\":{\"m_PathID\":123}")),"Shape texture tint/clip stays unsupported");
            Check(!ParticleBridge.SupportsBox(Shape("\"randomDirectionAmount\":1")),"Randomized direction stays unsupported");
            Check(!ParticleBridge.SupportsBox(Shape("\"sphericalDirectionAmount\":1")),"Spherical direction stays unsupported");
            Check(!ParticleBridge.SupportsBox(Shape("\"randomPositionAmount\":1")),"Randomized position stays unsupported");
            GD.Print($"PARTICLE_BOX_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
