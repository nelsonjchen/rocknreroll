// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed class AnimatorTickReceiver : U.MonoBehaviour
{
    public Action Callback;
    public void TickEvent() => Callback?.Invoke();
}

/// Opt-in checks for Tick's frozen scene membership and reusable scratch storage.
public partial class AnimatorTickContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
            var backend = new NativeAnimator();
            U.Animator.backend = backend;
            var owners = new List<U.GameObject>();
            U.Animator Make(string name, Action callback = null)
            {
                var go = new U.GameObject(name); owners.Add(go);
                var animator = go.AddComponent<U.Animator>();
                animator.runtimeAnimatorController = AnimatorContract.Controller();
                if (callback != null)
                {
                    go.AddComponent<AnimatorTickReceiver>().Callback = callback;
                    animator.runtimeAnimatorController.animationClips[0].events = new[]
                    {
                        new U.AnimationEvent { time = 0, functionName = "TickEvent" }
                    };
                }
                return animator;
            }

            var calls = new List<string>();
            U.Animator second = null, late = null;
            Make("first", () =>
            {
                calls.Add("first");
                second.enabled = false;
                late.gameObject.SetActive(true);
                Make("new", () => calls.Add("new"));
            });
            second = Make("second", () => calls.Add("second"));
            late = Make("late", () => calls.Add("late")); late.gameObject.SetActive(false);
            backend.Tick();
            Check(string.Join(",", calls) == "first", "Callback activation and creation wait for next Tick; disabled snapshot member skipped");
            backend.Tick();
            Check(string.Join(",", calls) == "first,late,new", "Next snapshot preserves scene query order");
            // The 2-player pause shows copies of the playing characters, which run on unscaled time.
            foreach (var updateMode in new[] { U.AnimatorUpdateMode.UnscaledTime, U.AnimatorUpdateMode.Normal })
            {
                var source = Make("character"); source.updateMode = updateMode;
                var copy = U.Object.Instantiate(source.gameObject); owners.Add(copy);
                Check(copy.GetComponent<U.Animator>().updateMode == updateMode, "A copied Animator keeps update mode " + updateMode);
            }
            foreach (var go in owners) U.Object.DestroyImmediate(go);
            backend.Tick();

            // No event dispatch or scene changes: only the recurring Tick path.
            // Warm the query, states, list capacity and runtime before measuring.
            owners.Clear();
            for (int i = 0; i < 225; i++) Make("steady");
            for (int i = 0; i < 100; i++) backend.Tick();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) backend.Tick();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(allocated == 0, "Warmed Tick with 225 animators allocates no snapshot storage: " + allocated);
            var first = U.Object.FindObjectsOfType<U.Animator>();
            var other = U.Object.FindObjectsOfType<U.Animator>();
            first[0] = null;
            Check(other.Length == 225 && other[0] != null, "Public object query arrays retain independent ownership");
            foreach (var go in owners) U.Object.DestroyImmediate(go);
            backend.Tick();
            GD.Print($"AnimatorTickContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
