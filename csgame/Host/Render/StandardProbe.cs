// SPDX-License-Identifier: MIT
// Parts follow Unity's built-in shaders (MIT, Copyright (c) 2016 Unity Technologies): THIRD-PARTY-NOTICES.md.
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Packed Unity SH polynomials, in the original (unreflected) normal frame.
/// The shipped native directional builder normalizes the L2 Lambert kernel
/// by 16*pi/17, giving (3 + 16*cos + 15*cos*cos)/34, rather than a second
/// per-pixel directional pass. Standard evaluates L2 at vertices and L0/L1
/// at fragments.
internal readonly record struct StandardProbe(Vector4 Ar, Vector4 Ag, Vector4 Ab,
    Vector4 Br, Vector4 Bg, Vector4 Bb, Vector3 C)
{
    /// Two of Unity's four vertex lights (Shade4PointLights): the place with 25/range^2 in w, and the linear color.
    internal Vector4 Point0 { get; init; }
    internal Vector4 Point1 { get; init; }
    internal Vector3 PointColor0 { get; init; }
    internal Vector3 PointColor1 { get; init; }

    internal static StandardProbe FromSerialized(JsonElement probe)
    {
        // The serialized coefficients include normalization for this basis.
        // Each band holds nine terms, in red, green, blue order.
        float Coefficient(int index) => FieldReader.F(probe, $"sh[{index,2}]");
        Vector4 Linear(int band) => new(Coefficient(band + 3), Coefficient(band + 1),
            Coefficient(band + 2), Coefficient(band) - Coefficient(band + 6));
        Vector4 Quadratic(int band) => new(Coefficient(band + 4), Coefficient(band + 5),
            3f * Coefficient(band + 6), Coefficient(band + 7));
        return new(Linear(0), Linear(9), Linear(18), Quadratic(0), Quadratic(9), Quadratic(18),
            new Vector3(Coefficient(8), Coefficient(17), Coefficient(26)));
    }

    public static StandardProbe operator +(StandardProbe a, StandardProbe b) =>
        a with { Ar = a.Ar + b.Ar, Ag = a.Ag + b.Ag, Ab = a.Ab + b.Ab, Br = a.Br + b.Br, Bg = a.Bg + b.Bg, Bb = a.Bb + b.Bb, C = a.C + b.C };

    internal static StandardProbe Directional(U.Vector3 direction, Color linearColor)
    {
        float x=direction.x,y=direction.y,z=direction.z;
        var a=new Vector4(8f/17*x,8f/17*y,8f/17*z,4f/17-5f/68*(3*z*z-1));
        var b=new Vector4(15f/17*x*y,15f/17*y*z,15f/68*(3*z*z-1),15f/17*z*x);
        var c=new Vector3(linearColor.R,linearColor.G,linearColor.B)*(15f/68*(x*x-y*y));
        return new(a*linearColor.R,a*linearColor.G,a*linearColor.B,
            b*linearColor.R,b*linearColor.G,b*linearColor.B,c);
    }

    /// Unity gives a point light only to renderers whose world box comes within its range.
    static bool Reaches(U.Light light,U.Renderer renderer)
    {
        var skin=renderer as U.SkinnedMeshRenderer;
        var mesh=skin?skin.sharedMesh:renderer.GetComponent<U.MeshFilter>()?.sharedMesh;
        if(!mesh)return true;
        var box=skin?skin.localBounds:mesh.bounds;
        var matrix=(skin && skin.rootBone?skin.rootBone:renderer.transform).localToWorldMatrix;
        U.Vector3 away=light.transform.position-matrix.MultiplyPoint3x4(box.center),half=box.extents;
        float Gap(float distance,float x,float y,float z)=>Mathf.Max(0,Mathf.Abs(distance)-Mathf.Abs(x*half.x)-Mathf.Abs(y*half.y)-Mathf.Abs(z*half.z));
        float dx=Gap(away.x,matrix.m00,matrix.m01,matrix.m02),dy=Gap(away.y,matrix.m10,matrix.m11,matrix.m12),dz=Gap(away.z,matrix.m20,matrix.m21,matrix.m22);
        return dx*dx+dy*dy+dz*dz<=light.range*light.range;
    }

    /// Which point lights reach a renderer, a bit each: draws that share a material share its lights too.
    internal static int PointMask(U.Renderer renderer,U.Light[] lights)
    {
        int mask=0;
        for(int i=0;lights!=null && i<lights.Length && i<26;i++)
            if(lights[i].type==U.LightType.Point && lights[i].isActiveAndEnabled && Reaches(lights[i],renderer))mask|=1<<i;
        return mask;
    }

    internal static StandardProbe Secondary(U.Renderer renderer,U.Light[] lights,U.Light primary)
    {
        var result=default(StandardProbe);
        if(lights==null)return result;
        int points=0;
        foreach(var light in lights)
        {
            // The shipped Fastest policy has pixelLightCount0. The brightest
            // directional is still per-pixel; other Auto/NotImportant
            // directionals are SH, and point lights (the credits' small Home Planet
            // and Space Mushroom carry one each) light the vertices. ForcePixel,
            // additional pixel passes and spot lights are separate, unported paths.
            if(light==primary || !light.isActiveAndEnabled || light.type is not (U.LightType.Directional or U.LightType.Point)
                || light.renderMode==U.LightRenderMode.ForcePixel
                || ((uint)light.cullingMask&(1u<<renderer.gameObject.layer))==0)continue;
            if(light.type==U.LightType.Point && !Reaches(light,renderer))continue;
            var color=MeshBridge.Color(light.color).SrgbToLinear()*light.intensity;
            if(light.type==U.LightType.Point)
            {
                var at=light.transform.position;
                var place=new Vector4(at.x,at.y,-at.z,25f/Mathf.Max(light.range*light.range,1e-6f));
                var linear=new Vector3(color.R,color.G,color.B);
                if(points==0)result=result with{Point0=place,PointColor0=linear};
                else if(points==1)result=result with{Point1=place,PointColor1=linear};
                points++;
                continue;
            }
            result += Directional(-light.transform.forward, color);
        }
        return result;
    }
}
