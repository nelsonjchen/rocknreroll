// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using StandardProbe = KatamariReroll.Host.Render.StandardProbe;

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off, On, TwoSided, ShadowsOnly }
    public enum BlendMode { Zero, One, DstColor, SrcColor, OneMinusDstColor, SrcAlpha, OneMinusSrcColor, DstAlpha, OneMinusDstAlpha, SrcAlphaSaturate, OneMinusSrcAlpha }
    public enum CompareFunction { Disabled, Never, Less, Equal, LessEqual, Greater, NotEqual, GreaterEqual, Always }
    public enum CullMode { Off, Front, Back }
    public enum CameraEvent { BeforeDepthTexture, AfterDepthTexture, BeforeDepthNormalsTexture, AfterDepthNormalsTexture, BeforeGBuffer, AfterGBuffer, BeforeLighting, AfterLighting, BeforeFinalPass, AfterFinalPass, BeforeForwardOpaque, AfterForwardOpaque, BeforeImageEffectsOpaque, AfterImageEffectsOpaque, BeforeSkybox, AfterSkybox, BeforeForwardAlpha, AfterForwardAlpha, BeforeImageEffects, AfterImageEffects, AfterEverything }
}

namespace UnityEngine
{
    /// Godot-side services the shim calls into. The host installs these at
    /// startup; tests can run without them.
    public interface IRenderHost
    {
        bool CreateRenderTexture(RenderTexture texture);
        void ReleaseRenderTexture(RenderTexture texture);
        void Blit(Texture source, RenderTexture dest, Material material, int pass);
        Godot.Image CaptureScreen();
        int ScreenWidth { get; }
        int ScreenHeight { get; }
        void ComponentEnabled(Component component);
        void ComponentDisabled(Component component);
        void ComponentDestroyed(Component component);
    }

    public static class RenderHost
    {
        public static IRenderHost Current;
    }

    public enum CameraClearFlags { Skybox = 1, Color = 2, SolidColor = 2, Depth = 3, Nothing = 4 }
    [Flags] public enum DepthTextureMode { None = 0, Depth = 1, DepthNormals = 2, MotionVectors = 4 }
    public enum LightType { Spot, Directional, Point, Area }
    public enum LightShadows { None, Hard, Soft }
    public enum LightRenderMode { Auto, ForcePixel, ForceVertex }
    public enum MotionVectorGenerationMode { Camera, Object, ForceNoMotion }
    public enum SpriteDrawMode { Simple, Sliced, Tiled }
    public enum RenderingPath { UsePlayerSettings = -1, VertexLit, Forward, DeferredLighting, DeferredShading }
    public enum LineTextureMode { Stretch, Tile, DistributePerSegment, RepeatPerSegment }
    public enum LineAlignment { View, TransformZ }

    /// Components backed by Godot nodes notify the host on lifecycle edges.
    public abstract class HostedBehaviour : Behaviour
    {
        internal override void HostEnable() => RenderHost.Current?.ComponentEnabled(this);
        internal override void HostDisable() => RenderHost.Current?.ComponentDisabled(this);
        internal override void HostDestroy() => RenderHost.Current?.ComponentDestroyed(this);
    }

    /// A host-side object to notify when its source changed (Renderer.hostWake).
    internal interface IHostWake { void Wake(); }

    public class Renderer : Component
    {
        bool enabled_ = true;
        [SerializeField] internal Material[] m_Materials = Array.Empty<Material>();
        [NonSerialized] internal MaterialPropertyBlock propertyBlock;
        [NonSerialized] internal int version;
        [NonSerialized] public object hostData;
        /// The host's draw for this renderer, woken by any change it publishes
        /// (materials, block, enabled, sorting, forceRenderingOff, mesh, layer),
        /// so unchanged renderers need no visit each frame.
        [NonSerialized] internal IHostWake hostWake;
        internal void HostWake() => hostWake?.Wake();

