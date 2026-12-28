// SPDX-License-Identifier: MIT
// Parts follow Unity's built-in shaders (MIT, Copyright (c) 2016 Unity Technologies): THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Source-derived custom programs. Of the original stencil passes, the jungle cousin's pair and
/// the Prince's lead over attached props (PrinceLead) are composed; the rest remain separate work.
static partial class MaterialBridge
{
    readonly record struct Variant(int Family, int Cull, bool Alpha, bool Add, bool DepthWrite, U.FilterMode Filter, U.TextureWrapMode Wrap, bool MipZero = false, bool ObjectNormal = false, bool FinalAlphaCutoff = false, bool RawNormal = false, bool Hole = false, bool ParticleSheet = false, bool RenderTarget = false, bool Shadow = false, bool Premultiplied = false, Stencil Stencil = Stencil.None, bool Anisotropic = false, bool AlphaRest = false);
    // Godot compares a pixel's whole stencil value, without Unity's bit masks, so everything that
    // uses it shares one order. Attached props, and what the see-through hole opens, stamp 14, which PrinceLead reads. Ambient occlusion
    // passes over 12, the tutorial's room: GlobalManager returns before it gives that stage its
    // depth-normals mesh, so REROLL's occlusion never sees it.
    enum Stencil { None, Unshaded = UnshadedStamp, JungleBody = 13, Attached = AttachedStamp }
    internal const int UnshadedStamp = 12, AttachedStamp = 14, AttachedPriority = -4; // then PrinceLead, the Prince, ambient occlusion
    static readonly Dictionary<Variant, Shader> shaders = new();
    internal static bool TraceCompiles;
    static readonly HashSet<string> missingGlobals = new();
    static readonly HashSet<U.Material> refreshedMaterials = new();
    static bool publishingFrame;
    // Meshes without a property block get the same built-in light and probe
    // for each source material and Unity layer. Keep the publication with the
    // source's lifetime so a return to the scene can reuse its native material.
    sealed class BuiltinPublication
    {
        internal ShaderMaterial Material;
        internal int Frame;
    }
    static readonly ConditionalWeakTable<U.Material, Dictionary<int, BuiltinPublication>> builtinPublications = new();
    static int builtinFrame;
    readonly record struct Publication(Shader Shader,int Priority,Texture2D Texture,Color Tint,Vector4? VectorTint,Vector2 Scale,Vector2 Offset,bool Cutout,bool RawCutoff,float Cutoff,float Alpha,bool Custom,Vector3 Light,Vector3 Direction,Vector3 Ambient,bool RejectHole,float MipBias,bool AlphaRest);
    sealed class Published {public Publication State;public bool Set;}
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial,Published> publications=new();
    // Materials drawn blended (in depth order), which prop batching leaves alone.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Godot.Material,object> blended=new();
    internal static bool Blended(Godot.Material material)=>material is not ShaderMaterial || blended.TryGetValue(material,out _);
    /// Debug: the published uniform state of a material, if this bridge published it.
    internal static object PublishedState(Godot.Material material) => material is ShaderMaterial shader && publications.TryGetValue(shader,out var p) && p.Set ? p.State : null;
    /// Bumped when anything a shared material's publication reads globally
    /// changed (shader globals, hole state, ambient); renderers that saw the
    /// same epoch and unchanged materials skip their per-surface work.
    internal static int Epoch { get; private set; }
    static int epochGlobals = -1; static bool epochHole; static U.Color epochAmbient; static float epochAmbientIntensity = float.NaN; static Godot.Cubemap epochCube;
    internal static void BeginFrame()
    {
        refreshedMaterials.Clear(); publishingFrame=true;
        builtinFrame++;
        if (onItemPage != OnItemPage) { onItemPage = !onItemPage; Epoch++; }
        if (epochGlobals != U.Shader.globalsVersion || epochHole != PinHoleBridge.Active
            || epochAmbient != U.RenderSettings.ambientLight || epochAmbientIntensity != U.RenderSettings.ambientIntensity
            || epochCube != U.RenderSettings.reflectionCube?.godotCubemap)
        {
            epochCube = U.RenderSettings.reflectionCube?.godotCubemap; // its file may be read late (UnreadFiles)
            epochGlobals = U.Shader.globalsVersion; epochHole = PinHoleBridge.Active;
            epochAmbient = U.RenderSettings.ambientLight; epochAmbientIntensity = U.RenderSettings.ambientIntensity; Epoch++;
        }
    }
    internal static bool SkipsUnchanged => skipUnchanged;
    internal static bool SharesBuiltin => publishingFrame && skipUnchanged;

