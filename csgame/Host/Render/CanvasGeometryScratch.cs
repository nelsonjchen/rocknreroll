// SPDX-License-Identifier: MIT
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Canvas submission copies arrays synchronously. Each NativeCanvas owns its
// scratch space; none of these arrays are retained as a drawing command.
internal sealed class CanvasGeometryScratch
{
    internal readonly Vector2[] Points=new Vector2[4], Uvs=new Vector2[4];
    internal readonly Vector2[] TrianglePoints=new Vector2[3], TriangleUvs=new Vector2[3];
    readonly Color[] colors=new Color[1];
    internal Color[] Tint(Color color) { colors[0]=color; return colors; }
    internal static Vector2[] Quad(Vector2[] target,Vector2 a,Vector2 b,Vector2 c,Vector2 d)
    { target[0]=a; target[1]=b; target[2]=c; target[3]=d; return target; }
}

internal readonly struct CanvasSpace(U.Matrix4x4 local,U.Rect root,float scale,float depthPerUnit=0)
{
    internal float Scale => depthPerUnit == 0 || local.m23 == 0 ? scale : scale * DepthScale(local.m23);
    float DepthScale(float z) => 1f / (1f + z * depthPerUnit);

    // The text layout box depends on the linear transform only. Subtracting
    // translated corners introduces subpixel jitter while credits scroll.
    internal Vector2 Extent(float width,float height)
    {
        var diagonal=local.MultiplyVector(new U.Vector3(width,-height,0));
        return new Vector2(diagonal.x*Scale,-diagonal.y*Scale);
    }
    internal Vector2 Point(float x,float y)
    {
        var p=local.MultiplyPoint3x4(new U.Vector3(x,y,0));
        if (depthPerUnit != 0 && p.z != 0)
        {
            // Project offset graphics toward the camera's optical center.
            // The canvas quad itself remains at the reference plane distance.
            var center = root.center;
            float perspective = DepthScale(p.z);
            p.x = center.x + (p.x - center.x) * perspective;
            p.y = center.y + (p.y - center.y) * perspective;
        }
        return new Vector2((p.x-root.xMin)*scale,(root.yMax-p.y)*scale);
    }
}

public partial class NativeCanvas
{
    readonly CanvasGeometryScratch geometry=new();
}
