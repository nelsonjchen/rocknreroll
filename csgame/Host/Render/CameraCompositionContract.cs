// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;
namespace KatamariReroll.Host.Render;

// Opt-in depth/texture fixture, not original-game pixel parity evidence.
public partial class CameraCompositionContract:Node3D
{
    readonly List<string> checks=new();
    U.Camera camera;
    Camera3D nativeCamera;
    U.Canvas canvas;
    UI.Image background;
    CameraCanvasPlane plane;
    U.SpriteRenderer sprite;
    SpriteBridge spriteBridge;
    LineBridge front,back;
    string directory;
    int frame;
    const uint UiLayer=1u<<19;
    void Check(bool value,string message){if(!value)throw new Exception(message);checks.Add(message);}
    public override void _Ready()
    {
        try
        {
            AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
            KatamariReroll.Platform.WindowService.AllowFullscreen=false;
            var args=OS.GetCmdlineUserArgs();for(int i=0;i<args.Length-1;i++)if(args[i]=="--qa-output")directory=args[i+1];
            camera=new U.GameObject("camera").AddComponent<U.Camera>();camera.orthographic=true;camera.orthographicSize=4;
            var go=new U.GameObject("camera-canvas",true);
            canvas=go.AddComponent<U.Canvas>();canvas.renderMode=U.RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=5;canvas.sortingOrder=100;
            background=go.AddComponent<UI.Image>();background.color=new U.Color(.2f,.4f,.6f,1);
            sprite=new U.GameObject("sprite").AddComponent<U.SpriteRenderer>();sprite.sortingOrder=100;sprite.transform.position=new U.Vector3(3,0,4);
            // Raw imported texture rows are in Unity order, unlike SetPixels.
            using var pixels=Image.CreateFromData(2,2,false,Image.Format.Rgba8,new byte[]{255,0,0,255,0,255,0,255,0,0,255,255,255,255,0,255});
            var texture=new U.Texture2D(2,2){godotTexture=ImageTexture.CreateFromImage(pixels)};
            sprite.sprite=U.Sprite.Create(texture,new U.Rect(0,0,2,2),new U.Vector2(.5f,.5f),1);
            using(var arrays=SpriteBridge.Geometry(sprite))
                Check(arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array()[0]==new Vector3(-1,-1,0),"Sprite pivot and pixels per unit define world geometry");
            var clone=U.Object.Instantiate(sprite.gameObject).GetComponent<U.SpriteRenderer>();
            Check(clone.sortingOrder==100 && clone.sprite==sprite.sprite,"Sprite clone preserves original sorting and asset reference");clone.enabled=false;
            if(DisplayServer.GetName()=="headless"){GD.Print($"CAMERA_COMPOSITION_PASS {checks.Count}");GetTree().Quit();return;}
            if(directory==null)throw new Exception("Native contract requires guarded output");
            AddChild(new WorldEnvironment{Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear}});
            nativeCamera=new Camera3D{Projection=Camera3D.ProjectionType.Orthogonal,Size=8,Current=true,CullMask=1|UiLayer};AddChild(nativeCamera);
            plane=new CameraCanvasPlane(this,canvas,camera,GetWorld3D().Scenario);
            LineBridge Line(float y,float z,U.Color color)
            {
                var line=new U.GameObject("line").AddComponent<U.LineRenderer>();line.SetPositions(new[]{new U.Vector3(-2,y,z),new U.Vector3(1,y,z)});
                line.startWidth=line.endWidth=.25f;line.material.color=color;return new LineBridge(line,GetWorld3D().Scenario);
            }
            front=Line(1,4,U.Color.white);back=Line(-1,6,U.Color.red);spriteBridge=new SpriteBridge(sprite,GetWorld3D().Scenario);
        }
        catch(Exception e){Fail(e);}
    }
    public override void _Process(double delta)
    {
        if(plane==null)return;
        try
        {
            NativeCanvas.PrepareRoot(canvas,1280,720);plane.BeginFrame();
            if(frame<60)plane.Refresh(camera,new Vector2I(1280,720),new Vector2I(1280,720),UiLayer);
            plane.EndFrame();front.Flush(1);back.Flush(1);spriteBridge.Flush(1);
            if(++frame%10!=0)return;
            RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
            image.SavePng(Path.Combine(directory,$"composition-{frame}.png"));
            Color Pixel(float x,float y)=>image.GetPixel((int)(640+x*90),(int)(360-y*90));
            bool Near(Color a,Color b,float tolerance=.06f)=>Math.Abs(a.R-b.R)<tolerance && Math.Abs(a.G-b.G)<tolerance && Math.Abs(a.B-b.B)<tolerance;
            if(frame==10)
            {
                Check(Near(Pixel(-4,0),new Color(.2f,.4f,.6f)),"Camera UI preserves authored sRGB background color");
                Check(Near(Pixel(0,1),Colors.White),"Near opaque line is visible in front of higher-sorting camera UI");
                Check(Near(Pixel(0,-1),new Color(.2f,.4f,.6f)),"Camera UI covers the line behind its plane");
                Check(Near(Pixel(2.35f,.65f),Colors.Blue) && Near(Pixel(3.65f,-.65f),Colors.Green),"Imported sprite UV orientation and foreground composition");
                sprite.flipX=true;
            }
            else if(frame==20)
            {
                Check(Near(Pixel(2.35f,.65f),Colors.Yellow),"Sprite flip changes displayed texture orientation");
                sprite.sprite=U.Sprite.Create(sprite.sprite.texture,new U.Rect(0,0,2,2),new U.Vector2(.5f,.5f),2);
            }
            else if(frame==30)
            {
                Check(Near(Pixel(3.8f,0),new Color(.2f,.4f,.6f)),"Live sprite replacement updates world extent");
                nativeCamera.CullMask=1;
            }
            else if(frame==40)
            {
                Check(Near(Pixel(-4,0),Colors.Black) && Near(Pixel(0,-1),Colors.Red),"Camera-specific canvas layer is excluded from another camera mask");nativeCamera.CullMask=1|UiLayer;background.color=new U.Color(.2f,.4f,.6f,.5f);
            }
            else if(frame==50)
            {
                var bg=new Color(.2f,.4f,.6f).SrgbToLinear();
                var expected=new Color((bg.R+1)*.5f,bg.G*.5f,bg.B*.5f).LinearToSrgb();
                Check(Near(Pixel(0,-1),expected),"Translucent camera UI blends premultiplied linear color over behind-plane geometry");
                Check(Near(Pixel(0,1),Colors.White),"Translucent camera UI still respects foreground depth");
            }
            else if(frame==60){ }
            else
            {
                Check(Near(Pixel(-4,0),Colors.Black),"Unsubmitted canvas planes hide on the next frame");
                File.WriteAllText(Path.Combine(directory,"composition-contract.json"),JsonSerializer.Serialize(new{passed=true,checks},new JsonSerializerOptions{WriteIndented=true}));
                image.SavePng(Path.Combine(directory,"title.png"));Cleanup();GD.Print($"CAMERA_COMPOSITION_PASS {checks.Count}");GetTree().Quit();
            }
        }
        catch(Exception e){Fail(e);}
    }
    void Cleanup(){plane?.Dispose();plane=null;front?.Dispose();back?.Dispose();spriteBridge?.Dispose();}
    void Fail(Exception e){Cleanup();GD.PushError(e.ToString());GetTree().Quit(1);}
}