    internal static ShaderMaterial BuiltinForLayer(U.Material source, U.Renderer renderer, U.Light[] lights,
        U.MaterialPropertyBlock emptyBlock, bool standard)
    {
        var layers = builtinPublications.GetOrCreateValue(source);
        int layer = renderer.gameObject.layer & 31;
        if (standard) layer |= StandardProbe.PointMask(renderer, lights) << 5;
        if (!layers.TryGetValue(layer, out var publication))
            layers.Add(layer, publication = new BuiltinPublication());
        if (publication.Material != null && publication.Frame == builtinFrame) return publication.Material;

        var light = RendererBridge.Directional(renderer, lights, standard);
        var probe = standard ? StandardProbe.Secondary(renderer, lights, light) : default;
        publication.Material = (ShaderMaterial)Material(source, emptyBlock, publication.Material, light, probe);
        publication.Frame = builtinFrame;
        return publication.Material;
    }
    // Detached objects reserve their source/layer publication before
    // activation. The first live draw still reads the actual lights, probe,
    // ambient state and textures, and only updates the uniforms that changed.
    internal static void PrepareBuiltinLayer(U.Material source, int layer)
    {
        if (!skipUnchanged || source?.shader is not { } shader ||
            !IsStandard(shader.name) && shader.name != "CustomOujiGet") return;
        var layers = builtinPublications.GetOrCreateValue(source);
        layer &= 31;
        if (layers.ContainsKey(layer)) return;
        layers.Add(layer, new BuiltinPublication
        {
            Material = (ShaderMaterial)Derive(source, warmBlock, null, null, default, false, preparingBuiltin: true),
            Frame = -1,
        });
    }

    internal static void EndFrame()
    {
        publishingFrame=false; refreshedMaterials.Clear();
    }

    // Requesting the shader RID starts the renderer's compiler workers.
    // Binding a throwaway material here makes the next render wait for its
    // compiled shader, even though the staged scene has nothing to draw yet.
    static readonly U.MaterialPropertyBlock warmBlock = new();
    // The shader cache outlives missions; a material used to warm it may not.
    static readonly ConditionalWeakTable<U.Material, object> warmed = new(), warmedHole = new();
    static readonly object warmMarker = new();
    internal static void Prewarm(U.Material source, bool hole)
    {
        if (source == null || source.shader == null || source.mainTexture is U.RenderTexture) return;
        if (warmed.TryAdd(source, warmMarker)) WarmProgram(source, source.shader.name, source.mainTexture, false);
        if (hole && source.shader.name is "CustomStandard" or "CustomStandardNoShadow" or "CustomStandardCutout" or "CustomBackGroundHole" or "CustomBackGround2" or "MonoHole" && warmedHole.TryAdd(source, warmMarker))
            WarmProgram(source, source.shader.name, source.mainTexture, true);
    }

    internal static void PrewarmAs(U.Material source, string shader, U.Texture texture)
    {
        if (source?.shader != null) WarmProgram(source, shader ?? source.shader.name, texture ?? source.mainTexture, false);
    }

    static void WarmProgram(U.Material source, string name, U.Texture texture, bool hole) =>
        PipelineShader(source, name, texture, hole).GetRid();

    internal static Shader PipelineShader(U.Material source, string name, U.Texture texture, bool hole = false)
    {
        PinHoleBridge.Initialize();
        var key = ShaderVariant(source, name, texture, false, hole, out _, out _);
        return GetShader(key, source, name);
    }

