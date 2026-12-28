using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in (--debug-keys) bug snapshots. While enabled, the host records the
/// last few seconds of nearby prop motion; F9 writes a folder with the
/// screenshot, that history, the Unity-side prop and animator state, and the
/// simulation's own state for the props around the katamari. Harnesses can
/// call the same entry points, plus a camera override and a checked teleport.
public static class DebugSnapshot
{
    const int HistoryFrames = 180;
    const float HistoryRadius = 25f;
    const float SnapshotRadius = 40f;

    readonly record struct PropSample(int Ctrl, U.Vector3 Position, U.Quaternion Rotation, int SimAnimation);
    readonly record struct PlayerSample(int Index, U.Vector3? Position, int Diameter, U.Vector3? CameraPosition, U.Vector3? CameraEuler);
    readonly record struct FrameSample(ulong Frame, float Time, PlayerSample[] Players, PropSample[] Props);

    static readonly FrameSample[] history = new FrameSample[HistoryFrames];
    static int historyCount, historyNext;
    static PS2KatamariSimulation simulation;
    static readonly List<PropSample> scratch = new();

    [DllImport(SimulationLibrary.OriginalName)]
    static extern bool DebugWriteState([MarshalAs(UnmanagedType.LPUTF8Str)] string path, float x, float y, float z, float radius);

    /// Harness hook: when set, the game camera is placed at `Eye` looking at
    /// `Target` after the frame's scripts run and before rendering.
    public static Func<(U.Vector3 Eye, U.Vector3 Target)?> CameraOverride;

    static PS2KatamariSimulation Simulation => simulation ? simulation : simulation = U.Object.FindObjectOfType<PS2KatamariSimulation>();

