using System;
using System.Collections;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The game's clock (Shim/UnityEngine/PlayerLoop) after hours and days of play: timed waits keep their length.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/clock_contract.tscn
/// `[wait]` lines give the frame each wait ends on, to compare two builds.
public partial class ClockContract : Node
{
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    public class Waiter : U.MonoBehaviour
    {
        public readonly Dictionary<string, int> Ended = new();
        public int Repeats;
        public IEnumerator Wait(float seconds) { yield return new U.WaitForSeconds(seconds); Ended["wait " + seconds] = U.Time.frameCount; }
        public IEnumerator Fixed(float seconds) { yield return new U.WaitForFixedUpdate(); yield return new U.WaitForSeconds(seconds); Ended["fixed " + seconds] = U.Time.frameCount; }
        void Later() => Ended["invoke 3"] = U.Time.frameCount;
        void Again() => Repeats++;
    }

    static readonly float[] Lengths = { 0.1f, 0.3f, 0.5f, 1, 1.7f, 3, 10, 50 };

    public override void _Ready()
    {
        SetProcess(false);
        int code = 0;
        try
        {
            foreach (int fps in new[] { 60, 300 })
                foreach (int start in new[] { 0, 600, 20000, 70000, 300000, 600000, 2000000 })
                    Run(fps, start);
            if (failures == 0) GD.Print($"clock-contract: PASS {checks}");
            else { GD.PrintErr($"clock-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("clock-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    void Run(int fps, int start)
    {
        U.PlayerLoop.time = U.PlayerLoop.unscaledTime = U.PlayerLoop.fixedTime = start;
        U.PlayerLoop.MarkLevelLoaded();
        var holder = new U.GameObject("waiter");
        var waiter = holder.AddComponent<Waiter>();
        var gone = new U.GameObject("gone");
        U.PlayerLoop.Frame(1f / fps);
        int began = U.Time.frameCount, goneAt = 0;
        float from = U.Time.time, unscaledFrom = U.Time.unscaledTime;
        foreach (float length in Lengths) waiter.StartCoroutine(waiter.Wait(length));
        waiter.StartCoroutine(waiter.Fixed(3));
        waiter.Invoke("Later", 3);
        waiter.InvokeRepeating("Again", 1, 1);
        U.Object.Destroy(gone, 3);
        for (int i = 1; i <= 51 * fps; i++)
        {
            U.PlayerLoop.Frame(1f / fps);
            if (goneAt == 0 && gone == null) goneAt = i;
        }
        var name = $"{fps} fps, {start} s in";
        void Took(string what, int frames, float seconds)
        {
            GD.Print($"[wait] {name}: {what} = {frames}");
            Check(Math.Abs(frames - seconds * fps) <= 2, $"{name}: {what} takes {seconds} s ({frames} frames)");
        }
        foreach (float length in Lengths) Took("wait " + length, waiter.Ended.GetValueOrDefault("wait " + length, began - 1) - began, length);
        // Its first wait ends on the next physics step.
        int step = waiter.Ended.GetValueOrDefault("fixed 3", began - 1) - began;
        Check(Math.Abs(step - 3 * fps) <= fps / 20 + 2, $"{name}: a wait begun in a physics step ({step} frames)");
        Took("invoke 3", waiter.Ended.GetValueOrDefault("invoke 3", began - 1) - began, 3);
        Took("destroy 3", goneAt, 3);
        Check(waiter.Repeats is 50 or 51, $"{name}: a call each second ({waiter.Repeats} in 51 s)");
        Check(Math.Abs(U.Time.time - from - 51) < .3f && Math.Abs(U.Time.unscaledTime - unscaledFrom - 51) < .3f && Math.Abs(U.Time.timeSinceLevelLoad - 51) < .1f,
            $"{name}: the clock itself ({U.Time.time - from}, {U.Time.unscaledTime - unscaledFrom}, {U.Time.timeSinceLevelLoad})");
        U.Object.DestroyImmediate(holder);
    }
}
