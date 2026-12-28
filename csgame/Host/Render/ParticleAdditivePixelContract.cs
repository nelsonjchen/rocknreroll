// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Shader250 RGB controls through both the ordinary mesh and particle paths.
public partial class ParticleAdditivePixelContract : Node
{
    ParticleBridge bridge;
    MeshInstance3D draw;
    U.ParticleSystemRenderer renderer;
    U.Material source,generic;
    readonly U.MaterialPropertyBlock block=new();
    readonly U.Color vertex=new(64f/255,128f/255,191f/255,128f/255);
    ImageTexture strip,partialTexture;
    string output;int frames,phase;
    readonly List<object> results=new();bool passed=true;
    readonly string[] names={"shader Color default", "shipped cloud alpha", "shipped highlight tint", "final alpha saturation", "zero tint alpha", "linear Color tint", "raw vector block policy", "Color block policy", "block texture and ST", "source texture and ST after block removal", "generic shader restored", "legacy shader restored", "texture RGB and alpha participate"};
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        var camera=new Camera3D{Position=new Vector3(0,0,3),Projection=Camera3D.ProjectionType.Orthogonal,Size=3};AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        source=new U.Material(U.Shader.Find("Particles/Additive")){mainTexture=U.Texture2D.whiteTexture,color=U.Color.clear};
        // These stale saved material values must not override the fixed pass.
        source.SetFloat("_Cull",2);source.SetFloat("_ZWrite",1);source.SetFloat("_AlphaRatio",0);
        generic=new U.Material(U.Shader.Find("CustomParticleAdd")){mainTexture=U.Texture2D.whiteTexture};
        var mesh=new U.Mesh{vertices=new[]{new U.Vector3(-.5f,-.5f,0),new U.Vector3(.5f,-.5f,0),new U.Vector3(.5f,.5f,0),new U.Vector3(-.5f,.5f,0)},
            uv=new[]{U.Vector2.zero,new U.Vector2(1,0),U.Vector2.one,new U.Vector2(0,1)},triangles=new[]{0,1,2,0,2,3},colors=new[]{vertex,vertex,vertex,vertex}};
        // Reverse-facing geometry intentionally exercises the fixed Cull Off.
        draw=new MeshInstance3D{Mesh=MeshBridge.Build(mesh),Position=new Vector3(-1,0,0)};AddChild(draw);
        var go=new U.GameObject("legacy additive particle control");go.transform.position=new U.Vector3(1,0,0);
        var system=go.AddComponent<U.ParticleSystem>();var main=system.main;main.startLifetime=1000;main.startSpeed=0;main.startSize=1;main.startColor=vertex;
        var emission=system.emission;emission.enabled=false;
        renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.sharedMaterial=source;
        renderer.source=JsonDocument.Parse("""{"m_RenderMode":0,"m_RenderAlignment":0}""").RootElement.Clone();
        bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);system.Emit(1);
        using var image=Image.CreateEmpty(2,1,false,Image.Format.Rgba8);image.SetPixel(0,0,Colors.Red);image.SetPixel(1,0,new Color(0,1,0));strip=ImageTexture.CreateFromImage(image);
        using var partialImage=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);partialImage.Fill(MeshBridge.Color(vertex));partialTexture=ImageTexture.CreateFromImage(partialImage);
    }
    // The 8-bit target limits the colour to 1 before the blend. The particle path does not yet.
    Color Expected(bool limited)
    {
        var color=phase switch{0=>new Color(.5f,.5f,.5f,.5f),1=>new Color(1,1,1,20f/255),2=>new Color(.5f,.5f,.5f,77f/255),3=>Colors.White,4=>new Color(1,1,1,0),5 or 6 or 7=>new Color(.4f,.3f,.2f,.4f),_=>new Color(1,1,1,.5f)};
        if(phase!=6)color=color.SrgbToLinear();
        var texture=phase==8?new Color(0,1,0):phase==9?Colors.Red:phase==12?MeshBridge.Color(vertex).SrgbToLinear():Colors.White;
        var v=MeshBridge.Color(vertex);
        if(phase==10)return new Color(v.R*v.A,v.G*v.A,v.B*v.A).LinearToSrgb();
        float alpha=Math.Clamp(2*v.A*color.A*texture.A,0,1);
        float Channel(float value)=>(limited?Math.Min(value,1):value)*alpha;
        var expected=new Color(Channel(2*v.R*color.R*texture.R),Channel(2*v.G*color.G*texture.G),Channel(2*v.B*color.B*texture.B)).LinearToSrgb();
        return new Color(Math.Clamp(expected.R,0,1),Math.Clamp(expected.G,0,1),Math.Clamp(expected.B,0,1));
    }
    public override void _Process(double delta)
    {
        if(bridge==null)return;
        U.PlayerLoop.deltaTime=0;U.PlayerLoop.unscaledDeltaTime=0;bridge.Flush(1);
        draw.MaterialOverride=MaterialBridge.Material(renderer.sharedMaterial,block,draw.MaterialOverride as ShaderMaterial);
        if(++frames%6!=0)return;
        RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        foreach(var (path,x) in new[]{("mesh",400),("particle",880)})
        {
            var expected=Expected(path=="mesh");
            var pixel=image.GetPixel(x,360);bool ok=Math.Abs(pixel.R-expected.R)<.012f&&Math.Abs(pixel.G-expected.G)<.012f&&Math.Abs(pixel.B-expected.B)<.012f;
            passed&=ok;results.Add(new{name=names[phase],path,passed=ok,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A},expectedRgb=new[]{expected.R,expected.G,expected.B}});
        }
        image.SavePng(Path.Combine(output,$"additive-{phase:00}.png"));
        source.mainTexture=U.Texture2D.whiteTexture;source.mainTextureScale=U.Vector2.one;source.mainTextureOffset=U.Vector2.zero;
        switch(++phase)
        {
            case 1:source.SetColor("_TintColor",new U.Color(1,1,1,20f/255));break;
            case 2:source.SetColor("_TintColor",new U.Color(.5f,.5f,.5f,77f/255));break;
            case 3:source.SetColor("_TintColor",U.Color.white);break;
            case 4:source.SetColor("_TintColor",new U.Color(1,1,1,0));break;
            case 5:source.SetColor("_TintColor",new U.Color(.4f,.3f,.2f,.4f));break;
            case 6:block.SetVector("_TintColor",new U.Vector4(.4f,.3f,.2f,.4f));break;
            case 7:block.SetColor("_TintColor",new U.Color(.4f,.3f,.2f,.4f));break;
            case 8:
                block.Clear();source.SetColor("_TintColor",new U.Color(1,1,1,.5f));
                block.SetTexture("_MainTex",U.Texture2D.FromGodot("additive strip",strip));block.SetVector("_MainTex_ST",new U.Vector4(0,0,.75f,.5f));break;
            case 9:block.Clear();source.mainTexture=U.Texture2D.FromGodot("additive strip",strip);source.mainTextureScale=U.Vector2.zero;source.mainTextureOffset=new U.Vector2(.25f,.5f);break;
            case 10:renderer.sharedMaterial=generic;break;
            case 11:renderer.sharedMaterial=source;break;
            case 12:source.mainTexture=U.Texture2D.FromGodot("partial additive sample",partialTexture);break;
            default:
                image.SavePng(Path.Combine(output,"title.png"));File.WriteAllText(Path.Combine(output,"particle-additive.json"),JsonSerializer.Serialize(new{passed,scope="diagnostic Shader250 RGB, source Color defaults and mesh/particle publication; vector cases cover existing upload policy",cases=results},new JsonSerializerOptions{WriteIndented=true}));
                GD.Print($"PARTICLE_ADDITIVE_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);break;
        }
        renderer.SetPropertyBlock(block);
    }
    public override void _ExitTree(){bridge?.Dispose();strip?.Dispose();partialTexture?.Dispose();draw?.MaterialOverride?.Dispose();draw?.Mesh?.Dispose();}
}
