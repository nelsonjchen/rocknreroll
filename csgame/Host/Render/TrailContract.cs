// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

// Opt-in synthetic rendering and source-prefab checks, not a retail pixel oracle.
public partial class TrailContract : Node3D
{
    readonly List<string> checks=new();
    U.TrailRenderer trail;
    TrailBridge bridge;
    string directory;
    int frames;
    void Check(bool value,string message){if(!value)throw new Exception(message);checks.Add(message);}
    static bool Near(float a,float b)=>Math.Abs(a-b)<.00001f;
    public override void _Ready()
    {
        try
        {
            AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
            KatamariReroll.Platform.WindowService.AllowFullscreen=false;
            var args=OS.GetCmdlineUserArgs();
            for(int i=0;i<args.Length-1;i++)if(args[i]=="--qa-output")directory=args[i+1];
            var history=new TrailHistory();
            history.Sample(U.Vector3.zero,0,1,1,true);
            history.Sample(new(.2f,0,0),.1f,1,1,true);
            Check(history.Visible.Count==2 && history.Visible[1].x==.2f,"Subthreshold motion keeps live head on owner");
            history.Sample(new(2,0,0),.2f,1,1,true);
            Check(history.Visible.Count==2,"Subthreshold heads do not accumulate committed samples");
            history.Sample(new(4,0,0),.4f,1,1,true);
            history.Sample(new(4,0,0),1.1f,1,1,false);
            Check(history.Visible.Count==3 && Near(history.Visible[0].x,1),"Expiry interpolates tail using sample time, retaining world history");
            history.Sample(new(4,0,0),1.5f,1,1,false);
            Check(history.Visible.Count==0,"Stopped emission expires without refreshing stationary samples");
            history.Clear();history.Sample(U.Vector3.zero,2,1,.1f,true);
            Check(history.Visible.Count==1,"Clear discards previous trail completely");

            var source=new U.GameObject("trail-prototype").AddComponent<U.TrailRenderer>();
            source.time=.4f;source.minVertexDistance=.001f;source.widthMultiplier=.018f;source.numCornerVertices=50;
            source.widthCurve=new U.AnimationCurve(new U.Keyframe(0,1,0,-.127670f),new U.Keyframe(1,0,-2.163673f,0));
            source.colorGradient.SetKeys(new[]{new U.GradientColorKey(U.Color.white,0)},new[]{new U.GradientAlphaKey(.45098f,0),new U.GradientAlphaKey(0,1)});
            var clone=U.Object.Instantiate(source);
            Check(clone.time==.4f && clone.minVertexDistance==.001f && clone.widthMultiplier==.018f && clone.numCornerVertices==50,"Instantiated trail retains lifetime, distance, width and corner count");
            Check(clone.widthCurve.Evaluate(.5f)>.7f && Near(clone.colorGradient.Evaluate(.5f).a,.22549f),"Instantiated trail retains nonlinear width and alpha gradient");
            clone.widthCurve.keys=new[]{new U.Keyframe(0,9)};clone.colorGradient.alphaKeys[0]=new(1,0);
            Check(source.widthCurve.Evaluate(0)==1 && Near(source.startColor.a,.45098f),"Cloned curves and gradients are independent");
            var root=System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
            if(root!=null)
            {
                var loader=new UnityLoader(new DumpStore(root));
                var prefab=(U.GameObject)loader.Get(loader.AssetContext("sharedassets6.assets"),187);
                var actual=U.Object.Instantiate(prefab).GetComponent<U.TrailRenderer>();
                Check(actual!=null && Near(actual.time,.4f) && Near(actual.widthMultiplier,.018f) && actual.numCornerVertices==50,"Retained Ef_Trail loads and clones original renderer parameters");
                Check(actual.widthCurve.Evaluate(.5f)>.7f && Near(actual.colorGradient.Evaluate(0).a,.4509804f) && actual.sharedMaterial.shader.name=="CustomParticleAdd","Retained Ef_Trail preserves full taper, gradient and additive material");
            }
            if(DisplayServer.GetName()=="headless")
            {
                // The house's walls and the props stuck to the katamari write depth in
                // the transparent pass at priorities 1, 2 and 64.
                var streak=new U.GameObject("streak").AddComponent<U.TrailRenderer>();
                streak.time=.4f;streak.minVertexDistance=.01f;streak.sharedMaterial=new U.Material(U.Shader.Find("CustomParticleAdd"));
                using(var late=new TrailBridge(streak,GetWorld3D().Scenario))
                {
                    late.Flush(1);U.PlayerLoop.frameCount++;streak.transform.position=U.Vector3.one;late.Flush(1);
                    Check(late.Priority>64,$"The streak of a prop knocked off is drawn after the house and the stuck props (priority {late.Priority})");
                }
                U.Object.DestroyImmediate(streak.gameObject);
                GD.Print($"TRAIL_CONTRACT_PASS {checks.Count}");GetTree().Quit();return;
            }
            if(directory==null)throw new Exception("Native trail test requires guarded output directory");
            AddChild(new WorldEnvironment{Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear}});
            AddChild(new Camera3D{Projection=Camera3D.ProjectionType.Orthogonal,Size=8,Current=true});
            // Behind the trail, a wall drawn the way the house's are.
            AddChild(new MeshInstance3D{Mesh=new QuadMesh{Size=new Vector2(20,20)},Position=new Vector3(0,0,-8),MaterialOverride=new StandardMaterial3D{
                ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,AlbedoColor=Colors.Black,Transparency=BaseMaterial3D.TransparencyEnum.Alpha,DepthDrawMode=BaseMaterial3D.DepthDrawModeEnum.Always,RenderPriority=2}});
            trail=new U.GameObject("synthetic-moving-trail").AddComponent<U.TrailRenderer>();
            trail.time=.4f;trail.widthMultiplier=.4f;trail.minVertexDistance=.01f;
            trail.sharedMaterial=new U.Material(U.Shader.Find("CustomParticleAdd")){color=U.Color.clear,mainTexture=U.Texture2D.whiteTexture};
            bridge=new TrailBridge(trail,GetWorld3D().Scenario);
            Sample(new(-2,0,5),0);Sample(new(2,0,5),.1f);
        }
        catch(Exception e){Fail(e);}
    }
    void Sample(U.Vector3 position,float time)
    {
        trail.transform.position=position;U.PlayerLoop.time=time;U.PlayerLoop.frameCount++;bridge.Flush(1);
    }
    public override void _Process(double delta)
    {
        if(bridge==null)return;
        try
        {
            bridge.Flush(1);
            if(++frames%10!=0)return;
            RenderingServer.ForceDraw();
            using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
            image.SavePng(Path.Combine(directory,$"trail-{frames}.png"));
            int x=image.GetWidth()/2,y=image.GetHeight()/2;
            bool Lit(int px,int py)=>image.GetPixel(px,py).R>.7f;
            bool Dark(int px,int py)=>image.GetPixel(px,py).R<.05f;
            if(frames==10)
            {
                Check(Lit(x,y) && Lit(x,y+12) && Dark(x,y+24),"Native trail draws over the wall behind it, has world-unit width and ignores the material tint");
                var parent=new U.GameObject("moving-parent");trail.transform.SetParent(parent.transform,true);
                parent.transform.position=new(0,1,0);parent.transform.localScale=new(2,2,2);
                Sample(new(2,1,5),.2f);
            }
            else if(frames==20)
            {
                Check(Lit(x-90,y) && Dark(x-90,y-90),"Moving and scaling parent preserves the old world-space wake");
                trail.enabled=false;bridge.Hide();
            }
            else if(frames==30)
            {
                Check(Dark(x-90,y),"Disabled trail hides its native geometry");
                trail.enabled=true;trail.Clear();Sample(new(-2,0,5),1);Sample(new(2,0,5),1.1f);
            }
            else if(frames==40)
            {
                Check(Lit(x,y),"Clear and reenable create a fresh native trail");
                trail.emitting=false;Sample(new(2,0,5),1.6f);
            }
            else if(frames==50)
            {
                Check(Dark(x,y),"Native trail disappears after its lifetime");
                // One layer of an additive trail at 0.3: a curve whose samples are closer than its width.
                trail.time=10;trail.numCornerVertices=50;trail.emitting=true;
                trail.colorGradient.SetKeys(new[]{new U.GradientColorKey(U.Color.white,0)},new[]{new U.GradientAlphaKey(.3f,0),new U.GradientAlphaKey(.3f,1)});
                trail.Clear();for(int i=0;i<=15;i++)Sample(new(MathF.Sin(i*.1f),1-MathF.Cos(i*.1f),5),2+i*.01f);
            }
            else if(frames==60)
            {
                Layers(image,"curve");
                trail.Clear();Sample(new(-2,-1,5),3);Sample(new(1,-1,5),3.01f);Sample(new(1,2,5),3.02f);
            }
            else if(frames==70)
            {
                Layers(image,"sharp corner");
                float scale=image.GetHeight()/8f;
                Check(image.GetPixel(x+(int)(1.06f*scale),y+(int)(1.06f*scale)).R>.2f,"The outside of a sharp corner is rounded off, not left open");
                // Local alignment: the strip lies in the trail's own plane, whatever the camera sees of it.
                trail.colorGradient.SetKeys(new[]{new U.GradientColorKey(U.Color.white,0)},new[]{new U.GradientAlphaKey(1,0),new U.GradientAlphaKey(1,1)});
                trail.alignment=U.LineAlignment.TransformZ;trail.numCornerVertices=10;
                trail.transform.rotation=U.Quaternion.identity;
                trail.Clear();Sample(new(-2,0,5),4);Sample(new(0,0,5),4.01f);Sample(new(2,0,5),4.02f);
            }
            else if(frames==80)
            {
                Check(Lit(x+40,y) && Lit(x+40,y+12) && Lit(x+40,y-12) && Dark(x+40,y+24) && Dark(x+40,y-24),"A trail in its own plane has its full width when the plane faces the camera");
                trail.transform.rotation=U.Quaternion.Euler(60,0,0);trail.Clear();Sample(new(-2,0,5),5);Sample(new(0,0,5),5.01f);Sample(new(2,0,5),5.02f);
            }
            else if(frames==90)
            {
                Check(Lit(x+40,y+6) && Lit(x+40,y-6) && Dark(x+40,y+12) && Dark(x+40,y-12),"Half as wide when the plane is tilted by 60 degrees");
                trail.transform.rotation=U.Quaternion.Euler(90,0,0);trail.Clear();Sample(new(-2,0,5),6);Sample(new(0,0,5),6.01f);Sample(new(2,0,5),6.02f);
            }
            else
            {
                Check(Dark(x+40,y+4) && Dark(x+40,y-4),"Seen edge-on it has no width");
                File.WriteAllText(Path.Combine(directory,"trail-contract.json"),JsonSerializer.Serialize(new{passed=true,scope="synthetic and retained prefab; no original gameplay parity claim",checks},new JsonSerializerOptions{WriteIndented=true}));
                bridge.Dispose();bridge=null;GD.Print($"TRAIL_CONTRACT_PASS {checks.Count}");GetTree().Quit();
            }
        }
        catch(Exception e){Fail(e);}
    }
    /// Added light may not pile up where a trail bends: no pixel is brighter than the plain strip.
    void Layers(Image image,string shape)
    {
        var lit=new int[256];int brightest=0;
        for(int y=0;y<image.GetHeight();y++)for(int x=0;x<image.GetWidth();x++){int v=image.GetPixel(x,y).R8;lit[v]++;brightest=Math.Max(brightest,v);}
        int plain=Array.IndexOf(lit,lit[8..].Max(),8);
        GD.Print($"[trail] {shape}: {lit[plain]} pixels at {plain}, brightest {brightest}");
        Check(lit[plain]>1000 && brightest<=plain+4,$"Trail, {shape}: the brightest pixel is {brightest}, the plain strip {plain}");
    }
    void Fail(Exception e){bridge?.Dispose();bridge=null;GD.PushError(e.ToString());GetTree().Quit(1);}
}
