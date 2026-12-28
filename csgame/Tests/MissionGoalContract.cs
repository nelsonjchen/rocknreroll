using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: the bear and cow missions (17, 19) played again at once (Host/MissionGoal). REROLL's own
/// LoadMissionData and type-A check run on a stand-in mission table; the catch is AttachableProp's three lines.
public partial class MissionGoalContract : Node
{
    // Missions 1 to 24, REROLL's CLEAR_DIAMETER (cm) and CLEAR_TYPE.
    static readonly string[] Goals = "10 20 100 50 150 300 600 1200 3000 30000 80 100 30 1000 1000 1000 1000 3000 3000 200 1000 150 2500 50000".Split(' ');
    const string Types = "NNNNNNNNNNBBCBBBABADEXXX";
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

    int checks;
    GlobalWork work;
    GameManager game;

    void Check(bool passed, string what)
    {
        checks++;
        if (!passed) throw new InvalidOperationException(what);
    }

    static float Goal(int mission) => float.Parse(Goals[mission - 1], System.Globalization.CultureInfo.InvariantCulture);

    static Entity_mission Table()
    {
        var table = U.ScriptableObject.CreateInstance<Entity_mission>();
        table.list = Enumerable.Range(0, 25).Select(id => new Entity_mission.Param
        {
            MISSION_ID = id.ToString(), STAGE_ID = "3", AREA_ID = "A", AREA_NUM = "1", START_STAGE = "0", START_DIAMETER = "111.1", MAX_DIAMETER = "6000",
            CLEAR_DIAMETER = id == 0 ? "0" : Goals[id - 1], CLEAR_TYPE = id == 0 ? "" : Types[id - 1].ToString(), CLEAR_CHECK = "0", ITEM = "0", METEOR = "0", GAME_TIME = "10",
        }).ToList();
        typeof(Entity_mission).GetMethod("OnEnable", Inside).Invoke(table, null); // it indexes the list
        return table;
    }

    /// The planet, the Select scene and GameManager.Start each load the mission's data; between them its scenes load.
    void Start(int mission)
    {
        work.playMission = (GAMEINFO_MIS)mission;
        work.LoadMissionData();
        work.LoadMissionData();
        // There is no scene to load here: only the call itself matters.
        try { KatamariReroll.Data.DumpSceneSource.LoadMissionScene(new List<string> { "st3" }, 0); }
        catch (NullReferenceException) { }
        work.LoadMissionData();
        work.isGetClearMono = false; // GlobalManager.LoadSinglePlayerGame
        work.katamariDiameter[0] = 111.1f;
        work.s32RemainTime = 18000;
    }

    void Catch(float size)
    {
        work.katamariDiameter[0] = size;
        work.f32ClearDiameter = work.katamariDiameter[0];
        work.isGetClearMono = true;
    }

    GAMEINFO_CLEAR Result() => (GAMEINFO_CLEAR)typeof(GameManager).GetMethod("sCheck1P_A", Inside).Invoke(game, null);

    GAMEINFO_CLEAR TimeUp(float size)
    {
        work.katamariDiameter[0] = size; work.s32RemainTime = 0;
        return Result();
    }

