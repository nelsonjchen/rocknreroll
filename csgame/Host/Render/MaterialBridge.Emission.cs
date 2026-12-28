// SPDX-License-Identifier: MIT
// Parts follow Unity's built-in shaders (MIT, Copyright (c) 2016 Unity Technologies): THIRD-PARTY-NOTICES.md.
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

static partial class MaterialBridge
{
    readonly record struct EmissionState(bool Enabled,Texture2D Map,Vector3 Color);
    sealed class EmissionPublished {public EmissionState State;public bool Set;}
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial,EmissionPublished> emissionPublications=new();
    static readonly StringName emissionName=new("source_emission_enabled"),emissionMapName=new("source_emission_map"),emissionColorName=new("source_emission_color");

    static void PublishEmission(ShaderMaterial material,U.Material source,U.MaterialPropertyBlock block,bool preparingBuiltin)
    {
        var map=source.GetTexture("_EmissionMap");
        var color=MeshBridge.Color(source.HasProperty("_EmissionColor")?source.GetColor("_EmissionColor"):U.Color.black).SrgbToLinear();
        var rgb=new Vector3(color.R,color.G,color.B);
        if(block!=null)
        {
            if(block.properties.TryGetValue(U.Shader.PropertyToID("_EmissionMap"),out var texture)) map=texture as U.Texture;
            if(block.properties.TryGetValue(U.Shader.PropertyToID("_EmissionColor"),out var value))
            {
                if(value is U.Color c) {var linear=MeshBridge.Color(c).SrgbToLinear();rgb=new Vector3(linear.R,linear.G,linear.B);}
                else if(value is U.Vector4 v) rgb=new Vector3(v.x,v.y,v.z);
            }
        }
        if (!preparingBuiltin) TargetSkip.Sampled(map);
        var state=new EmissionState(source.IsKeywordEnabled("_EMISSION"),map?.godotTexture??White(),rgb);
        var published=emissionPublications.GetOrCreateValue(material);
        if(published.Set && published.State==state) return;
        bool first=!published.Set;var old=published.State;
        if(first || old.Enabled!=state.Enabled) material.SetShaderParameter(emissionName,state.Enabled);
        if(first || old.Map!=state.Map) material.SetTexture(emissionMapName,state.Map);
        if(first || old.Color!=state.Color) material.SetShaderParameter(emissionColorName,state.Color);
        published.State=state;published.Set=true;
    }

    const string EmissionUniforms="""
uniform bool source_emission_enabled=false;
uniform sampler2D source_emission_map : source_color, filter_linear_mipmap, repeat_enable;
uniform vec3 source_emission_color=vec3(0.0);
""";
    // Standard626 fragments121/166 and CustomStandardEmission24 fragment17:
    // add after base shading with MainTex UVs, independently of tint/AO/alpha.
    const string EmissionFragment="""
if (source_emission_enabled) result.rgb += texture(source_emission_map,coord).rgb * source_emission_color;
""";
}
