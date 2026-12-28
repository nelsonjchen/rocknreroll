// SPDX-License-Identifier: MIT
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Reassigning Shader rebuilds Godot's material data even for the same shader.
// Retain bindings so stable emitters do not recreate Metal argument buffers
// (whose copy queue is synchronously drained before rendering each segment).
internal struct ParticleMaterialPublication
{
    static readonly StringName pivotName=new("mesh_pivot");
    static readonly StringName legacyTintName=new("legacy_tint"),coreColorName=new("core_color");
    static readonly StringName litTintName=new("particle_tint"),litColorName=new("particle_light_color"),
        litDirectionName=new("particle_light_direction"),litAmbientName=new("particle_ambient");
    static readonly int tintId=U.Shader.PropertyToID("_Color"),stId=U.Shader.PropertyToID("_MainTex_ST"),
        lightColorId=U.Shader.PropertyToID("g_dirLightColor"),lightDirectionId=U.Shader.PropertyToID("g_dirLightPosition");
    Shader shader;
    Texture2D texture;
    Rid textureRid;
    Vector2 tileSize;
    Vector3 pivot;
    int alignment,renderMode;
    bool bound,tilesSet,geometrySet,meshMode;
    bool legacySet,stSet,lightingSet,coreSet;
    Vector4 legacyTint,coreColor;
    Vector2 legacyScale,legacyOffset;
    Vector3 litTint,litColor,litDirection,litAmbient;

    internal void Bind(ShaderMaterial material,Shader nextShader,Texture2D nextTexture)
    {
        bool first=!bound;
        if(first || !ReferenceEquals(shader,nextShader))
        {
            material.Shader=nextShader;
            shader=nextShader;
            legacySet=stSet=lightingSet=coreSet=false;
        }
        var nextRid=nextTexture?.GetRid()??default;
        if(first || !ReferenceEquals(texture,nextTexture) || textureRid!=nextRid)
        {
            material.SetTexture(ShaderUniforms.MainTexture,nextTexture);
            texture=nextTexture;textureRid=nextRid;
        }
        bound=true;
    }

    internal void TileSize(ShaderMaterial material,Vector2 value)
    {
        if(!tilesSet || tileSize!=value)
            material.SetShaderParameter(ShaderUniforms.TileSize,value);
        tileSize=value;tilesSet=true;
    }

    internal void LegacyAdditive(ShaderMaterial material,U.Material source,U.MaterialPropertyBlock block)
    {
        var tint=LegacyAdditiveTint(source,block);
        if(!legacySet || legacyTint!=tint) material.SetShaderParameter(legacyTintName,tint);
        legacyTint=tint;legacySet=true;
        TextureTransform(material,source,block);
    }

    // Mobile/Particles/Additive2's _Color, live: the VS dash ring fades with it.
    internal void CoreAdditive(ShaderMaterial material,U.Material source,U.MaterialPropertyBlock block)
    {
        object value=null;
        if(block==null || !block.properties.TryGetValue(tintId,out value)) source.properties.TryGetValue(tintId,out value);
        Vector4 next;
        if(value is U.Vector4 raw) next=new Vector4(raw.x,raw.y,raw.z,raw.w);
        else {var c=MeshBridge.Color(value is U.Color color?color:U.Color.white).SrgbToLinear();next=new Vector4(c.R,c.G,c.B,c.A);}
        if(!coreSet || coreColor!=next) material.SetShaderParameter(coreColorName,next);
        coreColor=next;coreSet=true;
        TextureTransform(material,source,block);
    }

