// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

// Opt-in native regression: a camera's canvas that holds nothing is not drawn, and what appears on it shows in that very frame.
public partial class EmptyCanvasContract : Node
{
    NativeRenderHost renderer;
    readonly U.GameObject[] images = new U.GameObject[2];
    int frame, checks;
    bool done;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        var back = new U.GameObject("back camera").AddComponent<U.Camera>();
        back.depth = -1; back.cullingMask = 0; back.clearFlags = U.CameraClearFlags.Color; back.backgroundColor = U.Color.red;
        // One camera with nothing but its canvas (shown without a 3D pass), and one that also sees a layer in use.
        for (int i = 0; i < 2; i++)
        {
            int layer = 20 + i;
            var camera = new U.GameObject(i == 0 ? "flat camera" : "solid camera").AddComponent<U.Camera>();
            camera.depth = i; camera.cullingMask = 1 << layer; camera.clearFlags = U.CameraClearFlags.Depth;
            if (i == 1) { var cube = U.GameObject.CreatePrimitive(U.PrimitiveType.Cube); cube.layer = layer; cube.transform.position = new U.Vector3(0, 0, -50); }
            var root = new U.GameObject("canvas " + i, true) { layer = layer };
            var canvas = root.AddComponent<U.Canvas>(); canvas.renderMode = U.RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 10;
            var go = images[i] = new U.GameObject("image", true) { layer = layer }; go.transform.SetParent(root.transform, false);
            var rect = (U.RectTransform)go.transform; rect.sizeDelta = new U.Vector2(200, 200); rect.anchoredPosition = new U.Vector2(i == 0 ? -200 : 200, 0);
            go.AddComponent<UI.Image>().color = U.Color.green; go.SetActive(false);
        }
    }
    public override void _Process(double delta)
    {
        renderer.Flush();
        Callable.From(() => { if (done) return; RenderingServer.ForceDraw(); Rendered(); }).CallDeferred();
    }
    void Check(bool condition, string reason) { checks++; if (!condition) throw new Exception($"{reason} (frame {frame})"); }
    void Shown(bool first, bool second, string reason)
    {
        using var image = ViewportImage.Read(GetWindow());
        for (int i = 0; i < 2; i++)
        {
            float unit = image.GetWidth() / (float)renderer.ScreenWidth;
            var pixel = image.GetPixel((int)(image.GetWidth() / 2 + (i == 0 ? -200 : 200) * unit), image.GetHeight() / 2);
            var want = (i == 0 ? first : second) ? Colors.Green : Colors.Red;
            Check(Math.Abs(pixel.R - want.R) + Math.Abs(pixel.G - want.G) + Math.Abs(pixel.B - want.B) < .02f, $"{reason}: camera {i} shows {pixel}");
        }
    }
    void Drawn(bool first, bool second, string reason)
    {
        for (int i = 0; i < 2; i++)
        {
            var plane = (SubViewport)GetTree().Root.FindChild(i == 0 ? "Canvas flat camera" : "Canvas solid camera", true, false);
            bool drawn = RenderingServer.ViewportGetUpdateMode(plane.GetViewportRid()) != RenderingServer.ViewportUpdateMode.Disabled;
            Check(drawn == (i == 0 ? first : second), $"{reason}: canvas {i} drawn {drawn}");
        }
    }
    void Set(bool first, bool second) { images[0].SetActive(first); images[1].SetActive(second); }
    void Rendered()
    {
        try
        {
            switch (++frame)
            {
                case 8: Shown(false, false, "Nothing on the canvases"); Drawn(false, false, "Empty canvases are skipped"); Set(true, true); break;
                case 9: Shown(true, true, "What appears is seen in that frame"); Drawn(true, true, "Filled canvases are drawn"); Set(false, true); break;
                case 10: Shown(false, true, "What goes is gone in that frame"); break;
                case 11: Drawn(false, true, "Only the emptied canvas is skipped"); Set(true, false); break;
                case 12: Shown(true, false, "One comes as the other goes"); break;
                case 13: Set(false, false); break;
                case 18: Drawn(false, false, "Both skipped again"); GetWindow().Size = new Vector2I(1000, 700); break;
                case 19: case 20: case 21: Shown(false, false, "Resized while empty"); break;
                case 24: Drawn(false, false, "Skipped at the new size"); GetWindow().Size = new Vector2I(1280, 720); Set(true, true); break;
                case 26: Shown(true, true, "Filled as the window changed"); Set(false, false); break;
                case 30:
                    Shown(false, false, "Empty at the end");
                    GD.Print($"EMPTY_CANVAS_CONTRACT_PASS {checks}"); done = true; GetTree().Quit(); break;
            }
        }
        catch (Exception error) { done = true; GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
