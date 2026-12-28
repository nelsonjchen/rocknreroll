// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Opt-in `--ps2-see-through`: the PS2's see-through house pieces, which REROLL
/// dropped. REROLL's pinhole is unchanged and still handles everything else.
///
/// Traced statically in the USA PS2 executable and level data:
///  - The house level model has separate graphics groups for the windows,
///    which are always drawn as glass, and for "the blanket". The blanket is
///    the kotatsu's outer shell (cover top and hem) plus its desk top. The
///    inner shell is ordinary opaque geometry.
///  - The blanket draws at exactly 0.5 alpha while player 1's katamari touches
///    a floor with collision attribute 23 in the current update, and at 1.0
///    otherwise. In house areas A and B that floor is the whole patch under
///    the kotatsu. REROLL retagged the patch as attribute 24, keeping the tight
///    camera and losing the fade, and its simulation does not export the mark.
///
/// So the port follows the simulation's own contact queries (Ps2Contact): if
/// any of player 1's world contact queries hits the kotatsu floor patch in a
/// tick, the outer-shell pieces draw at 0.5 until the next tick says
/// otherwise. That covers the patch's floor and walls, as on the PS2. The
/// patch is REROLL's area-A `s1a_hit_cyan` mesh, the PS2's attribute-23
/// footprint, which REROLL retagged as 24. Its shape stands in for the same
/// floor in area B, where REROLL left it plain. The hem's trim is a separate
/// floor 0.3-0.9 cm higher; a ball resting on it can't reach the patch. Windows
/// (`hole_st1_window`) draw at 0.5 throughout.
///
/// Forward+ uses Godot's per-instance transparency. Mobile and Compatibility
/// (the Quest) ignore that, so there each faded piece gets a geometry material
/// override instead. The override is a copy of its own generated shader with
/// alpha blending at a flat 0.5, its parameters refreshed from the live
/// material each frame.
/// The piece's own materials are untouched. `KATAMARI_SEE_THROUGH_MATERIAL=1`
/// (debug) forces that route on Forward+.
static class SeeThrough
{
    internal static bool Enabled;
    const float Blanket = 0.5f, Glass = 0.5f;
    // Hits on the patch: area B's plain floor there is 2.0 mm below REROLL's
    // area-A patch, and area A's trim starts 2.8 mm above it. So floors count
    // from 3 mm below to 1.5 mm above; walls within 3 mm.
    const float PatchTolerance = 0.003f, AboveFloorTolerance = 0.0015f;

    static readonly List<U.Renderer> blanket = new(), windows = new();
    static readonly List<U.Renderer> faded = new();
    static U.GameObject[] preparedStage;
    static readonly List<U.Vector3[]> patch = new();
    static U.Bounds patchBounds;
    static bool hasPatch;

