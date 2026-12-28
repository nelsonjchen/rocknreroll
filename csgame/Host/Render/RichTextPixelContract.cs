// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;
namespace KatamariReroll.Host.Render;
// Original-font synthetic size-span fixture, separate from scene acceptance.
public partial class RichTextPixelContract:Node
{
    NativeCanvas canvas;string output;int frames;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i<args.Length-1;i++)if(args[i]=="--capture-title")output=args[i+1];
        if(output==null||DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        var repo=Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"),".."));
        var file=Directory.EnumerateFiles(System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")??Path.Combine(repo,"local/imported/cs"),"*.ttf",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.Ordinal).First();
        var font=new U.Font {godotFont=new FontFile{Data=File.ReadAllBytes(file)}};
        var root=new U.GameObject("size span fixture",true);root.AddComponent<U.Canvas>();
        void Label(string value,float x)
        {
            var go=new U.GameObject("size span",true);go.transform.SetParent(root.transform,false);var rt=(U.RectTransform)go.transform;
            rt.sizeDelta=new U.Vector2(300,180);rt.anchoredPosition=new U.Vector2(x-640,160);
            var text=go.AddComponent<UI.Text>();text.font=font;text.fontSize=80;text.text=value;text.alignment=U.TextAnchor.MiddleLeft;text.horizontalOverflow=UI.HorizontalWrapMode.Overflow;
        }
        Label("m",200);Label("<size=\"40\">m</size>",600);Label("<size=120>m</size>",1000);
        canvas=new NativeCanvas();AddChild(canvas);canvas.Refresh(1280,720);
    }
    public override void _Process(double delta)
    {
        canvas.Refresh(1280,720);if(++frames!=10)return;RenderingServer.ForceDraw();
        try
        {
            var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());image.SavePng(Path.Combine(output,"title.png"));
            (int Width,int Height) Ink(int low,int high)
            {
                int minX=high,maxX=low,minY=350,maxY=50;
                for(int y=50;y<350;y++)for(int x=low;x<high;x++)if(image.GetPixel(x,y).R>.6f){minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);}
                return(maxX-minX+1,maxY-minY+1);
            }
            var normal=Ink(50,350);var small=Ink(450,750);var large=Ink(850,1150);
            bool pass=small.Height>0 && small.Height<normal.Height*.65f && small.Width<normal.Width*.65f && large.Height>normal.Height*1.35f;
            File.WriteAllText(Path.Combine(output,"rich-size-pixels.json"),JsonSerializer.Serialize(new {passed=pass,normal=new{normal.Width,normal.Height},small=new{small.Width,small.Height},large=new{large.Width,large.Height}}));
            GD.Print($"RICH_SIZE_PIXEL_CONTRACT_{(pass?"PASS":"FAIL")}");GetTree().Quit(pass?0:1);
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
