// SPDX-License-Identifier: MIT
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// Original Result2 stars use Sprites/Default, with texture supplied by Sprite.
sealed class SpriteBridge : IDisposable
{
    readonly U.SpriteRenderer renderer;
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); }
    internal Rid Scenario => scenarioNow;
    ArrayMesh mesh=new();
    readonly ShaderMaterial material=new() {Shader=shader};
    U.Sprite sprite;
    U.Material sourceMaterial;
    int revision=-1,materialRevision=-1;
    Transform3D? publishedTransform;
    Rid textureRid;
    uint layer;
    bool? visible;
    bool flippedX,flippedY;
    U.SpriteDrawMode drawMode;
    U.Vector2 drawSize;
    int sortingOrder=int.MinValue;
    // What passes the Earth's clouds shares their queue (3000, which MaterialBridge draws at 64), so distance decides
    // which is in front: the grey Eternal tags, the game's only sliced sprites, and the moon circling that Earth with
    // its halo. The moons of the small Earths in pre_earth_motion1 to 3 (no tags, no clouds) stay sorted with their glow.
    readonly bool withClouds;
    readonly record struct GeometryState(U.Sprite Sprite, bool FlipX, bool FlipY, U.SpriteDrawMode Mode, U.Vector2 Size)
    {
        internal static GeometryState Of(U.SpriteRenderer renderer) =>
            new(renderer.sprite, renderer.flipX, renderer.flipY, renderer.drawMode,
                renderer.drawMode == U.SpriteDrawMode.Sliced ? renderer.size : default);
    }
    sealed record PreparedGeometry(GeometryState State, ArrayMesh Plain, U.Mesh Lit);
    static readonly ConditionalWeakTable<U.SpriteRenderer, PreparedGeometry> prepared = new();

    internal static void PrepareGeometry(U.SpriteRenderer renderer)
    {
        if (!renderer.sprite || renderer.sprite.texture == null || renderer.drawMode == U.SpriteDrawMode.Tiled) return;
        var state = GeometryState.Of(renderer);
        if (LitSpriteBridge.Applies(renderer) || renderer.GetComponent<UVScroller>() != null)
        {
            var lit = LitSpriteBridge.Quad(renderer);
            MeshBridge.Build(lit, warm: true);
            prepared.Add(renderer, new(state, null, lit));
        }
        else
        {
            var plain = new ArrayMesh();
            var arrays = Geometry(renderer); using var own = arrays.Own();
            plain.AddSurface(arrays);
            prepared.Add(renderer, new(state, plain, null));
        }
    }

    static PreparedGeometry TakePrepared(U.SpriteRenderer renderer, bool lit)
    {
        if (!prepared.TryGetValue(renderer, out var geometry)) return null;
        prepared.Remove(renderer);
        if (geometry.State == GeometryState.Of(renderer) && (geometry.Lit != null) == lit) return geometry;
        geometry.Plain?.Dispose();
        geometry.Lit?.godotMesh?.Dispose();
        return null;
    }

    internal static U.Mesh TakePreparedLit(U.SpriteRenderer renderer) => TakePrepared(renderer, lit: true)?.Lit;

    static readonly Shader shader=new() {Code="""
shader_type spatial;
render_mode unshaded, cull_disabled, blend_mix, depth_draw_never;
uniform sampler2D sprite_texture : source_color, filter_linear, repeat_disable;
uniform vec4 tint : source_color=vec4(1.0);
void fragment(){vec4 color=texture(sprite_texture,UV)*tint;ALBEDO=color.rgb;ALPHA=color.a;}
"""};
    public SpriteBridge(U.SpriteRenderer renderer,Rid scenario)
    {
        this.renderer=renderer;withClouds=renderer.transform.parent?.parent?.name.StartsWith("GO_moonRotat",StringComparison.Ordinal)==true;
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;
        RS.InstanceSetLayerMask(instance,0);
        RS.InstanceSetBase(instance,mesh.GetRid());RS.InstanceGeometrySetMaterialOverride(instance,material.GetRid());
        RS.InstanceGeometrySetCastShadowsSetting(instance,RS.ShadowCastingSetting.Off);
    }
    public void Hide(){RS.InstanceSetVisible(instance,false);visible=false;}
    public void Flush(uint layerMask)
    {
        var next=renderer.sprite;TargetSkip.Sampled(next?.texture);var texture=next?.texture?.godotTexture;
        bool show=renderer.enabled && renderer.gameObject.activeInHierarchy && !renderer.forceRenderingOff && texture!=null && renderer.drawMode!=U.SpriteDrawMode.Tiled;
        if(visible!=show){RS.InstanceSetVisible(instance,show);visible=show;}
        if(layer!=layerMask){RS.InstanceSetLayerMask(instance,layerMask);layer=layerMask;}
        if(!show)return;
        var transform=MeshBridge.Transform(renderer.transform.localToWorldMatrix);
        // Sprite quads are flat (z = 0), so a zero Z scale changes nothing in Unity (the hub's moon
        // is scaled (0.03, 0.03, 0)). Godot drops instances with a singular basis: give it a unit normal.
        if(transform.Basis.Z.LengthSquared()<1e-20f)
        {
            var normal=transform.Basis.X.Cross(transform.Basis.Y);
            if(normal.LengthSquared()>1e-20f){var basis=transform.Basis;basis.Z=normal.Normalized();transform.Basis=basis;}
        }
        if(publishedTransform!=transform){RS.InstanceSetTransform(instance,transform);publishedTransform=transform;}
        bool changed=revision!=renderer.version || sprite!=next;
        if(sprite!=next || flippedX!=renderer.flipX || flippedY!=renderer.flipY || drawMode!=renderer.drawMode || renderer.drawMode==U.SpriteDrawMode.Sliced && drawSize!=renderer.size)
        {
            if (TakePrepared(renderer, lit: false)?.Plain is { } staged)
            {
                RS.InstanceSetBase(instance, staged.GetRid());
                mesh.Dispose();
                mesh = staged;
            }
            else
            {
                var arrays=Geometry(renderer); using var own = arrays.Own();
                mesh.ClearSurfaces();mesh.AddSurface(arrays);
            }
            sprite=next;flippedX=renderer.flipX;flippedY=renderer.flipY;drawMode=renderer.drawMode;drawSize=renderer.size;
        }
        int order=Math.Clamp(renderer.sortingOrder+(withClouds||drawMode==U.SpriteDrawMode.Sliced?64:0),-128,127);
        if(sortingOrder!=order){material.RenderPriority=order;sortingOrder=order;}
        var source=renderer.sharedMaterial;
        if(changed || !ReferenceEquals(source,sourceMaterial) || (source?.version??0)!=materialRevision)
        {
            var tint=renderer.color*(source?.color??U.Color.white);
            material.SetShaderParameter(ShaderUniforms.Tint,MeshBridge.Color(tint));sourceMaterial=source;materialRevision=source?.version??0;
        }
        revision=renderer.version;
        var nextRid=texture.GetRid();if(textureRid!=nextRid){material.SetTexture(ShaderUniforms.SpriteTexture,texture);textureRid=nextRid;}
        if (RenderPipelineTrace.Enabled)
            RenderPipelineTrace.Submit("sprite", renderer, next.name, source, next.texture, material);
    }
    internal static Godot.Collections.Array Geometry(U.SpriteRenderer renderer)
    {
        var sprite=renderer.sprite;float unit=Math.Max(.0001f,sprite.pixelsPerUnit);
        // Tight-packed sprites sample only textureRect, which sits at textureRectOffset inside the
        // full sprite rect; spanning the whole rect stretched them (HUD panicSign 2.7x wide).
        var rect=sprite.textureRect;float w=sprite.texture.width,h=sprite.texture.height;
        float x0=(sprite.textureRectOffset.x-sprite.pivot.x)/unit,y0=(sprite.textureRectOffset.y-sprite.pivot.y)/unit,x1=x0+rect.width/unit,y1=y0+rect.height/unit;
        float sx=renderer.flipX?-1:1,sy=renderer.flipY?-1:1;
        if(renderer.drawMode==U.SpriteDrawMode.Sliced) return Sliced(renderer,sprite,unit,w,h,sx,sy);
        var vertices=new[]{new Vector3(x0*sx,y0*sy,0),new Vector3(x0*sx,y1*sy,0),new Vector3(x1*sx,y1*sy,0),new Vector3(x1*sx,y0*sy,0)};
        var uv=new[]{new Vector2(rect.xMin/w,rect.yMin/h),new Vector2(rect.xMin/w,rect.yMax/h),new Vector2(rect.xMax/w,rect.yMax/h),new Vector2(rect.xMax/w,rect.yMin/h)};
        var arrays=EngineValues.SurfaceArrays();
        arrays.Put(Mesh.ArrayType.Vertex, vertices);arrays.Put(Mesh.ArrayType.TexUV, uv);arrays.Put(Mesh.ArrayType.Index, new[]{0,1,2,0,2,3});return arrays;
    }
    // Unity's sliced SpriteRenderer: a nine-patch of renderer.size around the normalized pivot. Corners
    // keep their border size and shrink together when size is smaller than the borders (REROLL's
    // Eternal tags on the Earth are talkwindow0 sliced to 7.1 x 2.2).
    static Godot.Collections.Array Sliced(U.SpriteRenderer renderer,U.Sprite sprite,float unit,float w,float h,float sx,float sy)
    {
        var rect=sprite.textureRect;var size=renderer.size;var border=sprite.border;
        float px=sprite.rect.width>0?sprite.pivot.x/sprite.rect.width:.5f,py=sprite.rect.height>0?sprite.pivot.y/sprite.rect.height:.5f;
        float left=border.x/unit,bottom=border.y/unit,right=border.z/unit,top=border.w/unit;
        float shrinkX=left+right>size.x&&left+right>0?size.x/(left+right):1,shrinkY=bottom+top>size.y&&bottom+top>0?size.y/(bottom+top):1;
        float x0=-px*size.x,y0=-py*size.y,x3=x0+size.x,y3=y0+size.y;
        var xs=new[]{x0,x0+left*shrinkX,x3-right*shrinkX,x3};
        var ys=new[]{y0,y0+bottom*shrinkY,y3-top*shrinkY,y3};
        var us=new[]{rect.xMin/w,(rect.xMin+border.x)/w,(rect.xMax-border.z)/w,rect.xMax/w};
        var vs=new[]{rect.yMin/h,(rect.yMin+border.y)/h,(rect.yMax-border.w)/h,rect.yMax/h};
        var vertices=new Vector3[16];var uv=new Vector2[16];var indices=new int[54];int n=0;
        for(int j=0;j<4;j++)for(int i=0;i<4;i++){vertices[j*4+i]=new Vector3(xs[i]*sx,ys[j]*sy,0);uv[j*4+i]=new Vector2(us[i],vs[j]);}
        for(int j=0;j<3;j++)for(int i=0;i<3;i++)
        {
            int a=j*4+i,b=a+4,c=a+5,d=a+1;
            indices[n++]=a;indices[n++]=b;indices[n++]=c;indices[n++]=a;indices[n++]=c;indices[n++]=d;
        }
        var arrays=EngineValues.SurfaceArrays();
        arrays.Put(Mesh.ArrayType.Vertex, vertices);arrays.Put(Mesh.ArrayType.TexUV, uv);arrays.Put(Mesh.ArrayType.Index, indices);return arrays;
    }
    public void Dispose(){RS.FreeRid(instance);mesh.Dispose();material.Dispose();}
}

