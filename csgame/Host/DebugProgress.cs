using System;
using System.Collections;
using System.Globalization;
using System.IO;
using Godot;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in original-format progress seed. Existing profiles are resumed, never reseeded.
/// `--unlock-through ALL` seeds a finished save instead (profile dev-all).
public static class DebugProgress
{
    // REROLL's Define.ON, as a literal so the names-only stub needn't carry Define's constants.
    const int DefineOn = 1;
    static int through;
    static bool all;
    // Retail display order: MAS3 uses MIS_04; MAS4 uses MIS_03.
    static readonly int[] Missions = { 1, 2, 4, 3, 5, 6, 7, 8, 9 };
    public static bool Enabled => through != 0;
    public static void Configure(string[] args)
    {
        int i = Array.IndexOf(args, "--unlock-through");
        if (i < 0) return;
        if (i + 1 >= args.Length) throw new ArgumentException("--unlock-through requires MAS1..MAS9 or MIS_01..MIS_09");
        string value = args[i + 1].ToUpperInvariant();
        if (value == "ALL") { all = true; through = Missions.Length; return; }
        if (value.StartsWith("MAS") && int.TryParse(value[3..], out int ordinal)) through = ordinal;
        else if (value.StartsWith("MIS_") && int.TryParse(value[4..], out int id)) through = Array.IndexOf(Missions, id) + 1;
        if (through < 1 || through > Missions.Length) throw new ArgumentException("--unlock-through requires ALL, MAS1..MAS9 or MIS_01..MIS_09");
        if (Array.IndexOf(args, "--capture-title") >= 0) throw new ArgumentException("--unlock-through uses its own save profile; omit --capture-title");
    }

    public static void SelectProfile(string repo)
    {
        if (!Enabled) return;
        // Outside the user's normal save tree, including for headless development runs.
        U.Application.UserRoot = Path.Combine(repo, "local", "profiles", all ? "dev-all" : $"unlock-through-MAS{through}");
        GD.Print($"[unlock-through] isolated save root: {U.Application.UserRoot}");
        SceneManager.sceneLoaded += Prepare;
    }

