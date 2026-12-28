using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using KatamariReroll.Host.Render;
using U=UnityEngine;
namespace KatamariReroll.Tests;

/// The shape of a streak, held against docs/streak-behaviour.md: strips given sample by sample to TrailRibbon, drawn
/// as 30% white light so that layers can be counted, and compared with plain geometry (all points within half a width
/// of the path as the camera sees it). TrailLook has the pictures and the cost; this has what can be judged.
public partial class TrailShapeContract : Node3D
{
    const float Alpha=.3f,Fov=60;
    sealed record Sample(U.Vector3 At,float Half=.5f);
    sealed record Case(string Name,Sample[] Path,float Twice=0,float Thrice=0,float Holes=.001f,float Stray=.001f,
        bool Perspective=false,float View=14,int Corners=50,Basis? Turned=null,bool Nothing=false,string SameAs=null,Transform3D? Second=null,bool Soft=false,bool Edge=false,float Wall=0,bool Round=false);
    sealed record Drawn(float[] Layers,int Width,int Height)
    {
        internal float At(int x,int y)=>Layers[y*Width+x];
        internal long Lit(float above=.5f)=>Layers.LongCount(v=>v>above);
    }
    readonly List<Case> cases=new();
    readonly List<string> failures=new();
    readonly Dictionary<string,Drawn> pictures=new();
    static readonly bool Compatibility=RenderingServer.GetCurrentRenderingMethod()=="gl_compatibility";
    Camera3D camera,other;
    SubViewport aside;
    string directory;
    Rid instance;
    ShaderMaterial material;
    TrailRibbon ribbon;
    int index=-1,wait,checks;

    // A fold is judged with a streak like the player's: it narrows, fades and has soft rims.
    const float Steepest=.09f;  // layers that may lie between two pixels a 720th of the picture's height apart; the soft rim alone has .03 to .05
    MeshInstance3D wall;
    static readonly float[] narrow=Enumerable.Range(0,64).Select(i=>Math.Min(1,(i+2)*1.6f/64)).ToArray();   // how far the light of `Round` reaches

