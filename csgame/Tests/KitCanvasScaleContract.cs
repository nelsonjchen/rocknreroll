using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Tests;

/// The scale of a canvas on screens of many sizes, against recorded results (Tests/Baseline.cs) and their rules.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_canvas_scale_contract.tscn
public partial class KitCanvasScaleContract : Node
{
    public override void _Ready()
    {
        int code = 1;
        try
        {
            var baseline = new Baseline("kit_canvas_scale");
            var scaler = new U.GameObject("canvas", true).AddComponent<UI.CanvasScaler>();
            var screens = new (float Wide, float High)[] { (1280, 720), (1920, 1080), (640, 480), (3440, 1440), (720, 1280), (2208, 1840), (5120, 2880), (1, 1), (333, 777) };
            foreach (var reference in new U.Vector2[] { new(1280, 720), new(800, 600), new(1080, 1920) })
                foreach (var (wide, high) in screens)
                {
                    string screen = $"{wide}x{high} on {reference.x}x{reference.y}";
                    scaler.referenceResolution = reference;
                    scaler.scaleFactor = 1.5f;
                    foreach (var mode in new[] { UI.CanvasScaler.ScaleMode.ConstantPixelSize, UI.CanvasScaler.ScaleMode.ConstantPhysicalSize })
                    { scaler.uiScaleMode = mode; baseline.Near($"scale {screen} {mode}", "1e-6", scaler.ComputeScale(wide, high)); }
                    scaler.uiScaleMode = UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    foreach (var match in Enum.GetValues<UI.CanvasScaler.ScreenMatchMode>())
                        foreach (float share in new[] { -.5f, 0, .25f, .5f, 1, 2 })
                        {
                            scaler.screenMatchMode = match; scaler.matchWidthOrHeight = share;
                            baseline.Near($"scale {screen} {match} {share}", "2e-6", scaler.ComputeScale(wide, high));
                        }
                }
            code = baseline.Finish();
        }
        catch (Exception e) { GD.PrintErr("kit_canvas_scale: FAIL " + e); }
        GetTree().Quit(code);
    }
}
