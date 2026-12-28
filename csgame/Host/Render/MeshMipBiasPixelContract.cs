// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in native diagnostic. Distinct mip colors expose dropped, late-clamped
// or incorrectly rounded bias through the production material publisher.
public partial class MeshMipBiasPixelContract : Node
{
    readonly string[] names={"Unlit/Texture","Standard","Standard (Specular setup)","CustomStandardCutout","CustomStandard","CustomBackGround2","NiceCollectionMono"};
    readonly float[] biases={-4,-2,-.5f,.75f,4.5f};
    readonly Color[] colors={Colors.Red,new(0,1,0),Colors.Blue,Colors.White,Colors.Magenta,Colors.Cyan};
    readonly List<object> results=new();
    readonly U.MaterialPropertyBlock block=new();
    ImageTexture pixels,basePixels;
    U.Texture2D texture,overrideTexture,baseTexture;
    U.Material source;
    MeshInstance3D draw;QuadMesh quad;ShaderMaterial material;
    string output;int phase,frames;bool passed=true;
    float bias,lod;U.FilterMode filter;bool forced,noMips;
    int MipCases=>names.Length*3*biases.Length;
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
        using(var image=Image.CreateEmpty(2,2,false,Image.Format.Rgba8)){image.Fill(Colors.Red);basePixels=ImageTexture.CreateFromImage(image);}
        texture=U.Texture2D.FromGodot("distinct mip colors",pixels);overrideTexture=U.Texture2D.FromGodot("block bias",pixels);baseTexture=U.Texture2D.FromGodot("no mip chain",basePixels);
        quad=new QuadMesh{Size=new Vector2(2,2)};draw=new MeshInstance3D{Mesh=quad};AddChild(draw);Configure();
    }
    void Configure()
    {
        block.Clear();filter=(U.FilterMode)((phase/biases.Length)%3);bias=biases[phase%biases.Length];lod=2.25f;forced=phase<MipCases&&phase/(3*biases.Length)>=4;noMips=false;
        if(phase<MipCases)
            source=new U.Material(U.Shader.Find(names[phase/(3*biases.Length)])){mainTexture=texture};
        else
        {
            // Reuse the same source, texture and material across live mutations.
            int control=phase-MipCases;forced=false;
            if(control==0)source=new U.Material(U.Shader.Find("Unlit/Texture")){mainTexture=texture};
            filter=U.FilterMode.Bilinear;bias=0;
            if(control<3)
            {
                overrideTexture.filterMode=filter;overrideTexture.mipMapBias=control==0?-2:.75f;
                if(control<2){block.SetTexture("_MainTex",overrideTexture);bias=overrideTexture.mipMapBias;}
            }
            else if(control==3){bias=-2;lod=-.75f;}
            else {noMips=true;source.mainTexture=baseTexture;filter=(U.FilterMode)(control-4);bias=4.5f;}
        }
        var selected=noMips?baseTexture:texture;selected.filterMode=filter;selected.mipMapBias=phase>=MipCases&&phase<MipCases+3?0:bias;
        source.SetColor("_SpecColor",U.Color.black);source.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        float span=480*MathF.Pow(2,lod)/32;source.mainTextureScale=new U.Vector2(span,span);source.mainTextureOffset=new U.Vector2(1-span/2,1-span/2);
        material=(ShaderMaterial)MaterialBridge.Material(source,block,material);draw.MaterialOverride=material;
    }
    public override void _Process(double delta)
    {
        if(++frames%6!=0)return;
        float level=forced||noMips?0:Math.Clamp(lod+bias,0,colors.Length-1);
        var linear=filter==U.FilterMode.Trilinear?colors[(int)level].Lerp(colors[Math.Min((int)level+1,colors.Length-1)],level-MathF.Floor(level)):colors[(int)MathF.Floor(level+.5f)];
        if(source.shader.name=="Standard")linear*=.96f;
        var expected=linear.LinearToSrgb();RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());var pixel=image.GetPixel(640,360);
        bool ok=Math.Abs(pixel.R-expected.R)<.012f&&Math.Abs(pixel.G-expected.G)<.012f&&Math.Abs(pixel.B-expected.B)<.012f;
        passed&=ok;results.Add(new{phase,shader=source.shader.name,filter=filter.ToString(),lod,bias,forced,noMips,passed=ok,rgba=new[]{pixel.R,pixel.G,pixel.B,pixel.A},expectedRgb=new[]{expected.R,expected.G,expected.B}});
        if(!ok)image.SavePng(Path.Combine(output,$"failed-{phase:D3}.png"));
        if(++phase<MipCases+7){Configure();return;}
        image.SavePng(Path.Combine(output,"title.png"));File.WriteAllText(Path.Combine(output,"mesh-mip-bias.json"),JsonSerializer.Serialize(new{passed,scope="diagnostic native MainTex mip bias, explicit LOD0 preservation and live block mutation; not original framebuffer/anisotropy parity",cases=results},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"MESH_MIP_BIAS_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}");GetTree().Quit(passed?0:1);
    }
    public override void _ExitTree(){material?.Dispose();quad?.Dispose();pixels?.Dispose();basePixels?.Dispose();}
}
