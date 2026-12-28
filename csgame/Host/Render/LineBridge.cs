// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// Result constellations use independent two-point, camera-facing ribbons.
// Camera-facing expansion happens in the shader so every original camera
// sees the same world-unit width, including render-texture cameras.
sealed class LineBridge : IDisposable
{
    readonly U.LineRenderer line;
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); }
    internal Rid Scenario => scenarioNow;
    readonly ArrayMesh mesh=new();
    readonly ShaderMaterial material=new() {Shader=opaqueShader};
    int revision=-1,materialRevision=-1;
    U.Material sourceMaterial;
    bool? visible;
    uint layer;
    Transform3D? publishedTransform;
    Vector3? publishedNormal;
    Rid textureRid;
    static readonly Shader opaqueShader=new() {Code=Program(false)};
    static readonly Shader alphaShader=new() {Code=Program(true)};
    static string Program(bool alpha)=>$$"""
shader_type spatial;
render_mode unshaded, cull_disabled, {{(alpha?"blend_mix, depth_draw_never":"depth_draw_opaque")}};
uniform sampler2D main_texture : source_color, hint_default_white, filter_linear;
uniform vec4 tint : source_color=vec4(1.0);
uniform vec4 texture_st=vec4(1.0,1.0,0.0,0.0);
uniform bool transform_alignment=false;
uniform vec3 plane_normal=vec3(0.0,0.0,-1.0);
void vertex() {
    vec3 center=(MODELVIEW_MATRIX*vec4(VERTEX,1.0)).xyz;
    vec3 direction=(MODELVIEW_MATRIX*vec4(NORMAL,0.0)).xyz;
    vec3 side=vec3(-direction.y,direction.x,0.0);
    if(transform_alignment) side=cross((VIEW_MATRIX*vec4(plane_normal,0.0)).xyz,direction);
    if(dot(side,side)<0.00000001) side=vec3(1.0,0.0,0.0);
    POSITION=PROJECTION_MATRIX*vec4(center+normalize(side)*UV2.x,1.0);
    UV=UV*texture_st.xy+texture_st.zw;
}
void fragment() {
    vec4 color=texture(main_texture,UV)*COLOR*tint;
    ALBEDO=color.rgb;{{(alpha?"ALPHA=color.a;":"")}}
}
""";
    public LineBridge(U.LineRenderer line,Rid scenario)
    {
        this.line=line;
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;
        RS.InstanceSetLayerMask(instance,0);
        RS.InstanceSetBase(instance,mesh.GetRid());
        RS.InstanceGeometrySetMaterialOverride(instance,material.GetRid());
        RS.InstanceGeometrySetCastShadowsSetting(instance,RS.ShadowCastingSetting.Off);
    }
    public void Hide(){RS.InstanceSetVisible(instance,false);visible=false;}
    public void Flush(uint layerMask)
    {
        bool show=line.enabled && line.gameObject.activeInHierarchy && !line.forceRenderingOff && line.positionCount>=2;
        if(visible!=show){RS.InstanceSetVisible(instance,show);visible=show;}
        if(layer!=layerMask){RS.InstanceSetLayerMask(instance,layerMask);layer=layerMask;}
        if(!show)return;
        line.EnsureDefaultMaterial();
        var transform=line.useWorldSpace?Transform3D.Identity:MeshBridge.Transform(line.transform.localToWorldMatrix);
        if(publishedTransform!=transform){RS.InstanceSetTransform(instance,transform);publishedTransform=transform;}
        var normal=MeshBridge.Vector(line.transform.forward);
        if(publishedNormal!=normal){material.SetShaderParameter(ShaderUniforms.PlaneNormal,normal);publishedNormal=normal;}
        if(revision!=line.version)
        {
            var arrays=Geometry(line); using var own = arrays.Own();
            mesh.ClearSurfaces();mesh.AddSurface(arrays);
            // Shader extrusion must remain inside the renderer's culling box.
            var bounds=new Aabb(MeshBridge.Vector(line.GetPosition(0)),Vector3.Zero);
            for(int i=1;i<line.positionCount;i++)bounds=bounds.Expand(MeshBridge.Vector(line.GetPosition(i)));
            mesh.CustomAabb=bounds.Grow(Math.Max(Math.Abs(line.startWidth),Math.Abs(line.endWidth))*Math.Abs(line.widthMultiplier)*.5f);
            material.SetShaderParameter(ShaderUniforms.TransformAlignment,line.alignment==U.LineAlignment.TransformZ);
            revision=line.version;
        }
        var source=line.sharedMaterial;
        TargetSkip.Sampled(source.mainTexture);
        var texture=source.mainTexture?.godotTexture;
        // Empty retail line slots use our explicit solid unlit fallback.
        // Its opaque pixels participate in camera-plane depth testing; exact
        // Unity 2018 default-material parity is not established by the dump.
        var shader=texture!=null || source.color.a<1 || line.startColor.a<1 || line.endColor.a<1?alphaShader:opaqueShader;
        if(material.Shader!=shader)material.Shader=shader;
        var nextTextureRid=texture?.GetRid()??default;
        if(!ReferenceEquals(source,sourceMaterial) || source.version!=materialRevision)
        {
            // Preserve property names: StarLine's literal "color" is not an
            // alias for _Color, nor a request to normalize its 255-valued floats.
            material.SetShaderParameter(ShaderUniforms.Tint,MeshBridge.Color(source.color));
            var scale=source.mainTextureScale;var offset=source.mainTextureOffset;
            material.SetShaderParameter(ShaderUniforms.TextureSt,new Vector4(scale.x,scale.y,offset.x,offset.y));
            sourceMaterial=source;materialRevision=source.version;
        }
        if(textureRid!=nextTextureRid){material.SetTexture(ShaderUniforms.MainTexture,texture);textureRid=nextTextureRid;}
        if (RenderPipelineTrace.Enabled)
            RenderPipelineTrace.Submit("line", line, "line", source, source.mainTexture, material);
    }
    internal static Godot.Collections.Array Geometry(U.LineRenderer line)
    {
        int count=line.positionCount,segments=count<2?0:count-1+(line.loop?1:0);
        var lengths=new float[segments+1];
        for(int i=0;i<segments;i++) lengths[i+1]=lengths[i]+U.Vector3.Distance(line.GetPosition(i),line.GetPosition((i+1)%count));
        float total=lengths[segments];
        var vertices=new Vector3[segments*4];var tangents=new Vector3[vertices.Length];
        var uv=new Vector2[vertices.Length];var widths=new Vector2[vertices.Length];var colors=new Color[vertices.Length];var indices=new int[segments*6];
        for(int i=0;i<segments;i++)
        {
            var a=MeshBridge.Vector(line.GetPosition(i));var b=MeshBridge.Vector(line.GetPosition((i+1)%count));
            var tangent=(b-a).Normalized();if(tangent==Vector3.Zero)tangent=Vector3.Right;
            for(int j=0;j<4;j++)
            {
                bool end=j>=2;int endpoint=i+(end?1:0),index=i*4+j;
                float fraction=total>0?lengths[endpoint]/total:0;
                vertices[index]=end?b:a;tangents[index]=tangent;
                float u=line.textureMode switch {U.LineTextureMode.Tile=>lengths[endpoint],U.LineTextureMode.RepeatPerSegment=>end?1:0,U.LineTextureMode.DistributePerSegment=>(float)endpoint/segments,_=>fraction};
                uv[index]=new Vector2(u,j%2);
                widths[index]=new Vector2(U.Mathf.Lerp(line.startWidth,line.endWidth,fraction)*line.widthMultiplier*(j%2==0?-.5f:.5f),0);
                colors[index]=MeshBridge.Color(U.Color.Lerp(line.startColor,line.endColor,fraction));
            }
            int v=i*4,k=i*6;indices[k]=v;indices[k+1]=v+1;indices[k+2]=v+2;indices[k+3]=v+2;indices[k+4]=v+1;indices[k+5]=v+3;
        }
        var arrays=EngineValues.SurfaceArrays();
        arrays.Put(Mesh.ArrayType.Vertex, vertices);arrays.Put(Mesh.ArrayType.Normal, tangents);
        arrays.Put(Mesh.ArrayType.TexUV, uv);arrays.Put(Mesh.ArrayType.TexUV2, widths);
        arrays.Put(Mesh.ArrayType.Color, colors);arrays.Put(Mesh.ArrayType.Index, indices);return arrays;
    }
    public void Dispose(){RS.FreeRid(instance);mesh.Dispose();material.Dispose();}
}
