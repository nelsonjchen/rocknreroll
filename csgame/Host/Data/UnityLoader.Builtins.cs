using System;
using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KatamariReroll.Data;

public sealed partial class UnityLoader
{
    static readonly Dictionary<string, Type> builtinComponents = new()
    {
        ["Camera"] = typeof(Camera), ["Light"] = typeof(Light),
        ["MeshRenderer"] = typeof(MeshRenderer), ["MeshFilter"] = typeof(MeshFilter), ["SkinnedMeshRenderer"] = typeof(SkinnedMeshRenderer),
        ["Animator"] = typeof(Animator), ["Animation"] = typeof(Animation),
        ["AudioSource"] = typeof(AudioSource), ["AudioListener"] = typeof(AudioListener),
        ["Canvas"] = typeof(Canvas), ["CanvasGroup"] = typeof(CanvasGroup), ["CanvasRenderer"] = typeof(CanvasRenderer),
        ["ParticleSystem"] = typeof(ParticleSystem), ["ParticleSystemRenderer"] = typeof(ParticleSystemRenderer),
        ["LineRenderer"] = typeof(LineRenderer), ["TrailRenderer"] = typeof(TrailRenderer), ["SpriteRenderer"] = typeof(SpriteRenderer),
        ["BoxCollider"] = typeof(BoxCollider), ["SphereCollider"] = typeof(SphereCollider), ["CapsuleCollider"] = typeof(CapsuleCollider),
        ["MeshCollider"] = typeof(MeshCollider), ["Rigidbody"] = typeof(Rigidbody),
        ["BoxCollider2D"] = typeof(BoxCollider2D), ["CircleCollider2D"] = typeof(CircleCollider2D), ["Rigidbody2D"] = typeof(Rigidbody2D),
    };

    // Editor-time or unused components the player build still carries.
    static readonly HashSet<string> ignoredComponents = new() { "GUILayer", "LightProbeGroup", "OcclusionArea", "OcclusionPortal" };

    Type BuiltinType(string typeName)
    {
        if (builtinComponents.TryGetValue(typeName, out var type)) return type;
        if (ignoredComponents.Contains(typeName)) return null;
        return null;
    }

    static int Int(JsonElement d, string name, int fallback = 0) =>
        d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetInt64() : fallback;

    static bool Flag(JsonElement d, string name, bool fallback = false) =>
        d.TryGetProperty(name, out var v) ? FieldReader.Bool(v) : fallback;

    static int Mask(JsonElement d, string name) =>
        d.TryGetProperty(name, out var v) && v.TryGetProperty("m_Bits", out var bits) ? (int)bits.GetUInt32() : -1;

