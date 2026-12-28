// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in steady animation regression. Binding, seeking and transition setup
// stay outside the allocation window; actual controller/curve sampling runs.
public partial class AnimatorAllocationContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool value, string label)
            {
                checks++;
                if (!value) throw new Exception(label);
            }
            var backend = new NativeAnimator();
            U.Animator.backend = backend;
            var owner = new U.GameObject("steady animation allocation");
            var animator = owner.AddComponent<U.Animator>();
            animator.runtimeAnimatorController = AnimatorContract.Controller();
            void Steady(string label)
            {
                for (int i = 0; i < 1024; i++) backend.Update(animator, 1f / 60);
                long begin = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 8192; i++) backend.Update(animator, 1f / 60);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - begin;
                Check(allocated == 0, label + " allocated " + allocated + " bytes");
                Check(float.IsFinite(animator.transform.localPosition.x), label + " sampled pose");
            }
            Steady("No-event clip with event dispatch enabled");
            animator.fireEvents = false;
            Steady("No-event clip with event dispatch disabled");
            animator.fireEvents = true;
            backend.CrossFade(animator, 2, 10000, 0, 0, true);
            Steady("Two evaluated no-event clips during crossfade");
            Check(backend.IsInTransition(animator, 0), "Crossfade still evaluates both states");
            U.Object.DestroyImmediate(owner);
            GD.Print($"ANIMATOR_ALLOCATION_CONTRACT_PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
