// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    bool donutShape,donutLoop;
    float donutTube,donutArcSpeed,donutRandomDirection,donutClock;

    // Unity's Donut (type 17): a ring of `radius` in local XY with a circular tube of
    // `donutRadius`, filled by radiusThickness. The shipped swirl walks the ring in Loop
    // arc mode (cycles per second) with fully random, then spherized, directions.
    internal static bool SupportsDonut(JsonElement shape)
    {
        if(F(shape,"type")!=17 || F(shape,"randomPositionAmount")!=0)return false;
        if(shape.TryGetProperty("alignToDirection",out var align) && align.GetBoolean())return false;
        if(shape.TryGetProperty("m_Texture",out var texture) && texture.TryGetProperty("m_PathID",out var id) && id.GetInt64()!=0)return false;
        return shape.TryGetProperty("radius",out var radius) && F(radius,"mode")==0
            && shape.TryGetProperty("arc",out var arc) && F(arc,"mode") is 0 or 1
            && F(arc,"spread")==0 && Math.Abs(F(arc,"value",360)-360)<.001f
            && (F(arc,"mode")==0 || (arc.TryGetProperty("speed",out var speed) && F(speed,"minMaxState")==0));
    }

    void ConfigureDonut(JsonElement shape)
    {
        donutShape=SupportsDonut(shape);if(!donutShape)return;
        donutTube=F(shape,"donutRadius",.2f);donutRandomDirection=F(shape,"randomDirectionAmount");
        var arc=shape.GetProperty("arc");donutLoop=F(arc,"mode")==1;
        donutArcSpeed=donutLoop?F(arc.GetProperty("speed"),"scalar",1):0;
    }

    (U.Vector3 Position,U.Vector3 Direction) SampleDonut(float radius,float thickness,float spherical,float shapeTime)
    {
        float azimuth=donutLoop?shapeTime*donutArcSpeed:(float)random.NextDouble();
        float theta=(azimuth-MathF.Floor(azimuth))*2*MathF.PI;
        // The retail loop advances counterclockwise from -X in shape space.
        var outward=new U.Vector3(-MathF.Cos(theta),-MathF.Sin(theta),0);
        float inner=donutTube*(1-Math.Clamp(thickness,0,1));
        float r=MathF.Sqrt(inner*inner+(donutTube*donutTube-inner*inner)*(float)random.NextDouble());
        float phi=(float)random.NextDouble()*2*MathF.PI;
        var normal=outward*MathF.Cos(phi)+U.Vector3.forward*MathF.Sin(phi);
        var position=outward*radius+normal*r;
        var direction=normal;
        if(donutRandomDirection!=0)
            direction=U.Vector3.Lerp(direction,RandomUnit(random),donutRandomDirection).normalized;
        if(spherical!=0 && position.sqrMagnitude>0)
            direction=U.Vector3.Lerp(direction,position.normalized,spherical).normalized;
        return(position,direction);
    }
}
