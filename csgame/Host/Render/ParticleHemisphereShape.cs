// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    internal static bool SupportsHemisphere(JsonElement shape)
    {
        if(F(shape,"type")!=2 || F(shape,"randomDirectionAmount")!=0
            || F(shape,"sphericalDirectionAmount")!=0 || F(shape,"randomPositionAmount")!=0)return false;
        if(shape.TryGetProperty("alignToDirection",out var align) && align.GetBoolean())return false;
        if(shape.TryGetProperty("m_Texture",out var texture) && texture.TryGetProperty("m_PathID",out var id) && id.GetInt64()!=0)return false;
        return shape.TryGetProperty("radius",out var radius) && F(radius,"mode")==0;
    }

    internal static (U.Vector3 Position,U.Vector3 Direction) SampleHemisphere(float radius,float thickness,float radial,float latitude,float azimuth)
    {
        // Fold a uniform sphere across its local XY plane into forward +Z.
        // This preserves shell volume and outward radial velocity, before
        // shape/emitter TRS. The original RNG sequence/phase is unverified.
        var sample=SampleSphere(radius,thickness,radial,latitude,azimuth);
        sample.Position.z=Math.Abs(sample.Position.z);
        sample.Direction.z=Math.Abs(sample.Direction.z);
        return sample;
    }
}
