// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    internal static bool SupportsCircle(JsonElement shape)
    {
        // The shipped circles use a full random arc or evenly spaced bursts.
        // Other arc modes and direction/texture modifiers need their own port.
        if(F(shape,"type")!=10 || F(shape,"randomDirectionAmount")!=0
            || F(shape,"sphericalDirectionAmount")!=0 || F(shape,"randomPositionAmount")!=0)return false;
        if(shape.TryGetProperty("alignToDirection",out var align) && align.GetBoolean())return false;
        if(shape.TryGetProperty("m_Texture",out var texture) && texture.TryGetProperty("m_PathID",out var id) && id.GetInt64()!=0)return false;
        return shape.TryGetProperty("radius",out var radius) && F(radius,"mode")==0
            && shape.TryGetProperty("arc",out var arc) && F(arc,"mode") is 0 or 3
            && F(arc,"spread")==0 && Math.Abs(F(arc,"value",360)-360)<.001f;
    }

    internal static (U.Vector3 Position,U.Vector3 Direction) SampleCircle(float radius,float thickness,float radial,float azimuth)
    {
        // Uniform annulus area in local XY. Direction remains radial even at
        // the center or zero radius. Burst callers supply ordinal / full count,
        // so capacity limits and expired births do not redistribute survivors.
        // This is not an oracle for the retail engine's random stream/phase.
        radius=Math.Max(0,radius);float inner=radius*(1-Math.Clamp(thickness,0,1));
        float r=MathF.Sqrt(inner*inner+(radius*radius-inner*inner)*Math.Clamp(radial,0,1));
        float theta=azimuth*2*MathF.PI;
        var direction=new U.Vector3(MathF.Cos(theta),MathF.Sin(theta),0);
        return(direction*r,direction);
    }
}
