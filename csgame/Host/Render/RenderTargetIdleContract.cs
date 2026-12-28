// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in native regression: a camera target keeps its pixels between requests.
public partial class RenderTargetIdleContract : Node
{
    NativeRenderHost renderer;
    U.Camera camera, unseen;
    U.RenderTexture first, second, unread;
    int frame, checks;
    bool done;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        first = new U.RenderTexture(32, 32, 0);
        second = new U.RenderTexture(32, 32, 0);
        unread = new U.RenderTexture(32, 32, 0);
        // Pixel reads these two; the third has no reader until one turns up.
        TargetSkip.Sampled(first); TargetSkip.Sampled(second);
        unseen = new U.GameObject("camera nothing shows").AddComponent<U.Camera>();
        unseen.targetTexture = unread; unseen.cullingMask = 0;
        unseen.clearFlags = U.CameraClearFlags.Color; unseen.backgroundColor = U.Color.red;
        camera = new U.GameObject("idle target camera").AddComponent<U.Camera>();
        camera.targetTexture = first; camera.cullingMask = 0;
        camera.clearFlags = U.CameraClearFlags.Color; camera.backgroundColor = U.Color.red;
    }
    // One observation per flush, after the canvas items it created have drawn
    // (deferred). macOS stops automatic draws for a covered no-focus window.
    public override void _Process(double delta)
    {
        renderer.Flush();
        Callable.From(() => { if (done) return; RenderingServer.ForceDraw(); Rendered(); }).CallDeferred();
    }
    void Check(bool condition, string reason)
    {
        checks++; if (!condition) throw new Exception(reason);
    }
    void Pixel(U.RenderTexture target, Color expected, string reason)
    {
        using var image = target.CaptureImage(); var actual = image.GetPixel(16, 16);
        Check(actual.IsEqualApprox(expected), $"{reason}: {actual}");
    }
    void Idle(U.RenderTexture target, string reason) =>
        Check(RenderingServer.ViewportGetUpdateMode(target.viewport.GetViewportRid()) == RenderingServer.ViewportUpdateMode.Disabled, reason);
    void Rendered()
    {
        try
        {
            switch (++frame)
            {
                case 4:
                    Pixel(first, Colors.Red, "Active camera writes red"); camera.enabled = false;
                    using (var image = unread.viewport.GetTexture().GetImage())
                        Check(image.GetPixel(16, 16).A == 0, "A target nothing reads is not rendered");
                    Idle(unread, "Unread target stops rendering");
                    TargetSkip.Sampled(unread); break;
                case 8:
                    Pixel(first, Colors.Red, "Disabled sole camera preserves its target");
                    Idle(first, "Idle target stops rendering");
                    Pixel(unread, Colors.Red, "A target renders once something reads it");
                    U.Object.DestroyImmediate(unseen.gameObject);
                    camera.enabled = true; camera.backgroundColor = U.Color.blue; break;
                case 12:
                    Pixel(first, Colors.Blue, "Reenabled camera replaces target pixels");
                    camera.targetTexture = second; camera.backgroundColor = U.Color.green; break;
                case 16:
                    Pixel(first, Colors.Blue, "Retargeting retains the old target");
                    Idle(first, "Retargeted old target stops rendering");
                    Pixel(second, Colors.Green, "Camera renders its new target");
                    camera.targetTexture = null; break;
                case 20:
                    Pixel(second, Colors.Green, "Screen retarget retains target pixels");
                    Idle(second, "Screen retarget stops old target rendering");
                    camera.targetTexture = first; camera.backgroundColor = U.Color.red; break;
                case 24:
                    Pixel(first, Colors.Red, "Camera can return to an idle target");
                    U.Object.DestroyImmediate(camera.gameObject); break;
                case 28:
                    Pixel(first, Colors.Red, "Destroyed sole camera preserves target pixels");
                    Idle(first, "Destroyed camera leaves target idle");
                    U.Graphics.Blit(first, second); break;
                case 32:
                    Pixel(second, Colors.Red, "Explicit Blit into idle target is retained");
                    using (var image = KatamariReroll.Host.Render.ViewportImage.Read(second.viewport))
                        Check(image.GetPixel(16, 16).IsEqualApprox(Colors.Red), "Blit also updates compositor pixels");
                    Idle(second, "Blit target stops rendering after the request");
                    GD.Print($"RENDER_TARGET_IDLE_CONTRACT_PASS {checks}"); done = true; GetTree().Quit(); break;
            }
        }
        catch (Exception error) { done = true; GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    public override void _ExitTree()
    {
        if (camera) U.Object.DestroyImmediate(camera.gameObject);
        first?.Release(); second?.Release(); unread?.Release(); renderer?.Dispose(); U.RenderHost.Current = null;
    }
}
