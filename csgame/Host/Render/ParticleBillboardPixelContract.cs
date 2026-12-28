// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

/// How large the glow behind the HUD Prince (Ef_Chain00) is drawn, in a wide and
/// a 4:3 picture: size 30 seen from 107 away through a 20 degree lens, held to
/// half the picture's width. Only the narrower picture reaches the limit.
/// Upright and flat billboards are drawn at 1/sqrt(2) of the limited size in
/// Unity 2018.1.9f2; view ones in full.
/// The comet's sparks (Min Particle Size .005, Max .02): never under that part
/// of the picture's longer side, and in their own shape.
/// The combo confetti (3D rotation): each piece turns about its own three axes.
/// Then Mobile/Particles/Additive2, whose opaque texels take the live _Color.
public partial class ParticleBillboardPixelContract : Node
{
    const float Size=30,Depth=107,Lens=20;
    static readonly U.Color Vertex=new(64f/255,128f/255,191f/255,128f/255);
    readonly List<object> results=new();
    readonly List<(ParticleBridge Bridge,U.ParticleSystemRenderer Renderer,float TextureAlpha,SubViewport View)> cores=new();
    readonly List<(string Name,ParticleBridge Bridge,SubViewport View,float Expected)> quads=new();
    readonly List<(string Name,ParticleBridge Bridge,SubViewport View,float Width,float Height)> pieces=new();
    (SubViewport View,ParticleBridge Bridge) plainTurn,tumbledTurn;
    SubViewport leaving,ring;ParticleBridge leavingBridge,ringBridge;
    string output;int frames,coreStep;bool passed=true;

