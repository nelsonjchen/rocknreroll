// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

/// The katamari's shadow as the PS2 drew it. REROLL instead draws a flat,
/// soft quad at the simulation's shadow height (GameManager.Update), so it
/// sinks into slopes, floats over dips and hangs in the air past edges.
///
/// The PS2 (a PCSX2 GS dump of SLUS-21008 MAS1) does
/// this before the katamari and the Prince are drawn:
///   1. copies the scene depth to a half-resolution depth target;
///   2. draws a 16-sided cone into a cleared half-resolution mask, with GEQUAL
///      depth testing: front faces write alpha 0x80 and back faces alpha 0,
///      which leaves alpha 0x80 exactly where the scene lies inside the cone.
///      func_001116C0 builds it: a ring of radius 0.72 x the katamari radius
///      at the ball's centre height, joined to an apex 8 diameters below;
///   3. composites the mask over the screen at alpha 0.28 x 128 = 0x23,
///      darkening by 35/128 with a hard edge (soft only by the upscale).
/// It uses only the ball's centre and diameter, and is skipped in 2-player
/// VS. So everything inside the cone is shadowed, whatever it is: ground,
/// slopes, lower floors past an edge, walls and props. The ball and Prince
/// are not, because they are drawn after.
///
/// Here every world material does the same test on its own pixels: a pixel
/// is shadowed when it lies inside the cone. Ground drawn in the
/// transparent queue is covered too, and there is no extra pass.
///
/// REROLL's raycast hide rule (no shadow when the sim's 3-radius ray misses)
/// is not PS2 behaviour and is not applied: the cone reaches 8 diameters down.
///
/// On by default as a player fix; `--reroll-shadow` restores REROLL's quad.
static class GroundShadow
{
    public static readonly bool Enabled = Array.IndexOf(OS.GetCmdlineUserArgs(), "--reroll-shadow") < 0 && !QuestEffects.Reduced;
    /// func_001116C0: ring radius 0.36 x diameter at the centre, apex 8
    /// diameters below; func_00111940: strength 0.28 (0x23 of 0x80 on the GS).
    internal const float RingScale = .72f, ApexDepthScale = 16f;
    static readonly StringName[] slots = { new("reroll_shadow_0"), new("reroll_shadow_1") };
    static readonly StringName layerName = new("reroll_shadow_layer");
    static bool initialized;
    static readonly bool[] active = new bool[2];
    static int publishedLayer = -1;
    static readonly U.Transform[] shadows = new U.Transform[2];
    static readonly U.Renderer[] renderers = new U.Renderer[2];

    internal static void Initialize()
    {
        if (initialized) return; initialized = true;
        foreach (var slot in slots) RS.GlobalShaderParameterAdd(slot, RS.GlobalShaderParameterType.Mat4, new Projection());
        RS.GlobalShaderParameterAdd(layerName, RS.GlobalShaderParameterType.Int, 0);
    }

    /// World surfaces receive the shadow; the katamari, the Prince, the shadow
    /// itself, particles, additive passes and collection screens do not.
    internal static bool Receives(int family, string name, bool additive)
    {
        if (!Enabled || additive || family is 1 or 3 or 6 or 11 or 13 or 14 or 15) return false;
        if (name is "KatamariBall" or "KatamariBallTransparent" or "CustomKatamariMono" || name.StartsWith("NiceCollection", StringComparison.Ordinal)) return false;
        Initialize();
        return true;
    }

    /// Publish both players' cones after this frame's drawn poses are known.
    internal static void Publish(Func<int, uint> mapLayer, Func<U.Renderer, Rid> drawInstance)
    {
        if (!Enabled) return;
        Initialize();
        var global = SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;
        if (global) TrackAttached(global.listProp, drawInstance);
        var players = global ? global.player : null;
        for (int i = 0; i < slots.Length; i++)
        {
            var player = players != null && i < players.Length ? players[i] : null;
            bool on = player && Publish(i, player, global, mapLayer);
            if (!on && active[i]) { RS.GlobalShaderParameterSet(slots[i], new Projection()); active[i] = false; }
        }
    }