    internal static ShaderMaterial CreateWarmMaterial(U.Material source, string shader, U.Texture texture = null)
    {
        if (source == null || source.shader == null) return null;
        var block = warmBlock;
        if (texture != null) { block = new U.MaterialPropertyBlock(); block.SetTexture("_MainTex", texture); }
        return Derive(source, block, null, null, default, false, warmShader: shader) as ShaderMaterial;
    }
    static ImageTexture white;
    static Texture2D White()
    {
        if (white == null) { var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); image.Fill(Colors.White); white = ImageTexture.CreateFromImage(image); }
        return white;
    }
    static bool Global(string name, out Vector3 result)
    {
        result = default;
        if (!U.Shader.globals.TryGetValue(U.Shader.PropertyToID(name), out var value)) return false;
        if (value is U.Vector4 v) { result = new(v.x, v.y, v.z); return true; }
        if (value is U.Color c) { result = new(c.r, c.g, c.b); return true; }
        return false;
    }
    static float Float(U.Material m, string name, float fallback) => m.properties.ContainsKey(U.Shader.PropertyToID(name)) ? m.GetFloat(name) : fallback;
    static float Uniform(U.Material m, U.MaterialPropertyBlock block, string name, float fallback)
    {
        if (block != null && block.properties.TryGetValue(U.Shader.PropertyToID(name), out var value) && value is float f) return f;
        return Float(m, name, fallback);
    }
    // A shared (non-isolated) material's publication depends only on the
    // material, shader globals, its main texture, the hole state and ambient
    // light. While none changed, skip deriving it again: with one material per
    // prop kind this was most of the per-frame mesh-draw cost (Quest 2 MAS1:
    // about 5.8 of 25 ms). Standard/Emission families read more scene state and
    // always take the full path.
    sealed class SharedStamp
    {
        public int Version, Globals, Queue;
        public object Texture, GodotTexture;
        public U.FilterMode Filter; public U.TextureWrapMode Wrap; public float MipBias;
        // Only a material that rejects the mask draws differently while a hole
        // is open; the rest keep their publication when it opens or closes.
        public bool HoleActive, RejectsHole, ItemPage;
        public U.Color Ambient; public float AmbientIntensity;
        public bool Matches(U.Material source)
        {
            var tex = source.MainTextureFast;
            return Version == source.version && ItemPage == onItemPage && Globals == U.Shader.globalsVersion && ReferenceEquals(Texture, tex)
                && ReferenceEquals(GodotTexture, tex?.godotTexture) && (tex == null || Filter == tex.filterMode && Wrap == tex.wrapMode && MipBias == tex.mipMapBias)
                && (!RejectsHole || HoleActive == PinHoleBridge.Active)
                && Ambient == U.RenderSettings.ambientLight && AmbientIntensity == U.RenderSettings.ambientIntensity;
        }
        public void Record(U.Material source)
        {
            var tex = source.MainTextureFast;
            Version = source.version; ItemPage = onItemPage; Globals = U.Shader.globalsVersion; Texture = tex; GodotTexture = tex?.godotTexture;
            if (tex != null) { Filter = tex.filterMode; Wrap = tex.wrapMode; MipBias = tex.mipMapBias; }
            HoleActive = PinHoleBridge.Active; RejectsHole = PinHoleBridge.RejectsMask(source);
            Ambient = U.RenderSettings.ambientLight; AmbientIntensity = U.RenderSettings.ambientIntensity;
        }
    }
    /// Debug/test: `--no-material-skip` (or launch-args on Android) always takes the full path.
    static readonly bool skipUnchanged = Array.IndexOf(LaunchArgs.Get(), "--no-material-skip") < 0;

    // A renderer's own instance for its property block (props tinted per
    // object, about a hundred in MAS1) depends on the same state as a shared
    // material plus the block's contents; skip deriving it again while none changed.
    sealed class BlockStamp
    {
        public readonly SharedStamp Source = new();
        public U.Material Material; public U.MaterialPropertyBlock Block; public int BlockVersion;
        public object BlockTexture, BlockGodotTexture;
        static readonly int mainTex = U.Shader.PropertyToID("_MainTex");
        static object Texture(U.MaterialPropertyBlock block) => block.properties.TryGetValue(mainTex, out var value) ? value : null;
        public bool Matches(U.Material source, U.MaterialPropertyBlock block)
        {
            if (!ReferenceEquals(Material, source) || !ReferenceEquals(Block, block) || BlockVersion != block.version || !Source.Matches(source)) return false;
            var tex = Texture(block);
            return ReferenceEquals(BlockTexture, tex) && ReferenceEquals(BlockGodotTexture, (tex as U.Texture)?.godotTexture);
        }
        public void Record(U.Material source, U.MaterialPropertyBlock block)
        {
            Material = source; Block = block; BlockVersion = block.version; Source.Record(source);
            var tex = Texture(block); BlockTexture = tex; BlockGodotTexture = (tex as U.Texture)?.godotTexture;
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaderMaterial, BlockStamp> blockStamps = new();

    public static Godot.Material Material(U.Material source, U.MaterialPropertyBlock block = null, ShaderMaterial instance = null, U.Light builtinLight = null, StandardProbe probe = default, bool particleSheet = false)
    {
        if (source == null) return null;
        bool shared = skipUnchanged && block == null && instance == null && builtinLight == null && probe == default && !particleSheet;
        if (shared && source.godotMaterial != null && source.hostStamp is SharedStamp stamp && stamp.Matches(source)) return source.godotMaterial;
        bool blockOnly = skipUnchanged && block != null && builtinLight == null && probe == default && !particleSheet;
        if (blockOnly && instance != null && blockStamps.TryGetValue(instance, out var blockStamp) && blockStamp.Matches(source, block))
        { if (U.FrameProfile.Draws) U.FrameProfile.Section("material.blockSkipped", U.FrameProfile.Now); return instance; }
        var result = Derive(source, block, instance, builtinLight, probe, particleSheet);
        bool simple = !IsStandard(source.shader?.name) && source.shader?.name != "CustomStandardEmission";
        if (shared && result != null && ReferenceEquals(result, source.godotMaterial) && simple)
            ((SharedStamp)(source.hostStamp ??= new SharedStamp())).Record(source);
        if (blockOnly && simple && result is ShaderMaterial own && !ReferenceEquals(own, source.godotMaterial))
            blockStamps.GetOrCreateValue(own).Record(source, block);
        return result;
    }

    /// Materials derived (not reused from a stamp or this frame's publication), for DrawSchedule.
    internal static int Derives;
    static Variant ShaderVariant(U.Material source, string name, U.Texture tex, bool particleSheet, bool warmHole,
        out bool cutout, out bool rejectsHole)
    {
        bool nice = name is "NiceCollectionMono" or "NiceCollectionMono2" or "NiceCollectionMonoTransparent" or "NiceCollectionMonoTransparentAdd";
        bool niceAdd = name == "NiceCollectionMonoTransparentAdd";
        int family = name == "Unlit/Texture" ? 0 : name is "CustomOuji" or "CustomOujiGet" or "CustomOujiTransparent" ? 1
            : nice || name is "KatamariBall" or "KatamariBallTransparent" or "CustomKatamariMono" or "CustomStandard" or "CustomStandardSimple" or "CustomStandardSimpleCutout" or "CustomStandardSimpleWithTransparent" or "CustomStandardNoShadow" or "CustomStandardGet" or "CustomStandardGetTransparent" or "CustomStandardCutout" or "CustomStandardTransparent" or "CustomStandardAdd" or "CustomLight" ? 2
            : name is "CustomBackGround" or "CustomBackGroundHole" or "CustomBackGroundSimple" ? 7 : name == "MonoHole" ? 8 : name is "CustomBackGround2" or "CustomCloud"?9 :name=="JungleInside"?11:name=="Stencil/WriteStencilJungle"?14:name=="KatamariMark"?15
            : name == "CustomParticleAdd" ? 3 : name == "CustomTutorial" ? 5 : name == "KatamariShadow" ? 6 : IsStandard(name)?10:name=="CustomStandardEmission"?12:name=="Particles/Additive"?13:4;
        cutout = name is "NiceCollectionMono" or "NiceCollectionMonoTransparent" or "CustomStandard" or "CustomStandardSimple" or "CustomStandardSimpleCutout" or "CustomStandardGet" or "CustomStandardGetTransparent" or "CustomStandardTransparent" or "CustomStandardAdd" or "CustomBackGroundHole" or "CustomBackGround2" or "CustomCloud" or "MonoHole" or "CustomTutorial" or "CustomStandardCutout"
            || family is 4 or 10 && (name.Contains("Cutout", StringComparison.Ordinal) || source.IsKeywordEnabled("_ALPHATEST_ON"));
        bool additive = family == 3 || niceAdd || name == "CustomStandardAdd" || name.Contains("Additive", StringComparison.Ordinal);
        // One/OneMinusSrcAlpha as it is: these programs do not multiply their colour by alpha.
        bool premultiplied = family == 15;
        bool alpha = family is 1 or 5 or 6 or 9 or 11 or 14 or 15 || additive || nice && name!="NiceCollectionMono2" || name is "CustomStandard" or "CustomStandardSimple" or "CustomStandardSimpleWithTransparent" or "CustomStandardNoShadow" or "CustomStandardGet" or "CustomStandardGetTransparent" or "CustomBackGroundHole";
        // BallTransparent and Background bind their blend factors to material
        // properties. The other named transparent custom passes fix SrcAlpha.
        if (name is "KatamariBallTransparent" or "CustomKatamariMono" or "CustomBackGround" or "CustomBackGroundSimple" or "CustomStandardCutout" or "CustomStandardEmission")
        {
            alpha |= Float(source,"_SrcBlend",1)==5 || Float(source,"_DstBlend",0)!=0;
            // st1's window glass.
            premultiplied = Float(source,"_SrcBlend",1)==1 && Float(source,"_DstBlend",0)==10;
        }
        else if (family is 4 or 10) alpha |= name.Contains("Transparent", StringComparison.OrdinalIgnoreCase) || source.IsKeywordEnabled("_ALPHABLEND_ON") || source.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON") || source.renderQueue>=3000;
        else alpha |= name=="CustomStandardTransparent";
        // Fixed states in CustomOuji and CustomParticleAdd override saved material floats.
        int cull = niceAdd ? 0 : family is 1 or 2 or 5 or 6 or 7 or 8 or 9 or 10 or 12 or 15 ? 2 : family is 3 or 11 or 13 or 14 ? 0 : (int)Float(source, "_Cull", 2);
        bool depth = niceAdd || family is 3 or 6 or 11 or 13 or 14 or 15 ? false : nice || name is "CustomOujiGet" or "CustomOujiTransparent" or "CustomStandard" or "CustomStandardSimple" or "CustomStandardSimpleCutout" or "CustomStandardSimpleWithTransparent" or "CustomStandardGet" or "CustomStandardGetTransparent" or "CustomStandardAdd" or "CustomBackGroundHole" or "CustomBackGround2" or "CustomCloud" or "CustomLight" ? true : Float(source, "_ZWrite", family is 1 or 2 or 5 ? 1 : alpha ? 0 : 1) != 0;
        var key = new Variant(family, cull, alpha, additive, depth, tex?.filterMode ?? U.FilterMode.Bilinear, tex?.wrapMode ?? U.TextureWrapMode.Repeat,
            nice && name!="NiceCollectionMono2" || name is "CustomStandard" or "CustomStandardGet" or "CustomBackGround2", family==1 || name=="CustomBackGroundSimple", name is "KatamariBallTransparent" or "CustomKatamariMono", name=="CustomKatamariMono");
        key=key with {ParticleSheet=particleSheet,RenderTarget=tex is U.RenderTexture,Anisotropic=TextureFiltering.Anisotropic(tex),Shadow=GroundShadow.Receives(family,name,additive),Premultiplied=premultiplied,
            Stencil=family==11||family==14?Stencil.JungleBody:name=="CustomStandardGet"?Stencil.Attached:name=="CustomTutorial"?Stencil.Unshaded:Stencil.None};
        // The see-through hole test ends in discard, which costs Apple GPUs their
        // hidden-surface removal; compile it only into rejecting materials, and
        // only while a hole mask is active.
        rejectsHole = PinHoleBridge.RejectsMask(source);
        if (rejectsHole && PinHoleBridge.Active || warmHole) key = key with { Hole = true, Stencil = Stencil.Attached }; // PrinceLead: he shows through it
        return key;
    }

    static Shader GetShader(Variant key, U.Material source, string name)
    {
        if (!shaders.TryGetValue(key, out var shader))
        {
            shaders[key] = shader = new Shader { Code = Program(key) };
            if (TraceCompiles) GD.Print($"[hitch] shader variant {shaders.Count} ({name}) {key} material {source.name} frame {Engine.GetProcessFrames()}");
        }
        return shader;
    }

    static Godot.Material Derive(U.Material source, U.MaterialPropertyBlock block, ShaderMaterial instance, U.Light builtinLight, StandardProbe probe, bool particleSheet, string warmShader = null, bool preparingBuiltin = false)
    {
        PinHoleBridge.Initialize();
        // Shared uniforms are identical for every renderer within this flush.
        // Property blocks still publish their isolated instance on every draw.
        if (publishingFrame && block == null && builtinLight==null && probe==default && !refreshedMaterials.Add(source) && source.godotMaterial != null) return source.godotMaterial;
        Derives++;
        string name = warmShader ?? source.shader?.name ?? "";
        var tex = source.mainTexture;
        if (block != null && block.properties.TryGetValue(U.Shader.PropertyToID("_MainTex"), out var texture)) tex = texture as U.Texture;
        var key = ShaderVariant(source, name, tex, particleSheet, false, out bool cutout, out bool rejectsHole);
        int family = key.Family;
        var shader = GetShader(key, source, name);
        bool isolated=block!=null || builtinLight!=null || probe!=default;
        var material = !isolated ? source.godotMaterial as ShaderMaterial ?? new ShaderMaterial() : instance ?? new ShaderMaterial();
        if (!isolated) source.godotMaterial = material;
        // Unity's queue comes from the shader tag when the material saves -1.
        // Blended geometry still belongs before Transparent; +1 distinguishes
        // attached props and the Prince's fading pass within those groups.
        int queue=source.renderQueue>=0?source.renderQueue:name switch
        {
            "CustomStandardSimple" or "CustomStandardSimpleCutout" or "CustomStandardNoShadow" or "CustomStandardGet"=>2001,
            "CustomStandardCutout" or "Stencil/WriteStencilJungle"=>2450,
            "CustomOujiTransparent"=>3001,
            "NiceCollectionMono2" or "NiceCollectionMonoTransparent" or "NiceCollectionMonoTransparentAdd" or "CustomStandardTransparent" or "CustomStandardSimpleWithTransparent" or "CustomStandardGetTransparent" or "KatamariBallTransparent" or "CustomKatamariMono" or "CustomCloud" or "JungleInside" or "CustomStandardAdd"=>3000,
            _=>family is 3 or 6 or 13 or 15?3000:family==4 && key.Alpha?3000:2000
        };
        // As in REROLL's queues: the scenery, what is stuck to the ball, the Prince (PrinceLead), ambient
        // occlusion (-1), and only then particles, sprites (their sorting order) and Transparent.
        // A prop that opens for the hole is queued at 3000, after the Prince: here it stays before him, for his lead.
        int priority=key.Hole && queue>=3000?AttachedPriority-1:queue>=3000?Math.Clamp(queue-3000+64,64,127):key.Stencil switch
        { Stencil.Attached=>AttachedPriority, Stencil.JungleBody=>-1, _=>name=="CustomOuji"?AttachedPriority+2:Math.Clamp(queue-2100,-128,AttachedPriority-1) };
        var tint = MeshBridge.Color(source.color);
        Vector4? vectorTint = null;
        if (block != null && block.properties.TryGetValue(U.Shader.PropertyToID("_Color"), out var overrideColor))
        {
            if (overrideColor is U.Color colorValue) tint = MeshBridge.Color(colorValue);
            else if (overrideColor is U.Vector4 vectorValue)
            { tint=default; vectorTint=new Vector4(vectorValue.x, vectorValue.y, vectorValue.z, vectorValue.w); }
        }
        if(family==13) {tint=default;vectorTint=ParticleMaterialPublication.LegacyAdditiveTint(source,block);}
        var uvScale = new Vector2(source.mainTextureScale.x, source.mainTextureScale.y);
        var uvOffset = new Vector2(source.mainTextureOffset.x, source.mainTextureOffset.y);
        if (block != null && block.properties.TryGetValue(U.Shader.PropertyToID("_MainTex_ST"), out var st) && st is U.Vector4 uvTransform)
        { uvScale = new Vector2(uvTransform.x, uvTransform.y); uvOffset = new Vector2(uvTransform.z, uvTransform.w); }
        // The shaders of props seen from afar have no _Cutoff property: their programs compare with 0, whatever the
        // material has saved from the shader it was made for.
        float cutoff=name == "CustomTutorial" ? .0001f : (name is "CustomStandardSimple" or "CustomStandardSimpleCutout" ? 0 : Uniform(source, block, "_Cutoff", .5f)) + (name is "NiceCollectionMonoTransparent" or "CustomStandardCutout" or "CustomStandardSimpleCutout" or "CustomStandardTransparent" or "CustomStandardAdd" or "CustomStandardGet" or "CustomStandardGetTransparent" or "CustomBackGround2" or "CustomCloud" ? .0001f : name is "NiceCollectionMono" or "CustomStandard" or "CustomStandardSimple" ? .000001f : 0);
        float alphaRatio=name is "CustomStandardTransparent" or "CustomStandardGetTransparent" or "CustomOujiTransparent" or "KatamariBallTransparent" or "CustomStandardAdd" or "CustomStandardGet" ? Uniform(source, block, "_AlphaRatio", 1) : 1;
        bool light = Global("g_dirLightColor", out var color);
        bool direction = Global(family == 1 ? "g_uniLightPosition" : "g_dirLightPosition", out var vector);
        if (name == "CustomOujiGet") light = Global("_LightColor0", out color);
        if (name == "CustomStandardAdd") { light = Global("_LightColor0",out color); direction = Global("_WorldSpaceLightPos0",out vector); }
        if (family==10) {light=Global("_LightColor0",out color);direction=Global("_WorldSpaceLightPos0",out vector);}
        if(builtinLight!=null && (IsStandard(name) || name == "CustomOujiGet"))
        {
            // Built-in engine light colors are linear in this source project;
            // GameManager's custom SetGlobalVector colors deliberately are not.
            var linear=MeshBridge.Color(builtinLight.color).SrgbToLinear();
            color=new Vector3(linear.R,linear.G,linear.B)*builtinLight.intensity;light=true;
            if(IsStandard(name)) {var sourceDirection=-builtinLight.transform.forward;vector=new Vector3(sourceDirection.x,sourceDirection.y,sourceDirection.z);direction=true;}
        }
        // The untagged pass gets no ForwardBase light selection. Its formula
        // still evaluates the ambient term when either light register is absent.
        // CustomOuji's lights are shader globals. The game sets them only when a mission starts,
        // and an unset global reads zero, which leaves the formula's 0.8 of the texture.
        bool custom = name == "CustomStandardAdd" || family == 1 || light && direction;
        // MonoHole uses built-in light registers, not GameManager's custom
        // vectors. Retain the known ambient if no eligible draw light exists.
        if (family==8) { color=Vector3.Zero;vector=Vector3.Zero;custom=true; }
        if (!preparingBuiltin && family == 2 && !custom && missingGlobals.Add(name))
            GD.Print($"RENDER_APPROXIMATION {name}: source light registers absent; retaining flat RGB, source alpha/depth state.");
        // Serialized ambient is available; Unity's exact built-in ambient register
        // conversion has not been captured, so this remains an explicit limitation.
        var ambient = MeshBridge.Color(U.RenderSettings.ambientLight).SrgbToLinear();
        if (!preparingBuiltin) TargetSkip.Sampled(tex);
        var state=new Publication(shader,priority,tex?.godotTexture??White(),tint,vectorTint,uvScale,uvOffset,cutout,name is "NiceCollectionMonoTransparent" or "CustomStandardTransparent" or "CustomBackGround2" or "CustomCloud",cutoff,alphaRatio,custom,color,vector,new Vector3(ambient.R,ambient.G,ambient.B)*(.5f*U.RenderSettings.ambientIntensity),rejectsHole,tex?.mipMapBias??0,onItemPage && key is {Family:2,Alpha:true,Add:false,Premultiplied:false});
        if(key.Alpha || key.Add) blended.AddOrUpdate(material,null); else blended.Remove(material);
        if(family==10) PublishStandard(material,source,block,probe,preparingBuiltin);
        if(family is 10 or 12) PublishEmission(material,source,block,preparingBuiltin);
        var published=publications.GetOrCreateValue(material);
        if(published.Set && published.State==state) return material;
        var old=published.State;bool first=!published.Set || old.Shader!=state.Shader;
        if(first || old.Shader!=state.Shader) material.Shader=state.Shader;
        if(first || old.Priority!=state.Priority) material.RenderPriority=state.Priority;
        if(first || old.Texture!=state.Texture) material.SetTexture(ShaderUniforms.MainTexture,state.Texture);
        if(first || old.Tint!=state.Tint || old.VectorTint!=state.VectorTint)
        {
            if(state.VectorTint is {} value) material.SetShaderParameter(ShaderUniforms.Tint,value);
            else material.SetShaderParameter(ShaderUniforms.Tint,state.Tint);
        }
        if(first || old.Scale!=state.Scale) material.SetShaderParameter(ShaderUniforms.UvScale,state.Scale);
        if(first || old.Offset!=state.Offset) material.SetShaderParameter(ShaderUniforms.UvOffset,state.Offset);
        if(first || old.MipBias!=state.MipBias) material.SetShaderParameter(ShaderUniforms.MainTextureMipBias,state.MipBias);
        if(first || old.Cutout!=state.Cutout) material.SetShaderParameter(ShaderUniforms.Cutout,state.Cutout);
        if(first || old.RawCutoff!=state.RawCutoff) material.SetShaderParameter(ShaderUniforms.CutoffRawAlpha,state.RawCutoff);
        if(first || old.Cutoff!=state.Cutoff) material.SetShaderParameter(ShaderUniforms.Cutoff,state.Cutoff);
        if(first || old.Alpha!=state.Alpha) material.SetShaderParameter(ShaderUniforms.AlphaRatio,state.Alpha);
        if(first || old.Custom!=state.Custom) material.SetShaderParameter(ShaderUniforms.CustomLightBound,state.Custom);
        if(first || old.Light!=state.Light) material.SetShaderParameter(ShaderUniforms.SourceLight,state.Light);
        if(first || old.Direction!=state.Direction) material.SetShaderParameter(ShaderUniforms.SourceDirection,state.Direction);
        if(first || old.Ambient!=state.Ambient) material.SetShaderParameter(ShaderUniforms.SourceAmbient,state.Ambient);
        if(first || old.RejectHole!=state.RejectHole) material.SetShaderParameter(ShaderUniforms.RejectHole,state.RejectHole);
        published.State=state;published.Set=true;
        // Also gone again when the page is left: a mission can show the same material.
        if(state.AlphaRest) material.NextPass=AlphaRest(key,state,source,name,material.NextPass as ShaderMaterial);
        else if(old.AlphaRest) material.NextPass=null;
        return material;
    }
    static string Program(Variant v)
    {
        string blend = v.AlphaRest ? "blend_sub" : v.Add ? "blend_add" : v.Premultiplied ? "blend_premul_alpha" : "blend_mix";
        string cull = v.Cull == 0 ? "cull_disabled" : v.Cull == 1 ? "cull_front" : "cull_back";
        string filter = TextureFiltering.Hint(v.Filter, v.Anisotropic);
        string wrap = v.Wrap == U.TextureWrapMode.Clamp ? "repeat_disable" : "repeat_enable";
        string alpha = v.Alpha ? "ALPHA = result.a;" : "";
        // The formulas follow REROLL's own compiled shaders, such as CustomStandardCutout.
        string formula = v.Family switch
        {
            0 => "vec4 result = vec4(sampled.rgb, 1.0);",
            1 => "vec4 result = vec4(sampled.rgb * tint.rgb, sampled.a * alpha_ratio); if (custom_light_bound) result.rgb = sampled.rgb * (0.8 * tint.rgb + 0.2 * source_light * max(dot(source_normal, source_direction), 0.0));",
            2 => "vec4 result = sampled * tint; result.a *= alpha_ratio; if (custom_light_bound) result.rgb = sampled.rgb * source_light * max(dot(source_normal, source_direction), 0.0) + 2.0 * sampled.rgb * tint.rgb * source_ambient;",
            7 => "vec4 result = sampled * tint; if (custom_light_bound) result.rgb = sampled.rgb * source_light * clamp(dot(source_normal, source_direction), 0.0, 1.0) + 2.0 * sampled.rgb * tint.rgb * source_ambient;",
            8 => "vec4 result = sampled * tint; result.rgb = 2.0 * sampled.rgb * tint.rgb * source_ambient;",
            9 => "vec4 result = sampled;",
            10 => StandardFragment,
            // JungleInside: Blend One Zero, ZTest off, only where the body stamped 13.
            11 => "vec4 result = vec4(sampled.rgb, 1.0);",
            // KatamariMark, over a submerged katamari: ZTest off, One/OneMinusSrcAlpha, no tint.
            15 => "if (sampled.a < 0.01) discard; vec4 result = sampled;",
            // WriteStencilJungle: ColorMask 0; it only stamps stencil 13 (ZTest LEqual).
            14 => "vec4 result = vec4(0.0);",
            // Shader250: _Color/AlphaRatio ignored. Its colour can pass 1 (the hub's thick
            // clouds): the write below limits it before the blend scales it by alpha.
            13 => "vec4 result = 2.0 * sampled * COLOR * tint; result.a = clamp(result.a,0.0,1.0);",
            // Its emission is recovered independently. Full vertex BRDF remains
            // approximate until the original unexposed _SpecColor is resolved.
            12 => "vec4 result = vec4(sampled.rgb * tint.rgb, 1.0);",
            3 => "vec4 result = sampled * clamp(COLOR, vec4(0.0), vec4(1.0));",
            5 => "vec4 result = vec4(sampled.rgb * (vec3(1.0) + tint.rgb), sampled.a * tint.a);",
            // KatamariShadow: discard where the Light texture's red is ~0,
            // then float4(t.rgb, t.r) * _Color (recovered fragment program).
            6 => "if (sampled.r - 0.0001 < 0.0) discard; vec4 result = vec4(sampled.rgb, sampled.r) * tint;",
            _ => "vec4 result = sampled * tint;"
        };
        return $$"""
shader_type spatial;
render_mode unshaded, {{blend}}, {{cull}}, {{(v.DepthWrite && !v.AlphaRest ? "depth_draw_always" : "depth_draw_never")}}{{(v.DepthWrite && v.Alpha && !v.AlphaRest && !v.Add ? ", depth_prepass_alpha" : "")}}{{(v.Family is 11 or 15?", depth_test_disabled":"")}};
{{(v.Stencil==Stencil.None?"":v.Family==11?"stencil_mode read, compare_equal, 13;":$"stencil_mode write, compare_always, {(int)v.Stencil};")}}
uniform sampler2D main_texture : source_color, {{filter}}, {{wrap}};
uniform float main_texture_mip_bias=0.0;
uniform vec4 tint = vec4(1.0);
uniform vec2 uv_scale = vec2(1.0);
uniform vec2 uv_offset = vec2(0.0);
uniform bool cutout = false;
uniform float cutoff = 0.5;
uniform bool cutoff_raw_alpha = false;
uniform float alpha_ratio = 1.0;
uniform bool custom_light_bound = false;
uniform vec3 source_light;
uniform vec3 source_direction;
uniform vec3 source_ambient;
varying vec3 source_normal;
{{(v.ParticleSheet?"uniform vec2 tile_size=vec2(1.0); varying vec2 source_particle_uv;":"")}}
{{(v.Family==10?StandardUniforms:"")}}
{{(v.Family is 10 or 12?EmissionUniforms:"")}}
{{PinHoleBridge.Uniforms}}{{(v.Hole?PinHoleBridge.BallUniform:"")}}
{{(v.Shadow?GroundShadow.Uniforms:"")}}
void vertex() {
    {{(v.ParticleSheet?"source_particle_uv=UV * tile_size + INSTANCE_CUSTOM.xy;":"")}}
    hole_world_position=(MODEL_MATRIX*vec4(VERTEX,1.0)).xyz;
    vec3 n = {{(v.RawNormal ? "NORMAL" : v.ObjectNormal ? "normalize(NORMAL)" : "normalize(MODEL_NORMAL_MATRIX * NORMAL)")}};
    source_normal = vec3(n.x, n.y, -n.z);
    {{(v.Family==10?"vec3 eye = hole_world_position - CAMERA_POSITION_WORLD; source_eye = vec3(eye.x, eye.y, -eye.z);":"")}}
    {{(v.Family==10?"vec4 sh_b = source_normal.xyzz * source_normal.yzzx; source_sh_l2 = vec3(dot(source_sh_br,sh_b),dot(source_sh_bg,sh_b),dot(source_sh_bb,sh_b)) + source_sh_c * (source_normal.x*source_normal.x-source_normal.y*source_normal.y) + source_point_light(source_point0,source_point_color0,hole_world_position,n) + source_point_light(source_point1,source_point_color1,hole_world_position,n);":"")}}
}
void fragment() {
    {{(v.Hole ? PinHoleBridge.Fragment : "")}}
    vec2 unwrapped_coord = {{(v.ParticleSheet?"source_particle_uv * uv_scale + uv_offset":v.Family==11?"UV":v.Family==15?"vec2(1.0 - UV.x, UV.y)":"UV * uv_scale + uv_offset")}};
    vec2 coord = unwrapped_coord;
    {{(v.Wrap == U.TextureWrapMode.Mirror ? "coord = vec2(1.0) - abs(mod(coord, vec2(2.0)) - vec2(1.0));" : "")}}
    // Unity images are bottom-row-first; Godot render targets and Blit
    // snapshots are top-row-first. Convert after ST without changing the
    // coordinates used by ordinary auxiliary maps on the same material.
    vec2 main_coord = {{(v.RenderTarget ? "vec2(coord.x, 1.0 - coord.y)" : "coord")}};
    vec4 sampled = {{(v.MipZero ? "textureLod(main_texture, main_coord, 0.0)" : TextureFiltering.Sample(v.Filter,"main_coord",v.RenderTarget?"vec2(unwrapped_coord.x, 1.0 - unwrapped_coord.y)":"unwrapped_coord","main_texture_mip_bias",v.Anisotropic))}};
    {{formula}}
    {{(v.Family is 10 or 12?EmissionFragment:"")}}
    {{(v.FinalAlphaCutoff ? "if (result.a < 0.0001) discard;" : "")}}
    if (cutout && (cutoff_raw_alpha ? sampled.a : sampled.a * tint.a) < cutoff) discard;
    {{(v.Shadow?GroundShadow.Fragment:"")}}
    // REROLL draws every camera into an 8-bit target (GraphicsSettings useHDR is off in all
    // tiers), which limits what a program returns to 1 before the blend and before ambient occlusion.
    ALBEDO = clamp(result.rgb, vec3(0.0), vec3(1.0));
    {{alpha}}{{(v.AlphaRest ? "\n    ALBEDO = vec3(0.0); ALPHA = sqrt(clamp(result.a * (1.0 - result.a), 0.0, 1.0));" : "")}}
}
""";
    }
}
