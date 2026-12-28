// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Rendering resources live here; the recovered scene graph remains authoritative.
public sealed partial class NativeRenderHost : U.IRenderHost, IDisposable
{
    public static Action<string,double,int,int> DebugParticleMeasurement;
    static readonly bool traceParticleSpikes = Array.IndexOf(LaunchArgs.Get(), "--trace-particle-spikes") >= 0;
    readonly UnityHost host;
    readonly ShaderMaterial photoCopy;
    readonly Rid scenario;
    readonly RendererBridge.ReleaseQueue retiredDraws = new();
    internal static bool HasRetiredDraws =>
        U.RenderHost.Current is NativeRenderHost host && !host.retiredDraws.IsEmpty;
    readonly Dictionary<U.Renderer, RendererBridge> stagedDraws = new();
    readonly RenderPipelineWarm pipelineWarm;
    readonly Dictionary<U.Renderer, RendererBridge> draws = new();
    readonly DrawSchedule schedule = new();
    readonly HudWorld hud = new();
    World3D levelWorld;
    Rid hudScenario;
    Func<int, Rid> routeOf;
    Rid Route(int unityLayer) => hud.For(unityLayer, scenario);
    static readonly bool traceCameraLayers = Array.IndexOf(LaunchArgs.Get(), "--trace-camera-layers") >= 0;
    static readonly bool compatibility = RS.GetCurrentRenderingMethod() == "gl_compatibility";
    static readonly bool msaaOff = System.Environment.GetEnvironmentVariable("KATAMARI_MSAA") == "0";
    static readonly bool traceViewportFormats = Array.IndexOf(LaunchArgs.Get(), "--trace-scenes") >= 0;
    static readonly bool stageCameraResize = Array.IndexOf(LaunchArgs.Get(), "--legacy-camera-viewport-resize") < 0;
    internal DrawSchedule Schedule => schedule;
    Func<int, uint> layerOf;
    int drawsVersion;
    readonly List<(Texture2D Image, Material Material)> screenLayers = new();
    readonly Dictionary<U.Transform,List<RendererBridge>> transformDraws = new();
    readonly Dictionary<U.ParticleSystem,ParticleBridge> particles = new();
    U.GameObject rainRoot;
    IEnumerator<int> rainWarmup;
    readonly List<U.Collider> rainColliders = new();
    SubViewport rainWarmViewport;
    MeshInstance3D rainWarmDraw;
    readonly Dictionary<U.LineRenderer,LineBridge> lines = new();
    readonly Dictionary<U.TrailRenderer,TrailBridge> trails = new();
    readonly Dictionary<U.SpriteRenderer,SpriteBridge> sprites = new();
    readonly Dictionary<U.Camera, View> views = new();
    readonly Queue<View> retiredViews = new();
    ulong viewHandoffFrame;
    readonly Dictionary<U.RenderTexture, SubViewport> targets = new();
    // Right-eye copies of stereo render targets (StereoEyes).
    readonly Dictionary<U.RenderTexture, SubViewport> rightTargets = new();
    readonly Dictionary<U.RenderTexture, TextureRect> blits = new();
    readonly RenderLayerPlan layerPlan = new();
    readonly List<U.Canvas> frameCanvasPasses = new();
    readonly Dictionary<U.Canvas,WorldCanvasPlane> worldCanvases = new();
    readonly Dictionary<U.SpriteRenderer,LitSpriteBridge> litSprites = new();
    readonly NativeCanvas canvas;
    readonly Dictionary<U.Font, float> fontLineRatios = new();
    readonly List<CameraCallbacks> submittedCallbacks = new();
    readonly Dictionary<U.Camera,CameraCallbacks> cameraCallbacks = new();
    readonly List<U.Camera> frameCameras = new();
    readonly HashSet<U.RenderTexture> submittedTargets = new();
    readonly HashSet<U.RenderTexture> retainedColorTargets = new();
    readonly List<U.ParticleSystem> stoppedParticles = new();
    static readonly Shader targetClearShader = new() { Code = """
shader_type canvas_item;
render_mode unshaded, blend_disabled;
void fragment() { COLOR = vec4(0.0); }
""" };
    readonly ShaderMaterial targetClearMaterial = new() { Shader = targetClearShader };
    // A transparent camera image holds premultiplied colour (Godot's 3D blends
    // scale RGB by alpha, and additive draws add RGB without coverage). Unity
    // stacks such cameras in one framebuffer, so composite them premultiplied:
    // straight-alpha compositing dropped the HUD Prince's additive glow.
    internal static readonly CanvasItemMaterial premultipliedOutput = new() { BlendMode = CanvasItemMaterial.BlendModeEnum.PremultAlpha };
    internal float FontLineRatio(U.Font font)
    {
        if (font == null) return 0;
        if (!fontLineRatios.TryGetValue(font, out var ratio)) fontLineRatios[font] = ratio = host.Loader.RenderFontLineRatio(font);
        return ratio;
    }
    /// What UpdateStereoTrimmed last gave a view's right-eye nodes.
    sealed class RightState
    {
        public bool On;public World3D World;public Vector2I? Size;public bool? Transparent;
        public Godot.Environment Environment;public uint? Cull;public float Near=float.NaN,Far=float.NaN,Fov=float.NaN,OrthoSize=float.NaN;
        public Camera3D.ProjectionType? Projection;public Vector2? FrustumOffset;public Transform3D? Pose;
        public Vector2I? OutputSize;public int? Z;public Material Material;public bool MaterialKnown;public Vector2? Position;public uint? Layer;
        public Vector2I? TargetSize;public int? ClearZ;public Vector2? ClearPosition;public Vector2I? ClearSize;
    }
    sealed partial class View
    {
        public SubViewport Viewport;public Camera3D Camera;public TextureRect Output;
        public ColorRect TargetClear;
        public U.RenderTexture PreparedTargetSource;
        public SubViewport PreparedTarget;
        public World3D World;
        // The values this flush last gave the Godot nodes, so unchanged ones
        // are not set again every frame (each set is an engine call). Only
        // properties no other code writes are kept here.
        public Vector2I LastSize=new(-1,-1);public bool? LastTransparent;public Color? LastBackground;
        public uint? LastCull;public float LastNear=float.NaN,LastFar=float.NaN,LastFov=float.NaN;
        // RenderTrim: the rest of the node state this flush writes, so an
        // unchanged view costs no engine calls. New nodes start visible.
        public bool Submitted;
        public bool OutputShown=true,ClearShown=true,RightShown=true,RightClearShown=true;
        public bool? LastHdr;public Viewport.Msaa? LastMsaa;
        public Camera3D.ProjectionType? LastProjection;public float LastOrthoSize=float.NaN;public Transform3D? LastTransform;
        public uint? LastVisibilityLayer;public Vector2? LastClearPosition;public Vector2I? LastClearSize;public int? LastClearZ;
        public Material LastMaterial;public bool MaterialKnown;
        public RightState Right=new();
        // ViewMerge: the output shows the canvas image directly (no 3D pass).
        public bool Direct;public Texture2D ShownTexture,RightShownTexture;
        Texture2D image,rightImage;public Texture2D Image=>image??=Viewport.GetTexture();public Texture2D RightImage=>rightImage??=RightViewport.GetTexture();public ShaderMaterial DirectMaterial;public bool? LastOpaque;
        // Its 3D viewport is 2x2 meanwhile; Regrown: it has needed its full size again.
        public bool Shrunk,Regrown;public int DirectFrames,HiddenFrames;
        // Drawn ahead at 2x2, not yet for real.
        public bool Warm;
        // Something copies this camera's viewport image (Blit in a camera callback): it must keep rendering.
        public bool ImageRead;
        public void ShowOutput(bool v){if(!RenderTrim.Enabled||OutputShown!=v){Output.Visible=v;OutputShown=v;}}
        public void ShowClear(bool v){if(TargetClear==null)return;if(!RenderTrim.Enabled||ClearShown!=v){TargetClear.Visible=v;ClearShown=v;}}
        public void ShowRight(bool v){if(RightOutput==null)return;if(!RenderTrim.Enabled||RightShown!=v){RightOutput.Visible=v;RightShown=v;}}
        public void ShowRightClear(bool v){if(RightTargetClear==null)return;if(!RenderTrim.Enabled||RightClearShown!=v){RightTargetClear.Visible=v;RightClearShown=v;}}
        /// The output's material, read from the node unless this flush set it last.
        public Material OutputMaterial=>RenderTrim.Enabled&&MaterialKnown?LastMaterial:Output.Material;
        public void SetOutputMaterial(Material m){if(!RenderTrim.Enabled||!MaterialKnown||!ReferenceEquals(LastMaterial,m)){Output.Material=m;LastMaterial=m;MaterialKnown=true;}}
        public Vector2 LastPosition=new(float.NaN,float.NaN),LastOutputSize=new(float.NaN,float.NaN);public int? LastZ;
        public CanvasItem.TextureFilterEnum LastFilter=CanvasItem.TextureFilterEnum.ParentNode;
        // Right eye of a stereo presentation (StereoEyes); the main members are the left eye.
        public SubViewport RightViewport;public Camera3D RightCamera;public TextureRect RightOutput;
        public ColorRect RightTargetClear;public World3D RightWorld;
        public readonly Dictionary<U.Canvas,CameraCanvasPlane> RightCanvases=new();
        public void HideRight()
        {
            if(RightViewport!=null&&(!RenderTrim.Enabled||Right.On)){RightViewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;Right.On=false;}
            ShowRight(false);
            ShowRightClear(false);
        }
        public readonly Dictionary<U.Canvas,CameraCanvasPlane> Canvases=new();
        public AmbientOcclusion Occlusion;
        public readonly CameraEffects Effects=new();
        public readonly DepthOfField DepthOfField=new();
        public void Dispose()
        {
            DiscardPreparedTarget();
            foreach(var plane in Canvases.Values)plane.Dispose();Canvases.Clear();
            Occlusion?.Dispose();Occlusion=null;
            Effects.Dispose();DepthOfField.Dispose();TargetClear?.QueueFree();Output.QueueFree();Viewport.QueueFree();
            foreach(var plane in RightCanvases.Values)plane.Dispose();RightCanvases.Clear();
            RightTargetClear?.QueueFree();RightOutput?.QueueFree();RightViewport?.QueueFree();
        }
        public void DiscardPreparedTarget()
        {
            PreparedTarget?.QueueFree();
            PreparedTarget = null;
            PreparedTargetSource = null;
        }
    }
    /// The window composites in linear space (desktop); see the constructor.
    internal static bool LinearUi { get; private set; }
    public NativeRenderHost(UnityHost host)
    {
        this.host = host;
        scenario = host.GameViewport.FindWorld3D().Scenario;
        if (RenderPipelineWarm.Enabled)
        {
            pipelineWarm = new RenderPipelineWarm(scenario);
            U.SceneManagement.SceneManager.sceneLoaded += RecordViewHandoff;
            CameraEffects.Prewarm(host.RenderRoot);
            TrailBridge.Prewarm(pipelineWarm);
        }
        canvas = new NativeCanvas(); host.RenderRoot.AddChild(canvas);
        // REROLL is a linear-color-space project: its UI blends translucent pixels in
        // linear space (Presents ring slots, measured against REROLL captures). The
        // window's 2D therefore runs in HDR 2D, and cameras drawn straight to it keep
        // their linear output. Quest/Android keeps the cheaper LDR path.
        LinearUi = OS.GetName() != "Android" && System.Environment.GetEnvironmentVariable("KATAMARI_LDR_UI") != "1";
        if (LinearUi) host.GameViewport.UseHdr2D = true;
        RS.FramePostDraw += FrameRendered;
        MeshWarm.Install();
        if (RS.GetRenderingDevice() != null)
        {
            photoCopy = new ShaderMaterial { Shader = new Shader { Code = """
                shader_type texture_blit;
                uniform sampler2D camera_pixels : hint_blit_source0;
                void blit() {
                    ivec2 pixel = ivec2(FRAGCOORD.xy);
                    pixel.y = textureSize(camera_pixels, 0).y - 1 - pixel.y;
                    COLOR0 = texelFetch(camera_pixels, pixel, 0);
                }
                """ } };
            using var warm = CopyPhoto(U.Texture2D.whiteTexture.godotTexture, 4, 4);
        }
        ViewMerge.Prepare(host);
        RS.FramePreDraw += SkipUnseenTargets;
        // Scripts read Screen.width/height many times per frame; each read was
        // two native calls. The root viewport reports its own resizes.
        var viewport = host.GameViewport;
        void Measure() { var size = viewport.GetVisibleRect().Size; screenWidth = (int)size.X; screenHeight = (int)size.Y; Platform.DisplayDensity.Refresh(); }
        Measure(); viewport.SizeChanged += Measure;
    }
    int screenWidth, screenHeight;
    public int ScreenWidth => screenWidth;
    public int ScreenHeight => screenHeight;
    uint Layer(int unityLayer) => layerPlan.Layer(unityLayer);
    // Cached so the per-frame transform publish allocates no delegate.
    Action<U.Transform> syncTransform;
    void SyncTransform(U.Transform t)
    {
        if(transformDraws.TryGetValue(t,out var attached))
        {
            var transform=RenderInterpolation.DrawnTransform(t);
            foreach(var draw in attached) { if (draw.Batch != null) PropBatcher.Leave(draw); RS.InstanceSetTransform(draw.Instance,transform); if (draw.Quiet) draw.RefreshCull(); }
        }
    }
    // The loaded active lights, as FindObjectsOfType<Light> returns them
    // (same candidates, filter and order). The array is reused while the set
    // is unchanged, so a frame allocates only when lights come or go.
    readonly List<U.Light> lightScratch = new();
    U.Light[] frameLights = Array.Empty<U.Light>();
    U.Light[] FrameLights()
    {
        lightScratch.Clear();
        U.SceneManagement.SceneManager.FindLoadedObjects(typeof(U.Light), lightScratch);
        bool same = lightScratch.Count == frameLights.Length;
        for (int i = 0; same && i < frameLights.Length; i++) same = ReferenceEquals(lightScratch[i], frameLights[i]);
        if (!same) frameLights = lightScratch.Count == 0 ? Array.Empty<U.Light>() : lightScratch.ToArray();
        lightScratch.Clear();
        return frameLights;
    }
    // The gameplay camera (GameManager's own Camera), for the opt-in collision view.
    static U.Camera GameCamera()
    {
        var game = SingletonMonoBehaviour<GlobalWork>.Instance?.manGame;
        return game ? game.GetComponent<U.Camera>() : U.Camera.main;
    }
    // Cached so the per-frame shadow publish allocates no delegates.
    Func<int, uint> shadowLayer; Func<U.Renderer, Rid> shadowInstance;
    Rid DrawInstance(U.Renderer renderer) => draws.TryGetValue(renderer, out var draw) ? draw.Instance : default;
    ParticleBridge RegisterParticle(U.ParticleSystem particle)
    {
        if (!particles.TryGetValue(particle, out var bridge)) particles.Add(particle, bridge = new ParticleBridge(particle, scenario));
        return bridge;
    }

