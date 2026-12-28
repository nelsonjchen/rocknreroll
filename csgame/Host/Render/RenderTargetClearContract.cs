// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in native GPU regression for cameras sharing a RenderTexture, as in pause.
public partial class RenderTargetClearContract : Node
{
    NativeRenderHost renderer;
    U.Camera lower, upper;
    U.RenderTexture shared, other;
    int frame, checks;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        shared = new U.RenderTexture(64, 64, 16);
        other = new U.RenderTexture(64, 64, 16);
        // The checks read the targets the way a material does: nothing else
        // tells the host that they are looked at (TargetSkip).
        TargetSkip.Sampled(shared); TargetSkip.Sampled(other);
        lower = Camera("earlier red", 0, U.Color.red, shared);
        upper = Camera("later transparent clear", 1, U.Color.clear, shared);
        Camera("independent green", -1, U.Color.green, other);
        RenderingServer.FramePostDraw += Rendered;
    }

    static U.Camera Camera(string name, float depth, U.Color color, U.RenderTexture target)
    {
        var camera = new U.GameObject(name).AddComponent<U.Camera>();
        camera.depth = depth; camera.backgroundColor = color; camera.targetTexture = target;
        camera.clearFlags = U.CameraClearFlags.Color; camera.cullingMask = 0;
        return camera;
    }
    public override void _Process(double delta)
    {
        renderer.Flush();
        // macOS can stop automatic draws for an occluded no-focus window.
        RenderingServer.ForceDraw();
    }
    void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
    void Transparent(U.RenderTexture texture, string why)
    {
        using var image = texture.godotTexture.GetImage();
        Check(image.GetPixel(2, 2).A < .01f, why);
    }
    void Red(string why)
    {
        using var image = shared.godotTexture.GetImage(); var color = image.GetPixel(2, 2);
        Check(color.R > .98f && color.G < .01f && color.A > .98f, why);
    }
    void Rendered()
    {
        try
        {
            if (++frame % 8 != 0) return;
            switch (frame)
            {
                case 8:
                    Transparent(shared, "Color clear replaces earlier pixels including alpha");
                    // An unrendered target is transparent too.
                    using (var image = other.godotTexture.GetImage())
                        Check(image.GetPixel(2, 2).G > .98f, "The targets render from the start");
                    upper.clearFlags = U.CameraClearFlags.Depth; break;
                case 16:
                    Red("Depth retains earlier colour"); upper.clearFlags = U.CameraClearFlags.Nothing; break;
                case 24:
                    Red("Nothing retains earlier colour"); upper.clearFlags = U.CameraClearFlags.Color;
                    upper.backgroundColor = U.Color.blue; break;
                case 32:
                    using (var image = shared.godotTexture.GetImage())
                    {
                        var color = image.GetPixel(2, 2);
                        Check(color.B > .98f && color.R < .01f && color.A > .98f, "Opaque Color replaces earlier colour");
                    }
                    upper.backgroundColor = U.Color.clear; upper.enabled = false; break;
                case 40:
                    Red("Disabled camera contributes no clear"); upper.enabled = true; break;
                case 48:
                    Transparent(shared, "Reenabled camera clears again");
                    upper.rect = new U.Rect(.5f, 0, .5f, 1); break;
                case 56:
                    Red("Clear preserves pixels outside camera rectangle");
                    using (var image = shared.godotTexture.GetImage())
                        Check(image.GetPixel(62, 2).A < .01f, "Clear replaces pixels inside camera rectangle");
                    upper.rect = new U.Rect(0, 0, 1, 1); shared.Release(); break;
                case 64:
                    Transparent(shared, "Release/recreate retains a valid camera clear");
                    upper.targetTexture = other; break;
                case 72:
                    Red("Retargeting removes clear from old target");
                    Transparent(other, "Retargeting clears the new target after its earlier camera");
                    upper.targetTexture = shared; break;
                case 80:
                    Transparent(shared, "Returning to earlier target restores clear/output sibling order");
                    using (var image = other.godotTexture.GetImage())
                    {
                        var color = image.GetPixel(2, 2);
                        Check(color.G > .98f && color.R < .01f && color.A > .98f, "Separate target remains green");
                    }
                    upper.targetTexture = null; break;
                case 88:
                    Red("Screen camera leaves no clear in previous target"); upper.targetTexture = shared; break;
                case 96:
                    Transparent(shared, "Returning from screen restores target clear");
                    U.Object.DestroyImmediate(upper.gameObject); break;
                case 104:
                    Red("Destroyed camera retires its clear");
                    GD.Print($"RENDER_TARGET_CLEAR_CONTRACT_PASS {checks}"); GetTree().Quit(); break;
            }
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    public override void _ExitTree()
    {
        RenderingServer.FramePostDraw -= Rendered;
        renderer?.Dispose(); U.RenderHost.Current = null;
    }
}
