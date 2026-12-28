using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;

namespace KatamariReroll.Host;

/// REROLL keeps the simulation's data of all 34 missions in memory (GlobalWork.monoData, 200 MB). Only
/// the one played is used, so the port reads that one when its mission loads, on another thread during
/// the King's talk when there is one.
public static class MissionData
{
    static readonly TextAsset[] assets = new TextAsset[39];
    static Task<byte[]> ahead;
    static int aheadOf;

    /// GlobalWork finds the mission's file.
    public static void Found(int mission, TextAsset asset) => assets[mission] = asset;

    internal static void ReadAhead(GlobalWork work)
    {
        int mission = (int)work.playMission;
        if (work.monoData?[mission] != null || (ahead != null && aheadOf == mission) || assets[mission] is not { } asset) return;
        aheadOf = mission;
        ahead = Task.Run(asset.ReadBytes);
    }

    /// The simulation may still point into the last mission's data until it is given the next.
    static byte[] last;

    // REROLL's drive is away: the mission that waits for its data, and when to ask again.
    static int waitingFor = -1;
    static long askAgain;

    /// GlobalManager.LoadSinglePlayerGame: the mission is loading. Its data, and no other's. While that can't be read
    /// the load waits here, in the black: without it there is no level, and the scene it came from would be gone.
    public static IEnumerator Read(GlobalWork work) { while (!Load(work)) yield return null; }

    /// False while the data can't be read; it is asked for again on another thread, a second after each failure.
    internal static bool Load(GlobalWork work)
    {
        int mission = (int)work.playMission;
        for (int i = 0; i < work.monoData.Length; i++)
        {
            if (i == mission || work.monoData[i] == null) continue;
            last = work.monoData[i];
            work.monoData[i] = null;
        }
        var read = aheadOf == mission ? ahead : null;
        if (work.monoData[mission] != null || assets[mission] is not { } asset) { ahead = null; waitingFor = -1; return true; }
        if (waitingFor == mission)
        {
            if (read == null && Environment.TickCount64 >= askAgain) (aheadOf, ahead) = (mission, Task.Run(asset.ReadBytes));
            if (read is not { IsCompleted: true }) return false;
        }
        ahead = null;
        byte[] data = read == null ? null : Try(mission, () => read.GetAwaiter().GetResult());
        if (waitingFor != mission) data ??= Try(mission, asset.ReadBytes);
        if (data == null) { waitingFor = mission; askAgain = Environment.TickCount64 + 1000; return false; }
        waitingFor = -1;
        work.monoData[mission] = data;
        return true;
    }

    static byte[] Try(int mission, Func<byte[]> read)
    {
        string failure = "empty";
        try { if (read() is { Length: > 0 } data) return data; }
        catch (Exception e) { failure = e.Message; }
        if (waitingFor != mission) Godot.GD.PushWarning($"[mission-data] {mission} could not be read: {failure}");
        return null;
    }
}
