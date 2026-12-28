// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in native diagnostic. Distinct mip colors distinguish nearest-level
// sampling from base-only and trilinear sampling through the real material bridge.
public partial class MeshFilterPixelContract : Node
{
    readonly float[] lods={-1.25f,.25f,.75f,1.25f,1.75f,2.25f,2.75f,3.25f,3.75f,9};
    readonly Color[] colors={Colors.Red,new(0,1,0),Colors.Blue,Colors.White,Colors.Magenta,Colors.Cyan};
    readonly string[] shaders={"Unlit/Texture","CustomOuji","Standard","Standard (Specular setup)","CustomStandard","CustomBackGround2","NiceCollectionMono"};
    readonly List<object> results=new();
    readonly U.MaterialPropertyBlock block=new();
    ImageTexture pixels,basePixels;
    U.Texture2D texture,baseTexture,overrideTexture;
    U.Material source;
    MeshInstance3D draw;
    QuadMesh quad;
    ShaderMaterial material;
    string output;int phase,frames;bool passed=true;
    int MipCases=>shaders.Length*30;
    int Total=>MipCases+9;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i] is "--capture-title" or "--qa-output")output=args[i+1];
        if(output==null||DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        Directory.CreateDirectory(output);
        var camera=new Camera3D{Position=new Vector3(0,0,3),Projection=Camera3D.ProjectionType.Orthogonal,Size=3};AddChild(camera);
        camera.Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear};
        U.RenderSettings.ambientMode=3;U.RenderSettings.ambientLight=U.Color.white;U.RenderSettings.reflectionCube=null;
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
        overrideTexture=U.Texture2D.FromGodot("block sampler",pixels);overrideTexture.wrapMode=U.TextureWrapMode.Repeat;
        baseTexture=U.Texture2D.FromGodot("base only",basePixels);baseTexture.wrapMode=U.TextureWrapMode.Clamp;
        quad=new QuadMesh{Size=new Vector2(2,2)};draw=new MeshInstance3D{Mesh=quad};AddChild(draw);
        Configure();
    }
    void Configure()
    {
        block.Clear();
        int index=phase%30;
        texture.filterMode=(U.FilterMode)(index/10);
        float span=480*MathF.Pow(2,lods[index%10])/32;
        source=new U.Material(U.Shader.Find(phase<MipCases?shaders[phase/30]:"Unlit/Texture")){mainTexture=texture};
        source.SetColor("_SpecColor",U.Color.black);source.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        source.mainTextureScale=new U.Vector2(span,span);source.mainTextureOffset=new U.Vector2(1-span/2,1-span/2);
        if(phase>=MipCases&&phase<MipCases+6)
        {
            baseTexture.filterMode=(U.FilterMode)((phase-MipCases)%3);source.mainTexture=baseTexture;
            // Magnified bilinear and degenerate UVs also exercise textures with no mip chain.
            span=phase<MipCases+3?1:0;source.mainTextureScale=new U.Vector2(span,span);
            source.mainTextureOffset=new U.Vector2(.3f-span*.5f,.3f-span*.5f);
        }
        if(phase>=MipCases+6)
        {
            int control=phase-(MipCases+6);texture.filterMode=U.FilterMode.Point;
            span=480*MathF.Pow(2,.75f)/32;
            source.mainTextureScale=new U.Vector2(span,span);source.mainTextureOffset=new U.Vector2(1-span/2,1-span/2);
            if(control<2){overrideTexture.filterMode=control==0?U.FilterMode.Trilinear:U.FilterMode.Bilinear;block.SetTexture("_MainTex",overrideTexture);}
        }
        material=(ShaderMaterial)MaterialBridge.Material(source,block,material);draw.MaterialOverride=material;
    }
    Color Expected(out float lod,out U.FilterMode filter)
    {
        lod=lods[phase%10];filter=texture.filterMode;
        if(phase>=MipCases&&phase<MipCases+6)
        {
            lod=0;filter=baseTexture.filterMode;
            return (filter==U.FilterMode.Point?Colors.Red:new Color(.82f,.1f,.1f)).LinearToSrgb();
        }
        if(phase>=MipCases+6){lod=.75f;filter=phase==MipCases+6?U.FilterMode.Trilinear:phase==MipCases+7?U.FilterMode.Bilinear:U.FilterMode.Point;}
        bool forced=phase<MipCases&&phase/30>=4;
        float level=forced?0:Math.Clamp(lod,0,colors.Length-1);
        var linear=filter==U.FilterMode.Trilinear?colors[(int)level].Lerp(colors[Math.Min((int)level+1,colors.Length-1)],level-MathF.Floor(level)):colors[(int)MathF.Floor(level+.5f)];
        if(phase<MipCases&&shaders[phase/30]=="Standard")linear*=.96f;
        if(phase<MipCases&&shaders[phase/30]=="CustomOuji")linear*=.8f; // no light set: 0.8 of the texture
        return linear.LinearToSrgb();
    }
    public override void _Process(double delta)
    {
        if(++frames%6!=0)return;
        var expected=Expected(out float lod,out var filter);RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var pixel=image.GetPixel(640,360);
        bool ok=Math.Abs(pixel.R-expected.R)<.012f&&Math.Abs(pixel.G-expected.G)<.012f&&Math.Abs(pixel.B-expected.B)<.012f;
        passed&=ok;results.Add(new{phase,shader=source.shader.name,filter=filter.ToString(),lod,passed=ok,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A},expectedRgb=new[]{expected.R,expected.G,expected.B}});
        if(!ok)image.SavePng(Path.Combine(output,$"failed-{phase:D3}.png"));
        if(++phase<Total){Configure();return;}
        image.SavePng(Path.Combine(output,"title.png"));File.WriteAllText(Path.Combine(output,"mesh-filter.json"),JsonSerializer.Serialize(new{passed,scope="diagnostic native MainTex mip/filter pixels, preserved explicit LOD0, no mip chain and block sampler mutation; not original framebuffer or anisotropy parity",cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"MESH_FILTER_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree(){material?.Dispose();quad?.Dispose();pixels?.Dispose();basePixels?.Dispose();}
}
