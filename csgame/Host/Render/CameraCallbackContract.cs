// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

public sealed class CameraCallbackReceiver : U.MonoBehaviour
{
    public readonly List<string> Calls = new();
    public Action Pre, Post;
    public U.Camera SeenCamera;
    public U.RenderTexture SeenTarget;
    void OnPreRender() { Calls.Add("pre"); SeenCamera=U.Camera.current; SeenTarget=U.RenderTexture.active; Pre?.Invoke(); }
    void OnPostRender() { Calls.Add("post"); SeenCamera=U.Camera.current; SeenTarget=U.RenderTexture.active; Post?.Invoke(); }
}
public partial class CameraCallbackContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
            var go=new U.GameObject("camera");var camera=go.AddComponent<U.Camera>();
            var receiver=go.AddComponent<CameraCallbackReceiver>();
            var unrelated=new U.GameObject("unrelated").AddComponent<CameraCallbackReceiver>();
            var outer=new U.GameObject("outer").AddComponent<U.Camera>();
            var oldTarget=new U.RenderTexture(10,10,0);var newTarget=new U.RenderTexture(20,20,0);
            U.Camera.current=outer;U.RenderTexture.active=oldTarget;
            camera.targetTexture=oldTarget;receiver.Pre=()=>camera.targetTexture=newTarget;
            var frame=new CameraCallbacks(camera);frame.BeforeRender();
            Check(receiver.SeenCamera==camera && receiver.SeenTarget==oldTarget,"Pre sees submitted camera and initial target");
            Check(U.Camera.current==outer && U.RenderTexture.active==oldTarget,"Pre restores caller context");
            frame.AfterRender();frame.AfterRender();
            Check(string.Join(",",receiver.Calls)=="pre,post","Post fires once per submission");
            Check(receiver.SeenTarget==newTarget,"Post uses target selected during pre");
            Check(U.Camera.current==outer && U.RenderTexture.active==oldTarget,"Post restores caller context");
            Check(unrelated.Calls.Count==0,"Only scripts attached to rendered camera receive callbacks");
            receiver.Calls.Clear();receiver.enabled=false;frame=new CameraCallbacks(camera);frame.BeforeRender();frame.AfterRender();
            Check(receiver.Calls.Count==0,"Disabled behaviours receive neither callback");
            receiver.enabled=true;receiver.Pre=null;frame=new CameraCallbacks(camera);frame.BeforeRender();camera.enabled=false;frame.AfterRender();
            Check(string.Join(",",receiver.Calls)=="pre","Camera disabled before draw has no post");
            camera.enabled=true;receiver.Calls.Clear();CameraCallbackReceiver late=null;
            receiver.Pre=()=>late=go.AddComponent<CameraCallbackReceiver>();frame=new CameraCallbacks(camera);frame.BeforeRender();frame.AfterRender();
            Check(late.Calls.Count==0,"New receiver joins next submitted frame");
            receiver.Pre=null;frame=new CameraCallbacks(camera);frame.BeforeRender();U.Object.DestroyImmediate(late);frame.AfterRender();
            Check(late.Calls.Count==1,"Destroyed receiver omitted from post");
            receiver.Calls.Clear();frame.Capture();frame.BeforeRender();frame.AfterRender();
            Check(string.Join(",",receiver.Calls)=="pre,post","Reused submission resets completion and retires destroyed receiver");
            receiver.Pre=()=>late=go.AddComponent<CameraCallbackReceiver>();
            frame.Capture();frame.BeforeRender();frame.AfterRender();
            Check(late.Calls.Count==0,"Reused snapshot excludes receiver added by Pre");
            receiver.Pre=null;frame.Capture();frame.BeforeRender();frame.AfterRender();
            Check(string.Join(",",late.Calls)=="pre,post","Next reuse includes new receiver");
            long bytes=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1000;i++) frame.Capture();
            Check(GC.GetAllocatedBytesForCurrentThread()==bytes,"Warmed receiver snapshots allocate no arrays");
            receiver.Calls.Clear();frame=new CameraCallbacks(camera);frame.BeforeRender();U.Object.DestroyImmediate(go);frame.AfterRender();
            Check(receiver.Calls.Count==1,"Destroyed camera omitted from post");
            U.Camera.current=null;U.RenderTexture.active=null;
            GD.Print($"CAMERA_CALLBACK_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
