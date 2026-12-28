// SPDX-License-Identifier: MIT
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

internal static class TextureFiltering
{
    internal static U.FilterMode Mode(U.Texture texture)=>texture?.filterMode??U.FilterMode.Bilinear;
    internal static string Hint(U.FilterMode mode,bool anisotropic=false)=>mode==U.FilterMode.Point?"filter_nearest_mipmap":anisotropic?"filter_linear_mipmap_anisotropic":"filter_linear_mipmap";
    /// A texture that asks for anisotropic filtering, which REROLL's quality settings allow: the floor of the tutorial's
    /// room stays crisp at a flat angle. Such a sampler also blends between mips, as Unity's does. Godot has one level
    /// for all of them, 4 unless the project says otherwise; REROLL's textures ask for 3 and 6.
    internal static bool Anisotropic(U.Texture texture)=>texture is {anisoLevel:>1} && texture.filterMode!=U.FilterMode.Point;
    internal static string Sample(U.FilterMode mode,U.TextureWrapMode wrap)
        =>Sample(mode,ParticleTextureAddress.Coordinate(wrap),"UV");
    internal static string Sample(U.FilterMode mode,string coordinate,string footprint,string bias=null,bool anisotropic=false)
    {
        // Unity Bilinear filters within the nearest mip; Godot's linear_mipmap
        // hint also interpolates between mips. Select an integer LOD explicitly.
        // Compute the footprint before mirror folding, which can cancel UV
        // derivatives across a tile seam. The sampler clamps to its mip chain.
        // Scale the gradients for trilinear filtering; nearest-mip modes add
        // the authored texture bias before rounding and clamping the level.
        string gradientScale=bias==null?"":$"*exp2({bias})";
        string levelBias=bias==null?"":$"+({bias})";
        // ES3 has explicit LOD sampling and derivatives, but not textureQueryLod.
        // Its isotropic footprint is the larger texel-space screen gradient.
        // Keep Vulkan's original query; select this expression at shader compile
        // time so the unsupported built-in never reaches the GLES compiler.
        string dx=$"(dFdx({footprint})*vec2(textureSize(main_texture,0)))";
        string dy=$"(dFdy({footprint})*vec2(textureSize(main_texture,0)))";
        string lod=$"\n#if CURRENT_RENDERER == RENDERER_COMPATIBILITY\n(0.5*log2(max(max(dot({dx},{dx}),dot({dy},{dy})),0.00000001)))\n#else\ntextureQueryLod(main_texture,{footprint}).y\n#endif\n";
        return mode==U.FilterMode.Trilinear||anisotropic
            ?$"textureGrad(main_texture,{coordinate},dFdx({footprint}){gradientScale},dFdy({footprint}){gradientScale})"
            :$"textureLod(main_texture,{coordinate},max(0.0,floor({lod}{levelBias}+0.5)))";
    }
}
