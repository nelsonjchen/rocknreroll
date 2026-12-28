// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

// A world-space Canvas pass: the canvas draws into its own viewport at a fixed pixel density
// and a quad shows it at the root RectTransform's world rectangle, sorted with the scene's
// transparent geometry like Unity's world canvases (REROLL's Earth "Eternal N" tags, the
// pause scene's PropCanvas3D).
sealed class WorldCanvasPlane : IDisposable
{
    // A large canvas stays within 2048 px.
    const float MaxPixels=2048;
    // The picture stands in the world at any size, so it is shown smoothly; a camera canvas's own is copied pixel by pixel.
    static readonly Godot.Shader Shader=new() {Code=CameraCanvasPlane.Shader.Code.Replace("filter_nearest","filter_linear")};
    // Raster density in pixels per canvas unit: 2, 2.8, 4, 5.7, 8... the first that is not below what the screen shows.
    // The picture has no smaller copies to shrink it with, and is made anew when the density changes: so only
    // when less than a third of it is needed. The chosen tag shrinks to half its size and swells again all the time.
    float density; // 4 until a camera shows it
    internal static float NextDensity(float now,float shown)=>
        shown<=0 ? Math.Max(now,4) : shown<=now && shown>now*.33f ? now : MathF.Pow(2,MathF.Ceiling(Math.Clamp(MathF.Log2(Math.Max(shown,.001f)),0,6)*2-.01f)/2);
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
    Transform3D? publishedTransform;
    uint publishedLayer;
    int publishedOrder=int.MinValue;
    bool visible, submitted;
    readonly System.Collections.Generic.List<UnityEngine.UI.Graphic> graphics=new();
    public WorldCanvasPlane(Node owner,U.Canvas pass,Rid scenario)
    {
        this.pass=pass;
        viewport=new SubViewport {Name="WorldCanvas",TransparentBg=true,Disable3D=true,UseHdr2D=true,RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
        owner.AddChild(viewport);
        canvas=new NativeCanvas {RenderPass=pass};viewport.AddChild(canvas);
        material.SetTexture(ShaderUniforms.CanvasTexture,viewport.GetTexture());
        instance=RS.InstanceCreate();RS.InstanceSetScenario(instance,scenario);scenarioNow=scenario;RS.InstanceSetBase(instance,quad.GetRid());
        RS.InstanceGeometrySetMaterialOverride(instance,material.GetRid());
        RS.InstanceGeometrySetCastShadowsSetting(instance,RS.ShadowCastingSetting.Off);
        RS.InstanceSetVisible(instance,false);
    }
    public void BeginFrame()=>submitted=false;
    public void EndFrame(){if(!submitted)Hide();}
    void Hide()
    {
        viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;
        if(visible){RS.InstanceSetVisible(instance,false);visible=false;}
    }
    /// shown: the pixels its cameras show a canvas unit with.
    public void Refresh(uint layer,float shown)
    {
        if(pass.rootCanvas.transform is not U.RectTransform root) return;
        NativeLayout.Refresh(root);
        if(!ContentBounds(root,out var rect)) return;
        density=NextDensity(density,shown);
        float drawn=Math.Min(density,MaxPixels/Math.Max(rect.width,rect.height));
        var size=new Vector2I(Math.Max(1,(int)MathF.Ceiling(rect.width*drawn)),Math.Max(1,(int)MathF.Ceiling(rect.height*drawn)));
        submitted=true;
        if(viewport.Size!=size) viewport.Size=size;
        viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;
        canvas.WorldScale=size.X/rect.width;canvas.WorldRect=rect;
        canvas.Refresh(size.X,size.Y,rootsPrepared:true);
        var transform=MeshBridge.Transform(root.localToWorldMatrix*U.Matrix4x4.TRS(new U.Vector3(rect.center.x,rect.center.y,0),U.Quaternion.identity,new U.Vector3(rect.width,rect.height,1)));
        // Canvases are flat; a zero Z scale (common on world canvases) must not drop the quad.
        if(transform.Basis.Z.LengthSquared()<1e-20f)
        {
            var normal=transform.Basis.X.Cross(transform.Basis.Y);
            if(normal.LengthSquared()>1e-20f){var basis=transform.Basis;basis.Z=normal.Normalized();transform.Basis=basis;}
        }
        if(publishedTransform!=transform){RS.InstanceSetTransform(instance,transform);publishedTransform=transform;}
        if(publishedLayer!=layer){RS.InstanceSetLayerMask(instance,layer);publishedLayer=layer;}
        int order=Math.Clamp(pass.sortingOrder,-128,127);
        if(publishedOrder!=order){material.RenderPriority=order;publishedOrder=order;}
        if(!visible){RS.InstanceSetVisible(instance,true);visible=true;}
    }
    // Union of the pass's active graphics in root canvas space, padded for text overhang.
    bool ContentBounds(U.RectTransform root,out U.Rect bounds)
    {
        float xMin=float.MaxValue,yMin=float.MaxValue,xMax=float.MinValue,yMax=float.MinValue;
        pass.GetComponentsInChildren(false,graphics);
        foreach(var graphic in graphics)
        {
            if(!graphic.isActiveAndEnabled || graphic.rectTransform is not { } rt) continue;
            var m=NativeCanvas.RelativeMatrix(rt,root.transform);var r=rt.rect;
            for(int corner=0;corner<4;corner++)
            {
                var p=m.MultiplyPoint3x4(new U.Vector3((corner&1)==0?r.xMin:r.xMax,(corner&2)==0?r.yMin:r.yMax,0));
                xMin=Math.Min(xMin,p.x);yMin=Math.Min(yMin,p.y);xMax=Math.Max(xMax,p.x);yMax=Math.Max(yMax,p.y);
            }
        }
        graphics.Clear();
        if(xMax<=xMin || yMax<=yMin){bounds=default;return false;}
        float padX=(xMax-xMin)*.25f,padY=(yMax-yMin)*.25f;
        bounds=new U.Rect(xMin-padX,yMin-padY,xMax-xMin+2*padX,yMax-yMin+2*padY);return true;
    }
    public void Dispose(){RS.FreeRid(instance);quad.Dispose();material.Dispose();viewport.QueueFree();}
}
