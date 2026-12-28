// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Actual MultiMesh particle path, including live source/generic transitions.
public partial class ParticleEmissionPixelContract : Node
{
    ParticleBridge bridge;
    U.ParticleSystemRenderer renderer;
    U.Material source,generic;
    ImageTexture stripTexture;
    string output;int frames,phase;
    readonly List<object> results=new();bool passed=true;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        var camera=new Camera3D{Position=new Vector3(0,0,3),Projection=Camera3D.ProjectionType.Orthogonal,Size=3};AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        var go=new U.GameObject("source mesh particle emission control");var system=go.AddComponent<U.ParticleSystem>();
        var main=system.main;main.startLifetime=1000;main.startSpeed=0;main.startSize=2;main.startColor=new U.Color(0,0,0,0);
        var emission=system.emission;emission.enabled=false;
        system.source=JsonDocument.Parse("""{"UVModule":{"enabled":true,"tilesX":2,"tilesY":1,"animationType":0,"frameOverTime":{"scalar":0}}}""").RootElement.Clone();
        renderer=go.AddComponent<U.ParticleSystemRenderer>();
        renderer.source=JsonDocument.Parse("""{"m_RenderMode":4,"m_RenderAlignment":2}""").RootElement.Clone();
        // Clockwise when seen from the Godot camera (+Z), matching the
        // imported Unity front face after the host's Z reflection.
        renderer.mesh=new U.Mesh{vertices=new[]{new U.Vector3(-.5f,-.5f,0),new U.Vector3(.5f,-.5f,0),new U.Vector3(.5f,.5f,0),new U.Vector3(-.5f,.5f,0)},uv=new[]{new U.Vector2(0,0),new U.Vector2(1,0),new U.Vector2(1,1),new U.Vector2(0,1)},triangles=new[]{0,2,1,0,3,2}};
        source=new U.Material(U.Shader.Find("CustomStandardEmission")){mainTexture=U.Texture2D.whiteTexture,color=new U.Color(0,0,0,0)};
        source.EnableKeyword("_EMISSION");source.SetColor("_EmissionColor",new U.Color(.5f,.25f,.75f,0));
        generic=new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture};
        renderer.sharedMaterial=source;bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);system.Emit(1);
    }
    public override void _Process(double delta)
    {
        if(bridge==null)return;
        U.PlayerLoop.deltaTime=0;U.PlayerLoop.unscaledDeltaTime=0;bridge.Flush(1);
        if(++frames%6!=0)return;
        RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var pixel=image.GetPixel(640,360);
        bool Near(float r,float g,float b)=>Math.Abs(pixel.R-r)<.012f && Math.Abs(pixel.G-g)<.012f && Math.Abs(pixel.B-b)<.012f;
        bool ok=phase switch {0 or 2=>Near(.5f,.25f,.75f),1 or 3=>Near(0,0,0),4=>Near(1,0,0),5=>Near(0,1,0),_=>Near(1,1,1)};
        string[] names={"source emission ignores particle COLOR/alpha","generic shader restored","source shader restored","live keyword removed","mesh sheet selects first emission tile","MainTex ST follows sheet UV","source base ignores particle COLOR/alpha"};
        passed&=ok;results.Add(new{name=names[phase],passed=ok,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A}});
        switch(++phase)
        {
            case 1:renderer.sharedMaterial=generic;break;
            case 2:renderer.sharedMaterial=source;break;
            case 3:source.DisableKeyword("_EMISSION");break;
            case 4:
                using(var stripImage=Image.CreateEmpty(2,1,false,Image.Format.Rgba8))
                {stripImage.SetPixel(0,0,Colors.Red);stripImage.SetPixel(1,0,new Color(0,1,0));stripTexture=ImageTexture.CreateFromImage(stripImage);}
                var strip=U.Texture2D.FromGodot("emission strip",stripTexture);
                source.SetTexture("_EmissionMap",strip);source.SetColor("_EmissionColor",U.Color.white);source.EnableKeyword("_EMISSION");break;
            case 5:source.mainTextureScale=U.Vector2.zero;source.mainTextureOffset=new U.Vector2(.75f,.5f);break;
            case 6:source.DisableKeyword("_EMISSION");source.color=U.Color.white;break;
            default:
                Directory.CreateDirectory(output);image.SavePng(Path.Combine(output,"title.png"));
                File.WriteAllText(Path.Combine(output,"particle-emission.json"),JsonSerializer.Serialize(new{passed,scope="synthetic mesh-particle source routing and emission; base BRDF remains approximate",cases=results},new JsonSerializerOptions{WriteIndented=true}));
                GD.Print($"PARTICLE_EMISSION_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");image.Dispose();GetTree().Quit(passed?0:1);break;
        }
    }
    public override void _ExitTree()
    {
        bridge?.Dispose();renderer?.mesh?.godotMesh?.Dispose();stripTexture?.Dispose();
        if(renderer!=null)U.Object.DestroyImmediate(renderer.gameObject);
    }
}
