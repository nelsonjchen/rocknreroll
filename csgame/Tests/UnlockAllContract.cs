#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// --unlock-through ALL: the finished save it makes, written to a slot and read back, holds all that the game's screens
/// ask of one, and each record names things that REROLL's texts have. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/unlock_all_contract.tscn -- --start-mission planet
/// --table also prints the mission table's sizes and times.
public partial class UnlockAllContract : Node
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    static bool Written(string id)
    {
        try { return !string.IsNullOrWhiteSpace(Work.localKingText.GetLocaliseText(id, (int)LANGUAGE.ENGLISH)); }
        catch (System.Collections.Generic.KeyNotFoundException) { return false; }
    }

    void Every(string label, int[] missions, Func<SI_MISSION, bool> right)
    {
        var wrong = missions.Where(id => !right(Work.siMission[id])).ToArray();
        Check(wrong.Length == 0, label + (wrong.Length == 0 ? "" : $": not MIS_{string.Join(", ", wrong)}"));
    }

    static bool Known(string table, int thing) => ((IDictionary)typeof(SelectManager).GetField(table, Any).GetValue(null)).Contains(thing);

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!SceneManager.GetSceneByName("UI_MainMenu").isLoaded || Work.isInitGameState)
            {
                if (clock.Elapsed.TotalSeconds > 90) throw new Exception("never: the planet");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            if (OS.GetCmdlineUserArgs().Contains("--table")) Table();
            Finished();
            if (failures == 0) GD.Print($"unlock-all-contract: PASS {checks}");
            else { GD.PrintErr($"unlock-all-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("unlock-all-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    static void Table()
    {
        foreach (var mission in U.Resources.Load<Entity_mission>("mission").list)
            GD.Print($"    {mission.MISSION_ID}: clear {mission.CLEAR_DIAMETER} most {mission.MAX_DIAMETER} time {mission.GAME_TIME} type {mission.CLEAR_TYPE} item {mission.ITEM} comet {mission.METEOR} rating {string.Join("/", mission.RATING_DIAMETER ?? Array.Empty<float>())}");
        foreach (string kind in new[] { "OT_STR_", "OT_CTG_" })
            GD.Print($"    {kind}: {string.Join(" ", Enumerable.Range(0, 200).Where(n => Written($"{kind}{n:000}")))}");
    }

    void Finished()
    {
        object[] made = { new SaveManager2.SaveData() };
        var data = (SaveManager2.SaveData)made[0];
        data.Init();
        made[0] = data;
        typeof(DebugProgress).GetMethod("UnlockAll", Any).Invoke(null, made);
        SaveManager2.SetSaveData(ref data, Work); // the start of one, for the parts that UnlockAll leaves alone
        data = (SaveManager2.SaveData)made[0];
        SaveManager2.SetSaveData(ref data, Work);
        SaveManager2.Save(Work, SaveManager2.Slot.TWO);
        data = new SaveManager2.SaveData();
        data.Init();
        Check(SaveManager2.FileSizeCheck(SaveManager2.Slot.TWO) && SaveManager2.Load(ref data, SaveManager2.Slot.TWO), "the save is written and read back");
        SaveManager2.SetSaveData(ref data, Work);

        int[] stars = Enumerable.Range(1, 10).ToArray(), counted = { 11, 12, 14, 15, 16, 18 }, eternal = { 22, 23, 24 };
        int[] all = stars.Concat(counted).Concat(new[] { 17, 19, 21 }).Concat(eternal).ToArray();
        Check(GlobalManager.IsAllClear(Work) && Work.siGame.u8SwAllClear == 1, "the game takes everything for cleared, and knows that it said so");
        Every("every mission is cleared, with a size, things and the best rating", all, m => m.u16ClearCount >= 1 && m.u32ClearSize > 0 && m.u32ClearCatchCount > 0
            && m.u8Rating == (int)(m == Work.siMission[17] || m == Work.siMission[19] ? GI_CLEVEL.GI_CLEVEL_E : GI_CLEVEL.GI_CLEVEL_D));
        Every("and a time, but for the Eternal levels", all.Except(eternal).ToArray(), m => m.u32ClearTime > 0);
        Check(new[] { GAMEINFO_MIS.GAMEINFO_MIS_03, GAMEINFO_MIS.GAMEINFO_MIS_08, GAMEINFO_MIS.GAMEINFO_MIS_10 }.All(m => GlobalManager.IsEternal(Work, m)), "the three Eternal levels are open");
        Every("each star has a name", stars.Concat(eternal).ToArray(), m => Written($"OT_STR_{m.u32CatchRanking[0]:000}"));
        Every("each star names its three first kinds of things", stars.Concat(eternal).ToArray(), m => m.u8CatchRankCategory.Distinct().Count() == 3 && m.u8CatchRankCategory.All(kind => Written($"OT_CTG_{kind:000}")));
        Every("each star has a comet with a name and a time", stars, m => m.u8FallenStarCount == 1 && m.u32FallenStarTime > 0 && m.u32FallenStarTime <= m.u32ClearTime && Written($"OT_STR_{m.u8FallenStarName:000}"));
        Every("each constellation of counted things has some", counted, m => m.u16CatchCount_B > 0);
        Check(Known("bearDatas", Work.siMission[17].u8Name_A) && Known("cowDatas", Work.siMission[19].u8Name_A), "Ursa Major has a bear, and Taurus a cow");
        Check(Work.siGame.u8SwItem.All(on => on == 1) && Work.siGame.u8SwMonoCatch.All(on => on == 1) && Work.siGame.oujiArray.All(on => on == 1), "all presents, the whole Collection and all cousins are there");
        Check(Work.siGame.u16StarDustCount == GlobalManager.MAX_STAR_DUST, "the most star dust");
        Check(Work.u32KataMaxSize >= Work.siMission.Max(m => m.u32ClearSize), $"the largest katamari ({Work.u32KataMaxSize} mm) is no smaller than any star's");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class UnlockAllContract : Godot.Node { }
#endif
