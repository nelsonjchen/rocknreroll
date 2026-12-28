// SPDX-License-Identifier: MIT
using System;
using System.Reflection;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in lifetime-range checks. GPU publication is verified separately in a
// window; Dummy rendering cannot read back MultiMesh buffers.
public partial class ParticleRangeContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        var go=new U.GameObject("particle lifetime ranges");
        try
        {
            int checks=0;
            void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
            var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
            var main=ps.main;main.startSpeed=0;main.startLifetime=10;
            var emission=ps.emission;emission.enabled=false;
            using var bridge=new ParticleBridge(ps,scenario);
            void Set(string name,object value)=>typeof(ParticleBridge).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bridge,value);
            var range=new U.MinMaxCurve {mode=U.ParticleSystemCurveMode.TwoCurves,curveMultiplier=2,
                curveMin=U.AnimationCurve.Linear(0,.1f,1,.5f),curveMax=U.AnimationCurve.Linear(0,.8f,1,1)};
            var p=new U.ParticleSystem.Particle {startLifetime=10,remainingLifetime=7,startSize=3,randomSeed=123};
            Check(bridge.ParticleScale(p)==p.startSize3D && bridge.SheetFrame(p)==0,"Disabled modules retain stored size and frame zero");
            Set("sizeEnabled",true);Set("sizeCurve",range);Set("sheetEnabled",true);Set("frameCurve",range);Set("tilesX",8);Set("tilesY",4);
            float minSize=float.MaxValue,maxSize=float.MinValue;int minFrame=int.MaxValue,maxFrame=int.MinValue;
            for(uint seed=1;seed<=128;seed++)
            {
                p.randomSeed=seed;
                float selection=-1;
                foreach(float age in new[]{.1f,.3f,.8f})
                {
                    p.remainingLifetime=(1-age)*p.startLifetime;
                    float low=range.curveMin.Evaluate(age)*2,high=range.curveMax.Evaluate(age)*2;
                    var scale=bridge.ParticleScale(p);float value=scale.x/3;
                    Check(value>=low && value<=high && scale.x==scale.y && scale.y==scale.z,"Uniform size stays inside both authored curves");
                    float inferred=(value-low)/(high-low);
                    if(selection>=0)Check(Math.Abs(inferred-selection)<.00001f,"Size selection stays fixed as particle ages");
                    selection=inferred;
                    Check(bridge.SheetFrame(p)>=Math.Floor(low*32) && bridge.SheetFrame(p)<=Math.Floor(high*32),"Sheet frame stays in authored range");
                    Check(bridge.ParticleScale(p)==bridge.ParticleScale(p) && bridge.SheetFrame(p)==bridge.SheetFrame(p),"Repeated publication never resamples");
                    if(age==.3f){minSize=Math.Min(minSize,value);maxSize=Math.Max(maxSize,value);minFrame=Math.Min(minFrame,bridge.SheetFrame(p));maxFrame=Math.Max(maxFrame,bridge.SheetFrame(p));}
                }
            }
            Check(maxSize-minSize>.5f && maxFrame-minFrame>10,"Different particles retain visible size and sheet variation");
            var particles=new[]{p};ps.SetParticles(particles,1);ps.GetParticles(particles);
            Check(bridge.ParticleScale(p)==bridge.ParticleScale(particles[0]) && bridge.SheetFrame(p)==bridge.SheetFrame(particles[0]),"Public particle round trip preserves selections");
            var trailSize=typeof(ParticleBridge).GetMethod("ParticleSize",BindingFlags.Instance|BindingFlags.NonPublic);
            Check((float)trailSize.Invoke(bridge,new object[]{p})==bridge.ParticleScale(p).x,"Trail width and sprite size share the lifetime range");
            Set("sizeCurve",new U.MinMaxCurve(.4f));Set("frameCurve",new U.MinMaxCurve(.75f));
            Check(Math.Abs(bridge.ParticleScale(p).x-1.2f)<.00001f && bridge.SheetFrame(p)==24,"Constant modules preserve previous results");
            Set("singleRow",true);Check(bridge.SheetFrame(p)==6,"Single-row sheets retain their frame span");
            Set("sizeCurve",range);Set("frameCurve",range);Set("separateSize",true);Set("sizeY",new U.MinMaxCurve(.2f,.6f));Set("sizeZ",new U.MinMaxCurve(.1f));
            var separate=bridge.ParticleScale(p);
            Check(Math.Abs(separate.y-1.8f)<.00001f && Math.Abs(separate.z-.3f)<.00001f,"Separate axes retain their previous selection policy");
            // Photo collection deletion sparks: 1x2 atlas, ten cycles,
            // linear frame curve with the authored just-below-one multiplier.
            Set("singleRow",false);Set("tilesX",1);Set("tilesY",2);Set("sheetCycles",10f);
            Set("frameCurve",new U.MinMaxCurve(.9998999834f,U.AnimationCurve.Linear(0,0,1,1)));
            for(int cycle=0;cycle<10;cycle++)foreach(float phase in new[]{.1f,.4f,.6f,.9f})
            {
                float age=(cycle+phase)/10;
                p.remainingLifetime=(1-age)*p.startLifetime;
                Check(bridge.SheetFrame(p)==(phase<.5f?0:1),"Each original spark cycle visits both atlas rows");
            }
            Set("singleRow",true);Set("tilesX",8);Set("tilesY",4);
            p.remainingLifetime=p.startLifetime*(1-.175f);
            Check(bridge.SheetFrame(p)==5,"Single-row cycles retain their own frame span");
            Set("sheetCycles",0f);Check(bridge.SheetFrame(p)==0,"Zero cycles hold the curve's initial frame");
            Set("sheetCycles",1f);Set("singleRow",false);Set("frameCurve",range);
            p.remainingLifetime=p.startLifetime*(1-.3f);
            Check(bridge.SheetFrame(p)==(int)Math.Floor(range.Evaluate(.3f,ParticleBridge.ParticleRandom(p.randomSeed,26))*32),"Single-cycle ranges preserve the existing stable selection");
            long before=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1000;i++){bridge.ParticleScale(p);bridge.SheetFrame(p);}
            Check(GC.GetAllocatedBytesForCurrentThread()==before,"Warm range evaluation allocates no managed memory");
            GD.Print($"PARTICLE_RANGE_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
        finally{U.Object.DestroyImmediate(go);RenderingServer.FreeRid(scenario);}
    }
}
