using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Godot;
using KatamariReroll.Data;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The King's talk prepares the scenes the mission load asks for: the stage,
/// its props, the pause menu, GameMain and the HUD. Authored fixture scenes:
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/mission_preparation_contract.tscn
/// - One player gets the first prop scene, or the combined one.
/// - The load uses the prepared stage; leaving the talk retires the rest.
/// - A load that comes early, or with no talk before it (Retry, VS), builds the
///   scenes over many frames, in the mission's order, and reads the next scene's
///   files meanwhile. Retry's early read outlives the mission it leaves.
public partial class MissionPreparationContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    const string Record = """
 {"id":"1","c":1,"t":"GameObject","d":{"m_Name":"NAME root","m_Layer":0,"m_IsActive":true,"m_Component":[{"component":{"m_FileID":0,"m_PathID":2}}]}},
 {"id":"2","c":4,"t":"Transform","d":{"m_GameObject":{"m_FileID":0,"m_PathID":1},"m_Father":{"m_FileID":0,"m_PathID":0},"m_Children":[],"m_LocalPosition":{"x":0,"y":0,"z":0},"m_LocalRotation":{"x":0,"y":0,"z":0,"w":1},"m_LocalScale":{"x":1,"y":1,"z":1}}}
""";

    // Enough objects that no machine builds them in one frame's share.
    const int CrowdSize = 40000;
    static string Crowd()
    {
        var text = new StringBuilder(Record);
        for (int i = 0; i < CrowdSize; i++)
            text.Append("""
,{"id":"OBJECT","c":1,"t":"GameObject","d":{"m_Name":"extra","m_Layer":0,"m_IsActive":true,"m_Component":[{"component":{"m_FileID":0,"m_PathID":TRANSFORM}}]}},
 {"id":"TRANSFORM","c":4,"t":"Transform","d":{"m_GameObject":{"m_FileID":0,"m_PathID":OBJECT},"m_Father":{"m_FileID":0,"m_PathID":0},"m_Children":[],"m_LocalPosition":{"x":0,"y":0,"z":0},"m_LocalRotation":{"x":0,"y":0,"z":0,"w":1},"m_LocalScale":{"x":1,"y":1,"z":1}}}
""".Replace("OBJECT", $"{i * 2 + 11}").Replace("TRANSFORM", $"{i * 2 + 12}"));
        return text.ToString();
    }

    static readonly string[] Bundled = { "st3", "m_a", "m_b", "m_all", "UI_Pause", "GameMain", "UI_HUD", "UI_HUD_VS" };

    public override void _Ready()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-mission-preparation-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sources = new List<string>();
            using (var compressor = new ZstdSharp.Compressor())
            {
                void Write(string group, string file, string name)
                {
                    Directory.CreateDirectory(Path.Combine(scratch, group));
                    File.WriteAllBytes(Path.Combine(scratch, group, file + ".json.zst"), compressor.Wrap(Encoding.UTF8.GetBytes(
                        "{\"name\":\"" + file + "\",\"externals\":[],\"objects\":[" + (name == "m_a" ? Crowd() : Record).Replace("NAME", name) + "]}")).ToArray());
                    sources.Add($"\"{group}\":{{\"group\":\"{group}\",\"files\":[\"{file}\"]}}");
                }
                Write("g0", "level0", "Select");
                Write("g1", "level1", "UI_MainMenu");
                foreach (var name in Bundled) Write("bundle__" + name.ToLowerInvariant(), "BuildPlayer-" + name, name);
            }
            File.WriteAllText(Path.Combine(scratch, "index.json"), "{\"sources\":{" + string.Join(",", sources) + "}}");
            var store = new DumpStore(scratch);
            var source = new DumpSceneSource(store, new UnityLoader(store));
            SceneManager.source = source;
            SceneManager.SetBuildScenes(new[] { "Assets/Select.unity", "Assets/UI_MainMenu.unity" });

            var holder = new U.GameObject("GlobalWork holder");
            U.Object.DontDestroyOnLoad(holder);
            holder.SetActive(false);
            var work = holder.AddComponent<GlobalWork>();
            work.stageID = "3";
            work.mission = new Entity_mission.Param { COMBINE_NAME = "" };
            work.missionPropSceneName = new[] { "", "m_a", "m_b", "", "" };

            Expect(source, work, "One player: the first prop scene", "st3", "m_a", "UI_Pause", "GameMain", "UI_HUD");
            work.mission.COMBINE_NAME = "m_all";
            Expect(source, work, "A combined prop scene", "st3", "m_all", "UI_Pause", "GameMain", "UI_HUD");

            work.mission.COMBINE_NAME = "";
            string[] scenes = { "st3", "m_a", "UI_Pause", "GameMain", "UI_HUD" };
            Load("Select", LoadSceneMode.Single);
            DumpSceneSource.PrepareMission(SceneManager.GetSceneByName("Select"), work);
            Check(source.Preparing.SequenceEqual(scenes.Select(n => "BuildPlayer-" + n)), "Prepared in the mission's order, also after others were retired");
            LoadMission(source, "A talk cut short", scenes);
            Load("Select", LoadSceneMode.Single);
            LoadMission(source, "No talk", scenes);
            string[] versus = { "st3", "m_a", "m_b", "UI_Pause", "GameMain", "UI_HUD_VS" };
            Load("Select", LoadSceneMode.Single);
            LoadMission(source, "VS, every prop scene", versus);

            DumpSceneSource.PrepareRetry(holder.scene, work);
            Load("Select", LoadSceneMode.Single);
            Pump(() => scenes.All(n => source.HasRead("BuildPlayer-" + n)));
            Check(scenes.All(n => source.HasRead("BuildPlayer-" + n)), "Retry reads the files while the old mission closes");
            LoadMission(source, "Retry", scenes);

            work.u8GameInfoMode = DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS;
            DumpSceneSource.PrepareRetry(holder.scene, work);
            string[] shared = { "st3", "UI_Pause", "GameMain", "UI_HUD_VS" };
            Check(Bundled.Where(n => source.IsPreparing("BuildPlayer-" + n)).ToHashSet().SetEquals(shared), "Another VS round reads what every VS mission has");
            Load("Select", LoadSceneMode.Single);
            Pump(() => shared.All(n => source.HasRead("BuildPlayer-" + n)));
            Check(shared.All(n => source.HasRead("BuildPlayer-" + n)), "Another VS round reads the files while the old one closes");
            LoadMission(source, "Another VS round", versus);

            MissionBytes(holder.scene, work);

            double Budget(double seconds) { for (int i = 0; i < 100; i++) source.MeasureFrame(seconds); return source.LoadBudgetMs; }
            Check(Math.Abs(Budget(1 / 60.0) - 12) < 0.1, "A load works 12 ms of a 60 fps frame");
            Check(Math.Abs(Budget(1 / 30.0) - 24) < 0.1, "and 24 ms of a 30 fps one");
            Check(Budget(1) < 30, "and never more than 30");
            Budget(1 / 60.0); source.MeasureFrame(1.5);
            Check(source.LoadBudgetMs < 14, "One long frame barely changes it");

            GD.Print($"MissionPreparationContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally { try { Directory.Delete(scratch, true); } catch { } }
    }

    /// Only the mission that loads has its simulation data in memory.
    void MissionBytes(Scene talk, GlobalWork work)
    {
        int[] reads = new int[4];
        work.monoData = new byte[39][];
        for (int i = 1; i < reads.Length; i++)
        {
            int mission = i;
            Host.MissionData.Found(mission, new U.TextAsset("m", () => { Interlocked.Increment(ref reads[mission]); return new[] { (byte)mission }; }));
        }
        void Loads(int mission, int times, string label)
        {
            work.playMission = (DefineEnum.GAMEINFO_MIS)mission;
            Host.MissionData.Load(work);
            Check(work.monoData.Count(d => d != null) == 1 && work.monoData[mission][0] == mission && reads[mission] == times, label);
        }
        Loads(1, 1, "A mission's data is read when it loads");
        Loads(1, 1, "Retry keeps it");
        work.playMission = (DefineEnum.GAMEINFO_MIS)2;
        DumpSceneSource.PrepareMission(talk, work);
        Pump(() => Volatile.Read(ref reads[2]) == 1);
        Check(reads[2] == 1 && work.monoData[2] == null, "The King's talk reads the next mission's ahead");
        Loads(2, 1, "which its load takes, and lets the last one go");
        work.playMission = (DefineEnum.GAMEINFO_MIS)1;
        DumpSceneSource.PrepareMission(talk, work);
        Pump(() => Volatile.Read(ref reads[1]) == 2);
        Loads(3, 1, "A mission changed after the talk gets its own");
        Loads(1, 3, "and the one read ahead for nothing is not kept");

        // REROLL's drive is away while a mission loads, also for the read ahead, and comes back.
        int asked = 0;
        bool away = true;
        Host.MissionData.Found(4, new U.TextAsset("m", () => { Interlocked.Increment(ref asked); return Volatile.Read(ref away) ? throw new IOException("away") : new byte[] { 4 }; }));
        work.playMission = (DefineEnum.GAMEINFO_MIS)4;
        DumpSceneSource.PrepareMission(talk, work);
        Pump(() => Volatile.Read(ref asked) == 1);
        Exception threw = null;
        void Waits(double seconds)
        {
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); threw == null && clock.Elapsed.TotalSeconds < seconds && work.monoData[4] == null; Thread.Sleep(5))
                try { Host.MissionData.Load(work); } catch (Exception e) { threw = e; }
        }
        Waits(1.5);
        Check(threw == null && work.monoData[4] == null, $"A mission whose data can't be read waits ({threw?.Message ?? "no exception"})");
        Check(asked <= 4, $"and doesn't ask for it in every frame ({asked} reads)");
        Volatile.Write(ref away, false);
        Waits(3);
        Check(work.monoData[4]?.Length == 1 && work.monoData.Count(d => d != null) == 1, "It goes on once REROLL's drive is back");
    }

    void Expect(DumpSceneSource source, GlobalWork work, string label, params string[] expected)
    {
        Load("Select", LoadSceneMode.Single);
        DumpSceneSource.PrepareMission(SceneManager.GetSceneByName("Select"), work);
        Check(Bundled.Where(n => source.IsPreparing("BuildPlayer-" + n)).ToHashSet().SetEquals(expected), label);
        for (int frame = 0; frame < 100; frame++) { SceneManager.ProcessPending(); Thread.Sleep(2); }
        source.RegisterBundleScene("st3", "BuildPlayer-st3");
        Load("st3", LoadSceneMode.Additive);
        Check(!source.IsPreparing("BuildPlayer-st3") &&
            SceneManager.GetSceneByName("st3").GetRootGameObjects().Select(r => r.name).SequenceEqual(new[] { "st3 root" }), "The load uses the prepared stage");
        Load("UI_MainMenu", LoadSceneMode.Single);
        Pump(() => !Bundled.Any(n => source.IsPreparing("BuildPlayer-" + n)));
        Check(!Bundled.Any(n => source.IsPreparing("BuildPlayer-" + n)), "Leaving the talk retires the rest");
    }

    // GlobalManager.LoadSinglePlayerGame's loop.
    void LoadMission(DumpSceneSource source, string label, string[] names)
    {
        var list = names.ToList();
        bool readAhead = false; int crowdFrames = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var op = DumpSceneSource.LoadMissionScene(list, i);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!op.isDone && DateTime.UtcNow < deadline)
            {
                SceneManager.ProcessPending();
                Thread.Sleep(2);
                if (list[i] != "m_a" || op.isDone) continue;
                readAhead |= source.HasRead("BuildPlayer-" + list[i + 1]);
                if (source.IsBuilding("BuildPlayer-m_a")) crowdFrames++;
            }
            Check(op.isDone && SceneManager.GetSceneByName(list[i]).isLoaded, $"{label}: {list[i]} loads");
        }
        Check(SceneManager.GetSceneByName("m_a").GetRootGameObjects().Length == CrowdSize + 1, $"{label}: every object is there");
        Check(crowdFrames >= 2, $"{label}: the big scene is built over several frames ({crowdFrames})");
        Check(readAhead, $"{label}: the next scene is read meanwhile");
        Check(!source.Preparing.Any(), $"{label}: nothing is left over");
    }

    void Load(string name, LoadSceneMode mode)
    {
        var op = SceneManager.LoadSceneAsync(name, mode);
        Pump(() => op.isDone);
        Check(op.isDone && SceneManager.GetSceneByName(name).isLoaded, name + " finishes loading");
    }

    static void Pump(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            SceneManager.ProcessPending();
            Thread.Sleep(2);
        }
    }
}