    public static void PrepareGameOverRain(U.GameObject root)
    {
        if (U.RenderHost.Current is not NativeRenderHost host || !root || root.activeSelf) return;
        host.ClearRainWarmup();
        host.rainRoot = root;
        foreach (var collider in root.GetComponentsInChildren<U.Collider>(true))
            if (collider.enabled && ParticleBridge.ActiveUnder(root, collider.gameObject))
                host.rainColliders.Add(collider);
        Action<Mesh> warmTrail = DisplayServer.GetName() == "headless" ? null : host.WarmRainTrail;
        host.rainWarmup = ParticleBridge.PrepareRain(root, host.RegisterParticle, warmTrail, host.pipelineWarm).GetEnumerator();
    }

    internal static void QueueEffectPipelines(ParticleManager manager)
    {
        if (U.RenderHost.Current is NativeRenderHost host) host.pipelineWarm?.QueueEffects(manager);
    }

    internal static void QueueEffectPipeline(U.Renderer renderer)
    {
        if (U.RenderHost.Current is NativeRenderHost host) host.pipelineWarm?.QueueEffect(renderer);
    }

    void WarmRainTrail(Mesh mesh)
    {
        // Request a draw of the zero-filled trail buffer in a private world.
        // Its material and vertex format match the real draw, so Godot can
        // fill the graphics pipeline cache before any rain is visible.
        if (rainWarmViewport == null)
        {
            rainWarmViewport = new SubViewport
            {
                Size = new Vector2I(16, 16),
                OwnWorld3D = true,
                TransparentBg = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            };
            host.AddChild(rainWarmViewport);
            rainWarmViewport.AddChild(new Camera3D { Position = new Vector3(0, 0, 3), Current = true });
            rainWarmDraw = new MeshInstance3D { CustomAabb = new Aabb(-Vector3.One, Vector3.One * 2) };
            rainWarmViewport.AddChild(rainWarmDraw);
        }
        rainWarmDraw.Mesh = mesh;
        rainWarmViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    public static void FinishGameOverRain()
    {
        if (U.RenderHost.Current is NativeRenderHost host) host.WarmRain(finish: true);
    }

    void WarmRain(bool finish = false)
    {
        if (rainWarmup == null) return;
        if (!rainRoot)
        {
            ClearRainWarmup();
            return;
        }
        // The rain prefab contains its own splash surface. Expose it only to
        // the queries made by this slice, without enabling the hidden branch.
        long end = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 500;
        bool completed = false;
        foreach (var collider in rainColliders) U.Physics.active.Add(collider);
        try
        {
            while (finish || System.Diagnostics.Stopwatch.GetTimestamp() < end)
            {
                if (rainWarmup.MoveNext())
                {
                    if (!finish && rainWarmup.Current != 0) break;
                    continue;
                }
                completed = true;
                break;
            }
        }
        finally
        {
            foreach (var collider in rainColliders) U.Physics.active.Remove(collider);
        }
        if (completed) ClearRainWarmup();
    }

    void ClearRainWarmup()
    {
        rainWarmup?.Dispose();
        rainWarmup = null;
        rainRoot = null;
        rainColliders.Clear();
        rainWarmViewport?.QueueFree();
        rainWarmViewport = null;
        rainWarmDraw = null;
    }

    internal static IEnumerable<int> StageMeshes(List<U.GameObject> roots, List<U.Renderer> owned)
    {
        if (U.RenderHost.Current is not NativeRenderHost host) yield break;
        var branches = new Stack<U.GameObject>(roots);
        while (branches.TryPop(out var go))
        {
            if (!go.activeSelf) continue;
            foreach (var component in go.components)
            {
                if (component is not (U.MeshRenderer or U.SkinnedMeshRenderer)) continue;
                var renderer = (U.Renderer)component;
                if (!renderer.enabled) continue;
                var draw = new RendererBridge(renderer, host.scenario, staged: true);
                host.stagedDraws.Add(renderer, draw);
                owned.Add(renderer);
                draw.PrepareSurfaces();
                yield return 0;
            }
            foreach (var child in go.transform.children) branches.Push(child.gameObject);
            yield return 0;
        }
    }

    internal static void DiscardStagedMeshes(List<U.Renderer> owned)
    {
        if (U.RenderHost.Current is NativeRenderHost host)
            foreach (var renderer in owned)
                if (host.stagedDraws.Remove(renderer, out var draw)) draw.Dispose(host.retiredDraws);
        owned.Clear();
    }

    public void ComponentEnabled(U.Component c)
    {
        if(c is U.SpriteRenderer sprite && !sprites.ContainsKey(sprite))sprites[sprite]=new SpriteBridge(sprite,scenario);
        if(c is U.LineRenderer line && !lines.ContainsKey(line)) lines[line]=new LineBridge(line,scenario);
        if(c is U.TrailRenderer trail && !trails.ContainsKey(trail)) trails[trail]=new TrailBridge(trail,scenario);
        if(c is U.ParticleSystem particle)RegisterParticle(particle);
        if (c is U.Renderer existing && draws.TryGetValue(existing, out var woken))
        {
            woken.Wake();
            return;
        }
        if (c is U.MeshRenderer or U.SkinnedMeshRenderer && c is U.Renderer renderer)
        {
            if (TakePreparedDraw(renderer, out var bridge)) bridge.Bind();
            else bridge = new RendererBridge(renderer, scenario);
            draws[renderer]=bridge;drawsVersion++;schedule.Add(bridge);
            if(!transformDraws.TryGetValue(renderer.transform,out var attached)) transformDraws[renderer.transform]=attached=new();
            attached.Add(bridge);
        }
    }

    public void ComponentDisabled(U.Component c)
    {
        if(c is U.SpriteRenderer sprite && sprites.TryGetValue(sprite,out var spriteBridge))spriteBridge.Hide();
        if(c is U.SpriteRenderer litSprite && litSprites.TryGetValue(litSprite,out var litBridge))litBridge.Hide();
        if(c is U.LineRenderer line && lines.TryGetValue(line,out var bridge)) bridge.Hide();
        if(c is U.TrailRenderer trail && trails.TryGetValue(trail,out var trailBridge)) trailBridge.Hide();
        if (c is U.Renderer r && draws.TryGetValue(r, out var d))
        {
            d.Hide();
            QueueHiddenIntroDraw(d);
        }
    }
    public void ComponentDestroyed(U.Component c)
    {
        if(c is U.SpriteRenderer sprite && sprites.Remove(sprite,out var spriteBridge))spriteBridge.Dispose();
        if(c is U.SpriteRenderer litSprite && litSprites.Remove(litSprite,out var litBridge))litBridge.Dispose();
        if(c is U.Canvas destroyedCanvas)
        {
            foreach(var existing in views.Values)
            {
                if(existing.Canvases.Remove(destroyedCanvas,out var plane))plane.Dispose();
                if(existing.RightCanvases.Remove(destroyedCanvas,out var rightPlane))rightPlane.Dispose();
            }
            if(worldCanvases.Remove(destroyedCanvas,out var worldPlane))worldPlane.Dispose();
        }
        if(c is U.LineRenderer line && lines.Remove(line,out var bridge)) bridge.Dispose();
        if(c is U.TrailRenderer trail && trails.Remove(trail,out var trailBridge)) trailBridge.Dispose();
        if(c is U.ParticleSystem particle && particles.Remove(particle,out var emitter)) emitter.Dispose();
        if (c is U.Camera camera)
        {
            cameraCallbacks.Remove(camera);
            NoteOrphanedTarget(camera);
            if (views.Remove(camera,out var view))
            {
                DetachBlitTargets(view);
                if (RenderPipelineWarm.Enabled && U.SceneManagement.SceneManager.IsUnloading)
                {
                    // Stop drawing immediately. Godot can release the hidden
                    // viewport's buffers after the incoming views have drawn.
                    HideView(view);
                    foreach (var plane in view.Canvases.Values) plane.Hide();
                    foreach (var plane in view.RightCanvases.Values) plane.Hide();
                    viewHandoffFrame = Engine.GetProcessFrames();
                    retiredViews.Enqueue(view);
                }
                else view.Dispose();
            }
        }
        if (c is not U.Renderer r) return;
        if (TakePreparedDraw(r, out var staged))
            staged.Dispose(U.SceneManagement.SceneManager.IsUnloading ? retiredDraws : null);
        if (draws.Remove(r, out var d))
        {
            drawsVersion++;
            if(transformDraws.TryGetValue(r.transform,out var attached))
            { attached.Remove(d);if(attached.Count==0) transformDraws.Remove(r.transform); }
            d.Dispose(U.SceneManagement.SceneManager.IsUnloading ? retiredDraws : null);
        }
    }
    bool TakePreparedDraw(U.Renderer renderer, out RendererBridge draw) =>
        stagedDraws.Remove(renderer, out draw) ||
        dormantIntroDraws.Count != 0 && dormantIntroDraws.Remove(renderer, out draw);

    static readonly Comparison<U.Camera> CameraDepth = (a,b) => a.depth.CompareTo(b.depth);
    static void TraceParticle(string phase, U.ParticleSystem system, ParticleBridge bridge, long start)
    {
        double ms = (U.FrameProfile.Now - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms >= 0.5)
            GD.Print($"[particle-spike] frame={Engine.GetProcessFrames()} {phase}={ms:F3}ms object={system.name} particles={system.particleCount} trails={bridge.TrailSegments}");
    }

    public void Flush()
    {
        bool profile = U.FrameProfile.Enabled;
        long mark = profile ? U.FrameProfile.Now : 0;
        void Lap(string name) { if (profile) { U.FrameProfile.Section(name, mark); mark = U.FrameProfile.Now; } }
        var cameras = frameCameras;
        U.Camera.CopyActiveCameras(cameras);
        RenderFrameQueries.StableSort(cameras,CameraDepth);
        targetFrame.Begin();
        hud.Route(cameras, StereoTarget());
        if (!hudScenario.IsValid) hudScenario = hud.World.Scenario;
        if (SizeCull.Enabled) SizeCull.UpdateExempt(cameras, StereoTarget());
        if (traceCameraLayers && Engine.GetProcessFrames() % 600 == 0)
            foreach (var cam in cameras)
            {
                var names = new System.Collections.Generic.List<string>();
                for (int i = 0; i < 32; i++) if ((cam.cullingMask & (1 << i)) != 0) names.Add(U.LayerMask.LayerToName(i) is { Length: > 0 } n ? n : i.ToString());
                GD.Print($"[camera-layers] {cam.name} depth={cam.depth} rt={cam.targetTexture?.name} ortho={cam.orthographic} active={cam.isActiveAndEnabled} layers={string.Join(",", names)}");
            }
        submittedCallbacks.Clear();
        submittedTargets.Clear();
        retainedColorTargets.Clear();
        foreach (var camera in cameras)
        {
            // An earlier camera's callback may have destroyed this snapshot
            // member. Do not resurrect it in the retained callback cache.
            if (!camera) continue;
            if (!cameraCallbacks.TryGetValue(camera,out var callbacks))
                cameraCallbacks[camera] = callbacks = new CameraCallbacks(camera);
            else callbacks.Capture();
            callbacks.BeforeRender();
            if (camera && camera.isActiveAndEnabled) submittedCallbacks.Add(callbacks);
        }
        // Another camera's pre callback may have retargeted this camera.
        foreach (var callbacks in submittedCallbacks) callbacks.SelectTarget();
        Lap("flush.cameraCallbacks");
        NativeCanvas.PrepareRoots(ScreenWidth,ScreenHeight);
        Lap("flush.plan.canvasRoots");
        RenderFrameQueries.CanvasPasses(frameCanvasPasses);
        layerPlan.Build(cameras,frameCanvasPasses);
        Lap("flush.plan.layers");
        PinHoleBridge.Publish(draws.Keys,drawsVersion,layerOf ??= Layer);
        Lap("flush.plan.pinhole");
        MaterialBridge.BeginFrame();
        Lap("flush.plan");
        var lights=FrameLights();
        Lap("flush.findLights");
        schedule.Flush(draws, layerOf ??= Layer, lights, routeOf ??= Route, hud.Version);
        Lap("flush.meshDraws");
        StaticStageReport.Tick(draws);
        SeeThrough.Update(draws);
        ViewMerge.BeginFrame();
        foreach (var pair in lines) { ViewMerge.Occupy(pair.Key.gameObject); pair.Value.UseScenario(Route(pair.Key.gameObject.layer)); pair.Value.Flush(Layer(pair.Key.gameObject.layer)); }
        if (CollisionDebugView.Visible) CollisionDebugView.Flush(scenario, layerPlan.Camera(GameCamera()));
        foreach (var pair in sprites)
        {
            ViewMerge.Occupy(pair.Key.gameObject);
            if (LitSpriteBridge.Applies(pair.Key))
            {
                pair.Value.Hide();
                if (!litSprites.TryGetValue(pair.Key, out var lit)) litSprites[pair.Key] = lit = new LitSpriteBridge(pair.Key, scenario);
                lit.UseScenario(Route(pair.Key.gameObject.layer));
                lit.Flush(Layer(pair.Key.gameObject.layer), lights);
            }
            else
            {
                if (litSprites.Remove(pair.Key, out var unlit)) unlit.Dispose();
                pair.Value.UseScenario(Route(pair.Key.gameObject.layer));
                pair.Value.Flush(Layer(pair.Key.gameObject.layer));
            }
        }
        foreach (var plane in worldCanvases.Values) plane.BeginFrame();
        foreach (var pass in frameCanvasPasses)
        {
            if (pass.rootCanvas.renderMode != U.RenderMode.WorldSpace) continue;
            ViewMerge.Occupy(pass.gameObject);
            if (!worldCanvases.TryGetValue(pass, out var worldPlane)) worldCanvases[pass] = worldPlane = new WorldCanvasPlane(host, pass, scenario);
            worldPlane.UseScenario(Route(pass.gameObject.layer));
            worldPlane.Refresh(Layer(pass.gameObject.layer), PixelsPerUnit(pass, cameras));
        }
        foreach (var plane in worldCanvases.Values) plane.EndFrame();
        // Parent prewarm also fills collision children. Finish every preparation
        // before publishing any child, regardless of serialized component order.
        Lap("flush.linesTrailsSprites");
        // Pay for outgoing resources before starting optional prewarm work.
        // The playback path still completes preparation if rain is shown early.
        if (retiredDraws.IsEmpty) WarmRain();
        Lap("flush.rainWarm");
        foreach (var pair in particles)
        {
            ViewMerge.Occupy(pair.Key.gameObject);
            long start = traceParticleSpikes ? U.FrameProfile.Now : 0;
            pair.Value.PreparePlayback();
            if (traceParticleSpikes) TraceParticle("prepare", pair.Key, pair.Value, start);
        }
        Lap("flush.particlePreparation");
        foreach (var pair in particles)
        {
            pair.Value.UseScenario(Route(pair.Key.gameObject.layer));
            var measure=DebugParticleMeasurement;
            if(measure==null && !traceParticleSpikes)pair.Value.Flush(Layer(pair.Key.gameObject.layer));
            else
            {
                long start=System.Diagnostics.Stopwatch.GetTimestamp();pair.Value.Flush(Layer(pair.Key.gameObject.layer));
                measure?.Invoke(pair.Key.name,(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000.0/System.Diagnostics.Stopwatch.Frequency,pair.Key.particleCount,pair.Value.TrailSegments);
                if (traceParticleSpikes) TraceParticle("flush", pair.Key, pair.Value, start);
            }
            if (pair.Key.stopNotificationPending) stoppedParticles.Add(pair.Key);
        }
        Lap("flush.particles");
        RenderInterpolation.Present(transformDraws);
        // A streak starts at its owner as this frame draws it.
        foreach (var pair in trails) { ViewMerge.Occupy(pair.Key.gameObject); pair.Value.UseScenario(Route(pair.Key.gameObject.layer)); pair.Value.Flush(Layer(pair.Key.gameObject.layer)); }
        Lap("flush.interpolation");
        U.TransformSync.Flush(syncTransform ??= SyncTransform);
        Lap("flush.transformSync");
        PropBatcher.AllDraws ??= () => draws.Values;
        PropBatcher.Update(routeOf ??= Route);
        if (DrawSchedule.Verify) schedule.VerifySkipped(draws, lights);
        if (HudWorld.Verify)
            foreach (var pair in draws)
                if (!pair.Value.Disposed && pair.Value.Scenario != Route(pair.Key.gameObject.layer))
                    GD.Print($"[hud-world] MISSED {pair.Key.name} layer {pair.Key.gameObject.layer} frame {Engine.GetProcessFrames()}");
        // The pinhole plane follows the katamari's drawn (interpolated) pose
        // (after Present and the TransformSync flush above).
        PinHoleBridge.FollowDrawn();
        RenderInterpolation.DebugPresented?.Invoke();
        GroundShadow.Publish(shadowLayer ??= Layer, shadowInstance ??= DrawInstance);
        PrinceLead.Publish();
        Lap("flush.shadows");
        foreach (var pair in views)
        {
            // RenderTrim: views the loop below does not submit are hidden after it,
            // so a view drawn every frame is not hidden and shown again each frame.
            pair.Value.Submitted = false; pair.Value.BlankOutput(false);
            if (!RenderTrim.Enabled) HideView(pair.Value);
            foreach(var plane in pair.Value.Canvases.Values)plane.BeginFrame();
            foreach(var plane in pair.Value.RightCanvases.Values)plane.BeginFrame();
        }
        Lap("flush.cam.hide");
        UpdateViewScale();
        int order = 0;
        long sub = 0;
        screenLayers.Clear();
        // ViewMerge: a camera whose layers hold nothing but its own canvas plane
        // shows the canvas image directly. Not with the collision view drawn, nor (except where the
        // canvas image is exactly the camera's) while a feedback effect reads the on-screen cameras' images.
        uint occupied = 0; bool mergeFrame = ViewMerge.Enabled && RenderTrim.Enabled && !CollisionDebugView.Visible && ViewMerge.Ready && !ViewMerge.Paused && !(ViewMerge.Exact && StereoEyes.Enabled);
        if (mergeFrame)
        {
            occupied = ViewMerge.OccupiedLayers();
            if (!ViewMerge.Exact) foreach (var c in cameras)
                if (c && c.isActiveAndEnabled && views.TryGetValue(c, out var existing) && (existing.Effects.KeepsHistory || existing.Effects.MayUse(c) && CameraEffects.FeedbackOn(c))) { mergeFrame = false; break; }
        }
        var covering = CoveringCamera();
        foreach (var c in cameras)
        {
            if (!c || !c.isActiveAndEnabled) continue;
            // Unity draws nothing for a zero-area viewport rect (VS split-screen
            // collapses the loser's camera to width 0); a 1px clamp would leak a column.
            if (c.rect.width <= 0f || c.rect.height <= 0f) continue;
            // The immersive view draws the level itself; the game camera's render
            // and the opaque camera that shows it on screen would be hidden.
            // HUD cameras (depth-only, on screen) keep rendering for its visor.
            if (StereoEyes.Immersive)
            {
                bool world = c.targetTexture != null && c.targetTexture == StereoTarget();
                if (world || c.targetTexture == null && c.clearFlags is U.CameraClearFlags.Color or U.CameraClearFlags.Skybox)
                {
                    // The immersive view still reads the game camera's pose and layers.
                    if (world && views.TryGetValue(c, out var hidden))
                    {
                        hidden.Camera.GlobalTransform = CameraTransform(c.transform); hidden.LastTransform = null;
                        hidden.Camera.CullMask = layerPlan.Camera(c); hidden.LastCull = hidden.Camera.CullMask;
                        StereoEyes.Remember(hidden.Camera);
                    }
                    continue;
                }
            }
            if (!views.TryGetValue(c, out var view)) view = CreateView(c);
            // Linear output only where it composites onto the HDR window; render
            // textures stay display-encoded for the materials that sample them.
            view.Submitted = true; view.HiddenFrames = 0;
            bool linearOutput = compatibility || host.GameViewport.UseHdr2D && c.targetTexture == null;
            // REROLL draws the game camera into GameMainTexture with 2-8x MSAA from its
            // anti-aliasing setting (QualitySetting, default 4x); screen cameras use
            // QualitySettings.antiAliasing. Cameras that disallow MSAA stay single-sample.
            var msaa = CameraMsaa(c);
            // size: the logical rectangle REROLL sees; pixels: what the viewport renders.
            var size = CameraSize(c);
            var pixels = ViewPixels(c, size);
            bool hdrChanged = RenderTrim.Enabled ? view.LastHdr != linearOutput : view.Viewport.UseHdr2D != linearOutput;
            bool msaaChanged = RenderTrim.Enabled ? view.LastMsaa != msaa : view.Viewport.Msaa3D != msaa;
            bool sizeChanged = view.LastSize != pixels;
            long formatMark = profile && (hdrChanged || msaaChanged || sizeChanged) ? U.FrameProfile.Now : 0;
            // Godot rebuilds the 3D attachments on each format or size change.
            // When the size changes with a format, configure at its minimum
            // viewport size first so the intermediate format allocates tiny
            // attachments; only the final size allocates in full.
            bool staged = stageCameraResize && view.LastSize.X > 0 && sizeChanged && (hdrChanged || msaaChanged);
            if (staged && !view.Shrunk) view.Viewport.Size = new Vector2I(2, 2);
            if (hdrChanged) { view.Viewport.UseHdr2D = linearOutput; view.LastHdr = linearOutput; }
            if (msaaChanged)
            {
                view.Viewport.Msaa3D = msaa; view.LastMsaa = msaa;
                if (System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--trace-scenes") >= 0) GD.Print($"[camera-viewport] name={c.name} msaa={msaa} rt={c.targetTexture?.name}");
            }
            if (sizeChanged || staged) { if (!view.Shrunk) view.Viewport.Size = pixels; view.LastSize = pixels; }
            if (formatMark != 0)
            {
                U.FrameProfile.Section(staged ? "flush.cam.formatStaged" : "flush.cam.format", formatMark);
                if (traceViewportFormats)
                    GD.Print($"[camera-format] frame={Engine.GetProcessFrames()} name={c.name} hdr={hdrChanged} msaa={msaaChanged}({msaa}) size={sizeChanged}({pixels.X}x{pixels.Y}) staged={staged} ms={(U.FrameProfile.Now - formatMark) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.00}");
            }
            levelWorld ??= host.GameViewport.FindWorld3D();
            bool hudCamera = hud.Owns(c, StereoTarget());
            var cameraWorld = hudCamera ? hud.World : levelWorld;
            if (view.World != cameraWorld) { view.Viewport.World3D = cameraWorld; view.World = cameraWorld; }
            var cameraScenario = hudCamera ? hudScenario : scenario;
            uint canvasMask=0;
            int planes=0; CameraCanvasPlane directPlane=null;
            if (profile) sub = U.FrameProfile.Now;
            foreach(var pass in frameCanvasPasses)
            {
                var root=pass.rootCanvas;
                if(root.renderMode!=U.RenderMode.ScreenSpaceCamera || root.worldCamera!=c)continue;
                canvasMask=layerPlan.Camera(c);
                if(!view.Canvases.TryGetValue(pass,out var plane))
                    view.Canvases[pass]=plane=new CameraCanvasPlane(host,pass,c,scenario);
                plane.UseScenario(cameraScenario);
                plane.RenderBefore(view.Viewport);
                plane.Refresh(c,size,pixels,canvasMask);
                planes++; directPlane=plane;
            }
            if (profile) U.FrameProfile.Section("flush.cam.canvas", sub);
            // Godot has no depth of field in transparent viewports; the game
            // camera's world image is opaque while it applies (DepthOfField).
            bool depthOfField = view.DepthOfField.Update(c, view.Camera, view.Viewport, pixels.Y);
            bool transparent = !depthOfField && CameraTransparency(c);
            if (view.LastTransparent != transparent) { view.Viewport.TransparentBg = transparent; view.LastTransparent = transparent; }
            view.Camera.Environment ??= CameraEnvironment();
            // Depth-only and Nothing cameras never paint their background colour in Unity.
            // Their transparent layer composites premultiplied, so a leftover RGB under zero
            // alpha (the result screen's camera: Unity's default blue) would wash the screen.
            var background = transparent && c.clearFlags is U.CameraClearFlags.Depth or U.CameraClearFlags.Nothing
                ? new Color(0, 0, 0, 0) : MeshBridge.Color(c.backgroundColor);
            if (view.LastBackground != background) { view.Camera.Environment.BackgroundColor = background; view.LastBackground = background; }
            // Over a transparent or black clear only (ViewMerge's lookup).
            bool clearMerges = transparent || background.R == 0 && background.G == 0 && background.B == 0;
            // The lookup is measured without multisampling; an exact copy has no edge that it would smooth. The 3D pass clips a
            // plane outside the camera's depth range; direct would show it.
            float planeDistance = planes == 1 ? directPlane.Distance : 0;
            bool plain = mergeFrame && !view.ImageRead && !depthOfField && view.Occlusion == null && !AmbientOcclusion.Wanted(c)
                && ((uint)c.cullingMask & occupied) == 0 && !CameraEffects.FeedbackOn(c) && !(view.Effects.MayUse(c) && CameraEffects.Processes(c)) && !(StereoEyes.Enabled && c.targetTexture != null && c.targetTexture == StereoTarget());
            bool direct = plain && (linearOutput || !ViewMerge.Exact) && planes == 1 && clearMerges && (ViewMerge.Exact || msaa == Viewport.Msaa.Disabled)
                && planeDistance > Math.Max(0.001f, c.nearClipPlane) && planeDistance < c.farClipPlane;
            // A camera with nothing to draw is one colour all over, at any size.
            bool empty = plain && planes == 0;
            if (profile && planes > 0 && !direct && Engine.GetProcessFrames() % 600 == 0)
                GD.Print($"[view-merge] {c.name} kept in 3D: frame={mergeFrame} planes={planes} clear={clearMerges} dof={depthOfField} ao={view.Occlusion != null || AmbientOcclusion.Wanted(c)} layers={(uint)c.cullingMask & occupied:X} msaa={msaa} feedback={CameraEffects.FeedbackOn(c)} effect={view.Effects.MayUse(c) && CameraEffects.Processes(c)} copied={view.ImageRead} plane={planeDistance} of {c.nearClipPlane}-{c.farClipPlane} hdr={linearOutput} scene={c.gameObject.scene.name}");
            if (direct != view.Direct)
            {
                view.Direct = direct;
                if (profile) GD.Print($"[view-merge] {c.name} {(direct ? "shown directly" : "rendered in 3D")} from frame {Engine.GetProcessFrames()}");
            }
            // Forward+ gives each 3D viewport's colour, depth and light lists their own screen-sized
            // buffers. A view that needed its 3D pass again gives them up only after ten seconds without it.
            if (!direct && !empty)
            {
                view.DirectFrames = 0;
                if (view.Shrunk) { view.Viewport.Size = pixels; view.Shrunk = false; view.Regrown = !view.Warm; }
                view.Warm = false;
            }
            else if (ViewMerge.Exact && !ViewMerge.Verify && !view.Shrunk && ++view.DirectFrames > (view.Regrown && !ViewMerge.Toggles ? 600 : 2))
            {
                view.Viewport.Size = new Vector2I(2, 2); view.Shrunk = true;
            }
            // A direct view's 3D pass is not rendered (`--verify-view-merge` keeps it, to compare).
            view.Viewport.RenderTargetUpdateMode = direct && !ViewMerge.Verify ? SubViewport.UpdateMode.Disabled : SubViewport.UpdateMode.Always;
            if (direct)
            {
                ViewMerge.Merged++;
                view.DirectMaterial ??= ViewMerge.NewMaterial();
                if (view.LastOpaque != !transparent) { ViewMerge.SetOpaque(view.DirectMaterial, !transparent); view.LastOpaque = !transparent; }
            }
            var shown = direct ? directPlane.Image : view.Image;
            if (!ReferenceEquals(view.ShownTexture, shown)) { view.Output.Texture = shown; view.ShownTexture = shown; }
            if (view.Occlusion != null || AmbientOcclusion.Wanted(c)) (view.Occlusion ??= new AmbientOcclusion(scenario)).UseScenario(cameraScenario);
            if (view.Occlusion != null) view.Occlusion.Update(c, layerPlan.Camera(c), CameraTransform(c.transform));
            // A camera's view is rigid: inherited scale affects mesh transforms,
            // not its optical basis (zero-scale animation parents are valid).
            var cameraPose = CameraTransform(c.transform);
            if (!RenderTrim.Enabled || view.LastTransform != cameraPose) { view.Camera.GlobalTransform = cameraPose; view.LastTransform = cameraPose; }
            uint cull = layerPlan.Camera(c)|canvasMask;
            if (view.LastCull != cull) { view.Camera.CullMask = cull; view.LastCull = cull; }
            float near = Math.Max(0.001f, c.nearClipPlane), far = c.farClipPlane, fov = c.fieldOfView;
            if (view.LastNear != near) { view.Camera.Near = near; view.LastNear = near; }
            if (view.LastFar != far) { view.Camera.Far = far; view.LastFar = far; }
            var projection = c.orthographic ? Camera3D.ProjectionType.Orthogonal : Camera3D.ProjectionType.Perspective;
            if (!RenderTrim.Enabled || view.LastProjection != projection) { view.Camera.Projection = projection; view.LastProjection = projection; }
            if (view.LastFov != fov) { view.Camera.Fov = fov; view.LastFov = fov; }
            // Wide screens: some views keep the 16:9 horizontal view and gain height (Vert+) instead of losing their sides.
            if (Platform.AspectSettings.WidePreview && projection == Camera3D.ProjectionType.Perspective)
            {
                bool vertPlus = WideScreen.KeepsWidth(c);
                var keep = vertPlus ? Camera3D.KeepAspectEnum.Width : Camera3D.KeepAspectEnum.Height;
                if (view.Camera.KeepAspect != keep) view.Camera.KeepAspect = keep;
                float wanted = vertPlus ? 2 * MathF.Atan(MathF.Tan(fov * .5f * MathF.PI / 180) * 16 / 9) * 180 / MathF.PI : fov;
                if (view.Camera.Fov != wanted) view.Camera.Fov = wanted;
            }
            float orthoSize = c.orthographicSize * 2;
            if (!RenderTrim.Enabled || view.LastOrthoSize != orthoSize) { view.Camera.Size = orthoSize; view.LastOrthoSize = orthoSize; }
            ApplyPlanetShift(c, view.Camera, projection, orthoSize);
            if (!RenderTrim.Enabled) view.Output.Visible = c.targetTexture == null;
            var outputPosition = CameraCorner(c, ScreenHeight);
            if ((!RenderTrim.Enabled || c.targetTexture == null) && view.LastPosition != outputPosition) { view.Output.Position = outputPosition; view.LastPosition = outputPosition; }
            if (view.LastOutputSize != (Vector2)size) { view.Output.Size = size; view.LastOutputSize = size; }
            var filter = c.targetTexture == null ? viewFilter : CanvasItem.TextureFilterEnum.ParentNode;
            if (view.LastFilter != filter) { view.Output.TextureFilter = filter; view.LastFilter = filter; }
            int z = order++;
            if (view.LastZ != z) { view.Output.ZIndex = z; view.LastZ = z; }
            bool priorTarget = false;
            if (c.targetTexture != null)
            {
                CreateRenderTexture(c.targetTexture, view);
                var target = targets[c.targetTexture];
                // Godot renders child viewports before their parent. A sibling
                // source can render after this compositor, sampling an empty
                // texture whenever resizing reallocates its render buffer (VS
                // capture). Express the dependency independently of creation order.
                if (view.Viewport.GetParent() != target) view.Viewport.Reparent(target);
                priorTarget = !submittedTargets.Add(c.targetTexture);
                if (c.clearFlags == U.CameraClearFlags.Nothing) retainedColorTargets.Add(c.targetTexture);
                c.targetTexture.godotTexture = target.GetTexture();
                // Retain the rendered image when its last camera stops submitting.
                target.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                if (blits.TryGetValue(c.targetTexture, out var previousBlit)) previousBlit.Visible = false;
                // Unity's colour clear replaces the destination, including alpha.
                // A transparent camera image alone would alpha-blend over earlier
                // cameras sharing this RT (the pause comparison then leaks their
                // moving pixels). Clear its rectangle before drawing the image;
                // depth-only cameras retain the earlier colour as usual.
                if (c.clearFlags is U.CameraClearFlags.Color or U.CameraClearFlags.Skybox)
                {
                    if (view.TargetClear == null)
                    {
                        view.TargetClear = new ColorRect { Material = targetClearMaterial, MouseFilter = Control.MouseFilterEnum.Ignore };
                        target.AddChild(view.TargetClear);
                    }
                    else if (view.TargetClear.GetParent() != target) { view.TargetClear.Reparent(target); view.LastClearPosition = null; }
                    view.ShowClear(true);
                    var clearPosition = CameraCorner(c, target.Size.Y);
                    if (!RenderTrim.Enabled || view.LastClearZ != z) { view.TargetClear.ZIndex = z; view.LastClearZ = z; }
                    if (!RenderTrim.Enabled || view.LastClearPosition != clearPosition) { view.TargetClear.Position = clearPosition; view.LastClearPosition = clearPosition; }
                    if (!RenderTrim.Enabled || view.LastClearSize != size) { view.TargetClear.Size = size; view.LastClearSize = size; }
                }
                else if (RenderTrim.Enabled) view.ShowClear(false);
                if (view.Output.GetParent() != target) { view.Output.Reparent(target); view.LastPosition = new(float.NaN, float.NaN); }
                targetFrame.Add(c.targetTexture, target, c, view.Viewport, view.RightViewport, view.Effects.KeepsHistory);
                // Retargeting can leave the retained output before its clear in
                // sibling order. Both share a Z index, so keep the clear first.
                if (view.TargetClear != null && view.ClearShown && view.TargetClear.GetIndex() > view.Output.GetIndex())
                    target.MoveChild(view.TargetClear, view.Output.GetIndex());
                view.ShowOutput(true);
                var targetPosition = CameraCorner(c, target.Size.Y);
                if (!RenderTrim.Enabled || view.LastPosition != targetPosition) { view.Output.Position = targetPosition; view.LastPosition = targetPosition; }
            }
            else
            {
                view.DiscardPreparedTarget();
                if (RenderTrim.Enabled) { view.ShowOutput(true); view.ShowClear(false); }
                if (view.Viewport.GetParent() != host.RenderRoot) view.Viewport.Reparent(host.RenderRoot);
                if (view.Output.GetParent() != host.RenderRoot) { view.Output.Reparent(host.RenderRoot); view.LastPosition = new(float.NaN, float.NaN); }
            }
            // A camera that keeps the colour buffer sees the earlier cameras'
            // pixels as its image-effect source (FeedbackEffect on the HUD camera).
            bool onScreen = c.targetTexture == null;
            if (onScreen && !(RenderTrim.Enabled ? transparent : view.Viewport.TransparentBg)) screenLayers.Clear();
            bool transparentOutput = RenderTrim.Enabled ? transparent : view.Viewport.TransparentBg;
            if (profile) sub = U.FrameProfile.Now;
            if (view.Direct && !view.Effects.MayUse(c))
            {
                view.Effects.HideTargetCopy();
                view.SetOutputMaterial(view.DirectMaterial);
            }
            else if (view.Direct)
            {
                // An image-effect component that applies nothing this frame (merging
                // requires no feedback, vignette or grading): Update only retires its state.
                if (ReferenceEquals(view.Output.Material, view.DirectMaterial) || ReferenceEquals(view.Output.Material, premultipliedOutput)) view.Output.Material = null;
                view.Effects.Update(c,view.Output,view.Output.GetViewport().UseHdr2D);
                if (view.Output.Material == null) view.Output.Material = view.DirectMaterial;
                view.LastMaterial = view.Output.Material; view.MaterialKnown = true;
            }
            else if (RenderTrim.Enabled && !view.Effects.MayUse(c))
            {
                // No image effect on this camera: only the premultiplied
                // composite, set when it changes.
                view.Effects.HideTargetCopy();
                view.SetOutputMaterial(transparentOutput ? premultipliedOutput : null);
            }
            else
            {
                if (ReferenceEquals(view.Output.Material, premultipliedOutput) || view.DirectMaterial != null && ReferenceEquals(view.Output.Material, view.DirectMaterial)) view.Output.Material = null;
                view.Effects.Update(c,view.Output,view.Output.GetViewport().UseHdr2D,onScreen && transparentOutput ? screenLayers : null,
                    layeredTarget:!onScreen && transparentOutput,
                    retainsTarget:priorTarget && transparentOutput && (c.clearFlags is U.CameraClearFlags.Depth or U.CameraClearFlags.Nothing) && !StereoEyes.Enabled);
                if (view.Output.Material == null && transparentOutput) view.Output.Material = premultipliedOutput;
                view.MaterialKnown = false;
                if (RenderTrim.Enabled) { view.LastMaterial = view.Output.Material; view.MaterialKnown = true; }
            }
            if (profile) { U.FrameProfile.Section("flush.cam.effects", sub); sub = U.FrameProfile.Now; }
            UpdateStereo(c, view, size, pixels, canvasMask);
            if (profile) U.FrameProfile.Section("flush.cam.stereo", sub);
            // A transparent layer stays premultiplied in FeedbackPass's composite too.
            if (onScreen) screenLayers.Add(view.Direct ? (view.ShownTexture, view.DirectMaterial) : (view.Image, transparentOutput ? premultipliedOutput : null));
            if (ReferenceEquals(c, covering)) covering = null; // later cameras lie over it
            SkipCovered(c, view, covering);
        }
        foreach (var texture in submittedTargets)
        {
            // Preserve the shared destination's color history across frames.
            // Color and Skybox cameras still replace their rectangles.
            // The compositor is 2D; each camera still owns its own depth buffer.
            var mode = retainedColorTargets.Contains(texture) ? SubViewport.ClearMode.Never : SubViewport.ClearMode.Always;
            SetTargetClearMode(targets[texture], mode);
            if (rightTargets.TryGetValue(texture, out var right)) SetTargetClearMode(right, mode);
        }
        if (RenderTrim.Enabled) foreach (var view in views.Values) if (!view.Submitted)
        {
            HideView(view);
            // A camera switched off for ten seconds gives up its 3D pass's buffers too (34 MB at 1920x1080).
            if (ViewMerge.Exact && !ViewMerge.Verify && !view.Shrunk && !view.ImageRead && view.LastSize.X > 2 && ++view.HiddenFrames > 600)
            {
                view.Viewport.Size = new Vector2I(2, 2); view.Shrunk = true;
            }
        }
        Lap("flush.cameras");
        foreach(var view in views.Values)
        {
            foreach(var plane in view.Canvases.Values)plane.EndFrame();
            foreach(var plane in view.RightCanvases.Values)plane.EndFrame();
        }
        canvas.ZIndex = 100; canvas.Refresh(ScreenWidth, ScreenHeight,rootsPrepared:true);
        Lap("flush.overlayCanvas");
        MaterialBridge.EndFrame();
        // Stop callbacks can destroy/create emitters. Deliver after enumerating
        // and publishing resources so their mutations cannot invalidate a walk.
        foreach (var particle in stoppedParticles) if (particle) particle.DispatchCompletion();
        stoppedParticles.Clear();
        // Do not stack independent render warm-up submissions in the same
        // draw. Camera buffers and hidden draws can both trigger driver work.
        // Best-effort scene warm-up goes last: required loads wait on the others.
        bool preparedView = PrepareCameraPassFrame() || PrepareHomePlanetRenderFrame() || PrepareScenePipelinesFrame();
        pipelineWarm?.Frame(canSubmit: !preparedView);
        Lap("flush.pipelineWarm");
        if (!preparedView && rainWarmup == null && !MeshWarm.MountedThisFrame)
            PrepareHiddenIntroDraws();
        Lap("flush.warmProps");
        MeshWarm.Frame();
        Lap("flush.meshWarm");
        retiredDraws.Frame();
        if (retiredViews.Count != 0 && !preparedView && viewHandoffFrame != Engine.GetProcessFrames() &&
            !U.SceneManagement.SceneManager.HasPendingOperations && retiredViews.TryDequeue(out var retiredView))
            retiredView.Dispose();
    }

    void RecordViewHandoff(U.SceneManagement.Scene scene, U.SceneManagement.LoadSceneMode mode) =>
        viewHandoffFrame = Engine.GetProcessFrames();

    View CreateView(U.Camera c, bool hidden = false)
    {
        // Compatibility's 8/10-bit camera buffers round faint additive
        // fragments to zero before they can accumulate (the Earth
        // flight wake). Keep those contributions in a float target;
        // the camera output still uses the existing composition path.
        var vp = new SubViewport { Name = "Camera " + c.name, World3D = host.GameViewport.FindWorld3D(), TransparentBg = true,
            UseHdr2D = RS.GetCurrentRenderingMethod() == "gl_compatibility" };
        host.RenderRoot.AddChild(vp);
        var camera = new Camera3D(); vp.AddChild(camera); camera.Current = true;
        // The image is physical pixels drawn into the camera's logical rectangle.
        var output = new TextureRect { Texture = vp.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = !hidden };
        host.RenderRoot.AddChild(output);
        var view = new View { Viewport = vp, Camera = camera, Output = output, OutputShown = !hidden };
        views.Add(c, view);
        if (System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--trace-scenes") >= 0)
            GD.Print($"[camera-viewport] name={c.name} rect={c.rect} pixels={c.pixelWidth}x{c.pixelHeight} screen={ScreenWidth}x{ScreenHeight} rt={c.targetTexture?.name} aspect={Platform.AspectSettings.Override}");
        return view;
    }

    static Viewport.Msaa CameraMsaa(U.Camera c)
    {
        return Msaa(!c.allowMSAA ? 1 : c.targetTexture != null ? EdgeSmoothing.Samples(c.targetTexture) : U.QualitySettings.antiAliasing);
    }
    static Viewport.Msaa Msaa(int samples)
    {
        if (QuestEffects.Reduced || msaaOff) samples = 1;
        return samples >= 8 ? Viewport.Msaa.Msaa8X : samples >= 4 ? Viewport.Msaa.Msaa4X : samples >= 2 ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled;
    }

    static void HideView(View view)
    {
        view.ShowOutput(false); view.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        view.ShowClear(false);
        view.Occlusion?.Hide();
        view.HideRight();
    }
    /// The game's main render target (REROLL's GameMainTexture0), shown on screen by a canvas.
    static U.RenderTexture StereoTarget()
    {
        var targets = SingletonMonoBehaviour<GlobalWork>.Instance?.renderTexture;
        return targets != null && targets.Length > 0 ? targets[0] : null;
    }
    Texture2D RightEyeTexture(Texture2D texture)
    {
        var main = StereoTarget();
        if (main == null || !targets.TryGetValue(main, out var left) || !rightTargets.TryGetValue(main, out var right)) return texture;
        return texture.GetRid() == left.GetTexture().GetRid() ? right.GetTexture() : texture;
    }
    /// Stereo presentations: render this camera's right-eye counterpart. World
    /// cameras (into the main target, or opaque on screen) get the right eye's
    /// pose; the camera that displays the main target gets a twin canvas that
    /// shows the right eye's copy; everything else is drawn once and shared.
    void UpdateStereo(U.Camera c, View view, Vector2I size, Vector2I pixels, uint canvasMask)
    {
        if (RenderTrim.Enabled) { UpdateStereoTrimmed(c, view, size, pixels, canvasMask); return; }
        view.Output.VisibilityLayer = 1;
        var main = StereoTarget();
        bool toMain = main != null && c.targetTexture == main;
        bool onScreen = c.targetTexture == null;
        bool world = (toMain || onScreen && !view.Viewport.TransparentBg && canvasMask == 0) && !c.orthographic;
        // The immersive view reads the game camera's pose.
        if (world) StereoEyes.Remember(view.Camera);
        if (!StereoEyes.Enabled) return;
        float convergence = 0;
        bool offset = world && StereoEyes.Focus(c, out convergence);
        bool display = onScreen && canvasMask != 0 && !view.Viewport.TransparentBg && main != null && rightTargets.ContainsKey(main);
        if (StereoEyes.Trace && Engine.GetProcessFrames() % 600 == 0)
            GD.Print($"[stereo-camera] {c.name} pos={c.transform.position} ortho={c.orthographic} clear={c.clearFlags} rt={c.targetTexture?.name} depth={c.depth} transparent={view.Viewport.TransparentBg} canvasMask={canvasMask} toMain={toMain} offset={offset} display={display} C={convergence}");
        if (!toMain && !offset && !display) return;
        if (view.RightViewport == null)
        {
            view.RightViewport = new SubViewport { Name = "Right " + c.name, UseHdr2D = view.Viewport.UseHdr2D };
            host.RenderRoot.AddChild(view.RightViewport);
            view.RightCamera = new Camera3D(); view.RightViewport.AddChild(view.RightCamera); view.RightCamera.Current = true;
            view.RightOutput = new TextureRect { Texture = view.RightViewport.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore };
            host.RenderRoot.AddChild(view.RightOutput);
        }
        var rightWorld = display ? view.RightWorld ??= new World3D() : view.Viewport.World3D;
        if (view.RightViewport.World3D != rightWorld) view.RightViewport.World3D = rightWorld;
        view.RightViewport.Size = pixels; view.RightViewport.TransparentBg = view.Viewport.TransparentBg;
        view.RightViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        var camera = view.RightCamera;
        camera.Environment = view.Camera.Environment; camera.CullMask = view.Camera.CullMask;
        camera.Near = view.Camera.Near; camera.Far = view.Camera.Far;
        camera.Projection = view.Camera.Projection; camera.Fov = view.Camera.Fov; camera.Size = view.Camera.Size;
        camera.FrustumOffset = Vector2.Zero; camera.GlobalTransform = view.Camera.GlobalTransform;
        if (offset) StereoEyes.Apply(view.Camera, camera, c.fieldOfView, size.X / (float)size.Y, convergence);
        if (display)
            foreach (var pass in frameCanvasPasses)
            {
                var root = pass.rootCanvas;
                if (root.renderMode != U.RenderMode.ScreenSpaceCamera || root.worldCamera != c) continue;
                if (!view.RightCanvases.TryGetValue(pass, out var plane))
                    view.RightCanvases[pass] = plane = new CameraCanvasPlane(host, pass, c, rightWorld.Scenario, RightEyeTexture);
                plane.RenderBefore(view.RightViewport);
                plane.Refresh(c, size, pixels, canvasMask);
            }
        var right = view.RightOutput;
        right.Visible = true; right.Size = size; right.ZIndex = view.Output.ZIndex; right.Material = view.Output.Material;
        right.Position = view.Output.Position;
        if (toMain)
        {
            var left = targets[main];
            if (!rightTargets.TryGetValue(main, out var target))
            {
                rightTargets[main] = target = new SubViewport { Name = "RightTarget " + main.name, TransparentBg = true };
                TargetRoot().AddChild(target);
            }
            target.Size = left.Size; target.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            if (view.RightViewport.GetParent() != target) view.RightViewport.Reparent(target);
            if (right.GetParent() != target) right.Reparent(target);
            right.VisibilityLayer = 1;
            if (view.TargetClear?.Visible == true)
            {
                if (view.RightTargetClear == null) { view.RightTargetClear = new ColorRect { Material = targetClearMaterial, MouseFilter = Control.MouseFilterEnum.Ignore }; target.AddChild(view.RightTargetClear); }
                else if (view.RightTargetClear.GetParent() != target) view.RightTargetClear.Reparent(target);
                view.RightTargetClear.Visible = true; view.RightTargetClear.ZIndex = right.ZIndex;
                view.RightTargetClear.Position = view.TargetClear.Position; view.RightTargetClear.Size = view.TargetClear.Size;
                if (view.RightTargetClear.GetIndex() > right.GetIndex()) target.MoveChild(view.RightTargetClear, right.GetIndex());
            }
        }
        else
        {
            if (view.RightViewport.GetParent() != host.RenderRoot) view.RightViewport.Reparent(host.RenderRoot);
            if (right.GetParent() != host.RenderRoot) right.Reparent(host.RenderRoot);
            right.VisibilityLayer = StereoEyes.RightLayer; view.Output.VisibilityLayer = StereoEyes.LeftLayer;
        }
    }
    /// UpdateStereo with RenderTrim: the same decisions, setting each node
    /// property only when it changes (the values this flush gave them last are
    /// kept in View and RightState). StereoEyes.Apply sets both eye cameras'
    /// poses and projections itself, so those are set again every frame it runs.
    void UpdateStereoTrimmed(U.Camera c, View view, Vector2I size, Vector2I pixels, uint canvasMask)
    {
        bool transparent = view.LastTransparent ?? view.Viewport.TransparentBg;
        var main = StereoTarget();
        bool toMain = main != null && c.targetTexture == main;
        bool onScreen = c.targetTexture == null;
        bool world = (toMain || onScreen && !transparent && canvasMask == 0) && !c.orthographic;
        // The immersive view reads the game camera's pose.
        if (world) StereoEyes.Remember(view.Camera);
        float convergence = 0;
        bool offset = StereoEyes.Enabled && world && StereoEyes.Focus(c, out convergence);
        bool display = StereoEyes.Enabled && onScreen && canvasMask != 0 && !transparent && main != null && rightTargets.ContainsKey(main);
        if (StereoEyes.Enabled && StereoEyes.Trace && Engine.GetProcessFrames() % 600 == 0)
            GD.Print($"[stereo-camera] {c.name} pos={c.transform.position} ortho={c.orthographic} clear={c.clearFlags} rt={c.targetTexture?.name} depth={c.depth} transparent={transparent} canvasMask={canvasMask} toMain={toMain} offset={offset} display={display} C={convergence}");
        uint leftLayer = StereoEyes.Enabled && (toMain || offset || display) && !toMain ? StereoEyes.LeftLayer : 1;
        if (view.LastVisibilityLayer != leftLayer) { view.Output.VisibilityLayer = leftLayer; view.LastVisibilityLayer = leftLayer; }
        if (!StereoEyes.Enabled || !toMain && !offset && !display) { view.HideRight(); return; }
        var r = view.Right;
        if (view.RightViewport == null)
        {
            view.RightViewport = new SubViewport { Name = "Right " + c.name, UseHdr2D = view.Viewport.UseHdr2D };
            host.RenderRoot.AddChild(view.RightViewport);
            view.RightCamera = new Camera3D(); view.RightViewport.AddChild(view.RightCamera); view.RightCamera.Current = true;
            view.RightOutput = new TextureRect { Texture = view.RightViewport.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore };
            host.RenderRoot.AddChild(view.RightOutput);
            view.Right = r = new RightState();
            view.RightShown = view.RightClearShown = true;
        }
        var rightWorld = display ? view.RightWorld ??= new World3D() : view.Viewport.World3D;
        if (!ReferenceEquals(r.World, rightWorld)) { view.RightViewport.World3D = rightWorld; r.World = rightWorld; }
        if (r.Size != pixels) { view.RightViewport.Size = pixels; r.Size = pixels; }
        if (r.Transparent != transparent) { view.RightViewport.TransparentBg = transparent; r.Transparent = transparent; }
        var camera = view.RightCamera;
        var environment = view.Camera.Environment;
        if (!ReferenceEquals(r.Environment, environment)) { camera.Environment = environment; r.Environment = environment; }
        uint cull = view.LastCull ?? view.Camera.CullMask;
        if (r.Cull != cull) { camera.CullMask = cull; r.Cull = cull; }
        if (r.Near != view.LastNear) { camera.Near = view.LastNear; r.Near = view.LastNear; }
        if (r.Far != view.LastFar) { camera.Far = view.LastFar; r.Far = view.LastFar; }
        if (r.Fov != view.LastFov) { camera.Fov = view.LastFov; r.Fov = view.LastFov; }
        if (offset)
        {
            // Apply reads the left pose and sets both cameras' poses and frusta.
            camera.Projection = view.LastProjection ?? view.Camera.Projection; camera.Size = view.LastOrthoSize;
            camera.FrustumOffset = Vector2.Zero; camera.GlobalTransform = view.LastTransform ?? view.Camera.GlobalTransform;
            StereoEyes.Apply(view.Camera, camera, c.fieldOfView, size.X / (float)size.Y, convergence);
            view.LastTransform = null; view.LastProjection = null; view.LastOrthoSize = float.NaN;
            r.Projection = null; r.OrthoSize = float.NaN; r.FrustumOffset = null; r.Pose = null;
        }
        else
        {
            var projection = view.LastProjection ?? view.Camera.Projection;
            var pose = view.LastTransform ?? view.Camera.GlobalTransform;
            if (r.Projection != projection) { camera.Projection = projection; r.Projection = projection; }
            if (r.OrthoSize != view.LastOrthoSize) { camera.Size = view.LastOrthoSize; r.OrthoSize = view.LastOrthoSize; }
            if (r.FrustumOffset != Vector2.Zero) { camera.FrustumOffset = Vector2.Zero; r.FrustumOffset = Vector2.Zero; }
            if (r.Pose != pose) { camera.GlobalTransform = pose; r.Pose = pose; }
        }
        if (display)
            foreach (var pass in frameCanvasPasses)
            {
                var root = pass.rootCanvas;
                if (root.renderMode != U.RenderMode.ScreenSpaceCamera || root.worldCamera != c) continue;
                if (!view.RightCanvases.TryGetValue(pass, out var plane))
                    view.RightCanvases[pass] = plane = new CameraCanvasPlane(host, pass, c, rightWorld.Scenario, RightEyeTexture);
                plane.RenderBefore(view.RightViewport);
                plane.Refresh(c, size, pixels, canvasMask);
            }
        // ViewMerge: a display camera shown directly shows its right canvas image too.
        CameraCanvasPlane rightPlane = null; int rightPlanes = 0;
        if (display && view.Direct)
            foreach (var pass in frameCanvasPasses)
            {
                var root = pass.rootCanvas;
                if (root.renderMode == U.RenderMode.ScreenSpaceCamera && root.worldCamera == c && view.RightCanvases.TryGetValue(pass, out var plane)) { rightPlane = plane; rightPlanes++; }
            }
        bool rightDirect = view.Direct && (!display || rightPlanes == 1);
        var rightShown = rightDirect ? (display ? rightPlane.Image : view.ShownTexture) : view.RightImage;
        if (!ReferenceEquals(view.RightShownTexture, rightShown)) { view.RightOutput.Texture = rightShown; view.RightShownTexture = rightShown; }
        // TargetSkip may have stopped it after the last flush: set every frame.
        view.RightViewport.RenderTargetUpdateMode = rightDirect && !ViewMerge.Verify ? SubViewport.UpdateMode.Disabled : SubViewport.UpdateMode.Always; r.On = true;
        var right = view.RightOutput;
        view.ShowRight(true);
        if (r.OutputSize != size) { right.Size = size; r.OutputSize = size; }
        int z = view.LastZ ?? view.Output.ZIndex;
        if (r.Z != z) { right.ZIndex = z; r.Z = z; }
        var material = view.OutputMaterial;
        if (!r.MaterialKnown || !ReferenceEquals(r.Material, material)) { right.Material = material; r.Material = material; r.MaterialKnown = true; }
        var position = view.LastPosition;
        if (r.Position != position) { right.Position = position; r.Position = position; }
        if (toMain)
        {
            var left = targets[main];
            if (!rightTargets.TryGetValue(main, out var target))
            {
                rightTargets[main] = target = new SubViewport { Name = "RightTarget " + main.name, TransparentBg = true };
                TargetRoot().AddChild(target);
            }
            var targetSize = left.Size;
            if (r.TargetSize != targetSize) { target.Size = targetSize; r.TargetSize = targetSize; }
            target.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            if (view.RightViewport.GetParent() != target) view.RightViewport.Reparent(target);
            if (right.GetParent() != target) { right.Reparent(target); r.Position = null; }
            if (r.Layer != 1) { right.VisibilityLayer = 1; r.Layer = 1; }
            if (view.TargetClear != null && view.ClearShown)
            {
                if (view.RightTargetClear == null) { view.RightTargetClear = new ColorRect { Material = targetClearMaterial, MouseFilter = Control.MouseFilterEnum.Ignore }; target.AddChild(view.RightTargetClear); view.RightClearShown = true; }
                else if (view.RightTargetClear.GetParent() != target) { view.RightTargetClear.Reparent(target); r.ClearPosition = null; }
                view.ShowRightClear(true);
                if (r.ClearZ != z) { view.RightTargetClear.ZIndex = z; r.ClearZ = z; }
                var clearPosition = view.LastClearPosition ?? view.TargetClear.Position;
                var clearSize = view.LastClearSize ?? (Vector2I)view.TargetClear.Size;
                if (r.ClearPosition != clearPosition) { view.RightTargetClear.Position = clearPosition; r.ClearPosition = clearPosition; }
                if (r.ClearSize != clearSize) { view.RightTargetClear.Size = clearSize; r.ClearSize = clearSize; }
                if (view.RightTargetClear.GetIndex() > right.GetIndex()) target.MoveChild(view.RightTargetClear, right.GetIndex());
            }
            else view.ShowRightClear(false);
        }
        else
        {
            if (view.RightViewport.GetParent() != host.RenderRoot) view.RightViewport.Reparent(host.RenderRoot);
            if (right.GetParent() != host.RenderRoot) { right.Reparent(host.RenderRoot); r.Position = null; }
            if (r.Layer != StereoEyes.RightLayer) { right.VisibilityLayer = StereoEyes.RightLayer; r.Layer = StereoEyes.RightLayer; }
            view.ShowRightClear(false);
        }
    }
    void FrameRendered()
    {
        if (ViewMerge.Verify) VerifyMerged();
        // Godot has completed the submitted viewports: ReadPixels in a source
        // OnPostRender now observes rendered pixels, not an earlier frame.
        foreach (var target in submittedTargets)
        {
            target.blitImage?.Dispose(); target.blitImage = null;
        }
        submittedTargets.Clear();
        foreach (var callbacks in submittedCallbacks) callbacks.AfterRender();
        submittedCallbacks.Clear();
    }
    /// Port quick menu (PlanetQuickMenu): slides one camera's picture sideways
    /// with a lens shift (frustum offset; REROLL's camera is untouched) so the
    /// planet REROLL centres sits at the screen fraction Target (the middle of
    /// the space right of a panel). Blend eases the slide in and out.
    internal static U.Camera ShiftCamera;
    internal static float ShiftTarget, ShiftBlend;
    /// The slide last drawn, as a fraction of the screen's width (for labels
    /// that should follow the planet).
    internal static float ShiftFraction;
    /// How much of REROLL's picture (screen-width fraction, from the left)
    /// stays on screen as it slides: the slide pulls back (widens the
    /// frustum) just enough, so the small planets near the right edge stay.
    const float ShiftKeepEdge = .92f, ShiftEdgeMargin = .02f;

    static void ApplyPlanetShift(U.Camera c, Camera3D camera, Camera3D.ProjectionType projection, float orthoSize)
    {
        float offset = 0f, zoom = 1f, fraction = 0f, near = camera.Near, tan = MathF.Tan(camera.Fov * .5f * MathF.PI / 180f);
        bool shifted = false;
        if (ShiftBlend > 0f && ReferenceEquals(c, ShiftCamera) && projection == Camera3D.ProjectionType.Perspective && ShiftTarget > 0f && tan > 0f)
        {
            // A lens shift (frustum offset) moves near and far things alike,
            // so the planet's halo and the sky follow it.
            var size = camera.GetViewport().GetVisibleRect().Size;
            float pixelsPerUnit = (camera.KeepAspect == Camera3D.KeepAspectEnum.Width ? size.X : size.Y) * .5f / tan;
            // REROLL frames the current planet at the centre of the screen.
            // The slide is a fixed layout change from that framing, never a
            // chase of where the planet is: during a planet switch REROLL
            // moves the planets across the view (the destination starts far
            // off screen), and chasing it slid the sky off and left black.
            float target = ShiftTarget * size.X - size.X * .5f;
            if (target > 0f)
            {
                // Screen x after the slide is W/2 + d/zoom + slide; the planet
                // (d = 0) lands on the target and REROLL's picture out to
                // ShiftKeepEdge stays inside.
                float room = size.X * (.5f - ShiftEdgeMargin) - target;
                float edge = size.X * (ShiftKeepEdge - .5f);
                float wanted = room > 0f ? Math.Clamp(edge / room, 1f, 1.6f) : 1f;
                zoom = 1f + (wanted - 1f) * ShiftBlend;
                float slide = ShiftBlend * target;
                offset = -slide * near * zoom / pixelsPerUnit;
                fraction = slide / size.X;
                shifted = true;
            }
        }
        if (shifted)
        {
            if (camera.Projection != Camera3D.ProjectionType.Frustum) camera.Projection = Camera3D.ProjectionType.Frustum;
            camera.Size = 2f * near * tan * zoom;
            camera.FrustumOffset = new Vector2(offset, 0f);
            lastShifted = c;
        }
        else if (camera.Projection == Camera3D.ProjectionType.Frustum && projection != Camera3D.ProjectionType.Frustum && ReferenceEquals(c, lastShifted))
        {
            camera.Projection = projection;
            camera.Size = orthoSize;
            camera.FrustumOffset = Vector2.Zero;
        }
        if (ReferenceEquals(c, ShiftCamera) || ReferenceEquals(c, lastShifted)) ShiftFraction = fraction;
    }

    static U.Camera lastShifted;

    internal static Transform3D CameraTransform(U.Transform transform)
    {
        RenderInterpolation.Drawn(transform, out var position, out var rotation);
        return new Transform3D(new Basis(new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w).Normalized()), MeshBridge.Vector(position));
    }
    /// Render textures live two (never drawn) viewports below the render root.
    /// Godot draws deeper viewports first, so every target is drawn before the
    /// on-screen cameras' canvas planes (one level below their camera) and the
    /// cameras themselves. As siblings of those cameras, targets drew after the
    /// canvas that showed them: the game image reached the screen a frame late.
    /// A canvas under a camera that renders into a target sits deeper than the
    /// targets: those it shows (the Collection's item page has 21) go below it,
    /// or it would show their previous frame, or in their first one nothing.
    Node TargetRoot()
    {
        if (!ViewportOrder.Enabled) return host.RenderRoot;
        if (targetRoot != null && GodotObject.IsInstanceValid(targetRoot)) return targetRoot;
        var outer = new SubViewport { Name = "Targets", Size = Vector2I.One, Disable3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        targetRoot = new SubViewport { Name = "Targets Inner", Size = Vector2I.One, Disable3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        outer.AddChild(targetRoot); host.RenderRoot.AddChild(outer);
        // A page's target, its camera and the camera's canvas lie one, two and three below the root.
        shownFirst = targetRoot;
        for (int i = 0; i < 3; i++)
        {
            var deeper = new SubViewport { Name = "Shown First", Size = Vector2I.One, Disable3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
            shownFirst.AddChild(deeper); shownFirst = deeper;
        }
        return targetRoot;
    }
    SubViewport targetRoot, shownFirst;
    /// A canvas drawn into a render texture shows this one: it is rendered before that canvas, from this frame on. Only
    /// the drawing order changes. Moving the nodes here, after the canvases have drawn, would leave the picture empty for a frame.
    internal void RenderBeforePages(U.RenderTexture texture)
    {
        if (targetRoot == null || !targets.TryGetValue(texture, out var target) || ReferenceEquals(texture.hostShownFirst, target) || target.GetParent() != targetRoot) return;
        texture.hostShownFirst = target;
        var rid = target.GetViewportRid();
        RS.ViewportSetParentViewport(rid, shownFirst.GetViewportRid());
        // The order is worked out again only when a viewport comes or goes.
        RS.ViewportSetActive(rid, false); RS.ViewportSetActive(rid, true);
    }
    void DetachBlitTargets(View view)
    {
        // Blit targets nest under their camera only for draw order. Their
        // textures and last rendered pixels can outlive the source camera.
        foreach (var (texture, output) in blits)
        {
            var viewport = targets[texture];
            if (viewport.GetParent() != view.Viewport) continue;
            viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            output.Texture = null;
            if (tintedBlits.Remove(output)) output.Material = null;
            viewport.Reparent(TargetRoot());
        }
    }

    DrawableTexture2D CopyPhoto(Texture2D source, int width, int height)
    {
        var photo = new DrawableTexture2D();
        photo.Setup(width, height, DrawableTexture2D.DrawableFormat.Rgba8);
        photo.BlitRect(new Rect2I(0, 0, width, height), source, material: photoCopy);
        return photo;
    }

    // Unity sprites sample bottom-first rows. Freeze the viewport at this
    // point in render-command order, even if its camera is destroyed next.
    internal Texture2D CapturePhoto(U.RenderTexture source, int width, int height)
    {
        if (photoCopy == null || source?.viewport == null || source.blitImage != null ||
            source.viewport.UseHdr2D || source.viewport.Size != new Vector2I(width, height)) return null;
        source.hostOtherUse = true;
        return CopyPhoto(source.viewport.GetTexture(), width, height);
    }

    public bool CreateRenderTexture(U.RenderTexture texture) => CreateRenderTexture(texture, null);
    bool CreateRenderTexture(U.RenderTexture texture, View source)
    {
        // Depth-only (the Space Mushroom's cousin cameras): nothing here draws or reads one.
        if (texture.format == U.RenderTextureFormat.Depth) return true;
        if (!targets.TryGetValue(texture, out var viewport))
        {
            if (source?.PreparedTarget != null && ReferenceEquals(source.PreparedTargetSource, texture))
            {
                viewport = source.PreparedTarget;
                source.PreparedTarget = null;
                if (viewport.Size != TargetSize(texture)) viewport.Size = TargetSize(texture);
            }
            else viewport = CreateTarget(texture);
            targets.Add(texture, viewport);
            texture.viewport = viewport;
            texture.godotTexture = viewport.GetTexture();
        }
        source?.DiscardPreparedTarget();
        return true;
    }
    /// The top left corner of a camera's rectangle in a picture this high, on a whole pixel as its size is.
    static Vector2 CameraCorner(U.Camera camera, int height)
    {
        var rect = camera.pixelRect;
        return new(U.Camera.PixelEdge(rect.x), height - U.Camera.PixelEdge(rect.yMax));
    }
    static Vector2I CameraSize(U.Camera camera) => new(Math.Max(1, camera.pixelWidth), Math.Max(1, camera.pixelHeight));
    /// Screen pixels per logical (Screen.width) pixel, read once per flush. The
    /// canvas_items stretch draws the root's 2D at the window's pixels (Retina,
    /// full screen), so screen cameras and their canvas planes render at the
    /// pixels the screen shows rather than being blown up from the logical
    /// size. Exclusive full screen (Viewport stretch) renders at its chosen size: 1.
    float viewScale = 1;
    /// Nearest filtering for screen views drawn at a whole multiple of their
    /// pixels (a 1x monitor beside a Retina screen: macOS halves the window
    /// again, so the view's pixels reach the screen unblurred).
    CanvasItem.TextureFilterEnum viewFilter = CanvasItem.TextureFilterEnum.ParentNode;
    int densityCheck;
    void UpdateViewScale()
    {
        // The window can move to a screen of another density without resizing.
        if (++densityCheck >= 30) { densityCheck = 0; Platform.DisplayDensity.Refresh(); }
        float window = 1;
        if (Platform.WindowService.TestRenderScale > 0) window = viewScale = Platform.WindowService.TestRenderScale;
        else if (host.GameViewport is not Window root || root.ContentScaleMode != Window.ContentScaleModeEnum.CanvasItems) viewScale = 1;
        else
        {
            var stretch = root.GetStretchTransform();
            window = Math.Min(stretch.X.Length(), stretch.Y.Length());
            viewScale = Math.Max(1f, window * Platform.DisplayDensity.Value);
        }
        viewScale = Platform.DisplayDensity.Cap(viewScale, U.Screen.width, U.Screen.height);
        // Nearest only where macOS halves the window again (1x monitor beside a Retina
        // screen): the view's pixels then reach the screen 1:1. A view capped on a dense
        // screen is magnified for real and stays smoothly filtered.
        float upscale = window / viewScale;
        bool halved = MathF.Abs(window * Platform.DisplayDensity.Value - viewScale) < .01f;
        viewFilter = halved && upscale > 1.5f && MathF.Abs(upscale - MathF.Round(upscale)) < .01f
            ? CanvasItem.TextureFilterEnum.Nearest : CanvasItem.TextureFilterEnum.ParentNode;
    }
    /// A camera's render size in physical pixels. Everything REROLL sees (pixelRect,
    /// Screen, canvas layout) stays logical; render textures keep their own size.
    Vector2I ViewPixels(U.Camera camera, Vector2I size) => camera.targetTexture != null || viewScale <= 1 ? size
        : new(Math.Max(1, (int)MathF.Round(size.X * viewScale)), Math.Max(1, (int)MathF.Round(size.Y * viewScale)));
    /// The most pixels a camera shows a unit of this canvas in the world with, seen from the front.
    float PixelsPerUnit(U.Canvas pass, List<U.Camera> cameras)
    {
        var root = pass.rootCanvas.transform;
        var scale = root.lossyScale;
        float unit = Math.Max(Math.Abs(scale.x), Math.Abs(scale.y)), most = 0;
        foreach (var camera in cameras)
        {
            if (!camera || !camera.isActiveAndEnabled || ((uint)camera.cullingMask & 1u << pass.gameObject.layer) == 0) continue;
            float depth = U.Vector3.Dot(root.position - camera.transform.position, camera.transform.forward);
            if (depth <= 0) continue;
            float height = camera.orthographic ? 2 * camera.orthographicSize : 2 * Math.Max(depth, camera.nearClipPlane) * MathF.Tan(camera.fieldOfView * .5f * U.Mathf.Deg2Rad);
            most = Math.Max(most, ViewPixels(camera, CameraSize(camera)).Y * unit / Math.Max(height, 1e-6f));
        }
        return most;
    }
    static bool CameraTransparency(U.Camera camera) =>
        camera.clearFlags is U.CameraClearFlags.Depth or U.CameraClearFlags.Nothing ||
        camera.targetTexture != null && camera.clearFlags == U.CameraClearFlags.Color && camera.backgroundColor.a == 0;
    static Godot.Environment CameraEnvironment() => new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color,
        TonemapMode = Godot.Environment.ToneMapper.Linear
    };
    static Vector2I TargetSize(U.RenderTexture texture) => new(Math.Max(1, texture.width), Math.Max(1, texture.height));
    SubViewport CreateTarget(U.RenderTexture texture)
    {
        var viewport = new SubViewport { Name = "Target " + texture.name, Size = TargetSize(texture), TransparentBg = true };
        TargetRoot().AddChild(viewport);
        return viewport;
    }
    static void SetTargetClearMode(SubViewport viewport, SubViewport.ClearMode mode)
    {
        if (viewport.RenderTargetClearMode != mode) viewport.RenderTargetClearMode = mode;
    }
    public void ReleaseRenderTexture(U.RenderTexture texture)
    {
        if (rightTargets.Remove(texture, out var rightTarget))
        {
            foreach (var view in views.Values.Concat(retiredViews))
            {
                if (view.RightViewport?.GetParent() == rightTarget) view.RightViewport.Reparent(host.RenderRoot);
                if (view.RightOutput?.GetParent() == rightTarget) { view.RightOutput.Reparent(host.RenderRoot); view.RightOutput.Visible = false; view.RightShown = false; view.Right.Position = null; }
                if (view.RightTargetClear?.GetParent() == rightTarget) { view.RightTargetClear.Reparent(host.RenderRoot); view.RightTargetClear.Visible = false; view.RightClearShown = false; view.Right.ClearPosition = null; }
            }
            rightTarget.QueueFree();
        }
        if (targets.Remove(texture, out var vp))
        {
            if (blits.Remove(texture, out var output)) tintedBlits.Remove(output);
            foreach (var view in views.Values.Concat(retiredViews))
            {
                // Sources belong to their cameras, not the released target.
                // Detach disabled and retired cameras before QueueFree frees children.
                if (view.Viewport.GetParent() == vp) view.Viewport.Reparent(host.RenderRoot);
                if (view.Output.GetParent() == vp) { view.Output.Reparent(host.RenderRoot); view.Output.Visible = false; view.OutputShown = false; view.LastPosition = new(float.NaN, float.NaN); }
                if (view.TargetClear?.GetParent() == vp) { view.TargetClear.Reparent(host.RenderRoot); view.TargetClear.Visible = false; view.ClearShown = false; view.LastClearPosition = null; }
            }
            if (Godot.GodotObject.IsInstanceValid(vp)) vp.QueueFree();
        }
        texture.viewport = null; texture.godotTexture = null;
        texture.blitImage?.Dispose(); texture.blitImage = null;
        texture.blitTexture?.Dispose(); texture.blitTexture = null;
        if (U.RenderTexture.active == texture) U.RenderTexture.active = null;
    }
    public void Blit(U.Texture source, U.RenderTexture dest, U.Material material, int pass)
    {
        if (dest == null) return;
        CreateRenderTexture(dest);
        U.RenderTexture.active = dest;
        var vp = targets[dest];
        SetTargetClearMode(vp, SubViewport.ClearMode.Always);
        vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        if (!blits.TryGetValue(dest, out var output))
        {
            output = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = Control.MouseFilterEnum.Ignore };
            vp.AddChild(output); blits[dest] = output;
        }
        // Blit(null, dest) inside a camera callback copies that camera's image (Unity's
        // current target): GameManager.OnPostRender feeds the TV props every frame and
        // freezes the clear screen. Render the target once from the camera's viewport,
        // nested under it so Godot draws the copy first, from the frame just shown.
        if (source == null && U.Camera.current is { } current && views.TryGetValue(current, out var sourceView) && sourceView.Viewport.GetParent() != vp)
        {
            // The copy reads that camera's own render: keep its target rendering.
            if (current.targetTexture != null) TargetSkip.Sampled(current.targetTexture);
            // A merged camera does not render its viewport: never merge it again,
            // and copy what it shows this time (ViewMerge).
            if (!sourceView.ImageRead) { sourceView.ImageRead = true; if (sourceView.Direct) GD.PushWarning($"[view-merge] {current.name}'s image is copied: it is no longer merged"); }
            if (vp.GetParent() != sourceView.Viewport) vp.Reparent(sourceView.Viewport);
            output.Texture = sourceView.Direct ? sourceView.ShownTexture : sourceView.Viewport.GetTexture();
            if (sourceView.Direct || tintedBlits.Contains(output))
            {
                output.Material = sourceView.Direct ? sourceView.Output.Material : null;
                if (sourceView.Direct) tintedBlits.Add(output); else tintedBlits.Remove(output);
            }
            dest.blitImage?.Dispose(); dest.blitImage = null;
            dest.godotTexture = vp.GetTexture();
            output.Visible = true; output.Size = vp.Size;
            targetFrame.AddBlit(dest, vp);
            return;
        }
        // An explicit-source Blit copies now. Keeping a live TextureRect bound
        // to source changes old captures when source renders again, and makes
        // Blit -> ReadPixels in CameraKatamari observe an unrendered viewport.
        if (tintedBlits.Remove(output)) output.Material = null;
        var snapshot = source is U.RenderTexture rt ? rt.CaptureImage() : source?.godotTexture?.GetImage();
        if (snapshot != null && !snapshot.IsEmpty())
        {
            if (snapshot.IsCompressed()) snapshot.Decompress();
            if (snapshot.GetWidth() != dest.width || snapshot.GetHeight() != dest.height)
                snapshot.Resize(Math.Max(1,dest.width), Math.Max(1,dest.height), source.filterMode == U.FilterMode.Point ? Image.Interpolation.Nearest : Image.Interpolation.Bilinear);
            dest.blitImage?.Dispose(); dest.blitImage = snapshot;
            if (dest.blitTexture != null && dest.blitTexture.GetWidth() == snapshot.GetWidth() && dest.blitTexture.GetHeight() == snapshot.GetHeight()) dest.blitTexture.Update(snapshot);
            else { dest.blitTexture?.Dispose(); dest.blitTexture = ImageTexture.CreateFromImage(snapshot); }
            dest.godotTexture = dest.blitTexture;
            output.Texture = dest.blitTexture;
        }
        else { snapshot?.Dispose(); TargetSkip.Sampled(source); output.Texture = source?.godotTexture; }
        output.Visible = true; output.Size = vp.Size;
    }
    /// `--verify-view-merge`: merged views keep rendering their 3D pass; every
    /// 120 frames compare it with the lookup of the canvas image, and check the
    /// camera drew nothing but its canvas plane.
    float[] verifyLut;
    void VerifyMerged()
    {
        if (Engine.GetProcessFrames() % 120 != 0) return;
        if (verifyLut == null && ViewMerge.Exact)
        {
            verifyLut = new float[65536];
            for (int i = 0; i < 65536; i++) verifyLut[i] = (float)BitConverter.UInt16BitsToHalf((ushort)i);
        }
        if (verifyLut == null)
        {
            var lut = ViewMerge.LutImage(); if (lut == null) return;
            lut.Convert(Image.Format.Rgbaf);
            var data = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(lut.GetData().AsSpan());
            verifyLut = new float[65536];
            for (int i = 0; i < 65536; i++) verifyLut[i] = data[i * 4];
        }
        foreach (var (camera, view) in views)
        {
            if (!camera || !view.Direct || !view.Submitted) continue;
            Check(camera.name, view.Viewport, view.ShownTexture, view.LastOpaque == true);
            if (view.RightViewport != null && view.Right.On && view.RightShownTexture != null && !ReferenceEquals(view.RightShownTexture, view.ShownTexture))
                Check("Right " + camera.name, view.RightViewport, view.RightShownTexture, view.LastOpaque == true);
        }
        void Check(string name, SubViewport cameraViewport, Texture2D canvasTexture, bool opaque)
        {
            var rid = cameraViewport.GetViewportRid();
            long objects = RS.ViewportGetRenderInfo(rid, RS.ViewportRenderInfoType.Visible, RS.ViewportRenderInfo.ObjectsInFrame);
            var rendered = cameraViewport.GetTexture().GetImage(); var canvasImage = canvasTexture?.GetImage();
            if (rendered == null || canvasImage == null || rendered.GetSize() != canvasImage.GetSize()) { GD.Print($"[view-merge] verify {name}: no comparable images"); return; }
            rendered.Convert(Image.Format.Rgbaf); canvasImage.Convert(Image.Format.Rgbaf);
            var a = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(canvasImage.GetData().AsSpan());
            var b = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(rendered.GetData().AsSpan());
            int mismatched = 0; float worst = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                bool bad = false;
                for (int k = 0; k < 3; k++)
                {
                    float expected = verifyLut[BitConverter.HalfToUInt16Bits((Half)a[i + k])];
                    float error = Math.Abs(expected - b[i + k]);
                    if (error > 0) { bad = true; worst = Math.Max(worst, error); }
                }
                float alpha = opaque ? 1 : a[i + 3];
                if (alpha != b[i + 3]) { bad = true; worst = Math.Max(worst, Math.Abs(alpha - b[i + 3])); }
                if (bad) mismatched++;
            }
            GD.Print($"[view-merge] verify {name} frame {Engine.GetProcessFrames()}: objects={objects} mismatched={mismatched} of {a.Length / 4} worst={worst}");
        }
    }
    public Image CaptureScreen() => KatamariReroll.Host.Render.ViewportImage.Read(host.GameViewport);
    readonly TargetSkip.Frame targetFrame = new();
    // Blit outputs given a merged camera's material (ViewMerge), to reset later.
    readonly HashSet<TextureRect> tintedBlits = new();
    void SkipUnseenTargets() { targetFrame.Apply(); SkipEmptyCanvases(); }
    public void Dispose()
    {
        photoCopy?.Dispose();
        pipelineWarm?.Dispose();
        homePlanetPipelines?.Dispose();
        pinholePipelines?.Dispose();
        hiddenIntroDraws.Clear();
        preparedIntroProps.Clear();
        introClips.Clear();
        introControllers.Clear();
        introPropPipelines?.Dispose();
        U.SceneManagement.SceneManager.sceneLoaded -= RecordViewHandoff;
        while (retiredViews.TryDequeue(out var view)) view.Dispose();
        ClearRainWarmup();
        PinHoleBridge.Reset();
        GroundShadow.Reset();
        RS.FramePostDraw -= FrameRendered;
        RS.FramePreDraw -= SkipUnseenTargets;
        submittedCallbacks.Clear(); cameraCallbacks.Clear(); frameCameras.Clear();
        cameraPassPreparations.Clear();
        foreach (var r in draws.Keys.ToArray()) ComponentDestroyed(r);
        foreach (var line in lines.Keys.ToArray()) ComponentDestroyed(line);
        foreach (var trail in trails.Keys.ToArray()) ComponentDestroyed(trail);
        foreach (var sprite in sprites.Keys.ToArray()) ComponentDestroyed(sprite);
        foreach(var particle in particles.Keys.ToArray()) ComponentDestroyed(particle);
        foreach (var texture in targets.Keys.ToArray()) ReleaseRenderTexture(texture);
        if (targetRoot != null && GodotObject.IsInstanceValid(targetRoot)) targetRoot.GetParent()?.QueueFree();
        foreach (var v in views.Values)v.Dispose();
        foreach (var plane in worldCanvases.Values) plane.Dispose();
        worldCanvases.Clear();views.Clear();frameCanvasPasses.Clear();
        targetClearMaterial.Dispose();
        foreach (var draw in stagedDraws.Values) draw.Dispose();
        stagedDraws.Clear();
        foreach (var draw in dormantIntroDraws.Values) draw.Dispose();
        dormantIntroDraws.Clear();
        retiredDraws.Drain();
        canvas.QueueFree();
    }
}
