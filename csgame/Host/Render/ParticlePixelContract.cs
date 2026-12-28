// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

public partial class ParticlePixelContract : Node
{
    readonly List<ParticleBridge> emitters=new();
    string directory;int frames;SubViewport side;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i<args.Length-1;i++) if(args[i]=="--capture-title") directory=args[i+1];
        if(directory==null || DisplayServer.GetName()=="headless") {GetTree().Quit(1);return;}
        var camera=new Camera3D {Position=new Vector3(0,0,3),Projection=Camera3D.ProjectionType.Orthogonal,Size=4.5f};AddChild(camera);
        camera.Environment=new Godot.Environment {BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        // Rows explicitly match imported Unity bottom-first bytes; no SetPixel
        // shim orientation is assumed by this generated-mesh UV diagnostic.
        var image=Image.CreateEmpty(32,32,false,Image.Format.Rgba8);
        for(int y=0;y<32;y++) for(int x=0;x<32;x++) image.SetPixel(x,y,y<16?Colors.Red:Colors.Blue);
        var texture=new U.Texture2D(32,32) {godotTexture=ImageTexture.CreateFromImage(image)};
        void Emitter(float x,int alignment,bool tilted,bool meshMode=false,bool pivot=false,float y=0)
        {
            var go=new U.GameObject("particle pixel fixture");go.transform.position=new U.Vector3(x,y,0);if(tilted) go.transform.localRotation=U.Quaternion.Euler(90,0,0);
            var system=go.AddComponent<U.ParticleSystem>();var main=system.main;main.startLifetime=10;main.startSpeed=0;main.startSize=1;
            var emission=system.emission;emission.enabled=false;
            var renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.sharedMaterial=new U.Material(U.Shader.Find("CustomParticleAdd")) {mainTexture=texture};
            renderer.source=JsonDocument.Parse($"{{\"m_RenderAlignment\":{alignment},\"m_RenderMode\":{(meshMode?4:0)},\"m_Pivot\":{{\"x\":{(pivot?0.5f:0)},\"y\":0,\"z\":0}}}}").RootElement.Clone();
            if(meshMode) renderer.mesh=new U.Mesh {bounds=new U.Bounds(U.Vector3.zero,new U.Vector3(.5f,.5f,0)),vertices=new[]{new U.Vector3(-.25f,-.25f,0),new U.Vector3(.25f,-.25f,0),new U.Vector3(.25f,.25f,0),new U.Vector3(-.25f,.25f,0)},uv=new[]{new U.Vector2(0,0),new U.Vector2(1,0),new U.Vector2(1,1),new U.Vector2(0,1)},triangles=new[]{0,1,2,0,2,3}};
            var bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);emitters.Add(bridge);system.Emit(1);
        }
        Emitter(-1.5f,2,false);Emitter(0,2,true);Emitter(1.5f,0,true);
        Emitter(3,2,false,true);
        Emitter(-3,3,true,true,true);
        // A View mesh, seen by this camera and by one that looks along world X, as the two halves of a 2-player game do. How its emitter is turned says nothing.
        Emitter(0,0,true,true,y:-1.5f);
        side=new SubViewport {World3D=GetViewport().FindWorld3D(),Size=new Vector2I(120,120),RenderTargetUpdateMode=SubViewport.UpdateMode.Always};AddChild(side);
        side.AddChild(new Camera3D {Position=new Vector3(3,-1.5f,0),RotationDegrees=new Vector3(0,90,0),Projection=Camera3D.ProjectionType.Orthogonal,Size=1.2f,Environment=camera.Environment});
        var backdrop=new MeshInstance3D {Mesh=new QuadMesh{Size=new Vector2(1.5f,1.5f)},Position=new Vector3(0,1.5f,-.1f),
            MaterialOverride=new StandardMaterial3D{ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,AlbedoColor=new Color(.25f,.25f,.25f)}};AddChild(backdrop);
        var star=new U.GameObject("premultiplied-star-pixel");star.transform.position=new U.Vector3(0,1.5f,0);
        var starSystem=star.AddComponent<U.ParticleSystem>();var starMain=starSystem.main;starMain.startLifetime=10;starMain.startSpeed=0;starMain.startSize=.75f;starMain.startColor=new U.Color(.25f,.5f,.75f,.5f);
        var starEmission=starSystem.emission;starEmission.enabled=false;
        using var starImage=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);starImage.Fill(new Color(1,1,1,.5f));
        var starRenderer=star.AddComponent<U.ParticleSystemRenderer>();starRenderer.sharedMaterial=new U.Material(U.Shader.Find("Particles/Alpha Blended Premultiply")){mainTexture=new U.Texture2D(1,1){godotTexture=ImageTexture.CreateFromImage(starImage)}};
        var starBridge=new ParticleBridge(starSystem,GetViewport().FindWorld3D().Scenario);emitters.Add(starBridge);starSystem.Emit(1);
    }
    public override void _Process(double delta)
    {
        U.PlayerLoop.deltaTime=0;U.PlayerLoop.unscaledDeltaTime=0;foreach(var emitter in emitters) emitter.Flush(1);
        if(++frames!=8 || directory==null) return;
        RenderingServer.ForceDraw();var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var results=new List<object>();bool passed=true;
        void Check(string name,int x,int y,Func<Color,bool> accept) {var pixel=image.GetPixel(x,y);bool ok=accept(pixel);passed&=ok;results.Add(new{name,passed=ok,x,y,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A}});}
        Check("local sprite top samples imported top row",400,330,c=>c.B>.9f && c.R<.05f);
        Check("local sprite bottom samples imported bottom row",400,390,c=>c.R>.9f && c.B<.05f);
        Check("local alignment preserves emitter tilt",640,330,c=>c.R<.05f && c.B<.05f);
        Check("view alignment faces camera despite emitter tilt",880,330,c=>c.B>.9f && c.R<.05f);
        Check("mesh particle retains imported top UV",1120,330,c=>c.B>.9f && c.R<.05f);
        Check("mesh particle retains imported bottom UV",1120,390,c=>c.R>.9f && c.B<.05f);
        Check("mesh particle preserves authored footprint",1180,360,c=>c.R<.05f && c.B<.05f);
        Check("Facing mesh follows rendering eye despite emitter tilt",188,330,c=>c.B>.9f && c.R<.05f);
        Check("Facing mesh keeps original mesh UV orientation",188,390,c=>c.R>.9f && c.B<.05f);
        Check("Facing mesh pivot uses original full mesh bounds",140,360,c=>c.R<.05f && c.B<.05f);
        Check("Facing off-axis basis retains foreshortened footprint",220,360,c=>c.R<.05f && c.B<.05f);
        Check("View mesh faces the camera",640,580,c=>c.B>.9f && c.R<.05f);
        Check("View mesh keeps its lower half",640,620,c=>c.R>.9f && c.B<.05f);
        image=KatamariReroll.Host.Render.ViewportImage.Read(side);
        Check("View mesh faces a camera that looks along world X too",60,50,c=>c.B>.9f && c.R<.05f);
        Check("    with its lower half below",60,70,c=>c.R>.9f && c.B<.05f);
        Check("    and its own width",40,50,c=>c.B>.9f && c.R<.05f);
        image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        // Original PS2 multiplies all RGBA by vertex alpha, then blends One /
        // OneMinusSrcAlpha. Half texture and vertex alpha distinguish both RGB
        // premultiplication and alpha-squared destination attenuation.
        float ca=128f/255,ta=128f/255;
        var background=image.GetPixel(540,120).SrgbToLinear();
        var expected=new Color((64f/255)*ca+background.R*(1-ta*ca*ca),(128f/255)*ca+background.G*(1-ta*ca*ca),(191f/255)*ca+background.B*(1-ta*ca*ca)).LinearToSrgb();
        Check("Original star premultiplied RGB and alpha-squared blend",640,120,c=>Math.Abs(c.R-expected.R)<.012f && Math.Abs(c.G-expected.G)<.012f && Math.Abs(c.B-expected.B)<.012f);
        Directory.CreateDirectory(directory);image.SavePng(Path.Combine(directory,"title.png"));File.WriteAllText(Path.Combine(directory,"particle-pixel-contract.json"),JsonSerializer.Serialize(new {scope="synthetic original-row-order texture and alignment diagnostic",passed,cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"PARTICLE_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree() {foreach(var emitter in emitters) emitter.Dispose();}
}
