// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// Detached props instantiate Ef_Trail after their original two-update wait.
// History is world-space: moving or scaling the owner must not drag its wake.
sealed class TrailHistory
{
    readonly List<(U.Vector3 Position,float Time)> points=new();
    internal readonly List<U.Vector3> Visible=new();
    internal float LastMovement {get;private set;}
    U.Vector3 lastPosition;
    bool initialized;
    internal void Clear(){points.Clear();Visible.Clear();initialized=false;}
    internal void Sample(U.Vector3 position,float now,float lifetime,float minimumDistance,bool emitting)
    {
        if(!initialized || position!=lastPosition){LastMovement=now;lastPosition=position;initialized=true;}
        if(lifetime<=0){points.Clear();Visible.Clear();return;}
        float cutoff=now-lifetime;
        int remove=0;
        while(remove+1<points.Count && points[remove+1].Time<=cutoff)remove++;
        if(remove>0)points.RemoveRange(0,remove);
        if(points.Count==1 && points[0].Time<=cutoff)points.Clear();
        float minimum=Math.Max(.000001f,minimumDistance);
        if(emitting && (points.Count==0 || (position-points[^1].Position).sqrMagnitude>=minimum*minimum))points.Add((position,now));
        Visible.Clear();
        for(int i=0;i<points.Count;i++)
        {
            var p=points[i];
            if(i==0 && p.Time<cutoff && points.Count>1)
            {
                var next=points[1];
                p.Position=U.Vector3.Lerp(p.Position,next.Position,(cutoff-p.Time)/(next.Time-p.Time));
            }
            Visible.Add(p.Position);
        }
        // Keep the head on its owner between committed distance samples.
        if(emitting && Visible.Count>0 && (Visible[^1]-position).sqrMagnitude>1e-12f)Visible.Add(position);
    }
}

