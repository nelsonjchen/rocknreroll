// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Text.Json;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

// Opt-in native regression for UI meshes crossing zero during animation.
public partial class CanvasPrimitiveContract : Node
{
    NativeCanvas canvas;
    U.Transform animated;
    string output;
    int frames;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--qa-output") output = args[i + 1];
        if (output == null || DisplayServer.GetName() == "headless")
        {
            GD.PushError("CanvasPrimitiveContract requires guarded native rendering and --qa-output");
            GetTree().Quit(1); return;
        }
        RenderingServer.SetDefaultClearColor(Colors.Black);
        var root = new U.GameObject("primitive-regression", true);
        root.AddComponent<U.Canvas>();
        UI.Image Square(string name, float x, float scale, U.Color color)
        {
            var go = new U.GameObject(name, true); go.transform.SetParent(root.transform, false);
            var rect = (U.RectTransform)go.transform;
            rect.sizeDelta = new U.Vector2(80, 80); rect.anchoredPosition = new U.Vector2(x - 640, 0);
            rect.localScale = new U.Vector3(scale, 1, 1);
            var image = go.AddComponent<UI.Image>(); image.color = color; return image;
        }
        Square("ordinary", 160, 1, new U.Color(1, 0, 0, 1));
        Square("collapsed", 360, 0, new U.Color(1, 0, 0, 1));
        Square("subpixel", 560, 1e-8f, new U.Color(1, 0, 0, 1));
        Square("mirrored", 760, -1, new U.Color(0, 1, 0, 1));
        animated = Square("animated-through-zero", 960, 1, new U.Color(0, 0, 1, 1)).transform;
        var radial = Square("radial", 1160, 1, new U.Color(1, 0, 0, 1));
        radial.type = UI.Image.Type.Filled; radial.fillMethod = UI.Image.FillMethod.Radial360; radial.fillAmount = .5f;
        // The shooting star's glow: REROLL's UI copy of the legacy additive shader has the same program.
        void Glow(string shader, float x)
        {
            var glow = Square(shader, x, 1, new U.Color(1, 1, 1, .427f));
            glow.material = new U.Material(U.Shader.Find(shader)); glow.material.SetColor("_TintColor", new U.Color(.4039f, .4039f, .4039f, .5f));
            ((U.RectTransform)glow.transform).anchoredPosition = new U.Vector2(x - 640, 200);
        }
        Glow("Particles/Additive", 160); Glow("UI/ParticlesAdditive", 360);
        canvas = new NativeCanvas(); AddChild(canvas);
    }

    public override void _Process(double delta)
    {
        if (canvas == null) return;
        frames++;
        animated.localScale = new U.Vector3(frames < 8 ? 1 : frames < 16 ? 0 : -1, 1, 1);
        canvas.Refresh(1280, 720);
        if (frames != 24) return;
        RenderingServer.ForceDraw();
        using var image = KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        var ordinary = image.GetPixel(160, 360); var collapsed = image.GetPixel(360, 360);
        var mirrored = image.GetPixel(760, 360); var recovered = image.GetPixel(960, 360);
        var radialFilled = image.GetPixel(1140, 340); var radialEmpty = image.GetPixel(1180, 340);
        var glowParticle = image.GetPixel(160, 160); var glowUi = image.GetPixel(360, 160);
        bool pass = glowParticle.R > .05f && Math.Abs(glowParticle.R - glowUi.R) < .005f && ordinary.R > .95f && collapsed.R < .01f && mirrored.G > .95f && recovered.B > .95f
            && radialFilled.R > .95f && radialEmpty.R < .01f;
        image.SavePng(Path.Combine(output, "canvas-primitives.png"));
        File.WriteAllText(Path.Combine(output, "canvas-primitives.json"), JsonSerializer.Serialize(new { pass, frames, glowParticle = glowParticle.R, glowUi = glowUi.R,
            radialFilled = new[] { radialFilled.R, radialFilled.G, radialFilled.B, radialFilled.A },
            radialEmpty = new[] { radialEmpty.R, radialEmpty.G, radialEmpty.B, radialEmpty.A },
            scope = "Production image rendering: ordinary, collapsed, subpixel, mirrored, animated through zero and radial geometry. Engine log must also contain no rendering errors." }));
        GetTree().Quit(pass ? 0 : 1);
    }
}
