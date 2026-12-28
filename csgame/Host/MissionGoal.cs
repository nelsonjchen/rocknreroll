using System.Globalization;
using DefineEnum;

namespace KatamariReroll.Host;

/// Ursa Major and Taurus (missions 17 and 19) end with the first bear or cow, and at that moment REROLL makes the
/// katamari's size the mission's goal (AttachableProp), as that size is the result. GlobalWork.LoadMissionData reads the
/// goal from the mission table only when the mission differs from the last one. So on an immediate replay, and
/// after the port's Retry, the goal was still the last catch's size, which any katamari reaches: letting the clock run out
/// counted as a win without an animal, and its size took the record's place.
///
/// Here the table's goal comes back as the mission loads. Chef's choice only: Original REROLL, US mode and
/// PS2-faithful mode keep REROLL's behaviour. It has no row in Settings.
///
/// The first animal is also the one that counts. The level ends only when no camera zoom runs, up to a second later, and
/// REROLL then named the smallest one on the katamari: a teddy touched just after the Giant Bear took its place in the
/// result and the record.
public static class MissionGoal
{
    static bool Enabled => Platform.GameSettings.FreshMissionGoal
        && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    static int first = -1;

    /// AttachableProp keeps the number of an animal that was knocked off again, with a count of 0.
    static bool OnBall(GlobalWork work, int animal) => work.dicCollectedProps[0].TryGetValue(animal, out int count) && count > 0;

    /// A bear or cow (by its number) was rolled up in these missions. False: another one was first and is still on the
    /// katamari, so its size and time stay.
    public static bool FirstCatch(GlobalWork work, int animal)
    {
        if (Enabled && work.isGetClearMono && first >= 0 && OnBall(work, first)) return false;
        first = Enabled ? animal : -1;
        return true;
    }

    /// Is this the animal of the result? REROLL takes the first of its list that was ever on the katamari. Here it is
    /// the first one caught or, if that was knocked off again, another that is still there.
    public static bool Caught(GlobalWork work, int animal)
    {
        if (!work.dicCollectedProps[0].ContainsKey(animal)) return false;
        if (!Enabled || !work.isGetClearMono || first < 0 || animal == first && OnBall(work, first)) return true;
        if (OnBall(work, first)) return false;
        return OnBall(work, animal) || animal == first && work.monoIDs?.Exists(other => OnBall(work, other)) != true;
    }

    /// As a mission's scenes begin to load (DumpSceneSource.LoadMissionScene), whichever way it was started.
    internal static void Restore()
    {
        if (!SingletonMonoBehaviour<GlobalWork>.IsGenerated() || SingletonMonoBehaviour<GlobalWork>.Instance is not { } work) return;
        // Type A is "catch the animal": no other mission changes its goal.
        if (work.u8GameType != GI_GAMETYPE.GI_GAMETYPE_A || work.mission == null || !Enabled) return;
        if (float.TryParse(work.mission.CLEAR_DIAMETER, NumberStyles.Float, CultureInfo.InvariantCulture, out float goal)) work.f32ClearDiameter = goal;
    }
}
