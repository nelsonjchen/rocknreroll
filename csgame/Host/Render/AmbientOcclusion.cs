// SPDX-License-Identifier: MIT
// Parts follow Unity's Post Processing v1 and Keijiro Takahashi's KinoObscurance (both MIT): THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using PP = UnityEngine.PostProcessing;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

// Post Processing Stack v1 ambient occlusion on a camera's profile. REROLL turns it on by
// default (Quality "SSAO", PpsChange); the gameplay profile asks for intensity 0.5, radius
// 0.03 in the forward path, where PPS multiplies the occlusion over the lit image. The port's
// materials light themselves in unshaded shaders, which Godot's own SSAO does not touch, so
// a full-screen quad seen only by that camera (its own layer bit) runs the same Scalable
// Ambient Obscurance estimate from the depth buffer and multiplies the frame by 1 - ao.
// It takes REROLL's sample count, contrast curve and depth offset. The offset (one step of a
// 16-bit depth over the camera's whole range) hides small folds and contacts in wide scenes.
// REROLL's normals are the meshes' smooth ones; here they come from the depth buffer.
sealed class AmbientOcclusion : IDisposable
{
    // KATAMARI_AO=0 switches the pass off for performance comparisons (test only).
    internal static readonly bool Supported = RS.GetCurrentRenderingMethod() == "forward_plus" && System.Environment.GetEnvironmentVariable("KATAMARI_AO") != "0";
    static readonly float Calibration = float.TryParse(System.Environment.GetEnvironmentVariable("KATAMARI_AO_CALIBRATION"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale) ? scale : 1f;
    static readonly Shader shader = new() { Code = """
shader_type spatial;
render_mode unshaded, blend_mul, depth_test_disabled, depth_draw_never, cull_disabled, skip_vertex_transform, fog_disabled;
stencil_mode read, compare_not_equal, 12; // MaterialBridge.Stencil.Unshaded
uniform sampler2D depth_texture : hint_depth_texture, filter_nearest, repeat_disable;
uniform float radius = 0.03;
uniform float intensity = 0.5;
uniform float depth_step = 0.0;
// REROLL's effect: three samples a pixel, then two blurs that average its noise over the neighbours.
// The contrast curve comes before the blurs, so the average is of curved values, which is weaker
// than the curve of an average. Five draws of REROLL's noise per pixel give that average at once.
const int DRAWS = 5;
const int SAMPLES = 3;
float unity_random(float x, float y) { return fract(sin(dot(vec2(x, y), vec2(12.9898, 78.233))) * 43758.5453); }
void vertex() { POSITION = vec4(VERTEX.xy * 2.0, 1.0, 1.0); }
vec3 view_position(vec2 uv, mat4 inverse_projection) {
    vec4 p = inverse_projection * vec4(uv * 2.0 - 1.0, texture(depth_texture, uv).r, 1.0);
    return p.xyz / p.w;
}
void fragment() {
    vec3 origin = view_position(SCREEN_UV, INV_PROJECTION_MATRIX);
    vec3 normal = normalize(cross(dFdx(origin), dFdy(origin)));
    if (dot(normal, origin) > 0.0) normal = -normal;
    origin *= 1.0 - depth_step / -origin.z;
    // Interleaved gradient noise, as in REROLL, turns the sample directions from pixel to pixel.
    float noise = fract(52.9829189 * fract(dot(FRAGCOORD.xy, vec2(0.06711056, 0.00583715))));
    float occlusion = 0.0;
    for (int draw = 0; draw < DRAWS; draw++) {
        float turn = noise + float(draw) / float(DRAWS), sum = 0.0;
        for (int i = 0; i < SAMPLES; i++) {
            float u = fract(unity_random(0.0, float(i)) + turn) * 2.0 - 1.0;
            float a = (unity_random(1.0, float(i)) + turn) * 6.2831853;
            vec3 offset = vec3(vec2(cos(a), sin(a)) * sqrt(1.0 - u * u), u) * sqrt((float(i) + 1.0) / float(SAMPLES)) * radius;
            if (dot(offset, normal) < 0.0) offset = -offset;
            vec4 clip = PROJECTION_MATRIX * vec4(origin + offset, 1.0);
            vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
            if (uv != clamp(uv, vec2(0.0), vec2(1.0))) continue;
            vec3 v = view_position(uv, INV_PROJECTION_MATRIX) - origin;
            sum += max(dot(v, normal) - 0.002 * -origin.z, 0.0) / (dot(v, v) + 0.0001);
        }
        occlusion += pow(sum * radius * intensity / float(SAMPLES), 0.6);
    }
    occlusion = clamp(occlusion / float(DRAWS), 0.0, 1.0);
    ALBEDO = vec3(1.0 - occlusion);
}
""" };
    readonly QuadMesh quad = new() { Size = Vector2.One };
    // After everything opaque and before the transparent queue, as REROLL's opaque image effect.
    readonly ShaderMaterial material = new() { Shader = shader, RenderPriority = -1 };
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); }
    internal Rid Scenario => scenarioNow;
    bool visible;
    uint layer;

    internal AmbientOcclusion(Rid scenario)
    {
        instance = RS.InstanceCreate(); RS.InstanceSetScenario(instance, scenario);scenarioNow=scenario; RS.InstanceSetBase(instance, quad.GetRid());
        RS.InstanceGeometrySetMaterialOverride(instance, material.GetRid());
        RS.InstanceGeometrySetCastShadowsSetting(instance, RS.ShadowCastingSetting.Off);
        RS.InstanceSetCustomAabb(instance, new Aabb(new Vector3(-1e6f, -1e6f, -1e6f), new Vector3(2e6f, 2e6f, 2e6f)));
        RS.InstanceSetVisible(instance, false);
    }

    static readonly StringName radiusName = "radius", intensityName = "intensity", depthStepName = "depth_step"; // set every frame
    static PP.AmbientOcclusionModel Model(U.Camera camera)
    {
        var component = camera ? camera.GetComponent<PP.PostProcessingBehaviour>() : null;
        return component != null && component.isActiveAndEnabled ? component.profile?.ambientOcclusion : null;
    }
    internal static bool Wanted(U.Camera camera) => Supported && Model(camera) is { enabled: true };

    internal void Update(U.Camera camera, uint cameraBit, Transform3D cameraTransform)
    {
        var model = Model(camera);
        bool show = Supported && model is { enabled: true } && cameraBit != 0;
        if (visible != show) { RS.InstanceSetVisible(instance, show); visible = show; }
        if (!show) return;
        if (layer != cameraBit) { RS.InstanceSetLayerMask(instance, cameraBit); layer = cameraBit; }
        // Keep the quad in front of the camera so it is never culled; its vertex shader covers the screen.
        RS.InstanceSetTransform(instance, cameraTransform.TranslatedLocal(new Vector3(0, 0, -Math.Max(0.01f, camera.nearClipPlane * 2))));
        material.SetShaderParameter(radiusName, Math.Max(0.001f, model.settings.radius));
        material.SetShaderParameter(depthStepName, camera.farClipPlane / 65536f);
        material.SetShaderParameter(intensityName, model.settings.intensity * Calibration);
    }
    internal void Hide() { if (visible) { RS.InstanceSetVisible(instance, false); visible = false; } }
    public void Dispose() { RS.FreeRid(instance); quad.Dispose(); material.Dispose(); }
}
