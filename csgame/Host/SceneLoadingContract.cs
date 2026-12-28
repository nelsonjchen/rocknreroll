using System;
using System.Linq;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Host;

public partial class SceneLoadingContract : Node
{
    sealed class FixtureSource : ISceneSource
    {
        public bool Resolves(string name) => false;
        public bool Build(string path, int index, Scene target)
        {
            var root = new U.GameObject(path);
            SceneManager.MoveGameObjectToScene(root, target);
            return true;
        }
    }

    public override void _Ready()
    {
        try
        {
            int checks = 0; void Check(bool yes, string name) { checks++; if (!yes) throw new Exception(name); }
            SceneManager.source = new FixtureSource();
            SceneManager.SetBuildScenes(new[] { "Assets/Title3.unity", "Assets/UI_OujiStar.unity", "Assets/Next.unity" });
            var old = SceneManager.GetActiveScene();
            var oldRoot = new U.GameObject("old root");
            var load = SceneManager.LoadSceneAsync("title3", LoadSceneMode.Additive);
            var cached = SceneManager.GetSceneByName("Title3");
            Check(cached.IsValid() && !cached.isLoaded && !load.isDone, "Queued load reserves a valid unloaded scene");
            Check(SceneManager.GetActiveScene() == old && oldRoot != null, "Queue does not change active scene or destroy roots");
            Check(SceneManager.GetSceneByName("assets/title3") == cached && SceneManager.GetSceneByPath("ASSETS/TITLE3.UNITY") == cached, "Case insensitive names and extensionless paths");
            load.allowSceneActivation = false;
            SceneManager.ProcessPending();
            Check(!cached.isLoaded && cached.rootCount == 0 && !load.isDone, "Activation gate preserves pending handle");
            Scene loadedEvent = default; SceneManager.sceneLoaded += (scene, mode) => loadedEvent = scene;
            bool completedLoaded = false; load.completed += _ => completedLoaded = cached.isLoaded;
            load.allowSceneActivation = true; SceneManager.ProcessPending();
            Check(cached.isLoaded && cached.rootCount == 1 && load.isDone && completedLoaded && loadedEvent == cached, "Cached handle and completion/event identity survive activation");
            var second = SceneManager.LoadSceneAsync("UI_OujiStar", LoadSceneMode.Additive);
            second.allowSceneActivation = false;
            var secondScene = SceneManager.GetSceneByName("UI_OujiStar");
            var single = SceneManager.LoadSceneAsync("assets/next", LoadSceneMode.Single);
            var next = SceneManager.GetSceneByName("Next");
            SceneManager.ProcessPending();
            Check(single.isDone && next.isLoaded && SceneManager.GetActiveScene() == next && oldRoot == null && !cached.IsValid(), "Single activation unloads previous loaded scenes");
            Check(secondScene.IsValid() && !secondScene.isLoaded && !second.isDone, "Single activation preserves other queued reservations");
            second.allowSceneActivation = true; SceneManager.ProcessPending();
            Check(secondScene.isLoaded && loadedEvent == secondScene, "Queued additive still activates its original handle");
            var duplicateOp = SceneManager.LoadSceneAsync("UI_OujiStar", LoadSceneMode.Additive); SceneManager.ProcessPending();
            Check(duplicateOp.isDone && SceneManager.GetSceneByName("ui_oujistar") == secondScene, "Duplicate additive name lookup returns first scene");
            var unload = SceneManager.UnloadSceneAsync("UI_OUJISTAR"); SceneManager.ProcessPending();
            Check(unload.isDone && !secondScene.IsValid() && SceneManager.GetSceneByName("ui_oujistar").isLoaded, "Case insensitive unload removes only first matching scene");
            Check(SceneManager.GetSceneByName("missing").IsValid() == false, "Unknown names remain invalid");
            LazySceneRoots(Check);
            GD.Print($"SceneLoadingContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    static void LazySceneRoots(Action<bool,string> check)
    {
        // The interposed scene asset flushes pending component references. A
        // bone reference builds the second root before its turn in file order.
        // This is authored data: no retail scene is needed for the regression.
        using var document=JsonDocument.Parse("""
{"name":"lazy roots","externals":[],"objects":[
 {"id":"1","c":1,"t":"GameObject","d":{"m_Name":"first","m_Layer":0,"m_IsActive":true,"m_Component":[{"component":{"m_FileID":0,"m_PathID":2}},{"component":{"m_FileID":0,"m_PathID":3}}]}},
 {"id":"2","c":4,"t":"Transform","d":{"m_GameObject":{"m_FileID":0,"m_PathID":1},"m_Father":{"m_FileID":0,"m_PathID":0},"m_Children":[],"m_LocalPosition":{"x":0,"y":0,"z":0},"m_LocalRotation":{"x":0,"y":0,"z":0,"w":1},"m_LocalScale":{"x":1,"y":1,"z":1}}},
 {"id":"3","c":137,"t":"SkinnedMeshRenderer","d":{"m_GameObject":{"m_FileID":0,"m_PathID":1},"m_Bones":[{"m_FileID":0,"m_PathID":5}],"m_RootBone":{"m_FileID":0,"m_PathID":5}}},
 {"id":"4","c":104,"t":"RenderSettings","d":{"m_Fog":false,"m_FogMode":1,"m_FogColor":{"r":0,"g":0,"b":0,"a":1},"m_AmbientSkyColor":{"r":1,"g":1,"b":1,"a":1},"m_AmbientProbe":{"sh[ 0]":0.5,"sh[ 3]":0.125,"sh[ 6]":0.25,"sh[17]":0.125},"m_GeneratedSkyboxReflection":{"m_FileID":0,"m_PathID":7}}},
 {"id":"5","c":4,"t":"Transform","d":{"m_GameObject":{"m_FileID":0,"m_PathID":6},"m_Father":{"m_FileID":0,"m_PathID":0},"m_Children":[],"m_LocalPosition":{"x":0,"y":0,"z":0},"m_LocalRotation":{"x":0,"y":0,"z":0,"w":1},"m_LocalScale":{"x":1,"y":1,"z":1}}},
 {"id":"6","c":1,"t":"GameObject","d":{"m_Name":"later","m_Layer":0,"m_IsActive":true,"m_Component":[{"component":{"m_FileID":0,"m_PathID":5}}]}},
 {"id":"7","c":89,"t":"Cubemap","d":{"m_Name":"cube","m_Width":1,"m_Height":1}}
]}
""");
        var file=new SerializedFileData("lazy roots","",document);
        var previous=SceneManager.GetActiveScene();
        var previousLighting=U.RenderSettings.SceneState.Capture();
        previous.data.renderSettings=previousLighting;
        var scene=SceneManager.CreateScene("lazy roots");
        new UnityLoader(null).BuildScene(file,scene);
        var roots=scene.GetRootGameObjects();
        check(roots.Length==2 && roots.Select(r=>r.name).Distinct().Count()==2,"Asset-driven field fill retains both roots without duplication");
        var first=roots.Single(r=>r.name=="first");var later=roots.Single(r=>r.name=="later");
        check(first.scene==scene && later.scene==scene,"Lazily built root attaches to source scene");
        var renderer=first.GetComponent<U.SkinnedMeshRenderer>();
        check(renderer.rootBone==later.transform && renderer.bones.Single()==later.transform,"Cross-root bone references keep their original identities");
        check(U.RenderSettings.ambientProbe==previousLighting.ambientProbe && U.RenderSettings.reflectionCube==previousLighting.reflectionCube,
            "Building an additive scene leaves the current ambient and reflection in place");
        SceneManager.SetActiveScene(scene);
        var probe=U.RenderSettings.ambientProbe;
        check(probe.Ar==new Vector4(.125f,0,0,.25f) && probe.Br==new Vector4(0,0,.75f,0) && probe.C==new Vector3(0,.125f,0)
            && U.RenderSettings.reflectionCube?.name=="cube","Activation publishes the packed ambient probe and reflection together");
        SceneManager.SetActiveScene(previous);
        check(U.RenderSettings.ambientProbe==previousLighting.ambientProbe && U.RenderSettings.reflectionCube==previousLighting.reflectionCube,
            "Reactivating the previous scene restores its lighting");
        SceneManager.UnloadSceneAsync(scene);SceneManager.ProcessPending();
    }
}