        public bool enabled
        {
            get => enabled_;
            set
            {
                if (enabled_ == value) return;
                enabled_ = value;
                version++; HostWake();
                if (gameObject != null && gameObject.activeInHierarchy)
                {
                    if (value) RenderHost.Current?.ComponentEnabled(this);
                    else RenderHost.Current?.ComponentDisabled(this);
                }
            }
        }

        internal override void HostEnable() { if (enabled_) RenderHost.Current?.ComponentEnabled(this); }
        internal override void HostDisable() { if (enabled_) RenderHost.Current?.ComponentDisabled(this); }
        internal override void HostDestroy() => RenderHost.Current?.ComponentDestroyed(this);

        public bool isVisible => enabled_ && gameObject.activeInHierarchy;
        public Bounds bounds { get; internal set; }
        int sortingOrder_,sortingLayerId_;
        string sortingLayerName_="Default";
        public int sortingOrder { get=>sortingOrder_; set {if(sortingOrder_==value)return;sortingOrder_=value;version++; HostWake();} }
        public int sortingLayerID { get=>sortingLayerId_; set {if(sortingLayerId_==value)return;sortingLayerId_=value;version++; HostWake();} }
        public string sortingLayerName { get=>sortingLayerName_; set=>sortingLayerName_=value; }
        public Rendering.ShadowCastingMode shadowCastingMode { get; set; } = Rendering.ShadowCastingMode.On;
        public bool receiveShadows { get; set; } = true;
        bool forceRenderingOff_;
        public bool forceRenderingOff { get => forceRenderingOff_; set { if (forceRenderingOff_ == value) return; forceRenderingOff_ = value; HostWake(); } }
        public int lightmapIndex { get; set; } = -1;
        public Vector4 lightmapScaleOffset { get; set; }
        public MotionVectorGenerationMode motionVectorGenerationMode { get; set; }

        public Material sharedMaterial
        {
            get => m_Materials.Length > 0 ? m_Materials[0] : null;
            set
            {
                if (m_Materials.Length == 0) m_Materials = new Material[1];
                else if (ReferenceEquals(m_Materials[0], value)) return;
                m_Materials[0] = value;
                version++; HostWake();
            }
        }

        public Material[] sharedMaterials
        {
            get => (Material[])m_Materials.Clone();
            set { m_Materials = (Material[])value.Clone(); version++; HostWake(); }
        }

        // Unity clones shared materials on first access to .material(s).
        [NonSerialized] bool instanced;

        void Instance()
        {
            if (this is LineRenderer line) line.EnsureDefaultMaterial();
            if (instanced) return;
            instanced = true;
            for (var i = 0; i < m_Materials.Length; i++)
            {
                if (m_Materials[i] == null) continue;
                m_Materials[i] = new Material(m_Materials[i]) { name = m_Materials[i].name + " (Instance)" };
            }
            version++; HostWake();
        }

        public Material material
        {
            get
            {
                Instance();
                return sharedMaterial;
            }
            set
            {
                sharedMaterial = value;
                instanced = true;
            }
        }

        public Material[] materials
        {
            get
            {
                Instance();
                return (Material[])m_Materials.Clone();
            }
            set
            {
                sharedMaterials = value;
                instanced = true;
            }
        }

        public void SetPropertyBlock(MaterialPropertyBlock properties)
        {
            if (properties == null || properties.isEmpty)
            {
                if (propertyBlock == null) return;
                propertyBlock = null;
            }
            else if (!ReferenceEquals(propertyBlock, properties))
            {
                // The renderer owns its copy. Retain its capacity across
                // updates, but replace all keys so removed overrides disappear.
                propertyBlock ??= new MaterialPropertyBlock();
                propertyBlock.CopyFrom(properties);
            }
            version++; HostWake();
        }

        public void GetPropertyBlock(MaterialPropertyBlock dest)
        {
            if (propertyBlock == null) { dest.Clear(); return; }
            dest.CopyFrom(propertyBlock);
        }
    }

    public sealed class MeshFilter : Component
    {
        [SerializeField] Mesh m_Mesh;

