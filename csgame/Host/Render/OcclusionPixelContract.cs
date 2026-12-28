// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;
using PP = UnityEngine.PostProcessing;

namespace KatamariReroll.Host.Render;

/// The shade ambient occlusion puts where a floor meets a wall. REROLL moves each point one step of
/// its 16-bit depth towards the camera first, so the same fold is lighter when the camera sees far.
/// The tutorial's room gets none: GlobalManager skips its depth-normals mesh. What is stuck to the ball shades the ground under it.
public partial class OcclusionPixelContract : Node
{
    NativeRenderHost renderer;
    U.Camera camera;
    int frame;
    float near, far, tutorial, open;
    U.MeshRenderer fold;
    int? verdict; // told by the draw callback; quitting there ends the engine inside a draw

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        camera = new U.GameObject("camera").AddComponent<U.Camera>();
        camera.transform.position = new U.Vector3(0, 1, -4); camera.fieldOfView = 40; camera.farClipPlane = 100;
        camera.clearFlags = U.CameraClearFlags.Color; camera.backgroundColor = U.Color.black; camera.cullingMask = 1 << 8;
        var effects = camera.gameObject.AddComponent<PP.PostProcessingBehaviour>();
        effects.profile = U.ScriptableObject.CreateInstance<PP.PostProcessingProfile>();
        var settings = effects.profile.ambientOcclusion.settings; settings.intensity = .8f; settings.radius = .25f;
        effects.profile.ambientOcclusion.settings = settings; effects.profile.ambientOcclusion.enabled = true;
        Fold("CustomBackGround", 0);
        RenderingServer.FramePostDraw += Rendered;
    }
    // A floor and the wall behind it.
    void Fold(string shader, float x)
    {
        var go = new U.GameObject(shader) { layer = 8 }; go.transform.position = new U.Vector3(x, 0, 0);
        var texture = new U.Texture2D(1, 1); texture.SetPixel(0, 0, U.Color.white); texture.Apply();
        go.AddComponent<U.MeshFilter>().sharedMesh = new U.Mesh
        {
            vertices = new[] { new U.Vector3(-1, 0, -3), new U.Vector3(1, 0, -3), new U.Vector3(1, 0, 0), new U.Vector3(-1, 0, 0), new U.Vector3(-1, 3, 0), new U.Vector3(1, 3, 0) },
            uv = new U.Vector2[6], normals = new[] { U.Vector3.up, U.Vector3.up, U.Vector3.up, U.Vector3.up, U.Vector3.up, U.Vector3.up },
            triangles = new[] { 0, 3, 2, 0, 2, 1, 3, 4, 5, 3, 5, 2 },
        };
        fold = go.AddComponent<U.MeshRenderer>(); fold.sharedMaterial = new U.Material(U.Shader.Find(shader)) { mainTexture = texture, color = new U.Color(.7f, .7f, .7f, 1) };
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
        float darkest = 1;
        for (int y = image.GetHeight() / 4; y < image.GetHeight() * 7 / 8; y++)
        {
            float mean = 0; // over the noise
            for (int x = -32; x < 32; x++) mean += image.GetPixel(image.GetWidth() / 2 + x, y).R / 64;
            darkest = Math.Min(darkest, mean);
        }
        if (frame == 10) { near = darkest; camera.farClipPlane = 8000; return; }
        if (frame == 20) { far = darkest; fold.sharedMaterial = new U.Material(U.Shader.Find("CustomTutorial")) { mainTexture = fold.sharedMaterial.mainTexture, color = fold.sharedMaterial.color }; return; }
        if (frame == 30)
        {
            tutorial = darkest; camera.farClipPlane = 100;
            fold.sharedMaterial = new U.Material(U.Shader.Find("CustomBackGround")) { mainTexture = fold.sharedMaterial.mainTexture, color = fold.sharedMaterial.color }; return;
        }
        if (frame == 40) { open = Foot(image); Stuck(); return; }
        float under = Foot(image);
        bool ok = near is > .2f and < .6f && far > near + .05f && far < .69f && tutorial > .98f && open > .68f && under < open - .05f;
        if (!ok) GD.PushError($"The fold is {near:0.000} with 100 units in view and {far:0.000} with 8000, {tutorial:0.000} in the tutorial's room; without it they are 0.700, 0.700 and 1. The floor is {open:0.000}, and {under:0.000} at the foot of a stuck prop");
        GD.Print($"OCCLUSION_PIXEL_{(ok ? "PASS" : "FAIL")} fold {near:0.000} far {far:0.000} tutorial {tutorial:0.000} floor {open:0.000} under a stuck prop {under:0.000}"); verdict = ok ? 0 : 1;
    }
    // An upright board stuck to the ball, a hair above the middle of the floor.
    void Stuck()
    {
        var go = new U.GameObject("stuck") { layer = 8 }; go.transform.position = new U.Vector3(0, .01f, -.6f);
        go.AddComponent<U.MeshFilter>().sharedMesh = new U.Mesh
        {
            vertices = new[] { new U.Vector3(-.5f, 0, 0), new U.Vector3(.5f, 0, 0), new U.Vector3(.5f, .4f, 0), new U.Vector3(-.5f, .4f, 0) },
            uv = new U.Vector2[4], normals = new[] { U.Vector3.back, U.Vector3.back, U.Vector3.back, U.Vector3.back }, triangles = new[] { 0, 3, 2, 0, 2, 1 },
        };
        go.AddComponent<U.MeshRenderer>().sharedMaterial = new U.Material(U.Shader.Find("CustomStandardGet")) { mainTexture = fold.sharedMaterial.mainTexture };
    }
    // The floor just in front of that place.
    float Foot(Image image)
    {
        // The camera stands 1 above the floor and 4 in front of the wall, and sees 20 degrees down.
        int row = (int)(image.GetHeight() * (.5f + 1 / 3.34f / (2 * MathF.Tan(MathF.PI / 9))));
        float mean = 0;
        for (int y = -1; y <= 1; y++) for (int x = -32; x < 32; x++) mean += image.GetPixel(image.GetWidth() / 2 + x, row + y).R / 192;
        return mean;
    }
    public override void _ExitTree() { RenderingServer.FramePostDraw -= Rendered; renderer?.Dispose(); }
}
