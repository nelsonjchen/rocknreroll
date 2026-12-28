// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

public sealed class AnimationEventReceiver:U.MonoBehaviour
{
    public readonly List<string> Calls=new();
    public U.Object Reference;
    public void End(){Calls.Add("end");U.Object.Destroy(gameObject);}
    public void Ping()=>Calls.Add("ping");
    public void Float(float value)=>Calls.Add("float:"+value);
    public void Integer(int value)=>Calls.Add("int:"+value);
    public void Text(string value)=>Calls.Add("text:"+value);
    public void Asset(U.Object value){Reference=value;Calls.Add("asset");}
    public void Event(U.AnimationEvent value)=>Calls.Add("event:"+value.isFiredByAnimator+":"+value.animatorStateInfo.shortNameHash);
    public void Change(){Calls.Add("change");GetComponent<U.Animator>().Play(2,0,0);}
}
public partial class AnimationEventContract:Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool value,string name){checks++;if(!value)throw new Exception(name);}
            var backend=new NativeAnimator();U.Animator.backend=backend;
            (U.Animator,AnimationEventReceiver) Make(params U.AnimationEvent[] events)
            {
                var controller=AnimatorContract.Controller();controller.animationClips[0].events=events;
                var go=new U.GameObject("event-owner");var receiver=go.AddComponent<AnimationEventReceiver>();
                var animator=go.AddComponent<U.Animator>();animator.runtimeAnimatorController=controller;return(animator,receiver);
            }
            U.AnimationEvent Ping(float time)=>new(){time=time,functionName="Ping"};
            var (life,receiver)=Make(new U.AnimationEvent{time=1f/3,functionName="End"});life.runtimeAnimatorController.animationClips[0].isLooping=false;
            backend.Update(life,.2f);Check(receiver.Calls.Count==0,"No event before source tutorial effect lifetime");
            backend.Update(life,.14f);Check(receiver.Calls.Count==1,"Skipped frame crosses authored End callback");
            U.PlayerLoop.EndOfFrame();Check(!life && !receiver,"Original deferred destruction removes event owner");
            var (once,rOnce)=Make(Ping(.25f));once.runtimeAnimatorController.animationClips[0].isLooping=false;
            backend.Update(once,.5f);backend.Update(once,3);backend.Update(once,0);Check(rOnce.Calls.Count==1,"Nonloop endpoint does not replay event");
            var (loop,rLoop)=Make(Ping(.25f));backend.Update(loop,4.5f);Check(rLoop.Calls.Count==3,"Long frame dispatches every crossed loop");
            rLoop.Calls.Clear();loop.Play(1,0,2.5f);loop.speed=-1;backend.Update(loop,4.9f);Check(rLoop.Calls.Count==3,"Reverse playback traverses each crossed event");
            var (entry,rEntry)=Make(Ping(0),Ping(2));backend.Update(entry,0);backend.Update(entry,0);Check(rEntry.Calls.Count==1,"Entry zero event fires once without preceding-cycle endpoint");
            entry.Play(1,0,0);backend.Update(entry,.1f);Check(rEntry.Calls.Count==2,"Explicit replay of same state restarts entry event");
            var (muted,rMuted)=Make(Ping(.25f));muted.fireEvents=false;backend.Update(muted,.5f);muted.fireEvents=true;backend.Update(muted,.1f);Check(rMuted.Calls.Count==0,"Disabled events are not deferred for later replay");
            var (seek,rSeek)=Make(Ping(.25f));seek.Play(1,0,.5f);backend.Update(seek,.1f);Check(rSeek.Calls.Count==0,"Seeking does not dispatch skipped interval");
            var asset=new U.GameObject("event-reference");
            var (typed,rTyped)=Make(new(){time=.1f,functionName="Float",floatParameter=1.5f},new(){time=.1f,functionName="Integer",intParameter=7},new(){time=.1f,functionName="Text",stringParameter="original"},new(){time=.1f,functionName="Asset",objectReferenceParameter=asset},new(){time=.1f,functionName="Event"});
            backend.Update(typed,.2f);Check(string.Join(",",rTyped.Calls)=="float:1.5,int:7,text:original,asset,event:True:1" && rTyped.Reference==asset,"Typed arguments and stable same-time callback order");
            var (change,rChange)=Make(new(){time=.1f,functionName="Change"},Ping(.2f));backend.Update(change,.3f);
            Check(string.Join(",",rChange.Calls)=="change" && change.GetCurrentAnimatorStateInfo(0).shortNameHash==2,"Callback Play cancels subsequent events from stale state");
            var clone=typed.runtimeAnimatorController.animationClips[0].events;clone[0].functionName="bad";
            Check(typed.runtimeAnimatorController.animationClips[0].events[0].functionName=="Float","Returned event records do not mutate clip");
            var (fade,rFade)=Make(Ping(.25f));fade.runtimeAnimatorController.animationClips[1].events=new[]{Ping(.25f)};
            backend.CrossFade(fade,2,1,0,0,true);backend.Update(fade,.5f);Check(rFade.Calls.Count==2,"Both evaluated crossfade states dispatch traversed events");
            GD.Print($"ANIMATION_EVENT_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
