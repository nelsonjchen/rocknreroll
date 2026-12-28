// SPDX-License-Identifier: MIT
using System;
using System.Reflection;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

public sealed partial class NativeAnimator
{
    // Events belong to a traversed interval, not the sampled pose. Seeking or
    // repeatedly sampling an endpoint must not replay earlier callbacks.
    bool FireEvents(U.Animator animator,State state,int index,float previous,float current,bool entering,int revision)
    {
        var clip=Clip(state,index);
        if(clip==null || clip.eventData.Length==0 || !float.IsFinite(previous) || !float.IsFinite(current)) return true;
        var events=clip.eventData;
        bool forward=current>=previous;
        bool looping=clip.isLooping && clip.length>0;
        long first=looping?(long)Math.Floor(Math.Min(previous,current)/clip.length)-1:0;
        long last=looping?(long)Math.Floor(Math.Max(previous,current)/clip.length):0;
        for(long cycle=forward?first:last;forward?cycle<=last:cycle>=first;cycle+=forward?1:-1)
        {
            for(int i=forward?0:events.Length-1;forward?i<events.Length:i>=0;i+=forward?1:-1)
            {
                var evt=events[i];
                if(!float.IsFinite(evt.time) || evt.time<0 || evt.time>clip.length) continue;
                double at=evt.time+(looping?cycle*(double)clip.length:0);
                bool crossed=forward?at>previous && at<=current:at<previous && at>=current;
                if(!crossed && !(entering && evt.time==0 && at==previous)) continue;
                DispatchEvent(animator,evt,Info(animator,state,index,current));
                if(!IsCurrent(animator,state,revision) || !animator.isActiveAndEnabled) return false;
            }
        }
        return true;
    }
    static void DispatchEvent(U.Animator animator,U.AnimationEvent source,U.AnimatorStateInfo state)
    {
        bool received=false;
        // A callback may remove components or destroy/rebind the owner.
        foreach(var component in animator.gameObject.components.ToArray())
        {
            if(component is not U.MonoBehaviour behaviour || !behaviour) continue;
            var method=U.MessageCache.For(component.GetType()).Named(source.functionName);
            if(method==null) continue;
            var parameters=method.GetParameters();object argument=null;
            if(parameters.Length==1)
            {
                var type=parameters[0].ParameterType;
                if(type==typeof(float)) argument=source.floatParameter;
                else if(type==typeof(int)) argument=source.intParameter;
                else if(type==typeof(string)) argument=source.stringParameter;
                else if(type==typeof(U.AnimationEvent))
                {
                    var evt=source.Copy();evt.isFiredByAnimator=true;evt.animatorStateInfo=state;argument=evt;
                }
                else if(typeof(U.Object).IsAssignableFrom(type) && (source.objectReferenceParameter==null || type.IsInstanceOfType(source.objectReferenceParameter))) argument=source.objectReferenceParameter;
                else continue;
            }
            received=true;
            try {method.Invoke(behaviour,parameters.Length==0?null:new[]{argument});}
            catch(TargetInvocationException e){U.Debug.LogException(e.InnerException??e,behaviour);}
            if(!animator) break;
        }
        if(!received && source.messageOptions==U.SendMessageOptions.RequireReceiver)
            U.Debug.LogError($"AnimationEvent '{source.functionName}' on '{animator.name}' has no receiver");
    }
}
