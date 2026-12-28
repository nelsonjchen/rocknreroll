// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// The recovered game still owns ray tests, material switching and animation.
// Project the original WriteStencil plane into each camera; reject only passes
// whose recovered stencil comparison rejects reference 5. This reproduces the
// hole coverage without drawing the mask as a white surface.
// The original ball and Prince stamp 5 and 6, which the same comparison rejects, so both show whole
// through such a surface, also outside the circle: the ball as a sphere (Ball), the Prince by PrinceLead.
static class PinHoleBridge
{
    static bool initialized,maskActive;
    internal static bool Active=>maskActive;
    /// Debug readers (SeeThroughProbe): the mask and plane centre last published.
    internal static U.Renderer PublishedRenderer;
    internal static U.Vector3 PublishedCenter;
    /// Debug readers: the plane's published (drawn) axes.
    internal static U.Vector3 PublishedU,PublishedV;
    static readonly Dictionary<U.Shader,bool> stencilShaders=new();
    static void SetActive(bool value){if(maskActive==value)return;maskActive=value;if(!value)scaleTick=-1;RS.GlobalShaderParameterSet(active,value);}
    static readonly StringName active=new("reroll_hole_active"),origin=new("reroll_hole_origin"),axisU=new("reroll_hole_u"),axisV=new("reroll_hole_v"),texture=new("reroll_hole_texture"),layer=new("reroll_hole_layer"),ball=new("reroll_hole_ball");
    static Texture2D publishedTexture;
    static Rid publishedTextureRid;
    static bool texturePublished;
    // Reassigning a global sampler dirties every material that uses it, even
    // when its RID is unchanged. Pixel updates on the same texture stay live.
    internal static bool PublishTexture(Texture2D value)
    {
        var rid=value?.GetRid()??default;
        if(texturePublished && ReferenceEquals(publishedTexture,value) && publishedTextureRid==rid)return false;
        Variant global=value;using var own=global.Own();RS.GlobalShaderParameterSet(texture,global);
        publishedTexture=value;publishedTextureRid=rid;texturePublished=true;
        return true;
    }
    static U.Mesh cachedMesh;
    static U.Vector3 localOrigin,localU,localV;
    static bool validMesh;
    internal static bool RejectsMask(U.Material material)
    {
        // First-pass compiled states: ref 4 / GreaterEqual with a property-bound
        // read mask. Get fixes ref5/read7 and Simple/Transparent use Always.
        // _StencilRef's presence alone is not a shader comparison declaration.
        if(material?.shader?.name is not ("CustomStandard" or "CustomStandardNoShadow" or "CustomStandardCutout" or "CustomBackGroundHole" or "CustomBackGround2" or "MonoHole"))return false;
        int read=material.HasProperty("_StencilMask")?(int)material.GetFloat("_StencilMask"):4;
        return (4 & read)<(5 & read);
    }
    internal static void Initialize()
    {
        if(initialized)return;initialized=true;
        RS.GlobalShaderParameterAdd(active,RS.GlobalShaderParameterType.Bool,false);
        RS.GlobalShaderParameterAdd(origin,RS.GlobalShaderParameterType.Vec3,Vector3.Zero);
        RS.GlobalShaderParameterAdd(axisU,RS.GlobalShaderParameterType.Vec3,Vector3.Right);
        RS.GlobalShaderParameterAdd(axisV,RS.GlobalShaderParameterType.Vec3,Vector3.Up);
        Variant white=U.Texture2D.whiteTexture.godotTexture;using(white.Own())RS.GlobalShaderParameterAdd(texture,RS.GlobalShaderParameterType.Sampler2D,white);
        RS.GlobalShaderParameterAdd(layer,RS.GlobalShaderParameterType.Int,0);
        RS.GlobalShaderParameterAdd(ball,RS.GlobalShaderParameterType.Vec4,Vector4.Zero);
    }
    internal static bool Plane(U.Mesh mesh,out U.Vector3 o,out U.Vector3 u,out U.Vector3 v)
    {
        o=u=v=U.Vector3.zero;var points=mesh.vertices;var uv=mesh.uv;
        if(points.Length<3 || uv.Length!=points.Length)return false;
        for(int i=1;i<points.Length-1;i++)for(int j=i+1;j<points.Length;j++)
        {
            var a=uv[i]-uv[0];var b=uv[j]-uv[0];float det=a.x*b.y-a.y*b.x;if(Math.Abs(det)<1e-6f)continue;
            var edgeA=points[i]-points[0];var edgeB=points[j]-points[0];
            u=(edgeA*b.y-edgeB*a.y)/det;v=(edgeB*a.x-edgeA*b.x)/det;o=points[0]-u*uv[0].x-v*uv[0].y;
            return U.Vector3.Cross(u,v).sqrMagnitude>1e-10f;
        }
        return false;
    }
    // Only renderers whose material is the WriteStencil mask matter. Scan for
    // them when the renderer set changes, not every frame (about 1,500 in a
    // level), and re-check the material on the candidates each frame.
    // A material switched to the mask later is caught by the periodic rescan.
    static readonly List<U.Renderer> candidates=new();
    static int scannedVersion=-1,framesSinceScan;
    /// Scan the given renderers every call (contracts and callers without a version).
    internal static void Publish(IEnumerable<U.Renderer> renderers,Func<int,uint> mapLayer)=>Publish(renderers,scannedVersion,mapLayer,true);
    /// Debug (SeeThroughProbe `pinhole-hold`): draw as if no mask were up,
    /// for frame-time A/B at one spot. The game's own hole logic still runs.
    internal static bool DebugSuppressed;
    internal static void Publish(IEnumerable<U.Renderer> renderers,int version,Func<int,uint> mapLayer,bool forceScan=false)
    {
        Initialize();
        if(DebugSuppressed){SetActive(false);return;}
        if(forceScan || version!=scannedVersion || ++framesSinceScan>=60)
        {
            scannedVersion=version;framesSinceScan=0;candidates.Clear();
            foreach(var r in renderers) if(IsStencil(r)) candidates.Add(r);
        }
        foreach(var r in candidates)
        {
            if(!r || !IsStencil(r) || !r.enabled || !r.gameObject.activeInHierarchy || r.forceRenderingOff)continue;
            var mesh=r.GetComponent<U.MeshFilter>()?.sharedMesh;if(mesh==null)continue;
            TakePlane(mesh);
            if(!validMesh)continue;
            var m=r.transform.localToWorldMatrix;var u=m.MultiplyVector(localU);var v=m.MultiplyVector(localV);
            // No size at all (the Prince level with the ball) is still an open hole: the ball and the Prince show.
            var worldOrigin=m.MultiplyPoint3x4(localOrigin);
            PublishedRenderer=r;publishedOrigin=worldOrigin;PublishedCenter=m.MultiplyPoint3x4(LocalCenter);PublishedU=u;PublishedV=v;
            publishedU=u;publishedV=v;
            if(RenderInterpolation.Enabled)SampleTickScale(r);
            SetActive(true);RS.GlobalShaderParameterSet(origin,MeshBridge.Vector(worldOrigin));
            RS.GlobalShaderParameterSet(axisU,MeshBridge.Vector(u));RS.GlobalShaderParameterSet(axisV,MeshBridge.Vector(v));
            TargetSkip.Sampled(r.sharedMaterial.mainTexture);
            PublishTexture(r.sharedMaterial.mainTexture?.godotTexture??U.Texture2D.whiteTexture.godotTexture);
            RS.GlobalShaderParameterSet(layer,unchecked((int)mapLayer(r.gameObject.layer)));return;
        }
        SetActive(false);
    }
    /// Load-time preparation for a scene's mask (MeshWarm): bind its texture
    /// to the global sampler and build its plane while the area loads. The
    /// first binding dirties every material's uniforms, which on the hole's
    /// first opening cost a few milliseconds of render time. The hole stays
    /// closed until Publish finds the mask enabled.
    internal static void Prepare(U.Renderer r)
    {
        if(!r || !IsStencil(r))return;
        Initialize();
        PublishTexture(r.sharedMaterial.mainTexture?.godotTexture??U.Texture2D.whiteTexture.godotTexture);
        var mesh=r.GetComponent<U.MeshFilter>()?.sharedMesh;
        if(mesh!=null)TakePlane(mesh);
    }
    static void TakePlane(U.Mesh mesh)
    {
        if(mesh==cachedMesh)return;
        cachedMesh=mesh;MeshBridge.Build(mesh);validMesh=Plane(mesh,out localOrigin,out localU,out localV);
        if(mesh.Unread)cachedMesh=null; // REROLL's drive is away: asked for again, or the hole stayed shut for good
    }
    /// The part of the ball's box that is ball from every side; its knobs reach farther out.
    const float Core=.82f;
    static Vector4 publishedBall;
    /// The drawn ball, half its box in size; none while its own material stamps nothing.
    internal static void Ball(Vector3 centre,float extent)
    {
        var value=new Vector4(centre.X,centre.Y,centre.Z,extent*Core);
        if(value==publishedBall)return;publishedBall=value;RS.GlobalShaderParameterSet(ball,value);
    }
    static U.Vector3 LocalCenter=>localOrigin+.5f*localU+.5f*localV;
    static U.Vector3 publishedOrigin;
    /// Smooth motion: after RenderInterpolation.Present, move the published
    /// plane with the katamari's drawn pose. REROLL parents the mask to the
    /// katamari ball and faces it at the camera every frame; both are drawn
    /// between 30 Hz ticks, and the raw tick plane stepped against them. Its
    /// tick orientation is kept: a rigid copy of the ball's blended roll would
    /// turn it off the camera. Publish (earlier in the flush) still decides
    /// whether the hole is open, which material variants read the same frame.
    ///
    /// Its size is blended the same way. GameManager rescales the mask's
    /// parent (the pinhole object under the ball, and the ball itself as it
    /// grows) from tick state, so between ticks the hole drew the newest
    /// tick's size and grew in 30 Hz steps, a tick ahead of the drawn ball.
    /// The parent's world scale at the last two ticks is blended by the same
    /// tick fraction as every interpolated pose, so the hole keeps pace with
    /// the ball and lands on REROLL's size exactly at each tick's value. The
    /// open animation on the mask itself already advances every frame and is
    /// kept as it is; whether the hole is open stays a tick decision.
    internal static void FollowDrawn()
    {
        if(!maskActive || !RenderInterpolation.Enabled || !PublishedRenderer)return;
        var local=LocalCenter;var center=PublishedRenderer.transform.localToWorldMatrix.MultiplyPoint3x4(local);
        var drawn=RenderInterpolation.DrawnMatrix(PublishedRenderer.transform).MultiplyPoint3x4(local);
        PublishedCenter=drawn;
        var offset=drawn-center;
        float blended=U.Mathf.LerpUnclamped(previousTickScale,tickScale,RenderInterpolation.Alpha);
        if(blended!=tickScale && tickScale>0f && !DebugNoScaleBlend)
        {
            // Keep the drawn centre; scale the axes about it.
            float f=blended/tickScale;var u=publishedU*f;var v=publishedV*f;
            offset+=.5f*(publishedU-u)+.5f*(publishedV-v);
            PublishedU=u;PublishedV=v;
            RS.GlobalShaderParameterSet(axisU,MeshBridge.Vector(u));RS.GlobalShaderParameterSet(axisV,MeshBridge.Vector(v));
        }
        RS.GlobalShaderParameterSet(origin,MeshBridge.Vector(publishedOrigin+offset));
    }
    static U.Vector3 publishedU,publishedV;
    /// Debug A/B (probes): draw the newest tick's size between ticks.
    internal static bool DebugNoScaleBlend;
    static int scaleTick=-1;
    static float tickScale,previousTickScale;
    /// Once per tick, the mask's parent's world scale; the first tick after
    /// the hole opens (or a new mask) starts unblended.
    static void SampleTickScale(U.Renderer r)
    {
        int tick=RenderInterpolation.Ticks;
        if(tick==scaleTick && ReferenceEquals(r,scaleRenderer))return;
        var parent=r.transform.parent;float scale=parent?parent.lossyScale.x:1f;
        bool continuing=scaleTick>=0 && ReferenceEquals(r,scaleRenderer);
        previousTickScale=continuing?tickScale:scale;tickScale=scale;scaleTick=tick;scaleRenderer=r;
    }
    static U.Renderer scaleRenderer;
    static bool IsStencil(U.Renderer r)
    {
        var shader=r.sharedMaterial?.shader;if(shader==null)return false;
        if(!stencilShaders.TryGetValue(shader,out var isStencil))stencilShaders[shader]=isStencil=shader.name=="Stencil/WriteStencil";
        return isStencil;
    }
    internal static void Reset(){if(initialized)SetActive(false);scannedVersion=-1;scaleTick=-1;scaleRenderer=null;publishedTexture=null;publishedTextureRid=default;texturePublished=false;}
    internal const string Uniforms="""
global uniform bool reroll_hole_active;
global uniform vec3 reroll_hole_origin;
global uniform vec3 reroll_hole_u;
global uniform vec3 reroll_hole_v;
global uniform sampler2D reroll_hole_texture;
global uniform int reroll_hole_layer;
uniform bool reject_hole=false;
varying vec3 hole_world_position;
""";
    /// Only in programs that have the fragment part.
    internal const string BallUniform="global uniform vec4 reroll_hole_ball;";
    internal const string Fragment="""
    if(reject_hole && reroll_hole_active && (CAMERA_VISIBLE_LAYERS & uint(reroll_hole_layer))!=0u) {
        vec3 ray=hole_world_position-CAMERA_POSITION_WORLD;
        vec3 to_ball=reroll_hole_ball.xyz-CAMERA_POSITION_WORLD;
        float along=dot(to_ball,normalize(ray));
        if(along>0.0 && dot(to_ball,to_ball)-along*along<reroll_hole_ball.w*reroll_hole_ball.w) discard;
        vec3 normal=cross(reroll_hole_u,reroll_hole_v);
        float denominator=dot(ray,normal);
        if(abs(denominator)>0.00000001) {
            float distance=dot(reroll_hole_origin-CAMERA_POSITION_WORLD,normal)/denominator;
            if(distance>0.0) {
                vec3 offset=CAMERA_POSITION_WORLD+distance*ray-reroll_hole_origin;
                float uu=dot(reroll_hole_u,reroll_hole_u),vv=dot(reroll_hole_v,reroll_hole_v),uv=dot(reroll_hole_u,reroll_hole_v);
                float du=dot(offset,reroll_hole_u),dv=dot(offset,reroll_hole_v),det=uu*vv-uv*uv;
                vec2 mask_uv=vec2(du*vv-dv*uv,dv*uu-du*uv)/det;
                if(all(greaterThanEqual(mask_uv,vec2(0.0))) && all(lessThanEqual(mask_uv,vec2(1.0))) && texture(reroll_hole_texture,mask_uv).a>=1.0) discard;
            }
        }
    }
""";
}
