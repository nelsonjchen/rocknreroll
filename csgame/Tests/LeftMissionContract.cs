using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using KatamariReroll.Host;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// What REROLL's own arrays keep of a mission once the Home Planet is built, and when a load is collected. Headless.
public partial class LeftMissionContract : Node
{
    public override void _Ready()
    {
        int failures = 0;
        void Check(bool passed, string what)
        {
            if (passed) return;
            failures++;
            GD.PrintErr($"[left-mission] {what}");
        }

        // Only its arrays: REROLL's own start needs the game's data.
        var work = (GlobalWork)RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, work);
        var kept = Prop("kept");
        var mesh = Leave(work, kept);

        ManagedGc.CollectRetired(() => { });
        Check(!ReferenceEquals(work.listProp[0], null), "the props were forgotten before the Home Planet was built");
        ManagedGc.HomePlanetBuilt();
        ManagedGc.CollectRetired(() => { });
        Collect();
        Check(!mesh.IsAlive, "a destroyed prop's mesh outlived its mission");
        Check(ReferenceEquals(work.listProp[1], kept) && ReferenceEquals(work.monoCtrlIndex[1], kept), "a prop that is still there was forgotten");
        Check(work.dicPropMaterial is { Count: 0 }, "the mission's prop materials are still held");

        int let = 0;
        ManagedGc.CollectLoad(() => let++);
        Check(let == 0, "a load was collected before any mission was built");
        ManagedGc.MissionBuilt();
        ManagedGc.CollectLoad(() => let++);
        ManagedGc.CollectLoad(() => let++);
        Check(let == (ManagedGc.Mono ? 0 : 1), $"a mission's load was collected {let} times, not once");

        // The game asks for "UI_HUD" or "UI_HUD_VS" as a mission's last scene. The scene has the name of its file.
        SceneManager.SetBuildScenes(new[] { "Assets/Scenes/UI/UI_HUD.unity", "Assets/Scenes/UI/UI_HUD_vs.unity", "Assets/Scenes/UI/UI_Moon.unity" });
        foreach (var (asked, name, collects) in new[] { ("UI_HUD", "UI_HUD", 1), ("UI_HUD_VS", "UI_HUD_vs", 1), ("UI_Moon", "UI_Moon", 0) })
        {
            SceneManager.LoadScene(asked, LoadSceneMode.Additive);
            var scene = SceneManager.GetSceneByName(name);
            Check(scene.IsValid() && scene.name == name, $"{asked} is not the scene {name}");
            var source = (Data.DumpSceneSource)RuntimeHelpers.GetUninitializedObject(typeof(Data.DumpSceneSource));
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(Data.DumpSceneSource).GetField("builtScenes", inside).SetValue(source, new System.Collections.Generic.List<(string, Scene)>());
            typeof(Data.DumpSceneSource).GetField("builtFiles", inside).SetValue(source, new System.Collections.Generic.List<string>());
            typeof(Data.DumpSceneSource).GetMethod("Built", inside).Invoke(source, new object[] { "level", scene });
            int collected = 0;
            ManagedGc.CollectLoad(() => collected++);
            Check(collected == (ManagedGc.Mono ? 0 : collects), $"{asked}: its load was collected {collected} times, not {collects}");
        }

        const long gb = 1L << 30;
        Check(ManagedGc.Policy(8 * gb, 0, false) == (true, true) && ManagedGc.Policy(8 * gb, 1, false) == (true, true), "an 8 GB machine keeps the last mission's files or the holes");
        Check(ManagedGc.Policy(16 * gb, 0, false) == (false, false) && ManagedGc.Policy(24 * gb, 1, false) == (false, false) && ManagedGc.Policy(0, 0, false) == (false, false), "a machine with room drops the last mission's files");
        Check(ManagedGc.Policy(24 * gb, 2, false) == (true, false) && ManagedGc.Policy(24 * gb, 4, false) == (true, false), "a large machine short of memory keeps the files, or stops for the holes");
        Check(ManagedGc.Policy(6 * gb, 0, true) == (true, false) && ManagedGc.Policy(8 * gb, 1, true) == (true, false) && ManagedGc.Policy(16 * gb, 0, true) == (false, false), "a phone or headset stops for the holes, or a small one keeps the files");

        // Neither may ask Mono for a collection: there it is a full stop, in play or as the planet fades in.
        const long load = 100L << 20;
        int Collections(Action act)
        {
            Collect();
            int before = GC.CollectionCount(GC.MaxGeneration);
            act();
            GC.WaitForPendingFinalizers();
            return GC.CollectionCount(GC.MaxGeneration) - before;
        }
        bool device = ManagedGc.Mono;
        foreach (bool mono in new[] { false, true })
        {
            ManagedGc.Mono = mono;
            int afterLoad = Collections(() => ManagedGc.LoadSettled(load));
            Check((afterLoad == 0) == mono, $"mono {mono}: {afterLoad} collections once a load has settled");
            Check(Collections(() => ManagedGc.LoadSettled(1)) == 0, $"mono {mono}: a load that let go of nothing is collected");
            Leave(work, kept);
            ManagedGc.HomePlanetBuilt();
            int atPlanet = Collections(() => ManagedGc.CollectRetired(() => { }));
            Check((atPlanet == 0) == mono, $"mono {mono}: {atPlanet} collections as the planet fades in");
            Check(ReferenceEquals(work.listProp[0], null), $"mono {mono}: the mission's props were kept");
            ManagedGc.MissionBuilt();
            int forgot = 0, atMission = Collections(() => ManagedGc.CollectLoad(() => forgot++));
            Check((atMission == 0) == mono && forgot == (mono ? 0 : 1), $"mono {mono}: {atMission} collections before a mission shows");
        }
        ManagedGc.Mono = device;

        GD.Print($"[left-mission] {failures} failed");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Leave(GlobalWork work, AttachableProp kept)
    {
        var prop = Prop("left");
        var mesh = new U.Mesh();
        prop.monoMesh = new[] { mesh };
        work.listProp = new[] { prop, kept };
        work.monoCtrlIndex = new[] { prop, kept };
        work.dicPropMaterial = new() { ["left"] = new U.Material((U.Shader)null) };
        U.Object.DestroyImmediate(prop.gameObject);
        return new WeakReference(mesh);
    }

    static AttachableProp Prop(string name)
    {
        var owner = new U.GameObject(name);
        owner.SetActive(false); // it has no mission to start in
        return owner.AddComponent<AttachableProp>();
    }

    static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