        public Mesh sharedMesh { get => m_Mesh; set { if (ReferenceEquals(m_Mesh, value)) return; m_Mesh = value; WakeRenderers(); } }
        public Mesh mesh { get => m_Mesh; set => sharedMesh = value; }
        void WakeRenderers()
        {
            var go = gameObject;
            if (go == null) return;
            foreach (var c in go.components) if (c is Renderer r) r.HostWake();
        }
    }

    public sealed class MeshRenderer : Renderer
    {
        public Mesh additionalVertexStreams { get; set; }
    }

    public sealed class SkinnedMeshRenderer : Renderer
    {
        [SerializeField] Mesh m_Mesh;
        [SerializeField] Transform[] m_Bones = Array.Empty<Transform>();
        [SerializeField] Transform m_RootBone;
        [NonSerialized] readonly Dictionary<int, float> blendShapeWeights = new();

        public Mesh sharedMesh { get => m_Mesh; set { m_Mesh = value; version++; } }
        public Transform[] bones { get => m_Bones; set { m_Bones = value; version++; } }
        public Transform rootBone { get => m_RootBone; set => m_RootBone = value; }
        public bool updateWhenOffscreen { get; set; }
        public Bounds localBounds { get; set; }
        public SkinQuality quality { get; set; }

        public float GetBlendShapeWeight(int index) => blendShapeWeights.TryGetValue(index, out var w) ? w : 0f;

        public void SetBlendShapeWeight(int index, float value)
        {
            blendShapeWeights[index] = value;
            version++;
        }

        public void BakeMesh(Mesh mesh) => mesh.godotMesh = m_Mesh?.godotMesh;
    }

    public enum SkinQuality { Auto, Bone1, Bone2, Bone4 }

    public sealed class SpriteRenderer : Renderer
    {
        Sprite sprite_;
        Color color_ = Color.white;

        public Sprite sprite { get => sprite_; set { sprite_ = value; version++; } }
        public Color color { get => color_; set { color_ = value; version++; } }
        bool flipX_,flipY_;
        SpriteDrawMode drawMode_;
        Vector2 size_;
        public bool flipX { get=>flipX_; set {if(flipX_==value)return;flipX_=value;version++;} }
        public bool flipY { get=>flipY_; set {if(flipY_==value)return;flipY_=value;version++;} }
        public SpriteDrawMode drawMode { get=>drawMode_; set {if(drawMode_==value)return;drawMode_=value;version++;} }
        public Vector2 size { get=>size_; set {if(size_==value)return;size_=value;version++;} }
    }

    public sealed class LineRenderer : Renderer
    {
        Vector3[] positions = Array.Empty<Vector3>();
        // Result2's lines serialize empty material slots but its original
        // StarLine accesses .material. Supply the standalone line material,
        // without substituting materials on unrelated mesh renderers.
        internal void EnsureDefaultMaterial()
        {
            if(sharedMaterial==null) sharedMaterial=new Material(Shader.Find("Standalone/Default-Line")) {name="Default-Line"};
        }

        public int positionCount
        {
            get => positions.Length;
            set { Array.Resize(ref positions, value); version++; }
        }

