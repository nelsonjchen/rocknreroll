// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// Interface pictures, and the Collection's things, the game draws into a render texture that another canvas then shows by its alpha.
public partial class CustomUiPixelContract : Node
{
    NativeRenderHost renderer;
    U.Camera first;
    int frame, layer = 8;
    bool failed;
    int? verdict; // told by the draw callback; quitting there ends the engine inside a draw

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        // The King's face and the Royal Rainbow: CustomUI into a texture cleared to nothing. Alpha counts once.
        var target = Target("RenderUI");
        var picture = Picture<UI.Image>(Canvas("picture", target, default, 0));
        picture.material = new U.Material(U.Shader.Find("CustomUI")); picture.color = new U.Color(1, 1, 1, .5f);
        var shown = Canvas("shown", null, Gray(.3f), 1); first = shown.worldCamera;
        Picture<UI.RawImage>(shown).texture = target;
        RenderingServer.FramePostDraw += Rendered;
    }
    // The Collection's item page: opaque, with a half-transparent white picture, shown over another camera's colour.
    void Page()
    {
        first.enabled = false;
        var scene = U.SceneManagement.SceneManager.CreateScene("UI_Collection_Mono");
        var target = Target("MainScreen");
        var page = Canvas("page", target, default, 0); var shown = Canvas("shown page", null, Gray(.4f), 1);
        foreach (var go in new[] { page.gameObject, page.worldCamera.gameObject, shown.gameObject, shown.worldCamera.gameObject })
            U.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
        Picture<UI.Image>(page).color = Gray(.2f);
        Picture<UI.Image>(page).color = new U.Color(1, 1, 1, .5f);
        Picture<UI.RawImage>(shown).texture = target;
    }
    U.RenderTexture things;
    // The Collection's things: REROLL's see-through materials scale alpha by itself, as its interface does.
    void Things()
    {
        things = Target("things");
        var camera = new U.GameObject("things camera").AddComponent<U.Camera>();
        camera.targetTexture = things; camera.clearFlags = U.CameraClearFlags.Color; camera.backgroundColor = default;
        camera.cullingMask = 1; camera.orthographic = true; camera.orthographicSize = 1; camera.transform.position = new U.Vector3(0, 0, -5);
        U.Texture2D White(float alpha)
        {
            using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8); image.Fill(new Color(1, 1, 1, alpha));
            return U.Texture2D.FromGodot("white", ImageTexture.CreateFromImage(image));
        }
        void Quad(string shader, float alpha, float left, float right, float near)
        {
            var source = new U.Material(U.Shader.Find(shader)) { mainTexture = White(alpha) }; source.SetFloat("_Cutoff", 0);
            var thing = new U.GameObject("thing"); thing.transform.position = new U.Vector3(0, 0, -near);
            thing.AddComponent<U.MeshFilter>().sharedMesh = new U.Mesh { vertices = new[] { new U.Vector3(left, -1, 0), new U.Vector3(right, -1, 0), new U.Vector3(right, 1, 0), new U.Vector3(left, 1, 0) },
                normals = new[] { U.Vector3.back, U.Vector3.back, U.Vector3.back, U.Vector3.back }, uv = new U.Vector2[4], triangles = new[] { 0, 2, 1, 0, 3, 2 } };
            thing.AddComponent<U.MeshRenderer>().sharedMaterial = source;
        }
        // From left to right: one see-through layer, one over a solid thing, one over another.
        Quad("NiceCollectionMono", 1, -.33f, .33f, 0); Quad("NiceCollectionMonoTransparent", .5f, .33f, 1, 0);
        Quad("NiceCollectionMonoTransparent", .5f, -1, 1, 1);
    }
    // Told to keep rendering: this scene's canvases draw after the frame's targets are chosen.
    static U.RenderTexture Target(string name) { var target = new U.RenderTexture(256, 256, 0) { name = name }; TargetSkip.Sampled(target); return target; }
    static U.Color Gray(float linear) { float v = U.Mathf.LinearToGammaSpace(linear); return new U.Color(v, v, v, 1); }
    U.Canvas Canvas(string name, U.RenderTexture target, U.Color clear, float depth)
    {
        var camera = new U.GameObject(name + " camera").AddComponent<U.Camera>();
        camera.targetTexture = target; camera.clearFlags = U.CameraClearFlags.Color; camera.backgroundColor = clear;
        camera.cullingMask = 1 << layer; camera.depth = depth;
        var root = new U.GameObject(name + " canvas", true) { layer = layer++ };
        var canvas = root.AddComponent<U.Canvas>(); canvas.renderMode = U.RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 10;
        return canvas;
    }
    static T Picture<T>(U.Canvas canvas) where T : UI.Graphic
    {
        var go = new U.GameObject("picture", true) { layer = canvas.gameObject.layer }; go.transform.SetParent(canvas.transform, false);
        ((U.RectTransform)go.transform).sizeDelta = new U.Vector2(4000, 4000);
        return go.AddComponent<T>();
    }
    public override void _Process(double delta)
    {
        if (verdict is { } code) { GetTree().Quit(code); return; }
        renderer.Flush(); RenderingServer.ForceDraw();
    }
    void Rendered()
    {
        if (verdict != null || ++frame % 10 != 0) return;
        using var image = ViewportImage.Read(GetViewport());
        float seen = image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2).SrgbToLinear().R;
        void Near(float expected, string what)
        {
            if (Math.Abs(seen - expected) < .015f) { GD.Print($"{what} {seen:0.000}"); return; }
            GD.PushError($"{what} must give {expected}, not {seen:0.000}"); failed = true;
        }
        if (frame == 10) { Near(.65f, "CustomUI, half-transparent white over 0.3"); Page(); return; }
        // UI/Default scales alpha by itself: the page keeps .5 * .5 + .5 = .75 of itself, and .25 of what is behind shows.
        if (frame == 20) { Near(.75f * .6f + .25f * .4f, "The item page, half-transparent white on 0.2 over 0.4"); Things(); return; }
        using var made = things.viewport.GetTexture().GetImage();
        float Alpha(float x) => made.GetPixel((int)(x * made.GetWidth()), made.GetHeight() / 2).A;
        seen = Alpha(.17f); Near(.25f, "Alpha of a half-transparent thing");
        seen = Alpha(.5f); Near(.75f, "Alpha of a half-transparent thing over a solid one");
        // REROLL leaves .375 here; the second pass takes only the nearest layer's part away.
        seen = Alpha(.83f); Near(.5f, "Alpha of a half-transparent thing over another");
        if (!failed) GD.Print("CUSTOM_UI_PIXEL_PASS"); verdict = failed ? 1 : 0;
    }
    public override void _ExitTree() { RenderingServer.FramePostDraw -= Rendered; renderer?.Dispose(); }
}
