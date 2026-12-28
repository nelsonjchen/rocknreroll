// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;
namespace KatamariReroll.Host.Render;

/// Native synthetic UI clipping fixture, using the production Canvas renderer.
public partial class CanvasClipContract : Node
{
    NativeCanvas canvas;
    UI.RectMask2D dynamicMask;
    UI.Image dynamicFillMask;
    U.Texture2D liveMaskTexture;
    Image liveMaskPixels;
    readonly List<object> results = new();
    bool passed = true;
    int frames;
    float expectedBaselineAdvance;
    string directory;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true); GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i=0;i<args.Length-1;i++) if (args[i]=="--capture-title") directory=args[i+1];
        if (directory==null || DisplayServer.GetName()=="headless") { GD.PushError("CanvasClipContract requires native guarded capture and explicit output"); GetTree().Quit(1); return; }
        var root = new U.GameObject("clip-fixture-canvas",true); root.AddComponent<U.Canvas>();
        U.GameObject Rect(string name,U.Transform parent,float x,float y,float w,float h)
        {
            var go=new U.GameObject(name,true); go.transform.SetParent(parent,false);
            var rt=(U.RectTransform)go.transform; rt.sizeDelta=new U.Vector2(w,h); rt.anchoredPosition=new U.Vector2(x,y); return go;
        }
        U.GameObject At(string name,float x,float y,float size) => Rect(name,root.transform,x-640,360-y,size,size);
        UI.Image Fill(U.GameObject parent,U.Color color,bool maskable=true)
        {
            var go=Rect("oversized image",parent.transform,0,0,200,200); var image=go.AddComponent<UI.Image>(); image.color=color; image.maskable=maskable; return image;
        }
        var simple=At("simple mask",100,100,100); dynamicMask=simple.AddComponent<UI.RectMask2D>(); Fill(simple,new U.Color(1,0,0,1));
        var nested=At("nested masks",350,100,100); nested.AddComponent<UI.RectMask2D>(); Fill(nested,new U.Color(1,0,0,1));
        var inner=Rect("inner mask",nested.transform,0,0,50,50); inner.AddComponent<UI.RectMask2D>(); Fill(inner,new U.Color(0,1,0,1));
        var disabled=At("disabled mask",600,100,100); disabled.AddComponent<UI.RectMask2D>().enabled=false; Fill(disabled,new U.Color(1,0,0,1));
        var optout=At("unmaskable image",850,100,100); optout.AddComponent<UI.RectMask2D>(); Fill(optout,new U.Color(0,0,1,1),false);
        var empty=At("empty intersection",1100,100,60); empty.AddComponent<UI.RectMask2D>();
        var outside=Rect("disjoint inner",empty.transform,0,-150,60,60); outside.AddComponent<UI.RectMask2D>(); Fill(outside,new U.Color(0,1,0,1));
        var textMask=At("text mask",250,400,100); textMask.AddComponent<UI.RectMask2D>();
        var text=Rect("oversized text",textMask.transform,0,0,400,100).AddComponent<UI.Text>(); text.text="MMMMMMMMMMMM"; text.fontSize=64; text.alignment=U.TextAnchor.MiddleLeft; text.horizontalOverflow=UI.HorizontalWrapMode.Overflow;
        var repo=Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"),".."));
        var import=System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? Path.Combine(repo,"local/imported/cs");
        var fontPath=Directory.EnumerateFiles(import,"*.ttf",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.Ordinal).First();
        text.font=new U.Font { godotFont=new FontFile { Data=File.ReadAllBytes(fontPath) } };
        expectedBaselineAdvance=text.font.godotFont.GetHeight(24);
        var shadow=At("alpha-independent text shadow",800,400,200).AddComponent<UI.Text>();
        shadow.text="MMMM"; shadow.font=text.font; shadow.fontSize=48; shadow.alignment=U.TextAnchor.MiddleCenter; shadow.color=new U.Color(1,1,1,0);
        var effect=shadow.gameObject.AddComponent<UI.Shadow>(); effect.effectColor=new U.Color(1,0,0,1); effect.effectDistance=new U.Vector2(8,-8); effect.useGraphicAlpha=false;
        var outline=At("text outline",1050,400,200).AddComponent<UI.Text>(); outline.text="MMMM"; outline.font=text.font; outline.fontSize=48; outline.alignment=U.TextAnchor.MiddleCenter;
        var border=outline.gameObject.AddComponent<UI.Outline>(); border.effectColor=new U.Color(1,0,0,1); border.effectDistance=new U.Vector2(3,2);
        UI.Text Label(string name,float x,int alignment,string value)
        {
            var label=Rect(name,root.transform,x-640,360-600,200,100).AddComponent<UI.Text>();
            label.font=text.font; label.fontSize=24; label.alignment=(U.TextAnchor)alignment; label.text=value; return label;
        }
        Label("center anchor",300,4,"MMMM"); Label("right anchor",650,5,"MMMM"); Label("left anchor",1000,3,"MMMM");
        Label("line baselines",500,4,"MM\nMM");
        var alphaMask=At("circle alpha mask",560,350,80);
        var circle=Image.CreateEmpty(64,64,false,Image.Format.Rgba8); circle.Fill(Colors.Transparent);
        for(int y=0;y<64;y++) for(int x=0;x<64;x++) if(new Vector2(x-31.5f,y-31.5f).Length()<30) circle.SetPixel(x,y,Colors.White);
        var maskTexture=new U.Texture2D(64,64) {godotTexture=ImageTexture.CreateFromImage(circle)};
        liveMaskTexture=maskTexture;liveMaskPixels=circle;
        alphaMask.AddComponent<UI.RawImage>().texture=maskTexture;
        alphaMask.AddComponent<UI.Mask>().showMaskGraphic=false;
        Fill(alphaMask,new U.Color(0,1,0,1));
        var nestedAlpha=Rect("nested filled alpha",alphaMask.transform,0,0,80,80);var half=nestedAlpha.AddComponent<UI.Image>();half.type=UI.Image.Type.Filled;half.fillMethod=UI.Image.FillMethod.Horizontal;half.fillAmount=.5f;
        nestedAlpha.AddComponent<UI.Mask>().showMaskGraphic=false;Fill(nestedAlpha,new U.Color(0,0,1,1));
        var alphaText=Rect("nested alpha glyphs",nestedAlpha.transform,0,0,240,80).AddComponent<UI.Text>();alphaText.font=text.font;alphaText.fontSize=24;alphaText.text="MMMMMMMMMMMM";alphaText.alignment=U.TextAnchor.MiddleCenter;alphaText.horizontalOverflow=UI.HorizontalWrapMode.Overflow;
        var filledMask=At("filled alpha mask",560,250,80);
        dynamicFillMask=filledMask.AddComponent<UI.Image>();dynamicFillMask.type=UI.Image.Type.Filled;dynamicFillMask.fillMethod=UI.Image.FillMethod.Horizontal;dynamicFillMask.fillAmount=.5f;
        filledMask.AddComponent<UI.Mask>().showMaskGraphic=false;Fill(filledMask,new U.Color(0,1,0,1));
        var aspectMask=At("aspect alpha mask",800,250,80);
        var whiteImage=Image.CreateEmpty(64,32,false,Image.Format.Rgba8);whiteImage.Fill(Colors.White);
        var wideTexture=new U.Texture2D(64,32) {godotTexture=ImageTexture.CreateFromImage(whiteImage)};
        var aspectGraphic=aspectMask.AddComponent<UI.Image>();aspectGraphic.overrideSprite=U.Sprite.Create(wideTexture,new U.Rect(0,0,64,32),new U.Vector2(.5f,.5f));aspectGraphic.preserveAspect=true;
        aspectMask.AddComponent<UI.Mask>().showMaskGraphic=false;Fill(aspectMask,new U.Color(0,1,0,1));
        var radialMask=At("radial alpha mask",1040,250,80);var radialGraphic=radialMask.AddComponent<UI.Image>();radialGraphic.type=UI.Image.Type.Filled;radialGraphic.fillMethod=UI.Image.FillMethod.Radial90;radialGraphic.fillOrigin=0;radialGraphic.fillClockwise=true;radialGraphic.fillAmount=.5f;
        radialMask.AddComponent<UI.Mask>().showMaskGraphic=false;Fill(radialMask,new U.Color(0,1,0,1));
        var hollow=Image.CreateEmpty(8,8,false,Image.Format.Rgba8);hollow.Fill(Colors.White);
        for(int y=2;y<6;y++) for(int x=2;x<6;x++) hollow.SetPixel(x,y,Colors.Transparent);
        var hollowTexture=new U.Texture2D(8,8) {godotTexture=ImageTexture.CreateFromImage(hollow)};
        var borderSprite=U.Sprite.Create(hollowTexture,new U.Rect(0,0,8,8),new U.Vector2(.5f,.5f));borderSprite.border=new U.Vector4(2,2,2,2);
        var slicedMask=At("sliced alpha mask",100,250,80);var slicedGraphic=slicedMask.AddComponent<UI.Image>();slicedGraphic.type=UI.Image.Type.Sliced;slicedGraphic.overrideSprite=borderSprite;
        slicedMask.AddComponent<UI.Mask>().showMaskGraphic=false;Fill(slicedMask,new U.Color(0,1,0,1));
        var stripe=Image.CreateEmpty(8,8,false,Image.Format.Rgba8);stripe.Fill(Colors.Transparent);
        for(int y=0;y<8;y++) for(int x=0;x<4;x++) stripe.SetPixel(x,y,Colors.White);
        var stripeTexture=new U.Texture2D(8,8) {godotTexture=ImageTexture.CreateFromImage(stripe)};
        var stripeSprite=U.Sprite.Create(stripeTexture,new U.Rect(0,0,8,8),new U.Vector2(.5f,.5f));
        var tiledMask=At("tiled alpha mask",300,250,80);var tiledGraphic=tiledMask.AddComponent<UI.Image>();tiledGraphic.type=UI.Image.Type.Tiled;tiledGraphic.overrideSprite=stripeSprite;
        tiledMask.AddComponent<UI.Mask>().showMaskGraphic=false;Fill(tiledMask,new U.Color(0,1,0,1));
        var tiledImage=At("tiled source geometry",100,500,60).AddComponent<UI.Image>();tiledImage.type=UI.Image.Type.Tiled;tiledImage.overrideSprite=stripeSprite;
        // The HUD's line to a collected prop runs far past both screen edges.
        UI.Image Strip(string name,float x,float y)
        {
            var strip=Rect(name,root.transform,x-640,360-y,12001*8,8).AddComponent<UI.Image>();
            strip.type=UI.Image.Type.Tiled;strip.overrideSprite=stripeSprite;return strip;
        }
        Strip("long tiled strip",640,700);
        Strip("long upright tiled strip",1230,360).rectTransform.localEulerAngles=new U.Vector3(0,0,90);
        canvas=new NativeCanvas(); AddChild(canvas);
    }
    void Check(Image image,string name,int x,int y,Func<Color,bool> accept)
    {
        var pixel=image.GetPixel(x,y); bool ok=accept(pixel); passed &= ok;
        results.Add(new { name,passed=ok,x,y,rgba=new[] {pixel.R,pixel.G,pixel.B,pixel.A} });
    }
    public override void _Process(double delta)
    {
        if (directory==null || canvas==null) return;
        canvas.Refresh(1280,720); frames++;
        if (frames!=8 && frames!=16 && frames!=24) return;
        RenderingServer.ForceDraw(); var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        bool Black(Color c)=>c.R<.01f && c.G<.01f && c.B<.01f;
        bool Red(Color c)=>c.R>.95f && c.G<.01f;
        if (frames==8)
        {
            Check(image,"image inside mask",100,100,Red); Check(image,"image outside mask",170,100,Black);
            Check(image,"alpha mask circle interior",560,380,c=>c.G>.95f && c.R<.01f);
            Check(image,"alpha mask transparent corner",524,314,Black);
            Check(image,"alpha mask outside rect",620,350,Black);
            Check(image,"nested alpha masks intersect coverage",540,380,c=>c.B>.95f && c.R<.01f);
            Check(image,"nested empty half retains parent graphic",580,380,c=>c.G>.95f && c.R<.01f);
            int alphaGlyphs=0,escapedAlphaGlyphs=0;
            for(int y=300;y<400;y++) for(int x=440;x<680;x++)
            {var pixel=image.GetPixel(x,y);if(pixel.R>.5f && pixel.G>.5f && pixel.B>.5f) {if(x>=520 && x<560 && y>=310 && y<390) alphaGlyphs++;else escapedAlphaGlyphs++;}}
            bool alphaTextOk=alphaGlyphs>0 && escapedAlphaGlyphs==0;passed&=alphaTextOk;results.Add(new{name="font glyphs obey nested texture masks",passed=alphaTextOk,inside=alphaGlyphs,outside=escapedAlphaGlyphs});
            Check(image,"horizontal mask includes filled half",540,250,c=>c.G>.95f && c.R<.01f);
            Check(image,"horizontal mask excludes empty half",580,250,Black);
            Check(image,"aspect mask includes fitted rectangle",800,250,c=>c.G>.95f && c.R<.01f);
            Check(image,"aspect mask excludes letterbox area",800,280,Black);
            Check(image,"radial mask includes source wedge",1010,250,c=>c.G>.95f && c.R<.01f);
            Check(image,"radial mask excludes empty wedge",1060,250,Black);
            Check(image,"sliced mask retains pixel border",61,250,c=>c.G>.95f && c.R<.01f);
            Check(image,"sliced mask stretches transparent center",100,250,Black);
            Check(image,"tiled mask first source cell",262,250,c=>c.G>.95f && c.R<.01f);
            Check(image,"tiled mask transparent cell",266,250,Black);
            Check(image,"tiled mask repeats source cell",270,250,c=>c.G>.95f && c.R<.01f);
            Check(image,"long strip opaque at the left edge",5,700,c=>c.R>.95f); Check(image,"long strip transparent at the left edge",2,700,Black);
            Check(image,"long strip opaque at the right edge",1277,700,c=>c.R>.95f); Check(image,"long strip transparent at the right edge",1274,700,Black);
            Check(image,"upright strip opaque at the top",1230,2,c=>c.R>.95f); Check(image,"upright strip transparent at the top",1230,5,Black);
            Check(image,"upright strip opaque at the bottom",1230,714,c=>c.R>.95f); Check(image,"upright strip transparent at the bottom",1230,717,Black);
            bool tileRange=NativeCanvas.ShownTiles(2000,4000,20,16059)==(99,201) && NativeCanvas.ShownTiles(-500,40,20,16059)==(0,3) &&
                NativeCanvas.ShownTiles(400000,401900,20,16059) is var (past,pastEnd) && past==pastEnd;
            passed&=tileRange;results.Add(new{name="only tiles that reach the screen are drawn",passed=tileRange});
            Check(image,"tiled graphic preserves repeated opaque cell",72,500,c=>c.R>.95f && c.G>.95f);
            Check(image,"tiled graphic preserves transparent cell",76,500,Black);
            Check(image,"nested mask inside",350,100,c=>c.G>.95f && c.R<.01f); Check(image,"nested intersection edge",390,100,Red); Check(image,"outside outer mask",420,100,Black);
            Check(image,"disabled mask",670,100,Red); Check(image,"maskable false",920,100,c=>c.B>.95f && c.R<.01f); Check(image,"empty nested intersection",1100,250,Black);
            int inside=0,outside=0;
            for (int y=340;y<460;y++) for (int x=40;x<460;x++) if (!Black(image.GetPixel(x,y)))
            { if (x>=200 && x<300 && y>=350 && y<450) inside++; else outside++; }
            bool textOk=inside>0 && outside==0; passed &= textOk; results.Add(new {name="font glyph clipping",passed=textOk,inside,outside});
            int shadowRed=0,outlineRed=0,outlineWhite=0;
            for (int y=310;y<490;y++) for (int x=700;x<1150;x++)
            {
                var p=image.GetPixel(x,y);
                if (p.R>.2f && p.G<.05f) { if (x<900) shadowRed++; else outlineRed++; }
                if (x>=950 && p.R>.8f && p.G>.8f && p.B>.8f) outlineWhite++;
            }
            bool shadowOk=shadowRed>0,outlineOk=outlineRed>0 && outlineWhite>0; passed &= shadowOk && outlineOk;
            results.Add(new {name="shadow ignores transparent graphic alpha when requested",passed=shadowOk,shadowRed});
            results.Add(new {name="outline retains foreground plus offset copies",passed=outlineOk,outlineRed,outlineWhite});
            (int Min,int Max) InkBounds(int start,int end)
            {
                int min=end,max=start;
                for (int y=540;y<660;y++) for (int x=start;x<end;x++) if (image.GetPixel(x,y).R>.5f) { min=Math.Min(min,x); max=Math.Max(max,x); }
                return (min,max);
            }
            var centered=InkBounds(200,400); var right=InkBounds(550,770); var left=InkBounds(880,1120);
            bool centerOk=Math.Abs((centered.Min+centered.Max)/2f-300)<2, rightOk=right.Max>=744 && right.Max<751, leftOk=left.Min>=899 && left.Min<=906;
            passed &= centerOk && rightOk && leftOk;
            results.Add(new {name="centered glyph anchor",passed=centerOk,min=centered.Min,max=centered.Max});
            results.Add(new {name="right glyph anchor",passed=rightOk,min=right.Min,max=right.Max});
            results.Add(new {name="left glyph anchor",passed=leftOk,min=left.Min,max=left.Max});
            var rows=new List<int>(); bool previousInk=false;
            for (int y=540;y<660;y++)
            {
                bool ink=false; for (int x=440;x<540;x++) ink |= image.GetPixel(x,y).R>.5f;
                if (ink && !previousInk) rows.Add(y); previousInk=ink;
            }
            bool linesOk=rows.Count==2 && Math.Abs(rows[1]-rows[0]-expectedBaselineAdvance)<1.5f; passed &= linesOk;
            results.Add(new {name="multiline native baseline advance",passed=linesOk,rows});
            Directory.CreateDirectory(directory); image.SavePng(Path.Combine(directory,"clipped.png"));
            dynamicMask.enabled=false;
            dynamicFillMask.fillAmount=.25f;
            liveMaskPixels.Fill(Colors.Transparent);
            ((ImageTexture)liveMaskTexture.godotTexture).Update(liveMaskPixels);
        }
        else if(frames==16)
        {
            Check(image,"disabled mask refresh reveals old clipped area",170,100,Red);
            Check(image,"changing fill updates mask coverage",550,250,Black);
            Check(image,"same RID mask pixel updates remain live",580,380,Black);
            liveMaskPixels.Fill(Colors.White);
            liveMaskTexture.godotTexture=ImageTexture.CreateFromImage(liveMaskPixels);
        }
        else
        {
            Check(image,"replacement texture on same source wrapper rebinds mask",580,380,c=>c.G>.95f && c.R<.01f);
            image.SavePng(Path.Combine(directory,"title.png"));
            File.WriteAllText(Path.Combine(directory,"canvas-clip-contract.json"),JsonSerializer.Serialize(new {scope="synthetic UI RectMask2D image/text fixture; not original scene parity",passed,cases=results},new JsonSerializerOptions {WriteIndented=true}));
            GD.Print($"CANVAS_CLIP_CONTRACT {(passed?"PASS":"FAIL")} {results.Count}"); GetTree().Quit(passed?0:1);
        }
    }
}
