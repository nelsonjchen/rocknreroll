// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;
public sealed class ParticleStopReceiver:U.MonoBehaviour
{
    public int Count;
    public bool Restart;
    void OnParticleSystemStopped(){Count++;if(Restart)GetComponent<U.ParticleSystem>().Play(false);}
}
public partial class ParticleLifetimeContract:Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
            U.ParticleSystem Make(U.ParticleSystemStopAction action)
            {
                var go=new U.GameObject("finite-effect");var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                var main=ps.main;main.duration=.8f;main.loop=false;main.startLifetime=1;main.startSpeed=0;main.stopAction=action;
                var emission=ps.emission;emission.enabled=false;return ps;
            }
            void Step(U.ParticleSystem ps,ParticleBridge bridge,float dt){U.PlayerLoop.deltaTime=dt;U.PlayerLoop.unscaledDeltaTime=dt;bridge.Flush(1);ps.DispatchCompletion();}
            var ps=Make(U.ParticleSystemStopAction.Callback);var receiver=ps.gameObject.AddComponent<ParticleStopReceiver>();using var bridge=new ParticleBridge(ps,scenario);
            ps.Emit(1);Step(ps,bridge,.8f);Check(receiver.Count==0 && ps.particleCount==1,"Finite emission duration does not destroy surviving particles");
            Step(ps,bridge,.21f);Check(receiver.Count==1 && ps.isStopped && !ps.IsAlive(false),"Final particle death stops finite emitter and delivers callback");
            Step(ps,bridge,1);Check(receiver.Count==1,"Stopped notification is delivered exactly once");
            ps.Play(false);receiver.Restart=true;Step(ps,bridge,1);Check(receiver.Count==2 && ps.isPlaying && ps.time==0,"Callback can restart a new playback");receiver.Restart=false;
            var main=ps.main;main.startDelay=.5f;Step(ps,bridge,1);Check(receiver.Count==2 && ps.isPlaying,"Start delay extends finite emission window");
            ps.Pause(false);Step(ps,bridge,2);Check(ps.isPaused && !ps.isPlaying && receiver.Count==2,"Paused empty emitter does not complete");
            Check(ps.IsAlive(false),"Paused emitter still has future emission time");
            ps.Play(false);Step(ps,bridge,.31f);Check(receiver.Count==3,"Resuming preserves elapsed duration and completes normally");
            main.loop=true;ps.Play(false);Step(ps,bridge,10);Check(receiver.Count==3 && ps.isPlaying,"Empty looping emitter remains playing");
            ps.Emit(1);ps.Stop(false,U.ParticleSystemStopBehavior.StopEmitting);Step(ps,bridge,.5f);Check(receiver.Count==3,"Explicit StopEmitting drains remaining particles");
            Step(ps,bridge,.6f);Check(receiver.Count==4,"Explicit stopped emitter completes when drained");
            ps.Play(false);ps.Emit(1);ps.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);Step(ps,bridge,0);Check(receiver.Count==5,"Stop-and-clear completes at next particle step");
            ps.Play(false);ps.Clear(false);Step(ps,bridge,0);Check(receiver.Count==5 && ps.isPlaying,"Clear alone does not stop playback");
            var disabled=Make(U.ParticleSystemStopAction.Disable);using var disableBridge=new ParticleBridge(disabled,scenario);Step(disabled,disableBridge,1);Check(!disabled.gameObject.activeSelf && disabled.isStopped,"Disable action deactivates owner");
            var destroyed=Make(U.ParticleSystemStopAction.Destroy);using var destroyBridge=new ParticleBridge(destroyed,scenario);Step(destroyed,destroyBridge,1);Check(destroyed,"Destroy action follows deferred object lifecycle");U.PlayerLoop.EndOfFrame();Check(!destroyed,"Completed tutorial effect owner is destroyed at end of frame");
            GD.Print($"PARTICLE_LIFETIME_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
        finally{RenderingServer.FreeRid(scenario);}
    }
}