    static bool Publish(int index, Player player, GlobalWork global, Func<int, uint> mapLayer)
    {
        var shadow = player.ShadowTransform;
        if (!shadow) return false;
        // GameManager hides the shared root during the Royal Rainbow. The
        // individual transforms still carry the stock quad's raycast hide rule.
        if (shadow.parent is { } root && !root.gameObject.activeInHierarchy) return false;
        if (!ReferenceEquals(shadows[index], shadow))
        {
            shadows[index] = shadow;
            renderers[index] = shadow.GetComponent<U.Renderer>() ?? shadow.GetComponentInChildren<U.Renderer>(true);
        }
        var renderer = renderers[index];
        if (renderer) renderer.forceRenderingOff = true;   // the column replaces REROLL's quad
        var katamari = player.KatamariTransform;
        if (!katamari) return false;
        RenderInterpolation.Drawn(katamari, out var katamariPosition, out _);
        var centre = MeshBridge.Vector(katamariPosition);
        float radius = global.katamariDiameter[index] / 200f;
        if (!(radius > 0)) return false;
        // The PS2 skips the shadow in 2-player VS (D_0054EA80[5]).
        if (global.playMission is >= DefineEnum.GAMEINFO_MIS.GAMEINFO_VS_00 and <= DefineEnum.GAMEINFO_MIS.GAMEINFO_VS_07) return false;
        int layer = unchecked((int)mapLayer((renderer ? renderer.gameObject : shadow.gameObject).layer));
        if (layer != publishedLayer) { RS.GlobalShaderParameterSet(layerName, layer); publishedLayer = layer; }
        Variant shape = new Projection(
            new Vector4(centre.X, centre.Y, centre.Z, radius),
            new Vector4(RingScale * radius, centre.Y - ApexDepthScale * radius, centre.Y, 1),
            Vector4.Zero, Vector4.Zero);
        using var own = shape.Own();
        RS.GlobalShaderParameterSet(slots[index], shape); // every frame: freed here, not by the finalizer
        active[index] = true;
        return true;
    }

    // The PS2 draws props stuck to the katamari with the ball, after the
    // shadow, so they never receive it. Loose and stuck props share
    // materials here, so mark the stuck ones' draws per instance instead.
    // Declaring the instance uniform reserves 16 global-buffer slots for every
    // instance using a receiving material, set or not; the large Moon peaks at
    // ~4,950 draws, so project.godot raises buffer_size to 262144 (16,384).
    static readonly StringName noShadow = new("reroll_no_shadow");
    static readonly HashSet<AttachableProp> attached = new();
    static readonly List<AttachableProp> released = new();
    static readonly List<U.Renderer> propRenderers = new();
    static AttachableProp[] trackedList;
    static void TrackAttached(AttachableProp[] props, Func<U.Renderer, Rid> drawInstance)
    {
        if (!ReferenceEquals(props, trackedList)) { attached.Clear(); trackedList = props; }
        if (props == null) return;
        foreach (var prop in props)
        {
            if (!prop) continue;
            bool stuck = prop.mIsAttachedToKatamari;
            if (stuck == attached.Contains(prop)) continue;
            if (stuck) attached.Add(prop); else attached.Remove(prop);
            Mark(prop, stuck, drawInstance);
        }
        // Destroyed props drop out of the set.
        foreach (var prop in attached) if (!prop) released.Add(prop);
        foreach (var prop in released) attached.Remove(prop);
        released.Clear();
    }
    static void Mark(AttachableProp prop, bool stuck, Func<U.Renderer, Rid> drawInstance)
    {
        prop.GetComponentsInChildren(true, propRenderers);
        foreach (var renderer in propRenderers)
        {
            var instance = drawInstance(renderer);
            if (instance.IsValid) RS.InstanceGeometrySetShaderParameter(instance, noShadow, stuck ? 1f : 0f);
        }
        propRenderers.Clear();
    }

    internal static void Reset()
    {
        attached.Clear(); trackedList = null;
        if (initialized) for (int i = 0; i < slots.Length; i++) if (active[i]) { RS.GlobalShaderParameterSet(slots[i], new Projection()); active[i] = false; }
        Array.Clear(shadows); Array.Clear(renderers);
    }

    // Column 0: katamari centre and radius. Column 1: ring radius, apex height,
    // ring (centre) height and active. The PS2 blend is Cd*(1-35/128) on gamma-encoded output;
    // pow(.., 2.2) is the same darkening in Godot's linear space.
    internal const string Uniforms = """
global uniform mat4 reroll_shadow_0;
global uniform mat4 reroll_shadow_1;
global uniform int reroll_shadow_layer;
instance uniform float reroll_no_shadow = 0.0;
float reroll_shadow(mat4 s, vec3 p, float edge) {
    if (s[1].w <= 0.0 || p.y < s[1].y || p.y > s[1].z) return 0.0;
    float cone = s[1].x * (p.y - s[1].y) / (s[1].z - s[1].y);
    float d = distance(p.xz, s[0].xz);
    return 1.0 - smoothstep(cone - edge, cone + edge, d);
}
""";
    internal const string Fragment = """
    if (reroll_no_shadow < 0.5 && (reroll_shadow_0[1].w > 0.0 || reroll_shadow_1[1].w > 0.0) && (CAMERA_VISIBLE_LAYERS & uint(reroll_shadow_layer)) != 0u) {
        // About one screen pixel of edge, like the PS2's half-resolution mask.
        float shadow_edge = length(fwidth(hole_world_position.xz));
        float shadow_inside = max(reroll_shadow(reroll_shadow_0, hole_world_position, shadow_edge), reroll_shadow(reroll_shadow_1, hole_world_position, shadow_edge));
        result.rgb *= mix(1.0, 0.4953, shadow_inside);
    }
""";
}
