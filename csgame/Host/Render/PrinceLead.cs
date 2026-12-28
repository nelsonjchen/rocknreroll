// SPDX-License-Identifier: MIT
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

/// Keeps the Prince in front of what is stuck to his ball. REROLL draws him first and gives the
/// attached props a stencil test that refuses his pixels, in its depth picture as in the colour
/// one. A stencil test does nothing in Godot's depth pre-pass, and the props must stay in that
/// (ambient occlusion reads it), so there a prop in front of him has already taken his pixels.
///
/// The props are therefore drawn just before him and stamp what they cover. This overlay on his
/// meshes then runs only over stamped pixels that lie in front of him, writes a depth of his
/// there and no colour, and his own pass draws over it as usual. It also takes those pixels out of
/// ambient occlusion, which would draw the hidden prop's edge across him. The ball itself is no prop: where
/// it stands between him and the camera he stays hidden, which the depth no longer tells, so the
/// overlay asks a sphere. Ground and walls do not fit between him and what sticks out of his ball.
/// The same goes for walls and furniture while the see-through hole is open (PinHoleBridge): REROLL refuses
/// them on all of him, not only inside the circle, which opens at half its size.
/// That is not so for the other player's Prince, so VS games keep the plain depth order.
static class PrinceLead
{
    static readonly Shader shader = new() { Code = $$"""
shader_type spatial;
render_mode unshaded, blend_mix, cull_back, depth_draw_always, depth_test_inverted;
stencil_mode read, write, compare_less, {{MaterialBridge.UnshadedStamp}}; // over the props' {{MaterialBridge.AttachedStamp}}
uniform vec4 ball; // centre and radius
void fragment() {
    vec3 ahead = (INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz, to_ball = ball.xyz - (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float along = dot(to_ball, ahead);
    if (along > 0.0 && dot(to_ball, to_ball) - along * along < ball.w * ball.w) discard;
    ALBEDO = vec3(0.0);
    ALPHA = 0.0;
}
""" };
    static readonly StringName ballName = new("ball");
    static readonly ShaderMaterial[] materials = new ShaderMaterial[2];

    internal static ShaderMaterial Material(int player)
    {
        if (materials[player] is { } made) return made;
        var material = materials[player] = new ShaderMaterial { Shader = shader, RenderPriority = MaterialBridge.AttachedPriority + 1 };
        Ball(player, default, 0);
        return material;
    }
    internal static void Ball(int player, Vector3 centre, float radius) =>
        materials[player].SetShaderParameter(ballName, new Vector4(centre.X, centre.Y, centre.Z, radius));

    /// The overlay for a mesh drawn with CustomOuji: only a player's own.
    internal static Rid Overlay(U.Renderer renderer)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;
        var player = global ? renderer.GetComponentInParent<Player>() : null;
        if (!player || global.playMission is >= DefineEnum.GAMEINFO_MIS.GAMEINFO_VS_00 and <= DefineEnum.GAMEINFO_MIS.GAMEINFO_VS_07) return default;
        return player.playerNo is >= 0 and < 2 ? Material(player.playerNo).GetRid() : default;
    }

    /// Tell each overlay where its ball is drawn this frame.
    internal static void Publish()
    {
        // Null in the frame that quits, though IsGenerated() still says yes.
        var global = SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;
        var players = global ? global.player : null;
        for (int i = 0; players != null && i < materials.Length && i < players.Length; i++)
        {
            bool hole = i == 0 && PinHoleBridge.Active;
            if (materials[i] == null && !hole || !players[i] || !players[i].katamari) continue;
            var ball = players[i].katamari.transform;
            var box = ball.GetComponent<U.MeshFilter>()?.sharedMesh?.bounds.extents ?? default;
            RenderInterpolation.Drawn(ball, out var centre, out _);
            var scale = ball.lossyScale;
            float radius = Mathf.Max(box.x * scale.x, Mathf.Max(box.y * scale.y, box.z * scale.z));
            if (materials[i] != null) Ball(i, MeshBridge.Vector(centre), radius);
            if (hole) PinHoleBridge.Ball(MeshBridge.Vector(centre), ball.GetComponent<U.Renderer>()?.sharedMaterial?.shader?.name == "KatamariBall" ? radius : 0);
        }
    }
}
