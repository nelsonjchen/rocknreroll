// SPDX-License-Identifier: MIT
// Parts follow Unity's built-in shaders (MIT, Copyright (c) 2016 Unity Technologies): THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

/// Typed particle state is exposed through the original Get/SetParticles API;
/// a MultiMesh batches the camera-facing quads for every original camera.
sealed partial class ParticleBridge : IDisposable
{
    readonly U.ParticleSystem system;
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); trails?.UseScenario(s); }
    internal Rid Scenario => scenarioNow;
    bool? publishedVisible;
    uint? publishedLayer;
    readonly MultiMesh mesh;
    int publishedCount=-1;
    Aabb? publishedBounds;
    // Every billboard emitter draws the same unit quad; share one mesh resource
    // instead of creating (and uploading) a copy per emitter at scene load.
    static readonly QuadMesh quad=new() {Size=Vector2.One};
    readonly ShaderMaterial material=new();
    ParticleMaterialPublication materialPublication;
    readonly List<(float Time,U.MinMaxCurve Count,int Cycles,float Interval)> bursts=new();
    readonly Random random;
    U.MinMaxCurve sizeCurve=1,frameCurve=0;
    U.MinMaxCurve sheetStartFrame=0;
    U.MinMaxCurve startSizeY=1,startSizeZ=1,rotationX=0,rotationY=0,sizeY=1,sizeZ=1;
    bool size3D,rotation3D,separateSize;
    float flipRotation;
    bool rotationEnabled,separateRotation;
    U.MinMaxCurve angularX=0,angularY=0,angularZ=0;
    U.Vector3 simulationGravity;
    float coneLength,publishedMaxSize=float.NaN,publishedMinSize;
    bool tumbles,publishedTumbling;
    int publishedSortingOrder=int.MinValue;
    static readonly StringName maxParticleSizeName=new("max_particle_size"),minParticleSizeName=new("min_particle_size"),tumblingName=new("tumbling");
    bool coneShape,boxShape,sphereShape,hemisphereShape,circleShape,circleBurstSpread;
    int boxType;
    float sphericalDirection,randomDirection,randomPosition;
    bool velocityEnabled,velocityWorld;
    U.MinMaxCurve velocityX=0,velocityY=0,velocityZ=0,velocitySpeed=1;
    float coneRadius,coneThickness,coneAngle;
    U.Matrix4x4 shapeTransform=U.Matrix4x4.identity;
    U.Quaternion shapeRotation=U.Quaternion.identity;
    Godot.Mesh publishedMesh;
    float[] instanceBuffer=Array.Empty<float>();
    bool bulkOnly;
    U.MinMaxGradient colorCurve;
    bool sizeEnabled,colorEnabled,sheetEnabled,singleRow,randomRow;
    int tilesX=1,tilesY=1,row,revision=-1,prewarmRevision=-1,capacity;
    float publishedTime,emissionFraction,sheetCycles=1;
    static readonly Dictionary<(int Family,U.TextureWrapMode Wrap,U.FilterMode Filter,bool DisplaySpace),Shader> shaders=new();
    static Shader ShaderFor(U.Material source,U.Texture texture,bool displaySpace=false)
    {
        string name=source?.shader?.name;
        int family=name=="CustomParticle"?5:name=="CustomParticleAdd"?6:name=="Particles/Additive"?3:name=="Particles/Alpha Blended Premultiply"?2:name=="Particles/Additive (Soft)"?4:name=="Mobile/Particles/Additive2"?7
            :name?.Contains("Add",StringComparison.Ordinal)==true?1:0;
        var key=(family,ParticleTextureAddress.Mode(texture),TextureFiltering.Mode(texture),displaySpace && family is 1 or 3 or 6 or 7);
        if(!shaders.TryGetValue(key,out var shader))
            shaders[key]=shader=new Shader {Code=family==5?LitParticleProgram(key.Item2,key.Item3):
                Program(family is 1 or 2 or 3 or 4 or 6 or 7?"blend_premul_alpha":"blend_mix",key.Item2,key.Item3,
                    family==2,family==3,family is 1 or 3 or 6 or 7,key.Item4,family==4,family==6,family==7)};
        return shader;
    }

    static int RenderMode(U.ParticleSystemRenderer renderer) =>
        renderer.source is JsonElement data ? (int)F(data, "m_RenderMode") : 0;

    static U.Texture ParticleTexture(U.ParticleSystemRenderer renderer, U.Material source)
    {
        if (source?.shader?.name == "Particles/Additive" && renderer.propertyBlock is { } block &&
            block.properties.TryGetValue(U.Shader.PropertyToID("_MainTex"), out var texture))
            return texture as U.Texture;
        return source?.mainTexture;
    }

    internal static void PrepareShader(U.ParticleSystemRenderer renderer)
    {
        var source = renderer.sharedMaterial;
        int mode = RenderMode(renderer);
        if (mode is < 0 or > 4 || mode == 4 && source?.shader?.name == "CustomStandardEmission") return;
        BillboardShader(renderer, source, ParticleTexture(renderer, source)).GetRid();
    }

    static Shader BillboardShader(U.ParticleSystemRenderer renderer, U.Material source, U.Texture texture) =>
        ShaderFor(source, texture, !NativeRenderHost.LinearUi && renderer.GetComponentInParent<U.Canvas>() != null);

    internal static void PreparePipeline(U.ParticleSystemRenderer renderer, RenderPipelineWarm warm)
    {
        int mode = RenderMode(renderer);
        if (mode is < 0 or > 4) return;
        var source = renderer.sharedMaterial;
        // The opaque particle-sheet material is published by MaterialBridge
        // instead of this billboard shader.
        if (mode == 4 && source?.shader?.name == "CustomStandardEmission") return;
        long mark = U.FrameProfile.Enabled ? U.FrameProfile.Now : 0;
        var geometry = mode == 4 ? renderer.mesh ? MeshBridge.Build(renderer.mesh, warm: true) : null : quad;
        if (geometry == null) return;
        if (mark != 0) { U.FrameProfile.Section("warm.particleMesh", mark); mark = U.FrameProfile.Now; }
        var texture = ParticleTexture(renderer, source);
        if (mark != 0) { U.FrameProfile.Section("warm.particleTexture", mark); mark = U.FrameProfile.Now; }
        var shader = BillboardShader(renderer, source, texture);
        if (mark != 0) U.FrameProfile.Section("warm.particleShader", mark);
        if (!warm.Claim(shader, geometry, instanced: true)) return;
        var batch = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            UseCustomData = true,
            Mesh = geometry,
            InstanceCount = 1,
        };
        var material = new ShaderMaterial();
        new ParticleMaterialPublication().Bind(material, shader, texture?.godotTexture ?? U.Texture2D.whiteTexture.godotTexture);
        warm.Submit(batch.GetRid(), batch, material);
        if (RenderPipelineTrace.Enabled)
            RenderPipelineTrace.Submit("warm-particle", renderer, mode == 4 ? renderer.mesh.name : "billboard", source, texture, material);
    }
    static readonly HashSet<object> unsupportedSources=new();
    static readonly HashSet<object> unsupportedRenderSources=new();
    readonly bool supported=true;
    readonly ParticleTrails trails;
    bool? onCanvas;
    static string Program(string blend,U.TextureWrapMode wrap,U.FilterMode filter,bool premultiplyVertexAlpha,bool legacyAdditive,bool additive,bool displaySpace,bool soft,bool customAdditive,bool coreAdditive)=>$$"""
shader_type spatial;
render_mode unshaded, {{blend}}, cull_disabled, depth_draw_never;
uniform sampler2D main_texture : source_color, {{TextureFiltering.Hint(filter)}}, {{ParticleTextureAddress.Hint(wrap)}};
uniform vec2 tile_size=vec2(1.0);
{{(legacyAdditive?"uniform vec4 legacy_tint=vec4(1.0);":"")}}
{{(coreAdditive?"uniform vec4 core_color=vec4(1.0);":"")}}
{{(legacyAdditive || customAdditive || coreAdditive?"uniform vec2 uv_scale=vec2(1.0); uniform vec2 uv_offset=vec2(0.0);":"")}}
uniform int alignment=0;
uniform bool mesh_mode=false;
uniform int particle_render_mode=0;
uniform float max_particle_size=0.5;
uniform float min_particle_size=0.0;
uniform bool tumbling=false;
uniform vec3 mesh_pivot=vec3(0.0);
// A billboard's larger side stays between Min and Max Particle Size, fractions of
// the viewport's larger side; both sides change together.
float size_limit(vec2 size,mat4 projection,float depth) {
    float viewport_fraction=max(size.x,size.y)*min(abs(projection[0][0]),abs(projection[1][1]))/max(abs(depth),1e-6)*0.5;
    viewport_fraction=max(viewport_fraction,1e-6);
    return min(max(viewport_fraction,min_particle_size),max_particle_size)/viewport_fraction;
}
void vertex() {
    UV=(mesh_mode?UV:vec2(UV.x,1.0-UV.y))*tile_size+INSTANCE_CUSTOM.xy;
    {{(legacyAdditive || customAdditive || coreAdditive?"UV=UV*uv_scale+uv_offset;":"")}}
    float angle=INSTANCE_CUSTOM.z;
    // Billboards offset by the renderer pivot (in particle sizes), scale to the particle
    // size, then spin: the HUD combo beams (Ef_Chain06: 100x10, pivot x -0.18) start at
    // the Prince and fan out at 40-70 degrees. Spinning before a non-uniform scale
    // flattened them to horizontal lines.
    mat2 spin=mat2(vec2(cos(angle),sin(angle)),vec2(-sin(angle),cos(angle)));
    vec2 local_corner=VERTEX.xy+(mesh_mode?vec2(0.0):mesh_pivot.xy);
    if(mesh_mode && alignment==3) {
        vec3 center=MODEL_MATRIX[3].xyz;
        vec3 forward=center-INV_VIEW_MATRIX[3].xyz;
        if(dot(forward,forward)<0.000001) forward=-INV_VIEW_MATRIX[2].xyz;
        forward=normalize(forward);
        vec3 right=cross(forward,INV_VIEW_MATRIX[1].xyz);
        if(dot(right,right)<0.000001) right=INV_VIEW_MATRIX[0].xyz;
        right=normalize(right);
        vec3 up=cross(right,forward);
        mat3 facing=mat3(right,up,-forward);
        POSITION=PROJECTION_MATRIX*VIEW_MATRIX*vec4(center+facing*mat3(MODEL_MATRIX)*(VERTEX+mesh_pivot),1.0);
    } else if(particle_render_mode==1 && !mesh_mode) {
        // Stretch along the 3D velocity. Each end has its own depth and
        // therefore a different perspective scale.
        vec3 center=MODELVIEW_MATRIX[3].xyz;
        vec3 stretch=(MODELVIEW_MATRIX*vec4(0.0,1.0,0.0,0.0)).xyz;
        float width=length((MODELVIEW_MATRIX*vec4(1.0,0.0,0.0,0.0)).xyz);
        vec3 eye=PROJECTION_MATRIX[3][3]==0.0?center:vec3(0.0,0.0,-1.0);
        vec3 across=cross(stretch,eye);
        across=dot(across,across)>1e-12?normalize(across):vec3(1.0,0.0,0.0);
        POSITION=PROJECTION_MATRIX*vec4(center+across*local_corner.x*width+stretch*local_corner.y,1.0);
    } else if(particle_render_mode==2 || particle_render_mode==3) {
        vec3 right=vec3(1.0,0.0,0.0);
        vec3 up=vec3(0.0,0.0,-1.0);
        if(particle_render_mode==3) {
            // Upright billboards retain world Y while following camera yaw.
            // Use its optical basis, independently for each rendering camera.
            right=vec3(INV_VIEW_MATRIX[2].z,0.0,-INV_VIEW_MATRIX[2].x);
            if(dot(right,right)<0.000001) right=vec3(INV_VIEW_MATRIX[0].x,0.0,INV_VIEW_MATRIX[0].z);
            right=normalize(right);up=vec3(0.0,1.0,0.0);
        }
        vec3 center=MODEL_MATRIX[3].xyz;
        vec2 size=vec2(length(MODEL_MATRIX[0].xyz),length(MODEL_MATRIX[1].xyz));
        // Unity builds these quads from corners on a circle: each lies half the
        // (limited) size from the middle, so the sides are size/sqrt(2). View
        // billboards and stretched ones are drawn at full size.
        float drawn=size_limit(size,PROJECTION_MATRIX,(PROJECTION_MATRIX*VIEW_MATRIX*vec4(center,1.0)).w)*0.70710678;
        vec2 corner=spin*((VERTEX.xy*drawn+mesh_pivot.xy)*size);
        POSITION=PROJECTION_MATRIX*VIEW_MATRIX*vec4(center+right*corner.x+up*corner.y,1.0);
    } else if(tumbling) {
        // The instance's basis is the piece's own, already turned and sized, in view axes.
        vec4 center=MODELVIEW_MATRIX*vec4(0.0,0.0,0.0,1.0);
        vec2 size=vec2(length(MODEL_MATRIX[0].xyz),length(MODEL_MATRIX[1].xyz));
        float limit=size_limit(size,PROJECTION_MATRIX,(PROJECTION_MATRIX*center).w);
        center.xyz+=mat3(MODEL_MATRIX)*vec3(VERTEX.xy*limit+mesh_pivot.xy,0.0);
        POSITION=PROJECTION_MATRIX*center;
    } else if(mesh_mode && alignment==0) {
        // View: turned about this camera's own axes (the wind round a dashing katamari, the star of a crash).
        POSITION=PROJECTION_MATRIX*vec4((VIEW_MATRIX*vec4(MODEL_MATRIX[3].xyz,1.0)).xyz+mat3(MODEL_MATRIX)*VERTEX,1.0);
    } else if(alignment==2 || mesh_mode) {
        POSITION=PROJECTION_MATRIX*MODELVIEW_MATRIX*vec4(VERTEX,1.0);
    } else {
        vec4 center=MODELVIEW_MATRIX*vec4(0.0,0.0,0.0,1.0);
        // Size the billboard by the emitter's scale as seen along the view's right and up axes.
        // A rotated emitter with non-uniform scale (HUD combo birds: Y scale 0, turned to face
        // the camera) keeps its on-screen extent, as in REROLL; basis lengths flattened them.
        mat3 model_view=mat3(MODELVIEW_MATRIX);
        vec2 size=vec2(length(vec3(model_view[0][0],model_view[1][0],model_view[2][0])),length(vec3(model_view[0][1],model_view[1][1],model_view[2][1])));
        // Unity limits the size but offsets the pivot by the unlimited one.
        // Experiments on REROLL (on Windows) with the HUD combo beams (Ef_Chain06: 110 x 11
        // units at depth 107, pivot x -0.18) show both: zeroing the pivot hides the beams
        // behind the Prince, and lifting the clamp makes them screen-wide.
        vec2 clamped=size*size_limit(size,PROJECTION_MATRIX,(PROJECTION_MATRIX*center).w);
        center.xy+=spin*(VERTEX.xy*clamped+(mesh_mode?vec2(0.0):mesh_pivot.xy)*size);
        POSITION=PROJECTION_MATRIX*center;
    }
}
void fragment() {
    vec4 vertex_color={{(legacyAdditive?"COLOR":"clamp(COLOR,vec4(0.0),vec4(1.0))")}};
    vec4 sampled={{TextureFiltering.Sample(filter,wrap)}};
    // Mobile/Particles/Additive2 keeps the opaque middle of its picture in the
    // material's _Color; only the soft edge takes the particle's colour and fade.
    sampled*={{(coreAdditive?"mix(vertex_color,core_color,sampled.a)":"vertex_color")}};
    {{(legacyAdditive?"sampled*=2.0*legacy_tint; sampled.a=clamp(sampled.a,0.0,1.0);":"")}}
    {{(premultiplyVertexAlpha?"sampled*=vertex_color.a;":"")}}
    ALBEDO=sampled.rgb;ALPHA=sampled.a;
    // Unity's additive particles (SrcAlpha One) add light without coverage. Godot's
    // blend_add also accumulates alpha, which made the HUD Prince's glow occlude the
    // game behind it once the transparent HUD camera image is composited.
    // The opt-in LDR HUD composites in display space and needs its own encoding.
    // Particles/Additive (Soft) (Shader251): rgb=t.rgb*t.a blended One/OneMinusSrcColor.
    // Godot has no per-channel source-colour factor; attenuate the destination by the
    // brightest channel (exact for the grey menu sparkles' near-white tints).
    {{(soft?"vec3 soft_rgb=clamp(sampled.rgb*sampled.a,vec3(0.0),vec3(1.0));ALBEDO=soft_rgb;ALPHA=max(soft_rgb.r,max(soft_rgb.g,soft_rgb.b));":"")}}
    {{(additive?(displaySpace?"vec3 add=clamp(sampled.rgb*sampled.a,vec3(0.0),vec3(1.0));ALBEDO=mix(pow((add+vec3(0.055))/1.055,vec3(2.4)),add/12.92,step(add,vec3(0.04045)));ALPHA=0.0;":"ALBEDO=sampled.rgb*sampled.a;ALPHA=0.0;"):"")}}
}
""";
    static float F(JsonElement data,string name,float fallback=0)=>data.TryGetProperty(name,out var value)?value.GetSingle():fallback;
    static bool Enabled(JsonElement data)=>data.ValueKind==JsonValueKind.Object && data.TryGetProperty("enabled",out var flag) && flag.GetBoolean();
    internal static U.MinMaxCurve Curve(JsonElement data)
    {
        float scalar=F(data,"scalar",1);
        return (int)F(data,"minMaxState") switch {
            1=>new U.MinMaxCurve(scalar,FieldReader.Curve(data.GetProperty("maxCurve"))),
            2=>new U.MinMaxCurve {mode=U.ParticleSystemCurveMode.TwoCurves,curveMultiplier=scalar,curveMin=FieldReader.Curve(data.GetProperty("minCurve")),curveMax=FieldReader.Curve(data.GetProperty("maxCurve"))},
            3=>new U.MinMaxCurve(F(data,"minScalar"),scalar),_=>new U.MinMaxCurve(scalar)};
    }
    public ParticleBridge(U.ParticleSystem system,Rid scenario)
    {
        this.system=system;bridges.GetOrCreateValue(system).Bridge=this;random=new Random(system.GetInstanceID());
        emissionSeed=(uint)system.GetInstanceID();system.emitCallback=count=>Emit(count,0);
        mesh=new MultiMesh {TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,UseColors=true,UseCustomData=true,Mesh=quad};
        publishedMesh=quad;
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;RS.InstanceSetBase(instance,mesh.GetRid());
        RS.InstanceGeometrySetMaterialOverride(instance,material.GetRid());
        if(system.source is JsonElement source)
        {
            if(source.TryGetProperty("InitialModule",out var initial))
            {
                size3D=initial.TryGetProperty("size3D",out var sd) && sd.GetBoolean();
                rotation3D=initial.TryGetProperty("rotation3D",out var rd) && rd.GetBoolean();
                flipRotation=F(initial,"randomizeRotationDirection");
                if(size3D) {startSizeY=Curve(initial.GetProperty("startSizeY"));startSizeZ=Curve(initial.GetProperty("startSizeZ"));}
                if(rotation3D) {rotationX=Curve(initial.GetProperty("startRotationX"));rotationY=Curve(initial.GetProperty("startRotationY"));}
            }
            if(source.TryGetProperty("ShapeModule",out var shape) && Enabled(shape))
            {
                // Volume cones (type 8) emit from the base disk advanced a random
                // fraction of the cone length along the emission direction.
                coneShape=((int)F(shape,"type") is 4 or 8)
                    && F(shape,"randomDirectionAmount")==0 && F(shape,"randomPositionAmount")==0
                    && (!shape.TryGetProperty("alignToDirection",out var align)||!align.GetBoolean())
                    && shape.TryGetProperty("radius",out var radius) && F(radius,"mode")==0
                    && shape.TryGetProperty("arc",out var arc) && F(arc,"mode")==0 && Math.Abs(F(arc,"value",360)-360)<.001f;
                boxType=(int)F(shape,"type");
                boxShape=SupportsBox(shape);
                // Sphere modifiers: the Collection photo-delete sparks (hibana) use random
                // direction 1, random position 2 and spherize 1.
                sphereShape=(int)F(shape,"type")==0
                    && (!shape.TryGetProperty("alignToDirection",out var sphereAlign)||!sphereAlign.GetBoolean())
                    && shape.TryGetProperty("radius",out var sphereRadius) && F(sphereRadius,"mode")==0;
                hemisphereShape=SupportsHemisphere(shape);
                circleShape=SupportsCircle(shape);
                ConfigureDonut(shape);
                circleBurstSpread=circleShape && F(shape.GetProperty("arc"),"mode")==3;
                if(coneShape || boxShape || sphereShape || hemisphereShape || circleShape || donutShape)
                {
                    sphericalDirection=F(shape,"sphericalDirectionAmount");
                    randomDirection=F(shape,"randomDirectionAmount");randomPosition=F(shape,"randomPositionAmount");
                    coneLength=(int)F(shape,"type")==8?F(shape,"length"):0;
                    coneRadius=F(shape.GetProperty("radius"),"value");coneThickness=F(shape,"radiusThickness",1);coneAngle=F(shape,"angle");
                    U.Vector3 Vector(string name,U.Vector3 fallback)=>shape.TryGetProperty(name,out var v)?new U.Vector3(F(v,"x"),F(v,"y"),F(v,"z")):fallback;
                    shapeRotation=U.Quaternion.Euler(Vector("m_Rotation",U.Vector3.zero));
                    shapeTransform=U.Matrix4x4.TRS(Vector("m_Position",U.Vector3.zero),shapeRotation,Vector("m_Scale",U.Vector3.one));
                }
            }
            if(source.TryGetProperty("RotationModule",out var rotation) && Enabled(rotation))
            {
                separateRotation=rotation.TryGetProperty("separateAxes",out var axes) && axes.GetBoolean();
                angularZ=Curve(rotation.GetProperty("curve"));
                if(separateRotation){angularX=Curve(rotation.GetProperty("x"));angularY=Curve(rotation.GetProperty("y"));}
                rotationEnabled=true;
            }
            tumbles=Tumbles();
            if(source.TryGetProperty("VelocityModule",out var velocity) && Enabled(velocity))
            {
                velocityX=Curve(velocity.GetProperty("x"));velocityY=Curve(velocity.GetProperty("y"));velocityZ=Curve(velocity.GetProperty("z"));
                velocityWorld=velocity.TryGetProperty("inWorldSpace",out var world) && world.GetBoolean();
                velocityEnabled=Constant(velocityX) && Constant(velocityY) && Constant(velocityZ);
                foreach(var name in new[]{"orbitalX","orbitalY","orbitalZ","radial"})
                    if(velocity.TryGetProperty(name,out var curve) && (!Constant(Curve(curve)) || Curve(curve).Evaluate(0)!=0)) velocityEnabled=false;
                if(velocity.TryGetProperty("speedModifier",out var speed)) {velocitySpeed=Curve(speed);velocityEnabled&=Constant(velocitySpeed);}
            }
            ConfigureForce(source);
            ConfigureVelocityLimit(source);
            ConfigureCollision(source);
            if(source.TryGetProperty("TrailModule",out var trail) && Enabled(trail) && ParticleTrails.Supports(trail)) trails=new ParticleTrails(system,trail,scenario);
            foreach(var module in source.EnumerateObject())
                if(module.Name.EndsWith("Module",StringComparison.Ordinal) && Enabled(module.Value)
                    && !(module.Name=="ShapeModule" && (coneShape || boxShape || sphereShape || hemisphereShape || circleShape || donutShape))
                    && !(module.Name=="RotationModule" && rotationEnabled)
                    && !(module.Name=="VelocityModule" && velocityEnabled)
                    && !(module.Name=="ForceModule" && forceEnabled)
                    && !(module.Name=="ClampVelocityModule" && limitVelocityEnabled)
                    && !(module.Name=="TrailModule" && trails!=null)
                    && !(module.Name=="CollisionModule" && collisionEnabled)
                    && !(module.Name=="SubModule" && subEmittersEnabled)
                    && module.Name is not ("InitialModule" or "EmissionModule" or "SizeModule" or "ColorModule" or "UVModule"))
                {
                    supported=false;
                    if(unsupportedSources.Add(system.source)) GD.PushWarning($"PARTICLE_UNSUPPORTED {system.name}: active {module.Name}; not rendering a substitute effect");
                }
            if(source.TryGetProperty("EmissionModule",out var emission) && emission.TryGetProperty("m_Bursts",out var entries))
                foreach(var burst in entries.EnumerateArray())
                    bursts.Add((F(burst,"time"),Curve(burst.GetProperty("countCurve")),(int)F(burst,"cycleCount",1),F(burst,"repeatInterval")));
            if(source.TryGetProperty("SizeModule",out var size) && (sizeEnabled=Enabled(size)))
            {sizeCurve=Curve(size.GetProperty("curve"));separateSize=size.TryGetProperty("separateAxes",out var axes) && axes.GetBoolean();if(separateSize) {sizeY=Curve(size.GetProperty("y"));sizeZ=Curve(size.GetProperty("z"));}}
            if(source.TryGetProperty("ColorModule",out var color) && (colorEnabled=Enabled(color)))
                colorCurve=ParticleLoader.GradientOf(color.GetProperty("gradient"));
            if(source.TryGetProperty("UVModule",out var sheet) && (sheetEnabled=Enabled(sheet)))
            {
                tilesX=Math.Max(1,(int)F(sheet,"tilesX",1));tilesY=Math.Max(1,(int)F(sheet,"tilesY",1));
                singleRow=F(sheet,"animationType")==1;row=(int)F(sheet,"rowIndex");
                randomRow=sheet.TryGetProperty("randomRow",out var rr) && rr.GetBoolean();
                frameCurve=Curve(sheet.GetProperty("frameOverTime"));
                if(sheet.TryGetProperty("startFrame",out var startFrame)) sheetStartFrame=Curve(startFrame);
                sheetCycles=F(sheet,"cycles",1);
            }
        }
    }
    static U.Vector3 RandomUnit(Random random)
    {
        float z=2*(float)random.NextDouble()-1,azimuth=2*MathF.PI*(float)random.NextDouble(),r=MathF.Sqrt(Math.Max(0,1-z*z));
        return new U.Vector3(r*MathF.Cos(azimuth),r*MathF.Sin(azimuth),z);
    }
    static bool Constant(U.MinMaxCurve curve)=>curve.mode is U.ParticleSystemCurveMode.Constant or U.ParticleSystemCurveMode.TwoConstants;
    internal static float ParticleRandom(uint seed,uint channel)
    {
        // Independent stable streams: Set/GetParticles preserves randomSeed;
        // angular rates must not be resampled when frame duration changes.
        uint value=seed+channel*0x9e3779b9u;value^=value>>16;value*=0x85ebca6bu;value^=value>>13;value*=0xc2b2ae35u;value^=value>>16;
        return (value>>8)*(1f/16777216);
    }
    // Rotation over lifetime is an angular velocity curve over normalized age.
    U.Vector3 AngularVelocity(uint seed,float age)=>new U.Vector3(
        separateRotation?angularX.Evaluate(age,ParticleRandom(seed,1)):0,
        separateRotation?angularY.Evaluate(age,ParticleRandom(seed,2)):0,
        angularZ.Evaluate(age,ParticleRandom(seed,3)))*U.Mathf.Rad2Deg;
    internal static (U.Vector3 Position,U.Vector3 Direction) SampleCone(float radius,float thickness,float angle,float radial,float azimuth)
    {
        radius=Math.Max(0,radius);float inner=radius*(1-Math.Clamp(thickness,0,1));
        float r=MathF.Sqrt(inner*inner+(radius*radius-inner*inner)*Math.Clamp(radial,0,1));
        float theta=azimuth*2*MathF.PI;float x=MathF.Cos(theta)*r,y=MathF.Sin(theta)*r;
        float spread=MathF.Tan(Math.Clamp(angle,0,89.999f)*U.Mathf.Deg2Rad)/Math.Max(radius,1e-8f);
        return(new U.Vector3(x,y,0),new U.Vector3(x*spread,y*spread,1).normalized);
    }
    int BurstCount(U.MinMaxCurve count)=>count.mode==U.ParticleSystemCurveMode.TwoConstants
        ?random.Next((int)Math.Min(count.constantMin,count.constantMax),(int)Math.Max(count.constantMin,count.constantMax)+1)
        :Math.Max(0,(int)count.Evaluate(0,(float)random.NextDouble()));
    void Emit(int count,float age,U.Vector3 worldOffset=default,float? birthShapeTime=null,U.Quaternion? aim=null)
    {
        var main=system.m_Main;
        int needed=Math.Min(main.maxParticles,system.particleCount+Math.Max(0,count));
        if(system.particles.Length<needed) Array.Resize(ref system.particles,Math.Min(main.maxParticles,Math.Max(needed,Math.Max(4,system.particles.Length*2))));
        int live=system.particleCount;
        float birthPhase=BirthPhase(age);
        for(int i=system.particleCount;i<needed;i++)
        {
            float fraction=(float)random.NextDouble(),life=main.startLifetime.Evaluate(0,fraction);
            if(life<=age) continue;
            var position=U.Vector3.zero;var direction=U.Vector3.forward;
            if(boxShape) position=SampleBox(boxType,(float)random.NextDouble(),(float)random.NextDouble(),(float)random.NextDouble(),boxType==5?0:random.Next(boxType==15?6:12));
            if(coneShape)
            {
                (position,direction)=SampleCone(coneRadius,coneThickness,coneAngle,(float)random.NextDouble(),(float)random.NextDouble());
                if(coneLength>0) position+=direction*(coneLength*(float)random.NextDouble()/Math.Max(direction.z,1e-6f));
            }
            if(sphericalDirection!=0 && position.sqrMagnitude>0) direction=U.Vector3.Lerp(direction,position.normalized,sphericalDirection).normalized;
            if(sphereShape)
            {
                (position,direction)=SampleSphere(coneRadius,coneThickness,(float)random.NextDouble(),(float)random.NextDouble(),(float)random.NextDouble());
                // Unity's shape modifiers, in order: blend toward a random direction,
                // toward the radial direction, then jitter the birth position.
                // Retail random streams are not recovered.
                if(randomDirection!=0) direction=U.Vector3.Lerp(direction,RandomUnit(random),randomDirection).normalized;
                if(sphericalDirection!=0 && position.sqrMagnitude>0) direction=U.Vector3.Lerp(direction,position.normalized,sphericalDirection).normalized;
                if(randomPosition!=0) position+=RandomUnit(random)*(randomPosition*MathF.Cbrt((float)random.NextDouble()));
            }
            if(hemisphereShape) (position,direction)=SampleHemisphere(coneRadius,coneThickness,(float)random.NextDouble(),(float)random.NextDouble(),(float)random.NextDouble());
            if(circleShape)
                (position,direction)=SampleCircle(coneRadius,coneThickness,(float)random.NextDouble(),
                    circleBurstSpread?(i-system.particleCount)/(float)count:(float)random.NextDouble());
            if(donutShape) (position,direction)=SampleDonut(coneRadius,coneThickness,sphericalDirection,birthShapeTime??Math.Max(0,donutClock-age));
            if(coneShape || boxShape || sphereShape || hemisphereShape || circleShape || donutShape) {position=shapeTransform.MultiplyPoint3x4(position);direction=shapeRotation*direction;}
            if(aim is {} turn) {position=turn*position;direction=turn*direction;}
            uint seed=(uint)random.Next();
            // Unity samples start speed and each size axis separately from
            // lifetime; the dash emitter exposes all four ranges at once.
            var velocity=direction*main.startSpeed.Evaluate(0,ParticleRandom(seed,30));
            if(main.simulationSpace==U.ParticleSystemSimulationSpace.World) {position=SimulationTransform().MultiplyPoint3x4(position)+worldOffset;velocity=SimulationTransform().MultiplyVector(velocity);}
            else if(CustomSpace) {var toSpace=SimulationTransform().inverse*TransformOf(system.transform);position=toSpace.MultiplyPoint3x4(position);velocity=toSpace.MultiplyVector(velocity);}
            system.particles[live++]=new U.ParticleSystem.Particle {position=position,velocity=velocity,startLifetime=life,remainingLifetime=life-age,elapsed=age,startSize=main.startSize.Evaluate(0,ParticleRandom(seed,31)),rotation=main.startRotation.Evaluate(0,ParticleRandom(seed,34))*U.Mathf.Rad2Deg,startColor=EvaluateColor(main.startColor,birthPhase,fraction),randomSeed=seed};
            if(size3D) system.particles[live-1].startSize3D=new U.Vector3(system.particles[live-1].startSize,startSizeY.Evaluate(0,ParticleRandom(seed,32)),startSizeZ.Evaluate(0,ParticleRandom(seed,33)));
            if(rotation3D) system.particles[live-1].rotation3D=new U.Vector3(rotationX.Evaluate(0,(float)random.NextDouble()),rotationY.Evaluate(0,(float)random.NextDouble()),main.startRotation.Evaluate(0,(float)random.NextDouble()))*U.Mathf.Rad2Deg;
            if(RotationSign(seed)<0) system.particles[live-1].rotation3D*=-1;
            Advance(ref system.particles[live-1],age);
        }
        system.particleCount=live;
    }
    // Local scaling deliberately excludes ancestor scale (screen-space Canvas
    // roots may be tiny); hierarchy scaling retains the complete source TRS.
    // A Custom space holds its particles instead of the emitter: the angels' stars
    // stay where they were dropped round the katamari.
    internal U.Matrix4x4 SimulationTransform()=>TransformOf(CustomSpace?system.m_CustomSimulationSpace:system.transform);
    bool CustomSpace=>system.m_Main.simulationSpace==U.ParticleSystemSimulationSpace.Custom && system.m_CustomSimulationSpace;
    U.Matrix4x4 TransformOf(U.Transform transform)=>system.m_Main.scalingMode==U.ParticleSystemScalingMode.Hierarchy
        ?transform.localToWorldMatrix
        :U.Matrix4x4.TRS(transform.position,transform.rotation,
            system.m_Main.scalingMode==U.ParticleSystemScalingMode.Local?transform.localScale:U.Vector3.one);
    void Advance(ref U.ParticleSystem.Particle particle,float dt)
    {
        if(dt<=0)return;
        var main=system.m_Main;
        float age=1-particle.remainingLifetime/Math.Max(.0001f,particle.startLifetime);
        var gravity=simulationGravity*main.gravityModifier.Evaluate(age,ParticleRandom(particle.randomSeed,4));
        bool world=main.simulationSpace==U.ParticleSystemSimulationSpace.World;
        var force=forceEnabled?Force(particle,world):U.Vector3.zero;
        var extra=velocityEnabled?new U.Vector3(velocityX.Evaluate(0,ParticleRandom(particle.randomSeed,5)),velocityY.Evaluate(0,ParticleRandom(particle.randomSeed,6)),velocityZ.Evaluate(0,ParticleRandom(particle.randomSeed,7))):U.Vector3.zero;
        if(velocityWorld!=world) extra=world?system.transform.rotation*extra:U.Quaternion.Inverse(system.transform.rotation)*extra;
        if(limitVelocityEnabled && dt>0)
        {
            // Full damping caps post-acceleration speed before transport.
            // Retail substep/module ordering is not an engine-oracle claim.
            particle.velocity=LimitedVelocity(particle.velocity+(gravity+force)*dt,particle);
            particle.position+=particle.velocity*dt;
        }
        else
        {
            // Shuriken advances gravity before transporting the particle.
            // Keep the existing lifetime Force integration policy.
            particle.velocity+=gravity*dt;
            // The speed modifier scales the movement, not the stored velocity.
            // Its own random stream: 8 picks the particles that draw trails.
            float modifier=velocityEnabled?velocitySpeed.Evaluate(0,ParticleRandom(particle.randomSeed,40)):1;
            particle.position+=(particle.velocity+extra+force*(.5f*dt))*(dt*modifier);
            particle.velocity+=force*dt;
        }
        if(rotationEnabled) particle.rotation3D+=AngularVelocity(particle.randomSeed,age)*(dt*RotationSign(particle.randomSeed));
    }
    float RotationSign(uint seed)=>flipRotation>0 && ParticleRandom(seed,27)<flipRotation?-1:1;
    void ResetPlayback()
    {
        scheduled.Clear();
        revision=system.playbackRevision;publishedTime=-float.Epsilon;donutClock=0;emissionFraction=0;distanceFraction=0;emissionStep=0;emitterPosition=system.transform.position;
    }
    void Simulate(float dt)
    {
        donutClock+=dt;
        var main=system.m_Main;
        // Gravity is a world acceleration. Undo both scale and rotation when
        // integrating local particles so publishing their transform restores
        // the authored acceleration even on a scaled emitter.
        var gravity=main.gravityModifier;
        simulationGravity=gravity.mode==U.ParticleSystemCurveMode.Constant && gravity.constantMax==0
            ? U.Vector3.zero
            : main.simulationSpace==U.ParticleSystemSimulationSpace.World
                ? U.Physics.gravity
                : SimulationTransform().inverse.MultiplyVector(U.Physics.gravity);
        float previous=publishedTime;
        var movement=system.transform.position-emitterPosition;emitterPosition=system.transform.position;
        if(!system.isPaused) system.time+=dt;
        float now=system.time;publishedTime=now;
        int live=0;
        for(int i=0;i<system.particleCount && i<system.particles.Length;i++)
        {
            var particle=system.particles[i];particle.remainingLifetime-=dt;particle.elapsed+=dt;
            if(particle.remainingLifetime<=0) continue;
            var before=particle.position;
            Advance(ref particle,dt);
            Collide(ref particle,before);
            if(particle.remainingLifetime>0){EmitBirth(particle,dt);system.particles[live++]=particle;}
        }
        system.particleCount=live;
        if((system.isPlaying || dormantPrewarm && main.playOnAwake) && !system.isPaused && system.m_Emission.enabled && !bridges.GetOrCreateValue(system).SubEmitter)
        {
            float delay=main.startDelay.Evaluate(0),duration=Math.Max(.0001f,main.duration);
            int first=Math.Max(0,(int)Math.Floor((previous-delay)/duration)),last=Math.Max(0,(int)Math.Floor((now-delay)/duration));
            if(!main.loop) last=0;
            for(int cycle=first;cycle<=last;cycle++) foreach(var burst in bursts)
            {
                // No cycle count: the burst repeats until its loop ends (steady one-particle
                // glows get the next particle as soon as the last one dies).
                bool endless=burst.Cycles==0 && burst.Interval>0;
                float start=delay+cycle*duration+burst.Time,since=previous;
                // Frames shorter than the interval may hold no repeat; an empty system takes the last one.
                if(endless && system.particleCount==0)since=Math.Min(previous,now-burst.Interval);
                int repeat=endless?(int)Math.Max(0,Math.Floor((since-start)/burst.Interval)):0;
                int repeats=endless?(int)Math.Min(int.MaxValue,Math.Ceiling((duration-burst.Time)/burst.Interval)):Math.Max(1,burst.Cycles);
                for(;repeat<repeats;repeat++)
                {
                    float at=start+repeat*burst.Interval;
                    if(endless && (at>now || system.particleCount>=main.maxParticles))break;
                    if(at>since && at<=now)
                    {
                        bool initialTick=previous<0 && at==0 && dt<=U.Time.maximumDeltaTime;
                        Emit(BurstCount(burst.Count),initialTick?0:now-at);
                    }
                }
            }
            // A range is sampled during emission updates. Retail birth
            // intervals within one loop vary even with a Two Constants rate.
            float selection=dt>0?ParticleRandom(emissionSeed,emissionStep++):0;
            for(int cycle=first;cycle<=last;cycle++)
                EmitTime(previous,now,delay+cycle*duration,duration,selection);
            EmitDistance(movement,previous,now,delay,duration);
        }
        EmitScheduled();
        if(system.pendingEmission>0) {Emit(system.pendingEmission,0);system.pendingEmission=0;}
        if(!dormantPrewarm)system.CheckCompletion();
    }
    internal void PreparePlayback()
    {
        if(!system.gameObject.activeInHierarchy)return;
        if(dormantPrewarm)
        {
            dormantPrewarm=false;
            if(preparedRevision==system.playbackRevision)
            {
                prewarmRevision=revision=preparedRevision;
                trails?.AdoptRevision(preparedRevision);
            }
        }
        var main=system.m_Main;
        if(revision!=system.playbackRevision)ResetPlayback();
        if(prewarmRevision!=revision && system.isPlaying && !system.isPaused)
        {
            prewarmRevision=revision;
            if(main.prewarm && main.loop && !bridges.GetOrCreateValue(system).SubEmitter)
                foreach(var step in Prewarm()) { }
        }
    }
    // Each bridge exclusively owns its instance. Unchanged state needs no
    // repeated native rendering-server setter calls.
    // Keep all publication sites/order, including unsupported render modes.
    void PublishVisibility(bool value)
    {
        if(publishedVisible==value)return;
        RS.InstanceSetVisible(instance,value);
        publishedVisible=value;
    }
    void PublishLayer(uint value)
    {
        if(publishedLayer==value)return;
        RS.InstanceSetLayerMask(instance,value);
        publishedLayer=value;
    }
    /// The still picture of a stopped game is drawn once more (UnityHost.RedrawStill): no time passes.
    internal static bool Still;
    public void Flush(uint layer)
    {
        var renderer=system.GetComponent<U.ParticleSystemRenderer>();
        bool active=system.gameObject.activeInHierarchy;
        PublishVisibility(supported && active && renderer!=null && renderer.enabled && !renderer.forceRenderingOff);
        PublishLayer(layer);
        if(!active) {if(!dormantPrewarm){emitterPosition=system.transform.position;trails?.Flush(layer,false,SimulationTransform(),ParticleColor,ParticleSize);}return;}
        PreparePlayback();
        var main=system.m_Main;
        float dt=system.isPaused||Still?0:(main.useUnscaledTime?U.Time.unscaledDeltaTime:U.Time.deltaTime)*main.simulationSpeed;
        Simulate(dt);
        if(renderer==null) return;
        trails?.Flush(layer,supported && renderer.enabled && !renderer.forceRenderingOff,SimulationTransform(),ParticleColor,ParticleSize);
        int renderMode=RenderMode(renderer);
        // Trail-only systems deliberately have no sprite geometry. Publishing
        // thousands of invisible MultiMesh instances wastes the frame budget.
        if(renderMode==5){PublishVisibility(false);return;}
        bool meshMode=renderMode==4;
        float stretchLength=renderer.source is JsonElement stretchData?F(stretchData,"m_LengthScale",1):1,stretchVelocity=renderer.source is JsonElement velocityData?F(velocityData,"m_VelocityScale"):0;
        var geometry=meshMode?(renderer.mesh==null?null:MeshBridge.Build(renderer.mesh)):quad;
        if(!ReferenceEquals(geometry,publishedMesh)) {mesh.Mesh=geometry;publishedMesh=geometry;}
        if(geometry==null || renderMode is not (0 or 1 or 2 or 3 or 4))
        {
            PublishVisibility(false);
            if(renderMode is not (0 or 1 or 2 or 3 or 4 or 5) && unsupportedRenderSources.Add(renderer.source??renderer))
                GD.PushWarning($"PARTICLE_RENDER_UNSUPPORTED {system.name}: render mode {renderMode}");
        }
        var source=renderer.sharedMaterial;
        int alignment=renderer.source is JsonElement rendererData?(int)F(rendererData,"m_RenderAlignment"):0;
        // Facing, or View; the lit shader (round puffs of smoke) turns no mesh to a camera.
        bool facingMesh=meshMode && renderer.mesh!=null && (alignment==3 || alignment==0 && source?.shader?.name!="CustomParticle");
        bool worldAlignedMesh=meshMode && alignment==1;
        var pivot=renderer.source is JsonElement pivotData && pivotData.TryGetProperty("m_Pivot",out var pv)
            ?new U.Vector3(F(pv,"x"),F(pv,"y"),F(pv,"z")):U.Vector3.zero;
        if(!PublishSourceMeshMaterial(renderer,meshMode,alignment,pivot))
        {
            bool legacy=source?.shader?.name=="Particles/Additive";
            var texture=ParticleTexture(renderer,source);
            onCanvas??=renderer.GetComponentInParent<U.Canvas>()!=null;
            TargetSkip.Sampled(texture);
            // Canvas particles needed display-space adds only while the window composited in sRGB.
            materialPublication.Bind(material,ShaderFor(source,texture,onCanvas.Value&&!NativeRenderHost.LinearUi),texture?.godotTexture??U.Texture2D.whiteTexture.godotTexture);
            if(legacy) materialPublication.LegacyAdditive(material,source,renderer.propertyBlock);
            bool customAdditive=source?.shader?.name=="CustomParticleAdd";
            if(customAdditive || source?.shader?.name=="CustomParticle")
                materialPublication.TextureTransform(material,source,renderer.propertyBlock);
            if(source?.shader?.name=="Mobile/Particles/Additive2")
                materialPublication.CoreAdditive(material,source,renderer.propertyBlock);
            if(source?.shader?.name=="CustomParticle" && system.particleCount>0)
                materialPublication.Lighting(material,source,renderer.propertyBlock);
            materialPublication.TileSize(material,new Vector2(1f/tilesX,1f/tilesY));
            // Unity draws a canvas's particles and sprites in sorting order: the HUD combo
            // beams (order -1) pass behind the Earth picture (order 0), hiding their bright end.
            int order=onCanvas.Value?Math.Clamp(renderer.sortingOrder,-128,127):SubmitPriority(source,renderer.sortingOrder);
            if(order!=publishedSortingOrder){material.RenderPriority=order;publishedSortingOrder=order;}
            float maxSize=renderer.source is JsonElement maxData?F(maxData,"m_MaxParticleSize",.5f):.5f;
            if(maxSize!=publishedMaxSize){material.SetShaderParameter(maxParticleSizeName,maxSize);publishedMaxSize=maxSize;}
            float minSize=renderer.minParticleSize;
            if(minSize!=publishedMinSize){material.SetShaderParameter(minParticleSizeName,minSize);publishedMinSize=minSize;}
            materialPublication.Geometry(material,alignment,meshMode && renderer.mesh!=null?MeshBridge.Vector(MeshPivot(renderer.mesh.bounds,pivot)):new Vector3(pivot.x,pivot.y,0),meshMode,renderMode);
        }
        if (RenderPipelineTrace.Enabled && system.particleCount > 0)
            RenderPipelineTrace.Submit("particle", system, meshMode ? renderer.mesh?.name : "billboard", source, source?.mainTexture, material);
        int count = system.particleCount;
        if(count>capacity)
        {
            capacity=Math.Max(count,Math.Max(4,capacity*2));
            mesh.InstanceCount=capacity;
            // The first scalar setter on a GPU-only MultiMesh reads its
            // whole buffer back synchronously. An allocation that starts
            // with a bulk upload must stay on that path as the burst expires.
            // Scalar-first allocations already have Godot's CPU cache.
            bulkOnly=ParticleInstanceBuffer.ShouldBatch(count,capacity);
            // Reallocation can reset native instance state. Republish the count
            // even if a future capacity policy grows without changing it.
            publishedCount=-1;
        }
        bool batch=count!=0 && (bulkOnly || ParticleInstanceBuffer.ShouldBatch(count,capacity));
        if(batch && instanceBuffer.Length!=capacity*ParticleInstanceBuffer.Stride)instanceBuffer=new float[capacity*ParticleInstanceBuffer.Stride];
        if(publishedCount!=system.particleCount)
        {mesh.VisibleInstanceCount=system.particleCount;publishedCount=system.particleCount;}
        var simulation=SimulationTransform();
        // World particles keep world positions, but Unity still sizes them by
        // the emitter scale the scaling mode selects (the Earth flight trail
        // is startSize 2 under a 0.1 local scale).
        bool worldSimulation=main.simulationSpace==U.ParticleSystemSimulationSpace.World;
        var worldSizeScale=main.scalingMode switch
        {
            U.ParticleSystemScalingMode.Hierarchy=>system.transform.lossyScale,
            U.ParticleSystemScalingMode.Local=>system.transform.localScale,
            _=>U.Vector3.one,
        };
        // View billboards spin in the shader (custom z); keep spin out of the transform so
        // the screen-axis size reads the emitter scale, not the rotated particle extent.
        bool viewBillboard=!meshMode && renderMode==0 && alignment!=2,tumbling=tumbles && viewBillboard;
        if(tumbling!=publishedTumbling){material.SetShaderParameter(tumblingName,tumbling);publishedTumbling=tumbling;}
        Aabb? facingBounds=null;
        // The shader turns the quad itself, so its own flat box, seen from the side, has no width and the
        // whole particle went as its middle left the picture. (Min Particle Size can still make it larger.)
        bool turnedQuad=!meshMode && alignment!=2;
        float meshRadius=facingMesh?renderer.mesh.bounds.center.magnitude+renderer.mesh.bounds.extents.magnitude+MeshPivot(renderer.mesh.bounds,pivot).magnitude
            :turnedQuad?.7072f+pivot.magnitude:0;
        for(int i=0;i<system.particleCount;i++)
        {
            var particle=system.particles[i];
            var scale=ParticleScale(particle);
            if(worldSimulation && !facingMesh && !worldAlignedMesh) scale=U.Vector3.Scale(scale,worldSizeScale);
            var transform=renderMode==1?StretchedTransform(particle,scale,stretchLength,stretchVelocity)
                :U.Matrix4x4.TRS(particle.position,viewBillboard?U.Quaternion.identity:U.Quaternion.Euler(particle.rotation3D),scale);
            if(facingMesh || worldAlignedMesh)
                transform=AlignedMeshTransform(particle.position,U.Quaternion.Euler(particle.rotation3D),scale,simulation,worldSimulation);
            else if(main.simulationSpace!=U.ParticleSystemSimulationSpace.World) transform=simulation*transform;
            var nativeTransform=MeshBridge.Transform(transform);
            if(tumbling)nativeTransform.Basis=TumblingBasis(particle.rotation3D,worldSimulation?scale:U.Vector3.Scale(scale,worldSizeScale));
            if(facingMesh || turnedQuad)
            {
                float radius=meshRadius*Math.Max(nativeTransform.Basis.X.Length(),Math.Max(nativeTransform.Basis.Y.Length(),nativeTransform.Basis.Z.Length()));
                var bounds=new Aabb(nativeTransform.Origin-Vector3.One*radius,Vector3.One*(2*radius));
                facingBounds=facingBounds is {} previousBounds?previousBounds.Merge(bounds):bounds;
            }
            var color=MeshBridge.Color(ParticleColor(particle));
            int frame=SheetFrame(particle);
            int sourceRow=singleRow?(randomRow?(int)(particle.randomSeed%(uint)tilesY):row):frame/tilesX;
            // Unity spins billboards clockwise on screen for positive rotation; REROLL's HUD combo
            // beams (Ef_Chain06, 40-70 degrees, pivot -x) rise up-left from their emitter.
            var custom=new Color((frame%tilesX)/(float)tilesX,(tilesY-1-sourceRow)/(float)tilesY,-particle.rotation*U.Mathf.Deg2Rad,0);
            if(batch)ParticleInstanceBuffer.Write(instanceBuffer.AsSpan(i*ParticleInstanceBuffer.Stride,ParticleInstanceBuffer.Stride),nativeTransform,color,custom);
            else {mesh.SetInstanceTransform(i,nativeTransform);mesh.SetInstanceColor(i,color);mesh.SetInstanceCustomData(i,custom);}
        }
        if(batch)mesh.Buffer=instanceBuffer;
        // Eye-dependent vertex rotation and the source pivot can extend beyond
        // the CPU mesh's unrotated bounds. Retain a camera-independent envelope.
        var boundsToPublish=facingBounds??default;
        // Exact comparison keeps tiny facing-mesh motion and the transition
        // back to automatic bounds live without resubmitting stable emitters.
        if(publishedBounds!=boundsToPublish)
        {mesh.CustomAabb=boundsToPublish;publishedBounds=boundsToPublish;}
    }
    // CustomParticleAdd is submitted after ordinary Transparent in Unity (its
    // queue is 3010). Let depth-writing transparent surfaces draw first.
    // Additive2 (the ring of a dash in 2-player games, gun flashes) is Transparent itself: distance decides.
    internal static int SubmitPriority(U.Material source,int sortingOrder)
    {
        int queue=source?.renderQueue>=0?source.renderQueue:source?.shader?.name=="Mobile/Particles/Additive2"?3000:3010;
        return Math.Clamp(source?.shader?.name is "CustomParticleAdd" or "Mobile/Particles/Additive2"?64+queue-3000+sortingOrder:sortingOrder,-128,127);
    }
    internal int TrailSegments=>trails?.SegmentCount??0;
    U.Color ParticleColor(U.ParticleSystem.Particle particle)=>((U.Color)particle.startColor)*(colorEnabled?EvaluateColor(colorCurve,1-particle.remainingLifetime/Math.Max(.0001f,particle.startLifetime),ParticleRandom(particle.randomSeed,24)):U.Color.white);
    // Lifetime ranges choose once per particle, then evaluate both curves at
    // its age. Evaluate(age) alone selects the upper curve, losing the saved
    // range. Seed streams survive Get/SetParticles and do not consume emitter
    // random draws during publication. Sprites, meshes and trails share size.
    internal U.Vector3 ParticleScale(U.ParticleSystem.Particle particle)
    {
        if(!sizeEnabled)return particle.startSize3D;
        float age=1-particle.remainingLifetime/Math.Max(.0001f,particle.startLifetime);
        // The shipped range uses uniform size. Retain the prior separate-axis
        // policy until the original engine's axis correlation is established.
        float selection=separateSize?1:ParticleRandom(particle.randomSeed,25);
        float size=sizeCurve.Evaluate(age,selection);
        return U.Vector3.Scale(particle.startSize3D,new U.Vector3(size,separateSize?sizeY.Evaluate(age,selection):size,separateSize?sizeZ.Evaluate(age,selection):size));
    }
    internal int SheetFrame(U.ParticleSystem.Particle particle)
    {
        if(!sheetEnabled)return 0;
        float age=1-particle.remainingLifetime/Math.Max(.0001f,particle.startLifetime);
        float frame=frameCurve.Evaluate(age,ParticleRandom(particle.randomSeed,26));
        // Frame-over-time is authored over particle lifetime. Repeat its
        // sequence by the configured count (photo-delete sparks use ten),
        // retaining the single-cycle endpoint and stable selection policy.
        if(sheetCycles!=1)frame=U.Mathf.Repeat(frame*sheetCycles,1);
        float start=sheetStartFrame.Evaluate(0,ParticleRandom(particle.randomSeed,28));
        if(start!=0)frame=U.Mathf.Repeat(frame+start,1);
        return (int)Math.Floor(frame*(singleRow?tilesX:tilesX*tilesY));
    }
    float ParticleSize(U.ParticleSystem.Particle particle)=>ParticleScale(particle).x;
    // Unity's stretched billboard: width is the particle's X size; length is its Y size
    // times the renderer's length scale plus speed times its velocity scale. The quad
    // trails behind the particle, opposite its velocity: the HUD dash lines start on a
    // ring, move inward and streak out toward the screen edges, leaving the centre clear
    // (REROLL footage). A particle at rest is treated as moving toward the emitter.
    static U.Matrix4x4 StretchedTransform(U.ParticleSystem.Particle particle,U.Vector3 scale,float lengthScale,float velocityScale)
    {
        var velocity=particle.velocity;float speed=velocity.magnitude;
        var direction=speed>1e-5f?velocity/speed:(particle.position.sqrMagnitude>1e-10f?-particle.position.normalized:U.Vector3.up);
        var side=U.Vector3.Cross(direction,U.Vector3.forward);if(side.sqrMagnitude<1e-8f)side=U.Vector3.Cross(direction,U.Vector3.right);
        side=side.normalized*scale.x;
        float length=scale.y*lengthScale+speed*velocityScale;var along=direction*length;var center=particle.position-direction*(length*.5f);
        var depth=U.Vector3.Cross(side,along).normalized;
        var m=new U.Matrix4x4();
        m.SetColumn(0,new U.Vector4(side.x,side.y,side.z,0));m.SetColumn(1,new U.Vector4(along.x,along.y,along.z,0));
        m.SetColumn(2,new U.Vector4(depth.x,depth.y,depth.z,0));m.SetColumn(3,new U.Vector4(center.x,center.y,center.z,1));
        return m;
    }
    public void Dispose() {trails?.Dispose();bridges.Remove(system);system.emitCallback=null;RS.FreeRid(instance);material.Dispose();sourceMeshMaterial?.Dispose();mesh.Dispose();}
}