    internal void TextureTransform(ShaderMaterial material,U.Material source,U.MaterialPropertyBlock block)
    {
        var scale=new Vector2(source.mainTextureScale.x,source.mainTextureScale.y);
        var offset=new Vector2(source.mainTextureOffset.x,source.mainTextureOffset.y);
        if(block!=null && block.properties.TryGetValue(stId,out var st) && st is U.Vector4 transform)
        {
            scale=new Vector2(transform.x,transform.y);offset=new Vector2(transform.z,transform.w);
        }
        if(!stSet || legacyScale!=scale) material.SetShaderParameter(ShaderUniforms.UvScale,scale);
        if(!stSet || legacyOffset!=offset) material.SetShaderParameter(ShaderUniforms.UvOffset,offset);
        legacyScale=scale;legacyOffset=offset;stSet=true;
    }

    internal void Lighting(ShaderMaterial material,U.Material source,U.MaterialPropertyBlock block)
    {
        var tint=MeshBridge.Color(block!=null && block.properties.TryGetValue(tintId,out var value) && value is U.Color color?color:source.color).SrgbToLinear();
        var nextTint=new Vector3(tint.R,tint.G,tint.B);
        var nextColor=GlobalVector(lightColorId);
        var direction=GlobalVector(lightDirectionId);
        var nextDirection=new Vector3(direction.X,direction.Y,-direction.Z);
        // The scene ambient publication represents half of the shader's
        // ambient term. This uses the same serialized RenderSettings input.
        var ambient=MeshBridge.Color(U.RenderSettings.ambientLight).SrgbToLinear();
        var nextAmbient=new Vector3(ambient.R,ambient.G,ambient.B)*U.RenderSettings.ambientIntensity;
        if(!lightingSet || litTint!=nextTint) material.SetShaderParameter(litTintName,nextTint);
        if(!lightingSet || litColor!=nextColor) material.SetShaderParameter(litColorName,nextColor);
        if(!lightingSet || litDirection!=nextDirection) material.SetShaderParameter(litDirectionName,nextDirection);
        if(!lightingSet || litAmbient!=nextAmbient) material.SetShaderParameter(litAmbientName,nextAmbient);
        litTint=nextTint;litColor=nextColor;litDirection=nextDirection;litAmbient=nextAmbient;lightingSet=true;
    }

    static Vector3 GlobalVector(int id)=>U.Shader.globals.TryGetValue(id,out var value)?value switch
    {
        U.Vector4 v=>new Vector3(v.x,v.y,v.z),
        U.Color c=>new Vector3(c.r,c.g,c.b),
        _=>default,
    }:default;

    internal static Vector4 LegacyAdditiveTint(U.Material source,U.MaterialPropertyBlock block)
    {
        // Shader250 declares _TintColor as Color, default (.5,.5,.5,.5).
        // Color uploads are sRGB in the original Linear project; vectors are
        // raw register values, as in the other source material publishers.
        object value=null;
        int tintId=U.Shader.PropertyToID("_TintColor");
        source.properties.TryGetValue(tintId,out value);
        if(block!=null && block.properties.TryGetValue(tintId,out var overrideTint)) value=overrideTint;
        if(value is U.Vector4 vector) return new Vector4(vector.x,vector.y,vector.z,vector.w);
        var color=MeshBridge.Color(value is U.Color c?c:new U.Color(.5f,.5f,.5f,.5f)).SrgbToLinear();
        return new Vector4(color.R,color.G,color.B,color.A);
    }

    internal void Geometry(ShaderMaterial material,int nextAlignment,Vector3 nextPivot,bool nextMeshMode,int nextRenderMode)
    {
        if(!geometrySet || alignment!=nextAlignment) material.SetShaderParameter(ShaderUniforms.Alignment,nextAlignment);
        if(!geometrySet || pivot!=nextPivot) material.SetShaderParameter(pivotName,nextPivot);
        if(!geometrySet || meshMode!=nextMeshMode) material.SetShaderParameter(ShaderUniforms.MeshMode,nextMeshMode);
        if(!geometrySet || renderMode!=nextRenderMode) material.SetShaderParameter(ShaderUniforms.ParticleRenderMode,nextRenderMode);
        alignment=nextAlignment;pivot=nextPivot;meshMode=nextMeshMode;renderMode=nextRenderMode;geometrySet=true;
    }
}
