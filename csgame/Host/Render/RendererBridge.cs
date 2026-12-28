// SPDX-License-Identifier: MIT
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

/// One live renderer RID. Mesh/layer/material changes publish in the same flush.
sealed class RendererBridge : IDisposable, U.IHostWake
{
    public Rid Instance { get; }
    internal readonly U.Renderer Source;
    // Change-driven flush (DrawSchedule): the last Flush ended without publishing
    // anything and will again until a source changes (Quiet), and whether the
    // draw is on the schedule's visit list (Listed).
    internal bool Quiet, Listed, Disposed;
    internal DrawSchedule Schedule;
    internal U.Material[] Watching = Array.Empty<U.Material>();
    /// RenderingServer writes made by Flush (debug: --verify-draw-skip).
    internal int Publishes;
    public void Wake() { if (Batch != null) PropBatcher.Leave(this); if (Quiet) { Quiet = false; Schedule?.Visit(this); } }
    // Prop batching (PropBatcher): the batch drawing this prop in its place, if any.
    internal PropBatcher.Batch Batch; internal int BatchSlot; internal int BatchedVersion; internal Transform3D BatchedTransform;
    internal int SettledFrame = -1, SettledVersion;
    AttachableProp prop; bool propChecked;
    /// The collectable prop this renderer belongs to (cached; props do not change owner without moving).
    internal AttachableProp Prop { get { if (!propChecked) { propChecked = true; prop = renderer.GetComponentInParent<AttachableProp>(); } return prop; } }
    internal bool Shown => visible == true;
    internal uint PublishedLayer => publishedLayer;
    internal Rid[] PublishedMaterialRids => publishedMaterials;
    internal float CullEnd => cullEnd;
    internal bool Plain => renderer is U.MeshRenderer && MeshOverride == null && renderer.propertyBlock == null;
    // Geometry supplied by the owner instead of a MeshFilter (LitSpriteBridge).
    internal Func<U.Mesh> MeshOverride;
    SkinnedPalette palette;
    bool? visible;
    internal bool Visible => visible == true;
    uint publishedLayer;
    int cullVersion=-1; float cullEnd=-1;
    Rid[] publishedMaterials=Array.Empty<Rid>();
    Godot.Material[] publishedResources=Array.Empty<Godot.Material>();
    bool materialsDirty;
    U.Mesh mesh;
    internal U.Mesh PublishedMesh => mesh;
    internal int SurfaceCount => publishedMaterials.Length;
    internal Godot.Material[] PublishedResources => publishedResources;
    readonly U.Renderer renderer;
    readonly Dictionary<int, ShaderMaterial> overrides = new();
    readonly U.MaterialPropertyBlock builtinBlock=new();
    // Unchanged-renderer skip (MaterialBridge.SkipsUnchanged): what the last
    // full pass published, when every surface used a shared non-Standard material.
    U.MeshFilter filter;
    U.Shader stencilCheckedShader; bool stencilShader;
    static bool IsStencilMask(U.Shader shader) => shader?.name == "Stencil/WriteStencil";
    readonly record struct SurfaceSignature(U.Material Source, int Version, U.Texture Texture, Texture2D GodotTexture);
    SurfaceSignature[] lastSurfaces = Array.Empty<SurfaceSignature>();
    int lastEpoch=int.MinValue;
    bool lastAllShared, leads; // leads: PrinceLead has been asked for its overlay
    bool SameSurfaces(U.Material[] materials,int surfaceCount)
    {
        if (!lastAllShared || lastEpoch != MaterialBridge.Epoch || lastSurfaces.Length != surfaceCount) return false;
        for (int i = 0; i < surfaceCount; i++)
        {
            var source = i < materials.Length ? materials[i] : null;
            ref readonly var previous = ref lastSurfaces[i];
            if (!ReferenceEquals(source, previous.Source)) return false;
            if (source == null) continue;
            if (source.version != previous.Version) return false;
            var texture = source.MainTextureFast;
            if (!ReferenceEquals(texture, previous.Texture) ||
                !ReferenceEquals(texture?.godotTexture, previous.GodotTexture)) return false;
        }
        return true;
    }
    internal static U.Light Directional(U.Renderer renderer,U.Light[] lights,bool forwardBase=false)
    {
        U.Light selected=null;
        if(lights==null) return null;
        foreach(var light in lights)
        {
            if(!light.isActiveAndEnabled || light.type!=U.LightType.Directional || ((uint)light.cullingMask&(1u<<renderer.gameObject.layer))==0) continue;
            if(forwardBase && light.renderMode==U.LightRenderMode.ForceVertex)continue;
            // Standard's forward base uses the brightest eligible directional
            // light (the hub's white 1.2 versus 0.5 sources are unambiguous).
            // Untagged custom passes retain their unresolved multi-light case.
            if(selected!=null)
            {
                if(!forwardBase) return null;
                float Brightness(U.Light value)=>Math.Max(value.color.r,Math.Max(value.color.g,value.color.b))*value.intensity;
                if(Brightness(light)<=Brightness(selected)) continue;
            }
            selected=light;
        }
        return selected;
    }
    bool bound;
    int? stagedTransformVersion;
    public RendererBridge(U.Renderer renderer, Rid scenario, bool staged = false)
    {
        this.renderer = renderer; Source = renderer;
        if (FrameSpikeRecorder.Active is { } spikes) spikes.MeshInstancesCreated++;
        Instance = RS.InstanceCreate();
        if (staged) Hide();
        RS.InstanceSetLayerMask(Instance, 0);
        RS.InstanceSetScenario(Instance, scenario); scenarioNow = scenario;
        if (!staged) Bind();
    }