    static U.Vector3 V(float x,float y,float z=20)=>new(x,y,z);
    static Sample[] Path(int count,Func<int,U.Vector3> at,float half=.5f)=>Enumerable.Range(0,count).Select(i=>new Sample(at(i),half)).ToArray();
    static Sample[] Corner(float degrees,float before,float after,float reach=3)
    {
        float a=degrees*MathF.PI/180;var path=new List<Sample>();
        for(int i=(int)(reach/before);i>0;i--)path.Add(new(V(-i*before,-1)));
        for(int i=0;i<=reach/after;i++)path.Add(new(V(i*after*MathF.Cos(a),-1+i*after*MathF.Sin(a))));
        return path.ToArray();
    }
    void Cases()
    {
        var straight=Path(24,i=>V(-5.75f+i*.5f,0));
        cases.Add(new("straight",straight));
        // Rule 1: a width that shrinks evenly between two samples.
        cases.Add(new("taper",[new(V(-5,0),.1f),new(V(5,0),1)],Holes:.002f,Stray:.002f));
        // Rule 1 and 2: the path runs into the depth, for both kinds of camera.
        cases.Add(new("depth-orthogonal",Path(20,i=>V(-3+i*.3f,-1+i*.1f,8+i*2))));
        cases.Add(new("depth-perspective",Path(20,i=>V(-3+i*.3f,-.5f+i*.05f,9-i*.15f)),Perspective:true));
        // Rule 4: bends of half a width and more, with samples near and far apart.
        foreach(var (radius,step) in new[]{(.55f,.05f),(.55f,.2f),(.8f,.03f),(1.5f,.1f),(3f,.7f)})
            cases.Add(new($"bend-{radius}-{step}",Path((int)(MathF.PI*radius/step)+1,i=>V(-radius*MathF.Cos(i*step/radius),radius*MathF.Sin(i*step/radius))),Twice:.001f,Holes:.002f,View:7));
        // Rule 5: one corner shows one layer up to 90 degrees, however the samples fall on either side.
        foreach(float degrees in new[]{20f,45,90})
            foreach(var (before,after) in new[]{(3f,3f),(.5f,.5f),(.07f,.07f),(.3f,.5f),(.13f,.41f)})
                cases.Add(new($"corner-{degrees}-{before}-{after}",Corner(degrees,before,after),Twice:.005f,Holes:.005f,Stray:.002f,View:9));
        foreach(float degrees in new[]{-130f,150,175})cases.Add(new($"corner-{degrees}",Corner(degrees,.5f,.4f),Twice:1,Thrice:.002f,Holes:.01f,Stray:.005f,View:9));
        // The same path again: two layers are allowed, the round end at the return may miss.
        cases.Add(new("back-again",Path(24,i=>V(0,i<12?-3+i*.5f:2.5f-(i-11)*.5f)),Twice:1,Thrice:.002f,Holes:.065f,Stray:.005f));
        cases.Add(new("zigzag",Path(20,i=>V(-4+i*.45f,i%2*.6f)),Twice:1,Thrice:.05f,Holes:.01f,Stray:.005f,View:10));
        // Rule 6: with no corner vertices the outside is cut straight, not open.
        cases.Add(new("cut-corner",Corner(90,.5f,.5f),Twice:.005f,Holes:.02f,Stray:.002f,View:9,Corners:0));
        // A streak that folds over within less than its own width shows no hard edge at the fold.
        Sample[] Fading(int count,Func<int,U.Vector3> at)=>Path(count,at).Select((s,i)=>s with{Half=.5f*MathF.Sqrt((i+.5f)/count)}).ToArray();
        Sample[] Bent(float degrees){var path=Corner(degrees,.5f,.4f);return Fading(path.Length,i=>path[i].At);}
        cases.Add(new("fold-narrow",Fading(24,i=>V(-1.15f+i*.1f,2-.03f*(i-11.5f)*(i-11.5f))),View:7,Soft:true));
        // A thrown prop, frame by frame, while the old end comes up to the fold and passes it.
        foreach(int first in new[]{0,6,10,14,17})
            cases.Add(new($"fold-flight-{first}",Fading(24,i=>V((i+first-18)*.04f,1.5f-.02f*(i+first-18)*(i+first-18))),View:9,Soft:true));
        cases.Add(new("fold-tight-turn",Fading(24,i=>i<8?V(-.3f,-2.4f+i*.3f):i<16?V(-.3f*MathF.Cos((i-8)*MathF.PI/7),.3f*MathF.Sin((i-8)*MathF.PI/7)):V(.3f,-(i-15)*.3f)),View:7,Soft:true));
        foreach(float degrees in new[]{90f,150,175})
            cases.Add(new($"fold-corner-{degrees}",Bent(degrees),View:7,Soft:true));
        cases.Add(new("fold-back-again",Fading(24,i=>V(0,i<12?-3+i*.5f:2.5f-(i-11)*.5f)),View:7,Soft:true));
        cases.Add(new("fold-perspective",Fading(24,i=>V((i-14)*.05f,1.5f-.02f*(i-14)*(i-14),6+i*.1f)),Perspective:true,Soft:true));
        // Round a circle so tight that the rays from the path meet in its middle, not quite half way round, as in the folding
        // crowds of TrailLook. Like the player's texture this light narrows toward the prop. Only the middle is judged.
        foreach(float step in new[]{.12f,.06f})
        {
            Sample[] Circle(float side)=>Fading((int)(2.76f/step)+1,i=>V(.2f*MathF.Cos(i*step),.2f*side*MathF.Sin(i*step)));
            cases.Add(new($"fold-circle-{step}",Circle(1),View:2.8f,Soft:true,Round:true));
            cases.Add(new($"fold-circle-right-{step}",Circle(-1),View:2.8f,Soft:true,Round:true));
            cases.Add(new($"plane-fold-circle-{step}",Circle(1),Turned:Basis.Identity,SameAs:$"fold-circle-{step}",View:2.8f,Soft:true,Round:true));
        }
        cases.Add(new("fold-circle-perspective",Fading(24,i=>V(.2f*MathF.Cos(i*.12f),.2f*MathF.Sin(i*.12f),2.5f)),Perspective:true,Soft:true,Round:true));
        // The last of a streak: one short piece, from a point to the full width. Its slanted rims are as soft as any other.
        cases.Add(new("fold-remnant",[new(V(-.15f,0),0),new(V(.15f,0))],View:1.4f,Soft:true));
        // And that check sees an edge when there is one: from here on the streak has only three quarters of its light.
        cases.Add(new("hard-edge",Fading(24,i=>V((i-12)*.04f,1.5f-.02f*(i-12)*(i-12))),View:9,Soft:true,Edge:true));
        // What stands before the streak hides it, what stands behind it does not.
        var near=Path(24,i=>V(-3+i*.25f,0,9));
        foreach(bool deep in new[]{false,true})foreach(float at in new[]{8.8f,9.2f})
            cases.Add(new($"wall-{(deep?"perspective":"orthogonal")}-{at}",near,Perspective:deep,Wall:at));
        // Rule 9: samples in one place change nothing.
        cases.Add(new("doubled",straight.SelectMany(s=>new[]{s,s,s with{At=s.At+V(1e-5f,1e-5f,0)}}).ToArray(),SameAs:"straight"));
        cases.Add(new("doubled-corner",Corner(90,.5f,.5f).SelectMany(s=>Enumerable.Repeat(s,40)).ToArray(),SameAs:"corner-90-0.5-0.5",Twice:.005f,Holes:.005f,Stray:.002f,View:9));
        // Rule 13: what is no number is left out.
        cases.Add(new("no-number",straight.SelectMany(s=>new[]{s,new Sample(V(float.NaN,0)),new Sample(V(0,float.PositiveInfinity)),new Sample(s.At,float.NaN)}).ToArray(),SameAs:"straight"));
        cases.Add(new("one-place",Path(24,_=>V(0,0)),Nothing:true));
        cases.Add(new("line-of-sight",Path(24,i=>V(0,0,4+i*.6f)),Perspective:true,Nothing:true));
        // More samples than one row of the texture holds: the first and the last must both be there.
        cases.Add(new("many",Path(2500,i=>V(-5.75f+i*11.5f/2499,0)),SameAs:"straight"));
        // A long path is drawn in another way than a short one; that must not be seen.
        var bend=Path(16,i=>V(-1.5f*MathF.Cos(i*.12f),1.5f*MathF.Sin(i*.12f)));
        cases.Add(new("short-bend",bend,Twice:.001f,Holes:.002f,View:7));
        cases.Add(new("long-bend",Path(151,i=>U.Vector3.Lerp(bend[i/10].At,bend[Math.Min(i/10+1,15)].At,i%10*.1f)),SameAs:"short-bend",Twice:.001f,Holes:.002f,View:7));
        // Rule 2: another camera sees its own strip in the same frame, from the side and rolled over.
        var second=new Transform3D(Basis.FromEuler(new(.3f,-.9f,.5f)),new Vector3(-12,3,-10));
        cases.Add(new("second-camera",Corner(90,.5f,.5f),Twice:.005f,Holes:.005f,Stray:.002f,Perspective:true,Second:second));
        // The strip in a plane of its own: whole, half, and seen on edge.
        cases.Add(new("plane",straight,Turned:Basis.Identity,SameAs:"straight"));
        cases.Add(new("plane-corner",Corner(90,.5f,.5f),Turned:Basis.Identity,Twice:.005f,Holes:.005f,Stray:.002f,View:9));
        cases.Add(new("plane-60",straight,Turned:new Basis(Vector3.Right,MathF.PI/3)));
        cases.Add(new("plane-90",straight,Turned:new Basis(Vector3.Right,MathF.PI/2),Nothing:true));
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
            camera=new Camera3D{Current=true,Near=.05f,Fov=Fov};AddChild(camera);
            aside=new SubViewport{Size=GetWindow().Size,World3D=GetWorld3D(),RenderTargetUpdateMode=SubViewport.UpdateMode.Always};AddChild(aside);
            other=new Camera3D{Current=true,Near=.05f,Fov=Fov};aside.AddChild(other);
            Memory();Cases();Next();
        }
        catch(Exception e){Fail(e);}
    }
    static ShaderMaterial Light(bool soft=false,bool edge=false,bool round=false)
    {
        var made=new ShaderMaterial{Shader=new Shader{Code=$$"""
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never;
vec4 trail_look(vec2 uv,vec4 color) { {{(round?"color.a*=.5;uv.y=.5+(uv.y-.5)/min(1.6*uv.x+.001,1.0);if(abs(uv.y-.5)>=.5)return vec4(0.0);":"")}}{{(soft?"color.a*=1.0-(2.0*uv.y-1.0)*(2.0*uv.y-1.0);":"")}}{{(edge?"if(uv.x>.4)color.a*=.75;":"")}}return color; }
{{TrailRibbon.ShaderCode}}
void fragment() {
    float depth;vec4 light=trail_light(PROJECTION_MATRIX,VIEW_MATRIX,UV,FRAGCOORD.z,depth);
    ALBEDO=light.rgb/max(light.a,1e-6);ALPHA=min(light.a,1.0);DEPTH=depth;
}
"""}};
        return made;
    }
    static void Give(TrailRibbon ribbon,Rid instance,ShaderMaterial material,Sample[] path,int corners,bool fading=false)
    {
        ribbon.Begin(path.Length);
        for(int i=0;i<path.Length;i++)ribbon.Point(path[i].At,1-(float)i/path.Length,path[i].Half,new U.Color(1,1,1,fading?Alpha*i/path.Length:Alpha));
        ribbon.Publish(instance,material,corners);
    }
    void Check(bool good,string what){checks++;if(!good){failures.Add(what);GD.Print("FAIL "+what);}}
    /// A frame leaves nothing for the garbage collector.
    void Memory()
    {
        var one=RenderingServer.InstanceCreate();using var own=Light();using var strip=new TrailRibbon();
        var path=Path(50,i=>V(i*.1f,0));
        for(int i=0;i<20;i++)Give(strip,one,own,path,50);
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<100;i++)Give(strip,one,own,path,50);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Check(bytes==0,$"100 frames of a streak allocate {bytes} bytes");
        RenderingServer.FreeRid(one);
    }
    void Clear()
    {
        if(ribbon==null)return;
        RenderingServer.FreeRid(instance);ribbon.Dispose();material.Dispose();ribbon=null;
    }
    void Next()
    {
        Clear();
        if(++index==cases.Count){Finish();return;}
        var c=cases[index];
        camera.Projection=c.Perspective?Camera3D.ProjectionType.Perspective:Camera3D.ProjectionType.Orthogonal;camera.Size=c.View;
        instance=RenderingServer.InstanceCreate();RenderingServer.InstanceSetScenario(instance,GetWorld3D().Scenario);
        material=Light(c.Soft,c.Edge,c.Round);ribbon=new TrailRibbon{Rims=c.Round?narrow:null};
        material.SetShaderParameter(ShaderUniforms.TransformAlignment,c.Turned!=null);
        if(c.Turned is { } turned)material.SetShaderParameter(ShaderUniforms.PlaneNormal,turned*new Vector3(0,0,-1));
        Give(ribbon,instance,material,c.Path,c.Corners,c.Soft);
        wall?.QueueFree();wall=null;
        if(c.Wall>0)
        {
            wall=new MeshInstance3D{Mesh=new QuadMesh{Size=new Vector2(20,20)},Position=new Vector3(10,0,-c.Wall),
                MaterialOverride=new StandardMaterial3D{ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,AlbedoColor=Colors.Black}};
            AddChild(wall);
        }
        if(c.Second is { } second)other.Transform=second;
        wait=3;
    }
    static float Linear(float v)=>Compatibility?v:v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);
    Drawn Read(string name,Viewport from)
    {
        RenderingServer.ForceDraw();
        using var image=ViewportImage.Read(from);
        image.SavePng(System.IO.Path.Combine(directory,name+".png"));
        int w=image.GetWidth(),h=image.GetHeight();var pixels=image.GetData();int stride=pixels.Length/(w*h);
        var layers=new float[w*h];
        for(int i=0;i<layers.Length;i++)layers[i]=Linear(pixels[i*stride]/255f)/Alpha;
        return new(layers,w,h);
    }
    public override void _Process(double delta)
    {
        if(ribbon==null || --wait>0)return;
        try{var c=cases[index];var drawn=Read(c.Name,c.Second!=null?aside:GetViewport());pictures[c.Name]=drawn;Judge(c,drawn);Next();}
        catch(Exception e){Fail(e);}
    }
    void Judge(Case c,Drawn drawn)
    {
        long lit=drawn.Lit(),twice=drawn.Lit(1.5f),thrice=drawn.Lit(2.5f);
        if(c.Nothing){Check(drawn.Lit(.1f)<=drawn.Width,$"{c.Name}: {drawn.Lit(.1f)} pixels lit, nothing should be");return;}
        if(c.SameAs!=null)
        {
            long differ=Differ(drawn,pictures[c.SameAs]);
            GD.Print($"[trail-shape] {c.Name}: {differ} of {lit} pixels differ from {c.SameAs}");
            Check(differ<=lit*.001f,$"{c.Name}: {differ} of {lit} pixels differ from {c.SameAs}");
        }
        if(c.Wall>0)
        {
            long right=Enumerable.Range(0,drawn.Layers.Length).LongCount(i=>i%drawn.Width>drawn.Width/2+2 && drawn.Layers[i]>.1f);
            bool before=c.Wall<c.Path[0].At.z;
            GD.Print($"[trail-shape] {c.Name}: lit {lit}, of these {right} where the wall is");
            Check(before?right==0:right>lit*.4f,$"{c.Name}: {right} of {lit} lit pixels lie where a wall stands {(before?"before":"behind")} the streak");
            return;
        }
        if(c.Soft){Smooth(c,drawn);return;}
        // A plane tilted about the path narrows the strip evenly.
        float narrow=c.Turned is { } turned?Math.Abs(turned.Z.Z):1;
        int w=drawn.Width,h=drawn.Height;var path=new List<(float X,float Y,float Radius)>();
        foreach(var s in c.Path)
        {
            if(!float.IsFinite(s.At.x+s.At.y+s.At.z+s.Half))continue;
            var at=(c.Second??Transform3D.Identity).AffineInverse()*new Vector3(s.At.x,s.At.y,-s.At.z);
            float scale=c.Perspective?h/(2*MathF.Tan(Fov*MathF.PI/360)*-at.Z):h/c.View;
            var next=(X:w*.5f+at.X*scale,Y:h*.5f-at.Y*scale,Radius:s.Half*scale*narrow);
            if(path.Count==0 || Math.Abs(next.X-path[^1].X)+Math.Abs(next.Y-path[^1].Y)>.01f)path.Add(next);
        }
        long holes=0,stray=0;
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            float depth=float.NegativeInfinity;bool beyond=false;
            for(int i=1;i<path.Count;i++)
            {
                var a=path[i-1];var b=path[i];float dx=b.X-a.X,dy=b.Y-a.Y;
                float t=((x+.5f-a.X)*dx+(y+.5f-a.Y)*dy)/(dx*dx+dy*dy),k=Math.Clamp(t,0,1);
                float ex=x+.5f-a.X-dx*k,ey=y+.5f-a.Y-dy*k,own=a.Radius+(b.Radius-a.Radius)*k-MathF.Sqrt(ex*ex+ey*ey);
                // Rule 8: past the ends nothing may be lit, but it is no hole either.
                if(own>depth){depth=own;beyond=(i==1 && t<0) || (i==path.Count-1 && t>1);}
            }
            float layers=drawn.At(x,y);
            if(!beyond && depth>1.5f && layers<.5f)holes++;
            if(depth<-1.5f && layers>.1f)stray++;
        }
        GD.Print($"[trail-shape] {c.Name}: lit {lit}, twice {twice}, thrice {thrice}, holes {holes}, stray {stray}");
        Check(lit>500,$"{c.Name}: only {lit} pixels are lit");
        Check(twice<=lit*c.Twice+2,$"{c.Name}: {twice} of {lit} pixels have two layers");
        Check(thrice<=lit*c.Thrice+2,$"{c.Name}: {thrice} of {lit} pixels have three layers");
        Check(holes<=lit*c.Holes+2,$"{c.Name}: {holes} holes in {lit} pixels");
        Check(stray<=lit*c.Stray+2,$"{c.Name}: {stray} pixels outside the strip, of {lit}");
        if(c.Name=="straight")
        {
            int left=Enumerable.Range(0,w).First(x=>drawn.At(x,h/2)>.5f),right=Enumerable.Range(0,w).Last(x=>drawn.At(x,h/2)>.5f);
            Check(Math.Abs(left-path[0].X)<=1 && Math.Abs(right+1-path[^1].X)<=1,$"straight: it runs from {left} to {right+1}, the path from {path[0].X:0.0} to {path[^1].X:0.0}");
            int high=Enumerable.Range(0,h).Count(y=>drawn.At(w/2,y)>.5f);
            Check(Math.Abs(high-h/c.View)<=2,$"straight: {high} pixels wide, for {h/c.View:0.0}");
        }
    }
    /// Pixels that are brighter or darker than all of the other picture's within one pixel of the place. An edge may so
    /// lie a part of a pixel elsewhere: a plain strip ends at a pixel's middle, the grid softens the last pixel.
    static long Differ(Drawn drawn,Drawn other)
    {
        int w=drawn.Width,h=drawn.Height;long differ=0;
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            float here=drawn.At(x,y);
            if(Math.Abs(here-other.At(x,y))<=.1f)continue;
            float low=float.MaxValue,high=float.MinValue;
            for(int v=Math.Max(y-1,0);v<=Math.Min(y+1,h-1);v++)for(int u=Math.Max(x-1,0);u<=Math.Min(x+1,w-1);u++)
            {
                low=Math.Min(low,other.At(u,v));high=Math.Max(high,other.At(u,v));
            }
            if(here<low-.1f || here>high+.1f)differ++;
        }
        return differ;
    }
    /// No two pixels near each other differ more than the soft rim makes them, but for the straight cut at the prop.
    void Smooth(Case c,Drawn drawn)
    {
        int w=drawn.Width,h=drawn.Height;
        Vector2 Seen(U.Vector3 at){float scale=c.Perspective?h/(2*MathF.Tan(Fov*MathF.PI/360)*at.z):h/c.View;return new(w*.5f+at.x*scale,h*.5f-at.y*scale);}
        var prop=Seen(c.Path[^1].At);var way=(prop-Seen(c.Path[^2].At)).Normalized();
        // The same part of the picture at every window size: a soft slope is as steep then, and a hard edge is one between
        // any two pixels.
        int apart=Math.Max(1,(int)MathF.Round(h/720f));
        float steepest=0,most=0;int column=0,row=0;
        var middle=Seen(V(0,0,c.Path[0].At.z));float near=c.Round?middle.DistanceTo(Seen(V(.08f,0,c.Path[0].At.z))):float.MaxValue;
        for(int y=apart;y<h;y++)for(int x=apart;x<w;x++)
        {
            float here=drawn.At(x,y);most=Math.Max(most,here);
            float jump=Math.Max(Math.Abs(here-drawn.At(x-apart,y)),Math.Abs(here-drawn.At(x,y-apart)));
            if(jump>steepest && middle.DistanceTo(new(x+.5f,y+.5f))<near && Math.Abs((new Vector2(x+.5f,y+.5f)-prop).Dot(way))>2*apart){steepest=jump;column=x;row=y;}
        }
        GD.Print($"[trail-shape] {c.Name}: lit {drawn.Lit(.1f)}, brightest {most:0.00} layers, steepest {steepest:0.000} at ({column}, {row})");
        Check(drawn.Lit(.1f)>500,$"{c.Name}: only {drawn.Lit(.1f)} pixels are lit");
        Check(most<=2.05f,$"{c.Name}: {most:0.00} layers");
        if(c.Edge)Check(steepest>Steepest,$"{c.Name}: the edge is not seen, {steepest:0.000} layers within {apart} pixels");
        else Check(steepest<=Steepest,$"{c.Name}: a hard edge at ({column}, {row}), {steepest:0.000} layers within {apart} pixels");
    }
    void Finish()
    {
        File.WriteAllText(System.IO.Path.Combine(directory,"trail-shape.json"),JsonSerializer.Serialize(new{passed=failures.Count==0,checks,failures},new JsonSerializerOptions{WriteIndented=true}));
        if(failures.Count>0){Fail(new Exception($"{failures.Count} of {checks} checks failed; first: {failures[0]}"));return;}
        GD.Print($"TRAIL_SHAPE_CONTRACT_PASS {checks}");GetTree().Quit();
    }
    void Fail(Exception e){ribbon=null;GD.PushError(e.ToString());GetTree().Quit(1);}
}
