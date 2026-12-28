// SPDX-License-Identifier: MIT
using System;
using Godot;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Far, tiny props are not drawn: each renderer gets a Godot visibility range
/// that ends where its bounding sphere would cover fewer than `Pixels` pixels of
/// a 720-line frame. Godot then drops it during culling, before any per-eye draw
/// work. REROLL draws everything in range; this is a presentation trade, so it
/// is on only on the Quest (6 px) unless `--size-cull PIXELS` asks for it
/// elsewhere (0 turns it off). REROLL already drops props that are tiny next to
/// the katamari, so 1.5 px removed nothing; 6 px cut the large Moon (150 m,
/// auto-roll, desktop) from 1,233 to 829 objects a frame (16 px: 780), with
/// frames matching apart from particle timing. Godot culls by distance in its
/// renderer-independent scene cull, so the Compatibility renderer gets it too.
/// A visibility range applies to every camera, and HUD parts (the HUD Prince's
/// nose) are tiny next to their own cameras, so only renderers on layers that
/// the world camera alone draws are culled (UpdateExempt).
static class SizeCull
{
    public static readonly float Pixels = Read();
    public static bool Enabled => Pixels > 0;
    /// Frame height over tan(half the vertical field of view), for a 720-line frame
    /// with a conservative 48° view (REROLL's gameplay camera is wider).
    const float LinesPerTan = 720f / .45f;

    static float Read()
    {
        var args = LaunchArgs.Get();
        int index = Array.IndexOf(args, "--size-cull");
        if (index >= 0 && index + 1 < args.Length && float.TryParse(args[index + 1],
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pixels))
            return Math.Max(0, pixels);
        return QuestEffects.Reduced ? 6f : 0;
    }

    /// Distance at which a sphere of `radius` covers `Pixels` pixels (its diameter).
    public static float End(float radius) => 2 * radius * LinesPerTan / Pixels;

    /// Unity layers drawn by any camera other than the game's world camera (the
    /// one rendering the main game texture): the HUD, the Prince on the HUD, the
    /// item previews, UI cameras. Their renderers are not culled (0: no range).
    static int exemptLayers = -1;
    public static int ExemptVersion { get; private set; }
    public static bool Exempt(int layer) => (exemptLayers & (1 << layer)) != 0;
    /// Called once per frame with the active cameras and the main game texture.
    public static void UpdateExempt(System.Collections.Generic.List<UnityEngine.Camera> cameras, UnityEngine.RenderTexture worldTarget)
    {
        int mask = 0;
        foreach (var camera in cameras)
            if (camera && camera.isActiveAndEnabled && (worldTarget == null || camera.targetTexture != worldTarget)) mask |= camera.cullingMask;
        if (mask != exemptLayers) { exemptLayers = mask; ExemptVersion++; }
    }
    public static void Apply(Rid instance, float end) =>
        RS.InstanceGeometrySetVisibilityRange(instance, 0, end, 0, 0, RS.VisibilityRangeFadeMode.Disabled);
}
