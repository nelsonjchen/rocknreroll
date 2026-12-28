// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// A screen camera under a later opaque one that fills the screen is not rendered: nothing of its image is left to see.
/// On the Home Planet that is the loading screen's camera, which stays on, sees every layer and so drew the whole planet
/// with 4x MSAA under the planet's own camera. Its callbacks, pose and buffers stay, so it draws again in the very frame
/// the later camera goes. `--no-covered-camera-skip` (debug/test) draws them all.
public sealed partial class NativeRenderHost
{
    internal static bool SkipsCoveredCameras = Array.IndexOf(LaunchArgs.Get(), "--no-covered-camera-skip") < 0;
    /// Frames both cameras draw together first, so that the covered one's pipelines and buffers are made as before.
    const int CoveredWarmFrames = 4;

    /// The last camera of this frame that hides every earlier screen camera, or null.
    U.Camera CoveringCamera()
    {
        if (!SkipsCoveredCameras || !RenderTrim.Enabled || StereoEyes.Enabled || StereoEyes.Immersive || CollisionDebugView.Visible) return null;
        U.Camera covering = null;
        foreach (var c in frameCameras)
        {
            if (!c || !c.isActiveAndEnabled || c.targetTexture != null) continue;
            if (CameraTransparency(c))
            {
                // The zoom trail keeps the images of the cameras below it: a cover over that camera hides none of them.
                if ((!views.TryGetValue(c, out var view) || view.Effects.MayUse(c)) && CameraEffects.FeedbackOn(c)) break;
                continue;
            }
            var rect = c.pixelRect;
            if (rect.x <= 0 && rect.y <= 0 && rect.xMax >= ScreenWidth && rect.yMax >= ScreenHeight) covering = c;
        }
        return covering;
    }

    void SkipCovered(U.Camera c, View view, U.Camera covering)
    {
        // Something that reads this camera's image, or that builds on its last one, needs it drawn. A script after the
        // render may copy it at any time (the Collection's TV): ImageRead says so only from the first copy on.
        if (covering == null || c.targetTexture != null || view.ImageRead || cameraCallbacks.TryGetValue(c, out var callbacks) && callbacks.HasPostRender || view.Effects.KeepsHistory || CameraEffects.FeedbackOn(c)) { view.CoveredBy = null; return; }
        if (!ReferenceEquals(view.CoveredBy, covering)) { view.CoveredBy = covering; view.CoveredFrames = 0; }
        if (view.CoveredFrames < CoveredWarmFrames) { view.CoveredFrames++; return; }
        view.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        view.ShowOutput(false);
    }

    sealed partial class View
    {
        public U.Camera CoveredBy;
        public int CoveredFrames;
    }
}