    SubViewport View(int width,int height,bool down)
    {
        var view=new SubViewport{Size=new Vector2I(width,height),World3D=new World3D(),RenderTargetUpdateMode=SubViewport.UpdateMode.Always};AddChild(view);
        var camera=new Camera3D{Fov=Lens,Near=1,Far=500,Current=true,RotationDegrees=down?new Vector3(-90,0,0):Vector3.Zero};view.AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        return view;
    }
    static (ParticleBridge,U.ParticleSystemRenderer) Emitter(SubViewport view,U.Vector3 position,int mode,float size,U.Material material,U.Color color)
    {
        var go=new U.GameObject("billboard");go.transform.position=position;
        var system=go.AddComponent<U.ParticleSystem>();var main=system.main;main.startLifetime=1000;main.startSpeed=0;main.startSize=size;main.startColor=color;
        var emission=system.emission;emission.enabled=false;
        var renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.sharedMaterial=material;
        renderer.source=JsonDocument.Parse($$"""{"m_RenderMode":{{mode}},"m_RenderAlignment":0,"m_MaxParticleSize":0.5}""").RootElement.Clone();
        var bridge=new ParticleBridge(system,view.World3D.Scenario);system.Emit(1);
        return (bridge,renderer);
    }
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        float side=1/MathF.Sqrt(2);
        foreach(var (width,height) in new[]{(1280,720),(960,720)})
            foreach(var (name,mode,scale) in new[]{("upright",3,side),("flat",2,side),("view",0,1f)})
            {
                var view=View(width,height,mode==2);
                float across=2*Depth*MathF.Tan(Lens*.5f*MathF.PI/180)*width/height;
                var (bridge,_)=Emitter(view,mode==2?new U.Vector3(0,-Depth,0):new U.Vector3(0,0,Depth),mode,Size,
                    new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture},U.Color.white);
                quads.Add(($"{name} {width}x{height}",bridge,view,Math.Min(Size,across*.5f)*scale/across*width));
            }
        foreach(int alpha in new[]{64,128,255})
        {
            var view=View(64,64,false);
            using var image=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);image.Fill(Color.Color8(200,150,100,(byte)alpha));
            var (bridge,renderer)=Emitter(view,new U.Vector3(0,0,5),0,1,
                new U.Material(U.Shader.Find("Mobile/Particles/Additive2")){mainTexture=U.Texture2D.FromGodot($"core {alpha}",ImageTexture.CreateFromImage(image))},Vertex);
            cores.Add((bridge,renderer,alpha/255f,view));
        }
        Pieces();
        Edge();
        SetCore();
    }
    SubViewport Flat(int width,int height,float tall)
    {
        var view=View(width,height,false);var camera=view.GetChild<Camera3D>(0);
        camera.Projection=Camera3D.ProjectionType.Orthogonal;camera.Size=tall;return view;
    }
    /// One particle of the given size, in particle axes turned by the angles (degrees).
    /// "spin" turns on the confetti's Rotation over Lifetime without letting any time pass.
    static ParticleBridge Piece(SubViewport view,U.Vector3 size,U.Vector3 turn,bool spin,float smallest=0,float largest=.5f,float scale=1,U.Quaternion? emitter=null)
    {
        var go=new U.GameObject("piece");go.transform.position=new U.Vector3(0,0,20);go.transform.localScale=U.Vector3.one*scale;
        if(emitter is {} rotation)go.transform.rotation=rotation;
        var system=go.AddComponent<U.ParticleSystem>();var main=system.main;main.startLifetime=1000;main.startSpeed=0;main.startSize=size.x;main.startRotation=turn.z*U.Mathf.Deg2Rad;
        main.scalingMode=U.ParticleSystemScalingMode.Local;
        system.source=JsonDocument.Parse(FormattableString.Invariant($$$$"""
            {"InitialModule":{"size3D":true,"startSizeY":{"scalar":{{{{size.y}}}}},"startSizeZ":{"scalar":{{{{size.z}}}}},
            "rotation3D":true,"startRotationX":{"scalar":{{{{turn.x*U.Mathf.Deg2Rad}}}}},"startRotationY":{"scalar":{{{{turn.y*U.Mathf.Deg2Rad}}}}}},
            "RotationModule":{"enabled":{{{{(spin?"true":"false")}}}},"separateAxes":true,"curve":{"minMaxState":3,"scalar":-9.4,"minScalar":9.4},
            "x":{"minMaxState":3,"scalar":-9.4,"minScalar":9.4},"y":{"minMaxState":3,"scalar":-9.4,"minScalar":9.4}}}
            """)).RootElement.Clone();
        var emission=system.emission;emission.enabled=false;
        var renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.sharedMaterial=new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture};
        renderer.source=JsonDocument.Parse(FormattableString.Invariant($$"""{"m_RenderMode":0,"m_RenderAlignment":0,"m_MaxParticleSize":{{largest}}}""")).RootElement.Clone();renderer.minParticleSize=smallest;
        var bridge=new ParticleBridge(system,view.World3D.Scenario);system.Emit(1);return bridge;
    }
    void Pieces()
    {
        // Sparks, in a picture 10 units tall as the comet's is.
        void Spark(string name,float width,float height,float smallest,float seenWidth,float seenHeight,int wide=1280,int tall=720)
        {
            var view=Flat(wide,tall,10);
            pieces.Add((name,Piece(view,new U.Vector3(width,height,1),default,false,smallest,.02f),view,seenWidth,seenHeight));
        }
        float unit=72;
        Spark("spark tiny",.01f,.01f,.005f,6.4f,6.4f);
        Spark("spark tiny, tall picture",.01f,.01f,.005f,6.4f,6.4f,720,1280);
        Spark("spark long",.04f,.02f,.005f,6.4f,3.2f);
        Spark("spark between",.2f,.2f,.005f,.2f*unit,.2f*unit);
        Spark("spark large",1,1,.005f,25.6f,25.6f);
        Spark("no minimum",.05f,.05f,0,.05f*unit,.05f*unit);
        // Confetti: 40 x 20 px unturned.
        void Confetti(string name,U.Vector3 turn,float width,float height,float scale=1,U.Quaternion? emitter=null)
        {
            var view=Flat(128,128,12.8f);
            pieces.Add((name,Piece(view,new U.Vector3(4,2,3)/scale,turn,true,scale:scale,emitter:emitter),view,width,height));
        }
        Confetti("confetti unturned",default,40,20);
        Confetti("confetti X 60",new U.Vector3(60,0,0),40,10);
        Confetti("confetti X 90",new U.Vector3(90,0,0),0,0);
        Confetti("confetti Y 60",new U.Vector3(0,60,0),20,20);
        Confetti("confetti X 60 Z 90",new U.Vector3(60,0,90),20,20);
        Confetti("confetti Y 60 Z 90",new U.Vector3(0,60,90),10,40);
        // Ef_Chain04's own scale and rotation: the piece keeps its size and place.
        Confetti("confetti X 60, turned emitter",new U.Vector3(60,0,0),40,10,.7f,new U.Quaternion(-.560986f,.430459f,.560986f,.430459f));
        plainTurn.View=Flat(128,128,12.8f);plainTurn.Bridge=Piece(plainTurn.View,new U.Vector3(4,2,3),new U.Vector3(0,0,30),false);
        tumbledTurn.View=Flat(128,128,12.8f);tumbledTurn.Bridge=Piece(tumbledTurn.View,new U.Vector3(4,2,3),new U.Vector3(0,0,30),true);
    }
    /// A mark seen from its emitter's side whose middle is just past the picture's edge, and a dash's ring of light in
    /// front of the arena's fence, whose own middle is farther away.
    void Edge()
    {
        leaving=View(128,128,false);
        (leavingBridge,var mark)=Emitter(leaving,new U.Vector3(3.9f,0,20),0,2,new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture},U.Color.white);
        mark.transform.rotation=U.Quaternion.Euler(0,90,0);
        ring=View(128,128,false);ring.GetChild<Camera3D>(0).Environment.BackgroundColor=Colors.Blue;
        (ringBridge,_)=Emitter(ring,new U.Vector3(0,0,20),0,2,new U.Material(U.Shader.Find("Mobile/Particles/Additive2")){mainTexture=U.Texture2D.whiteTexture},U.Color.white);
        var fence=new U.Material(U.Shader.Find("CustomBackGround")){renderQueue=3000,mainTexture=U.Texture2D.whiteTexture,color=new U.Color(.5f,0,0,1)};
        fence.SetFloat("_SrcBlend",5);fence.SetFloat("_DstBlend",10);fence.SetFloat("_ZWrite",0);
        var strip=new U.Mesh{vertices=new[]{new U.Vector3(-9,-9,0),new U.Vector3(9,-9,0),new U.Vector3(9,9,0),new U.Vector3(-9,9,0)},normals=new[]{U.Vector3.back,U.Vector3.back,U.Vector3.back,U.Vector3.back},
            uv=new[]{U.Vector2.zero,new U.Vector2(1,0),U.Vector2.one,new U.Vector2(0,1)},triangles=new[]{0,1,2,0,2,3,2,1,0,3,2,0}};
        ring.AddChild(new MeshInstance3D{Mesh=MeshBridge.Build(strip),MaterialOverride=MaterialBridge.Material(fence),Position=new Vector3(0,0,-40)});
    }
    void CheckEdge()
    {
        using var edge=ViewportImage.Read(leaving);int lit=0;
        for(int x=0;x<128;x++)if(edge.GetPixel(x,64).R>.5f)lit++;
        float half=20*MathF.Tan(Lens*.5f*MathF.PI/180);
        Result("a mark half out of the picture",Math.Abs(lit-(half-2.9f)/half*64)<=2,lit,MathF.Round((half-2.9f)/half*64,1));
        edge.SavePng(Path.Combine(output,"mark-at-the-edge.png"));
        using var fence=ViewportImage.Read(ring);var beside=fence.GetPixel(8,8);var middle=fence.GetPixel(64,64);
        Result("the arena's fence covers what is behind it",beside.B<.2f,beside.ToString(),"no blue");
        Result("a dash's ring of light over the fence",middle.G>.3f,middle.ToString(),"light");
        fence.SavePng(Path.Combine(output,"ring-over-fence.png"));
    }
    void CheckPieces()
    {
        foreach(var piece in pieces)
        {
            using var image=ViewportImage.Read(piece.View);int x0=int.MaxValue,x1=-1,y0=int.MaxValue,y1=-1;
            for(int y=0;y<image.GetHeight();y++)for(int x=0;x<image.GetWidth();x++)if(image.GetPixel(x,y).R>.5f){x0=Math.Min(x0,x);x1=Math.Max(x1,x);y0=Math.Min(y0,y);y1=Math.Max(y1,y);}
            int width=x1<0?0:x1-x0+1,height=x1<0?0:y1-y0+1;bool edge=piece.Width==0;
            bool ok=edge?Math.Min(width,height)<=1:Math.Abs(width-piece.Width)<=1.01f && Math.Abs(height-piece.Height)<=1.01f
                && Math.Abs(x0+x1+1-image.GetWidth())<=2 && Math.Abs(y0+y1+1-image.GetHeight())<=2;
            Result(piece.Name,ok,$"{width} x {height} at {x0},{y0}",edge?"a line at most":FormattableString.Invariant($"{piece.Width:0.0} x {piece.Height:0.0}, centred"));
            image.SavePng(Path.Combine(output,piece.Name.Replace(",","").Replace(' ','-')+".png"));
        }
        // A piece turned about Z alone looks as every other billboard does.
        using var plain=ViewportImage.Read(plainTurn.View);using var tumbled=ViewportImage.Read(tumbledTurn.View);int differ=0,lit=0;
        for(int y=0;y<128;y++)for(int x=0;x<128;x++){bool a=plain.GetPixel(x,y).R>.5f;if(a)lit++;if(a!=tumbled.GetPixel(x,y).R>.5f)differ++;}
        Result("confetti Z 30 as an ordinary billboard",lit>600 && differ<=4,$"{lit} lit, {differ} differ","about 800 lit, none differ");
    }
    U.Color Core()=>new(1,.8f,.6f,coreStep switch{0=>1,1=>.5f,_=>0});
    void SetCore(){foreach(var core in cores)core.Renderer.sharedMaterial.SetColor("_Color",Core());}
    void Result(string name,bool ok,object seen,object expected){passed&=ok;results.Add(new{name,passed=ok,seen,expected});if(!ok)GD.Print($"[particle-billboard] FAIL {name}: {seen}, expected {expected}");}
    public override void _Process(double delta)
    {
        if(output==null)return;
        U.PlayerLoop.deltaTime=U.PlayerLoop.unscaledDeltaTime=0;
        foreach(var quad in quads)quad.Bridge.Flush(1);
        foreach(var core in cores)core.Bridge.Flush(1);
        foreach(var piece in pieces)piece.Bridge.Flush(1);
        plainTurn.Bridge.Flush(1);tumbledTurn.Bridge.Flush(1);leavingBridge.Flush(1);ringBridge.Flush(1);
        if(++frames%6!=0)return;
        RenderingServer.ForceDraw();
        if(coreStep==0){CheckPieces();CheckEdge();}
        if(coreStep==0)foreach(var quad in quads)
        {
            using var image=ViewportImage.Read(quad.View);int lit=0,y=image.GetHeight()/2;
            for(int x=0;x<image.GetWidth();x++)if(image.GetPixel(x,y).R>.5f)lit++;
            Result(quad.Name,Math.Abs(lit-quad.Expected)<=2,lit,MathF.Round(quad.Expected,1));
            image.SavePng(Path.Combine(output,quad.Name.Replace(' ','-')+".png"));
        }
        foreach(var core in cores)
        {
            using var image=ViewportImage.Read(core.View);var seen=image.GetPixel(32,32);
            var texture=new Color(200f/255,150f/255,100f/255).SrgbToLinear();var tint=MeshBridge.Color(Core()).SrgbToLinear();float t=core.TextureAlpha;
            float alpha=Mathf.Lerp(Vertex.a,tint.A,t)*t;
            var expected=new Color(Mathf.Lerp(Vertex.r,tint.R,t)*texture.R*alpha,Mathf.Lerp(Vertex.g,tint.G,t)*texture.G*alpha,Mathf.Lerp(Vertex.b,tint.B,t)*texture.B*alpha).LinearToSrgb();
            bool ok=Math.Abs(seen.R-expected.R)<.012f&&Math.Abs(seen.G-expected.G)<.012f&&Math.Abs(seen.B-expected.B)<.012f;
            Result($"Additive2 texel alpha {t:0.00}, _Color alpha {Core().a}",ok,$"{seen.R:0.000} {seen.G:0.000} {seen.B:0.000}",$"{expected.R:0.000} {expected.G:0.000} {expected.B:0.000}");
        }
        if(++coreStep<3){SetCore();return;}
        using(var title=ViewportImage.Read(quads[0].View))title.SavePng(Path.Combine(output,"title.png"));
        File.WriteAllText(Path.Combine(output,"particle-billboard.json"),JsonSerializer.Serialize(new{passed,cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"PARTICLE_BILLBOARD_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");output=null;GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree(){foreach(var quad in quads)quad.Bridge.Dispose();foreach(var core in cores)core.Bridge.Dispose();foreach(var piece in pieces)piece.Bridge.Dispose();plainTurn.Bridge?.Dispose();tumbledTurn.Bridge?.Dispose();leavingBridge?.Dispose();ringBridge?.Dispose();}
}
