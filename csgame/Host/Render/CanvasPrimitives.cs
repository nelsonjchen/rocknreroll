// SPDX-License-Identifier: MIT
using Godot;

namespace KatamariReroll.Host.Render;

// Image, tiled/sliced image and TMP submissions already have triangle/quad
// topology. Preserve it when an animation collapses or mirrors the geometry;
// polygon triangulation can reject these valid intermediate UI mesh states.
internal static class CanvasPrimitives
{
    // AddPrimitive wants a colour per corner. It copies them at once; canvases draw on the main thread.
    static readonly Color[] triangle = new Color[3], quad = new Color[4];

    // A primitive's corners travel with the draw itself. A triangle array or polygon makes GPU buffers
    // each time a picture moves, and now and then the driver spent 7-70 ms in the kernel on one of them.
    internal static void Submit(Rid item, Vector2[] points, Color[] colors, Vector2[] uvs, Rid texture)
    {
        if (points.Length is 3 or 4)
        {
            if (colors.Length == 1)
            {
                var corners = points.Length == 3 ? triangle : quad;
                System.Array.Fill(corners, colors[0]);
                colors = corners;
            }
            RenderingServer.CanvasItemAddPrimitive(item, points, colors, uvs, texture);
        }
        else
            RenderingServer.CanvasItemAddPolygon(item, points, colors, uvs, texture);
    }
}
