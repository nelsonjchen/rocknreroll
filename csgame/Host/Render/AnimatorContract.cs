// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

/// Authored minimal serialized fixtures exercising actual controller/curve evaluation.
public partial class AnimatorContract : Node
{
    static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    static object Data(object value) => new { data = value };
    static U.AnimationClip Clip(float x, int attribute = 1) => new()
    {
        length = 2, isLooping = true,
        source = Json(new { m_ClipBindingConstant = new { genericBindings = new[] { new { path = 0, attribute, typeID = 4 } } },
            m_MuscleClip = new { m_Clip = Data(new { m_StreamedClip = new { curveCount = 0, data = Array.Empty<uint>() },
                m_DenseClip = new { m_CurveCount = 0, m_FrameCount = 0, m_SampleRate = 30, m_BeginTime = 0, m_SampleArray = Array.Empty<float>() },
                m_ConstantClip = new { data = attribute == 2 ? new[] { x, 0f, 0f, 1f } : new[] { x, 0f, 0f } } }) } })
    };
    static U.AnimationClip AnchoredClip(float value,string axis)=>RectClip(value,"m_AnchoredPosition."+axis);
    static U.AnimationClip RectClip(float value,string property)=>new()
    {
        length=2,isLooping=true,
        source=Json(new {m_ClipBindingConstant=new {genericBindings=new[]{new {path=0,attribute=U.Animator.StringToHash(property),typeID=224}}},
        m_MuscleClip=new {m_Clip=Data(new {m_StreamedClip=new {curveCount=0,data=Array.Empty<uint>()},m_DenseClip=new {m_CurveCount=0,m_FrameCount=0,m_SampleRate=30,m_BeginTime=0,m_SampleArray=Array.Empty<float>()},m_ConstantClip=new {data=new[]{value}}})}})
    };
    // Up 100 and down again in two seconds.
    static U.AnimationClip Hop()=>new()
    {
        length=2,isLooping=true,
        source=Json(new {m_ClipBindingConstant=new {genericBindings=new[]{new {path=0,attribute=U.Animator.StringToHash("m_AnchoredPosition.y"),typeID=224}}},
        m_MuscleClip=new {m_Clip=Data(new {m_StreamedClip=new {curveCount=0,data=Array.Empty<uint>()},m_DenseClip=new {m_CurveCount=1,m_FrameCount=3,m_SampleRate=1,m_BeginTime=0,m_SampleArray=new[]{0f,100f,0f}},m_ConstantClip=new {data=Array.Empty<float>()}})}})
    };
    internal static U.RuntimeAnimatorController Controller(bool exit = false, bool trigger = false, bool speedParameter = false, float cycle = 0)
    {
        var conditions = trigger ? new[] { Data(new { m_EventID = 101, m_ConditionMode = 1, m_EventThreshold = 0f }), Data(new { m_EventID = 102, m_ConditionMode = 1, m_EventThreshold = 0f }) }
            : exit ? Array.Empty<object>() : new[] { Data(new { m_EventID = 101, m_ConditionMode = 1, m_EventThreshold = 0f }) };
        var transition = Data(new { m_ConditionConstantArray = conditions, m_DestinationState = 1, m_HasExitTime = exit, m_ExitTime = .5f,
            m_TransitionDuration = 1f, m_TransitionOffset = 0f, m_HasFixedDuration = true, m_CanTransitionToSelf = false });
        object State(int index) => Data(new { m_NameID = index + 1, m_FullPathID = index + 11, m_PathID = index + 11, m_TagID = index + 21, m_Speed = speedParameter ? 2f : 1f, m_SpeedParamID = speedParameter ? 103 : 0, m_CycleOffset = cycle, m_WriteDefaultValues = true,
            m_TransitionConstantArray = index == 0 ? new[] { transition } : Array.Empty<object>(),
            m_BlendTreeConstantArray = new[] { Data(new { m_NodeArray = new[] { Data(new { m_ClipID = index }) } }) } });
        return new U.RuntimeAnimatorController { animationClips = new[] { Clip(0), Clip(10) }, source = Json(new {
            m_TOS = new object[] { new object[] { 101, "gate" }, new object[] { 102, "fire" }, new object[] { 103, "amount" }, new object[] { 104, "count" } },
            m_Controller = new { m_StateMachineArray = new[] { Data(new { m_DefaultState = 0, m_AnyStateTransitionConstantArray = Array.Empty<object>(), m_StateConstantArray = new[] { State(0), State(1) } }) },
                m_Values = Data(new { m_ValueArray = new[] { new { m_ID = 101, m_Type = 4, m_Index = 0 }, new { m_ID = 102, m_Type = 9, m_Index = 1 }, new { m_ID = 103, m_Type = 1, m_Index = 0 }, new { m_ID = 104, m_Type = 3, m_Index = 0 } } }),
                m_DefaultValues = Data(new { m_FloatValues = new[] { .25f }, m_IntValues = new[] { 2 }, m_BoolValues = new[] { false, false } }) } }) };
    }
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
            bool Near(float x, float y) => Math.Abs(x - y) < .0001f;
            var backend = new NativeAnimator(); U.Animator.backend = backend;
            U.Animator Make(U.RuntimeAnimatorController controller) { var go = new U.GameObject("animator-fixture"); var a = go.AddComponent<U.Animator>(); a.runtimeAnimatorController = controller; return a; }
            var a = Make(Controller());
            Check(a.parameterCount == 4 && Near(a.GetFloat(103), .25f) && a.GetInteger(104) == 2, "Typed parameter defaults");
            backend.Update(a, .1f); Check(!backend.IsInTransition(a, 0), "False condition must not transition");
            a.SetBool(101, true); backend.Update(a, .1f);
            Check(backend.IsInTransition(a, 0) && backend.GetState(a, 0, true).shortNameHash == 2 && backend.GetState(a, 0, false).shortNameHash == 1, "Condition enters next state without replacing current");
            backend.Update(a, .25f); Check(Near(a.transform.localPosition.x, 2.5f), "Quarter crossfade pose");
            backend.Update(a, .25f); Check(Near(a.transform.localPosition.x, 5), "Half crossfade pose");
            backend.Update(a, .5f); Check(!backend.IsInTransition(a, 0) && backend.GetState(a, 0, false).shortNameHash == 2 && Near(a.transform.localPosition.x, 10), "Crossfade completion");
            backend.Play(a, 1, 0, 0); backend.CrossFade(a, 2, .5f, 0, 0, false); backend.Update(a, .5f);
            Check(Near(a.transform.localPosition.x, 5), "Normalized crossfade duration scales by two-second source length");
            backend.Play(a, 999, 0, 0); Check(backend.IsInTransition(a, 0), "Unknown Play leaves running transition intact");
            backend.Play(a, 1, 0, .25f); Check(!backend.IsInTransition(a, 0) && Near(backend.GetState(a, 0, false).normalizedTime, .25f), "Play cancels transition and seeks");
            var t = Make(Controller(trigger: true)); t.SetTrigger(102); backend.Update(t, .1f);
            Check(t.triggers.Contains(102) && !backend.IsInTransition(t, 0), "Rejected compound condition does not consume trigger");
            t.SetBool(101, true); backend.Update(t, .1f); Check(!t.triggers.Contains(102) && backend.IsInTransition(t, 0), "Successful transition consumes trigger");
            var e = Make(Controller(exit: true)); backend.Update(e, .75f); Check(!backend.IsInTransition(e, 0), "Exit time waits");
            backend.Update(e, .25f); Check(backend.IsInTransition(e, 0), "Exit time crosses half of two-second clip");
            var parent = Controller(); var over = new U.AnimatorOverrideController { runtimeAnimatorController = parent }; over[parent.animationClips[0]] = Clip(7);
            var o = Make(over); backend.Update(o, 0); Check(Near(o.transform.localPosition.x, 7), "Override resolves base controller and replacement motion");
            Check(!backend.HasState(a, 1, 1), "Unsupported layer does not alias base layer");
            var sp = Make(Controller(speedParameter: true)); sp.speed = 3; backend.Update(sp, .1f);
            var info = backend.GetState(sp, 0, false);
            Check(Near(info.speed, 2) && Near(info.speedMultiplier, .25f) && Near(info.normalizedTime, .075f), "Separate state speed, parameter multiplier and animator speed");
            sp.SetFloat(103, 9); sp.SetBool(101, true); sp.SetTrigger(102); backend.Rebind(sp);
            Check(Near(sp.GetFloat(103), .25f) && !sp.GetBool(101) && !sp.triggers.Contains(102), "Rebind restores controller defaults and clears triggers");
            var asymmetric = Controller(); asymmetric.animationClips = new[] { Clip(10), Clip(2, 3) };
            var asym = Make(asymmetric); backend.Update(asym, 0); Check(Near(asym.transform.localPosition.x, 10), "Source-only fixture has animated position");
            backend.CrossFade(asym, 2, 1, 0, 0, true); backend.Update(asym, .25f); backend.Update(asym, .25f);
            Check(Near(asym.transform.localPosition.x, 5) && Near(asym.transform.localScale.x, 1.5f), "Source-only defaults and destination-only channels blend without feedback drift");
            backend.Update(asym, .5f); Check(Near(asym.transform.localPosition.x, 0) && Near(asym.transform.localScale.x, 2), "Asymmetric crossfade finishes at bind defaults/destination pose");
            backend.Play(asym, 1, 0, 0); backend.CrossFade(asym, 2, 0, 0, 0, true);
            Check(!backend.IsInTransition(asym, 0) && Near(asym.transform.localPosition.x, 0), "Zero-duration fade applies source-only defaults immediately");
            var rotations = Controller(); rotations.animationClips = new[] { Clip(1, 2), Clip(180, 4) };
            var rot = Make(rotations); backend.Update(rot, 0); backend.CrossFade(rot, 2, 1, 0, 0, true); backend.Update(rot, .5f);
            Check(U.Quaternion.Angle(rot.transform.localRotation, U.Quaternion.Euler(135, 0, 0)) < .01f, "Quaternion/Euler bindings share one rotation channel during fade");
            var rectController=Controller();rectController.animationClips=new[]{AnchoredClip(100,"x"),AnchoredClip(200,"y")};
            var rectGo=new U.GameObject("animated HUD",true);var rect=(U.RectTransform)rectGo.transform;rect.anchoredPosition=new U.Vector2(10,20);
            var rectAnimator=rectGo.AddComponent<U.Animator>();rectAnimator.runtimeAnimatorController=rectController;
            backend.Update(rectAnimator,0);Check(Near(rect.anchoredPosition.x,100)&&Near(rect.anchoredPosition.y,20),"RectTransform scalar anchored x preserves y");
            backend.CrossFade(rectAnimator,2,1,0,0,true);backend.Update(rectAnimator,.25f);backend.Update(rectAnimator,.25f);
            Check(Near(rect.anchoredPosition.x,55)&&Near(rect.anchoredPosition.y,110),"Anchored destination/source-only channels crossfade without feedback drift");
            backend.Update(rectAnimator,.5f);Check(Near(rect.anchoredPosition.x,10)&&Near(rect.anchoredPosition.y,200),"Anchored source-only channel returns to serialized bind default");
            // REROLL's result flash and star dust animate the size, its collection cursor the pivot.
            (U.Animator Animator, U.RectTransform Rect) Sized(string first, string second)
            {
                var controller = Controller(); controller.animationClips = new[] { RectClip(100, first), RectClip(.8f, second) };
                var go = new U.GameObject("animated picture", true); var r = (U.RectTransform)go.transform;
                r.sizeDelta = new U.Vector2(20, 40); r.pivot = new U.Vector2(.5f, .6f); r.anchoredPosition = new U.Vector2(3, 7);
                var animator = go.AddComponent<U.Animator>(); animator.runtimeAnimatorController = controller; backend.Update(animator, 0); return (animator, r);
            }
            bool At(U.Vector2 value, float x, float y) => Near(value.x, x) && Near(value.y, y);
            var (wide, wideRect) = Sized("m_SizeDelta.x", "m_Pivot.y");
            Check(At(wideRect.sizeDelta, 100, 40) && At(wideRect.pivot, .5f, .6f) && At(wideRect.anchoredPosition, 3, 7), "Animated width leaves height, pivot and position");
            backend.CrossFade(wide, 2, 1, 0, 0, true); backend.Update(wide, .25f); backend.Update(wide, .25f);
            Check(At(wideRect.sizeDelta, 60, 40) && At(wideRect.pivot, .5f, .7f) && At(wideRect.anchoredPosition, 3, 7), "Width fades to its own default while the pivot fades in, without feedback drift");
            backend.Update(wide, .5f); Check(At(wideRect.sizeDelta, 20, 40) && At(wideRect.pivot, .5f, .8f), "Width returns to its bind default");
            backend.Play(wide, 1, 0, 0); Check(At(wideRect.sizeDelta, 100, 40) && At(wideRect.pivot, .5f, .6f), "Pivot returns to its bind default on Play");
            var (tall, tallRect) = Sized("m_SizeDelta.y", "m_Pivot.x");
            Check(At(tallRect.sizeDelta, 20, 100), "Animated height leaves width");
            backend.CrossFade(tall, 2, 0, 0, 0, true); Check(At(tallRect.sizeDelta, 20, 40) && At(tallRect.pivot, .8f, .6f), "Height default and horizontal pivot");
            // Collection > Memory: the second new photo's controller starts its hop half a cycle in.
            U.Animator Hopping(float cycle)
            {
                var controller = Controller(cycle: cycle); controller.animationClips = new[] { Hop(), Hop() };
                var go = new U.GameObject("new photo", true); var animator = go.AddComponent<U.Animator>();
                animator.runtimeAnimatorController = controller; backend.Update(animator, 0); return animator;
            }
            float Up(U.Animator photo) => ((U.RectTransform)photo.transform).anchoredPosition.y;
            var photos = new[] { Hopping(0), Hopping(.5f) };
            Check(Near(Up(photos[0]), 0) && Near(Up(photos[1]), 100), "A cycle offset of half a clip starts the hop at its top");
            foreach (var photo in photos) backend.Update(photo, 1);
            Check(Near(Up(photos[0]), 100) && Near(Up(photos[1]), 0), "The two hop opposite to each other");
            Check(Near(photos[1].GetCurrentAnimatorStateInfo(0).normalizedTime, .5f), "The state's own clock has no offset");
            GD.Print($"ANIMATOR_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
