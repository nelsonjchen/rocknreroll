// SPDX-License-Identifier: MIT
using System;
using System.IO;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

public partial class RenderTextureContractHost : UnityHost
{
    public override void _Ready() { }
    public override void _Process(double delta) { }
    public override void _ExitTree() { }
}
// Opt-in native pixel check. No recovered game is booted by this scene.
public partial class RenderTextureCopyContract : Node
{
    NativeRenderHost renderer;
    U.Camera camera;
    U.RenderTexture source, copy;
    int frame, checks;
    bool done;
    U.GameObject shooter;
    string output;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);
        var args=OS.GetCmdlineUserArgs();
        for(int i=0;i+1<args.Length;i++)if(args[i]=="--capture-title")output=args[i+1];
        var host=new RenderTextureContractHost();AddChild(host);
        renderer=new NativeRenderHost(host);U.RenderHost.Current=renderer;
        source=new U.RenderTexture(16,16,0);copy=new U.RenderTexture(32,32,0);
        camera=new U.GameObject("pixel-camera").AddComponent<U.Camera>();
        camera.targetTexture=source;camera.cullingMask=0;camera.clearFlags=U.CameraClearFlags.Color;camera.backgroundColor=U.Color.red;
        TargetSkip.Sampled(source); // CaptureImage reads it at frame 3
        AddPhotoShooter();
    }
    // One observation per flush, after the canvas items it created have drawn
    // (deferred). macOS stops automatic draws for a covered no-focus window.
    public override void _Process(double delta)
    {
        renderer.Flush();
        Callable.From(() => { if (done) return; RenderingServer.ForceDraw(); Rendered(); }).CallDeferred();
    }
    // REROLL's own photo-mode camera, as OujiCameraController uses it.
    void AddPhotoShooter()
    {
        var eye=new U.GameObject("game camera").AddComponent<U.Camera>();
        eye.enabled=false;eye.cullingMask=0;eye.clearFlags=U.CameraClearFlags.Color;eye.backgroundColor=U.Color.green;
        shooter=new U.GameObject("GO_cameraShooter");shooter.SetActive(false);
        var component=shooter.AddComponent<global::CameraShooter>();
        void Set(string name,object value)=>typeof(global::CameraShooter).GetField(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).SetValue(component,value);
        Set("_camera_target",eye);Set("_camera",shooter.AddComponent<U.Camera>());
        // Its photo has the samples of the Anti-Aliasing row (EdgeSmoothing.Photo), whose object needs REROLL's texts to be made: here x4 by itself.
        const System.Reflection.BindingFlags any=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Instance;
        var rows=(global::QualitySetting)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(global::QualitySetting));
        typeof(global::QualitySetting).GetField("statusNo",any).SetValue(rows,new[]{0,1,1,0,1,1,1,1});
        typeof(global::QualitySetting).GetField("instance",any).SetValue(null,rows);
        component.Setup();
        Check(component.GetTexture().antiAliasing==4,"The photo has the row's samples in Chef's choice");
    }
    void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
    void Rendered()
    {
        try
        {
            frame++;
            if(frame==3)
            {
                using var actual=source.CaptureImage();Check(actual.GetPixel(8,8).R>.95f,"Source camera rendered red before copying");
                U.Graphics.Blit(source,copy);
                Check(U.RenderTexture.active==copy,"Blit selects destination as active target");
                using var captured=copy.CaptureImage();Check(captured.GetWidth()==32 && captured.GetPixel(16,16).R>.95f,"Copy is immediately readable and resized");
                var read=new U.Texture2D(32,32);read.ReadPixels(new U.Rect(0,0,32,32),0,0);
                Check(read.GetPixel(16,16).r>.95f,"Original Blit then ReadPixels sequence reads destination");
                CheckSpriteReadback();
                camera.backgroundColor=U.Color.blue;
            }
            if(frame==6)
            {
                using var actual=source.CaptureImage();Check(actual.GetPixel(8,8).B>.95f,"Source camera subsequently rendered blue");
                using var retained=copy.CaptureImage();Check(retained.GetPixel(16,16).R>.95f && retained.GetPixel(16,16).B<.05f,"Captured pixels do not follow later source frames");
                U.Graphics.Blit(source,copy);using var replaced=copy.CaptureImage();Check(replaced.GetPixel(16,16).B>.95f,"Second explicit copy replaces captured pixels");
                copy.Release();Check(U.RenderTexture.active==null && !copy.IsCreated(),"Release clears active target and resources");
                U.Graphics.Blit(source,copy);U.Object.DestroyImmediate(copy);
                Check(!copy && !copy.IsCreated() && U.RenderTexture.active==null,"DestroyImmediate releases capture resources");
                var deferred=new U.RenderTexture(16,16,0);U.Graphics.Blit(source,deferred);U.Object.Destroy(deferred);
                Check(deferred.IsCreated(),"Deferred destruction retains target until end of frame");
                U.PlayerLoop.EndOfFrame();Check(!deferred && !deferred.IsCreated() && U.RenderTexture.active==null,"Deferred destruction releases capture resources");
                shooter.SetActive(true);
            }
            if(frame==7)
            {
                // Shot: the camera is on for one frame and nothing shows its image.
                var taken=shooter.GetComponent<global::CameraShooter>().GetTexture();var photo=new U.RenderTexture(taken.width,taken.height,0);
                U.Graphics.Blit(taken,photo);var read=new U.Texture2D(taken.width,taken.height);read.ReadPixels(new U.Rect(0,0,taken.width,taken.height),0,0);
                Check(read.GetPixel(512,288).g>.95f,"The first photo of a mission holds the view, not black");
                if(output!=null){Directory.CreateDirectory(output);KatamariReroll.Host.Render.ViewportImage.Read(GetViewport()).SavePng(Path.Combine(output,"title.png"));}
                GD.Print($"RENDER_TEXTURE_COPY_CONTRACT_PASS {checks}");done=true;GetTree().Quit();
            }
        }
        catch(Exception e){done=true;GD.PushError(e.ToString());GetTree().Quit(1);}
    }
    void CheckSpriteReadback()
    {
        var original = U.RenderTexture.active;
        var target = new U.RenderTexture(4, 4, 0);
        target.blitImage = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        target.blitImage.FillRect(new Rect2I(0, 0, 4, 2), Colors.Red);
        target.blitImage.FillRect(new Rect2I(0, 2, 4, 2), Colors.Blue);
        U.RenderTexture.active = target;
        try
        {
            var read = new U.Texture2D(4, 4);
            read.ReadPixels(new U.Rect(0, 0, 4, 4), 0, 0);
            read.Apply();
            var sprite = U.Sprite.Create(read, new U.Rect(0, 0, 4, 4), U.Vector2.zero);
            using var upload = sprite.texture.godotTexture.GetImage();
            Check(upload.GetPixel(1, 3).R > .95f && upload.GetPixel(1, 0).B > .95f,
                "Result sprite samples the upper camera rows at high V");
            Check(read.GetPixel(1, 3).r > .95f && read.GetPixel(1, 0).b > .95f,
                "Unity pixel access retains the original readback coordinates");
        }
        finally
        {
            target.Release();
            U.RenderTexture.active = original;
        }
    }
    public override void _ExitTree()
    {
        renderer?.Dispose();U.RenderHost.Current=null;
    }
}