    internal static void AfterScripts()
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null) return;
        if (CameraOverride?.Invoke() is { } view && global.camGame[0] is { } camera && camera)
        {
            camera.transform.position = view.Eye;
            camera.transform.LookAt(view.Target);
        }
        Record(global);
    }

    static void Record(GlobalWork global)
    {
        if (global.listProp is not { } props || global.u8State != DefineEnum.GAMEINFO_STATE.GAMEINFO_STATE_PLAY) return;
        var players = ReadPlayers(global);
        if (players[0].Position is not { } katamari) return;
        var sim = Simulation;
        scratch.Clear();
        foreach (var prop in props)
        {
            if (!prop || prop.monoControlIndex < 0 || prop.mIsAttachedToKatamari || !prop.gameObject.activeInHierarchy) continue;
            var position = prop.transform.position;
            if ((position - katamari).sqrMagnitude > HistoryRadius * HistoryRadius) continue;
            scratch.Add(new PropSample(prop.monoControlIndex, position, prop.transform.rotation, sim ? sim.GetPropAnimationNo(prop.monoControlIndex) : -1));
        }
        history[historyNext] = new FrameSample(Engine.GetProcessFrames(), U.Time.time, players, scratch.ToArray());
        historyNext = (historyNext + 1) % HistoryFrames;
        historyCount = Math.Min(historyCount + 1, HistoryFrames);
    }

    static string DefaultRoot() => System.Environment.GetEnvironmentVariable("KATAMARI_SNAPSHOT_DIR")
        ?? Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "local", "research", "snapshots"));

    /// Writes a snapshot folder and returns its path. The legacy top-level
    /// fields and prop proximity filter consistently describe player index 0;
    /// indexed player records include both VS positions, sizes and cameras.
    public static string Write(Viewport viewport, string directory = null)
    {
        directory ??= Path.Combine(DefaultRoot(), DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(directory);
        KatamariReroll.Host.Render.ViewportImage.Read(viewport)?.SavePng(Path.Combine(directory, "screen.png"));
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        var options = new JsonSerializerOptions { WriteIndented = true };
        if (global != null)
        {
            var players = ReadPlayers(global);
            File.WriteAllText(Path.Combine(directory, "unity.json"), JsonSerializer.Serialize(Describe(global, players), options));
            File.WriteAllText(Path.Combine(directory, "history.json"), JsonSerializer.Serialize(History(), options));
            if (players[0].Position is { } katamari)
            {
                bool simWritten = false;
                try { simWritten = DebugWriteState(Path.Combine(directory, "sim.json"), katamari.x, katamari.y, katamari.z, SnapshotRadius); }
                catch (EntryPointNotFoundException) { GD.PushWarning("the loaded simulation library has no DebugWriteState; use a current Cleanroll"); }
                if (!simWritten) GD.PushWarning($"sim snapshot not written to {directory}");
            }
        }
        GD.Print($"[debug-snapshot] {directory}");
        return directory;
    }

    static PlayerSample[] ReadPlayers(GlobalWork global)
    {
        int count = global.u8GameInfoMode == DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS ? 2 : 1;
        var players = new PlayerSample[count];
        for (int i = 0; i < count; i++)
        {
            var player = global.player[i];
            var ball = player ? player.katamari : null;
            var camera = global.camGame[i];
            // GlobalWork.katamariPosition is overwritten by each Player.Update;
            // after a VS frame it belongs to player 2, irrespective of index.
            players[i] = new PlayerSample(i, ball ? ball.transform.position : null,
                global.katamariDiameterInt[i], camera ? camera.transform.position : null,
                camera ? camera.transform.rotation.eulerAngles : null);
        }
        return players;
    }

    static object DescribePlayer(PlayerSample player) => new
    {
        playerIndex = player.Index,
        katamari = player.Position is { } position ? Vector(position) : null,
        diameterMm = player.Diameter,
        camera = player.CameraPosition is { } eye && player.CameraEuler is { } euler
            ? new { position = Vector(eye), euler = Vector(euler) } : null,
    };

    static object Describe(GlobalWork global, PlayerSample[] players)
    {
        var primary = players[0];
        var katamari = primary.Position;
        var sim = Simulation;
        var animator = U.Animator.backend as Render.NativeAnimator;
        var props = (global.listProp ?? Array.Empty<AttachableProp>())
            .Where(prop => prop && prop.gameObject.activeInHierarchy && katamari.HasValue && (prop.transform.position - katamari.Value).magnitude <= SnapshotRadius)
            .OrderBy(prop => (prop.transform.position - katamari.Value).sqrMagnitude)
            .Select(prop => new
            {
                prop.name,
                ctrl = prop.monoControlIndex,
                distance = (prop.transform.position - katamari.Value).magnitude,
                attached = prop.mIsAttachedToKatamari,
                moveType = prop.s16MonoMoveTypeNo,
                position = Vector(prop.transform.position),
                euler = Vector(prop.transform.rotation.eulerAngles),
                simAnimation = sim && prop.monoControlIndex >= 0 ? sim.GetPropAnimationNo(prop.monoControlIndex) : -1,
                animator = prop.anim && animator != null ? animator.DebugDescribe(prop.anim) : null,
                children = Enumerable.Range(0, prop.transform.childCount).Select(i => prop.transform.GetChild(i)).Select(c => c.name + (c.gameObject.activeSelf ? "+" : "-")).ToArray(),
            }).ToArray();
        return new
        {
            frame = Engine.GetProcessFrames(),
            scene = U.SceneManagement.SceneManager.GetActiveScene().name,
            mission = global.playMission.ToString(),
            area = global.playArea,
            state = global.u8State.ToString(),
            playerIndex = primary.Index,
            katamari = katamari is { } position ? Vector(position) : null,
            diameterMm = primary.Diameter,
            remainFrames = global.s32RemainTime,
            warpPlaneY = WarpPlane(global),
            camera = primary.CameraPosition is { } eye && primary.CameraEuler is { } euler
                ? new { position = Vector(eye), euler = Vector(euler) } : null,
            players = players.Select(DescribePlayer).ToArray(),
            proximityPlayerIndex = primary.Index,
            proximityRadius = SnapshotRadius,
            props,
        };
    }

    static object History()
    {
        var frames = new List<object>(historyCount);
        for (int i = 0; i < historyCount; i++)
        {
            var sample = history[(historyNext - historyCount + i + HistoryFrames) % HistoryFrames];
            frames.Add(new
            {
                frame = sample.Frame,
                time = sample.Time,
                playerIndex = sample.Players[0].Index,
                katamari = Vector(sample.Players[0].Position.Value),
                diameterMm = sample.Players[0].Diameter,
                players = sample.Players.Select(DescribePlayer).ToArray(),
                proximityPlayerIndex = sample.Players[0].Index,
                proximityRadius = HistoryRadius,
                props = sample.Props.Select(p => new { ctrl = p.Ctrl, position = Vector(p.Position), euler = Vector(p.Rotation.eulerAngles), simAnimation = p.SimAnimation }),
            });
        }
        return frames;
    }

    static float[] Vector(U.Vector3 v) => new[] { MathF.Round(v.x, 3), MathF.Round(v.y, 3), MathF.Round(v.z, 3) };

    /// The royal-warp plane for the current area (Unity units): the sim warps
    /// the katamari back to the area start whenever its centre drops below it.
    public static float? WarpPlane(GlobalWork global)
    {
        var planes = global.mission?.WARP_POS;
        int index = global.startAreaNo + global.playArea;
        return planes != null && index >= 0 && index < planes.Length ? planes[index] : null;
    }

    /// Checked teleport for harnesses: refuses targets below the current
    /// area's warp plane, which the sim would immediately undo.
    public static bool Teleport(float x, float y, float z, out string reason)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global != null && WarpPlane(global) is { } plane && y < plane)
        {
            reason = $"y {y} is below area {global.playArea}'s warp plane {plane}; reach a later area first";
            return false;
        }
        SetKatamariTranslation(0, x, y, z);
        Render.RenderInterpolation.SnapAll();
        reason = null;
        return true;
    }

    /// Knocks the newest props off the katamari through the sim's own loss
    /// path (at most five per call), so escaping props can be observed.
    public static int DetachProps(float lostLife = 1e9f)
    {
        try { return DebugDetachProps(0, lostLife); }
        catch (EntryPointNotFoundException) { GD.PushWarning("the loaded simulation library has no DebugDetachProps; use a current Cleanroll"); return 0; }
    }

    /// Knocks one attached prop off by control index.
    public static bool DetachProp(int ctrl)
    {
        try { return DebugDetachProp(0, ctrl); }
        catch (EntryPointNotFoundException) { GD.PushWarning("the loaded simulation library has no DebugDetachProp; use a current Cleanroll"); return false; }
    }

    [DllImport(SimulationLibrary.OriginalName)]
    static extern int DebugDetachProps(int player, float lostLife);

    [DllImport(SimulationLibrary.OriginalName)]
    static extern bool DebugDetachProp(int player, int ctrl);

    [DllImport(SimulationLibrary.OriginalName, EntryPoint = "SetKatamariTranslation")]
    static extern void SetKatamariTranslation(int player, float x, float y, float z);
}
