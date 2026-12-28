// SPDX-License-Identifier: MIT
using System;
using System.Runtime.InteropServices;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

/// Per-particle trail strips with each sample stored once. TrailGeometry keeps two
/// full vertices per sample (52 bytes each), so Game Over's rain (about 260,000
/// samples) uploaded about 27 MB a frame. Here a sample is three RGBA32F texels
/// (position + along, tangent + half width, colour) in a point texture, and a
/// fixed index/vertex buffer draws the strips: the vertex shader reads sample
/// VERTEX_ID / 2 and takes the side from VERTEX_ID's parity. The values reaching
/// the shader math are the ones TrailGeometry uploaded (see ShaderVertex), so the
/// picture is the same; the upload is about 12.5 MB.
sealed class PointTrailGeometry : IDisposable
{
    internal readonly ArrayMesh Mesh=new();
    /// Samples per texture row (three texels each).
    internal const int RowPoints=1360, RowTexels=RowPoints*3;
    internal static readonly StringName PointsName=new("trail_points");
    float[] data=Array.Empty<float>();
    int capacity,publishedCapacity,count,previousCount,rows;
    Image image;
    ImageTexture texture;
    U.Vector3 minimum,maximum;
    float margin;
    const int Floats=12;

    internal void Begin(){count=0;margin=0;minimum=new(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity);maximum=-minimum;}
    internal void ReservePoints(int points)
    {
        int needed=count+points;
        if(needed<=capacity)return;
        capacity=Math.Max(RowPoints,capacity);while(capacity<needed)capacity*=2;
        if(data.Length<capacity*Floats)Array.Resize(ref data,capacity*Floats);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal void Point(in U.Vector3 position,in U.Vector3 tangent,float along,float halfWidth,in U.Color color)
    {
        // The same handedness flip and bounds as TrailGeometry.Point.
        float z=-position.z,tangentZ=-tangent.z;
        minimum.x=Math.Min(minimum.x,position.x);minimum.y=Math.Min(minimum.y,position.y);minimum.z=Math.Min(minimum.z,z);
        maximum.x=Math.Max(maximum.x,position.x);maximum.y=Math.Max(maximum.y,position.y);maximum.z=Math.Max(maximum.z,z);
        margin=Math.Max(margin,Math.Abs(halfWidth));
        var d=data.AsSpan(count*Floats,Floats);
        d[0]=position.x;d[1]=position.y;d[2]=z;d[3]=along;
        d[4]=tangent.x;d[5]=tangent.y;d[6]=tangentZ;d[7]=halfWidth;
        d[8]=color.r;d[9]=color.g;d[10]=color.b;d[11]=color.a;
        count++;
    }
    /// Shader lines that rebuild TrailGeometry's per-vertex inputs (VERTEX, UV,
    /// CUSTOM0, CUSTOM1) for this vertex; the rest of the program is unchanged.
    internal const string ShaderUniforms="uniform highp sampler2D trail_points : filter_nearest, repeat_disable;";
    internal static readonly string ShaderVertex=$$"""
    int trail_point=VERTEX_ID/2;int trail_side=VERTEX_ID-trail_point*2;int trail_texel=trail_point*3;
    ivec2 trail_at=ivec2(trail_texel%{{RowTexels}},trail_texel/{{RowTexels}});
    // Samples past the texture are the zero-filled tail, as TrailGeometry's unused vertices.
    bool trail_inside=trail_at.y<textureSize(trail_points,0).y;
    vec4 trail_a=trail_inside?texelFetch(trail_points,trail_at,0):vec4(0.0),trail_b=trail_inside?texelFetch(trail_points,trail_at+ivec2(1,0),0):vec4(0.0),trail_c=trail_inside?texelFetch(trail_points,trail_at+ivec2(2,0),0):vec4(0.0);
    vec3 trail_vertex=trail_a.xyz;vec2 trail_uv=vec2(trail_a.w,float(trail_side));
    vec4 trail_custom0=vec4(trail_b.xyz,trail_side==0?-trail_b.w:trail_b.w);vec4 trail_custom1=trail_c;
""";
    internal void PrepareSurface(ShaderMaterial material)
    {
        if(publishedCapacity==capacity)return;
        Mesh.ClearSurfaces();var arrays=EngineValues.SurfaceArrays(); using var own = arrays.Own();
        int vertices=capacity*2;
        arrays.Put(Godot.Mesh.ArrayType.Vertex, new Vector3[vertices]);
        var indices=new int[(vertices/2-1)*6];
        for(int i=0;i<vertices/2-1;i++){int v=i*2,j=i*6;indices[j]=v;indices[j+1]=v+2;indices[j+2]=v+3;indices[j+3]=v;indices[j+4]=v+3;indices[j+5]=v+1;}
        arrays.Put(Godot.Mesh.ArrayType.Index, indices);
        Mesh.AddSurface(arrays);
        Mesh.SurfaceSetMaterial(0,material);publishedCapacity=capacity;
    }

    internal bool PrepareTexture(ShaderMaterial material,int points)
    {
        // Rows grow with the samples in use; the texture is replaced only when they do.
        int neededRows=Math.Max(1,(points+RowPoints-1)/RowPoints);
        if(neededRows<=rows && texture!=null)return false;
        rows=Math.Max(neededRows,rows+rows/4);
        if(data.Length<rows*RowPoints*Floats)Array.Resize(ref data,rows*RowPoints*Floats);
        image=Image.CreateFromData(RowTexels,rows,false,Image.Format.Rgbaf,MemoryMarshal.AsBytes(data.AsSpan(0,rows*RowPoints*Floats)));
        texture?.Dispose();texture=ImageTexture.CreateFromImage(image);
        material.SetTexture(PointsName,texture);
        return true;
    }

    internal void Publish(ShaderMaterial material,float widthToLocal)
    {
        if(count==0 && capacity==0)return;
        // Retired samples become zero-width strips at the origin, as before.
        if(count<previousCount)Array.Clear(data,count*Floats,(previousCount-count)*Floats);
        int used=Math.Max(count,previousCount);previousCount=count;
        PrepareSurface(material);
        if(!PrepareTexture(material,used) && used>0)
        {
            image.SetData(RowTexels,rows,false,Image.Format.Rgbaf,MemoryMarshal.AsBytes(data.AsSpan(0,rows*RowPoints*Floats)));
            texture.Update(image);
        }
        if(count>0)Mesh.CustomAabb=new Aabb(new Vector3(minimum.x,minimum.y,minimum.z),new Vector3(maximum.x-minimum.x,maximum.y-minimum.y,maximum.z-minimum.z)).Grow(Math.Max(margin*widthToLocal,0.001f));
    }
    public void Dispose(){Mesh.Dispose();texture?.Dispose();}
}