    void Replays(bool restored, string mode)
    {
        foreach (int mission in new[] { 17, 19 })
        {
            string name = $"{mode}, mission {mission}";
            Start(1); Start(mission);
            Check(work.f32ClearDiameter == Goal(mission), $"{name}: first start has goal {work.f32ClearDiameter}");
            Check(TimeUp(300) == GAMEINFO_CLEAR.GAMEINFO_CLEAR_FAILURE, $"{name}: time up without the animal is a win at once");
            Start(mission);
            Check(Result() == GAMEINFO_CLEAR.GAMEINFO_CLEAR_PLAY, $"{name}: it ends before anything is caught");
            Catch(180);
            Check(Result() == GAMEINFO_CLEAR.GAMEINFO_CLEAR_SUCCESS && work.f32ClearDiameter == 180, $"{name}: a catch does not win with its own size");
            // Again at once: from the planet, or by Retry, which goes through the same scenes.
            Start(mission);
            Check(work.f32ClearDiameter == (restored ? Goal(mission) : 180), $"{name}: replayed with goal {work.f32ClearDiameter}");
            Check(TimeUp(300) == (restored ? GAMEINFO_CLEAR.GAMEINFO_CLEAR_FAILURE : GAMEINFO_CLEAR.GAMEINFO_CLEAR_SUCCESS), $"{name}: time up without the animal on a replay");
            Start(mission); Catch(200);
            Check(Result() == GAMEINFO_CLEAR.GAMEINFO_CLEAR_SUCCESS, $"{name}: a catch on a replay does not win");
            // The largest one first, then the smallest within the same zoom: the first counts, with its size.
            var (large, small) = mission == 17 ? (472, 1242) : (490, 856);
            Start(mission); work.playMission = (GAMEINFO_MIS)mission; work.dicCollectedProps = new List<Dictionary<int, int>> { new() };
            work.monoIDs = new List<int> { small, large };
            foreach (int animal in new[] { large, small })
            {
                work.dicCollectedProps[0][animal] = 1;
                if (MissionGoal.FirstCatch(work, animal)) Catch(animal == large ? 200 : 300);
            }
            int counted = mission == 17 ? SelectManager.GetBearMonoIndex(work) : SelectManager.GetCowMonoIndex(work);
            string word = mission == 17 ? SelectManager.GetBearData(work).monoID : SelectManager.GetCowData(work).monoID, first = mission == 17 ? SelectManager.GetBearData(large).monoID : SelectManager.GetCowData(large).monoID;
            Check(counted == (restored ? large : small) && word == first == restored && work.f32ClearDiameter == (restored ? 200 : 300), $"{name}: of {large} and then {small}, {counted} ({word}) counts, at {work.f32ClearDiameter}");
            // Lost again before the level ended: the other one is what is left. AttachableProp keeps the number, with a count of 0.
            work.dicCollectedProps[0][large] = 0;
            Check((mission == 17 ? SelectManager.GetBearMonoIndex(work) : SelectManager.GetCowMonoIndex(work)) == small, $"{name}: the first one lost, the other does not count");
            // The small one caught and lost, then the large one: REROLL still names the small one.
            Start(mission); work.dicCollectedProps[0].Clear();
            work.dicCollectedProps[0][small] = 1; if (MissionGoal.FirstCatch(work, small)) Catch(200);
            work.dicCollectedProps[0][small] = 0;
            work.dicCollectedProps[0][large] = 1; if (MissionGoal.FirstCatch(work, large)) Catch(300);
            counted = mission == 17 ? SelectManager.GetBearMonoIndex(work) : SelectManager.GetCowMonoIndex(work);
            Check(counted == (restored ? large : small) && work.f32ClearDiameter == 300, $"{name}: {small} lost and then {large}: {counted} counts, at {work.f32ClearDiameter}");
            // Ten or thirty metres without an animal is REROLL's own second way to win.
            Start(mission);
            Check(TimeUp(Goal(mission)) == GAMEINFO_CLEAR.GAMEINFO_CLEAR_SUCCESS, $"{name}: the table's size does not win");
        }
    }

    public override void _Ready()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-mission-goal-" + Guid.NewGuid().ToString("N"));
        string us = System.Environment.GetEnvironmentVariable("KATAMARI_US_MODE"), faithful = System.Environment.GetEnvironmentVariable("KATAMARI_FAITHFUL_MODE");
        try
        {
            System.IO.Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", null);
            var holder = new U.GameObject("GlobalWork holder"); holder.SetActive(false); // it has no game to start in
            work = holder.AddComponent<GlobalWork>();
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
            work.assetPatchMono = new U.AssetBundle(); work.stageData = U.ScriptableObject.CreateInstance<Entity_stage>();
            work.aoignoreData = U.ScriptableObject.CreateInstance<Entity_aoignore>(); work.missionData = Table();
            work.objMessage = new U.GameObject("GameMessage"); work.monoCtrlIndex = Array.Empty<AttachableProp>();
            work.siMission = Enumerable.Range(0, 44).Select(_ => new SI_MISSION()).ToArray();
            game = holder.AddComponent<GameManager>();
            typeof(GameManager).GetField("gWork", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(game, work);

            Replays(true, "Chef's choice");
            for (int mission = 1; mission <= 24; mission++)
            {
                Start(mission); Check(work.f32ClearDiameter == Goal(mission), $"mission {mission} starts with goal {work.f32ClearDiameter}");
                if (mission is 17 or 19) continue;
                work.f32ClearDiameter = 77; Start(mission);
                Check(work.f32ClearDiameter == 77, $"mission {mission}'s goal is written, though REROLL never changes it");
            }
            GameSettings.TrySet("preset", "original"); Replays(false, "Original REROLL");
            GameSettings.TrySet("preset", "chef"); Replays(true, "back in Chef's choice");
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", "1"); Replays(false, "US mode");
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null);
            System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", "1"); Replays(false, "PS2-faithful mode");
            GD.Print($"MissionGoalContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", us); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", faithful);
            System.IO.Directory.Delete(folder, true);
        }
    }
}
