// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

// Original Custom/Feedback Effect (FeedbackEffect.OnRenderImage), used for the
// size-up zoom trail. Each frame Unity blends a half-resolution copy of the
// previous result, sampled at Rotate·(uv - center) + center, over the camera
// image with alpha _Blend (SrcAlpha/OneMinusSrcAlpha), then keeps the blended
// result as the next history. Here two half-size history viewports ping-pong on
// the GPU; nothing runs while the component is disabled. The game puts the
// effect on the HUD camera, which keeps the colour buffer, so Unity's source
// is the whole frame: earlier screen cameras are composited beneath it here.
sealed class FeedbackPass : IDisposable
{
    static readonly StringName historyOutName=new("history_out"),opaqueName=new("opaque"),sceneName=new("scene_texture"),historyName=new("history"),blendName=new("blend"),rotateName=new("rotate"),centerName=new("center"),linearName=new("linear_canvas");
    static readonly Shader shader=new(){Code="""
shader_type canvas_item;
render_mode unshaded;
uniform sampler2D scene_texture : filter_linear, repeat_disable;
uniform sampler2D history : filter_linear, repeat_disable;
uniform float blend;
uniform vec4 rotate;
uniform vec2 center;
uniform bool linear_canvas=false;
uniform bool history_out=false;
uniform bool opaque=false;
vec3 to_linear(vec3 c) {
    return mix(pow((c+vec3(0.055))/1.055,vec3(2.4)),c/12.92,step(c,vec3(0.04045)));
}
vec3 to_srgb(vec3 c) {
    return mix(1.055*pow(c,vec3(1.0/2.4))-vec3(0.055),c*12.92,step(c,vec3(0.0031308)));
}
void fragment() {
    vec4 scene=texture(scene_texture,UV);
    vec2 d=UV-center;
    vec4 trail=texture(history,vec2(dot(d,rotate.xy),dot(d,rotate.zw))+center);
    // REROLL runs in Linear color space: Unity blends in linear light, and the
    // history (a default sRGB RenderTexture) stores display-encoded values.
    // Scene values are linear on the HDR desktop canvas, display-encoded on LDR.
    vec3 s=linear_canvas?scene.rgb:to_linear(scene.rgb);
    vec3 rgb=mix(s,to_linear(trail.rgb),blend);
    if(history_out || !linear_canvas) rgb=to_srgb(rgb);
    // The whole composited frame is opaque, as Unity's camera image is. Without
    // earlier cameras this image may be partly transparent, so alpha blends too.
    COLOR=vec4(rgb,opaque?1.0:mix(scene.a,trail.a,blend));
}
"""};
    internal static Shader EffectShader=>shader;
    readonly SubViewport[] history=new SubViewport[2];
    readonly TextureRect[] writers=new TextureRect[2];
    readonly ShaderMaterial[] writerMaterials={new(){Shader=shader},new(){Shader=shader}};
    readonly ShaderMaterial outputMaterial=new(){Shader=shader};
    readonly System.Collections.Generic.List<TextureRect> layers=new();
    SubViewport composite;
    int target;
    // primed: a history holds a picture. A frame the engine does not draw (another window covers the game's) fills none:
    // the histories change places only after a drawing, and only one that had the writers' own canvas drawing.
    bool primed,drawn,laid;
    void Laid()=>laid=true;
    void Drawn()=>drawn|=laid;

    internal bool Active { get; private set; }