    void FillBuiltin(Object target, JsonElement d, LoadContext context)
    {
        // Engine types name their serialized fields like Unity (m_Materials,
        // m_Mesh, m_Bones, anchors...), so the generic pass covers those.
        Fields.Fill(target, d, context);
        switch (target)
        {
            case Renderer renderer:
                FillRenderer(renderer, d, context);
                break;
            case Camera camera:
                camera.clearFlags = (CameraClearFlags)Int(d, "m_ClearFlags", 1);
                camera.backgroundColor = FieldReader.C(d.GetProperty("m_BackGroundColor"));
                camera.rect = FieldReader.R(d.GetProperty("m_NormalizedViewPortRect"));
                camera.nearClipPlane = FieldReader.F(d, "near clip plane");
                camera.farClipPlane = FieldReader.F(d, "far clip plane");
                camera.fieldOfView = FieldReader.F(d, "field of view");
                camera.orthographic = Flag(d, "orthographic");
                camera.orthographicSize = FieldReader.F(d, "orthographic size");
                camera.depth = FieldReader.F(d, "m_Depth");
                camera.cullingMask = Mask(d, "m_CullingMask");
                camera.renderingPath = (RenderingPath)Int(d, "m_RenderingPath", -1);
                camera.targetTexture = d.TryGetProperty("m_TargetTexture", out var target2) ? Resolve(context, target2) as RenderTexture : null;
                camera.targetDisplay = Int(d, "m_TargetDisplay");
                camera.allowHDR = Flag(d, "m_HDR");
                camera.allowMSAA = Flag(d, "m_AllowMSAA");
                camera.allowDynamicResolution = Flag(d, "m_AllowDynamicResolution");
                camera.useOcclusionCulling = Flag(d, "m_OcclusionCulling");
                break;
            case Light light:
                light.type = (LightType)Int(d, "m_Type", 2);
                light.color = FieldReader.C(d.GetProperty("m_Color"));
                light.intensity = FieldReader.F(d, "m_Intensity");
                light.range = FieldReader.F(d, "m_Range");
                light.spotAngle = FieldReader.F(d, "m_SpotAngle");
                light.bounceIntensity = FieldReader.F(d, "m_BounceIntensity");
                light.cullingMask = Mask(d, "m_CullingMask");
                light.renderMode = (LightRenderMode)Int(d, "m_RenderMode");
                if (d.TryGetProperty("m_Shadows", out var shadows))
                {
                    light.shadows = (LightShadows)Int(shadows, "m_Type");
                    light.shadowStrength = FieldReader.F(shadows, "m_Strength");
                }
                break;
            case Animator animator:
                animator.cullingMode = (AnimatorCullingMode)Int(d, "m_CullingMode");
                animator.updateMode = (AnimatorUpdateMode)Int(d, "m_UpdateMode");
                animator.applyRootMotion = Flag(d, "m_ApplyRootMotion");
                animator.keepAnimatorControllerStateOnDisable = Flag(d, "m_KeepAnimatorControllerStateOnDisable");
                if (d.TryGetProperty("m_Avatar", out var avatar)) animator.avatar = Resolve(context, avatar) as Avatar;
                break;
            case Animation animation:
                if (d.TryGetProperty("m_Animation", out var clip)) animation.clip = Resolve(context, clip) as AnimationClip;
                animation.playAutomatically = Flag(d, "m_PlayAutomatically", true);
                animation.wrapMode = (WrapMode)Int(d, "m_WrapMode");
                break;
            case AudioSource source:
                if (d.TryGetProperty("m_audioClip", out var audioClip)) source.clip = Resolve(context, audioClip) as AudioClip;
                if (d.TryGetProperty("OutputAudioMixerGroup", out var group)) source.outputAudioMixerGroup = Resolve(context, group) as UnityEngine.Audio.AudioMixerGroup;
                source.playOnAwake = Flag(d, "m_PlayOnAwake", true);
                source.volume = FieldReader.F(d, "m_Volume");
                source.pitch = FieldReader.F(d, "m_Pitch");
                source.loop = Flag(d, "Loop");
                source.mute = Flag(d, "Mute");
                source.priority = Int(d, "Priority", 128);
                source.minDistance = FieldReader.F(d, "MinDistance");
                source.maxDistance = FieldReader.F(d, "MaxDistance");
                source.panStereo = FieldReader.F(d, "Pan2D");
                source.rolloffMode = (AudioRolloffMode)Int(d, "rolloffMode");
                if (d.TryGetProperty("panLevelCustomCurve", out var pan)) source.spatialBlend = FieldReader.Curve(pan).Evaluate(0f);
                break;
            case Canvas canvas:
                canvas.renderMode = (RenderMode)Int(d, "m_RenderMode");
                if (d.TryGetProperty("m_Camera", out var cam)) canvas.worldCamera = Resolve(context, cam) as Camera;
                canvas.planeDistance = FieldReader.F(d, "m_PlaneDistance");
                canvas.pixelPerfect = Flag(d, "m_PixelPerfect");
                canvas.overrideSorting = Flag(d, "m_OverrideSorting");
                canvas.sortingOrder = Int(d, "m_SortingOrder");
                canvas.sortingLayerID = Int(d, "m_SortingLayerID");
                canvas.targetDisplay = Int(d, "m_TargetDisplay");
                canvas.additionalShaderChannels = (AdditionalCanvasShaderChannels)Int(d, "m_AdditionalShaderChannelsFlag");
                break;
            case CanvasGroup group2:
                group2.interactable = Flag(d, "m_Interactable", true);
                group2.blocksRaycasts = Flag(d, "m_BlocksRaycasts", true);
                group2.ignoreParentGroups = Flag(d, "m_IgnoreParentGroups");
                break;
            case ParticleSystem particles:
                ParticleLoader.Fill(particles, d, this, context);
                BindParticleReferences(particles, context);
                break;
            case Collider collider:
                collider.isTrigger = Flag(d, "m_IsTrigger");
                collider.enabled = Flag(d, "m_Enabled", true);
                if (d.TryGetProperty("m_Material", out var material)) collider.sharedMaterial = Resolve(context, material) as PhysicMaterial;
                switch (collider)
                {
                    case BoxCollider box:
                        box.center = FieldReader.V3(d.GetProperty("m_Center"));
                        box.size = FieldReader.V3(d.GetProperty("m_Size"));
                        break;
                    case SphereCollider sphere:
                        sphere.center = FieldReader.V3(d.GetProperty("m_Center"));
                        sphere.radius = FieldReader.F(d, "m_Radius");
                        break;
                    case CapsuleCollider capsule:
                        capsule.center = FieldReader.V3(d.GetProperty("m_Center"));
                        capsule.radius = FieldReader.F(d, "m_Radius");
                        capsule.height = FieldReader.F(d, "m_Height");
                        capsule.direction = Int(d, "m_Direction", 1);
                        break;
                    case MeshCollider meshCollider:
                        if (d.TryGetProperty("m_Mesh", out var mesh)) meshCollider.sharedMesh = Resolve(context, mesh) as Mesh;
                        meshCollider.convex = Flag(d, "m_Convex");
                        break;
                }
                break;
            case Rigidbody body:
                body.mass = FieldReader.F(d, "m_Mass");
                body.drag = FieldReader.F(d, "m_Drag");
                body.angularDrag = FieldReader.F(d, "m_AngularDrag");
                body.useGravity = Flag(d, "m_UseGravity", true);
                body.isKinematic = Flag(d, "m_IsKinematic");
                body.interpolation = (RigidbodyInterpolation)Int(d, "m_Interpolate");
                body.constraints = (RigidbodyConstraints)Int(d, "m_Constraints");
                body.collisionDetectionMode = (CollisionDetectionMode)Int(d, "m_CollisionDetection");
                break;
            case Collider2D collider2D:
                collider2D.enabled = Flag(d, "m_Enabled", true);
                collider2D.isTrigger = Flag(d, "m_IsTrigger");
                if (d.TryGetProperty("m_Offset", out var offset2D)) collider2D.offset = FieldReader.V2(offset2D);
                if (collider2D is BoxCollider2D box2D && d.TryGetProperty("m_Size", out var size2D)) box2D.size = FieldReader.V2(size2D);
                if (collider2D is CircleCollider2D circle2D) circle2D.radius = d.TryGetProperty("m_Radius", out var radius2D) ? radius2D.GetSingle() : .5f;
                break;
            case Rigidbody2D body2D:
                body2D.bodyType = (RigidbodyType2D)Int(d, "m_BodyType");
                body2D.simulated = Flag(d, "m_Simulated", true);
                body2D.gravityScale = d.TryGetProperty("m_GravityScale", out var gravity2D) ? gravity2D.GetSingle() : 1f;
                break;
        }
    }

