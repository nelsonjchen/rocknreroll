using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: which comet times REROLL's own gYm_GameClearUpdate saves, against the ones its result screen
/// shows (Host/CometRecord), and the star chart's card (MeteorMaker.StartMeteorParent) for a comet saved without a name.
public partial class CometRecordContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    int checks;
    GlobalWork work;
    GlobalManager manager;
    U.GameObject holder;

    void Check(bool passed, string what)
    {
        checks++;
        if (!passed) throw new InvalidOperationException(what);
    }

    static void Set(object target, string field, object value) => target.GetType().GetField(field, Any).SetValue(target, value);

    /// ResultController.Setup's test: is a comet shown for this time?
    static bool Shown(int record, int time) => record == 0 || record / 30 > time / 30;

    /// A result with a comet's time. The result screen names the comet only when it shows it; until then the name is what
    /// was left in otStrID_meteor: nothing after a start of the game. The comet is saved the same for a star and for stardust.
    void Clear(int record, int time, bool matches, string mode)
    {
        string what = $"{mode}, record {record}, time {time}";
        bool shown = Shown(record, time);
        var mission = work.siMission[1] = new SI_MISSION { u16ClearCount = 2, u32FallenStarTime = record, u8FallenStarName = record == 0 ? 0 : 5, u8FallenStarCount = record == 0 ? 0 : 1 };
        work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_01; work.u8SwFallenStar = 1; work.u32CurrentArriveTime = time;
        work.otStrID_meteor = shown ? 9 : 0;
        manager.gYm_GameClearUpdate(false);
        bool saved = matches ? shown : record == 0 || record > time;
        Check(mission.u8FallenStarCount == 1, $"{what}: no comet is counted");
        Check(mission.u32FallenStarTime == (saved ? time : record), $"{what}: the record is now {mission.u32FallenStarTime}");
        Check(mission.u8FallenStarName == (saved ? work.otStrID_meteor : 5), $"{what}: the comet's name is now {mission.u8FallenStarName}");
        if (matches) Check(mission.u8FallenStarName != 0, $"{what}: a comet without a name");
    }

    void Records(bool matches, string mode)
    {
        Clear(0, 3000, matches, mode);      // the first comet
        Clear(3029, 3000, matches, mode);   // faster by less than the clock shows
        Clear(3010, 3009, matches, mode);
        Clear(3000, 2999, matches, mode);   // one tick, but another second on the clock
        Clear(3000, 1500, matches, mode);
        Clear(3000, 3000, matches, mode);
        Clear(3000, 3100, matches, mode);
        work.u8SwFallenStar = 0; work.siMission[1] = new SI_MISSION(); work.u32CurrentArriveTime = 100;
        manager.gYm_GameClearUpdate(false);
        Check(work.siMission[1].u32FallenStarTime == 0, $"{mode}: a comet is saved without one");
    }

    /// The card up to its first frame: its texts are set then, and it starts to fade in.
    void Card(int name, LANGUAGE language, bool opens, string expected, string mode)
    {
        string what = $"{mode}, {language}, comet {name}";
        var parent = new U.GameObject("parent"); var window = new U.GameObject("window"); parent.AddComponent<U.CanvasGroup>(); window.transform.SetParent(parent.transform);
        U.UI.Text Text(string of) => new U.GameObject(of).AddComponent<U.UI.Text>();
        var maker = holder.AddComponent<MeteorMaker>();
        U.UI.Text title = Text("name"), time = Text("time"), mission = Text("mission");
        Set(maker, "_go_meteorParent", window); Set(maker, "_text_meteorName", title); Set(maker, "_text_time", time); Set(maker, "_text_missionName", mission);
        Set(maker, "_gWork", work); Set(maker, "_gManager", manager);
        work.language = language; work.siMission[1] = new SI_MISSION { u8FallenStarCount = 1, u8FallenStarName = name, u32FallenStarTime = 3000 };
        var card = (IEnumerator)typeof(MeteorMaker).GetMethod("StartMeteorParent", Any).Invoke(maker, new object[] { GAMEINFO_MIS.GAMEINFO_MIS_01 });
        bool opened = true;
        try { card.MoveNext(); } catch (KeyNotFoundException) { opened = false; }
        Check(opened == opens, $"{what}: the card {(opened ? "opens" : "never opens")}");
        if (!opened) return;
        Check(title.text == expected, $"{what}: its name is \"{title.text}\"");
        Check(time.text != "" && mission.text == "Star 1", $"{what}: time \"{time.text}\", mission \"{mission.text}\"");
    }

    void Cards(bool opensUnnamed, string mode)
    {
        Card(5, LANGUAGE.ENGLISH, true, "Comet", mode); Card(5, LANGUAGE.JAPANESE, true, "Comet!", mode);
        Card(0, LANGUAGE.ENGLISH, opensUnnamed, "", mode); Card(0, LANGUAGE.JAPANESE, opensUnnamed, "", mode);
    }

    static Entity_king_text Texts()
    {
        var texts = U.ScriptableObject.CreateInstance<Entity_king_text>();
        var index = new Dictionary<string, Entity_king_text.Param>();
        foreach (var (id, text) in new[] { ("OT_STR_005", "Comet"), ("UI_SYS_125", "!"), ("UI_SYS_265", "{0}:{1}"), ("UI_SYS_075", "{0}:{1}"), ("UI_SYS_076", "{0}:{1}"), ("UI_ERT_006", "Star 1") })
            index[id] = new Entity_king_text.Param { TEXT_ID = id, TEXT_DATA = Enumerable.Repeat(text, 6).ToList() };
        Set(texts, "indexlist", index);
        return texts;
    }

    public override void _Ready()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-comet-record-" + Guid.NewGuid().ToString("N"));
        string us = System.Environment.GetEnvironmentVariable("KATAMARI_US_MODE"), faithful = System.Environment.GetEnvironmentVariable("KATAMARI_FAITHFUL_MODE");
        try
        {
            System.IO.Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", null);
            holder = new U.GameObject("holder"); holder.SetActive(false); // it has no game to start in
            work = holder.AddComponent<GlobalWork>();
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Any).SetValue(null, work);
            work.siMission = Enumerable.Range(0, 44).Select(_ => new SI_MISSION()).ToArray();
            work.localKingText = Texts(); work.s8GetItemId = -1; work.otStrID = -1;
            work.siGame = new SI_GAME(); work.dicCollectedProps = new() { new(), new() }; work.monoName = U.ScriptableObject.CreateInstance<Entity_mononame>();
            manager = holder.AddComponent<GlobalManager>(); Set(manager, "gWork", work);

            // Every check is made before the first failure is reported, so a run tells what the base does wrong.
            var failures = new List<string>();
            void All(Action part) { try { part(); } catch (InvalidOperationException e) { failures.Add(e.Message); } }
            void Mode(bool fixes, string mode) { All(() => Records(fixes, mode)); All(() => Cards(fixes, mode)); }
            Mode(true, "Chef's choice");
            GameSettings.TrySet("preset", "original"); Mode(false, "Original REROLL");
            GameSettings.TrySet("preset", "chef"); Mode(true, "back in Chef's choice");
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", "1"); Mode(false, "US mode");
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", null);
            System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", "1"); Mode(false, "PS2-faithful mode");
            if (failures.Count > 0) throw new InvalidOperationException(string.Join(" | ", failures));
            GD.Print($"CometRecordContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", us); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", faithful);
            System.IO.Directory.Delete(folder, true);
        }
    }
}
