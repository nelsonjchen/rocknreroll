// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

// Native diagnostic: a pitched camera distinguishes world-horizontal,
// world-upright and view-aligned particle planes by their projected heights.
public partial class ParticleAxesPixelContract : Node
{
    readonly List<ParticleBridge> emitters=new();
    string output;int frames;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        var camera=new Camera3D{Position=new Vector3(0,1.5f,MathF.Sqrt(6.75f)),Projection=Camera3D.ProjectionType.Orthogonal,Size=6};AddChild(camera);camera.LookAt(Vector3.Zero);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        for(int i=0;i<3;i++)
        {
            var go=new U.GameObject("particle-plane-"+i);go.transform.position=new U.Vector3((i-1)*2,0,0);go.transform.rotation=U.Quaternion.Euler(20,30,60);
            var system=go.AddComponent<U.ParticleSystem>();var main=system.main;main.startLifetime=10;main.startSpeed=0;main.startSize=1;var emission=system.emission;emission.enabled=false;
            var renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.sharedMaterial=new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture};
            int mode=i==0?2:i==1?3:0;renderer.source=JsonDocument.Parse($"{{\"m_RenderMode\":{mode},\"m_RenderAlignment\":0}}").RootElement.Clone();
            var bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);emitters.Add(bridge);system.Emit(1);
        }
    }
    public override void _Process(double delta)
    {
        U.PlayerLoop.deltaTime=0;U.PlayerLoop.unscaledDeltaTime=0;foreach(var emitter in emitters)emitter.Flush(1);
        if(++frames!=8)return;
        RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var results=new List<object>();bool passed=true;
        for(int i=0;i<3;i++)
        {
            int center=400+i*240,minX=1280,maxX=-1,minY=720,maxY=-1;
            for(int y=0;y<720;y++)for(int x=center-80;x<=center+80;x++)if(image.GetPixel(x,y).R>.5f){minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);}
            // Unity draws flat and upright billboards at 1/sqrt(2) of the size
            // (measured on REROLL's HUD glow, see ParticleBillboardPixelContract).
            int height=maxY-minY+1,width=maxX-minX+1;double side=i==2?120:120/Math.Sqrt(2),expected=i==0?side/2:i==1?side*Math.Cos(Math.PI/6):side;
            bool ok=Math.Abs(height-expected)<=2 && Math.Abs(width-side)<=2 && Math.Abs((minY+maxY)*.5-359.5)<=1;passed&=ok;
            results.Add(new{mode=i==0?2:i==1?3:0,passed=ok,width,height,expectedHeight=expected,minY,maxY});
        }
        Directory.CreateDirectory(output);image.SavePng(Path.Combine(output,"title.png"));File.WriteAllText(Path.Combine(output,"particle-axes.json"),JsonSerializer.Serialize(new{passed,scope="synthetic pitched-camera particle plane test; not original-game parity",cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"PARTICLE_AXES_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree(){foreach(var emitter in emitters)emitter.Dispose();}
}
