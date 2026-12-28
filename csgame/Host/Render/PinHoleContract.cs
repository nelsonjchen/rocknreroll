// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

public partial class PinHoleContract : Node
{
    U.MeshRenderer mask;ImageTexture liveMask,replacementMask;U.Material wall;MeshInstance3D surface;Camera3D camera;int frame;
    string output;readonly List<object> checks=new();bool passed=true;int smallPixels;
    void Check(bool ok,string name){checks.Add(new{name,passed=ok});passed&=ok;}
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i<args.Length-1;i++)if(args[i] is "--qa-output" or "--capture-title")output=args[++i];
        wall=new U.Material(U.Shader.Find("CustomStandard"));wall.SetFloat("_StencilMask",4);
        Check(!PinHoleBridge.RejectsMask(wall),"Atlas read mask4 accepts reference5");wall.SetFloat("_StencilMask",7);
        Check(PinHoleBridge.RejectsMask(wall),"HoleAtlas read mask7 rejects reference5");
        foreach(var shader in new[]{"CustomStandardGet","CustomStandardGetTransparent","CustomStandardSimple","CustomStandardTransparent"})
        {var m=new U.Material(U.Shader.Find(shader));m.SetFloat("_StencilMask",7);Check(!PinHoleBridge.RejectsMask(m),shader+" keeps its compiled comparison");}
        PinHoleBridge.Initialize();
        using(var pixels=Image.CreateEmpty(1,1,false,Image.Format.Rgba8))
        using(var first=ImageTexture.CreateFromImage(pixels))
        using(var replacement=ImageTexture.CreateFromImage(pixels))
        {
            Check(PinHoleBridge.PublishTexture(first),"First sampler binding publishes");
            bool stable=true;for(int i=0;i<1000;i++)stable&=!PinHoleBridge.PublishTexture(first);
            Check(stable,"Unchanged sampler retains native binding");
            pixels.Fill(Colors.White);first.Update(pixels);
            Check(!PinHoleBridge.PublishTexture(first),"Live image pixels do not rebind sampler");
            Check(PinHoleBridge.PublishTexture(replacement),"Replacement native texture publishes");
            Check(!PinHoleBridge.PublishTexture(replacement),"Replacement then remains stable");
            PinHoleBridge.Reset();
            Check(PinHoleBridge.PublishTexture(replacement),"Reset invalidates sampler publication");
            PinHoleBridge.PublishTexture(U.Texture2D.whiteTexture.godotTexture);
        }
        if(DisplayServer.GetName()=="headless"){Finish();return;}
        if(output==null){GetTree().Quit(1);return;}
        var path=Path.Combine(Path.GetDirectoryName(System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")),"reroll/occlusion/pinhole-mask.png");
        // Circle1024 where it was extracted, else a circle of its kind.
        var image=File.Exists(path)?Image.LoadFromFile(path):Image.CreateEmpty(256,256,false,Image.Format.Rgba8);
        if(!File.Exists(path))for(int y=0;y<256;y++)for(int x=0;x<256;x++)image.SetPixel(x,y,new Vector2(x-127.5f,y-127.5f).Length()<127?Colors.White:Colors.Transparent);
        liveMask=ImageTexture.CreateFromImage(image);
        var texture=new U.Texture2D(image.GetWidth(),image.GetHeight()){godotTexture=liveMask};
        camera=new Camera3D{Position=new Vector3(0,0,5),Fov=60,CullMask=3};AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Blue,TonemapMode=Godot.Environment.ToneMapper.Linear};
        surface=new MeshInstance3D{Mesh=new QuadMesh{Size=new Vector2(6,4)}};AddChild(surface);
        wall.color=new U.Color(1,0,0,1);surface.MaterialOverride=MaterialBridge.Material(wall);
        var target=new MeshInstance3D{Position=new Vector3(0,0,-2),Mesh=new QuadMesh{Size=new Vector2(12,8)},MaterialOverride=new StandardMaterial3D{ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,AlbedoColor=Colors.Green}};AddChild(target);
        var go=new U.GameObject("original PinHole mask diagnostic");mask=go.AddComponent<U.MeshRenderer>();go.layer=1;
        var mesh=new U.Mesh{vertices=new[]{new U.Vector3(-1,-1,0),new U.Vector3(1,-1,0),new U.Vector3(1,1,0),new U.Vector3(-1,1,0)},uv=new[]{new U.Vector2(0,0),new U.Vector2(1,0),new U.Vector2(1,1),new U.Vector2(0,1)},triangles=new[]{0,1,2,0,2,3}};
        go.AddComponent<U.MeshFilter>().sharedMesh=mesh;mask.sharedMaterial=new U.Material(U.Shader.Find("Stencil/WriteStencil")){mainTexture=texture};
        mask.transform.position=new U.Vector3(0,0,1);mask.transform.localScale=U.Vector3.one*.5f;
        Check(PinHoleBridge.Plane(mesh,out var origin,out var u,out var v) && origin==new U.Vector3(-1,-1,0) && u==new U.Vector3(2,0,0) && v==new U.Vector3(0,2,0),"Plane mapping derives original mesh UV basis");
    }
    public override void _Process(double delta)
    {
        if(camera==null)return;
        PinHoleBridge.Publish(new[]{mask},layer=>1u<<layer);
        surface.MaterialOverride=MaterialBridge.Material(wall);
        if(++frame%8!=0)return;
        RenderingServer.ForceDraw();var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var center=image.GetPixel(640,360);var outside=image.GetPixel(900,360);
        int revealed=0;for(int y=150;y<570;y++)for(int x=300;x<980;x++){var p=image.GetPixel(x,y);if(p.G>.8f && p.R<.1f)revealed++;}
        image.SavePng(Path.Combine(output,$"hole-{frame}.png"));
        if(frame==8){Check(center.G>.8f && outside.R>.8f,"Hole reveals target while exterior remains opaque");smallPixels=revealed;mask.transform.localScale=U.Vector3.one;}
        if(frame==16){Check(revealed>smallPixels*3.5f,"Source scale change enlarges projected coverage");wall.SetFloat("_StencilMask",4);}
        if(frame==24){Check(center.R>.8f,"Ordinary Atlas remains opaque beneath active mask");wall.SetFloat("_StencilMask",7);mask.enabled=false;}
        if(frame==32){Check(center.R>.8f,"Disabled mask restores wall");mask.enabled=true;mask.transform.rotation=U.Quaternion.Euler(0,35,0);}
        if(frame==40){Check(center.G>.8f && outside.R>.8f,"Tilted mask uses projective plane intersection");camera.CullMask=1;}
        if(frame==48){Check(center.R>.8f,"Camera that excludes mask layer keeps wall opaque");camera.CullMask=3;using var pixels=Image.CreateEmpty(liveMask.GetWidth(),liveMask.GetHeight(),false,Image.Format.Rgba8);pixels.Fill(Colors.Transparent);liveMask.Update(pixels);}
        if(frame==56){Check(center.R>.8f,"Live transparent mask pixels restore wall without rebinding");using var pixels=Image.CreateEmpty(liveMask.GetWidth(),liveMask.GetHeight(),false,Image.Format.Rgba8);pixels.Fill(Colors.White);liveMask.Update(pixels);}
        if(frame==64){Check(center.G>.8f,"Live opaque mask pixels reveal target without rebinding");using var pixels=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);pixels.Fill(Colors.Transparent);replacementMask=ImageTexture.CreateFromImage(pixels);mask.sharedMaterial.mainTexture.godotTexture=replacementMask;}
        if(frame==72){Check(center.R>.8f,"Native texture replacement on the same Unity wrapper publishes");mask.sharedMaterial.mainTexture.godotTexture=liveMask;}
        if(frame==80){Check(center.G>.8f,"Restoring native texture republishes original binding");Behind();}
        // The ball and the Prince behind the wall, both outside the circle, with a loose thing before his left foot.
        bool Prince()=>image.GetPixel(700,500) is {R:>.8f,G:>.8f,B:>.8f};bool Ball()=>image.GetPixel(432,360) is {R:<.1f,B:>.8f};
        bool Others()=>image.GetPixel(640,540) is {R:>.8f,G:<.1f,B:>.8f} && outside.R>.8f && outside.B<.1f;
        if(frame==88){Check(Prince(),"An open hole shows the Prince outside the circle too");Check(Ball(),"and the ball, before what is behind it");Check(Others(),"but nothing else, and a loose thing still covers him");wall.renderQueue=3000;}
        if(frame==96){Check(Prince() && Ball() && Others(),"The same for a prop, whose open material is queued after him");mask.transform.localScale=U.Vector3.zero;}
        if(frame==104){Check(Prince() && Ball() && Others(),"The same where the Prince is level with the ball, and the circle has no size");Check(image.GetPixel(640,300) is {R:>.8f,G:<.1f},"which opens nothing else");mask.enabled=false;}
        if(frame==112){Check(image.GetPixel(700,500) is {R:>.8f,G:<.1f} && image.GetPixel(432,360) is {R:>.8f,B:<.1f},"A closed hole hides both");Finish();}
    }
    void Behind()
    {
        mask.transform.localScale=U.Vector3.one*.5f;mask.transform.rotation=U.Quaternion.identity;
        U.Material Paint(string shader,U.Color color){var white=new U.Texture2D(1,1);white.SetPixel(0,0,U.Color.white);white.Apply();return new U.Material(U.Shader.Find(shader)){mainTexture=white,color=color};}
        void Add(Godot.Mesh mesh,Vector3 at,U.Material source,Godot.Material lead=null)=>AddChild(new MeshInstance3D{Mesh=mesh,Position=at,MaterialOverride=MaterialBridge.Material(source),MaterialOverlay=lead});
        var ball=new Vector3(-2,0,-1);
        Add(new QuadMesh{Size=new Vector2(2,2)},new Vector3(0,-1,-1),Paint("CustomOuji",U.Color.white),PrinceLead.Material(0));
        Add(new QuadMesh{Size=Vector2.One},new Vector3(-2,0,-1.8f),Paint("CustomOuji",U.Color.white),PrinceLead.Material(0));
        Add(new SphereMesh{Radius=.6f,Height=1.2f},ball,Paint("KatamariBall",new U.Color(0,0,1,1)));
        Add(new QuadMesh{Size=new Vector2(.5f,.5f)},new Vector3(0,-1.3f,.5f),Paint("CustomStandard",new U.Color(1,0,1,1)));
        PrinceLead.Ball(0,ball,.6f);
        // By name: older code has none.
        typeof(PinHoleBridge).GetMethod("Ball",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)?.Invoke(null,new object[]{ball,.6f/.82f});
    }
    void Finish()
    {
        if(output!=null)File.WriteAllText(Path.Combine(output,"pinhole-contract.json"),JsonSerializer.Serialize(new{scope="Synthetic occluder and target with original Circle1024 mask; projected coverage and compiled stencil-policy checks, not complete stencil-buffer parity",passed,checks}));
        GD.Print($"PINHOLE_CONTRACT {(passed?"PASS":"FAIL")} {checks.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree()=>PinHoleBridge.Reset();
}
