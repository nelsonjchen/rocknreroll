// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using U=UnityEngine;
using UnityEngine.SceneManagement;
namespace KatamariReroll.Host.Render;

/// Opt-in original GameOver scene mount: no mission/progression claim.
public partial class GameOverRainProbe : Node
{
    UnityHost host;string output;int frame;bool rainA,firstFrame;
    readonly System.Collections.Generic.List<object> profile=new();
    bool Headless=>DisplayServer.GetName()=="headless";
    public override void _Ready()
    {
        var args=OS.GetCmdlineUserArgs();for(int i=0;i<args.Length;i++)if(args[i]=="--qa-output" && i+1<args.Length)output=args[++i];else if(args[i]=="--qa-rain-a")rainA=true;else if(args[i]=="--qa-first-frame")firstFrame=true;
        if(output==null){GetTree().Quit(1);return;}
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        host=new UnityHost();AddChild(host);host.SetProcess(false);
        var scene=SceneManager.CreateScene("GameOver");SceneManager.SetActiveScene(scene);
        var context=host.Loader.AssetContext("level7");var roots=new System.Collections.Generic.List<U.GameObject>();
        foreach(var record in context.File.Objects.Values)
        {
            var type=KatamariReroll.Data.SerializedFileData.Type(record);
            if(type is not ("Transform" or "RectTransform"))continue;
            var data=KatamariReroll.Data.SerializedFileData.Data(record);
            if(data.GetProperty("m_Father").GetProperty("m_PathID").GetInt64()!=0)continue;
            roots.Add((U.GameObject)host.Loader.Get(context,data.GetProperty("m_GameObject").GetProperty("m_PathID").GetInt64()));
        }
        // Static original scene graph: omit gameplay callbacks before activation,
        // rather than calling mission-dependent Awake/Start with fake globals.
        foreach(var root in roots)
        {
            foreach(var mb in root.GetComponentsInChildren<U.MonoBehaviour>(true))if(mb is not U.EventSystems.UIBehaviour)U.Object.DestroyImmediate(mb);
            SceneManager.AttachRoot(root,scene);
        }
        U.Lifecycle.ActivateLoaded(roots);
        NativeRenderHost.DebugParticleMeasurement=(name,ms,count,segments)=>{if(frame>=60)profile.Add(new{frame,name,ms,count,segments});};
        foreach(var root in SceneManager.GetSceneByName("GameOver").GetRootGameObjects())
            foreach(var t in root.GetComponentsInChildren<U.Transform>(true))
                if(t.name is "RainA" or "RainB")t.gameObject.SetActive(t.name==(rainA?"RainA":"RainB") && root.name=="Canvas (1)");
        foreach(var root in SceneManager.GetSceneByName("GameOver").GetRootGameObjects())
            foreach(var t in root.GetComponentsInChildren<U.Transform>(true))
            {
                if(t.name is "I_KingBody_BG" or "I_KingBody_CapeOpen")t.gameObject.SetActive(true);
                if(t.name is "Flash" or "Image_skip")t.gameObject.SetActive(false);
            }
        foreach(var c in U.Object.FindObjectsOfType<U.Canvas>())if(c.gameObject.scene.name!="GameOver")c.gameObject.SetActive(false);
        foreach(var p in U.Object.FindObjectsOfType<U.ParticleSystem>())p.Play(false);
    }
    public override async void _Process(double delta)
    {
        U.PlayerLoop.deltaTime=1f/60;U.PlayerLoop.unscaledDeltaTime=1f/60;
        ((NativeRenderHost)U.RenderHost.Current).Flush();
        if(++frame is not (120 or 240) && !(firstFrame && frame==1))return;
        File.WriteAllText(Path.Combine(output,"particle-profile.json"),JsonSerializer.Serialize(profile));
        if(!Headless){
        // Publication in _Process precedes the first native draw. Keep the
        // simulated state fixed while the renderer produces its screenshot.
        SetProcess(false);
        await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
        foreach(var camera in U.Camera.allCameras)if(camera.targetTexture is {} rt)rt.godotTexture?.GetImage()?.SavePng(Path.Combine(output,$"target-{frame}.png"));
        var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());image.SavePng(Path.Combine(output,$"rain-{frame}.png"));
        SetProcess(true);}
        File.WriteAllText(Path.Combine(output,"rain-state.json"),JsonSerializer.Serialize(new{scope="Original GameOver rendering diagnostic mount; game scripts omitted before activation; not a mission replay",rain=rainA?"RainA":"RainB",particles=U.Object.FindObjectsOfType<U.ParticleSystem>().Select(p=>new{p.name,p.particleCount,position=p.transform.position.ToString(),scale=p.transform.lossyScale.ToString()}),cameras=U.Camera.allCameras.Select(c=>new{c.name,c.cullingMask,rt=c.targetTexture?.name})}));
        if(firstFrame)File.Copy(Path.Combine(output,"rain-state.json"),Path.Combine(output,$"rain-state-{frame}.json"),true);
        if(frame==240)GetTree().Quit();
    }
    public override void _ExitTree()=>NativeRenderHost.DebugParticleMeasurement=null;
}
