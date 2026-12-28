// SPDX-License-Identifier: MIT
// Parts follow Unity's built-in shaders (MIT, Copyright (c) 2016 Unity Technologies): THIRD-PARTY-NOTICES.md.
using System;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

static partial class MaterialBridge
{
    static readonly StringName metallicName=new("source_metallic"),smoothnessName=new("source_smoothness"),lookupName=new("source_nhx_roughness"),cubeName=new("source_reflection_cube"),cubeBoundName=new("source_cube_bound"),reflectionName=new("source_reflection_intensity"),occlusionName=new("source_occlusion_texture"),occlusionStrengthName=new("source_occlusion_strength"),ambientDiffuseName=new("source_ambient_diffuse"),specularSetupName=new("source_specular_setup"),specMapName=new("source_spec_gloss"),specMapBoundName=new("source_spec_map_bound"),specColorName=new("source_spec_color"),glossMapScaleName=new("source_gloss_map_scale");
    static ImageTexture specularLookup;
    static bool lookupLoaded;
    static readonly StringName shAr=new("source_sh_ar"),shAg=new("source_sh_ag"),shAb=new("source_sh_ab"),shBr=new("source_sh_br"),shBg=new("source_sh_bg"),shBb=new("source_sh_bb"),shC=new("source_sh_c"),point0=new("source_point0"),point1=new("source_point1"),pointColor0=new("source_point_color0"),pointColor1=new("source_point_color1");
    readonly record struct StandardState(float Metallic,float Smoothness,Godot.Cubemap Cube,float Intensity,Texture2D Occlusion,float OcclusionStrength,Vector3 AmbientDiffuse,StandardProbe Probe,bool SpecularSetup,Texture2D SpecMap,Vector3 SpecColor,float GlossMapScale,bool SpecularHighlights);
    sealed class StandardPublished {public StandardState State;public bool Set;}
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial,StandardPublished> standardPublications=new();
    static readonly StringName specularHighlightsName=new("source_specular_highlights");

    // Unity's "Standard (Specular setup)" shares the Standard forward programs,
    // replacing metallic with a specular color (_SpecColor or _SpecGlossMap).
    internal static bool IsStandard(string name)=>name is "Standard" or "Standard (Specular setup)";

    static Texture2D SpecularLookup()
    {
        if(lookupLoaded) return specularLookup;
        lookupLoaded=true;
        const int width = 256, height = 64;
        byte[] data = SpecularTable.Generate(width, height);
        using var image = Image.CreateFromData(width, height, false, Image.Format.Rf, data);
        specularLookup = ImageTexture.CreateFromImage(image);
        return specularLookup;
    }

