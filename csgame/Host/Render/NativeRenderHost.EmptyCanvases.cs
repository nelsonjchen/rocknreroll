// SPDX-License-Identifier: MIT
using System;
using Godot;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// A camera's canvas that holds nothing is neither cleared nor drawn. REROLL keeps such canvases on screen all the
/// time (in a mission the one over the HUD's 3D models), and each cost a clear of a screen-sized half-float image and
/// a quad over the whole screen that changed no pixel. Decided after the canvases have drawn (FramePreDraw), so what
/// appears is seen in that very frame. `--no-empty-canvas-skip` (debug/test) draws them all.
public sealed partial class NativeRenderHost
{
    internal static bool SkipsEmptyCanvases = Array.IndexOf(LaunchArgs.Get(), "--no-empty-canvas-skip") < 0;

    void SkipEmptyCanvases()
    {
        ulong frame = Engine.GetProcessFrames();
        if (!SkipsEmptyCanvases || TargetSkip.CanvasesDrawn != frame) return;
        foreach (var view in views.Values)
        {
            if (!view.Submitted) continue;
            foreach (var plane in view.Canvases.Values)
                // A merged view shows the canvas image itself, over the screen: nothing, when both are clear.
                if (plane.SkipEmpty(frame) && view.Direct && view.LastTransparent == true) view.BlankOutput(true);
        }
    }

    sealed partial class View
    {
        bool blank;
        /// On the canvas item alone: the node, whose Visible the flush keeps, would queue a redraw each time.
        public void BlankOutput(bool value)
        {
            if (blank == value) return;
            blank = value; RS.CanvasItemSetVisible(Output.GetCanvasItem(), !value && Output.Visible);
        }
    }
}
