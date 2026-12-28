// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using TMPro;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;
// Authored SDF coverage fixture; this is not a retail-font parity capture.
public partial class TmpPixelContract:Node
{
    NativeCanvas canvas;string output;int frames;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i<args.Length-1;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null||DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        var image=Image.CreateEmpty(64,64,false,Image.Format.Rgba8);
        for(int y=0;y<64;y++)for(int x=0;x<64;x++)
        {float d=Math.Clamp(.5f+(20-new Vector2(x-31.5f,y-31.5f).Length())/12,0,1);image.SetPixel(x,y,new Color(1,1,1,d));}
        var font=new TMP_FontAsset {atlas=new U.Texture2D(64,64){godotTexture=ImageTexture.CreateFromImage(image)}};
        font.m_fontInfo=new(){PointSize=64,Scale=1,LineHeight=64,Ascender=64,Descender=0,Padding=0};
        font.m_glyphInfoList.Add(new(){id='O',width=64,height=64,xOffset=0,yOffset=64,xAdvance=70,scale=1});
        var root=new U.GameObject("SDF fixture",true);root.AddComponent<U.Canvas>();
        TMP_Text Label(float x,TextAlignmentOptions alignment)
        {
            var go=new U.GameObject("atlas glyph",true);go.transform.SetParent(root.transform,false);
            var rt=(U.RectTransform)go.transform;rt.sizeDelta=new U.Vector2(200,100);rt.anchoredPosition=new U.Vector2(x-640,360-200);
            var text=go.AddComponent<TextMeshProUGUI>();text.font=font;text.fontSize=64;text.text="O";text.alignment=alignment;return text;
        }
        // One text that mixes a retail atlas (its distances in red, no alpha), a picture (white, shape in alpha)
        // and a fallback font's atlas with alpha: "Continue m game?" once showed m as a solid box.
        var red=Image.CreateEmpty(64,64,false,Image.Format.R8);
        for(int y=0;y<64;y++)for(int x=0;x<64;x++)red.SetPixel(x,y,new Color(image.GetPixel(x,y).A,0,0));
        var redFont=new TMP_FontAsset {atlas=new U.Texture2D(64,64){godotTexture=ImageTexture.CreateFromImage(red),FieldInRed=true}};
        redFont.m_fontInfo=font.m_fontInfo;redFont.m_glyphInfoList.Add(font.m_glyphInfoList[0]);
        var alphaFallback=new TMP_FontAsset {atlas=font.atlas};alphaFallback.m_fontInfo=font.m_fontInfo;
        alphaFallback.m_glyphInfoList.Add(new(){id='P',width=64,height=64,xOffset=0,yOffset=64,xAdvance=70,scale=1});
        redFont.fallbackFontAssets.Add(alphaFallback);
        var letters=new TMP_SpriteAsset {spriteSheet=font.atlas};letters.spriteInfoList.Add(new(){width=64,height=64,yOffset=64,xAdvance=70});
        var mixed=Label(300,TextAlignmentOptions.TopLeft);mixed.font=redFont;mixed.spriteAsset=letters;mixed.richText=true;mixed.text="O<sprite index=0 tint=1>P";
        ((U.RectTransform)mixed.transform).sizeDelta=new U.Vector2(300,100);((U.RectTransform)mixed.transform).anchoredPosition=new U.Vector2(300-640,360-600);
        Label(200,TextAlignmentOptions.TopLeft);Label(500,TextAlignmentOptions.Center);Label(800,TextAlignmentOptions.BottomRight);
        var mask=new U.GameObject("alpha mask",true);mask.transform.SetParent(root.transform,false);var mr=(U.RectTransform)mask.transform;mr.sizeDelta=new U.Vector2(32,64);mr.anchoredPosition=new U.Vector2(460,160);
        mask.AddComponent<U.UI.Image>();mask.AddComponent<U.UI.Mask>().showMaskGraphic=false;
        var clipped=Label(1100,TextAlignmentOptions.Center);clipped.transform.SetParent(mask.transform,false);((U.RectTransform)clipped.transform).anchoredPosition=U.Vector2.zero;
        if(Array.IndexOf(args,"--retail-tmp")>=0)
        {
            var repo=Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"),".."));
            var store=new KatamariReroll.Data.DumpStore(System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")??Path.Combine(repo,"local/imported/cs"));var loader=new KatamariReroll.Data.UnityLoader(store);
            var original=(TMP_FontAsset)loader.Get(loader.AssetContext("sharedassets12.assets"),38);
            var label=Label(640,TextAlignmentOptions.Center);label.font=original;label.fontSize=36;label.text="Delete this save data?";((U.RectTransform)label.transform).sizeDelta=new U.Vector2(950,140);((U.RectTransform)label.transform).anchoredPosition=new U.Vector2(0,-100);
            File.WriteAllText(Path.Combine(output,"retail-font.json"),JsonSerializer.Serialize(new {original.name,glyphs=original.m_glyphInfoList.Count,atlas=original.atlas?.godotTexture!=null,point=original.m_fontInfo.PointSize}));
        }
        canvas=new NativeCanvas();AddChild(canvas);canvas.Refresh(1280,720);
    }
    // Once this never saw a drawn frame and sat there until the runner gave up: macOS draws no window it takes for
    // covered. Draw one here after 3 seconds; if even that is not reported, say so instead of waiting.
    const double DrawAfter=3,GiveUp=6;double waited;bool forced,drawn;
    void WaitForDraw(double delta)
    {
        if(drawn)return;waited+=delta;
        if(waited>DrawAfter&&!forced){forced=true;GD.Print($"TMP_PIXEL no frame drawn in {DrawAfter} s (window can draw: {DisplayServer.WindowCanDraw()}); drawing one");RenderingServer.ForceDraw();}
        else if(waited>GiveUp){drawn=true;GD.PushError($"TMP_PIXEL_CONTRACT_FAIL no frame drawn in {GiveUp} s (window can draw: {DisplayServer.WindowCanDraw()})");GetTree().Quit(1);}
    }
    public override async void _Process(double delta)
    {
        if(canvas==null)return;canvas.Refresh(1280,720);if(++frames>10)WaitForDraw(delta);if(frames!=10)return;GD.Print("TMP_PIXEL_READBACK_WAIT");await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
        if(drawn)return;drawn=true;
        try
        {
            var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());image.SavePng(Path.Combine(output,"title.png"));
            bool Ink(int x,int y)=>image.GetPixel(x,y).R>.8f;
            var cases=new[]{(name:"left baseline",ok:Ink(132,182)),(name:"center baseline",ok:Ink(497,200)),(name:"right baseline",ok:Ink(862,218)),(name:"SDF outside",ok:!Ink(105,155)),(name:"nested alpha inside",ok:Ink(1100,200)),(name:"nested alpha outside",ok:!Ink(1120,200)),
                (name:"red atlas inside",ok:Ink(182,582)),(name:"red atlas outside",ok:!Ink(153,553)),(name:"inline picture inside",ok:Ink(252,582)),(name:"inline picture outside",ok:!Ink(223,553)),
                (name:"fallback alpha atlas inside",ok:Ink(322,582)),(name:"fallback alpha atlas outside",ok:!Ink(293,553))};
            File.WriteAllText(Path.Combine(output,"tmp-pixels.json"),JsonSerializer.Serialize(cases.Select(c=>new {c.name,c.ok})));
            bool pass=cases.All(c=>c.ok);GD.Print($"TMP_PIXEL_CONTRACT_{(pass?"PASS":"FAIL")} {cases.Length} {string.Join(", ",cases.Where(c=>!c.ok).Select(c=>c.name))}");GetTree().Quit(pass?0:1);
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