sealed class TrailBridge : IDisposable
{
    readonly U.TrailRenderer trail;
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); }
    internal Rid Scenario => scenarioNow;
    internal int Priority => material.RenderPriority;
    readonly TrailRibbon ribbon=new();
    readonly ShaderMaterial material=new();
    readonly TrailHistory history=new();
    readonly List<float> distances=new();
    int frame=-1,clearRevision=-1;
    bool? visible;
    uint layer;
    Rid textureRid;
    float[] rims;
    static readonly Shader additive=new(){Code=Program("blend_add")};
    static readonly Shader alpha=new(){Code=Program("blend_mix")};
    static Shader ShaderFor(U.Material source) => source?.shader?.name == "CustomParticleAdd" ? additive : alpha;

    internal static void PreparePipeline(U.TrailRenderer trail, RenderPipelineWarm warm)
    {
        var source = trail.sharedMaterial;
        Submit(ShaderFor(source), source?.mainTexture, warm, trail, source);
        // Reads the texture back once, better now than in play.
        if((source?.mainTexture?.godotTexture??U.Texture2D.whiteTexture.godotTexture) is { } texture)TrailRibbon.RimsOf(texture);
    }

    // Both trail programs are fixed. Submit them once at the first loading
    // screen: the first submission of a program cost a ~30 ms render on
    // Windows Vulkan inside play (Moon start; the ending's katamari trail
    // during the UI_Star ceremony), on cold and warm shader caches alike.
    internal static void Prewarm(RenderPipelineWarm warm)
    {
        Submit(additive, null, warm, null, null);
        Submit(alpha, null, warm, null, null);
    }

    static void Submit(Shader shader, U.Texture texture, RenderPipelineWarm warm, U.TrailRenderer trail, U.Material source)
    {
        if (!warm.Claim(shader)) return;
        var material = new ShaderMaterial { Shader = shader };
        material.SetTexture(ShaderUniforms.MainTexture, texture?.godotTexture ?? U.Texture2D.whiteTexture.godotTexture);
        // An empty strip: the program and its vertex format are what is compiled.
        warm.Submit(TrailRibbon.Strip(TrailRibbon.FirstCapacity).GetRid(), null, material);
        if (RenderPipelineTrace.Enabled && trail)
            RenderPipelineTrace.Submit("warm-trail", trail, "trail", source, texture, material);
    }
    static string Program(string blend)=>$$"""
shader_type spatial;
render_mode unshaded, {{blend}}, cull_disabled, depth_draw_never;
uniform sampler2D main_texture : source_color, hint_default_white, filter_linear, repeat_disable;
uniform vec4 texture_st=vec4(1.0,1.0,0.0,0.0);
uniform vec4 tint=vec4(1.0);
vec4 trail_look(vec2 uv,vec4 color) {
    return textureLod(main_texture,uv*texture_st.xy+texture_st.zw,0.0)*color*tint;
}
{{TrailRibbon.ShaderCode}}
void fragment() {
    float depth;
    vec4 light=trail_light(PROJECTION_MATRIX,VIEW_MATRIX,UV,FRAGCOORD.z,depth);
    ALBEDO=light.rgb/max(light.a,1e-6);ALPHA=min(light.a,1.0);DEPTH=depth;
}
""";
    public TrailBridge(U.TrailRenderer trail,Rid scenario)
    {
        this.trail=trail;
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;
        RS.InstanceSetLayerMask(instance,0);
        RS.InstanceGeometrySetCastShadowsSetting(instance,RS.ShadowCastingSetting.Off);
    }
    public void Hide(){RS.InstanceSetVisible(instance,false);visible=false;}
    public void Flush(uint layerMask)
    {
        bool active=trail.enabled && trail.gameObject.activeInHierarchy;
        if(clearRevision!=trail.clearRevision){history.Clear();clearRevision=trail.clearRevision;frame=-1;}
        if(frame!=U.Time.frameCount)
        {
            RenderInterpolation.Drawn(trail.transform,out var head,out _);
            history.Sample(head,U.Time.time,trail.time,trail.minVertexDistance,active && trail.emitting);
            frame=U.Time.frameCount;
        }
        bool show=active && !trail.forceRenderingOff && history.Visible.Count>=2;
        if(visible!=show){RS.InstanceSetVisible(instance,show);visible=show;}
        if(layer!=layerMask){RS.InstanceSetLayerMask(instance,layerMask);layer=layerMask;}
        if(active && trail.autodestruct && U.Time.time-history.LastMovement>trail.time)U.Object.Destroy(trail.gameObject);
        if(!show)return;
        var source=trail.sharedMaterial;
        bool add=source?.shader?.name=="CustomParticleAdd";
        var shader=ShaderFor(source);
        if(material.Shader!=shader)material.Shader=shader;
        // Walls, furniture and stuck-on props are drawn in the transparent pass
        // here; the streak of a prop knocked off goes over them, as in Unity.
        int priority=ParticleBridge.SubmitPriority(source,trail.sortingOrder);
        if(material.RenderPriority!=priority)material.RenderPriority=priority;
        // CustomParticleAdd multiplies texture by vertex color, ignoring _Color.
        material.SetShaderParameter(ShaderUniforms.Tint,MeshBridge.Color(add?U.Color.white:source?.color??U.Color.white));
        var scale=source?.mainTextureScale??U.Vector2.one;var offset=source?.mainTextureOffset??U.Vector2.zero;
        material.SetShaderParameter(ShaderUniforms.TextureSt,new Vector4(scale.x,scale.y,offset.x,offset.y));
        bool flat=trail.alignment==U.LineAlignment.TransformZ;
        material.SetShaderParameter(ShaderUniforms.TransformAlignment,flat);
        if(flat)
        {
            RenderInterpolation.Drawn(trail.transform,out _,out var facing);
            material.SetShaderParameter(ShaderUniforms.PlaneNormal,MeshBridge.Vector(facing*U.Vector3.forward));
        }
        TargetSkip.Sampled(source?.mainTexture);
        var texture=source?.mainTexture?.godotTexture??U.Texture2D.whiteTexture.godotTexture;
        var rid=texture?.GetRid()??default;
        if(textureRid!=rid){material.SetTexture(ShaderUniforms.MainTexture,texture);textureRid=rid;rims=texture==null?null:TrailRibbon.RimsOf(texture);}
        ribbon.Rims=scale==U.Vector2.one && offset==U.Vector2.zero?rims:null;
        if (RenderPipelineTrace.Enabled)
            RenderPipelineTrace.Submit("trail", trail, "trail", source, source?.mainTexture, material);
        Publish();
    }
    void Publish()
    {
        var points=history.Visible;
        distances.Clear();distances.Add(0);
        for(int i=1;i<points.Count;i++)distances.Add(distances[^1]+U.Vector3.Distance(points[i-1],points[i]));
        float total=Math.Max(1e-8f,distances[^1]);
        ribbon.Begin(points.Count);
        for(int i=0;i<points.Count;i++)
        {
            float along=1-distances[i]/total;
            float uv=trail.textureMode switch {
                U.LineTextureMode.Tile=>total-distances[i],
                U.LineTextureMode.DistributePerSegment=>1-(float)i/(points.Count-1),
                _=>along};
            ribbon.Point(points[i],uv,.5f*trail.widthMultiplier*trail.widthCurve.Evaluate(along),trail.colorGradient.Evaluate(along));
        }
        ribbon.Publish(instance,material,trail.numCornerVertices);
    }
    public void Dispose(){RS.FreeRid(instance);ribbon.Dispose();material.Dispose();}
}
