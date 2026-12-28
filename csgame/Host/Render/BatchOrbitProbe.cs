// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Debug (`--batch-orbit-probe DIR SPOTS`): any-angle check for prop batching.
/// Taps through the opening lines, then, for each spot, orbits the game camera
/// around it (DebugSnapshot.CameraOverride) in 30-degree steps at three
/// heights and saves both stereo eye frames. With batching on and SPOTS
/// "pick", it chooses up to three groups of overlapping batched props and
/// writes them to DIR/spots.txt; a run with SPOTS = that file reuses them, so
/// batching-off and -on runs see the same views. Quits when done.
public partial class BatchOrbitProbe : Node
{
    readonly string dir, spotsArg;
    readonly TouchGamepad pad = new();
    bool connected;
    int frame, view = -1, settle;
    readonly List<(U.Vector3 Center, float Radius, string Name)> spots = new();
    readonly List<(int Spot, U.Vector3 Eye, U.Vector3 Target)> views = new();
    const int Taps = 900, Wait = 400;
    public BatchOrbitProbe(string dir, string spots) { this.dir = dir; spotsArg = spots; }

    public override void _Process(double delta)
    {
        if (!connected) { ReInput.ConnectTestJoystick(pad, "Orbit Probe Pad"); connected = true; }
        frame++;
        pad.EndFrame();
        pad.SetButton(JoyButton.A, frame < Taps && frame % 60 < 6);
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null || frame < Taps + Wait) return;
        if (view < 0) { Plan(); view = 0; settle = 0; if (views.Count == 0) { GD.Print("[orbit] no spots"); GetTree().Quit(); return; } }
        if (view >= views.Count) return;
        var (spot, eye, target) = views[view];
        DebugSnapshot.CameraOverride = () => (eye, target);
        if (++settle < 4) return;
        var root = GetTree().Root;
        if (root.FindChild("MobileGame", true, false) is Viewport left) ViewportImage.Read(left).SavePng(Path.Combine(dir, $"s{spot}-v{view:000}-left.png"));
        if (root.FindChild("MobileGameRight", true, false) is Viewport right) ViewportImage.Read(right).SavePng(Path.Combine(dir, $"s{spot}-v{view:000}-right.png"));
        view++; settle = 0;
        if (view >= views.Count) { GD.Print($"[orbit] done: {views.Count} views"); DebugSnapshot.CameraOverride = null; GetTree().Quit(); }
    }

    void Plan()
    {
        Directory.CreateDirectory(dir);
        var c = CultureInfo.InvariantCulture;
        if (spotsArg == "pick")
        {
            var lines = new List<string>();
            foreach (var g in PropBatcher.OverlapGroups())
            {
                if (spots.Count >= 3) break;
                spots.Add((g.Center, g.Radius, g.Name));
                lines.Add(string.Join(",", g.Center.x.ToString(c), g.Center.y.ToString(c), g.Center.z.ToString(c), g.Radius.ToString(c), g.Count.ToString(c), g.Name));
            }
            File.WriteAllLines(Path.Combine(dir, "spots.txt"), lines);
        }
        else
            foreach (var line in File.ReadAllLines(spotsArg))
            {
                var p = line.Split(',');
                spots.Add((new U.Vector3(float.Parse(p[0], c), float.Parse(p[1], c), float.Parse(p[2], c)), float.Parse(p[3], c), p[5]));
            }
        for (int s = 0; s < spots.Count; s++)
        {
            var (center, radius, name) = spots[s];
            float distance = Math.Max(radius * 2.5f, .15f);
            foreach (float elevation in new[] { 10f, 35f, 70f })
                for (int a = 0; a < 360; a += 30)
                {
                    float az = a * MathF.PI / 180, el = elevation * MathF.PI / 180;
                    var eye = center + new U.Vector3(MathF.Cos(az) * MathF.Cos(el), MathF.Sin(el), MathF.Sin(az) * MathF.Cos(el)) * distance;
                    views.Add((s, eye, center));
                }
            GD.Print($"[orbit] spot {s}: {name} centre {center} radius {radius:0.000} distance {distance:0.000}");
        }
    }
}
