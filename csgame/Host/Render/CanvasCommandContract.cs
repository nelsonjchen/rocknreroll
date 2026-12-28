// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;

namespace KatamariReroll.Host.Render;

// Native behavior regression: retained image commands must remain live across
// texture edits, hide/show, empty fills and changes to multi-polygon geometry.
public partial class CanvasCommandContract : Node
{
    NativeCanvas canvas;
    UI.RawImage raw;
    UI.Image filled, sliced;
    U.Texture2D texture;
    string output;
    int frame;
    bool passed=true;
    readonly List<object> checks=new();
    static Image Stripe(Color left,Color right)
    {
        var image=Image.CreateEmpty(8,8,false,Image.Format.Rgba8);
        image.Fill(left);image.FillRect(new Rect2I(4,0,4,8),right);return image;
    }
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
        KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();
        for(int i=0;i+1<args.Length;i++)if(args[i]=="--qa-output")output=args[i+1];
        if(output==null || DisplayServer.GetName()=="headless") { GetTree().Quit(1);return; }
        RenderingServer.SetDefaultClearColor(Colors.Black);
        var root=new U.GameObject("command mutations",true);root.AddComponent<U.Canvas>();
        U.GameObject Rect(string name,float x)
        {
            var go=new U.GameObject(name,true);go.transform.SetParent(root.transform,false);
            var rt=(U.RectTransform)go.transform;rt.sizeDelta=new U.Vector2(100,100);rt.anchoredPosition=new U.Vector2(x-640,0);return go;
        }
        using var stripe=Stripe(Colors.Red,Colors.Green);
        texture=new U.Texture2D(8,8) {godotTexture=ImageTexture.CreateFromImage(stripe)};
        raw=Rect("live texture",200).AddComponent<UI.RawImage>();raw.texture=texture;
        filled=Rect("empty fill",600).AddComponent<UI.Image>();filled.color=new U.Color(1,1,1,1);
        filled.type=UI.Image.Type.Filled;filled.fillMethod=UI.Image.FillMethod.Horizontal;filled.fillAmount=1;
        using var white=Stripe(Colors.White,Colors.White);
        var sprite=U.Sprite.Create(new U.Texture2D(8,8){godotTexture=ImageTexture.CreateFromImage(white)},new U.Rect(0,0,8,8),new U.Vector2(.5f,.5f));
        sprite.border=new U.Vector4(2,2,2,2);
        sliced=Rect("sliced center",1000).AddComponent<UI.Image>();sliced.overrideSprite=sprite;sliced.type=UI.Image.Type.Sliced;
        canvas=new NativeCanvas();AddChild(canvas);
    }
    void Mutate(int step)
    {
        switch(step)
        {
            case 1: raw.uvRect=new U.Rect(1,0,-1,1);break;
            case 2:
                using(var stripe=Stripe(Colors.Blue,Colors.Yellow))((ImageTexture)texture.godotTexture).Update(stripe);
                break;
            case 3:
                using(var stripe=Stripe(Colors.Magenta,Colors.Cyan))texture.godotTexture=ImageTexture.CreateFromImage(stripe);
                break;
            case 4: raw.gameObject.SetActive(false);break;
            case 5: raw.gameObject.SetActive(true);break;
            case 6: raw.color=new U.Color(1,1,1,0);break;
            case 7: raw.color=new U.Color(1,1,1,1);break;
            case 8: filled.fillAmount=0; sliced.fillCenter=false;break;
            case 9: filled.fillAmount=.5f; sliced.fillCenter=true;break;
            case 10: raw.rectTransform.anchoredPosition+=new U.Vector2(100,0);break;
            case 11: raw.rectTransform.sizeDelta=new U.Vector2(0,100);break;
            case 12: raw.rectTransform.sizeDelta=new U.Vector2(100,100);break;
        }
    }
    void Pixel(Image image,int step,string name,int x,Color expected)
    {
        var actual=image.GetPixel(x,360);
        bool ok=Math.Abs(actual.R-expected.R)<.02f && Math.Abs(actual.G-expected.G)<.02f && Math.Abs(actual.B-expected.B)<.02f;
        passed &= ok;checks.Add(new {step,name,ok,x,actual=new[]{actual.R,actual.G,actual.B},expected=new[]{expected.R,expected.G,expected.B}});
    }
    public override void _Process(double delta)
    {
        if(canvas==null)return;
        int step=frame/4;
        if(frame%4==0)Mutate(step);
        canvas.Refresh(1280,720);
        if(frame++%4!=2)return;
        RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        bool hidden=step is 4 or 6 or 11;
        var left=hidden?Colors.Black:step==0?Colors.Red:step==1?Colors.Green:step==2?Colors.Yellow:Colors.Cyan;
        var right=hidden?Colors.Black:step==0?Colors.Green:step==1?Colors.Red:step==2?Colors.Blue:Colors.Magenta;
        int x=step>=10?300:200;
        Pixel(image,step,"texture left",x-25,left);Pixel(image,step,"texture right",x+25,right);
        if(step>=10)Pixel(image,step,"old position cleared",175,Colors.Black);
        Pixel(image,step,"fill left",575,step==8?Colors.Black:Colors.White);
        Pixel(image,step,"fill right",625,step>=8?Colors.Black:Colors.White);
        Pixel(image,step,"sliced center",1000,step==8?Colors.Black:Colors.White);
        if(step!=12)return;
        image.SavePng(Path.Combine(output,"canvas-command-mutations.png"));
        File.WriteAllText(Path.Combine(output,"canvas-command-mutations.json"),JsonSerializer.Serialize(new {passed,checks},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"CANVAS_COMMAND_CONTRACT_{(passed?"PASS":"FAIL")} {checks.Count}");GetTree().Quit(passed?0:1);
    }
}
