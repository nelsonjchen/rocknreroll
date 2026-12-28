// SPDX-License-Identifier: MIT
using System;
using System.Reflection;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

public partial class ParticleColorContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
            void Near(U.Color actual,U.Color expected,string name,float tolerance=.00001f)=>Check(
                Math.Abs(actual.r-expected.r)<tolerance && Math.Abs(actual.g-expected.g)<tolerance
                && Math.Abs(actual.b-expected.b)<tolerance && Math.Abs(actual.a-expected.a)<tolerance,name);
            U.Gradient Ramp(U.Color a,U.Color b)
            {
                var gradient=new U.Gradient();
                gradient.SetKeys(new[]{new U.GradientColorKey(a,0),new U.GradientColorKey(b,1)},new[]{new U.GradientAlphaKey(a.a,0),new U.GradientAlphaKey(b.a,1)});
                return gradient;
            }
            var low=Ramp(new U.Color(.1f,.2f,.3f,.2f),new U.Color(.4f,.5f,.6f,.3f));
            var high=Ramp(new U.Color(.7f,.6f,.5f,.8f),new U.Color(.9f,.8f,.7f,1));
            var range=new U.MinMaxGradient {mode=U.ParticleSystemGradientMode.TwoGradients,gradientMin=low,gradientMax=high};
            foreach(float time in new[]{-.5f,0,.3f,1,1.5f})foreach(float weight in new[]{-.5f,0,.25f,1,1.5f})
                Near(range.Evaluate(time,weight),U.Color.Lerp(low.Evaluate(U.Mathf.Clamp01(time)),high.Evaluate(U.Mathf.Clamp01(time)),weight),"Independent time and selection in two gradients");
            Near(range.Evaluate(.3f),high.Evaluate(.3f),"One-argument API selects the upper gradient");
            var colors=new U.MinMaxGradient(U.Color.red,U.Color.blue);
            Near(colors.Evaluate(.8f,.2f),new U.Color(.8f,0,.2f,1),"Two colors use selection, not time or fixed midpoint");
            Near(colors.Evaluate(.2f),U.Color.blue,"One-argument API selects the upper color");
            var randomColor=new U.MinMaxGradient {mode=U.ParticleSystemGradientMode.RandomColor,gradientMax=high};
            Near(randomColor.Evaluate(.1f,.7f),high.Evaluate(.1f),"Retail 2018 RandomColor API samples at time");

            // Serialized colors are not gradients. A constant-mode lifetime
            // module must not accidentally use its stale saved maxGradient.
            var json=JsonDocument.Parse("""{"minMaxState":0,"maxColor":{"r":0.2,"g":0.4,"b":0.6,"a":0.8}}""").RootElement.Clone();
            Near(ParticleLoader.GradientOf(json).Evaluate(.3f),new U.Color(.2f,.4f,.6f,.8f),"Constant lifetime payload decodes its color");

            var go=new U.GameObject("particle color contract");
            var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
            var main=ps.main;main.startLifetime=10;main.startSpeed=0;main.maxParticles=64;main.duration=2;main.loop=true;main.startDelay=.5f;
            var emission=ps.emission;emission.enabled=false;
            using(var bridge=new ParticleBridge(ps,scenario))
            {
                // Real emitter birth and public GetParticles, not just helpers.
                main.startColor=high;ps.time=1;ps.Emit(8);
                var particles=new U.ParticleSystem.Particle[64];int count=ps.GetParticles(particles);
                for(int i=0;i<count;i++)Near(particles[i].startColor,(U.Color)(U.Color32)high.Evaluate(.25f),"Birth color follows emitter age");
                ps.Clear(false);ps.time=3;ps.Emit(1);ps.GetParticles(particles);
                Near(particles[0].startColor,(U.Color)(U.Color32)high.Evaluate(.25f),"Loop birth phase wraps after start delay");
                ps.Clear(false);main.loop=false;ps.time=7;ps.Emit(1);ps.GetParticles(particles);
                Near(particles[0].startColor,(U.Color)(U.Color32)high.Evaluate(1),"Finite birth phase clamps at end");
                ps.Clear(false);main.startColor=colors;ps.Emit(32);ps.GetParticles(particles);
                bool varied=false;for(int i=0;i<32;i++)
                {
                    var tint=(U.Color)particles[i].startColor;
                    Check(tint.r>=0 && tint.r<=1 && tint.b>=0 && tint.b<=1 && Math.Abs(tint.r+tint.b-1)<.008f && tint.g==0,"Two-color birth selection stays in authored range");
                    varied|=particles[i].startColor.r!=particles[0].startColor.r;
                }
                Check(varied,"Birth colors span the range instead of the fixed midpoint");

                typeof(ParticleBridge).GetField("colorEnabled",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bridge,true);
                typeof(ParticleBridge).GetField("colorCurve",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bridge,range);
                var publishedColor=typeof(ParticleBridge).GetMethod("ParticleColor",BindingFlags.Instance|BindingFlags.NonPublic);
                ps.Clear(false);particles[0]=new U.ParticleSystem.Particle {startLifetime=10,remainingLifetime=7,startSize=1,startColor=U.Color.white,randomSeed=123};ps.SetParticles(particles,1);
                void Publish(float dt,float age)
                {
                    U.PlayerLoop.deltaTime=dt;U.PlayerLoop.unscaledDeltaTime=dt;bridge.Flush(1);
                    ps.GetParticles(particles);
                    var expected=range.Evaluate(age,ParticleBridge.ParticleRandom(123,24));
                    Near((U.Color)publishedColor.Invoke(bridge,new object[]{particles[0]}),expected,"Particle/trail publisher retains stable range selection");
                }
                Publish(0,.3f);Publish(.5f,.35f);ps.Pause(false);Publish(2,.35f);
                Check(ps.GetParticles(particles)==1 && particles[0].randomSeed==123 && particles[0].startColor.a==255,"Lifetime modulation preserves stored seed/start color");
                typeof(ParticleBridge).GetField("colorCurve",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(bridge,randomColor);
                var randomLifetime=(U.Color)publishedColor.Invoke(bridge,new object[]{particles[0]});
                Near(randomLifetime,high.Evaluate(ParticleBridge.ParticleRandom(123,24)),"Emitter supplies stable random time to RandomColor API");
                particles[0].remainingLifetime=1;
                Near((U.Color)publishedColor.Invoke(bridge,new object[]{particles[0]}),randomLifetime,"Random lifetime color stays stable as particle ages");
            }
            U.Object.DestroyImmediate(go);
            GD.Print($"PARTICLE_COLOR_CONTRACT PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PrintErr(e);GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
