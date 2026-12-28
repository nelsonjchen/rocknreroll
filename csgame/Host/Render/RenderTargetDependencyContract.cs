// SPDX-License-Identifier: MIT
using System;
using System.IO;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in GPU check: the world stays visible while the two players' views resize.
// Precreate destinations before either
// source, then reallocate both source buffers on consecutive draw submissions.
public partial class RenderTargetDependencyContract : Node
{
    NativeRenderHost renderer;
    RenderTextureContractHost host;
    U.Camera left, right;
    U.RenderTexture first, second;
    TextureRect display;
    int step = -1, observed = -1, checks;
    string output;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        GetWindow().Unfocusable = true;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--qa-output") output = args[i + 1];
        host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        first = new U.RenderTexture(128, 64, 16);
        second = new U.RenderTexture(128, 64, 16);
        first.Create(); second.Create();
        // Read here with GetImage, not only by the TextureRect: see TargetSkip.
        TargetSkip.Sampled(first); TargetSkip.Sampled(second);
        left = Camera("left red", 0, -30);
        right = Camera("right green", 1, 30);
        Quad(-30, Colors.Red); Quad(30, Colors.Green);
        display = new TextureRect { Size = new Vector2(1280, 720), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
        AddChild(display);
        RenderingServer.FramePostDraw += Rendered;
    }

    U.Camera Camera(string name, float depth, float x)
    {
        var camera = new U.GameObject(name).AddComponent<U.Camera>();
        camera.depth = depth; camera.backgroundColor = U.Color.clear;
        camera.targetTexture = first; camera.cullingMask = 1;
        camera.clearFlags = U.CameraClearFlags.Color;
        camera.orthographic = true; camera.orthographicSize = 4;
        camera.transform.position = new U.Vector3(x, 0, 0);
        return camera;
    }

    void Quad(float x, Color color) => host.AddChild(new MeshInstance3D
    {
        Mesh = new QuadMesh { Size = new Vector2(20, 20) },
        Position = new Vector3(x, 0, -5), Layers = (1u << 20) - 1,
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = color, CullMode = BaseMaterial3D.CullModeEnum.Disabled
        }
    });

    public override void _Process(double delta)
    {
        try
        {
            if (step >= 0 && observed != step)
            {
                RenderingServer.ForceDraw(); return;
            }
            if (++step == 192)
            {
                GD.Print($"RENDER_TARGET_DEPENDENCY_CONTRACT_PASS {checks}");
                GetTree().Quit(); return;
            }
            int phase = step / 24, offset = step % 24;
            left.enabled = right.enabled = true;
            left.targetTexture = right.targetTexture = phase == 1 ? second : phase == 2 ? null : first;
            left.rect = new U.Rect(0, 0, .25f + offset * .006f, 1);
            right.rect = new U.Rect(.75f, 0, .25f - offset * .004f, 1);
            if (phase == 4 && offset < 8) left.enabled = false;
            if (step == 120)
            {
                U.Object.DestroyImmediate(right.gameObject);
                right = Camera("replacement green", 1, 30);
                right.rect = new U.Rect(.75f, 0, .25f, 1);
            }
            if (step is 144 or 145)
            {
                left.enabled = right.enabled = false;
                if (step == 144) first.Release();
                // Leave a process-frame gap for the old target's queued free.
            }
            if (step == 168) second.Release();
            renderer.Flush();
            display.Visible = left.targetTexture != null;
            display.Texture = left.targetTexture?.godotTexture;
            // Explicit draws keep this opt-in test useful in occluded windows;
            // these observations make no claim about automatic frame timing.
            RenderingServer.ForceDraw();
        }
        catch (Exception error) { Fail(error); }
    }

    void Rendered()
    {
        if (step < 0 || step == observed || step >= 192) return;
        observed = step;
        // Allow four submissions to publish topology/visibility changes; this
        // fixture does not certify first-frame retarget latency. Check EVERY
        // subsequent resize, including after the release/free/recreation gap.
        // Continuous resizing within a binding has no additional grace period.
        if (step % 24 < 4 || step is >= 104 and < 108 or >= 146 and < 150) return;
        try
        {
            foreach (var camera in new[] { left, right })
            {
                if (!camera.isActiveAndEnabled) continue;
                bool screen = camera.targetTexture == null;
                using var image = screen ? renderer.CaptureScreen() : camera.targetTexture.godotTexture.GetImage();
                int x = Math.Clamp((int)((camera.rect.x + camera.rect.width / 2) * image.GetWidth()), 0, image.GetWidth() - 1);
                var color = image.GetPixel(x, image.GetHeight() / 2);
                bool red = camera == left;
                checks++;
                if (color.A < .98f || (red ? color.R < .98f || color.G > .01f : color.G < .98f || color.R > .01f))
                    throw new Exception($"step {step} {camera.name}: expected {(red ? "red" : "green")}, got {color}");
            }
            if (output != null && step is 23 or 47 or 71 or 167 or 191)
            {
                Directory.CreateDirectory(output);
                using var image = renderer.CaptureScreen();
                image.SavePng(Path.Combine(output, $"dependency-{step}.png"));
            }
        }
        catch (Exception error) { Fail(error); }
    }

    void Fail(Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }

    public override void _ExitTree()
    {
        RenderingServer.FramePostDraw -= Rendered;
        renderer?.Dispose(); U.RenderHost.Current = null;
    }
}
