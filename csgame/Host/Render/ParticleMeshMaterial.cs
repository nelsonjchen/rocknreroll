// SPDX-License-Identifier: MIT
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    ShaderMaterial sourceMeshMaterial;
    U.MaterialPropertyBlock sourceMeshBlock;
    ParticleMaterialPublication sourceMeshPublication;
    bool usingSourceMeshMaterial;

    // The source pass writes depth with opaque color but has no ShadowCaster
    // pass, so Unity excludes it from the separate camera depth texture. Draw
    // after Godot's opaque depth/AO pass and still test and write scene depth.
    static string LitParticleProgram(U.TextureWrapMode wrap,U.FilterMode filter)=>$$"""
shader_type spatial;
render_mode unshaded, blend_mix, cull_back, depth_draw_always;
uniform sampler2D main_texture : source_color, {{TextureFiltering.Hint(filter)}}, {{ParticleTextureAddress.Hint(wrap)}};
uniform vec2 tile_size=vec2(1.0);
uniform vec2 uv_scale=vec2(1.0);
uniform vec2 uv_offset=vec2(0.0);
uniform vec3 particle_tint=vec3(1.0);
uniform vec3 particle_light_color;
uniform vec3 particle_light_direction;
uniform vec3 particle_ambient;
varying vec3 source_normal;
void vertex() {
    UV=(UV*tile_size+INSTANCE_CUSTOM.xy)*uv_scale+uv_offset;
    source_normal=normalize(mat3(MODEL_MATRIX)*NORMAL);
}
void fragment() {
    vec3 texel={{TextureFiltering.Sample(filter,wrap)}}.rgb;
    float diffuse=max(dot(source_normal,particle_light_direction),0.0);
    ALBEDO=texel*(particle_light_color*diffuse+particle_tint*particle_ambient);
    ALPHA=1.0;
}
""";

    bool PublishSourceMeshMaterial(U.ParticleSystemRenderer renderer,bool meshMode,int alignment,U.Vector3 pivot)
    {
        // Shipped Ef_Angel is a local-aligned mesh with zero pivot and a 32x32
        // sheet. Instance transforms already contain its particle pose/scale.
        // Its shader ignores COLOR and retains opaque alpha and material state.
        bool useSource=meshMode && alignment==2 && pivot==U.Vector3.zero
            && renderer.sharedMaterial?.shader?.name=="CustomStandardEmission";
        if(useSource)
        {
            sourceMeshMaterial??=new ShaderMaterial();
            MaterialBridge.Material(renderer.sharedMaterial,renderer.propertyBlock??(sourceMeshBlock??=new U.MaterialPropertyBlock()),sourceMeshMaterial,particleSheet:true);
            sourceMeshPublication.TileSize(sourceMeshMaterial,new Vector2(1f/tilesX,1f/tilesY));
        }
        // Retain separate resources/caches so changing a live emitter's shader
        // can restore either path without stale shader or uniform bindings.
        if(useSource!=usingSourceMeshMaterial)
            RS.InstanceGeometrySetMaterialOverride(instance,(useSource?sourceMeshMaterial:material).GetRid());
        usingSourceMeshMaterial=useSource;
        return useSource;
    }
}
