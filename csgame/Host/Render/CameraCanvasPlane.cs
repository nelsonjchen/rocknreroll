// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// Screen-space camera UI occupies a real camera plane. Drawing it as a final
// 2D overlay incorrectly covers nearer original 3D sprites and result lines.
sealed class CameraCanvasPlane : IDisposable
{
    readonly U.Canvas pass;
    readonly SubViewport viewport;
    readonly NativeCanvas canvas;
    readonly QuadMesh quad=new() {Size=Vector2.One};
    readonly ShaderMaterial material=new() {Shader=Shader};
    readonly Rid instance;
    Rid scenarioNow;
    /// Move to another scenario (Render.HudWorld: HUD cameras draw from their own).
    internal void UseScenario(Rid s) { if (s == scenarioNow) return; scenarioNow = s; RS.InstanceSetScenario(instance, s); }
    internal Rid Scenario => scenarioNow;
    /// The canvas image (ViewMerge shows it without the camera's 3D pass).
    internal Texture2D Image => image ??= viewport.GetTexture();
    /// The plane's distance from its camera (the root canvas's plane distance).
    internal float Distance => pass.rootCanvas.planeDistance;
    Texture2D image;
    Transform3D? publishedTransform;
    uint publishedLayer;
    int publishedOrder=int.MinValue;
    bool visible;
    bool submitted;
    internal static readonly Godot.Shader Shader=new() {Code="""
shader_type spatial;
render_mode unshaded, cull_disabled, blend_premul_alpha, depth_draw_never;
// HDR 2D viewport contents are already linear and premultiplied.
uniform sampler2D canvas_texture : filter_nearest, repeat_disable;
void fragment() {
    vec4 color=texture(canvas_texture,UV);
    ALBEDO=color.rgb;ALPHA=color.a;
}
"""};
    public CameraCanvasPlane(Node owner,U.Canvas pass,U.Camera camera,Rid scenario,Func<Texture2D,Texture2D> textureMap=null)
    {
        this.pass=pass;
        viewport=new SubViewport {Name="Canvas "+camera.name,TransparentBg=true,Disable3D=true,UseHdr2D=true,RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
        owner.AddChild(viewport);
        canvas=new NativeCanvas {RenderCamera=camera,RenderPass=pass,TextureMap=textureMap};viewport.AddChild(canvas);
        material.SetTexture(ShaderUniforms.CanvasTexture,viewport.GetTexture());
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;RS.InstanceSetBase(instance,quad.GetRid());
        RS.InstanceGeometrySetMaterialOverride(instance,material.GetRid());
        RS.InstanceGeometrySetCastShadowsSetting(instance,RS.ShadowCastingSetting.Off);
        RS.InstanceSetVisible(instance,false);
    }
    /// Draw the canvas before the camera that shows it. Godot renders a
    /// viewport's child viewports before it; as a sibling under the host, the
    /// canvas rendered after the camera viewports, which then showed the
    /// previous frame's canvas (the UI and the game image a frame late).
    public void RenderBefore(SubViewport camera)
    {
        if (!ViewportOrder.Enabled || camera == null || ReferenceEquals(parent, camera)) return;
        if (viewport.GetParent() != camera) viewport.Reparent(camera, false);
        parent = camera; blank = false;
    }
    SubViewport parent;
    Vector2I layoutSize,layoutPixels;
    public void Hide()
    {
        viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;
        if(visible){RS.InstanceSetVisible(instance,false);visible=false;}
    }
    public void BeginFrame()=>submitted=false;
    // The image is known to hold an empty canvas at its present size.
    bool blank;
    /// Leave an empty canvas out of this frame, once its image has been drawn empty: other passes
    /// may still read that. The next Refresh puts it back. Called when the canvases have drawn.
    internal bool SkipEmpty(ulong frame)
    {
        if(!submitted || canvas.DrawnFrame!=frame || !canvas.DrewNothing){blank=false;return false;}
        if(!blank){blank=true;return false;}
        Hide();return true;
    }
    public void EndFrame(){if(!submitted)Hide();}
    internal void PrepareTarget(Vector2I size)
    {
        viewport.Size = size; blank = false;
        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }
    /// size: the camera's logical rectangle (the canvas lays out in it);
    /// pixels: its render size. The canvas rasterises at the camera's pixels
    /// (Retina, full screen), stretched from its logical layout, so text and
    /// sprites are drawn at the size they appear rather than blown up.
    public void Refresh(U.Camera camera,Vector2I size,Vector2I pixels,uint layer)
    {
        submitted=true;
        if(layoutPixels!=pixels)blank=false;
        viewport.Size=pixels;viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;
        if(layoutSize!=size || layoutPixels!=pixels)
        {
            bool stretched=pixels!=size;
            viewport.Size2DOverride=stretched?size:Vector2I.Zero;
            viewport.Size2DOverrideStretch=stretched;
            layoutSize=size;layoutPixels=pixels;canvas.RasterPixels=pixels;NativeCanvas.RedrawTexts();
        }
        canvas.Refresh(size.X,size.Y,rootsPrepared:true);
        var root=pass.rootCanvas;
        float distance=root.planeDistance;
        float height=camera.orthographic?camera.orthographicSize*2:2*distance*MathF.Tan(camera.fieldOfView*.5f*U.Mathf.Deg2Rad);
        var transform=NativeRenderHost.CameraTransform(camera.transform);
        transform.Origin+=transform.Basis*new Vector3(0,0,-distance);
        transform.Basis=transform.Basis.ScaledLocal(new Vector3(height*size.X/size.Y,height,1));
        if(publishedTransform!=transform){RS.InstanceSetTransform(instance,transform);publishedTransform=transform;}
        if(publishedLayer!=layer){RS.InstanceSetLayerMask(instance,layer);publishedLayer=layer;}
        int order=Math.Clamp(pass.sortingOrder,-128,127);
        if(publishedOrder!=order){material.RenderPriority=order;publishedOrder=order;}
        if(!visible){RS.InstanceSetVisible(instance,true);visible=true;}
    }
    public void Dispose(){RS.FreeRid(instance);quad.Dispose();material.Dispose();viewport.QueueFree();}
}
