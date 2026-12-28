using System;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Switching an Animator off pauses it; switching its GameObject off resets it.
/// REROLL switches off the Animator of every prop that leaves the view, and asks
/// for a state again only when the simulation's animation number changes. Headless.
public partial class AnimatorDisableContract : Node
{
    const int Idle = 1, Walk = 2, Gate = 101, Fire = 102, Amount = 103, Count = 104;

    public override void _Ready()
    {
        int checks = 0, failures = 0;
        void Check(bool passed, string what)
        {
            checks++;
            if (passed) return;
            failures++;
            GD.PrintErr($"[animator-disable] {what}");
        }
        static bool Near(float a, float b) => Math.Abs(a - b) < .0001f;

        var backend = new NativeAnimator();
        U.Animator.backend = backend;
        U.Animator Walking(string name, U.GameObject parent = null)
        {
            var go = new U.GameObject(name);
            if (parent != null) go.transform.SetParent(parent.transform, false);
            var animator = go.AddComponent<U.Animator>();
            animator.runtimeAnimatorController = AnimatorContract.Controller();
            backend.Update(animator, .1f);
            animator.Play(Walk, 0);
            backend.Update(animator, .5f);
            animator.SetBool(Gate, true); animator.SetTrigger(Fire); animator.SetFloat(Amount, 9); animator.SetInteger(Count, 7);
            return animator;
        }
        U.AnimatorStateInfo Now(U.Animator a) => a.GetCurrentAnimatorStateInfo(0);
        bool Kept(U.Animator a) => a.GetBool(Gate) && a.triggers.Contains(Fire) && Near(a.GetFloat(Amount), 9) && a.GetInteger(Count) == 7;
        bool Reset(U.Animator a) => Now(a).shortNameHash == Idle && Near(Now(a).normalizedTime, 0)
            && !a.GetBool(Gate) && !a.triggers.Contains(Fire) && Near(a.GetFloat(Amount), .25f) && a.GetInteger(Count) == 2;

        // A prop leaves the view and comes back.
        var prop = Walking("culled prop");
        prop.enabled = false;
        Check(Now(prop).shortNameHash == Walk && Near(Now(prop).normalizedTime, .25f), "a culled prop keeps its state and time");
        Check(Kept(prop), "a culled prop keeps its parameters");
        prop.transform.localPosition = new U.Vector3(3, 0, 0);
        prop.enabled = true;
        Check(Near(prop.transform.localPosition.x, 3), "coming back alone writes no pose");
        backend.Update(prop, .5f);
        Check(Near(prop.transform.localPosition.x, 10) && Near(Now(prop).normalizedTime, .5f), "the first frame back continues the same clip");

        // Leaving the view halfway through a fade.
        var fading = Walking("fading prop");
        backend.CrossFade(fading, Idle, 1, 0, 0, true);
        backend.Update(fading, .25f);
        fading.enabled = false; fading.enabled = true;
        Check(fading.IsInTransition(0), "a culled prop keeps its fade");
        backend.Update(fading, .25f);
        Check(Near(fading.transform.localPosition.x, 5), "the fade goes on where it stopped");

        // The HUD replays its pop-ins when its canvas comes back.
        var own = Walking("own object");
        own.gameObject.SetActive(false);
        Check(Reset(own), "deactivating the object resets the Animator");
        own.gameObject.SetActive(true);
        backend.Update(own, 0);
        Check(Near(own.transform.localPosition.x, 0), "a reactivated object shows its default state");

        var canvas = new U.GameObject("canvas");
        var child = Walking("child", canvas);
        canvas.SetActive(false);
        Check(Reset(child), "deactivating a parent resets the Animator");

        var off = Walking("switched off first");
        off.enabled = false;
        off.gameObject.SetActive(false); off.gameObject.SetActive(true);
        off.enabled = true;
        Check(Reset(off), "deactivating the object resets a disabled Animator too");

        var kept = Walking("keeps its state");
        kept.keepAnimatorControllerStateOnDisable = true;
        kept.gameObject.SetActive(false); kept.gameObject.SetActive(true);
        Check(Now(kept).shortNameHash == Walk && Kept(kept), "keepAnimatorControllerStateOnDisable outlives a deactivation");

        GD.Print($"[animator-disable] {checks} checks, {failures} failed");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
