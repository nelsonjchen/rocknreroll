#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: a first-time King line and a size change (Host/FirstLine), and the crowns of Corona Borealis
/// (Host/CrownCount). Right in Chef's choice, REROLL's in Original REROLL, US mode and PS2-faithful mode. REROLL's own
/// watcher and prop flags run on objects that never start.
public partial class MissionFaultsContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    int checks, failures;
    void Check(bool passed, string what)
    {
        checks++;
        if (passed) return;
        failures++;
        GD.PrintErr("  NOT " + what);
    }

    static T Asleep<T>() where T : U.Component { var owner = new U.GameObject(typeof(T).Name); owner.SetActive(false); return owner.AddComponent<T>(); }
    static FieldInfo Of(Type type, string name) => type.GetField(name, Inside);

    GlobalWork work;

    /// A line has just ended while the watcher waits for one.
    (int freeze, int pauseLock, bool waits) LineOver(int sizeChange, int pauseLock)
    {
        var talk = Asleep<MsgSys>();
        Of(typeof(MsgSys), "gWork").SetValue(talk, work);
        Of(typeof(MsgSys), "isWatch_1stMsg").SetValue(talk, true);
        work.u8State = GAMEINFO_STATE.GAMEINFO_STATE_PLAY;
        work.u8SwFreeze = 1; work.u8SwPauseDisable = pauseLock; work.u8SwMapChange = sizeChange;
        typeof(MsgSys).GetMethod("sWatch_1stMsg", Inside).Invoke(talk, null);
        return (work.u8SwFreeze, work.u8SwPauseDisable, (bool)Of(typeof(MsgSys), "isWatch_1stMsg").GetValue(talk));
    }

    void Talks(bool chef, string mode)
    {
        var line = LineOver(1, 0);
        Check(line.freeze == (chef ? 1 : 0) && !line.waits, $"{mode}: a line that ends in a size change leaves the freeze at {line.freeze}");
        line = LineOver(0, 1);
        Check(line == (0, 0, false), $"{mode}: the first photo's line leaves the game stopped or without a pause");
        line = LineOver(1, 1);
        Check(line.pauseLock == 0, $"{mode}: the first photo's line, cut off, leaves the game without a pause");
    }

    void Crowns(bool chef, string mode)
    {
        Check(!typeof(SimulationNativeMethods).GetMethod("GetKatamariCatchCountB").Attributes.HasFlag(MethodAttributes.PinvokeImpl), "the game asks the simulation past CrownCount");
        const int Lost = 4;
        var props = Enumerable.Range(0, 8).Select(i => { var prop = Asleep<AttachableProp>(); prop.monoControlIndex = i; prop.u16MonoNameIdx = (ushort)new[] { 526, 366, 406, 407, 1060, 505, 299, 1055 }[i]; return prop; }).ToArray();
        var simulation = Asleep<PS2KatamariSimulation>();
        var flags = (byte[])Of(typeof(PS2KatamariSimulation), "mPropStatus").GetValue(simulation);
        (int asked, int game) Tick(int count, params int[] riding)
        {
            foreach (var prop in props) flags[prop.monoControlIndex * 3] = (byte)(riding.Contains(prop.monoControlIndex) ? 1 : 0);
            work.u16CatchCountB = CrownCount.Of(count);
            CrownCount.Ticked(simulation, work);
            return (CrownCount.Of(count), work.u16CatchCountB);
        }

        work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_14;
        work.monoCtrlIndex = (AttachableProp[])props.Clone();
        Check(Tick(0) == (0, 0), $"{mode}: nothing on the katamari is {Tick(0)}");
        Check(Tick(4, 0, 1, 2, 3, 4, 5, 6, 7) == (4, 4), $"{mode}: four crowns and four other things are {Tick(4, 0, 1, 2, 3, 4, 5, 6, 7)}");
        Check(Tick(3, 1, 2, 3) == (3, 3), $"{mode}: one lost is {Tick(3, 1, 2, 3)}");
        int again = chef ? Lost : 3;
        Check(Tick(3, 1, 2, 3, 4) == (again, again), $"{mode}: rolled up again, which the simulation doesn't count, is {Tick(3, 1, 2, 3, 4)}");
        // DoTick asks 30 times a second, for the whole mission: no settings file is read and nothing is left to collect.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 300; i++) { CrownCount.Of(3); CrownCount.Ticked(simulation, work); }
        long left = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(left == 0, $"{mode}: 300 ticks allocate {left} bytes");
        // The result asks after the mission's props are gone.
        foreach (var prop in props) U.Object.DestroyImmediate(prop.gameObject);
        Check(CrownCount.Of(3) == again, $"{mode}: the result has {CrownCount.Of(3)}");
        // The same mission again, before its first tick.
        work.monoCtrlIndex = new AttachableProp[8];
        Check(CrownCount.Of(0) == 0, $"{mode}: the next start has {CrownCount.Of(0)}");

        props = Enumerable.Range(0, 8).Select(i => { var prop = Asleep<AttachableProp>(); prop.monoControlIndex = i; prop.u16MonoNameIdx = 366; return prop; }).ToArray();
        foreach (var mission in new[] { 1, 11, 12, 15, 16, 18 })
        {
            work.playMission = (GAMEINFO_MIS)mission;
            work.monoCtrlIndex = props;
            Check(Tick(2, 0, 1, 2, 3) == (2, 2), $"{mode}: mission {mission}'s number is changed to {Tick(2, 0, 1, 2, 3)}");
        }
        work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_14;
        work.u16CatchCountB = 999;
        CrownCount.Ticked(simulation, work);
        Check(work.u16CatchCountB == 999, $"{mode}: the debug menu's 999 is overwritten");
    }

    void All(bool chef, string mode) { Talks(chef, mode); Crowns(chef, mode); }

    public override void _Ready()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-mission-faults-" + Guid.NewGuid().ToString("N"));
        string us = System.Environment.GetEnvironmentVariable("KATAMARI_US_MODE"), faithful = System.Environment.GetEnvironmentVariable("KATAMARI_FAITHFUL_MODE");
        void Mode(string usMode, string faithfulMode) { System.Environment.SetEnvironmentVariable("KATAMARI_US_MODE", usMode); System.Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", faithfulMode); }
        try
        {
            System.IO.Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            work = Asleep<GlobalWork>();
            Of(typeof(SingletonMonoBehaviour<GlobalWork>), "instance").SetValue(null, work);
            Mode(null, null); All(true, "Chef's choice");
            GameSettings.TrySet("preset", "original"); All(false, "Original REROLL");
            GameSettings.TrySet("preset", "chef"); All(true, "back in Chef's choice");
            Mode("1", null); All(false, "US mode");
            Mode(null, "1"); All(false, "PS2-faithful mode");
        }
        catch (Exception e) { failures++; GD.PrintErr(e.ToString()); }
        finally { Mode(us, faithful); System.IO.Directory.Delete(folder, true); }
        GD.Print(failures == 0 ? $"MissionFaultsContract PASS {checks}" : $"MissionFaultsContract FAIL {failures} of {checks}");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class MissionFaultsContract : Godot.Node { }
#endif
