// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using Godot;

namespace KatamariReroll.Host.Render;

/// Retain shader names instead of allocating finalizable wrappers on each draw.
internal static class ShaderUniforms
{
    internal static readonly StringName PlaneNormal = new("plane_normal");
    internal static readonly StringName RejectHole = new("reject_hole");
    internal static readonly StringName Alignment = new("alignment");
    internal static readonly StringName AlphaRatio = new("alpha_ratio");
    internal static readonly StringName CanvasTexture = new("canvas_texture");
    internal static readonly StringName CustomLightBound = new("custom_light_bound");
    internal static readonly StringName Cutoff = new("cutoff");
    internal static readonly StringName CutoffRawAlpha = new("cutoff_raw_alpha");
    internal static readonly StringName Cutout = new("cutout");
    internal static readonly StringName MainTexture = new("main_texture");
    internal static readonly StringName MainTextureMipBias = new("main_texture_mip_bias");
    internal static readonly StringName MeshMode = new("mesh_mode");
    internal static readonly StringName ParticleRenderMode = new("particle_render_mode");
    internal static readonly StringName SeeThroughOpacity = new("see_through_opacity");
    internal static readonly StringName SdfGradient = new("sdf_gradient");
    internal static readonly StringName SdfWeight = new("sdf_weight");
    internal static readonly StringName SourceAmbient = new("source_ambient");
    internal static readonly StringName SourceDirection = new("source_direction");
    internal static readonly StringName SourceLight = new("source_light");
    internal static readonly StringName SpriteTexture = new("sprite_texture");
    internal static readonly StringName TextureSt = new("texture_st");
    internal static readonly StringName TileSize = new("tile_size");
    internal static readonly StringName Tint = new("tint");
    internal static readonly StringName TransformAlignment = new("transform_alignment");
    internal static readonly StringName UvOffset = new("uv_offset");
    internal static readonly StringName UvScale = new("uv_scale");
    static readonly List<MaskNames> masks = new();
    internal static MaskNames Mask(int index)
    {
        while (masks.Count <= index) masks.Add(new MaskNames(masks.Count));
        return masks[index];
    }
    internal sealed class MaskNames
    {
        internal readonly StringName MaskAlpha;
        internal readonly StringName MaskBorder;
        internal readonly StringName MaskCenter;
        internal readonly StringName MaskFill;
        internal readonly StringName MaskImageMode;
        internal readonly StringName MaskSourceBorder;
        internal readonly StringName MaskTexture;
        internal readonly StringName MaskTile;
        internal readonly StringName MaskTriangles;
        internal readonly StringName MaskTrianglesCount;
        internal readonly StringName MaskU;
        internal readonly StringName MaskUv;
        internal readonly StringName MaskV;
        internal MaskNames(int index)
        {
            MaskAlpha = new StringName("mask_alpha" + index);
            MaskBorder = new StringName("mask_border" + index);
            MaskCenter = new StringName("mask_center" + index);
            MaskFill = new StringName("mask_fill" + index);
            MaskImageMode = new StringName("mask_image_mode" + index);
            MaskSourceBorder = new StringName("mask_source_border" + index);
            MaskTexture = new StringName("mask_texture" + index);
            MaskTile = new StringName("mask_tile" + index);
            MaskTriangles = new StringName("mask_triangles" + index);
            MaskTrianglesCount = new StringName("mask_triangles_count" + index);
            MaskU = new StringName("mask_u" + index);
            MaskUv = new StringName("mask_uv" + index);
            MaskV = new StringName("mask_v" + index);
        }
    }
}
