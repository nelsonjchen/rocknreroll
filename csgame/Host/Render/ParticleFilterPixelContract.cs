// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in native pixels: distinct authored mip colors separate base-only,
// nearest-mip and trilinear sampling without relying on visual judgement.
public partial class ParticleFilterPixelContract : Node
{
    readonly float[] lods={-1.25f,.25f,.75f,1.25f,1.75f,2.25f,2.75f,3.25f,3.75f,9};
    readonly Color[] colors={Colors.Red,new(0,1,0),Colors.Blue,Colors.White,Colors.Magenta,Colors.Cyan};
    readonly List<object> results=new();
    readonly List<U.Mesh> meshes=new();
    readonly U.MaterialPropertyBlock block=new();
    readonly U.Material[] sources=new U.Material[4];
    ImageTexture pixels,basePixels;
    U.Texture2D texture,baseTexture,overrideTexture;
    U.ParticleSystem system;
    U.ParticleSystemRenderer renderer;
    ParticleBridge bridge;
    ParticleTrails trails;
    TrailGeometry strip;
    MeshInstance3D stripInstance;
    string output;int phase,frames;bool passed=true;
    const int meshCases=120,trailCases=60,baseCases=12,overrideCases=3,total=meshCases+trailCases+baseCases+overrideCases;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i] is "--capture-title" or "--qa-output")output=args[i+1];
        if(output==null||DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        U.RenderSettings.ambientLight=U.Color.white;
        U.RenderSettings.ambientIntensity=1;
        var camera=new Camera3D{Position=new Vector3(0,0,3),Projection=Camera3D.ProjectionType.Orthogonal,Size=3};AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        // Build the mip bytes directly; generating averaged mips would conceal
        // selection errors. Every mip has a unique solid primary/secondary color.
        var bytes=new List<byte>();
        for(int level=0,size=32;size>0;level++,size/=2)
            for(int i=0;i<size*size;i++){var c=colors[level];bytes.Add((byte)(c.R*255));bytes.Add((byte)(c.G*255));bytes.Add((byte)(c.B*255));bytes.Add(255);}
        using(var image=Image.CreateFromData(32,32,true,Image.Format.Rgba8,bytes.ToArray()))pixels=ImageTexture.CreateFromImage(image);
        using(var image=Image.CreateEmpty(2,2,false,Image.Format.Rgba8))
        {
            image.SetPixel(0,0,Colors.Red);image.SetPixel(1,0,new Color(0,1,0));image.SetPixel(0,1,Colors.Blue);image.SetPixel(1,1,Colors.White);
            basePixels=ImageTexture.CreateFromImage(image);
        }
        texture=U.Texture2D.FromGodot("distinct mip colors",pixels);texture.wrapMode=U.TextureWrapMode.Repeat;
        baseTexture=U.Texture2D.FromGodot("base only",basePixels);baseTexture.wrapMode=U.TextureWrapMode.Clamp;
        overrideTexture=U.Texture2D.FromGodot("same mip colors, separate filter",pixels);overrideTexture.wrapMode=U.TextureWrapMode.Repeat;
        string[] names={"CustomParticle","CustomParticleAdd","Particles/Alpha Blended Premultiply","Particles/Additive"};
        for(int i=0;i<4;i++){sources[i]=new U.Material(U.Shader.Find(names[i])){mainTexture=texture};sources[i].SetVector("_TintColor",new U.Vector4(.5f,.5f,.5f,.5f));}
        var go=new U.GameObject("particle mip control");system=go.AddComponent<U.ParticleSystem>();
        var main=system.main;main.startLifetime=1000;main.startSpeed=0;main.startSize=2;main.startColor=U.Color.white;
        var emission=system.emission;emission.enabled=false;
        renderer=go.AddComponent<U.ParticleSystemRenderer>();renderer.source=JsonDocument.Parse("""{"m_RenderMode":4,"m_RenderAlignment":2}""").RootElement.Clone();
        Configure();bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);system.Emit(1);
    }
    U.Mesh Quad(float span,float center=1)
    {
        var m=new U.Mesh{vertices=new[]{new U.Vector3(-.5f,-.5f,0),new U.Vector3(.5f,-.5f,0),new U.Vector3(.5f,.5f,0),new U.Vector3(-.5f,.5f,0)},
            normals=new[]{U.Vector3.back,U.Vector3.back,U.Vector3.back,U.Vector3.back},
            uv=new[]{new U.Vector2(center-span/2,center-span/2),new U.Vector2(center+span/2,center-span/2),new U.Vector2(center+span/2,center+span/2),new U.Vector2(center-span/2,center+span/2)},triangles=new[]{0,2,1,0,3,2}};
        meshes.Add(m);return m;
    }
    void Configure()
    {
        block.Clear();renderer.SetPropertyBlock(null);
        if(phase<meshCases)
        {
            int index=phase%30;texture.filterMode=(U.FilterMode)(index/10);
            // Half the controls straddle a Mirror seam at the center pixel.
            texture.wrapMode=phase/30%2==0?U.TextureWrapMode.Repeat:U.TextureWrapMode.Mirror;
            float span=480*MathF.Pow(2,lods[index%10])/32;
            renderer.sharedMaterial=sources[phase/30];renderer.mesh=Quad(span,texture.wrapMode==U.TextureWrapMode.Mirror?1-span/480:1);
        }
        else if(phase<meshCases+trailCases)
        {
            int index=phase-meshCases;texture.filterMode=(U.FilterMode)(index%30/10);texture.wrapMode=U.TextureWrapMode.Repeat;
            if(trails==null)
            {
                bridge.Dispose();bridge=null;system.Clear(false);
                var data=JsonDocument.Parse("""{"lifetime":{"scalar":1},"widthOverTrail":{"scalar":1}}""").RootElement.Clone();
                trails=new ParticleTrails(system,data,GetViewport().FindWorld3D().Scenario);
                strip=new TrailGeometry();stripInstance=new MeshInstance3D{Mesh=strip.Mesh};AddChild(stripInstance);
            }
            renderer.sharedMaterials=new[]{sources[3],sources[index/30]};
            trails.Flush(1,true,U.Matrix4x4.identity,_=>U.Color.white,_=>1);
            var material=(ShaderMaterial)typeof(ParticleTrails).GetField("material",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(trails);
            float span=480*MathF.Pow(2,lods[index%10])/32;
            strip.Begin();strip.Point(new U.Vector3(-1,0,0),U.Vector3.right,1-span/2,1,U.Color.white);strip.Point(new U.Vector3(1,0,0),U.Vector3.right,1+span/2,1,U.Color.white);
            strip.Publish(material,1);
        }
        else
        {
            if(bridge==null)
            {
                stripInstance.Visible=false;trails.Dispose();trails=null;
                bridge=new ParticleBridge(system,GetViewport().FindWorld3D().Scenario);system.Emit(1);
            }
            renderer.sharedMaterial=sources[(phase-meshCases-trailCases)%4];
            if(phase<meshCases+trailCases+baseCases)
            {
                baseTexture.filterMode=(U.FilterMode)((phase-meshCases-trailCases)/4);
                renderer.sharedMaterial.mainTexture=baseTexture;renderer.mesh=Quad(0,.3f);
            }
            else
            {
                // The block's filter wins, including a live mutation. Removal
                // restores the source's Point sampler without replacing pixels.
                int index=phase-(total-overrideCases);renderer.sharedMaterial=sources[3];sources[3].mainTexture=texture;texture.filterMode=U.FilterMode.Point;
                renderer.source=JsonDocument.Parse("""{"m_RenderMode":0,"m_RenderAlignment":0}""").RootElement.Clone();
                float span=480*MathF.Pow(2,.75f)/32;sources[3].mainTextureScale=new U.Vector2(span,span);sources[3].mainTextureOffset=new U.Vector2(1-span/2,1-span/2);
                if(index<2){overrideTexture.filterMode=index==0?U.FilterMode.Trilinear:U.FilterMode.Bilinear;block.SetTexture("_MainTex",overrideTexture);renderer.SetPropertyBlock(block);}
            }
        }
    }
    Color Expected(out float lod,out U.FilterMode filter)
    {
        int index=phase<meshCases?phase%30:(phase-meshCases)%30;
        lod=lods[index%10];filter=texture.filterMode;
        if(phase>=meshCases+trailCases&&phase<total-overrideCases)
        {
            lod=0;filter=baseTexture.filterMode;
            return (filter==U.FilterMode.Point?Colors.Red:new Color(.82f,.1f,.1f)).LinearToSrgb();
        }
        if(phase>=total-overrideCases){lod=.75f;filter=phase==total-3?U.FilterMode.Trilinear:phase==total-2?U.FilterMode.Bilinear:U.FilterMode.Point;}
        float level=Math.Clamp(lod,0,colors.Length-1);
        return (filter==U.FilterMode.Trilinear?colors[(int)level].Lerp(colors[Math.Min((int)level+1,colors.Length-1)],level-MathF.Floor(level)):colors[(int)MathF.Floor(level+.5f)]).LinearToSrgb();
    }
    public override void _Process(double delta)
    {
        U.PlayerLoop.deltaTime=0;U.PlayerLoop.unscaledDeltaTime=0;bridge?.Flush(1);
        if(++frames%6!=0)return;
        var expected=Expected(out float lod,out var filter);RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var pixel=image.GetPixel(640,360);
        bool ok=Math.Abs(pixel.R-expected.R)<.012f&&Math.Abs(pixel.G-expected.G)<.012f&&Math.Abs(pixel.B-expected.B)<.012f;
        passed&=ok;results.Add(new{phase,path=phase<meshCases?"particle mesh":phase<meshCases+trailCases?"ribbon stream/material":phase<total-overrideCases?"no mip chain":"billboard material block filter",filter=filter.ToString(),lod,passed=ok,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A},expectedRgb=new[]{expected.R,expected.G,expected.B}});
        if(!ok)image.SavePng(Path.Combine(output,$"failed-{phase:D3}.png"));
        if(++phase<total){Configure();return;}
        image.SavePng(Path.Combine(output,"title.png"));File.WriteAllText(Path.Combine(output,"particle-filter.json"),JsonSerializer.Serialize(new{passed,scope="diagnostic actual particle and ribbon material mip/filter pixels; no original framebuffer, RNG, Soft blend or anisotropy parity claim",cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"PARTICLE_FILTER_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree()
    {
        bridge?.Dispose();trails?.Dispose();strip?.Dispose();foreach(var mesh in meshes)mesh.godotMesh?.Dispose();pixels?.Dispose();basePixels?.Dispose();
        if(renderer!=null)U.Object.DestroyImmediate(renderer.gameObject);
    }
}
