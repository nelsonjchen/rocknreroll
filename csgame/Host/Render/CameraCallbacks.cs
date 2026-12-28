// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// A render submission owns its receiver snapshot. Components created by a
// callback join the next submission; destroyed/disabled receivers are skipped.
internal sealed class CameraCallbacks
{
    readonly U.Camera camera;
    U.RenderTexture target;
    readonly List<U.MonoBehaviour> receivers = new();
    bool completed;

    internal CameraCallbacks(U.Camera camera)
    {
        this.camera = camera;
        Capture();
    }

    // Reuse only between submissions. This is a copied receiver snapshot, not
    // a live component walk: a receiver added by Pre joins the next frame.
    internal void Capture()
    {
        completed = false;
        target = camera.targetTexture;
        receivers.Clear();
        foreach (var component in camera.gameObject.components)
            if (component is U.MonoBehaviour receiver && receiver) receivers.Add(receiver);
    }

    /// A script on this camera runs after its render, and may copy its image.
    internal bool HasPostRender
    {
        get
        {
            foreach (var receiver in receivers) if (receiver && U.MessageCache.For(receiver.GetType()).OnPostRender != null) return true;
            return false;
        }
    }

    internal void BeforeRender()
    {
        Dispatch(false);
        SelectTarget();
    }
    internal void SelectTarget() { if (camera) target = camera.targetTexture; }
    internal void AfterRender()
    {
        if (completed) return;
        completed = true;
        Dispatch(true);
    }

    void Dispatch(bool after)
    {
        if (!camera || !camera.isActiveAndEnabled) return;
        var previousCamera = U.Camera.current;
        var previousTarget = U.RenderTexture.active;
        U.Camera.current = camera;
        U.RenderTexture.active = target;
        try
        {
            foreach (var receiver in receivers)
            {
                if (!camera || !camera.isActiveAndEnabled) break;
                if (!receiver || !receiver.isActiveAndEnabled) continue;
                var messages = U.MessageCache.For(receiver.GetType());
                U.Lifecycle.Safe(after ? messages.OnPostRender : messages.OnPreRender, receiver);
            }
        }
        finally
        {
            U.Camera.current = previousCamera;
            U.RenderTexture.active = previousTarget;
        }
    }
}
