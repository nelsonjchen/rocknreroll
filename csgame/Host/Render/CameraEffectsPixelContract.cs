// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
using PP=UnityEngine.PostProcessing;
namespace KatamariReroll.Host.Render;

// Opt-in native pixels exercise the camera-local compositor and original
// parameter upload, independently of gameplay or changes to source settings.
public partial class CameraEffectsPixelContract : Node
{
    readonly CameraEffects effects=new();
    readonly List<object> checks=new();
    U.Camera camera;PP.PostProcessingBehaviour component;TextureRect output;
    Image baseline;string directory;int frame;bool passed=true;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")directory=args[++i];
        if(directory==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        using var pixels=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);pixels.Fill(new Color(.3f,.6f,.9f));
        output=new TextureRect{Texture=ImageTexture.CreateFromImage(pixels),Size=new Vector2(1280,720)};AddChild(output);
        var overlay=new ColorRect{Color=Colors.White,Position=new Vector2(20,20),Size=new Vector2(40,40)};AddChild(overlay);
        var go=new U.GameObject("vignette pixel camera");camera=go.AddComponent<U.Camera>();component=go.AddComponent<PP.PostProcessingBehaviour>();
        component.profile=U.ScriptableObject.CreateInstance<PP.PostProcessingProfile>();
        var settings=component.profile.vignette.settings;settings.mode=PP.VignetteModel.Mode.Classic;settings.color=U.Color.black;
        settings.center=new U.Vector2(.5f,.5f);settings.intensity=.4f;settings.smoothness=.3f;settings.roundness=.85f;settings.rounded=false;
        component.profile.vignette.settings=settings;component.profile.vignette.enabled=true;component.enabled=false;
    }
    void Check(bool ok,string name){passed&=ok;checks.Add(new{name,passed=ok});}
    // Independent double-precision evaluation of the selected original PS.
    static double Factor(float u,float v,PP.VignetteModel.Settings s,double aspect)
    {
        double x=Math.Abs(u-s.center.x)*s.intensity*3,y=Math.Abs(v-s.center.y)*s.intensity*3;
        if(s.rounded)x*=aspect;
        double power=(1-s.roundness)*6+s.roundness;
        x=Math.Pow(x,power);y=Math.Pow(y,power);
        return Math.Pow(Math.Max(1-x*x-y*y,0),s.smoothness*5);
    }
    void Pixel(Image image,int x,int y,string name)
    {
        var source=baseline.GetPixel(x,y).SrgbToLinear();var s=component.profile.vignette.settings;
        double factor=Factor((x+.5f)/1280,1-(y+.5f)/720,s,1280.0/720);
        var expected=new Color(source.R*(float)factor,source.G*(float)factor,source.B*(float)factor).LinearToSrgb();
        var actual=image.GetPixel(x,y);
        Check(Math.Abs(actual.R-expected.R)<.012f && Math.Abs(actual.G-expected.G)<.012f && Math.Abs(actual.B-expected.B)<.012f,name);
    }
    public override void _Process(double delta)
    {
        effects.Update(camera,output,GetViewport().UseHdr2D);
        frame++;if(frame%8!=0)return;
        RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        if(frame==8){baseline=(Image)image.Duplicate();Check(output.Material==null,"Disabled source component leaves camera unprocessed");component.enabled=true;}
        if(frame==16)
        {
            Pixel(image,640,360,"Source center retains brightness");Pixel(image,1270,710,"Original classic vignette attenuates corner in linear light");
            Pixel(image,10,360,"Unrounded horizontal edge");Pixel(image,640,710,"Unrounded vertical edge");
            Check(image.GetPixel(40,40).R>.99f,"Later overlay HUD remains unaffected");
            var s=component.profile.vignette.settings;s.center=new U.Vector2(.3f,.7f);s.rounded=true;s.color=new U.Color(0,0,0,.1f);component.profile.vignette.settings=s;
        }
        if(frame==24)
        {
            Pixel(image,384,216,"Asymmetric Unity center maps to top-down viewport UV");Pixel(image,1100,600,"Rounded source mode applies camera aspect before power");
            Pixel(image,10,360,"Classic ignores vignette color alpha");component.profile.vignette.enabled=false;
        }
        if(frame==32)
        {
            Check(output.Material==null,"Runtime source profile disable removes compositor");
            Check(image.GetPixel(1270,710).IsEqualApprox(baseline.GetPixel(1270,710)),"Disabled effect restores original camera pixels");
            Directory.CreateDirectory(directory);image.SavePng(Path.Combine(directory,"camera-effects.png"));
            File.WriteAllText(Path.Combine(directory,"camera-effects-contract.json"),JsonSerializer.Serialize(new{passed,scope="Synthetic native source-vignette equation/camera-compositing control; not whole-game postprocessing parity",checks},new JsonSerializerOptions{WriteIndented=true}));
            GD.Print($"CAMERA_EFFECTS_PIXEL_CONTRACT {(passed?"PASS":"FAIL")} {checks.Count}");GetTree().Quit(passed?0:1);
        }
    }
    public override void _ExitTree(){effects.Dispose();baseline?.Dispose();}
}
