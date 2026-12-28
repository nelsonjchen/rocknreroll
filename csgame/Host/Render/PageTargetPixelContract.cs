// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// A page that is itself drawn into a render texture and shows others, as the Collection's item page does with its 21
/// pictures: a picture is there in the frame that first shows it, and follows its camera in the same frame.
public partial class PageTargetPixelContract : Node
{
    NativeRenderHost renderer;
    U.Camera thing;
    U.RenderTexture page;
    UI.RawImage picture;
    int frame, failures;
    bool done;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        var item = new U.RenderTexture(64, 64, 0) { name = "item" };
        thing = Camera("item camera", item, U.Color.red, 0, 0);
        page = new U.RenderTexture(256, 256, 0) { name = "page" };
        picture = Show(Camera("page camera", page, U.Color.black, 0, 8), item);
        picture.color = new U.Color(1, 1, 1, 0);
        Show(Camera("screen camera", null, U.Color.black, 1, 9), page);
    }
    static U.Camera Camera(string name, U.RenderTexture target, U.Color clear, float depth, int layer)
    {
        var camera = new U.GameObject(name) { layer = layer }.AddComponent<U.Camera>();
        camera.targetTexture = target; camera.clearFlags = U.CameraClearFlags.Color; camera.backgroundColor = clear;
        camera.cullingMask = layer == 0 ? 0 : 1 << layer; camera.depth = depth;
        return camera;
    }
    static UI.RawImage Show(U.Camera camera, U.RenderTexture texture)
    {
        var canvas = new U.GameObject("canvas", true) { layer = camera.gameObject.layer }.AddComponent<U.Canvas>();
        canvas.renderMode = U.RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 10;
        var go = new U.GameObject("picture", true) { layer = camera.gameObject.layer }; go.transform.SetParent(canvas.transform, false);
        ((U.RectTransform)go.transform).sizeDelta = new U.Vector2(4000, 4000);
        var image = go.AddComponent<UI.RawImage>(); image.texture = texture;
        return image;
    }
    public override void _Process(double delta)
    {
        if (done) return;
        frame++;
        if (frame == 10) picture.color = U.Color.white;
        if (frame == 20) thing.backgroundColor = U.Color.green;
        if (frame == 30) picture.color = new U.Color(1, 1, 1, 0);
        if (frame == 40) { picture.color = U.Color.white; thing.backgroundColor = U.Color.blue; }
        renderer.Flush();
        // Drawn after the canvases, as in play. macOS stops automatic draws for a covered window.
        Callable.From(() => { RenderingServer.ForceDraw(); Look(); }).CallDeferred();
    }
    void Look()
    {
        void Wants(Color colour, string what)
        {
            using var image = page.viewport.GetTexture().GetImage();
            var seen = image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2);
            bool right = Math.Abs(seen.R - colour.R) + Math.Abs(seen.G - colour.G) + Math.Abs(seen.B - colour.B) < .05f;
            if (!right) failures++;
            GD.Print($"{(right ? "  ok " : "  NOT ")}{what}: {seen}");
        }
        if (frame == 10) Wants(Colors.Red, "the first frame that shows the picture");
        if (frame == 11) Wants(Colors.Red, "the second");
        if (frame == 20) Wants(new Color(0, 1, 0), "the frame in which its thing changes");
        if (frame == 40) Wants(Colors.Blue, "the frame that shows it again, with another thing");
        if (frame < 45) return;
        done = true;
        GD.Print(failures == 0 ? "PAGE_TARGET_PIXEL_PASS" : "PAGE_TARGET_PIXEL_FAIL"); GetTree().Quit(failures == 0 ? 0 : 1);
    }
    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