        [Obsolete] public void SetVertexCount(int count) => positionCount = count;
        public void SetPosition(int index, Vector3 position) { if(positions[index]==position)return;positions[index] = position; version++; }
        public Vector3 GetPosition(int index) => positions[index];
        public void SetPositions(Vector3[] newPositions) { positions = (Vector3[])newPositions.Clone(); version++; }
        float startWidth_=1,endWidth_=1,widthMultiplier_=1;
        Color startColor_=Color.white,endColor_=Color.white;
        bool world_=true,loop_;
        LineTextureMode textureMode_;
        LineAlignment alignment_;
        public float startWidth { get=>startWidth_; set {if(startWidth_==value)return;startWidth_=value;version++;} }
        public float endWidth { get=>endWidth_; set {if(endWidth_==value)return;endWidth_=value;version++;} }
        public float widthMultiplier { get=>widthMultiplier_; set {if(widthMultiplier_==value)return;widthMultiplier_=value;version++;} }
        public Color startColor { get=>startColor_; set {if(startColor_==value)return;startColor_=value;version++;} }
        public Color endColor { get=>endColor_; set {if(endColor_==value)return;endColor_=value;version++;} }
        public bool useWorldSpace { get=>world_; set {if(world_==value)return;world_=value;version++;} }
        public bool loop { get=>loop_; set {if(loop_==value)return;loop_=value;version++;} }
        public LineTextureMode textureMode { get=>textureMode_; set {if(textureMode_==value)return;textureMode_=value;version++;} }
        public LineAlignment alignment { get=>alignment_; set {if(alignment_==value)return;alignment_=value;version++;} }
        [Obsolete] public void SetWidth(float start, float end) { startWidth = start; endWidth = end; }
        [Obsolete] public void SetColors(Color start, Color end) { startColor = start; endColor = end; }
    }

    public sealed class TrailRenderer : Renderer
    {
        // Explicit engine fields survive Instantiate; compiler-generated
        // property backing fields are deliberately excluded by the cloner.
        float time_=5, widthMultiplier_=1, minDistance_=.1f;
        bool emitting_=true, autodestruct_;
        AnimationCurve width_=AnimationCurve.Constant(0,1,1);
        Gradient color_=new();
        LineAlignment alignment_;
        LineTextureMode textureMode_;
        int corners_,caps_;
        [NonSerialized] internal int clearRevision;
        public float time { get=>time_; set=>time_=value; }
        public float widthMultiplier { get=>widthMultiplier_; set=>widthMultiplier_=value; }
        public float minVertexDistance { get=>minDistance_; set=>minDistance_=value; }
        public bool emitting { get=>emitting_; set=>emitting_=value; }
        public bool autodestruct { get=>autodestruct_; set=>autodestruct_=value; }
        public AnimationCurve widthCurve { get=>width_; set=>width_=value??new(); }
        public Gradient colorGradient { get=>color_; set=>color_=value??new(); }
        public LineAlignment alignment { get=>alignment_; set=>alignment_=value; }
        public LineTextureMode textureMode { get=>textureMode_; set=>textureMode_=value; }
        public int numCornerVertices { get=>corners_; set=>corners_=Math.Max(0,value); }
        public int numCapVertices { get=>caps_; set=>caps_=Math.Max(0,value); }
        public float startWidth { get=>width_.Evaluate(0); set=>SetWidth(0,value); }
        public float endWidth { get=>width_.Evaluate(1); set=>SetWidth(1,value); }
        void SetWidth(float at,float value)
        {
            var keys=width_.keys;
            for(int i=0;i<keys.Length;i++)if(keys[i].time==at){keys[i].value=value;width_.keys=keys;return;}
            width_.AddKey(at,value);
        }
        public Color startColor { get=>color_.Evaluate(0); set=>SetColor(true,value); }
        public Color endColor { get=>color_.Evaluate(1); set=>SetColor(false,value); }
        void SetColor(bool start,Color value)
        {
            var a=start?value:startColor;var b=start?endColor:value;
            color_.SetKeys(new[]{new GradientColorKey(a,0),new GradientColorKey(b,1)},
                new[]{new GradientAlphaKey(a.a,0),new GradientAlphaKey(b.a,1)});
        }
        public void Clear() { clearRevision++; version++; }
    }

    public sealed class Light : HostedBehaviour
    {
        public LightType type = LightType.Point;
        public Color color = Color.white;
        public float intensity = 1f;
        public float bounceIntensity = 1f;
        public float range = 10f;
        public float spotAngle = 30f;
        public LightShadows shadows;
        public float shadowStrength = 1f;
        public int cullingMask = -1;
        public LightRenderMode renderMode;
    }

    public sealed class Camera : HostedBehaviour
    {
        static readonly List<Camera> enabledCameras = new();