    /// After the frame's mesh draws are published, before rendering.
    internal static void Update(Dictionary<U.Renderer, RendererBridge> draws)
    {
        if (!Enabled) return;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global?.objStage != null && !ReferenceEquals(global.objStage, preparedStage)) Prepare(global.objStage);
        bool touching = hasPatch && Ps2Contact.Touched && blanket.Count > 0 && blanket[0] && blanket[0].gameObject.activeInHierarchy;
        faded.Clear();
        foreach (var renderer in blanket) Set(draws, renderer, touching ? Blanket : 0f);
        foreach (var renderer in windows) Set(draws, renderer, Glass);
    }

    static void Set(Dictionary<U.Renderer, RendererBridge> draws, U.Renderer renderer, float transparency)
    {
        if (!renderer || !draws.TryGetValue(renderer, out var bridge)) return;
        if (PerInstance) RS.InstanceGeometrySetTransparency(bridge.Instance, transparency);
        else MaterialFade(renderer, bridge, transparency);
        if (transparency > 0 && renderer.gameObject.activeInHierarchy) faded.Add(renderer);
    }

    static bool? perInstance;
    static bool PerInstance => perInstance ??= RS.GetCurrentRenderingMethod() == "forward_plus" && System.Environment.GetEnvironmentVariable("KATAMARI_SEE_THROUGH_MATERIAL") != "1";
    static readonly Dictionary<U.Renderer, (ShaderMaterial Faded, bool On)> overrides = new();
    static readonly Dictionary<Shader, Shader> fadedShaders = new();

    /// The material route: override with a faded copy of the piece's own
    /// published material while transparency > 0, clear it otherwise.
    static void MaterialFade(U.Renderer renderer, RendererBridge bridge, float transparency)
    {
        overrides.TryGetValue(renderer, out var state);
        var rids = bridge.PublishedMaterialRids;
        var source = renderer.sharedMaterial?.godotMaterial as ShaderMaterial;
        bool usable = transparency > 0 && source?.Shader != null && rids is { Length: 1 } && rids[0] == source.GetRid();
        if (!usable)
        {
            if (state.On) { RS.InstanceGeometrySetMaterialOverride(bridge.Instance, new Rid()); overrides[renderer] = (state.Faded, false); }
            return;
        }
        if (state.Faded == null || state.Faded.Shader != FadedShader(source.Shader)) state.Faded = new ShaderMaterial { Shader = FadedShader(source.Shader) };
        foreach (var name in UniformNames(source.Shader))
        {
            var value = RS.MaterialGetParam(rids[0], name);
            using var own = value.Own();
            state.Faded.SetShaderParameter(name, value);
        }
        state.Faded.SetShaderParameter(ShaderUniforms.SeeThroughOpacity, 1f - transparency);
        if (!state.On) RS.InstanceGeometrySetMaterialOverride(bridge.Instance, state.Faded.GetRid());
        overrides[renderer] = (state.Faded, true);
    }

    static readonly Dictionary<Shader, StringName[]> uniformNames = new();
    /// A generated shader's parameters, kept: listing them each frame made three values apiece to free.
    static StringName[] UniformNames(Shader shader)
    {
        if (uniformNames.TryGetValue(shader, out var names)) return names;
        var kept = new List<StringName>();
        var list = shader.GetShaderUniformList(); using var ownList = list.Own();
        Variant key = "name"; using var ownKey = key.Own();
        foreach (var uniform in list)
        {
            using var ownUniform = uniform.Own();
            var entry = uniform.AsGodotDictionary(); using var ownEntry = entry.Own();
            var name = entry[key]; using var ownName = name.Own();
            kept.Add(name.AsStringName());
        }
        return uniformNames[shader] = kept.ToArray();
    }

    /// The generated stage shader with alpha blending at `see_through_opacity`
    /// (its depth mode unchanged).
    static Shader FadedShader(Shader shader)
    {
        if (fadedShaders.TryGetValue(shader, out var faded)) return faded;
        var code = shader.Code;
        int mode = code.IndexOf("render_mode", System.StringComparison.Ordinal);
        int modeEnd = code.IndexOf(';', mode);
        var modes = new List<string>();
        foreach (var part in code[(mode + "render_mode".Length)..modeEnd].Split(','))
        {
            var m = part.Trim();
            // Keep the piece's depth mode, as per-instance transparency does:
            // REROLL's floor also draws in the transparent pass, after it.
            if (m.StartsWith("blend_")) continue;
            modes.Add(m);
        }
        modes.Add("blend_mix");
        code = code[..mode] + "render_mode " + string.Join(", ", modes) + code[modeEnd..];
        code = code.Replace("void vertex()", "uniform float see_through_opacity = 0.5;\nvoid vertex()");
        // These pieces draw opaque in the game whatever their texture alpha, so
        // the copy draws at exactly see_through_opacity, as the PS2's 0.5 blend.
        code = code.Replace("ALPHA = result.a;", "");
        {
            int start = code.IndexOf("void fragment()", System.StringComparison.Ordinal), depth = 0, i = code.IndexOf('{', start);
            for (; i < code.Length; i++) { if (code[i] == '{') depth++; else if (code[i] == '}' && --depth == 0) break; }
            code = code[..i] + "    ALPHA = see_through_opacity;\n" + code[i..];
        }
        faded = new Shader { Code = code };
        fadedShaders[shader] = faded;
        return faded;
    }

    /// A world hit point on the kotatsu patch (floor or wall triangles).
    internal static bool OnPatch(U.Vector3 p)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global?.objStage != null && !ReferenceEquals(global.objStage, preparedStage)) Prepare(global.objStage);
        if (!hasPatch || p.x < patchBounds.min.x - PatchTolerance || p.x > patchBounds.max.x + PatchTolerance
            || p.y < patchBounds.min.y - PatchTolerance || p.y > patchBounds.max.y + PatchTolerance
            || p.z < patchBounds.min.z - PatchTolerance || p.z > patchBounds.max.z + PatchTolerance) return false;
        foreach (var t in patch)
            if (Near(t, p)) return true;
        return false;
    }

    /// Within the tolerances of the triangle's plane and inside its edges (1 mm).
    static bool Near(U.Vector3[] t, U.Vector3 p)
    {
        var n = U.Vector3.Cross(t[1] - t[0], t[2] - t[0]);
        float area = n.magnitude;
        if (area < 1e-8f) return false;
        n /= area;
        float d = U.Vector3.Dot(p - t[0], n);
        if (U.Mathf.Abs(n.y) > 0.9f) { d *= U.Mathf.Sign(n.y); if (d < -PatchTolerance || d > AboveFloorTolerance) return false; }
        else if (U.Mathf.Abs(d) > PatchTolerance) return false;
        for (int i = 0; i < 3; i++)
            if (U.Vector3.Dot(U.Vector3.Cross(t[(i + 1) % 3] - t[i], p - t[i]), n) < -0.001f * U.Vector3.Distance(t[i], t[(i + 1) % 3])) return false;
        return true;
    }

    static void Prepare(U.GameObject[] stage)
    {
        preparedStage = stage; blanket.Clear(); windows.Clear(); patch.Clear(); hasPatch = false;
        foreach (var root in stage)
        {
            if (!root) continue;
            foreach (var renderer in root.GetComponentsInChildren<U.MeshRenderer>(true))
            {
                var name = renderer.sharedMaterial?.name;
                // REROLL's outer shell is hole group s_1_hole_AB_01; the inner
                // shell (AB_02) shares the materials but stays opaque on PS2.
                if (name is "hole_kotatuCover" or "hole_kotatuCover_frame" && root.name == "s_1_hole_AB_01" || name == "hole_kotatu_deskTop")
                    blanket.Add(renderer);
                else if (name == "hole_st1_window")
                    windows.Add(renderer);
            }
            // The floor patch: REROLL's area-A copy of the PS2 attribute-23 floor.
            if (root.name == "HIT_s_1_A")
                foreach (var collider in root.GetComponentsInChildren<U.MeshCollider>(true))
                {
                    if (collider.gameObject.name != "s1a_hit_cyan_0_255_255" || collider.sharedMesh is not { } mesh) continue;
                    var matrix = collider.transform.localToWorldMatrix;
                    var vertices = mesh.vertices; var indices = mesh.triangles;
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        var t = new[] { matrix.MultiplyPoint3x4(vertices[indices[i]]), matrix.MultiplyPoint3x4(vertices[indices[i + 1]]), matrix.MultiplyPoint3x4(vertices[indices[i + 2]]) };
                        if (!hasPatch) { patchBounds = new U.Bounds(t[0], U.Vector3.zero); hasPatch = true; }
                        foreach (var v in t) patchBounds.Encapsulate(v);
                        patch.Add(t);
                    }
                }
        }
        GD.Print($"[see-through] blanket {blanket.Count} pieces, windows {windows.Count}, floor patch {patch.Count} triangles {(hasPatch ? $"min {patchBounds.min} max {patchBounds.max}" : "none")}");
    }

    /// Currently transparent renderers (probe logging).
    internal static IEnumerable<U.Renderer> Faded => faded;
}