// A SpriteRenderer whose material was switched to Standard (the Home Planet's starfield `back`,
// whose UVScroller does `materials[0].shader = Shader.Find("Standard")`) is lit and draws its
// material's _MainTex offset like any Standard mesh. Draw its sprite quad through the mesh path.
sealed class LitSpriteBridge : IDisposable
{
    readonly U.SpriteRenderer renderer;
    readonly RendererBridge bridge;
    U.Sprite sprite;
    U.Mesh mesh;
    bool flippedX,flippedY;
    static readonly int MainTex=U.Shader.PropertyToID("_MainTex");
    internal void UseScenario(Rid s) => bridge.UseScenario(s);
    public LitSpriteBridge(U.SpriteRenderer renderer,Rid scenario){this.renderer=renderer;bridge=new RendererBridge(renderer,scenario){MeshOverride=()=>mesh};}
    public static bool Applies(U.SpriteRenderer renderer)=>MaterialBridge.IsStandard(renderer.sharedMaterial?.shader?.name);
    public void Hide()=>bridge.Hide();
    public void Flush(uint layerMask,U.Light[] lights)
    {
        if(renderer.sprite!=sprite || flippedX!=renderer.flipX || flippedY!=renderer.flipY)
        {
            sprite=renderer.sprite;flippedX=renderer.flipX;flippedY=renderer.flipY;
            mesh = sprite?.texture == null ? null : SpriteBridge.TakePreparedLit(renderer) ?? Quad(renderer);
        }
        // Unity's SpriteRenderer supplies the sprite texture as the renderer's _MainTex property.
        var texture=sprite?.texture;
        if(texture!=null && !(renderer.propertyBlock?.properties.TryGetValue(MainTex,out var bound)==true && ReferenceEquals(bound,texture)))
        {
            var block=new U.MaterialPropertyBlock();renderer.GetPropertyBlock(block);block.SetTexture(MainTex,texture);renderer.SetPropertyBlock(block);
        }
        RS.InstanceSetTransform(bridge.Instance,MeshBridge.Transform(renderer.transform.localToWorldMatrix));
        bridge.Flush(layerMask,lights);
    }
    internal static U.Mesh Quad(U.SpriteRenderer renderer)
    {
        var arrays=SpriteBridge.Geometry(renderer); using var own = arrays.Own();
        var v=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();var t=arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        // Geometry is bl, tl, tr, br in sprite space. Unity sprite meshes carry no normals;
        // the quad faces the -Z side it is drawn for.
        var mesh=new U.Mesh{vertices=v.Select(p=>new U.Vector3(p.X,p.Y,0)).ToArray(),uv=t.Select(p=>new U.Vector2(p.X,p.Y)).ToArray(),
            normals=Enumerable.Repeat(new U.Vector3(0,0,-1),v.Length).ToArray(),triangles=new[]{0,1,2,0,2,3}};
        mesh.RecalculateBounds();return mesh;
    }
    public void Dispose()=>bridge.Dispose();
}