        public static Camera main
        {
            get
            {
                foreach (var c in enabledCameras)
                    if (c.CompareTag("MainCamera") && c.isActiveAndEnabled) return c;
                return null;
            }
        }

        public static Camera current { get; internal set; }
        public static Camera[] allCameras => enabledCameras.ToArray();
        public static int allCamerasCount => enabledCameras.Count;
        // Host-owned frame snapshot; the public array keeps independent ownership.
        internal static void CopyActiveCameras(List<Camera> result)
        {
            result.Clear();
            foreach (var camera in enabledCameras)
                if (camera.isActiveAndEnabled) result.Add(camera);
        }

        internal override void HostEnable()
        {
            if (!enabledCameras.Contains(this)) enabledCameras.Add(this);
            base.HostEnable();
        }

        internal override void HostDisable()
        {
            enabledCameras.Remove(this);
            base.HostDisable();
        }

        internal override void HostDestroy()
        {
            enabledCameras.Remove(this);
            base.HostDestroy();
        }

        [NonSerialized] public object hostData;
        [NonSerialized] internal int version;

        public float fieldOfView = 60f;
        public float nearClipPlane = 0.3f;
        public float farClipPlane = 1000f;
        public bool orthographic;
        public float orthographicSize = 5f;
        public float depth;
        public int cullingMask = -1;
        public int eventMask = -1;
        public CameraClearFlags clearFlags = CameraClearFlags.Skybox;
        public Color backgroundColor = new Color(0.19f, 0.3f, 0.47f, 0f);
        public RenderTexture targetTexture;
        public Rect rect = new Rect(0f, 0f, 1f, 1f);
        public DepthTextureMode depthTextureMode;
        public bool allowHDR;
        public bool allowMSAA = true;
        public bool useOcclusionCulling = true;
        public float[] layerCullDistances = new float[32];
        public bool layerCullSpherical;
        public int targetDisplay;
        public RenderingPath renderingPath = RenderingPath.UsePlayerSettings;
        public RenderingPath actualRenderingPath => RenderingPath.Forward;
        public bool allowDynamicResolution;
        public void SetTargetBuffers(RenderBuffer colorBuffer, RenderBuffer depthBuffer) => targetTexture = colorBuffer.texture;

        int TargetWidth => targetTexture?.width ?? Screen.width;
        int TargetHeight => targetTexture?.height ?? Screen.height;

        public Rect pixelRect
        {
            get => new Rect(rect.x * TargetWidth, rect.y * TargetHeight, rect.width * TargetWidth, rect.height * TargetHeight);
            set => rect = new Rect(value.x / TargetWidth, value.y / TargetHeight, value.width / TargetWidth, value.height / TargetHeight);
        }

        /// The pixel a camera's edge is drawn at. Each edge is rounded by itself: a width cut off to whole pixels
        /// left the last column of the second player's half undrawn at 2560 across.
        internal static int PixelEdge(float at) => (int)MathF.Floor(at + .5f);

        public int pixelWidth { get { var r = pixelRect; return PixelEdge(r.xMax) - PixelEdge(r.x); } }
        public int pixelHeight { get { var r = pixelRect; return PixelEdge(r.yMax) - PixelEdge(r.y); } }

        float aspectOverride = -1f;

        public float aspect
        {
            get => aspectOverride > 0f ? aspectOverride : pixelHeight > 0 ? (float)pixelWidth / pixelHeight : 1f;
            set => aspectOverride = value;
        }

        public void ResetAspect() => aspectOverride = -1f;

        // Camera space looks down -Z (OpenGL convention), as in Unity.
        public Matrix4x4 worldToCameraMatrix
        {
            get
            {
                var flip = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
                return flip * transform.worldToLocalMatrix;
            }
        }

        public Matrix4x4 cameraToWorldMatrix => worldToCameraMatrix.inverse;

        Matrix4x4? projectionOverride;

