// SPDX-License-Identifier: MIT
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

static partial class MaterialBridge
{
    /// The Collection's item page draws each thing into a picture of its own, and shows that by its alpha. REROLL's blend
    /// scales alpha by itself too: a layer of alpha a over A leaves a*a+(1-a)*A, where Godot's leaves a+(1-a)*A, so that a
    /// wing, a jellyfish or a fish bowl hid too much of the page. A second pass takes the difference, a*(1-a), away again.
    /// Exact for one see-through layer over nothing or something solid; two over each other keep .5 where REROLL leaves .375.
    /// Everywhere else such things are drawn over an opaque picture, where alpha does not count.
    static bool onItemPage;
    static bool OnItemPage => U.SceneManagement.SceneManager.GetSceneByName("UI_Collection_Mono").isLoaded;

    static ShaderMaterial AlphaRest(Variant key, Publication state, U.Material source, string name, ShaderMaterial rest)
    {
        rest ??= new ShaderMaterial();
        rest.Shader = GetShader(key with { AlphaRest = true }, source, name); rest.RenderPriority = state.Priority + 1;
        rest.SetTexture(ShaderUniforms.MainTexture, state.Texture);
        if (state.VectorTint is { } tint) rest.SetShaderParameter(ShaderUniforms.Tint, tint); else rest.SetShaderParameter(ShaderUniforms.Tint, state.Tint);
        rest.SetShaderParameter(ShaderUniforms.UvScale, state.Scale); rest.SetShaderParameter(ShaderUniforms.UvOffset, state.Offset);
        rest.SetShaderParameter(ShaderUniforms.Cutout, state.Cutout); rest.SetShaderParameter(ShaderUniforms.CutoffRawAlpha, state.RawCutoff);
        rest.SetShaderParameter(ShaderUniforms.Cutoff, state.Cutoff); rest.SetShaderParameter(ShaderUniforms.AlphaRatio, state.Alpha);
        rest.SetShaderParameter(ShaderUniforms.MainTextureMipBias, state.MipBias); rest.SetShaderParameter(ShaderUniforms.RejectHole, state.RejectHole);
        return rest;
    }
}
