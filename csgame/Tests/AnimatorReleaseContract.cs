using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The animator's lookups hold no controller or material that nothing else uses. Headless.
public partial class AnimatorReleaseContract : Node
{
    public override void _Ready()
    {
        int failures = 0;
        void Check(bool passed, string what)
        {
            if (passed) return;
            failures++;
            GD.PrintErr($"[animator-release] {what}");
        }

        var backend = new NativeAnimator();
        U.Animator.backend = backend;
        var controller = Play(backend);
        var material = Colour();
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Check(!controller.IsAlive, "a controller outlived the last animator that played it");
        Check(!material.IsAlive, "a material outlived the last renderer whose colour was animated");
        GC.KeepAlive(backend);

        GD.Print($"[animator-release] {failures} failed");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Play(NativeAnimator backend)
    {
        var owner = new U.GameObject("left");
        var animator = owner.AddComponent<U.Animator>();
        var controller = AnimatorContract.Controller();
        animator.runtimeAnimatorController = controller;
        backend.Update(animator, 1f / 60);
        U.Object.DestroyImmediate(owner);
        backend.Tick(); // drops the animator's own state
        return new WeakReference(controller);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Colour()
    {
        var owner = new U.GameObject("coloured");
        var renderer = owner.AddComponent<U.MeshRenderer>();
        var material = new U.Material((U.Shader)null);
        renderer.sharedMaterial = material;
        typeof(NativeAnimator).GetMethod("ColorProperty", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { renderer, 1u, 0 });
        U.Object.DestroyImmediate(owner);
        return new WeakReference(material);
    }
}
