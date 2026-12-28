// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Geometry and emission contract, not a retail RNG or framebuffer oracle.
public partial class ParticleCircleContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
            foreach(float radius in new[]{0f,.01f,2f})foreach(float thickness in new[]{0f,.3f,1f})
                for(int i=0;i<=16;i++)
                {
                    float radial=i/16f,inner=radius*(1-thickness);
                    var sample=ParticleBridge.SampleCircle(radius,thickness,radial,i/17f);
                    Check(Math.Abs(sample.Position.z)<1e-7f && Math.Abs(sample.Direction.z)<1e-7f,"Circle motion stays planar");
                    Check(Math.Abs(sample.Direction.magnitude-1)<1e-6f,"Radial direction stays unit length at zero radius");
                    Check(Math.Abs(sample.Position.sqrMagnitude-(inner*inner+(radius*radius-inner*inner)*radial))<2e-6f,"Annulus samples uniform area");
                }
            foreach(int mode in new[]{0,3})foreach(bool world in new[]{false,true})
            {
                var go=new U.GameObject("circle contract");
                try
                {
                    go.transform.position=new U.Vector3(10,20,30);go.transform.rotation=U.Quaternion.Euler(15,70,25);go.transform.localScale=new U.Vector3(2,3,4);
                    var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                    var main=ps.main;main.startLifetime=10;main.startSpeed=2;main.maxParticles=15;
                    main.simulationSpace=world?U.ParticleSystemSimulationSpace.World:U.ParticleSystemSimulationSpace.Local;
                    var emission=ps.emission;emission.enabled=false;
                    ps.source=JsonDocument.Parse(JsonSerializer.Serialize(new{ShapeModule=new{enabled=true,type=10,radius=new{mode=0,value=.01f},radiusThickness=0,arc=new{mode,value=360,spread=0},m_Position=new{x=1,y=2,z=3},m_Rotation=new{x=90,y=20,z=0},m_Scale=new{x=3,y=4,z=5}}})).RootElement.Clone();
                    using var bridge=new ParticleBridge(ps,scenario);
                    ps.Emit(15);var read=new U.ParticleSystem.Particle[15];Check(ps.GetParticles(read)==15,"Circle burst reaches original particle API");
                    var shapeRotation=U.Quaternion.Euler(90,20,0);
                    var shape=U.Matrix4x4.TRS(new U.Vector3(1,2,3),shapeRotation,new U.Vector3(3,4,5));
                    var inverse=(world?bridge.SimulationTransform()*shape:shape).inverse;
                    var velocityToEmitter=(world?bridge.SimulationTransform():U.Matrix4x4.identity).inverse;
                    for(int i=0;i<read.Length;i++)
                    {
                        var point=inverse.MultiplyPoint3x4(read[i].position);
                        var direction=U.Quaternion.Inverse(shapeRotation)*velocityToEmitter.MultiplyVector(read[i].velocity)/2;
                        Check(Math.Abs(point.magnitude-.01f)<.00001f && Math.Abs(point.z)<.00001f,"Shape and emitter TRS preserve source edge");
                        Check((point.normalized-direction).sqrMagnitude<.00001f,"Velocity is radial, without the shape's scale and with a World emitter's");
                        if(mode==3)
                        {
                            float theta=i*2*MathF.PI/15;
                            Check((direction-new U.Vector3(MathF.Cos(theta),MathF.Sin(theta),0)).sqrMagnitude<1e-8f,"Burst has fifteen distinct evenly spaced directions");
                        }
                    }
                    var before=read[0];U.PlayerLoop.deltaTime=.25f;U.PlayerLoop.unscaledDeltaTime=.25f;bridge.Flush(1);ps.GetParticles(read);
                    Check((read[0].position-before.position-before.velocity*.25f).sqrMagnitude<1e-8f,"Circle uses existing particle integrator");
                    ps.Clear();ps.Emit(30);ps.GetParticles(read);
                    if(mode==3)
                    {
                        var direction=U.Quaternion.Inverse(shapeRotation)*velocityToEmitter.MultiplyVector(read[14].velocity)/2;
                        float theta=14*2*MathF.PI/30;
                        Check((direction-new U.Vector3(MathF.Cos(theta),MathF.Sin(theta),0)).sqrMagnitude<1e-8f,"Capacity truncation retains full requested burst spacing");
                    }
                }
                finally{U.Object.DestroyImmediate(go);}
            }
            JsonElement Shape(string extra)=>JsonDocument.Parse("{\"type\":10,\"radius\":{\"mode\":0,\"value\":1},"+extra+"}").RootElement.Clone();
            foreach(int mode in new[]{0,3})Check(ParticleBridge.SupportsCircle(Shape($"\"arc\":{{\"mode\":{mode},\"value\":360}}")),"Shipped Circle arc supported");
            foreach(string unsupported in new[]{"\"arc\":{\"mode\":1,\"value\":360}","\"arc\":{\"mode\":2,\"value\":360}","\"arc\":{\"mode\":0,\"value\":180}","\"arc\":{\"mode\":3,\"spread\":0.1}","\"arc\":{\"mode\":0},\"alignToDirection\":true","\"arc\":{\"mode\":0},\"m_Texture\":{\"m_PathID\":1}","\"arc\":{\"mode\":0},\"randomDirectionAmount\":1","\"arc\":{\"mode\":0},\"randomPositionAmount\":1","\"arc\":{\"mode\":0},\"sphericalDirectionAmount\":1"})
                Check(!ParticleBridge.SupportsCircle(Shape(unsupported)),"Unsupported modifiers retain explicit rejection");
            GD.Print($"PARTICLE_CIRCLE_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