        public Matrix4x4 projectionMatrix
        {
            get
            {
                if (projectionOverride.HasValue) return projectionOverride.Value;
                if (orthographic)
                {
                    var halfWidth = orthographicSize * aspect;
                    return Matrix4x4.Ortho(-halfWidth, halfWidth, -orthographicSize, orthographicSize, nearClipPlane, farClipPlane);
                }
                // The angle the host draws, so that screen points and rays meet the picture on every shape of screen.
                return Matrix4x4.Perspective(KatamariReroll.Host.WideScreen.VerticalFov(this), aspect, nearClipPlane, farClipPlane);
            }
            set => projectionOverride = value;
        }

        public void ResetProjectionMatrix() => projectionOverride = null;

        public Vector3 WorldToViewportPoint(Vector3 position)
        {
            var view = worldToCameraMatrix.MultiplyPoint3x4(position);
            var clip = projectionMatrix * new Vector4(view.x, view.y, view.z, 1f);
            if (clip.w == 0f) return new Vector3(0.5f, 0.5f, -view.z);
            return new Vector3(clip.x / clip.w * 0.5f + 0.5f, clip.y / clip.w * 0.5f + 0.5f, -view.z);
        }

        public Vector3 WorldToScreenPoint(Vector3 position)
        {
            var v = WorldToViewportPoint(position);
            var r = pixelRect;
            return new Vector3(r.x + v.x * r.width, r.y + v.y * r.height, v.z);
        }

        public Vector3 ViewportToWorldPoint(Vector3 position)
        {
            var inverse = (projectionMatrix * worldToCameraMatrix).inverse;
            var ndc = new Vector4(position.x * 2f - 1f, position.y * 2f - 1f, 0f, 1f);
            if (orthographic)
            {
                var nearPoint = inverse * ndc;
                var point = (Vector3)(nearPoint / nearPoint.w);
                return point + transform.forward * (position.z - nearClipPlane);
            }
            var near = inverse * new Vector4(ndc.x, ndc.y, -1f, 1f);
            var nearWorld = (Vector3)(near / near.w);
            var direction = (nearWorld - transform.position).normalized;
            var forwardDistance = Vector3.Dot(direction, transform.forward);
            return transform.position + direction * (position.z / Math.Max(forwardDistance, 1E-06f));
        }

        public Vector3 ScreenToWorldPoint(Vector3 position)
        {
            var r = pixelRect;
            return ViewportToWorldPoint(new Vector3((position.x - r.x) / r.width, (position.y - r.y) / r.height, position.z));
        }

        public Vector3 ScreenToViewportPoint(Vector3 position)
        {
            var r = pixelRect;
            return new Vector3((position.x - r.x) / r.width, (position.y - r.y) / r.height, position.z);
        }

        public Vector3 ViewportToScreenPoint(Vector3 position)
        {
            var r = pixelRect;
            return new Vector3(r.x + position.x * r.width, r.y + position.y * r.height, position.z);
        }

        public Ray ViewportPointToRay(Vector3 position)
        {
            var origin = orthographic ? ViewportToWorldPoint(new Vector3(position.x, position.y, nearClipPlane)) : transform.position;
            var target = ViewportToWorldPoint(new Vector3(position.x, position.y, Math.Max(nearClipPlane, 1f)));
            return new Ray(origin, target - origin);
        }

        public Ray ScreenPointToRay(Vector3 position) => ViewportPointToRay(ScreenToViewportPoint(position));

        public void Render() => RenderHost.Current?.ComponentEnabled(this);
        public void SetReplacementShader(Shader shader, string replacementTag) { }
        public void ResetReplacementShader() { }
        public void AddCommandBuffer(Rendering.CameraEvent evt, object buffer) { }
        public void RemoveCommandBuffer(Rendering.CameraEvent evt, object buffer) { }
    }

    public struct Resolution
    {
        public int width { get; set; }
        public int height { get; set; }
        public int refreshRate { get; set; }
        public override string ToString() => $"{width} x {height} @ {refreshRate}Hz";
    }

    public enum FullScreenMode { ExclusiveFullScreen, FullScreenWindow, MaximizedWindow, Windowed }
    public enum ScreenOrientation { Unknown, Portrait, PortraitUpsideDown, LandscapeLeft, LandscapeRight, AutoRotation, Landscape = 3 }

