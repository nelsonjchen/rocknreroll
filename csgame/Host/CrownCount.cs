using System;
using System.Linq;
using DefineEnum;

namespace KatamariReroll.Host;

/// Corona Borealis: most crowns sit on something, a dog or a vase, and come along when it is rolled up. A stuck
/// katamari can lose both. Rolled up again, the crown rides on the katamari as before, but REROLL's simulation no longer
/// counts it: one crown fewer on the HUD, in the result, the King's verdict and the record. The same when only the crown
/// is knocked off and goes on riding on its object. Here every crown that the simulation has on the katamari counts. One left
/// behind while its object is rolled up again stays lost, as in REROLL: it can't be rolled up by itself. In no other counted
/// mission does a counted object sit on another in that way (linked action 3), and there the simulation's number is
/// passed on as it is.
///
/// Chef's choice only: Original REROLL, US mode and PS2-faithful mode keep REROLL's number. The mission's first tick
/// decides, for the whole mission: the modes are read from settings.json, which no later tick opens. No row in Settings.
public static class CrownCount
{
    static AttachableProp[] mission; // the props of the mission counted, which each start makes anew
    static int[] crowns = Array.Empty<int>(); // none where REROLL's number stands
    static int counted, riding;

    static bool Enabled => RerollFixes.On && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;
    static bool Counts(GlobalWork work) => work != null && work.playMission == GAMEINFO_MIS.GAMEINFO_MIS_14 && work.monoCtrlIndex != null;

    /// SimulationNativeMethods.GetKatamariCatchCountB, which the game asks in play and in the result.
    public static int Of(int simulation)
    {
        counted = simulation;
        // Between missions the last number stands, as the simulation's own does.
        return SingletonMonoBehaviour<GlobalWork>.IsGenerated() && SingletonMonoBehaviour<GlobalWork>.Instance is var work && Counts(work)
            && ReferenceEquals(work.monoCtrlIndex, mission) ? Math.Max(simulation, riding) : simulation;
    }

    /// PS2KatamariSimulation.DoTick, once it knows which props are on the katamari: the HUD's and the rating's number.
    public static void Ticked(PS2KatamariSimulation simulation, GlobalWork work)
    {
        if (!Counts(work)) return;
        if (!ReferenceEquals(work.monoCtrlIndex, mission))
        {
            mission = work.monoCtrlIndex;
            riding = 0;
            crowns = !Enabled ? Array.Empty<int>()
                : Enumerable.Range(0, mission.Length).Where(i => mission[i] != null && mission[i].u16MonoNameIdx is 366 or 406 or 407 or 1060).ToArray();
        }
        if (crowns.Length == 0) return;
        riding = 0;
        foreach (int crown in crowns) if (simulation.IsAttachedToKatamari(crown)) riding++;
        if (work.u16CatchCountB != 999) work.u16CatchCountB = Math.Max(counted, riding); // 999: REROLL's debug menu
    }
}
