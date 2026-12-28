// SPDX-License-Identifier: MIT
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Sampler addressing belongs to the resolved texture, independently of the
// particle blend equation. Clamp mirrored coordinates at the edge so linear
// filtering cannot blend the two opposite ends of a mirrored tile.
internal static class ParticleTextureAddress
{
    internal static U.TextureWrapMode Mode(U.Texture texture)=>texture?.wrapMode??U.TextureWrapMode.Repeat;
    internal static string Hint(U.TextureWrapMode mode)=>mode==U.TextureWrapMode.Repeat?"repeat_enable":"repeat_disable";
    internal static string Coordinate(U.TextureWrapMode mode)=>mode switch
    {
        U.TextureWrapMode.Mirror=>"vec2(1.0)-abs(mod(UV,vec2(2.0))-vec2(1.0))",
        U.TextureWrapMode.MirrorOnce=>"abs(UV)",
        _=>"UV",
    };
}
