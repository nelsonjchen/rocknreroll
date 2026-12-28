// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// Per-particle trails retain sampled positions, not stretched sprite substitutes.
// The shader expands the strip toward each camera, including render textures,
// from samples stored once (PointTrailGeometry).
sealed class ParticleTrails : IDisposable
{
    readonly U.ParticleSystem system;
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); }
    internal Rid Scenario => scenarioNow;
    readonly PointTrailGeometry geometry=new();
    readonly ShaderMaterial material=new();
    ParticleMaterialPublication materialPublication;
    readonly Dictionary<uint,Track> tracks=new();
    readonly List<uint> retired=new();
    readonly Stack<Track> spareTracks=new();
    readonly Dictionary<int,(float Along,float Width,U.Color Color)[]> profiles=new();
    readonly U.MinMaxCurve lifetime,width;
    readonly U.Gradient overLife,overTrail;
    readonly float ratio,minDistance;
    readonly bool world,dieWithParticles,sizeWidth,sizeLifetime,inheritColor;
    int revision=-1;
    /// A trail's samples, oldest first. Expired samples leave from the front by
    /// moving the start index (a list's RemoveAt(0) shifted every sample, every
    /// step: Game Over's prewarm samples 7,500 splash trails for 121 steps).
    sealed class Track
    {
        Point[] items=new Point[8];int start;
        public int Count {get;private set;}
        public U.ParticleSystem.Particle Particle;public float Lifetime;public bool Live;
        public ReadOnlySpan<Point> Points=>items.AsSpan(start,Count);
        public ref Point this[int i]=>ref items[start+i];
        public ref readonly Point Last=>ref items[start+Count-1];
        public void Add(in Point point)
        {
            if(start+Count==items.Length)
            {
                if(start>0)Array.Copy(items,start,items,0,Count);
                else Array.Resize(ref items,items.Length*2);
                start=0;
            }
            items[start+Count++]=point;
        }
        public void RemoveFirst(){start++;if(--Count==0)start=0;}
        public void Clear(){start=0;Count=0;}
    }
    readonly record struct Point(U.Vector3 Position,float Time);
    static readonly Dictionary<(bool Add,U.TextureWrapMode Wrap,U.FilterMode Filter),Shader> shaders=new();
    static Shader ShaderFor(U.Material source,U.Texture texture)
    {
        var key=(source?.shader?.name.Contains("Add",StringComparison.Ordinal)==true,ParticleTextureAddress.Mode(texture),TextureFiltering.Mode(texture));
        if(!shaders.TryGetValue(key,out var shader))
            shaders[key]=shader=new Shader {Code=Program(key.Item1?"blend_add":"blend_mix",key.Item2,key.Item3)};
        return shader;
    }
    static string Program(string blend,U.TextureWrapMode wrap,U.FilterMode filter)=>$$"""
shader_type spatial;
render_mode unshaded, {{blend}}, cull_disabled, depth_draw_never;
uniform sampler2D main_texture : source_color, {{TextureFiltering.Hint(filter)}}, {{ParticleTextureAddress.Hint(wrap)}};
{{PointTrailGeometry.ShaderUniforms}}
varying vec4 trail_color;
void vertex() {
{{PointTrailGeometry.ShaderVertex}}
    UV=trail_uv;
    vec3 tangent=(MODELVIEW_MATRIX*vec4(trail_custom0.xyz,0.0)).xyz;
    vec2 side=vec2(-tangent.y,tangent.x);
    side=length(side)>0.000001?normalize(side):vec2(1.0,0.0);
    vec4 center=MODELVIEW_MATRIX*vec4(trail_vertex,1.0);
    center.xy+=side*trail_custom0.w;
    trail_color=trail_custom1;
    POSITION=PROJECTION_MATRIX*center;
}
void fragment() {
    vec4 sampled={{TextureFiltering.Sample(filter,wrap)}}*trail_color;
    ALBEDO=sampled.rgb;ALPHA=sampled.a;
}
""";
    static bool Bool(JsonElement d,string key,bool fallback=false)=>d.TryGetProperty(key,out var v)?v.GetBoolean():fallback;
    static float Float(JsonElement d,string key,float fallback=0)=>d.TryGetProperty(key,out var v)?v.GetSingle():fallback;
    internal static bool Supports(JsonElement d)=>Float(d,"mode")==0 && Float(d,"textureMode")==0;
    public ParticleTrails(U.ParticleSystem system,JsonElement data,Rid scenario)
    {
        this.system=system;
        ratio=Float(data,"ratio",1);minDistance=Math.Max(.0001f,Float(data,"minVertexDistance",.2f));
        world=Bool(data,"worldSpace");dieWithParticles=Bool(data,"dieWithParticles",true);
        sizeWidth=Bool(data,"sizeAffectsWidth",true);sizeLifetime=Bool(data,"sizeAffectsLifetime");inheritColor=Bool(data,"inheritParticleColor",true);
        lifetime=ParticleBridge.Curve(data.GetProperty("lifetime"));width=ParticleBridge.Curve(data.GetProperty("widthOverTrail"));
        if(data.TryGetProperty("colorOverLifetime",out var c))overLife=FieldGradient(c);
        if(data.TryGetProperty("colorOverTrail",out c))overTrail=FieldGradient(c);
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;RS.InstanceSetBase(instance,geometry.Mesh.GetRid());
        RS.InstanceSetVisible(instance,false);
    }
    static U.Gradient FieldGradient(JsonElement d)=>d.TryGetProperty("maxGradient",out var g)?KatamariReroll.Data.FieldReader.GradientOf(g):null;
    void RecycleTracks()
    {
        foreach(var track in tracks.Values){track.Clear();spareTracks.Push(track);}
        tracks.Clear();
    }
    internal int SegmentCount {get;private set;}
    internal void Sample(U.Matrix4x4 transform,Func<U.ParticleSystem.Particle,float> size)
    {
        if(revision!=system.playbackRevision){revision=system.playbackRevision;RecycleTracks();}
        float now=system.time;
        bool simulationWorld=system.m_Main.simulationSpace==U.ParticleSystemSimulationSpace.World;
        U.Vector3 Stored(U.Vector3 p)=>world && !simulationWorld?transform.MultiplyPoint3x4(p):p;
        bool worldPoints=world || simulationWorld;
        foreach(var t in tracks.Values)t.Live=false;
        for(int i=0;i<system.particleCount;i++)
        {
            var p=system.particles[i];
            if(ParticleBridge.ParticleRandom(p.randomSeed,8)>ratio)continue;
            if(!tracks.TryGetValue(p.randomSeed,out var track))
            {
                track=spareTracks.TryPop(out var spare)?spare:new Track();
                track.Lifetime=p.startLifetime*lifetime.Evaluate(0,ParticleBridge.ParticleRandom(p.randomSeed,9))*(sizeLifetime?size(p):1);
                tracks[p.randomSeed]=track;
                track.Add(new Point(Stored(p.position),now));
            }
            track.Live=true;track.Particle=p;
            var position=Stored(p.position);
            if(track.Count==0 || (worldPoints?position-track.Last.Position:transform.MultiplyVector(position-track.Last.Position)).sqrMagnitude>=minDistance*minDistance)track.Add(new Point(position,now));
        }
        foreach(var pair in tracks)
        {
            var track=pair.Value;
            while(track.Count>0 && now-track[0].Time>track.Lifetime)track.RemoveFirst();
            if((!track.Live && dieWithParticles) || track.Count==0)retired.Add(pair.Key);
        }
        foreach(var seed in retired)if(tracks.Remove(seed,out var track)){track.Clear();spareTracks.Push(track);}
        retired.Clear();
    }
    internal void ShiftTime(float offset)
    {
        foreach(var track in tracks.Values)
            for(int i=0;i<track.Count;i++){ref var p=ref track[i];p=p with {Time=p.Time+offset};}
    }
    internal void AdoptRevision(int value)=>revision=value;
    internal Mesh WarmMesh=>geometry.Mesh.GetSurfaceCount()==0?null:geometry.Mesh;
    internal IEnumerable<int> PrepareStorage()
    {
        // One new sample per existing strip can land on the activation frame.
        int points=0;
        foreach(var track in tracks.Values)points+=track.Count+3;
        if(points==0)yield break;
        geometry.ReservePoints(points);
        yield return 0;
        geometry.PrepareSurface(material);
        yield return 0;
        geometry.PrepareTexture(material,points);
    }

    internal void WarmMaterial(bool sampled = false)
    {
        var renderer=system.GetComponent<U.ParticleSystemRenderer>();var materials=renderer?.m_Materials;
        var source=materials?.Length>1?materials[1]:renderer?.sharedMaterial;
        var texture=source?.mainTexture;
        if(sampled)TargetSkip.Sampled(texture);
        materialPublication.Bind(material,ShaderFor(source,texture),texture?.godotTexture??U.Texture2D.whiteTexture.godotTexture);
        if (RenderPipelineTrace.Enabled)
            RenderPipelineTrace.Submit(sampled ? "particle-trail" : "warm-particle-trail", system, "point trail", source, texture, material);
    }
    public void Flush(uint layer,bool visible,U.Matrix4x4 transform,Func<U.ParticleSystem.Particle,U.Color> color,Func<U.ParticleSystem.Particle,float> size)
    {
        RS.InstanceSetVisible(instance,visible);RS.InstanceSetLayerMask(instance,layer);
        geometry.Begin();SegmentCount=0;
        if(!visible){RecycleTracks();return;}
        Sample(transform,size);
        bool simulationWorld=system.m_Main.simulationSpace==U.ParticleSystemSimulationSpace.World;
        bool worldPoints=world || simulationWorld;
        RS.InstanceSetTransform(instance,worldPoints?Transform3D.Identity:MeshBridge.Transform(transform));
        WarmMaterial(sampled: true);

        float particleWidthScale=simulationWorld?1:transform.MultiplyVector(U.Vector3.right).magnitude;
        foreach(var pair in tracks)
        {
            var track=pair.Value;var points=track.Points;
            if(points.Length<2)continue;

            var p=track.Particle;float age=1-p.remainingLifetime/Math.Max(.0001f,p.startLifetime);
            U.Color tint=(inheritColor?color(p):U.Color.white)*(overLife?.Evaluate(age)??U.Color.white);
            float particleWidth=(sizeWidth?size(p):1)*particleWidthScale;
            // Authored width/gradient samples depend only on strip length, not
            // particle identity. Reuse exact values across equal-length strips.
            if(!profiles.TryGetValue(points.Length,out var profile))
            {
                profile=new (float,float,U.Color)[points.Length];
                for(int i=0;i<points.Length;i++){float along=(float)i/(points.Length-1);profile[i]=(along,width.Evaluate(1-along),overTrail?.Evaluate(1-along)??U.Color.white);}
                // Bound the cache for long-running, arbitrarily configured emitters.
                if(points.Length<=256)profiles[points.Length]=profile;
            }
            // The strip and its two zero-width end caps.
            geometry.ReservePoints(points.Length+2);
            for(int i=0;i<points.Length;i++)
            {
                float along=profile[i].Along;
                var position=points[i].Position;
                var tangent=points[Math.Min(i+1,points.Length-1)].Position-points[Math.Max(0,i-1)].Position;
                float halfWidth=.5f*particleWidth*profile[i].Width;
                var tintAtPoint=tint*profile[i].Color;
                if(i==0)geometry.Point(position,tangent,along,0,tintAtPoint);
                geometry.Point(position,tangent,along,halfWidth,tintAtPoint);
                if(i==points.Length-1)geometry.Point(position,tangent,along,0,tintAtPoint);
                if(i>0)SegmentCount++;
            }
        }
        float widthToLocal=worldPoints?1:1/Math.Max(.00001f,Math.Min(transform.MultiplyVector(U.Vector3.right).magnitude,Math.Min(transform.MultiplyVector(U.Vector3.up).magnitude,transform.MultiplyVector(U.Vector3.forward).magnitude)));
        geometry.Publish(material,widthToLocal);
    }
    public void Dispose(){RS.FreeRid(instance);geometry.Dispose();material.Dispose();}
}
