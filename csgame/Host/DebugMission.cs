using System;
using System.Collections;
using System.Globalization;
using DefineEnum;
using Godot;
using U = UnityEngine;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// Explicit development entry point. AppStart still creates all persistent
/// services; gameplay goes through GlobalManager.LoadSinglePlayerGame.
public static class DebugMission
{
    public static string Target { get; private set; }
    public static int Area { get; private set; }
    public static float? DiameterCm { get; private set; }
    public static bool Ready { get; private set; }
    static GAMEINFO_MIS mission;
    /// `--start-mission-direct` (test/parity only): start every mission, the Tutorial included, through
    /// GlobalManager.LoadSinglePlayerGame as RerollCapture does, instead of the hub tutorial replay. The
    /// Ending keeps its Ending scene start on both sides (a direct mission-29 load never starts its game).
    static bool Direct, vibrationOn;
    /// `--teleport X,Y,Z` (debug, opt-in): once the mission is ready, move the katamari there
    /// (Unity units) through DebugSnapshot's checked teleport.
    static float[] teleport;
    static bool sizeApplied;
    /// `--quit-after-ready N` (test only): quit after N frames of play that follow a 120-frame
    /// settle once the mission is ready (the frame timeline restarts after the settle), so
    /// performance runs measure the same stretch of play whatever the load time.
    static int quitAfterReady;
    static ulong readyFrame;
    static bool settled, quitting;
    public static void Configure(string[] args)
    {
        string Value(ref int i) => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--start-mission") Target = Value(ref i);
            else if (args[i] == "--area") Area = int.Parse(Value(ref i), CultureInfo.InvariantCulture);
            else if (args[i] == "--size") DiameterCm = float.Parse(Value(ref i), CultureInfo.InvariantCulture);
            else if (args[i] == "--start-mission-direct") Direct = true;
            // (debug, opt-in) turn REROLL's Vibration option on for both players.
            else if (args[i] == "--vibration-on") vibrationOn = true;
            else if (args[i] == "--quit-after-ready") quitAfterReady = int.Parse(Value(ref i), CultureInfo.InvariantCulture);
            else if (args[i] == "--teleport")
            {
                var parts = Value(ref i).Split(',');
                teleport = parts.Length == 3 ? Array.ConvertAll(parts, x => float.Parse(x, CultureInfo.InvariantCulture)) : throw new ArgumentException("--teleport needs X,Y,Z");
            }
        }
        if (Target == null)
        {
            if (Area != 0 || DiameterCm.HasValue || teleport != null || Array.IndexOf(args, "--area") >= 0) throw new ArgumentException("--area/--size/--teleport require --start-mission");
            return;
        }
        if (Area < 0 || Area > 4 || DiameterCm is float d && (!float.IsFinite(d) || d <= 0)) throw new ArgumentException("--area must be 0..4; --size must be a positive finite diameter in cm");
        var name = Target.ToUpperInvariant();
        if (name is "PLANET" or "PRINCE" or "PRINCESPLANET") mission = GAMEINFO_MIS.GAMEINFO_MIS_01;
        else if (name is "TUTORIALOPENING" or "TUTORIAL") mission = GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL;
        else if (name == "ENDING") mission = GAMEINFO_MIS.GAMEINFO_MIS_ENDING;
        else
        {
            if (name.StartsWith("GAMEINFO_")) name = name[9..];
            if (int.TryParse(name, out int index)) mission = (GAMEINFO_MIS)index;
            else if (!Enum.TryParse("GAMEINFO_" + name, out mission)) throw new ArgumentException($"Unknown mission {Target}");
            int id = (int)mission;
            if (id < 1 || id > 38 || id is 25 or 26 or 27 or 30) throw new ArgumentException($"Unsupported playable mission {Target}; use MIS_01..MIS_24, 28, 29, VS_00..VS_04, TutorialOpening or planet");
            if (id > 35) throw new ArgumentException("VS_05..VS_07 are unused retail missions");
        }
        if ((name is "PLANET" or "PRINCE" or "PRINCESPLANET" || mission == GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL) && (Area != 0 || DiameterCm.HasValue)) throw new ArgumentException("planet/TutorialOpening do not support --area/--size");
    }


    /// Called at AppStart's normal handoff, after settings/input/cousin init.
    public static bool Begin()
    {
        if (Target == null) return false;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (vibrationOn) { global.isVibration[0] = global.isVibration[1] = true; GD.Print("[start-mission] vibration on"); }
        DebugProgress.BeforeMission(global);
        global.playMission = mission;
        global.LoadMissionData();
        if (Area >= global.areaNum && Area != 0)
        {
            GD.PushError($"[start-mission] Mission {mission} has {global.areaNum} areas; --area is zero based");
            UnityHost.Instance.GetTree().Quit(2);
            return true;
        }
        GD.Print($"[start-mission] target={Target} mission={(int)mission} area={Area} diameterCm={DiameterCm}");
        if (Target.Equals("planet", StringComparison.OrdinalIgnoreCase) || Target.Equals("prince", StringComparison.OrdinalIgnoreCase) || Target.Equals("PrincesPlanet", StringComparison.OrdinalIgnoreCase))
        {
            global.u8Destination = GI_DEST.GI_DEST_OUJI;
            Ready = true;
            SceneManager.LoadScene("Select");
        }
        else if (Direct && mission != GAMEINFO_MIS.GAMEINFO_MIS_ENDING) SingletonMonoBehaviour<GlobalManager>.Instance.StartCoroutine(Load());
        else if (mission == GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL)
        {
            TutorialReplay.Enabled = true;
            TutorialReplay.Begin();
        }
        else if (mission == GAMEINFO_MIS.GAMEINFO_MIS_ENDING)
        {
            // Ending2 preserves the preceding mission for the credits scroller.
            global.playMission = GAMEINFO_MIS.GAMEINFO_MIS_10;
            SceneManager.LoadScene("Ending");
        }
        else SingletonMonoBehaviour<GlobalManager>.Instance.StartCoroutine(Load());
        return true;
    }

    static IEnumerator Load()
    {
        var manager = SingletonMonoBehaviour<GlobalManager>.Instance;
        manager.gYm_Game2dInit();
        yield return manager.StartCoroutine(manager.LoadSinglePlayerGame(true));
        yield return SceneManager.UnloadSceneAsync("AppStart");
    }

    public static void AfterFrame()
    {
        if (Target == null) return;
        if (Ready)
        {
            // Count rendered frames: AfterFrame can run more than once per frame.
            ulong since = Engine.GetProcessFrames() - readyFrame;
            // Leave the first 2 s (the size jump's one-off loads and camera move) out of the run statistics.
            if (quitAfterReady > 0 && !settled && since >= 120) { settled = true; UnityHost.Timeline?.ResetRun(); }
            if (quitAfterReady > 0 && !quitting && since >= (ulong)quitAfterReady + 120)
            {
                var state = SingletonMonoBehaviour<GlobalWork>.Instance;
                GD.Print($"[start-mission] quit {quitAfterReady} frames after ready: state={state?.u8State} area={state?.playArea} scene={SceneManager.GetActiveScene().name}");
                quitting = true;
                UnityHost.Instance.GetTree().Quit();
            }
            return;
        }
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null || global.isInitGameState || global.listProp == null || global.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY) return;
        if (global.playArea < Area)
        {
            if (global.u8SwMapChange != 0) return;
            float threshold = global.changeArea[global.playArea];
            if (threshold <= 0) throw new InvalidOperationException("Requested area has no normal growth transition");
            float diameter = global.katamariDiameterInt[0] / 10f;
            if (diameter < threshold) SimulationNativeMethods.AddKatamariRadius(0, threshold - diameter + .1f);
            return;
        }
        // --size: the game's MonoInitStart sets the mission's start size after Init, so an
        // Init override never sticks. Grow (or shrink) once the requested area is ready,
        // through the same debug call as the F1-F4 keys (diameter in cm).
        if (DiameterCm is float target && !sizeApplied)
        {
            sizeApplied = true;
            float current = global.katamariDiameterInt[0] / 10f;
            if (target != current) { SimulationNativeMethods.AddKatamariRadius(0, target - current); return; }
        }
        Ready = true;
        readyFrame = Engine.GetProcessFrames();
        UnityHost.Timeline?.ResetRun();
        var startBall = global.player[0] ? global.player[0].katamari : null;
        GD.Print($"[start-mission] ready mission={(int)global.playMission} area={global.playArea} pos={(startBall ? startBall.transform.position.ToString() : "?")}{(DiameterCm is float size ? $" size={size}cm" : "")} frame={Engine.GetProcessFrames()} ms={Time.GetTicksMsec()}");
        if (teleport != null)
            GD.Print(DebugSnapshot.Teleport(teleport[0], teleport[1], teleport[2], out var reason)
                ? $"[start-mission] teleported to ({teleport[0]}, {teleport[1]}, {teleport[2]})"
                : $"[start-mission] teleport refused: {reason}");
    }
}