    static void Prepare(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "Title2") return;
        SceneManager.sceneLoaded -= Prepare;
        // Never reset progress, replace a slot, or repair a corrupt profile silently.
        var global = U.Object.FindObjectOfType<GlobalWork>();
        EnsureSeeded(global);
        global.StartCoroutine(ContinueSlotOne(global));
    }

    static void EnsureSeeded(GlobalWork global)
    {
        bool existing = false;
        foreach (SaveManager2.Slot slot in new[] { SaveManager2.Slot.ONE, SaveManager2.Slot.TWO, SaveManager2.Slot.THREE })
            existing |= SaveManager2.ExistFile(slot);
        if (existing) GD.Print("[unlock-through] existing profile retained");
        else Seed(global);
    }

    /// With --start-mission: the mission starts from slot ONE's progress and saves back into it.
    public static void BeforeMission(GlobalWork global)
    {
        if (!Enabled) return;
        SceneManager.sceneLoaded -= Prepare;
        EnsureSeeded(global);
        var data = new SaveManager2.SaveData();
        data.Init();
        if (!SaveManager2.Load(ref data, SaveManager2.Slot.ONE)) { GD.PushWarning("[unlock-through] slot ONE is unreadable; starting without progress"); return; }
        SaveManager2.SetSaveData(ref data, global);
        MarkFirstTimeSeen(global);
        global.saveSlotIndex = (int)SaveManager2.Slot.ONE;
        SaveFlow.Saved(SaveManager2.Slot.ONE);
        GD.Print("[unlock-through] mission starts from slot ONE");
    }

    /// Continues slot ONE as soon as Title2 has checked the profile, through the
    /// tail of Title2Manager.GoToNextScene, so the player lands on the planet.
    static IEnumerator ContinueSlotOne(GlobalWork global)
    {
        // Title2Manager.Start yields twice before its save and CRC checks.
        for (int frame = 0; frame < 4; frame++) yield return null;
        var data = new SaveManager2.SaveData();
        data.Init();
        if (!SaveManager2.ExistFile(SaveManager2.Slot.ONE) || !SaveManager2.FileSizeCheck(SaveManager2.Slot.ONE) || !SaveManager2.Load(ref data, SaveManager2.Slot.ONE))
        {
            GD.PushWarning("[unlock-through] slot ONE is missing or unreadable; choose a file at the title");
            yield break;
        }
        var sound = SingletonMonoBehaviour<SoundController>.Instance;
        sound.SetVolume(SoundController.eAudioMixerGroup.VOICE, 1f);
        sound.Stop(SoundController.eChannel.BGM);
        SaveManager2.SetSaveData(ref data, global);
        MarkFirstTimeSeen(global);
        global.saveSlotIndex = (int)SaveManager2.Slot.ONE;
        SaveFlow.Saved(SaveManager2.Slot.ONE);
        GD.Print("[unlock-through] continuing slot ONE");
        SceneManager.LoadScene("Title3");
    }

    /// Marks the King's one-time explanations as already given (first pickup,
    /// crumbling, moving props, rest, water, photo, first Prince's planet visit,
    /// Eternal explanation), as later in a normal save. The next save keeps them.
    static void MarkFirstTimeSeen(GlobalWork global)
    {
        global.u8Sw1stMakikomi = DefineOn;
        global.u8Sw1stKuzure = DefineOn;
        global.u8Sw1stMvMonoSuccess = DefineOn;
        global.u8Sw1stMvMonoFailure = DefineOn;
        global.u8Sw1stRest = DefineOn;
        global.u8Sw1stWater = DefineOn;
        global.u8Sw1stPhoto = DefineOn;
        global.siGame.firstOujiStar = 1;
        global.siGame.explainedEternal = 1;
    }

    static void Seed(GlobalWork global)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        var missions = U.Resources.Load<Entity_mission>("mission");
        if (all) UnlockAll(ref data);
        else for (int ordinal = 0; ordinal < through; ordinal++)
        {
            int id = Missions[ordinal];
            var mission = missions.GetMissionParam(id);
            float diameter = Number(mission.CLEAR_DIAMETER);
            var record = data.siMission[id];
            // GlobalManager.gYm_GameClearUpdateSize/Time/MaxSize write these values.
            // Prepare the save structures directly: GlobalManager is a gameplay service
            // whose Start requires Select's message canvas, absent at the title.
            record.u32ClearSize = (int)MathF.Round(diameter * 10f); // original save units: mm
            // A minimal clear at the time limit, without fabricating pickups, presents or meteors.
            record.u32ClearTime = Ticks(mission);
            data.u32KataMaxSize = Math.Max(data.u32KataMaxSize, record.u32ClearSize);
            record.u16ClearCount = 1; // GameManager.sSetFlags' first-clear value
            record.u32CatchRanking[0] = 2; // the star's name (OT_STR_002): a replay's results compare against it, and 0 names none
            record.u8Rating = Rating(mission, diameter);
            GD.Print($"[unlock-through] MIS_{id:00} clearCount={record.u16ClearCount} sizeMm={record.u32ClearSize} timeTicks={record.u32ClearTime} rating={record.u8Rating}");
        }
        SaveManager2.SetSaveData(ref data, global);
        MarkFirstTimeSeen(global);
        SaveManager2.Save(global, SaveManager2.Slot.ONE, emptyMode: false);
        GD.Print("[unlock-through] prepared slot ONE");
    }

    static float Number(string cell) => float.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) ? number : 0;
    static int Ticks(Entity_mission.Param mission) => (int)(Number(mission.GAME_TIME) * 60f * 30f); // the whole time limit, at 30 a second
    /// The rating of a size in cm, or of a count: the table has the least one for each, from the lowest rating up.
    static int Rating(Entity_mission.Param mission, float reached)
    {
        int best = 0;
        for (int step = 0; step < mission.RATING_DIAMETER.Length; step++)
            if (reached >= mission.RATING_DIAMETER[step]) best = 2 + step;
        return best;
    }

    // Levels of siMission: the stars up to the Moon, the constellations with one large thing in place of a count, the North Star,
    // and the three Eternal levels. 13 and 20 are no levels.
    const int Moon = 10, UrsaMajor = 17, Taurus = 19, NorthStar = 21, FirstEternal = 22, LastEternal = 24;
    const int LargestBear = 472, LargestCow = 490; // the best ones to find, for the fifth rating, which only these two have
    const int WholeConstellation = 200; // more things than any constellation asks for, which shows as 100%

    /// A finished save, from what the game reads back of one: each level cleared at its best rating, the stars with a name, their
    /// three main kinds of things and their comet, the constellations full, and all presents, cousins and things of the Collection.
    /// As in a new save: the presents still to be found in the levels, the 2-player records and the achievements.
    static void UnlockAll(ref SaveManager2.SaveData data)
    {
        var table = U.Resources.Load<Entity_mission>("mission");
        for (int id = 1; id <= LastEternal; id++)
            if (id is not (13 or 20)) data.siMission[id] = Finished(id, table.GetMissionParam(id));
        foreach (var level in data.siMission) data.u32KataMaxSize = Math.Max(data.u32KataMaxSize, level.u32ClearSize);

        data.siGame.u8SwAllClear = DefineOn; // the King's words for it were heard
        foreach (int[] list in new[] { data.siGame.u8SwItem, data.siGame.u8SwMonoCatch, data.siGame.oujiArray }) Array.Fill(list, DefineOn);
        data.siGame.u16StarDustCount = GlobalManager.MAX_STAR_DUST;
        GD.Print("[unlock-through] a finished save: every level cleared, all presents, cousins and things, the most star dust");
    }

    static SI_MISSION Finished(int id, Entity_mission.Param goal)
    {
        bool star = id is <= Moon or >= FirstEternal;
        float size = Math.Max(Number(goal.CLEAR_DIAMETER), 100f); // cm
        int rating = 5; // the fourth, the best that a level of this kind gives
        if (star)
        {
            foreach (float step in goal.RATING_DIAMETER) size = Math.Max(size, step);
            rating = Rating(goal, size);
        }
        else if (id == NorthStar) size = 1000f; // just the 10 m that it asks for

        var record = new SI_MISSION
        {
            u16ClearCount = 1, u8SwAppear = DefineOn, // a level appears again as Eternal
            u32ClearSize = (int)MathF.Round(size * 10f), u32ClearTime = Ticks(goal) / 2, u32ClearCatchCount = 1000, u8Rating = rating,
        };
        if (id is UrsaMajor or Taurus) (record.u8Name_A, record.u8Rating) = (id == Taurus ? LargestCow : LargestBear, 6);
        else if (!star && id != NorthStar) record.u16CatchCount_B = WholeConstellation;
        if (!star) return record;

        record.u32CatchRanking[0] = 2; // its name, as in Seed
        for (int place = 0; place < record.u8CatchRankCategory.Length; place++) (record.u8CatchRankCategory[place], record.u8CatchRankName[place]) = (place + 1, place);
        if (id <= Moon) (record.u8FallenStarCount, record.u8FallenStarName, record.u32FallenStarTime) = (1, 1, record.u32ClearTime / 2);
        return record;
    }
}
