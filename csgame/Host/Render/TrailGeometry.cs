// SPDX-License-Identifier: MIT
using System;
using System.Runtime.InteropServices;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

// Persistent strip topology. Zero-width endpoints separate trails without
// changing indices, so each frame updates typed buffers instead of rebuilding
// and repacking a mesh surface. No particle/history samples are dropped.
// The game draws PointTrailGeometry and TrailRibbon; this is what the contracts
// compare the first with.
sealed class TrailGeometry : IDisposable
{
    internal readonly ArrayMesh Mesh=new();
    float[] positions=Array.Empty<float>(),attributes=Array.Empty<float>();
    int capacity,publishedCapacity,count,previousCount;
    U.Vector3 minimum,maximum;
    float margin;
    const int AttributeFloats=10; // UV, tangent/width, color (all full precision)
    internal void Begin(){count=0;margin=0;minimum=new(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity);maximum=-minimum;}
    void Reserve(int needed)
    {
        if(needed<=capacity)return;
        capacity=Math.Max(256,capacity);while(capacity<needed)capacity*=2;
        Array.Resize(ref positions,capacity*3);Array.Resize(ref attributes,capacity*AttributeFloats);
    }
    internal void Point(U.Vector3 position,U.Vector3 tangent,float along,float halfWidth,U.Color color)
    {
        Reserve(count+2);
        // Convert handedness directly into the typed buffers. Godot's vector
        // helpers cross an assembly boundary for every trail sample; only the
        // final AABB needs native engine value types.
        float z=-position.z,tangentZ=-tangent.z;
        minimum.x=Math.Min(minimum.x,position.x);minimum.y=Math.Min(minimum.y,position.y);minimum.z=Math.Min(minimum.z,z);
        maximum.x=Math.Max(maximum.x,position.x);maximum.y=Math.Max(maximum.y,position.y);maximum.z=Math.Max(maximum.z,z);
        margin=Math.Max(margin,Math.Abs(halfWidth));
        for(int side=0;side<2;side++)
        {
            int p=count*3,a=count*AttributeFloats;
            positions[p]=position.x;positions[p+1]=position.y;positions[p+2]=z;
            attributes[a]=along;attributes[a+1]=side;
            attributes[a+2]=tangent.x;attributes[a+3]=tangent.y;attributes[a+4]=tangentZ;attributes[a+5]=(side*2-1)*halfWidth;
            attributes[a+6]=color.r;attributes[a+7]=color.g;attributes[a+8]=color.b;attributes[a+9]=color.a;count++;
        }
    }
    internal void Publish(ShaderMaterial material,float widthToLocal)
    {
        if(count==0 && capacity==0)return;
        // Clear retired vertices; untouched capacity has always been zero.
        if(count<previousCount){Array.Clear(positions,count*3,(previousCount-count)*3);Array.Clear(attributes,count*AttributeFloats,(previousCount-count)*AttributeFloats);}
        int uploaded=Math.Max(count,previousCount);previousCount=count;
        if(publishedCapacity!=capacity)
        {
            Mesh.ClearSurfaces();var arrays=EngineValues.SurfaceArrays(); using var own = arrays.Own();
            arrays.Put(Godot.Mesh.ArrayType.Vertex, new Vector3[capacity]);
            arrays.Put(Godot.Mesh.ArrayType.TexUV, new Vector2[capacity]);
            arrays.Put(Godot.Mesh.ArrayType.Custom0, new float[capacity*4]);
            arrays.Put(Godot.Mesh.ArrayType.Custom1, new float[capacity*4]);
            var indices=new int[(capacity/2-1)*6];
            for(int i=0;i<capacity/2-1;i++){int v=i*2,j=i*6;indices[j]=v;indices[j+1]=v+2;indices[j+2]=v+3;indices[j+3]=v;indices[j+4]=v+3;indices[j+5]=v+1;}
            arrays.Put(Godot.Mesh.ArrayType.Index, indices);
            var flags=Godot.Mesh.ArrayFormat.FlagUseDynamicUpdate
                | (Godot.Mesh.ArrayFormat)((ulong)Godot.Mesh.ArrayCustomFormat.RgbaFloat<<(int)Godot.Mesh.ArrayFormat.FormatCustom0Shift)
                | (Godot.Mesh.ArrayFormat)((ulong)Godot.Mesh.ArrayCustomFormat.RgbaFloat<<(int)Godot.Mesh.ArrayFormat.FormatCustom1Shift);
            Mesh.AddSurface(arrays, flags);
            Mesh.SurfaceSetMaterial(0,material);publishedCapacity=capacity;
#if DEBUG
            var format=(RenderingServer.ArrayFormat)Mesh.SurfaceGetFormat(0);
            if(RenderingServer.MeshSurfaceGetFormatVertexStride(format,capacity)!=12 || RenderingServer.MeshSurfaceGetFormatAttributeStride(format,capacity)!=40
                || RenderingServer.MeshSurfaceGetFormatOffset(format,capacity,(int)Godot.Mesh.ArrayType.TexUV)!=0
                || RenderingServer.MeshSurfaceGetFormatOffset(format,capacity,(int)Godot.Mesh.ArrayType.Custom0)!=8
                || RenderingServer.MeshSurfaceGetFormatOffset(format,capacity,(int)Godot.Mesh.ArrayType.Custom1)!=24)
                throw new InvalidOperationException("Unexpected native trail vertex buffer layout");
#endif
        }
        if(uploaded>0)
        {
            Mesh.SurfaceUpdateVertexRegion(0,0,MemoryMarshal.AsBytes(positions.AsSpan(0,uploaded*3)));
            Mesh.SurfaceUpdateAttributeRegion(0,0,MemoryMarshal.AsBytes(attributes.AsSpan(0,uploaded*AttributeFloats)));
        }
        if(count>0)Mesh.CustomAabb=new Aabb(new Vector3(minimum.x,minimum.y,minimum.z),new Vector3(maximum.x-minimum.x,maximum.y-minimum.y,maximum.z-minimum.z)).Grow(Math.Max(margin*widthToLocal,0.001f));
    }
    public void Dispose()=>Mesh.Dispose();
}
