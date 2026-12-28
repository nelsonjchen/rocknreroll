// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Read actual MultiMesh output against an independent texel-address oracle.
// Nonzero opposite borders distinguish clamp, repeat and mirror filtering.
public partial class ParticleAddressPixelContract : Node
{
    ParticleBridge bridge;
    U.ParticleSystemRenderer renderer;
    U.Texture2D texture,overrideTexture;
    ImageTexture pixels;
    readonly U.Material[] sources=new U.Material[4];
    readonly List<U.Mesh> meshes=new();
    readonly U.MaterialPropertyBlock block=new();
    readonly List<object> results=new();
    readonly Vector2[] coordinates={new(-.125f,.25f),new(1.125f,.75f),new(1.75f,-1.25f),new(0,1)};
    readonly Color[] texels={Colors.Red,new(0,1,0),Colors.Blue,Colors.White};
    string output;int frames,phase;bool passed=true;
    const int matrixCases=64;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        U.RenderSettings.ambientLight=U.Color.white;
        U.RenderSettings.ambientIntensity=1;
        var camera=new Camera3D{Position=new Vector3(0,0,3),Projection=Camera3D.ProjectionType.Orthogonal,Size=3};AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        using var image=Image.CreateEmpty(2,2,false,Image.Format.Rgba8);
        for(int y=0;y<2;y++)for(int x=0;x<2;x++)image.SetPixel(x,y,texels[y*2+x]);
        pixels=ImageTexture.CreateFromImage(image);texture=U.Texture2D.FromGodot("asymmetric particle borders",pixels);
        overrideTexture=U.Texture2D.FromGodot("same pixels, separate source address",pixels);overrideTexture.wrapMode=U.TextureWrapMode.Clamp;
        string[] names={"CustomParticle","CustomParticleAdd","Particles/Alpha Blended Premultiply","Particles/Additive"};
        for(int i=0;i<sources.Length;i++){sources[i]=new U.Material(U.Shader.Find(names[i])){mainTexture=texture};sources[i].SetVector("_TintColor",new U.Vector4(.5f,.5f,.5f,.5f));}
        foreach(var uv in coordinates)
            meshes.Add(new U.Mesh{vertices=new[]{new U.Vector3(-.5f,-.5f,0),new U.Vector3(.5f,-.5f,0),new U.Vector3(.5f,.5f,0),new U.Vector3(-.5f,.5f,0)},
                normals=new[]{U.Vector3.back,U.Vector3.back,U.Vector3.back,U.Vector3.back},
                uv=new[]{new U.Vector2(uv.X,uv.Y),new U.Vector2(uv.X,uv.Y),new U.Vector2(uv.X,uv.Y),new U.Vector2(uv.X,uv.Y)},triangles=new[]{0,2,1,0,3,2}});
        var go=new U.GameObject("particle address control");var system=go.AddComponent<U.ParticleSystem>();
        var main=system.main;main.startLifetime=1000;main.startSpeed=0;main.startSize=2;main.startColor=U.Color.white;
        var emission=system.emission;emission.enabled=false;
        renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.source=JsonDocument.Parse("""{"m_RenderMode":4,"m_RenderAlignment":2}""").RootElement.Clone();
        Configure();bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);system.Emit(1);
    }
    void Configure()
    {
        block.Clear();
        if(phase<matrixCases)
        {
            texture.wrapMode=(U.TextureWrapMode)(phase/16);renderer.sharedMaterial=sources[(phase/4)%4];renderer.mesh=meshes[phase%4];
        }
        else
        {
            renderer.sharedMaterial=sources[3];renderer.mesh=meshes[0];texture.wrapMode=U.TextureWrapMode.Repeat;
            // Billboard UV is constant via ST; this also tests the override's
            // sampler, live mutation and removal without replacing its pixels.
            renderer.source=JsonDocument.Parse("""{"m_RenderMode":0,"m_RenderAlignment":0}""").RootElement.Clone();
            sources[3].mainTextureScale=U.Vector2.zero;sources[3].mainTextureOffset=new U.Vector2(coordinates[0].X,coordinates[0].Y);
            if(phase is 64 or 65){overrideTexture.wrapMode=phase==64?U.TextureWrapMode.Clamp:U.TextureWrapMode.Repeat;block.SetTexture("_MainTex",overrideTexture);}
        }
        renderer.SetPropertyBlock(block);
    }
    Color Expected(Vector2 uv,U.TextureWrapMode wrap)
    {
        // Address integer texel indices rather than copying shader UV folding.
        int Index(int i)=>wrap switch
        {
            U.TextureWrapMode.Repeat=>(i%2+2)%2,
            U.TextureWrapMode.Mirror=>new[]{0,1,1,0}[(i%4+4)%4],
            _=>Math.Clamp(i,0,1),
        };
        if(wrap==U.TextureWrapMode.MirrorOnce)uv=uv.Abs();
        float x=uv.X*2-.5f,y=uv.Y*2-.5f;int ix=(int)MathF.Floor(x),iy=(int)MathF.Floor(y);
        float fx=x-ix,fy=y-iy;
        Color Sample(int px,int py)=>texels[Index(py)*2+Index(px)];
        return Sample(ix,iy).Lerp(Sample(ix+1,iy),fx).Lerp(Sample(ix,iy+1).Lerp(Sample(ix+1,iy+1),fx),fy).LinearToSrgb();
    }
    public override void _Process(double delta)
    {
        if(bridge==null)return;
        U.PlayerLoop.deltaTime=0;U.PlayerLoop.unscaledDeltaTime=0;bridge.Flush(1);
        if(++frames%6!=0)return;
        var uv=coordinates[phase<matrixCases?phase%4:0];var wrap=phase<matrixCases?texture.wrapMode:phase==64?U.TextureWrapMode.Clamp:U.TextureWrapMode.Repeat;
        var expected=Expected(uv,wrap);RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var pixel=image.GetPixel(640,360);
        bool ok=Math.Abs(pixel.R-expected.R)<.012f&&Math.Abs(pixel.G-expected.G)<.012f&&Math.Abs(pixel.B-expected.B)<.012f;
        passed&=ok;results.Add(new{phase,wrap=wrap.ToString(),shader=renderer.sharedMaterial.shader.name,path=phase<matrixCases?"mesh":"billboard block transition",uv=new[]{uv.X,uv.Y},passed=ok,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A},expectedRgb=new[]{expected.R,expected.G,expected.B}});
        if(++phase<67){Configure();return;}
        image.SavePng(Path.Combine(output,"title.png"));File.WriteAllText(Path.Combine(output,"particle-address.json"),JsonSerializer.Serialize(new{passed,scope="diagnostic source texture address modes and bilinear border taps; no mip/filter/anisotropy or original framebuffer parity claim",cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"PARTICLE_ADDRESS_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree()
    {
        bridge?.Dispose();foreach(var mesh in meshes)mesh.godotMesh?.Dispose();pixels?.Dispose();
        if(renderer!=null)U.Object.DestroyImmediate(renderer.gameObject);
    }
}