    void FillRenderer(Renderer renderer, JsonElement d, LoadContext context)
    {
        renderer.enabled = Flag(d, "m_Enabled", true);
        renderer.shadowCastingMode = (UnityEngine.Rendering.ShadowCastingMode)Int(d, "m_CastShadows", 1);
        renderer.receiveShadows = Flag(d, "m_ReceiveShadows", true);
        renderer.sortingOrder = Int(d, "m_SortingOrder");
        renderer.sortingLayerID = Int(d, "m_SortingLayerID");
        var lightmap = Int(d, "m_LightmapIndex", 65535);
        renderer.lightmapIndex = lightmap == 65535 ? -1 : lightmap;
        if (d.TryGetProperty("m_LightmapTilingOffset", out var tiling)) renderer.lightmapScaleOffset = FieldReader.V4(tiling);
        switch (renderer)
        {
            case SkinnedMeshRenderer skinned:
                skinned.updateWhenOffscreen = Flag(d, "m_UpdateWhenOffscreen");
                skinned.quality = (SkinQuality)Int(d, "m_Quality");
                if (d.TryGetProperty("m_AABB", out var aabb))
                    skinned.localBounds = new Bounds(FieldReader.V3(aabb.GetProperty("m_Center")), FieldReader.V3(aabb.GetProperty("m_Extent")) * 2f);
                if (d.TryGetProperty("m_BlendShapeWeights", out var weights))
                {
                    var i = 0;
                    foreach (var w in weights.EnumerateArray()) skinned.SetBlendShapeWeight(i++, FieldReader.Float(w));
                }
                break;
            case SpriteRenderer sprite:
                if (d.TryGetProperty("m_Sprite", out var spriteRef)) sprite.sprite = Resolve(context, spriteRef) as Sprite;
                sprite.color = FieldReader.C(d.GetProperty("m_Color"));
                sprite.flipX = Flag(d, "m_FlipX");
                sprite.flipY = Flag(d, "m_FlipY");
                sprite.drawMode = (SpriteDrawMode)Int(d, "m_DrawMode");
                if (d.TryGetProperty("m_Size", out var spriteSize)) sprite.size = FieldReader.V2(spriteSize);
                break;
            case LineRenderer line:
                if (d.TryGetProperty("m_Positions", out var positions))
                {
                    var list = new List<Vector3>();
                    foreach (var p in positions.EnumerateArray()) list.Add(FieldReader.V3(p));
                    line.SetPositions(list.ToArray());
                }
                line.useWorldSpace = Flag(d, "m_UseWorldSpace", true);
                line.loop = Flag(d, "m_Loop");
                if (d.TryGetProperty("m_Parameters", out var lineParameters))
                {
                    LineParameters(lineParameters, out var w, out var start, out var end, out var c0, out var c1, out var mode);
                    line.widthMultiplier = w;
                    line.startWidth = start;
                    line.endWidth = end;
                    line.startColor = c0;
                    line.endColor = c1;
                    line.textureMode = (LineTextureMode)mode;
                    line.alignment = (LineAlignment)Int(lineParameters,"alignment");
                }
                break;
            case TrailRenderer trail:
                trail.time = FieldReader.F(d, "m_Time");
                trail.minVertexDistance = FieldReader.F(d, "m_MinVertexDistance");
                trail.autodestruct = Flag(d, "m_Autodestruct");
                if (d.TryGetProperty("m_Emitting", out var emitting)) trail.emitting = FieldReader.Bool(emitting);
                if (d.TryGetProperty("m_Parameters", out var trailParameters))
                {
                    trail.widthMultiplier = FieldReader.F(trailParameters,"widthMultiplier");
                    if(trailParameters.TryGetProperty("widthCurve",out var width)) trail.widthCurve=FieldReader.Curve(width);
                    if(trailParameters.TryGetProperty("colorGradient",out var color)) trail.colorGradient=FieldReader.GradientOf(color);
                    trail.alignment=(LineAlignment)Int(trailParameters,"alignment");
                    trail.textureMode=(LineTextureMode)Int(trailParameters,"textureMode");
                    trail.numCornerVertices=Int(trailParameters,"numCornerVertices");
                    trail.numCapVertices=Int(trailParameters,"numCapVertices");
                }
                break;
            case ParticleSystemRenderer particleRenderer:
                if (d.TryGetProperty("m_Mesh", out var particleMesh)) particleRenderer.mesh = Resolve(context, particleMesh) as Mesh;
                particleRenderer.maxParticleSize = FieldReader.F(d, "m_MaxParticleSize");
                particleRenderer.minParticleSize = FieldReader.F(d, "m_MinParticleSize");
                particleRenderer.sortingFudge = FieldReader.F(d, "m_SortingFudge");
                particleRenderer.source = ParticleLoader.Shared(d);
                break;
        }
    }

    static void LineParameters(JsonElement p, out float multiplier, out float start, out float end, out Color c0, out Color c1, out int mode)
    {
        multiplier = FieldReader.F(p, "widthMultiplier");
        var curve = p.TryGetProperty("widthCurve", out var wc) ? FieldReader.Curve(wc) : new AnimationCurve(new Keyframe(0f, 1f));
        start = curve.Evaluate(0f);
        end = curve.length > 0 ? curve.Evaluate(curve[curve.length - 1].time) : start;
        var gradient = p.TryGetProperty("colorGradient", out var cg) ? FieldReader.GradientOf(cg) : new Gradient();
        c0 = gradient.Evaluate(0f);
        c1 = gradient.Evaluate(1f);
        mode = Int(p, "textureMode");
    }
}