    public static class Screen
    {
        public static int width => RenderHost.Current?.ScreenWidth ?? 1280;
        public static int height => RenderHost.Current?.ScreenHeight ?? 720;
        public static float dpi => 96f;
        public static bool fullScreen
        {
            get => KatamariReroll.Platform.WindowService.FullScreen;
            set => fullScreenMode = value ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
        }
        public static FullScreenMode fullScreenMode
        {
            get => KatamariReroll.Platform.WindowService.FullscreenMode;
            set => KatamariReroll.Platform.WindowService.SetFullscreen(value);
        }
        public static Resolution currentResolution => new() { width = width, height = height, refreshRate = 60 };
        public static Resolution[] resolutions => KatamariReroll.Platform.WindowService.Resolutions();
        public static int sleepTimeout { get; set; }
        public static ScreenOrientation orientation { get; set; } = ScreenOrientation.Landscape;

        public static void SetResolution(int width, int height, bool fullscreen) => SetResolution(width, height, fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
        public static void SetResolution(int width, int height, bool fullscreen, int preferredRefreshRate) => SetResolution(width, height, fullscreen);
        public static void SetResolution(int width, int height, FullScreenMode mode) => KatamariReroll.Platform.WindowService.SetResolution(width, height, mode);
        public static void SetResolution(int width, int height, FullScreenMode mode, int preferredRefreshRate) => SetResolution(width, height, mode);
    }

    public static class QualitySettings
    {
        public static int vSyncCount
        {
            get => Godot.DisplayServer.WindowGetVsyncMode() == Godot.DisplayServer.VSyncMode.Disabled ? 0 : 1;
            set => KatamariReroll.Platform.WindowService.SetVsync(value > 0);
        }
        public static int antiAliasing { get; set; }
        public static int masterTextureLimit { get; set; }
        public static AnisotropicFiltering anisotropicFiltering { get; set; }
        public static int pixelLightCount { get; set; } = 4;
        public static float shadowDistance { get; set; } = 150f;
        public static ColorSpace activeColorSpace => ColorSpace.Gamma;
        public static string[] names => new[] { "Default" };
        public static int GetQualityLevel() => 0;
        public static void SetQualityLevel(int index) { }
        public static void SetQualityLevel(int index, bool applyExpensiveChanges) { }
    }

    public enum AnisotropicFiltering { Disable, Enable, ForceEnable }
    public enum ColorSpace { Uninitialized = -1, Gamma, Linear }

    public static class RenderSettings
    {
        public static bool fog { get; set; }
        public static Color fogColor { get; set; } = Color.gray;
        public static float fogDensity { get; set; } = 0.01f;
        public static float fogStartDistance { get; set; }
        public static float fogEndDistance { get; set; } = 300f;
        public static FogMode fogMode { get; set; } = FogMode.Linear;
        public static Color ambientLight { get; set; } = new Color(0.2f, 0.2f, 0.2f, 1f);
        public static Color ambientSkyColor { get; set; } = new Color(0.2f, 0.2f, 0.2f, 1f);
        public static float ambientIntensity { get; set; } = 1f;
        internal static int ambientMode;
        internal static StandardProbe ambientProbe;
        public static Material skybox { get; set; }
        internal static Cubemap reflectionCube;
        internal static float reflectionIntensity=1;

        /// One scene's lighting settings. Like Unity, only the active
        /// scene's settings are live; additive loads don't change them.
        internal sealed class SceneState
        {
            public bool fog;
            public Color fogColor, ambientLight, ambientSkyColor;
            public float fogDensity, fogStartDistance, fogEndDistance, ambientIntensity;
            public int ambientMode;
            public StandardProbe ambientProbe;
            public FogMode fogMode;
            public Material skybox;
            public Cubemap reflectionCube;
            public float reflectionIntensity=1;