    internal void Bind()
    {
        bound = true;
        renderer.transform.BindHost();
        if (stagedTransformVersion != renderer.transform.version)
            RS.InstanceSetTransform(Instance, MeshBridge.Transform(renderer.transform.localToWorldMatrix));
        stagedTransformVersion = null;
    }
    Rid scenarioNow;
    internal Rid Scenario => scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; if (Batch != null) PropBatcher.Leave(this); scenarioNow = s; RS.InstanceSetScenario(Instance, s); Publishes++; }
    public void Hide()
    {
        if (Batch != null) PropBatcher.Leave(this);
        if (visible != false) RS.InstanceSetVisible(Instance, false);
        visible = false;
        CountLayer(-1);
    }
    // ViewMerge: the Unity layer this draw is counted as visible on (-1: none).
    int countedLayer=-1;
    void CountLayer(int layer){if(layer==countedLayer)return;ViewMerge.MoveDraw(countedLayer,layer);countedLayer=layer;}
    /// Batching hides or shows the own draw without changing what Flush published.
    internal void ShowOwn(bool show) => RS.InstanceSetVisible(Instance, show && visible == true);
    long buildAgain; // when to ask for a mesh that couldn't be read, or 0
    bool BindMesh()
    {
        if (MeshOverride == null && renderer is not U.SkinnedMeshRenderer && !filter) filter = renderer.GetComponent<U.MeshFilter>();
        var next = MeshOverride != null ? MeshOverride() : renderer is U.SkinnedMeshRenderer skinned ? skinned.sharedMesh : filter?.sharedMesh;
        if (ReferenceEquals(mesh, next) && (buildAgain == 0 || System.Environment.TickCount64 < buildAgain)) return false;
        mesh = next;
        buildAgain = 0;
        if (mesh != null)
        {
            try { MeshBridge.Build(mesh); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { GD.PushWarning($"[render] {mesh.name} could not be read. {e.Message}"); }
            // REROLL's drive went away: the draw stays empty, and asks again.
            if (mesh.godotMesh == null) buildAgain = System.Environment.TickCount64 + 1000;
        }
        var built = mesh != null ? mesh.godotMesh : null; // a destroyed mesh still has one, which may be gone
        RS.InstanceSetBase(Instance, built?.GetRid() ?? default); Publishes++;
        publishedMaterials=built==null?Array.Empty<Rid>():new Rid[built.GetSurfaceCount()];
        publishedResources=new Godot.Material[publishedMaterials.Length];
        materialsDirty=true;
        return true;
    }

    // Populate the hidden instance with its imported geometry and shared
    // materials. Awake can change either. Flush compares the live bindings
    // before showing the draw and resolves lights and skinning at that time.
    internal void PrepareSurfaces(U.Material firstMaterial = null)
    {
        // The RID is hidden. Publish its imported transform while staging;
        // Bind still observes a version changed by layout or live callbacks.
        RS.InstanceSetTransform(Instance, MeshBridge.Transform(renderer.transform.localToWorldMatrix));
        stagedTransformVersion = renderer.transform.version;
        if (IsStencilMask((firstMaterial ?? renderer.sharedMaterial)?.shader)) return;
        if (!BindMesh() && firstMaterial == null) return;
        var materials = renderer.m_Materials;
        bool cache = firstMaterial != null && renderer.propertyBlock == null
            && publishedMaterials.Length <= materials.Length;
        if (cache) EnsureSurfaceSignature(publishedMaterials.Length);
        for (int i = 0; i < publishedMaterials.Length && i < materials.Length; i++)
        {
            var source = i == 0 && firstMaterial != null ? firstMaterial : materials[i];
            var shader = source?.shader?.name;
            if (source == null || renderer.propertyBlock != null ||
                MaterialBridge.IsStandard(shader) || shader == "CustomOujiGet")
            {
                cache = false;
                continue;
            }
            var material = MeshBridge.Material(source);
            if (material == null)
            {
                cache = false;
                continue;
            }
            if (shader == "CustomStandardEmission") cache = false;
            if (cache) RecordSurface(i, source);
            if (ReferenceEquals(publishedResources[i], material)) continue;
            publishedResources[i] = material;
            publishedMaterials[i] = material.GetRid();
            RS.InstanceSetSurfaceOverrideMaterial(Instance, i, publishedMaterials[i]);
        }
        materialsDirty = false;
        lastAllShared = cache;
        if (cache) lastEpoch = MaterialBridge.Epoch;
        // Allocate and attach the hidden skeleton now. The visible flush still
        // finds sharing against the live binding and publishes the first pose.
        if (firstMaterial != null && palette == null && mesh != null && renderer is U.SkinnedMeshRenderer skin)
        {
            palette = SkinnedPalette.Acquire(skin, mesh, null, stage: true);
            if (palette != null) RS.InstanceAttachSkeleton(Instance, palette.Skeleton);
        }
    }

    public void Flush(uint layerMask,U.Light[] lights=null)
    {
        bool profile=U.FrameProfile.Draws;
        long mark=profile?U.FrameProfile.Now:0;
        var firstShader=renderer.sharedMaterial?.shader;
        if(!ReferenceEquals(firstShader,stencilCheckedShader)){stencilCheckedShader=firstShader;stencilShader=IsStencilMask(firstShader);}
        // REROLL's pinhole mask is never drawn (PinHoleBridge projects it into
        // the materials), so it gets no geometry: binding its mesh and material
        // compiled a surface pipeline for nothing on the hole's first opening.
        bool changed = stencilShader && mesh == null ? false : BindMesh();
        bool active=renderer.enabled && renderer.gameObject.activeInHierarchy;
        bool nextVisible=!stencilShader && mesh != null && active && !renderer.forceRenderingOff && !SkinnedPalette.Boneless(renderer,mesh);
        if(visible!=nextVisible) {RS.InstanceSetVisible(Instance,nextVisible);visible=nextVisible;Publishes++;}
        CountLayer(nextVisible?renderer.gameObject.layer&31:-1);
        if(publishedLayer!=layerMask) {RS.InstanceSetLayerMask(Instance,layerMask);publishedLayer=layerMask;Publishes++;}
        // Skinned renderers republish their palette every flush; they always visit.
        bool settles = renderer is not U.SkinnedMeshRenderer && MeshOverride == null && buildAgain == 0;
        lastActive = active;
        if (mesh == null)
        {
            ReleasePalette();
            foreach (var material in overrides.Values) material.Dispose();
            overrides.Clear(); Quiet = settles; return;
        }
        if (!active) { if(profile) U.FrameProfile.Section("draw.inactive",mark); Quiet = settles; return; }
        RefreshCull(changed);
        var materials = renderer.m_Materials; // Public getter intentionally copies; host uses typed backing array.
        var block = renderer.propertyBlock;
        // The uploaded mesh's surface layout is fixed until the mesh binding
        // changes above. Avoid a native metadata query for every prop/frame.
        int surfaceCount = publishedMaterials.Length;
        if (!changed && !materialsDirty && block == null && MaterialBridge.SkipsUnchanged && SameSurfaces(materials, surfaceCount))
        {
            if (profile) U.FrameProfile.Section("draw.unchanged", mark);
            Quiet = settles;
            FlushPalette(profile);
            return;
        }
        Quiet = false;
        int derivesBefore = MaterialBridge.Derives, publishesBefore = Publishes;
        bool lightDependent = false;
        bool allShared = block == null, prince = false;
        if(profile){U.FrameProfile.Section("draw.head",mark);mark=U.FrameProfile.Now;}
        for (int i = 0; i < surfaceCount; i++)
        {
            var source = i < materials.Length ? materials[i] : null;
            bool standard=MaterialBridge.IsStandard(source?.shader?.name);
            prince |= source?.shader?.name == "CustomOuji";
            bool builtin=standard || source?.shader?.name == "CustomOujiGet";
            bool independent=source!=null && (block!=null || builtin);
            bool shareBuiltin = independent && builtin && block == null && Schedule != null && MaterialBridge.SharesBuiltin;
            lightDependent |= builtin;
            Godot.Material material;
            if (independent || source?.shader?.name == "CustomStandardEmission") allShared = false;
            if (shareBuiltin)
            {
                material = MaterialBridge.BuiltinForLayer(source, renderer, lights, builtinBlock, standard);
                if (profile) { U.FrameProfile.Section("draw.layerMaterial.builtin", mark); mark = U.FrameProfile.Now; }
            }
            else if (independent)
            {
                var light=builtin?Directional(renderer,lights,standard):null;
                var probe=standard?StandardProbe.Secondary(renderer,lights,light):default;
                overrides.TryGetValue(i, out var cached);
                if(profile){U.FrameProfile.Section("draw.lightProbe",mark);mark=U.FrameProfile.Now;}
                overrides[i] = (ShaderMaterial)(material = MaterialBridge.Material(source, block??builtinBlock, cached,light,probe));
                if(profile){U.FrameProfile.Section(block!=null?"draw.ownMaterial.block":"draw.ownMaterial.builtin",mark);mark=U.FrameProfile.Now;}
            }
            else
            {
                material = MeshBridge.Material(source);
                if(profile){U.FrameProfile.Section("draw.sharedMaterial",mark);mark=U.FrameProfile.Now;}
            }
            if (RenderPipelineTrace.Enabled && nextVisible)
            {
                RenderPipelineTrace.Submit("mesh", renderer, mesh.name, source, source?.mainTexture, material);
                if (renderer.gameObject.scene.name == "UI_MainMenu") RenderPipelineTrace.SubmitHub("live", renderer, mesh, i, source, material);
            }
            // A removed/null material must clear the old surface override as well.
            // A resource's RID is stable for its lifetime. Uniform edits still
            // publish above; an unchanged resource needs no native RID query.
            var materialRid=ReferenceEquals(publishedResources[i],material)?publishedMaterials[i]:material?.GetRid()??default;
            if(materialsDirty || publishedMaterials[i]!=materialRid) {RS.InstanceSetSurfaceOverrideMaterial(Instance,i,materialRid);publishedMaterials[i]=materialRid;Publishes++;}
            publishedResources[i]=material;
            if ((!independent || shareBuiltin) && overrides.Remove(i, out var retired)) retired.Dispose();
        }
        // Entries are created only for current surfaces. Retire old indices
        // when the mesh changes, rather than allocate a key list every frame.
        if (overrides.Count > 0 && (changed || surfaceCount != publishedMaterials.Length))
        {
            foreach (var index in new List<int>(overrides.Keys))
                if (index >= surfaceCount)
                { overrides[index].Dispose(); overrides.Remove(index); }
        }
        materialsDirty=false;
        if (prince != leads) { leads = prince; RS.InstanceGeometrySetMaterialOverlay(Instance, prince ? PrinceLead.Overlay(renderer) : default); }
        if (allShared)
        {
            EnsureSurfaceSignature(surfaceCount);
            for (int i = 0; i < surfaceCount; i++)
                RecordSurface(i, i < materials.Length ? materials[i] : null);
            lastEpoch = MaterialBridge.Epoch;
        }
        lastAllShared = allShared;
        // Nothing derived or published, and nothing read that only a visit sees
        // (lights, a block texture's Godot resource): settle until a source changes.
        Quiet = settles && !lightDependent && MaterialBridge.Derives == derivesBefore && Publishes == publishesBefore
            && (block == null || !BlockHasTexture(block));
        if (DrawSchedule.Verify && !Quiet && Godot.Engine.GetProcessFrames() % 600 == 0)
            Godot.GD.Print($"[draw-skip] busy {renderer.name} settles={settles} light={lightDependent} derived={MaterialBridge.Derives - derivesBefore} published={Publishes - publishesBefore} block={block != null} shader={renderer.sharedMaterial?.shader?.name}");
        if (profile) U.FrameProfile.Section("draw.publish", mark);
        FlushPalette(profile);
    }

    void FlushPalette(bool profile)
    {
        if (renderer is U.SkinnedMeshRenderer skin)
        {
            long mark = profile ? U.FrameProfile.Now : 0;
            var nextPalette = SkinnedPalette.Acquire(skin, mesh, palette);
            if (profile) U.FrameProfile.Section("draw.palette", mark);
            if (!ReferenceEquals(nextPalette, palette))
            {
                palette = nextPalette;
                RS.InstanceAttachSkeleton(Instance, palette?.Skeleton ?? default);
            }
        }
    }
    void EnsureSurfaceSignature(int count)
    {
        if (lastSurfaces.Length != count) lastSurfaces = new SurfaceSignature[count];
    }
    void RecordSurface(int index, U.Material source)
    {
        var texture = source?.MainTextureFast;
        lastSurfaces[index] = new SurfaceSignature(source, source?.version ?? 0, texture, texture?.godotTexture);
    }

    static bool BlockHasTexture(U.MaterialPropertyBlock block)
    {
        foreach (var value in block.properties.Values) if (value is U.Texture) return true;
        return false;
    }
    bool lastActive;
    /// Size culling follows the renderer's world scale. Flush applies it; a draw
    /// that is not visited gets it when its transform syncs (DrawSchedule).
    int cullExemptVersion = -1;
    internal void RefreshCull(bool force = false)
    {
        if (!SizeCull.Enabled || mesh == null || !lastActive) return;
        var t = renderer.transform;
        if (!force && t.version == cullVersion && cullExemptVersion == SizeCull.ExemptVersion) return;
        cullVersion = t.version; cullExemptVersion = SizeCull.ExemptVersion;
        // Only what the game's world cameras alone draw is judged; HUD and
        // preview parts sit near their own cameras and are never culled.
        float end = 0;
        if (!SizeCull.Exempt(renderer.gameObject.layer))
        {
            var scale = t.lossyScale;
            end = SizeCull.End(mesh.bounds.extents.magnitude * Math.Max(Math.Abs(scale.x), Math.Max(Math.Abs(scale.y), Math.Abs(scale.z))));
        }
        if (end != cullEnd) { SizeCull.Apply(Instance, end); cullEnd = end; Publishes++; }
    }
    void ReleasePalette()
    {
        if (palette == null) return;
        RS.InstanceAttachSkeleton(Instance, default);
        palette.Release((U.SkinnedMeshRenderer)renderer);
        palette = null;
    }
    // Only the Godot resources outlive the callback. A queue entry owns no
    // gameplay object, transform, shared palette or material watcher.
    internal readonly record struct RetiredResource(Rid Handle, ShaderMaterial Material = null, bool MeshInstance = false)
    {
        internal void Release(ReleaseQueue queue)
        {
            if (queue != null) queue.Add(this);
            else Free();
        }

        internal void Free()
        {
            if (Material != null) Material.Dispose();
            else RS.FreeRid(Handle);
            if (MeshInstance && FrameSpikeRecorder.Active is { } spikes) spikes.MeshInstancesFreed++;
        }
    }

    internal sealed class ReleaseQueue
    {
        readonly Queue<RetiredResource> pending = new();
        readonly ConcurrentQueue<ShaderMaterial> materials = new();
        Task releasing = Task.CompletedTask;
        int eligible;
        long lastPeak;
        static readonly long slice = Stopwatch.Frequency / 500;
        internal bool IsEmpty => pending.Count == 0 && releasing.IsCompleted && materials.IsEmpty;
        internal void Add(RetiredResource resource) => pending.Enqueue(resource);

        internal void Frame()
        {
            if (IsEmpty) return;
            long start = Stopwatch.GetTimestamp();
            long end = start + slice;
            long now = start, peak = 0;
            while (eligible > 0)
            {
                var resource = pending.Dequeue();
                if (resource.Material is { } material) materials.Enqueue(material);
                else resource.Free();
                eligible--;
                long finished = Stopwatch.GetTimestamp();
                peak = Math.Max(peak, finished - now);
                now = finished;
                // Allow room for another native release of the observed cost.
                // At least one old resource always makes progress.
                if (end - now <= Math.Max(peak, lastPeak)) break;
            }
            lastPeak = peak;
            eligible = pending.Count;
            // A single final ShaderMaterial unreference can block for several
            // milliseconds. The instance has already released its surface.
            // Only the unshared native wrapper crosses this thread boundary.
            if (releasing.IsCompleted && !materials.IsEmpty)
            {
                releasing.GetAwaiter().GetResult();
                releasing = Task.Run(ReleaseMaterials);
            }
            if (U.FrameProfile.Enabled) U.FrameProfile.Section("flush.retiredDraws", start);
        }

        void ReleaseMaterials()
        {
            long end = Stopwatch.GetTimestamp() + slice;
            while (materials.TryDequeue(out var material))
            {
                material.Dispose();
                if (Stopwatch.GetTimestamp() >= end) break;
            }
        }

        internal void Drain()
        {
            releasing.GetAwaiter().GetResult();
            while (materials.TryDequeue(out var material)) material.Dispose();
            while (pending.TryDequeue(out var resource)) resource.Free();
            lastPeak = 0;
            eligible = 0;
        }
    }

    public void Dispose() => Dispose(null);

    internal void Dispose(ReleaseQueue queue)
    {
        if (Batch != null) PropBatcher.Leave(this);
        Disposed = true; Quiet = false; Schedule?.Forget(this); CountLayer(-1);
        if (bound)
        {
            renderer.hostWake = null;
            renderer.transform.UnbindHost();
        }
        if (queue != null && visible != false) Hide();
        var skeleton = palette?.RemoveUser((U.SkinnedMeshRenderer)renderer) ?? default;
        palette = null;
        new RetiredResource(Instance, MeshInstance: true).Release(queue);
        if (skeleton.IsValid) new RetiredResource(skeleton).Release(queue);
        foreach (var material in overrides.Values) new RetiredResource(default, material).Release(queue);
        overrides.Clear();
    }
}