    static void PublishStandard(ShaderMaterial material,U.Material source,U.MaterialPropertyBlock block,StandardProbe probe,bool preparingBuiltin)
    {
        var occlusion=source.GetTexture("_OcclusionMap");
        if(block!=null && block.properties.TryGetValue(U.Shader.PropertyToID("_OcclusionMap"),out var value)) occlusion=value as U.Texture;
        // Flat environment lighting is the constant term of LIGHTPROBE_SH.
        // Unlike the custom programs' half-ambient register, this is the full
        // linear color. ambientIntensity scales skybox lighting, not Flat.
        // Skybox mode with no skybox material lights with the sky color as a
        // flat ambient too (Unity's Lighting window shows it as "Ambient
        // Color"), although the serialized probe is zero. Measured on REROLL's
        // star chart (UI_Star, 2026-11-21): with its only light off the sky
        // keeps about a fifth of its lit brightness, and ambientProbe reads 0.
        Vector3 diffuse = Vector3.Zero;
        if (U.RenderSettings.ambientMode == 3 || (U.RenderSettings.ambientMode == 0 && U.RenderSettings.skybox == null))
        {
            var ambient = MeshBridge.Color(U.RenderSettings.ambientLight).SrgbToLinear();
            diffuse = new Vector3(ambient.R, ambient.G, ambient.B);
        }
        else if (U.RenderSettings.ambientProbe != default)
            probe += U.RenderSettings.ambientProbe;
        bool specularSetup=source.shader?.name=="Standard (Specular setup)";
        var specMap=specularSetup && source.IsKeywordEnabled("_SPECGLOSSMAP")?source.GetTexture("_SpecGlossMap"):null;
        var specColor=MeshBridge.Color(source.HasProperty("_SpecColor")?source.GetColor("_SpecColor"):new U.Color(.2f,.2f,.2f)).SrgbToLinear();
        // Standard declares [Gamma] _Metallic: in a linear-color-space project Unity
        // uploads GammaToLinearSpace(value). Measured on REROLL's star chart sky
        // (0.76 -> 0.54): metallic 0 is 2.17x brighter than 0.76, not 4.17x.
        if (!preparingBuiltin) { TargetSkip.Sampled(occlusion); TargetSkip.Sampled(specMap); }
        var state=new StandardState(U.Mathf.GammaToLinearSpace(Uniform(source,block,"_Metallic",0)),Uniform(source,block,"_Glossiness",.5f),U.RenderSettings.reflectionCube?.godotCubemap,U.RenderSettings.reflectionIntensity,occlusion?.godotTexture??White(),Uniform(source,block,"_OcclusionStrength",1),diffuse,probe,
            specularSetup,specMap?.godotTexture,new Vector3(specColor.R,specColor.G,specColor.B),Uniform(source,block,"_GlossMapScale",1),!source.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF"));
        var published=standardPublications.GetOrCreateValue(material);
        if(published.Set && published.State==state) return;
        bool first=!published.Set;var old=published.State;
        if(first) material.SetTexture(lookupName,SpecularLookup());
        if(first || old.Metallic!=state.Metallic) material.SetShaderParameter(metallicName,state.Metallic);
        if(first || old.Smoothness!=state.Smoothness) material.SetShaderParameter(smoothnessName,state.Smoothness);
        if(first || old.Intensity!=state.Intensity) material.SetShaderParameter(reflectionName,state.Intensity);
        if(first || old.Occlusion!=state.Occlusion) material.SetShaderParameter(occlusionName,state.Occlusion);
        if(first || old.OcclusionStrength!=state.OcclusionStrength) material.SetShaderParameter(occlusionStrengthName,state.OcclusionStrength);
        if(first || old.AmbientDiffuse!=state.AmbientDiffuse) material.SetShaderParameter(ambientDiffuseName,state.AmbientDiffuse);
        if(first || old.Probe!=state.Probe)
        {
            material.SetShaderParameter(shAr,probe.Ar);material.SetShaderParameter(shAg,probe.Ag);material.SetShaderParameter(shAb,probe.Ab);
            material.SetShaderParameter(shBr,probe.Br);material.SetShaderParameter(shBg,probe.Bg);material.SetShaderParameter(shBb,probe.Bb);material.SetShaderParameter(shC,probe.C);
            if(first || old.Probe.Point0!=probe.Point0) material.SetShaderParameter(point0,probe.Point0);
            if(first || old.Probe.Point1!=probe.Point1) material.SetShaderParameter(point1,probe.Point1);
            if(first || old.Probe.PointColor0!=probe.PointColor0) material.SetShaderParameter(pointColor0,probe.PointColor0);
            if(first || old.Probe.PointColor1!=probe.PointColor1) material.SetShaderParameter(pointColor1,probe.PointColor1);
        }
        if(first || old.SpecularSetup!=state.SpecularSetup) material.SetShaderParameter(specularSetupName,state.SpecularSetup);
        if(first || old.SpecMap!=state.SpecMap)
        {
            material.SetShaderParameter(specMapBoundName,state.SpecMap!=null);
            material.SetTexture(specMapName,state.SpecMap);
        }
        if(first || old.SpecColor!=state.SpecColor) material.SetShaderParameter(specColorName,state.SpecColor);
        if(first || old.GlossMapScale!=state.GlossMapScale) material.SetShaderParameter(glossMapScaleName,state.GlossMapScale);
        if(first || old.SpecularHighlights!=state.SpecularHighlights) material.SetShaderParameter(specularHighlightsName,state.SpecularHighlights);
        if(first || old.Cube!=state.Cube)
        {
            material.SetShaderParameter(cubeBoundName,state.Cube!=null);
            material.SetTexture(cubeName,state.Cube);
        }
        published.State=state;published.Set=true;
    }

    // Shipped Standard opaque DIRECTIONAL pair0/120 and
    // LIGHTPROBE_SH pair15/135, metallic BRDF3.
    // Additional light/normal-map/lightmap variants still require their own
    // recovered programs; do not replace this with Godot's different BRDF.
    const string StandardUniforms="""
uniform sampler2D source_nhx_roughness : filter_linear, repeat_disable;
uniform samplerCube source_reflection_cube : filter_linear_mipmap;
uniform sampler2D source_occlusion_texture : filter_linear, repeat_enable;
uniform float source_occlusion_strength=1.0;
uniform bool source_cube_bound=false;
uniform float source_reflection_intensity=1.0;
uniform float source_metallic=0.0;
uniform float source_smoothness=0.5;
uniform vec3 source_ambient_diffuse=vec3(0.0);
uniform bool source_specular_setup=false;
uniform sampler2D source_spec_gloss : source_color, filter_linear_mipmap, repeat_enable;
uniform bool source_spec_map_bound=false;
uniform vec3 source_spec_color=vec3(0.2);
uniform float source_gloss_map_scale=1.0;
uniform bool source_specular_highlights=true;
uniform vec4 source_sh_ar=vec4(0.0);
uniform vec4 source_sh_ag=vec4(0.0);
uniform vec4 source_sh_ab=vec4(0.0);
uniform vec4 source_sh_br=vec4(0.0);
uniform vec4 source_sh_bg=vec4(0.0);
uniform vec4 source_sh_bb=vec4(0.0);
uniform vec3 source_sh_c=vec3(0.0);
uniform vec4 source_point0=vec4(0.0);
uniform vec4 source_point1=vec4(0.0);
uniform vec3 source_point_color0=vec3(0.0);
uniform vec3 source_point_color1=vec3(0.0);
vec3 source_point_light(vec4 place, vec3 color, vec3 at, vec3 n) {
    vec3 to_light = place.xyz - at;
    float squared = max(dot(to_light, to_light), 0.000001);
    return color * max(dot(n, to_light) * inversesqrt(squared), 0.0) / (1.0 + squared * place.w);
}
varying vec3 source_eye;
varying vec3 source_sh_l2;
""";
    const string StandardFragment="""
vec4 result = sampled * tint;
vec3 albedo = result.rgb;
vec3 n = normalize(source_normal);
vec3 eye = normalize(source_eye);
float smoothness = source_smoothness;
float one_minus_reflectivity = 0.96 - source_metallic * 0.96;
vec3 specular = vec3(0.04) + source_metallic * (albedo - vec3(0.04));
if (source_specular_setup) {
    // SpecularSetup: smoothness from the map's alpha times _GlossMapScale, and
    // EnergyConservationBetweenDiffuseAndSpecular's max-channel reflectivity.
    specular = source_spec_color;
    if (source_spec_map_bound) {
        vec4 spec_gloss = texture(source_spec_gloss,coord);
        specular = spec_gloss.rgb;
        smoothness = spec_gloss.a * source_gloss_map_scale;
    }
    one_minus_reflectivity = 1.0 - max(specular.r,max(specular.g,specular.b));
}
vec3 diffuse = albedo * one_minus_reflectivity;
vec3 reflected_eye = reflect(eye,n);
float occlusion = 1.0 - source_occlusion_strength + texture(source_occlusion_texture,coord).g * source_occlusion_strength;
vec4 sh_a=vec4(n,1.0);
vec3 ambient=max(vec3(0.0),source_ambient_diffuse+source_sh_l2+vec3(dot(source_sh_ar,sh_a),dot(source_sh_ag,sh_a),dot(source_sh_ab,sh_a)));
vec3 indirect = diffuse * ambient * occlusion;
if (source_cube_bound) {
    float roughness = 1.0 - smoothness;
    float mip = roughness * (1.7 - 0.7 * roughness) * 6.0;
    // Imported BC6H cubes already store linear HDR RGB, with no RGBM decode.
    vec3 reflection = textureLod(source_reflection_cube,reflected_eye,mip).rgb * source_reflection_intensity * occlusion;
    float fresnel = 1.0 - clamp(dot(-eye,n),0.0,1.0);
    fresnel *= fresnel; fresnel *= fresnel;
    float grazing = clamp(1.0 - one_minus_reflectivity + smoothness,0.0,1.0);
    indirect += reflection * (specular + fresnel * (vec3(grazing) - specular));
}
if (custom_light_bound) {
    float reflected_light = dot(reflect(-eye,n),source_direction);
    float horizontal = reflected_light * reflected_light; horizontal *= horizontal;
    // BRDF3_Direct zeros only its LUT term for _SPECULARHIGHLIGHTS_OFF.
    // Diffuse energy conservation and BRDF3_Indirect still use specular color.
    float lut = source_specular_highlights ? texture(source_nhx_roughness,vec2(horizontal,1.0-smoothness)).r * 16.0 : 0.0;
    result.rgb = (diffuse + specular * lut) * source_light * clamp(dot(n,source_direction),0.0,1.0) + indirect;
}
else result.rgb = indirect;
""";
}