            public static SceneState Capture() => new()
            {
                fog = RenderSettings.fog, fogColor = RenderSettings.fogColor, fogDensity = RenderSettings.fogDensity,
                fogStartDistance = RenderSettings.fogStartDistance, fogEndDistance = RenderSettings.fogEndDistance,
                fogMode = RenderSettings.fogMode, ambientLight = RenderSettings.ambientLight,
                ambientSkyColor = RenderSettings.ambientSkyColor, ambientIntensity = RenderSettings.ambientIntensity,
                ambientMode = RenderSettings.ambientMode,
                ambientProbe = RenderSettings.ambientProbe,
                skybox = RenderSettings.skybox,
                reflectionCube=RenderSettings.reflectionCube, reflectionIntensity=RenderSettings.reflectionIntensity,
            };

            public void Apply()
            {
                RenderSettings.fog = fog;
                RenderSettings.fogColor = fogColor;
                RenderSettings.fogDensity = fogDensity;
                RenderSettings.fogStartDistance = fogStartDistance;
                RenderSettings.fogEndDistance = fogEndDistance;
                RenderSettings.fogMode = fogMode;
                RenderSettings.ambientLight = ambientLight;
                RenderSettings.ambientSkyColor = ambientSkyColor;
                RenderSettings.ambientIntensity = ambientIntensity;
                RenderSettings.ambientMode = ambientMode;
                RenderSettings.ambientProbe = ambientProbe;
                RenderSettings.skybox = skybox;
                RenderSettings.reflectionCube=reflectionCube;
                RenderSettings.reflectionIntensity=reflectionIntensity;
            }
        }
    }

    public enum FogMode { Linear = 1, Exponential, ExponentialSquared }

    public static class Graphics
    {
        public static void Blit(Texture source, RenderTexture dest) => RenderHost.Current?.Blit(source, dest, null, -1);
        public static void Blit(Texture source, RenderTexture dest, Material mat) => RenderHost.Current?.Blit(source, dest, mat, -1);
        public static void Blit(Texture source, RenderTexture dest, Material mat, int pass) => RenderHost.Current?.Blit(source, dest, mat, pass);
        public static void Blit(Texture source, Material mat) => RenderHost.Current?.Blit(source, null, mat, -1);
        public static void Blit(Texture source, Material mat, int pass) => RenderHost.Current?.Blit(source, null, mat, pass);
        internal static Godot.Image CaptureScreen() => RenderHost.Current?.CaptureScreen();
    }

    public static class GL
    {
        public const int TRIANGLES = 4, TRIANGLE_STRIP = 5, QUADS = 7, LINES = 1, LINE_STRIP = 2;
        public static bool sRGBWrite { get; set; }
        public static void PushMatrix() { }
        public static void PopMatrix() { }
        public static void LoadOrtho() { }
        public static void LoadIdentity() { }
        public static void Begin(int mode) { }
        public static void End() { }
        public static void Vertex3(float x, float y, float z) { }
        public static void TexCoord2(float x, float y) { }
        public static void MultiTexCoord2(int unit, float x, float y) { }
        public static void Color(Color c) { }
        public static void Clear(bool clearDepth, bool clearColor, Color backgroundColor) { }
        public static void Clear(bool clearDepth, bool clearColor, Color backgroundColor, float depth) { }
    }

    public static class SystemInfo
    {
        public static string deviceUniqueIdentifier => "standalone";
        public static string deviceModel => "Mac";
        public static string deviceName => "Mac";
        public static string operatingSystem => Godot.OS.GetName();
        public static string graphicsDeviceName => Godot.RenderingServer.GetVideoAdapterName();
        public static int systemMemorySize => 8192;
        public static int graphicsMemorySize => 4096;
        public static int processorCount => Environment.ProcessorCount;
        public static bool supportsImageEffects => true;
        public static bool supportsRenderTextures => true;
        public static bool SupportsRenderTextureFormat(RenderTextureFormat format) => true;
        public static bool SupportsTextureFormat(TextureFormat format) => true;
        public static int maxTextureSize => 16384;
    }
}
