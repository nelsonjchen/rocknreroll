// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in native regression: a screen camera under an opaque one over the whole screen is not drawn, and is there, as it
// is now and not as it was, in the very frame it can be seen again.
public partial class CoveredCameraContract : Node
{
    NativeRenderHost renderer;
    U.Camera under, cover, above;
    CameraCallbackReceiver reader;
    FeedbackEffect trail;
    U.RenderTexture copy;
    int frame, checks;
    bool done;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        under = Camera("under camera", -1, U.CameraClearFlags.Skybox, U.Color.red);
        cover = Camera("cover camera", 0, U.CameraClearFlags.Color, U.Color.blue);
        above = Camera("above camera", 1, U.CameraClearFlags.Depth, U.Color.green);
    }
    static U.Camera Camera(string name, float depth, U.CameraClearFlags clear, U.Color color)
    {
        var camera = new U.GameObject(name).AddComponent<U.Camera>();
        camera.depth = depth; camera.cullingMask = 0; camera.clearFlags = clear; camera.backgroundColor = color; return camera;
    }
    public override void _Process(double delta)
    {
        renderer.Flush();
        Callable.From(() => { if (done) return; RenderingServer.ForceDraw(); Rendered(); }).CallDeferred();
    }
    void Check(bool condition, string reason) { checks++; if (!condition) throw new Exception($"{reason} (frame {frame})"); }
    void Shown(Color left, Color right, string reason)
    {
        using var image = ViewportImage.Read(GetWindow());
        foreach (bool side in new[] { false, true })
        {
            var pixel = image.GetPixel(image.GetWidth() * (side ? 3 : 1) / 4, image.GetHeight() / 2); var want = side ? right : left;
            Check(Math.Abs(pixel.R - want.R) + Math.Abs(pixel.G - want.G) + Math.Abs(pixel.B - want.B) < .02f, $"{reason}: {pixel}");
        }
    }
    bool Drawn(U.Camera camera) => RenderingServer.ViewportGetUpdateMode(
        ((SubViewport)GetTree().Root.FindChild("Camera " + camera.name, true, false)).GetViewportRid()) != RenderingServer.ViewportUpdateMode.Disabled;
    void Rendered()
    {
        try
        {
            switch (++frame)
            {
                case 2: Check(Drawn(under), "Both draw at first"); break;
                case 8:
                    Shown(Colors.Blue, Colors.Blue, "The cover fills the screen"); Check(!Drawn(under) && Drawn(cover) && Drawn(above), "Only the covered camera is skipped");
                    under.backgroundColor = U.Color.green; cover.enabled = false; break;
                case 9: Shown(Colors.Green, Colors.Green, "The camera below as it is now, in the frame the cover goes"); cover.enabled = true; break;
                case 10: Shown(Colors.Blue, Colors.Blue, "The cover is back"); break;
                case 16: Check(!Drawn(under), "Skipped again"); under.backgroundColor = U.Color.red; cover.rect = new U.Rect(0, 0, .5f, 1); break;
                case 17: Shown(Colors.Blue, Colors.Red, "A cover over half the screen covers nothing"); break;
                case 24: Check(Drawn(under), "Drawn beside half a cover"); cover.rect = new U.Rect(0, 0, 1, 1); break;
                case 32: Check(!Drawn(under), "Skipped under the whole cover"); cover.clearFlags = U.CameraClearFlags.Depth; break;
                case 33: Shown(Colors.Red, Colors.Red, "A cover that no longer clears shows what is below"); cover.clearFlags = U.CameraClearFlags.Color; break;
                case 42: Check(!Drawn(under), "Skipped before the resize"); GetWindow().Size = new Vector2I(1000, 700); break;
                case 44: Shown(Colors.Blue, Colors.Blue, "Covered at the new size");
                    // A script that copies the covered camera's image, and one below the cover that builds on what lies under it.
                    copy = new U.RenderTexture(16, 16, 0); reader = under.gameObject.AddComponent<CameraCallbackReceiver>(); break;
                case 52: under.backgroundColor = U.Color.green; reader.Post = () => { reader.Post = null; U.Graphics.Blit(null, copy); }; break;
                case 54:
                    using (var copied = copy.CaptureImage()) Check(copied.GetPixel(8, 8).G > .95f, $"A covered camera's image is copied as it is now, not as it was: {copied.GetPixel(8, 8)}");
                    U.Object.DestroyImmediate(under.gameObject); under = Camera("lower camera", -1, U.CameraClearFlags.Color, U.Color.red);
                    trail = Camera("trail camera", -.5f, U.CameraClearFlags.Depth, U.Color.green).gameObject.AddComponent<FeedbackEffect>(); trail.blend = .5f; break;
                case 64: under.backgroundColor = U.Color.green; break;
                case 84: cover.enabled = false; break;
                case 85: Shown(Colors.Green, Colors.Green, "A trail under the cover follows the camera below it"); cover.enabled = true; U.Object.DestroyImmediate(trail.gameObject); break;
                case 95: Check(!Drawn(under), "Skipped before the cover is destroyed"); under.backgroundColor = U.Color.red; U.Object.DestroyImmediate(cover.gameObject); break;
                case 96:
                    Shown(Colors.Red, Colors.Red, "The cover destroyed after a resize");
                    GD.Print($"COVERED_CAMERA_CONTRACT_PASS {checks}"); done = true; GetTree().Quit(); break;
            }
        }
        catch (Exception error) { done = true; GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
