using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Host.Render;
using U=UnityEngine;
namespace KatamariReroll.Tests;

/// Pictures and numbers of the streak behind a knocked-off prop (docs/streak-behaviour.md), to compare two
/// versions of the code that draws it. It judges nothing: TrailContract does.
/// Every path is drawn twice: "flat" (one width, 30% white, so each layer of light can be counted) and "prop" (the
/// game's own Ef_Trail, one unit wide). Positions are in widths; one sample per frame at 60 frames a second.
/// It is res://Tests/trail_look.tscn, in a window with KATAMARI_DESKTOP_RENDER_SCALE=1, and writes trail-look.json.
public partial class TrailLook : Node3D
{
    const float Alpha=.3f,Step=1f/60;
    sealed record Case(string Name,Func<int,U.Vector3> Path,int Samples=24,bool Perspective=false,float Later=0,float View=14);
    readonly List<Case> cases=new();
    readonly List<object> results=new();
    readonly List<(U.TrailRenderer Trail,TrailBridge Bridge)> crowd=new();
    /// Forty streaks at once, each going round a circle of its own. Radius and Spacing (how far apart the circles are,
    /// 1 being 2.8 by 2.5) are in widths, View is the height of the picture.
    sealed record Gathering(string Name,int Streaks,float Radius,float View,float Spacing);
    static readonly Gathering[] crowds={
        new("empty",0,1,14,1),                    // the picture without a streak
        new("bending",40,1,14,1),
        new("folding",40,.2f,14,1),               // folds over within its own width
        new("folding-near",40,.2f,2.8f,1),        // the camera close to a few of them, the others outside the picture
        new("folding-near-together",40,.2f,2.8f,.12f),  // all of them in the picture, over each other
    };
    readonly List<object> costs=new();
    int gathering=-1;
    U.GameObject prefab;
    U.TrailRenderer trail;
    TrailBridge bridge;
    Camera3D camera;
    Label label;
    string directory;
    int index=-1,wait,timed;
    bool prop;
    float now=1;
    double flushMs,gpuMs;
    long bytes;

