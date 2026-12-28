// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in 1280x720 GPU regression: faint additive contributions must survive
// the real camera buffer and its final TextureRect composition.
public partial class CameraPrecisionPixelContract : Node
{
    NativeRenderHost renderer;
    U.Camera camera;
    string output;
    int frame, checks;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        GetWindow().Unfocusable = true;
        Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--qa-output") output = args[i + 1];
        if (output == null || DisplayServer.GetName() == "headless") { GetTree().Quit(1); return; }
        var host = new RenderTextureContractHost();
        AddChild(host);
        renderer = new NativeRenderHost(host);
        U.RenderHost.Current = renderer;
        camera = new U.GameObject("opaque camera with transparent clear color").AddComponent<U.Camera>();
        camera.orthographic = true;
        camera.orthographicSize = 2;
        camera.transform.position = new U.Vector3(0, 0, -3);
        camera.cullingMask = 1;
        camera.clearFlags = U.CameraClearFlags.Color;
        camera.backgroundColor = U.Color.clear;
        Emitter(0, .7f, 64, 1f / 255, new Color(1, 1, 1, 16f / 255));
        Emitter(0, -.7f, 1, .5f, Colors.White);
        Emitter(-1.5f, 0, 1, 1, new Color(.25f, .5f, .75f, 1));
    }

    void Emitter(float x, float y, int count, float alpha, Color color)
    {
        var go = new U.GameObject("precision control");
        go.transform.position = new U.Vector3(x, y, 0);
        var system = go.AddComponent<U.ParticleSystem>();
        var main = system.main;
        main.startLifetime = 100; main.startSpeed = 0; main.startSize = .5f;
        main.startColor = new U.Color(1, 1, 1, alpha);
        main.simulationSpace = U.ParticleSystemSimulationSpace.World;
        var emission = system.emission; emission.enabled = false;
        using var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
        image.Fill(color);
        var draw = go.AddComponent<U.ParticleSystemRenderer>();
        draw.sharedMaterial = new U.Material(U.Shader.Find("Particles/Additive (Soft)"))
        { mainTexture = new U.Texture2D(1, 1) { godotTexture = ImageTexture.CreateFromImage(image) } };
        system.Emit(count);
    }

    void Check(bool ok, string message)
    {
        checks++;
        if (!ok) throw new Exception(message);
    }

    public override void _Process(double delta)
    {
        if (renderer == null) return;
        try
        {
            renderer.Flush(); RenderingServer.ForceDraw();
            if (++frame != 12) return;
            using var screen = KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
            screen.SavePng(Path.Combine(output, "title.png"));
            var views = (IDictionary)typeof(NativeRenderHost).GetField("views", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(renderer);
            var view = views[camera];
            var viewport = (SubViewport)view.GetType().GetField("Viewport").GetValue(view);
            bool gl = RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility";
            // Compatibility needs float buffers to accumulate; elsewhere a screen
            // camera keeps linear output for the linear-light window.
            Check(GetViewport().UseHdr2D == NativeRenderHost.LinearUi, "The desktop window composites in linear light");
            Check(viewport.UseHdr2D == (gl || NativeRenderHost.LinearUi), "Screen cameras keep the window's float buffers");
            Check(!viewport.TransparentBg, "Non-target Color cameras keep their opaque composition");
            var weak = screen.GetPixel(640, 234);
            float sum = 64f * 16 / (255 * 255);
            float expected = gl ? sum : new Color(sum, sum, sum).LinearToSrgb().R;
            Check(Math.Abs(weak.R - expected) < .006f, $"Weak particles must accumulate: {weak.R} vs {expected}");
            var strong = screen.GetPixel(640, 486);
            expected = gl ? 128f / 255 : new Color(128f / 255, 128f / 255, 128f / 255).LinearToSrgb().R;
            Check(Math.Abs(strong.R - expected) < .006f, "Strong additive control retains its color");
            var opaque = screen.GetPixel(370, 360);
            Check(Math.Abs(opaque.R - 64f / 255) < .008f && Math.Abs(opaque.G - 128f / 255) < .008f && Math.Abs(opaque.B - 191f / 255) < .008f, "Opaque imported colors retain their values");
            Check(weak.A > .99f && strong.A > .99f && opaque.A > .99f, "Composed camera remains opaque");
            GD.Print($"CAMERA_PRECISION_PIXEL_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