    internal void Update(FeedbackEffect effect,TextureRect output,bool linearCanvas,System.Collections.Generic.IReadOnlyList<(Texture2D Image,Material Material)> underlays=null)
    {
        if(effect==null || !effect.isActiveAndEnabled)
        {
            if(Active) Stop(output);
            return;
        }
        if(history[0]==null)
        {
            long mark=U.FrameProfile.Enabled?U.FrameProfile.Now:0;
            Create(output);
            if(mark!=0)U.FrameProfile.Section("effects.feedbackCreate",mark);
        }
        // The camera image's own pixels: screen cameras render at the window's
        // physical size, drawn into their logical rectangle.
        var size=CameraPixels(output);
        if(drawn){target=1-target;primed=true;drawn=false;}
        // Unity's accumTexture is exactly half the source (source.width / 2): each history
        // pixel then averages a 2x2 block. Any other ratio skips pixels and edges shimmer.
        // As accumTexture it keeps its size until the effect stops, also when the window changes: a new
        // size would empty it, and the trail would darken the picture. Stretched, it still fits.
        var historySize=primed?history[0].Size:new Vector2I(Math.Max(1,(int)size.X/2),Math.Max(1,(int)size.Y/2));
        if(!Active)
        {
            laid=false;foreach(var writer in writers) writer.QueueRedraw();
            RenderingServer.FramePostDraw+=Drawn;
        }
        int source=1-target;
        var scene=Composite(output,underlays,linearCanvas);
        // FeedbackEffect never sets _aspect (stays 1) and leaves _rotation at its serialized 0.
        float scale=effect._scale;
        var rotate=new Vector4(scale,0,0,scale);
        // Until one is drawn, the camera image alone goes into history (no trail yet).
        float blend=primed?effect.blend:0;
        foreach(var material in new[]{writerMaterials[target],outputMaterial})
        {
            material.SetTexture(sceneName,scene);
            material.SetTexture(historyName,history[source].GetTexture());
            material.SetShaderParameter(blendName,blend);
            material.SetShaderParameter(rotateName,rotate);
            material.SetShaderParameter(centerName,new Vector2(effect.center.x,1-effect.center.y));
            material.SetShaderParameter(linearName,linearCanvas);
            material.SetShaderParameter(historyOutName,!ReferenceEquals(material,outputMaterial));
            material.SetShaderParameter(opaqueName,underlays!=null && underlays.Count>0);
        }
        for(int i=0;i<2;i++)
        {
            history[i].Size=historySize;
            writers[i].Texture=scene;writers[i].Size=historySize;
            history[i].RenderTargetUpdateMode=i==target?SubViewport.UpdateMode.Always:SubViewport.UpdateMode.Disabled;
        }
        output.Material=outputMaterial;
        Active=true;
    }

    // Earlier screen cameras plus this one, in draw order, as one full-frame image. This one is
    // transparent whenever there are earlier ones, so its image is premultiplied like theirs.
    Texture2D Composite(TextureRect output,System.Collections.Generic.IReadOnlyList<(Texture2D Image,Material Material)> underlays,bool linearCanvas)
    {
        if(underlays==null || underlays.Count==0)
        {
            if(composite!=null) composite.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;
            return output.Texture;
        }
        int count=underlays.Count+1;
        while(layers.Count<count)
        {
            var layer=new TextureRect{ExpandMode=TextureRect.ExpandModeEnum.IgnoreSize,StretchMode=TextureRect.StretchModeEnum.Scale,MouseFilter=Control.MouseFilterEnum.Ignore};
            composite.AddChild(layer);layers.Add(layer);
        }
        // Keep the screen cameras' linear values (an LDR composite would display-encode them).
        if(composite.UseHdr2D!=linearCanvas) composite.UseHdr2D=linearCanvas;
        var pixels=CameraPixels(output);
        var size=new Vector2I(Math.Max(1,(int)pixels.X),Math.Max(1,(int)pixels.Y));
        composite.Size=size;
        for(int i=0;i<layers.Count;i++)
        {
            layers[i].Visible=i<count;
            if(i>=count) continue;
            var (image,material)=i<underlays.Count?underlays[i]:(output.Texture,NativeRenderHost.premultipliedOutput);
            layers[i].Texture=image;
            if(!ReferenceEquals(layers[i].Material,material)) layers[i].Material=material;
            layers[i].Size=size;
        }
        composite.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;
        return composite.GetTexture();
    }

    static Vector2 CameraPixels(TextureRect output)=>output.Texture is { } texture?texture.GetSize():output.Size;
    void Create(TextureRect output)
    {
        // Viewports render in creation order: the composite comes first so the
        // history writers sample this frame's image, not the previous one.
        composite=new SubViewport{Name="FeedbackComposite",TransparentBg=true,Disable3D=true,RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
        output.AddChild(composite);
        for(int i=0;i<2;i++)
        {
            history[i]=new SubViewport{Name="FeedbackHistory",TransparentBg=true,Disable3D=true,RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
            writers[i]=new TextureRect{ExpandMode=TextureRect.ExpandModeEnum.IgnoreSize,StretchMode=TextureRect.StretchModeEnum.Scale,Material=writerMaterials[i],MouseFilter=Control.MouseFilterEnum.Ignore};
            writers[i].Draw+=Laid;
            history[i].AddChild(writers[i]);
            output.AddChild(history[i]);
        }
    }

    void Stop(TextureRect output)
    {
        if(ReferenceEquals(output.Material,outputMaterial)) output.Material=null;
        foreach(var viewport in history) if(viewport!=null) viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;
        if(composite!=null) composite.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;
        Unhook();primed=drawn=false;
    }
    void Unhook(){if(Active) RenderingServer.FramePostDraw-=Drawn;Active=false;}

    public void Dispose()
    {
        Unhook();
        foreach(var viewport in history) viewport?.QueueFree();
        foreach(var material in writerMaterials) material.Dispose();
        outputMaterial.Dispose();
    }
}
