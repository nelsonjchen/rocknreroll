// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeRenderHost
{
    readonly Queue<PreparedCameraPasses> cameraPassPreparations = new();
    readonly Queue<(U.Camera Camera, bool TargetPass)> inactiveTargets = new();

    public static void PrepareInactiveTarget(U.Camera camera)
    {
        if (RenderPipelineWarm.Enabled && !StereoEyes.Enabled && camera && camera.targetTexture &&
            U.RenderHost.Current is NativeRenderHost renderer)
            renderer.inactiveTargets.Enqueue((camera, false));
    }

    internal sealed class PreparedCameraPasses : IDisposable
    {
        readonly NativeRenderHost host;
        readonly List<U.Camera> staged = new();
        IEnumerator<int> steps;

        internal PreparedCameraPasses(NativeRenderHost host, IReadOnlyList<U.GameObject> roots)
        {
            this.host = host;
            steps = host.WarmCameraPasses(roots, staged).GetEnumerator();
        }

        internal bool PrepareNext() => steps?.MoveNext() == true;

        internal void Activate()
        {
            // Active scene ownership now releases these views on destruction.
            staged.Clear();
            Dispose();
        }

        public void Dispose()
        {
            steps?.Dispose();
            steps = null;
            foreach (var camera in staged)
                if (host.views.Remove(camera, out var view)) view.Dispose();
            staged.Clear();
        }
    }

    internal static PreparedCameraPasses PrepareCameraPasses(IReadOnlyList<U.GameObject> roots)
    {
        if (!RenderPipelineWarm.Enabled || StereoEyes.Enabled || U.RenderHost.Current is not NativeRenderHost renderer)
            return null;
        var preparation = new PreparedCameraPasses(renderer, roots);
        renderer.cameraPassPreparations.Enqueue(preparation);
        return preparation;
    }

    bool PrepareCameraPassFrame()
    {
        // A full-size render buffer first allocates when its viewport draws.
        // Submit each allocation on its own frame while the old scene plays.
        while (cameraPassPreparations.TryPeek(out var preparation))
        {
            if (preparation.PrepareNext()) return true;
            cameraPassPreparations.Dequeue();
        }
        while (inactiveTargets.TryDequeue(out var request))
        {
            var (camera, targetPass) = request;
            if (!camera || camera.isActiveAndEnabled || !camera.targetTexture ||
                camera.clearFlags is not (U.CameraClearFlags.Color or U.CameraClearFlags.Skybox) ||
                camera.rect.width <= 0 || camera.rect.height <= 0)
                continue;
            if (!targetPass)
            {
                if (!views.TryGetValue(camera, out var view)) view = CreateView(camera, hidden: true);
                WarmCameraView(view, camera);
                inactiveTargets.Enqueue((camera, true));
                TracePreparedPass("camera", camera.name, view.LastSize);
                return true;
            }
            var texture = camera.targetTexture;
            if (targets.TryGetValue(texture, out var target))
            {
                // Allocating a target node is separate from drawing it. A
                // disabled, unread preview can allocate its buffers on an
                // empty pass before the real camera starts producing pixels.
                if (submittedTargets.Contains(texture) || texture.hostOtherUse ||
                    texture.hostCanvasFrame == Engine.GetProcessFrames()) continue;
            }
            else if (views.TryGetValue(camera, out var view))
            {
                view.PreparedTargetSource = texture;
                target = view.PreparedTarget ??= CreateTarget(texture);
            }
            else continue;
            target.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            TracePreparedPass("target", texture.name, target.Size);
            return true;
        }
        return false;
    }

    IEnumerable<int> WarmCameraPasses(IReadOnlyList<U.GameObject> roots, List<U.Camera> staged)
    {
        var cameras = new List<U.Camera>();
        var passes = new List<U.Canvas>();
        var branches = new Stack<U.GameObject>(roots);
        while (branches.TryPop(out var go))
        {
            if (!go.activeSelf) continue;
            foreach (var component in go.components)
            {
                if (component is U.Camera { enabled: true } camera && camera.rect.width > 0 && camera.rect.height > 0)
                    cameras.Add(camera);
                if (component is U.Canvas { enabled: true } canvas)
                {
                    var root = canvas.rootCanvas;
                    if (root.renderMode == U.RenderMode.ScreenSpaceCamera && (root == canvas || canvas.overrideSorting))
                        passes.Add(canvas);
                }
            }
            foreach (var child in go.transform.children) branches.Push(child.gameObject);
        }

        foreach (var camera in cameras)
        {
            var view = CreateView(camera, hidden: true);
            staged.Add(camera);
            WarmCameraView(view, camera);
            TracePreparedPass("camera", camera.name, view.LastSize);
            yield return 0;

            if (camera.targetTexture is { } target && !targets.ContainsKey(target))
            {
                // Keep the compositor private until the live camera first
                // requests it. Scripts still see the original texture state.
                view.PreparedTargetSource = target;
                view.PreparedTarget = CreateTarget(target);
                view.PreparedTarget.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                TracePreparedPass("target", target.name, view.PreparedTarget.Size);
                yield return 0;
            }

            foreach (var pass in passes)
            {
                if (pass.rootCanvas.worldCamera != camera) continue;
                var plane = new CameraCanvasPlane(host, pass, camera, scenario);
                view.Canvases.Add(pass, plane);
                plane.RenderBefore(view.Viewport);
                plane.PrepareTarget(view.LastSize);
                TracePreparedPass("canvas", pass.name, view.LastSize);
                yield return 0;
            }
        }
    }

    void WarmCameraView(View view, U.Camera camera)
    {
        view.LastSize = ViewPixels(camera, CameraSize(camera));
        // Forward+ makes the same pipelines at any size, and the screen-sized buffers when the camera draws for
        // real: a pause menu made ready held 0.3 GB for cameras that it never or only later shows.
        view.Shrunk = view.Warm = ViewMerge.Exact && !ViewMerge.Verify;
        view.Viewport.Size = view.Shrunk ? new Vector2I(2, 2) : view.LastSize;
        view.DirectFrames = view.HiddenFrames = 0;
        view.Viewport.UseHdr2D = (view.LastHdr = compatibility || host.GameViewport.UseHdr2D && camera.targetTexture == null).Value;
        view.Viewport.TransparentBg = (view.LastTransparent = CameraTransparency(camera)).Value;
        view.Viewport.Msaa3D = (view.LastMsaa = CameraMsaa(camera)).Value;
        view.World = view.Viewport.World3D;
        view.Camera.CullMask = 0;
        // An already-retained view needs to restore its live mask on use.
        view.LastCull = null;
        view.Camera.Environment ??= CameraEnvironment();
        view.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    static void TracePreparedPass(string kind, string name, Vector2I size)
    {
        if (RenderPipelineTrace.Enabled)
            GD.Print($"[viewport-prepared] frame={Engine.GetProcessFrames()} kind={kind} name={name} size={size}");
    }
}
