// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;
using RS = Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

public partial class NativeCanvas
{
    static readonly Dictionary<(int,bool,bool,bool), Shader> alphaMaskShaders = new();
    static Shader AlphaMaskShader(int count, bool sdf, bool flipU, bool page = false)
    {
        if (alphaMaskShaders.TryGetValue((count,sdf,flipU,page), out var cached)) return cached;
        var uniforms = new StringBuilder(); var tests = new StringBuilder();
        for (int i=0;i<count;i++)
        {
            uniforms.Append($"uniform sampler2D mask_texture{i} : hint_default_white, filter_linear, repeat_disable; uniform vec3 mask_u{i}; uniform vec3 mask_v{i}; uniform vec4 mask_uv{i}; uniform float mask_alpha{i}; uniform vec4 mask_fill{i}; uniform int mask_triangles_count{i}=-1; uniform vec2 mask_triangles{i}[24]; uniform int mask_image_mode{i}=0; uniform vec4 mask_border{i}; uniform vec4 mask_source_border{i}; uniform vec2 mask_tile{i}; uniform bool mask_center{i}=true;\n");
            tests.Append($"vec2 p{i}=vec2(dot(vec3(mask_position,1.0),mask_u{i}),dot(vec3(mask_position,1.0),mask_v{i})); if(any(lessThan(p{i},mask_fill{i}.xy))||any(greaterThan(p{i},mask_fill{i}.zw))) discard; if(mask_triangles_count{i}>=0) {{ bool inside=false; for(int t=0;t<mask_triangles_count{i};t++) {{ vec2 a=mask_triangles{i}[t*3];vec2 b=mask_triangles{i}[t*3+1];vec2 c=mask_triangles{i}[t*3+2];vec3 signs=vec3(cross2(b-a,p{i}-a),cross2(c-b,p{i}-b),cross2(a-c,p{i}-c));inside=inside||all(greaterThanEqual(signs,vec3(-0.000001)))||all(lessThanEqual(signs,vec3(0.000001))); }} if(!inside) discard; }} vec2 mapped{i}=p{i}; if(mask_image_mode{i}>0) {{ if(!mask_center{i} && p{i}.x>=mask_border{i}.x && p{i}.x<=1.0-mask_border{i}.z && p{i}.y>=mask_border{i}.y && p{i}.y<=1.0-mask_border{i}.w) discard; mapped{i}=vec2(image_axis(p{i}.x,mask_border{i}.x,mask_border{i}.z,mask_source_border{i}.x,mask_source_border{i}.z,mask_image_mode{i}==2,mask_tile{i}.x),image_axis(p{i}.y,mask_border{i}.y,mask_border{i}.w,mask_source_border{i}.y,mask_source_border{i}.w,mask_image_mode{i}==2,mask_tile{i}.y)); }} if(texture(mask_texture{i},mask_uv{i}.xy+mapped{i}*mask_uv{i}.zw).a*mask_alpha{i}<0.001) discard;\n");
        }
        if(sdf) uniforms.Append("uniform float sdf_gradient=6.0; uniform float sdf_weight=0.0; varying vec4 sdf_color;\n");
        string vertex=(sdf?"sdf_color=COLOR;":"")+(flipU?"UV.x=1.0-UV.x;":"");
        // One text can mix atlases with the distance in red, atlases with it in alpha and inline pictures: a negative
        // vertex alpha marks a quad to read in red (DrawTmpAtlas).
        string fragment=sdf?"vec4 texel=texture(TEXTURE,UV); vec2 atlas=vec2(textureSize(TEXTURE,0)); float pixel=max(length(vec4(dFdx(UV)*atlas,dFdy(UV)*atlas)),0.00001); float coverage=clamp(((sdf_color.a<0.0?texel.r:texel.a)-0.5+sdf_weight)*(3.0*sdf_gradient/pixel)+0.5,0.0,1.0); COLOR=vec4(sdf_color.rgb,abs(sdf_color.a)*coverage);":"";
        if(page) { uniforms.Append("uniform vec3 behind;\n"); fragment+=pageBlend; }
        var shader=new Shader { Code=$"shader_type canvas_item; {(page?"render_mode blend_premul_alpha; ":"")}varying vec2 mask_position;\n{uniforms}\nfloat cross2(vec2 a,vec2 b) {{return a.x*b.y-a.y*b.x;}}\nfloat image_axis(float p,float low,float high,float source_low,float source_high,bool tiled,float tile) {{ if(p<low) return p/max(low,0.000001)*source_low; if(p>1.0-high) return 1.0-(1.0-p)/max(high,0.000001)*source_high; float center=tiled?fract((p-low)/max(tile,0.000001)):(p-low)/max(1.0-low-high,0.000001); return source_low+center*(1.0-source_low-source_high); }}\nvoid vertex() {{mask_position=VERTEX;{vertex}}}\nvoid fragment() {{{tests}{fragment}}}" };
        alphaMaskShaders[(count,sdf,flipU,page)]=shader; return shader;
    }
    // UI graphics with an additive material (e.g. CustomParticleAdd on the GameOver
    // rain RawImage) blend additively over the canvas, as their Unity pass does.
    static readonly CanvasItemMaterial AdditiveCanvasMaterial=new(){BlendMode=CanvasItemMaterial.BlendModeEnum.Add};
    static readonly Rid additiveCanvasRid=AdditiveCanvasMaterial.GetRid();
    // CustomUI (the King's face, the Royal Rainbow) returns texture times vertex colour, unscaled by
    // alpha, and blends One/OneMinusSrcAlpha. The game draws it into RenderUI, whose own picture is
    // then blended by its alpha: that is the only time the alpha counts.
    static ShaderMaterial CustomUiMaterial(bool flipU)=>new(){Shader=new Shader{Code="shader_type canvas_item; render_mode blend_premul_alpha;"
        +(flipU?" void vertex(){UV.x=1.0-UV.x;}":"")+" void fragment(){if(COLOR.a<0.01)discard;}"}};
    static readonly ShaderMaterial CustomUiCanvasMaterial=CustomUiMaterial(false),CustomUiFlippedMaterial=CustomUiMaterial(true);
    static readonly Rid customUiRid=CustomUiCanvasMaterial.GetRid(),customUiFlippedRid=CustomUiFlippedMaterial.GetRid();
    // The Collection's item page is drawn into MainScreen, which another camera shows over its own
    // purple. REROLL's UI blend scales alpha by itself too, so a see-through picture of alpha a leaves
    // the opaque page at A=a*a+1-a and 1-A of the purple shows. Written here as one premultiplied draw
    // that leaves the page opaque: A*(a*c+(1-a)*page)+(1-A)*purple. Exact for one layer.
    const string pageBlend="float a=COLOR.a, kept=a*a+1.0-a; COLOR=vec4(kept*a*COLOR.rgb+(1.0-kept)*behind,1.0-kept*(1.0-a));";
    static readonly Shader pageShader=new(){Code="shader_type canvas_item; render_mode blend_premul_alpha; uniform vec3 behind; void fragment(){"+pageBlend+"}"};
    ShaderMaterial pageMaterial;
    U.RenderTexture pageTarget;
    Rid pageRid;
    Vector3 pageBehind;
    static readonly StringName behindName=new("behind");
    /// The material of a see-through picture on a page shown over another camera's colour, or none.
    Rid PageMaterial(U.Canvas canvas)
    {
        var target=RenderCamera?.targetTexture;
        if(ReferenceEquals(target,pageTarget)) return pageRid;
        pageTarget=target;pageRid=default;
        if(target==null || target.name!="MainScreen" || canvas.gameObject.scene.name!="UI_Collection_Mono") return default;
        foreach(var camera in U.Camera.allCameras)
        {
            if(camera.targetTexture!=null || camera.clearFlags!=U.CameraClearFlags.Color || camera.gameObject.scene.name!="UI_Collection_Mono") continue;
            var behind=MeshBridge.Color(camera.backgroundColor).SrgbToLinear();
            pageMaterial??=new ShaderMaterial{Shader=pageShader};
            pageBehind=new Vector3(behind.R,behind.G,behind.B);
            pageMaterial.SetShaderParameter(behindName,pageBehind);
            pageRid=pageMaterial.GetRid();break;
        }
        return pageRid;
    }
    // The live cousin of the 2-player choice and the Prince of the menus are drawn into a texture 3 to 6 times larger
    // than they are shown, which has mipmaps in REROLL. Here each pixel averages the texels it covers instead (all of
    // them up to 8 to 1), weighted by their alpha, so that the clear colour behind the figure does not darken its edge.
    // The small photos of the album are the same case, 4 to 8 times larger than they are shown.
    static readonly ShaderMaterial AveragedMaterial=new(){Shader=new Shader{Code="""
shader_type canvas_item;
varying vec4 tint;
void vertex(){ tint=COLOR; }
void fragment(){
    vec2 across=dFdx(UV), down=dFdy(UV), size=vec2(textureSize(TEXTURE,0));
    float shrink=max(length(across*size),length(down*size));
    if(shrink>1.5){
        int n=int(clamp(ceil(shrink),4.0,8.0));
        vec4 sum=vec4(0.0);
        for(int y=0;y<n;y++) for(int x=0;x<n;x++){
            vec4 texel=textureLod(TEXTURE,UV+across*((float(x)+0.5)/float(n)-0.5)+down*((float(y)+0.5)/float(n)-0.5),0.0);
            sum+=vec4(texel.rgb*texel.a,texel.a);
        }
        COLOR=tint*vec4(sum.rgb/max(sum.a,0.0001),sum.a/float(n*n));
    }
}
"""}};
    static readonly Rid averagedRid=AveragedMaterial.GetRid();
    readonly HashSet<UI.Graphic> additiveMaskWarnings=new();
    /// One Mask graphic's shader inputs for this canvas pass. Every graphic
    /// under the mask (the King's message: one Text per character) reads the
    /// same values, so they are computed once per pass (maskStates).
    internal sealed class MaskState
    {
        public Vector3 U, V;
        public Texture2D Texture;
        public Rid TextureRid;
        public Vector4 Uv, Fill;
        public int TriangleCount;
        public Vector2[] Triangles; // radial fills only: set every time, as before
        public int Mode;
        public Vector4 Border, SourceBorder;
        public Vector2 Tile;
        public bool Center;
        public float Alpha;
    }
    readonly Dictionary<UI.Graphic,MaskState> maskStates=new();
    readonly List<UI.Graphic> maskScratch=new();
    MaskState ComputeMask(UI.Graphic mask,U.Canvas canvas,float scale,U.Rect root)
    {
        var state=new MaskState();
        var rect=mask.rectTransform.rect;
        if(mask is UI.Image maskImage) rect=SimpleImageRect(maskImage,rect);
        var space=new CanvasSpace(RelativeMatrix(mask.transform,canvas.transform),root,scale,depthPerUnit);
        var origin=space.Point(rect.xMin,rect.yMin);
        var axes=new Transform2D(space.Point(rect.xMax,rect.yMin)-origin,space.Point(rect.xMin,rect.yMax)-origin,origin);
        var inverse=Math.Abs(axes.Determinant())>1e-8 ? axes.AffineInverse() : Transform2D.Identity;
        state.U=new Vector3(inverse.X.X,inverse.Y.X,inverse.Origin.X);
        state.V=new Vector3(inverse.X.Y,inverse.Y.Y,inverse.Origin.Y);
        TargetSkip.Shown(mask.mainTexture,RenderCamera?.targetTexture);
        var texture=mask.mainTexture?.godotTexture;
        var uv=new Vector4(0,0,1,1);
        if(mask is UI.Image image && image.overrideSprite is {} sprite && texture!=null)
            uv=new Vector4(sprite.textureRect.x/texture.GetWidth(),sprite.textureRect.y/texture.GetHeight(),sprite.textureRect.width/texture.GetWidth(),sprite.textureRect.height/texture.GetHeight());
        if(mask is UI.RawImage raw) uv=new Vector4(raw.uvRect.x,raw.uvRect.y,raw.uvRect.width,raw.uvRect.height);
        if(mask.mainTexture is U.RenderTexture) {uv.Y+=uv.W;uv.W=-uv.W;}
        state.Texture=texture; state.TextureRid=Cache?texture?.GetRid()??default:default;
        state.Uv=uv;
        var fill=new Vector4(0,0,1,1);int triangleCount=-1;
        if(mask is UI.Image {type:UI.Image.Type.Filled} filled)
        {
            float amount=Math.Clamp(filled.fillAmount,0,1);
            if(filled.fillMethod==UI.Image.FillMethod.Horizontal) {if(filled.fillOrigin==0) fill.Z=amount;else fill.X=1-amount;}
            else if(filled.fillMethod==UI.Image.FillMethod.Vertical) {if(filled.fillOrigin==0) fill.W=amount;else fill.Y=1-amount;}
            else
            {
                var triangles=ImageFill.Radial(filled.fillMethod,amount,filled.fillOrigin,filled.fillClockwise);triangleCount=triangles.Length;
                var vertices=new Vector2[24];int index=0;foreach(var triangle in triangles) foreach(var vertex in triangle) vertices[index++]=vertex;
                state.Triangles=vertices;
            }
            if(amount<=0) triangleCount=0;
        }
        state.Fill=fill; state.TriangleCount=triangleCount;
        int mode=0;var borderLocal=Vector4.Zero;var sourceBorder=Vector4.Zero;var tile=Vector2.One;bool center=true;
        if(mask is UI.Image {overrideSprite:{} borderSprite} borderImage && (borderImage.type==UI.Image.Type.Tiled || borderImage.type==UI.Image.Type.Sliced && borderImage.hasBorder))
        {
            mode=borderImage.type==UI.Image.Type.Tiled?2:1;center=borderImage.fillCenter;
            var border=borderSprite.border;float units=canvas.referencePixelsPerUnit/Math.Max(1,borderSprite.pixelsPerUnit);
            float shrinkX=Math.Min(1,rect.width/Math.Max(.001f,(border.x+border.z)*units)),shrinkY=Math.Min(1,rect.height/Math.Max(.001f,(border.y+border.w)*units));
            borderLocal=new Vector4(border.x*units*shrinkX/Math.Max(.000001f,rect.width),border.y*units*shrinkY/Math.Max(.000001f,rect.height),border.z*units*shrinkX/Math.Max(.000001f,rect.width),border.w*units*shrinkY/Math.Max(.000001f,rect.height));
            sourceBorder=new Vector4(border.x/Math.Max(.000001f,borderSprite.textureRect.width),border.y/Math.Max(.000001f,borderSprite.textureRect.height),border.z/Math.Max(.000001f,borderSprite.textureRect.width),border.w/Math.Max(.000001f,borderSprite.textureRect.height));
            tile=new Vector2((borderSprite.rect.width-border.x-border.z)*units/Math.Max(.000001f,rect.width),(borderSprite.rect.height-border.y-border.w)*units/Math.Max(.000001f,rect.height));
        }
        state.Mode=mode;state.Border=borderLocal;state.SourceBorder=sourceBorder;state.Tile=tile;state.Center=center;
        float alpha=mask.color.a*mask.canvasRenderer.GetColor().a*mask.canvasRenderer.GetAlpha()*(Cache?GroupAlphaCached(mask.transform):GroupAlpha(mask.transform));
        state.Alpha=Math.Abs(axes.Determinant())>1e-8 ? alpha : 0;
        return state;
    }
    void ApplyAlphaMasks(UI.Graphic graphic,U.Canvas canvas,float scale,U.Rect root,GraphicItem item)
    {
        var masks=maskScratch; masks.Clear();
        var shaderName=graphic.material?.shader?.name;
        // CustomUI has no stencil state, so no Mask clips it.
        if (shaderName!="CustomUI" && graphic is UI.MaskableGraphic {maskable:true})
            for(var parent=graphic.transform.parent;parent!=null;parent=parent.parent)
            {
                if(Cache)
                {
                    // Ancestors of a drawn graphic are active, so isActiveAndEnabled is the enabled flag.
                    var node=CanvasNode.Of(parent.gameObject);
                    if(node.Mask is {} maskComponent && LiveOnActive(maskComponent) && node.Graphics.Length>0 && node.Graphics[0] is var maskGraphic && LiveOnActive(maskGraphic))
                        masks.Add(maskGraphic);
                }
                else if(parent.GetComponent<UI.Mask>() is {isActiveAndEnabled:true} && parent.GetComponent<UI.Graphic>() is {isActiveAndEnabled:true} maskGraphic)
                    masks.Add(maskGraphic);
            }
        bool sdf=graphic is TMPro.TMP_Text {font.atlas.godotTexture:not null};
        bool additive=shaderName=="CustomParticleAdd" || shaderName?.Contains("Additive",StringComparison.Ordinal)==true;
        // REROLL's CustomUI pass mirrors the texture coordinates, including
        // the Royal Rainbow's full-width sprite. A plain image quad can
        // submit those UVs directly using the already-drawn canvas pipeline.
        bool flipU=shaderName=="CustomUI";
        item.MirrorQuadU = masks.Count == 0 && flipU && graphic is (UI.Image { type: UI.Image.Type.Simple } or UI.RawImage);
        flipU &= !item.MirrorQuadU;
        if(shaderName=="CustomUI") { item.SetMaterial(flipU?customUiFlippedRid:customUiRid); return; }
        if(masks.Count==0 && !sdf && !flipU) { item.SetMaterial(additive?additiveCanvasRid:graphic is UI.Image picture?(picture.overrideSprite?.texture is {Averaged:true}?averagedRid:PageMaterial(canvas)):graphic is UI.RawImage {texture: U.RenderTexture {useMipMap:true}}?averagedRid:graphic is UI.RawImage {texture: U.RenderTexture}?PageMaterial(canvas):default); return; }
        if(additive && additiveMaskWarnings.Add(graphic)) GD.PushWarning($"Additive UI material under a mask or SDF text is drawn alpha-blended: {graphic.name}");
        bool page=graphic is UI.RawImage {texture: U.RenderTexture} && PageMaterial(canvas).IsValid;
        item.SetMaskShader(AlphaMaskShader(masks.Count,sdf,flipU,page));
        if(page) item.SetMaskParameter(behindName,pageBehind);
        if(sdf && graphic is TMPro.TMP_Text tmp)
        {
            var material=tmp.fontSharedMaterial ?? tmp.font.material;
            float gradient=material?.GetFloat("_GradientScale") ?? 0;
            float ratio=material?.GetFloat("_ScaleRatioA") ?? 0;
            float weight=(tmp.fontStyle & TMPro.FontStyles.Bold)!=0 ? tmp.font.boldStyle : tmp.font.normalStyle;
            item.SetMaskParameter(ShaderUniforms.SdfGradient,gradient>0?gradient:tmp.font.m_fontInfo.Padding+1);
            item.SetMaskParameter(ShaderUniforms.SdfWeight,(weight/4+(material?.GetFloat("_FaceDilate") ?? 0))*(ratio>0?ratio:1)*.5f);
        }
        for(int i=0;i<masks.Count;i++)
        {
            var mask=masks[i];
            MaskState state;
            if(!Cache) state=ComputeMask(mask,canvas,scale,root);
            else if(!maskStates.TryGetValue(mask,out state)) maskStates[mask]=state=ComputeMask(mask,canvas,scale,root);
            item.ApplyMask(i,state);
        }
        item.SetMaterial(item.AlphaMaskRid);
    }
}
