// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// One-sided emission geometry and source TRS; not a retail RNG oracle.
public partial class ParticleHemisphereContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
            foreach(float radius in new[]{0f,1f,300f,1051.706543f})foreach(float thickness in new[]{0f,.3f,1f})
            for(int i=0;i<=32;i++)
            {
                float radial=i/32f,latitude=i/32f,azimuth=i/33f;
                var sample=ParticleBridge.SampleHemisphere(radius,thickness,radial,latitude,azimuth);
                float inner=radius*(1-thickness);
                Check(sample.Position.z>=0 && sample.Direction.z>=0,"Hemisphere remains forward of local XY plane");
                Check(Math.Abs(sample.Direction.magnitude-1)<1e-6f,"Hemisphere direction stays unit length at zero radius");
                float expected=MathF.Cbrt(inner*inner*inner+(radius*radius*radius-inner*inner*inner)*radial);
                Check(Math.Abs(sample.Position.magnitude-expected)<=Math.Max(1e-6f,radius*2e-7f),"Hemisphere retains shell radii and volume sampling");
                Check((sample.Position-sample.Direction*expected).sqrMagnitude<1e-8f,"Hemisphere velocity points radially outward");
            }
            var pole=ParticleBridge.SampleHemisphere(1,0,0,0,.3f);
            var equator=ParticleBridge.SampleHemisphere(1,0,0,.5f,0);
            Check(pole.Direction==U.Vector3.forward && equator.Direction==U.Vector3.right,"Hemisphere reaches pole and equator");
            foreach(bool world in new[]{false,true})
            {
                var go=new U.GameObject("hemisphere contract");
                try
                {
                    go.transform.position=new U.Vector3(10,20,30);go.transform.rotation=U.Quaternion.Euler(15,70,25);go.transform.localScale=new U.Vector3(2,3,4);
                    var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                    var main=ps.main;main.startLifetime=10;main.startSpeed=2;main.maxParticles=64;
                    main.simulationSpace=world?U.ParticleSystemSimulationSpace.World:U.ParticleSystemSimulationSpace.Local;
                    var emission=ps.emission;emission.enabled=false;
                    ps.source=JsonDocument.Parse("""{"ShapeModule":{"enabled":true,"type":2,"radius":{"mode":0,"value":3},"radiusThickness":0,"m_Position":{"x":1,"y":2,"z":3},"m_Rotation":{"x":90,"y":20,"z":0},"m_Scale":{"x":3,"y":4,"z":5}}}""").RootElement.Clone();
                    using var bridge=new ParticleBridge(ps,scenario);
                    ps.Emit(80);var read=new U.ParticleSystem.Particle[64];Check(ps.GetParticles(read)==64,"Hemisphere uses particle API and capacity");
                    var shapeRotation=U.Quaternion.Euler(90,20,0);
                    var shape=U.Matrix4x4.TRS(new U.Vector3(1,2,3),shapeRotation,new U.Vector3(3,4,5));
                    var inverse=(world?bridge.SimulationTransform()*shape:shape).inverse;
                    var velocityToEmitter=(world?bridge.SimulationTransform():U.Matrix4x4.identity).inverse;
                    float minZ=1,maxZ=0;
                    for(int i=0;i<read.Length;i++)
                    {
                        var point=inverse.MultiplyPoint3x4(read[i].position);
                        var direction=U.Quaternion.Inverse(shapeRotation)*velocityToEmitter.MultiplyVector(read[i].velocity)/2;
                        Check(Math.Abs(point.magnitude-3)<.00002f && point.z>=-.00001f,"Shape/emitter TRS preserve hemisphere shell");
                        Check((point.normalized-direction).sqrMagnitude<1e-8f,"Velocity remains radial, without the shape's scale and with a World emitter's");
                        minZ=Math.Min(minZ,direction.z);maxZ=Math.Max(maxZ,direction.z);
                    }
                    Check(minZ<.2f && maxZ>.8f,"Live emitter samples full hemisphere");
                    var before=read[0];U.PlayerLoop.deltaTime=.25f;U.PlayerLoop.unscaledDeltaTime=.25f;bridge.Flush(1);ps.GetParticles(read);
                    Check((read[0].position-before.position-before.velocity*.25f).sqrMagnitude<1e-8f,"Hemisphere uses existing ballistic integration");
                }
                finally{U.Object.DestroyImmediate(go);}
            }
            JsonElement Shape(string extra)=>JsonDocument.Parse("{\"type\":2,\"radius\":{\"mode\":0,\"value\":1},"+extra+"}").RootElement.Clone();
            Check(ParticleBridge.SupportsHemisphere(Shape("\"radiusThickness\":0")),"Shipped unmodified Hemisphere shell supported");
            foreach(string unsupported in new[]{"\"type\":0","\"radius\":{\"mode\":1}","\"alignToDirection\":true","\"m_Texture\":{\"m_PathID\":1}","\"randomDirectionAmount\":1","\"randomPositionAmount\":1","\"sphericalDirectionAmount\":1"})
                Check(!ParticleBridge.SupportsHemisphere(Shape(unsupported)),"Unsupported modifiers retain explicit rejection");
            GD.Print($"PARTICLE_HEMISPHERE_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