    static U.Vector3 At(float x,float y,float z=20)=>new(x,y,z);
    void Cases()
    {
        cases.Add(new("straight",i=>At(-5.75f+i*.5f,0)));
        cases.Add(new("slanted",i=>At((-5.75f+i*.5f)*.8f,(-5.75f+i*.5f)*.6f)));
        cases.Add(new("gentle-bend",i=>At(-4*MathF.Cos(i*.1f),4*MathF.Sin(i*.1f)-2)));
        cases.Add(new("sharp-bend",i=>i<12?At(-3+i*.5f,-2):At(2.5f,-2+(i-11)*.5f)));
        cases.Add(new("sharp-bend-150",i=>i<12?At(-3+i*.5f,-2):At(2.5f-(i-11)*.5f*.866f,-2+(i-11)*.25f)));
        cases.Add(new("short-pieces",i=>At(-1.5f*MathF.Cos(i*.08f),1.5f*MathF.Sin(i*.08f)-.7f),View:7));
        cases.Add(new("tight-turn",i=>i<8?At(-.3f,-2.4f+i*.3f):i<16?At(-.3f*MathF.Cos((i-8)*MathF.PI/7),.3f*MathF.Sin((i-8)*MathF.PI/7)):At(.3f,-(i-15)*.3f),View:7));
        // A prop thrown up that falls down again, drifting slowly sideways: the top of its flight.
        cases.Add(new("doubling-back",i=>At(-1.15f+i*.1f,2-.03f*(i-11.5f)*(i-11.5f)),View:9));
        cases.Add(new("same-way-back",i=>At(0,i<12?-3+i*.5f:2.5f-(i-11)*.5f)));
        cases.Add(new("coming-to-rest",i=>At(i<12?-3+i*.5f:2.5f+(i-11)*.00001f,0)));
        foreach(int ms in new[]{100,200,300,390,410})cases.Add(new($"fading-{ms}ms",i=>At(-5.75f+i*.5f,0),Later:ms/1000f));
        cases.Add(new("outside-the-picture",i=>At(-7*16/9f-.3f,-5.75f+i*.5f)));
        cases.Add(new("across-in-perspective",i=>At(-3+i*.25f,-.5f+i*.05f,9-i*.1f),Perspective:true));
        cases.Add(new("near-the-camera",i=>At(-3+i*.13f,-.6f,14-i*.55f),Perspective:true));
        cases.Add(new("past-the-camera",i=>At(-1.5f,-.6f,14-i*.75f),Perspective:true));
        cases.Add(new("away-from-the-viewer",i=>At(.4f,.3f,4+i*.6f),Perspective:true));
        cases.Add(new("along-the-line-of-sight",i=>At(0,0,4+i*.6f),Perspective:true));
    }
    public override void _Ready()
    {
        try
        {
            AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
            KatamariReroll.Platform.WindowService.AllowFullscreen=false;
            var args=OS.GetCmdlineUserArgs();
            for(int i=0;i<args.Length-1;i++)if(args[i]=="--qa-output")directory=args[i+1];
            if(directory==null || DisplayServer.GetName()=="headless")throw new Exception("needs a window and --qa-output");
            AddChild(new WorldEnvironment{Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear}});
            camera=new Camera3D{Current=true,Near=.05f};AddChild(camera);
            Cases();
            var root=System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
            if(root!=null){var loader=new UnityLoader(new DumpStore(root));prefab=(U.GameObject)loader.Get(loader.AssetContext("sharedassets6.assets"),187);}
            Next();
        }
        catch(Exception e){Fail(e);}
    }
    U.TrailRenderer Make(bool asProp)
    {
        U.TrailRenderer made;
        if(asProp)made=U.Object.Instantiate(prefab).GetComponent<U.TrailRenderer>();
        else
        {
            made=new U.GameObject("flat").AddComponent<U.TrailRenderer>();
            made.time=.4f;made.numCornerVertices=50;
            made.sharedMaterial=new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture};
            made.colorGradient.SetKeys(new[]{new U.GradientColorKey(U.Color.white,0)},new[]{new U.GradientAlphaKey(Alpha,0),new U.GradientAlphaKey(Alpha,1)});
        }
        made.widthMultiplier=1;made.minVertexDistance=0;
        return made;
    }
    void Next()
    {
        if(++index==cases.Count){index=0;if(prop || prefab==null){Crowd();return;}prop=true;}
        bridge?.Dispose();if(trail)U.Object.DestroyImmediate(trail.gameObject);
        trail=Make(prop);bridge=new TrailBridge(trail,GetWorld3D().Scenario);
        var c=cases[index];
        camera.Projection=c.Perspective?Camera3D.ProjectionType.Perspective:Camera3D.ProjectionType.Orthogonal;
        camera.Fov=60;camera.Size=c.View;
        for(int i=0;i<c.Samples;i++)
        {
            trail.transform.position=c.Path(i);
            U.PlayerLoop.time=now+=Step;U.PlayerLoop.frameCount++;bridge.Flush(1);
        }
        if(c.Later>0){trail.emitting=false;U.PlayerLoop.time=now+=c.Later;U.PlayerLoop.frameCount++;bridge.Flush(1);}
        now+=5;wait=3;
    }
    public override void _Process(double delta)
    {
        try
        {
            if(timed>0){Time();return;}
            if(bridge==null || --wait>0)return;
            RenderingServer.ForceDraw();
            using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
            var c=cases[index];
            image.SavePng(Path.Combine(directory,$"{(prop?"prop":"flat")}-{c.Name}.png"));
            if(!prop)Measure(image,c);
            Next();
        }
        catch(Exception e){Fail(e);}
    }
    // OpenGL adds the light to the picture as it is shown, the other renderers before it is encoded for the screen.
    static readonly bool Compatibility=RenderingServer.GetCurrentRenderingMethod()=="gl_compatibility";
    static float Linear(float v)=>Compatibility?v:v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);
    /// Compares the picture with plain geometry: the points nearer to the path on screen than half a width, where the
    /// width is that of the trail at the path's distance. Pixels past either end, and those within two pixels of the
    /// rim, are left out.
    void Measure(Image image,Case c)
    {
        int w=image.GetWidth(),h=image.GetHeight();
        var pixels=image.GetData();int stride=pixels.Length/(w*h);
        var path=new List<(float X,float Y,float Radius)>();
        // The oldest point still shown, as a sample number: the trail lives 0.4 seconds.
        float first=Math.Max(0,(c.Later-.4f)/Step+c.Samples-1);
        for(float at=first;at<=c.Samples-1;at=MathF.Floor(at)+1)
        {
            int i=(int)at;var p=c.Path(i);if(at>i)p=U.Vector3.Lerp(p,c.Path(i+1),at-i);
            float scale=c.Perspective?h/(2*MathF.Tan(MathF.PI/6)*p.z):h/c.View;
            if(c.Perspective && p.z<camera.Near)break;
            path.Add((w*.5f+p.x*scale,h*.5f-p.y*scale,.5f*scale));
        }
        // Where the width grows or shrinks quickly toward the viewer the nearest point says nothing: holes and stray are -1.
        bool steady=true;
        for(int i=1;i<path.Count;i++)steady&=Math.Abs(path[i].Radius-path[i-1].Radius)<=.25f*MathF.Sqrt(MathF.Pow(path[i].X-path[i-1].X,2)+MathF.Pow(path[i].Y-path[i-1].Y,2));
        long lit=0,twice=0,thrice=0,holes=0,stray=0,inside=0;float most=0;
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            float layers=Linear(pixels[(y*w+x)*stride]/255f)/Alpha;
            if(layers>.5f)lit++;
            if(layers>1.5f)twice++;
            if(layers>2.5f)thrice++;
            most=Math.Max(most,layers);
            float depth=float.NegativeInfinity;bool beyond=false;
            for(int i=1;i<path.Count;i++)
            {
                var a=path[i-1];var b=path[i];float dx=b.X-a.X,dy=b.Y-a.Y,length=dx*dx+dy*dy;
                float t=length>0?((x+.5f-a.X)*dx+(y+.5f-a.Y)*dy)/length:0,k=Math.Clamp(t,0,1);
                float ex=x+.5f-a.X-dx*k,ey=y+.5f-a.Y-dy*k,own=a.Radius+(b.Radius-a.Radius)*k-MathF.Sqrt(ex*ex+ey*ey);
                if(own>depth){depth=own;beyond=(i==1 && t<0) || (i==path.Count-1 && t>1);}
            }
            if(beyond)continue;
            if(depth>2){inside++;if(layers<.5f)holes++;}
            else if(depth<-2 && layers>.1f)stray++;
        }
        int middle=0;for(int y=0;y<h;y++)if(Linear(pixels[(y*w+w/2)*stride]/255f)/Alpha>.5f)middle++;
        var result=new{name=c.Name,width=w,height=h,pixelsPerWidth=path.Count>0?Math.Round(path[^1].Radius*2,1):0,lit,twiceLit=twice,thriceLit=thrice,mostLayers=Math.Round(most,2),shouldBeLit=steady?inside:-1,holes=steady?holes:-1,stray=steady?stray:-1,litInMiddleColumn=middle};
        results.Add(result);GD.Print("[trail-look] "+JsonSerializer.Serialize(result));
    }
    /// The cost of each crowd, every streak with a full life of samples and a new one every frame.
    void Crowd()
    {
        bridge?.Dispose();bridge=null;if(trail)U.Object.DestroyImmediate(trail.gameObject);
        foreach(var one in crowd){one.Bridge.Dispose();U.Object.DestroyImmediate(one.Trail.gameObject);}
        crowd.Clear();
        if(++gathering==crowds.Length)
        {
            File.WriteAllText(Path.Combine(directory,"trail-look.json"),JsonSerializer.Serialize(new{renderer=RenderingServer.GetCurrentRenderingMethod(),cases=results,costs},new JsonSerializerOptions{WriteIndented=true}));
            timed=0;GetTree().Quit();return;
        }
        for(int i=0;i<crowds[gathering].Streaks;i++){var made=Make(prefab!=null);crowd.Add((made,new TrailBridge(made,GetWorld3D().Scenario)));}
        camera.Projection=Camera3D.ProjectionType.Orthogonal;camera.Size=crowds[gathering].View;
        RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(),true);
        timed=1;flushMs=gpuMs=0;bytes=0;
    }
    void Time()
    {
        var c=crowds[gathering];
        U.PlayerLoop.time=now+=Step;U.PlayerLoop.frameCount++;
        for(int i=0;i<crowd.Count;i++)
        {
            float a=timed*.12f+i;
            crowd[i].Trail.transform.position=At((-10+i%8*2.8f)*c.Spacing+c.Radius*MathF.Cos(a),(-5+i/8*2.5f)*c.Spacing+c.Radius*MathF.Sin(a));
        }
        long before=GC.GetAllocatedBytesForCurrentThread(),start=System.Diagnostics.Stopwatch.GetTimestamp();
        foreach(var one in crowd)one.Bridge.Flush(1);
        double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000.0/System.Diagnostics.Stopwatch.Frequency;
        if(timed>120){flushMs+=ms;bytes+=GC.GetAllocatedBytesForCurrentThread()-before;gpuMs+=RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid());}
        if(++timed<=420)return;
        var cost=new{crowd=c.Name,streaks=crowd.Count,frames=300,flushMsPerFrame=Math.Round(flushMs/300,4),gpuMsPerFrame=Math.Round(gpuMs/300,4),bytesPerFrame=bytes/300.0};
        costs.Add(cost);GD.Print("[trail-look] "+JsonSerializer.Serialize(cost));
        using(var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport()))image.SavePng(Path.Combine(directory,$"crowd-{c.Name}.png"));
        Crowd();
    }
    void Fail(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
}
