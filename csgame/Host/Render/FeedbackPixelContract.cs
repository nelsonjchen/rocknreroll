// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Screen cameras stacked as in a mission (opaque game, half-transparent stripes, additive glow)
/// keep their light when the size-up zoom trail starts on the last one. The trail itself is held
/// at zero, so the picture must not change at all. Then a still picture under a real trail keeps its light
/// when the window changes size, as it does with the trail at zero. And when the engine draws only some of the
/// game's frames (another window covers this one), a trail that starts then does not darken it either.
public partial class FeedbackPixelContract : Node
{
    NativeRenderHost renderer;
    FeedbackEffect trail;
    U.Camera game;
    Color stripe, glow;
    int frame;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        game = Camera("game", 0, U.CameraClearFlags.Color, 8);
        Camera("stripes", 1, U.CameraClearFlags.Depth, 9);
        var top = Camera("HUD top", 2, U.CameraClearFlags.Depth, 10);
        Quad("stripe", 9, -2, "CustomStandardTransparent", new U.Color(0, 1, 0, .5f), .5f);
        Quad("glow", 10, 2, "CustomParticleAdd", U.Color.white, .5f);
        trail = top.gameObject.AddComponent<FeedbackEffect>(); trail.blend = 0; trail.enabled = false;
        RenderingServer.FramePostDraw += Rendered;
    }
    static U.Camera Camera(string name, float depth, U.CameraClearFlags clear, int layer)
    {
        var camera = new U.GameObject(name).AddComponent<U.Camera>();
        camera.transform.position = new U.Vector3(0, 0, -5);
        camera.orthographic = true; camera.orthographicSize = 3; camera.depth = depth; camera.clearFlags = clear;
        camera.backgroundColor = new U.Color(.4f, .3f, .2f, 1); camera.cullingMask = 1 << layer;
        return camera;
    }
    static void Quad(string name, int layer, float x, string shader, U.Color color, float textureAlpha)
    {
        var go = new U.GameObject(name) { layer = layer }; go.transform.position = new U.Vector3(x, 0, 0);
        var texture = new U.Texture2D(1, 1); texture.SetPixel(0, 0, new U.Color(1, 1, 1, shader == "CustomParticleAdd" ? textureAlpha : 1)); texture.Apply();
        var tint = shader == "CustomParticleAdd" ? new U.Color(.5f, .6f, .7f, 1) : U.Color.white;
        go.AddComponent<U.MeshFilter>().sharedMesh = new U.Mesh
        {
            vertices = new[] { new U.Vector3(-1, -1, 0), new U.Vector3(1, -1, 0), new U.Vector3(1, 1, 0), new U.Vector3(-1, 1, 0) },
            uv = new[] { U.Vector2.zero, new U.Vector2(1, 0), U.Vector2.one, new U.Vector2(0, 1) },
            normals = new[] { U.Vector3.back, U.Vector3.back, U.Vector3.back, U.Vector3.back },
            triangles = new[] { 0, 2, 1, 0, 3, 2 }, colors = new[] { tint, tint, tint, tint },
        };
        go.AddComponent<U.MeshRenderer>().sharedMaterial = new U.Material(U.Shader.Find(shader)) { mainTexture = texture, color = color };
    }
    int? verdict; // told by the draw callback; quitting there ends the engine inside a draw
    public override void _Process(double delta)
    {
        if (verdict is { } code) { GetTree().Quit(code); return; }
        if (resize is { } size) { resize = null; GetWindow().Size = size; }
        if (late >= 0) { Late(); return; }
        renderer.Flush();
        // As the engine draws a frame: once the canvas items that changed size are drawn anew, which is deferred.
        Callable.From(() => RenderingServer.ForceDraw()).CallDeferred();
    }
    // The window grows and shrinks again, with the trail off, at zero, and then the game's.
    float before, darkest; int width; bool resized; Vector2I? resize; string faults = "", all = "";
    void Resized(Image image)
    {
        float light = image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2).R;
        int part = (frame - 21) / 60, at = (frame - 21) % 60;
        bool grows = part % 2 == 0;
        if (at == 0) { trail.enabled = part >= 2; trail.blend = part < 4 ? 0 : .68f; }
        if (at == 10) { before = darkest = light; width = image.GetWidth(); resized = false; resize = GetWindow().Size * (grows ? 3 : 2) / (grows ? 2 : 3); }
        if (at > 10) { darkest = Math.Min(darkest, light); resized |= image.GetWidth() != width; }
        if (at > 10 && light < before - .012f) GD.Print($"trail {trail.blend}, {at - 10} drawn after the window changed: {light:0.000} of {before:0.000}");
        if (at != 59) return;
        if (!resized) throw new Exception("The window keeps its size");
        string what = $"trail {(trail.enabled ? $"{trail.blend}" : "off")}, the window {(grows ? "grows" : "shrinks")}: {before:0.000} -> {darkest:0.000}; ";
        all += what;
        if (darkest < before - .012f) faults += what;
        if (part < 5) return;
        if (faults != "") throw new Exception("The picture darkens when the window changes size: " + faults);
        late = 0;
    }
    // The trail starts while frames go undrawn: 0, its first three; 1, every other one; 2, as 1, and the others drawn
    // at once, before the canvas items' own deferred drawing, as a picture taken by a test is. The scene is brighter each
    // time, so a trail that still holds the picture of the time before darkens it too.
    int late = -1;
    void Late()
    {
        int part = late / 40, at = late++ % 40;
        RenderingServer.RenderLoopEnabled = false;
        if (part == 3)
        {
            RenderingServer.RenderLoopEnabled = true;
            if (faults != "") { GD.PushError("The picture darkens when the trail starts in a frame that is not drawn: " + faults); verdict = 1; }
            else { GD.Print($"FEEDBACK_PIXEL_PASS stripe {stripe}, glow {glow}; {all}"); verdict = 0; }
            return;
        }
        trail.enabled = at >= 10; trail.blend = .68f;
        float bright = .55f + .15f * part; game.backgroundColor = new U.Color(bright, bright, bright, 1);
        renderer.Flush();
        if (at == 10) { before = lastLight; darkest = 1; }
        bool draw = at < 10 || (part == 0 ? at > 12 : part == 1 ? at % 2 == 1 : at % 2 == 0);
        if (draw && part == 2 && at >= 10) RenderingServer.ForceDraw();
        else if (draw) Callable.From(() => RenderingServer.ForceDraw()).CallDeferred();
        if (at != 39) return;
        string what = $"frames undrawn {part}: {before:0.000} -> {darkest:0.000}; ";
        all += what; if (darkest < before - .012f) faults += what;
    }
    float lastLight;
    static bool Near(Color a, Color b, float by = .012f) => Math.Abs(a.R - b.R) < by && Math.Abs(a.G - b.G) < by && Math.Abs(a.B - b.B) < by;
    void Rendered()
    {
        try
        {
            if (verdict != null || ++frame % 10 != 0 && frame < 20) return;
            using var image = ViewportImage.Read(GetViewport());
            if (late >= 0) { lastLight = image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2).R; darkest = Math.Min(darkest, lastLight); return; }
            if (frame > 20) { Resized(image); return; }
            Color At(float x) => image.GetPixel((int)((x / (3f * image.GetWidth() / image.GetHeight()) + 1) * .5f * image.GetWidth()), image.GetHeight() / 2);
            Color background = At(0), nowStripe = At(-2), nowGlow = At(2);
            if (frame == 10)
            {
                stripe = nowStripe; glow = nowGlow;
                if (Near(stripe, background, .05f) || Near(glow, background, .05f)) throw new Exception($"The stripe {stripe} and the glow {glow} must show over {background}");
                trail.enabled = true; return;
            }
            string seen = $"stripe {stripe} -> {nowStripe}, glow {glow} -> {nowGlow}";
            if (!Near(stripe, nowStripe)) throw new Exception("A half-transparent layer changes when the zoom trail starts: " + seen);
            if (!Near(glow, nowGlow)) throw new Exception("An additive layer changes when the zoom trail starts: " + seen);
        }
        catch (Exception e) { GD.PushError(e.ToString()); verdict = 1; }
    }
    public override void _ExitTree() { RenderingServer.FramePostDraw -= Rendered; renderer?.Dispose(); }
}
