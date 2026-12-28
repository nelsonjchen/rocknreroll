// SPDX-License-Identifier: MIT
using System.IO;
using System.Text.Json;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

/// Explicit native diagnostic: the recovered KatamariShadow program over a
/// white background. A texel with red 1 darkens by the 0.502 tint alpha; red 0
/// is discarded and leaves the background. Godot blends in linear space where
/// Unity's gamma-space project blended sRGB values, so the darkened texel reads
/// about 0.734 here instead of Unity's 0.498 (known approximation).
public partial class ShadowContract : Node3D
{
    int frames;
    string directory;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++) if (args[i] is "--qa-output" or "--capture-title") directory = args[i + 1];
        if (directory == null) { GD.PushError("Diagnostic requires explicit ignored output via --qa-output"); GetTree().Quit(1); return; }
        AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.White } });
        // Unity camera at the origin looking +Z maps to a Godot camera looking -Z.
        AddChild(new Camera3D { Transform = MeshBridge.Transform(U.Matrix4x4.identity), Fov = 60, Current = true });
        U.Material Shadow(float red)
        {
            var tex = new U.Texture2D(1, 1); tex.SetPixel(0, 0, new U.Color(red, red, red, 1)); tex.Apply();
            return new U.Material(U.Shader.Find("KatamariShadow")) { mainTexture = tex, color = new U.Color(0, 0, 0, 0.502f) };
        }
        AddTriangle(-1.5f, new[] { 0, 1, 2 }, Shadow(1));
        AddTriangle(1.5f, new[] { 0, 1, 2 }, Shadow(0));
    }

    void AddTriangle(float x, int[] triangles, U.Material material)
    {
        var mesh = new U.Mesh
        {
            vertices = new[] { new U.Vector3(x - 1, -1, 5), new U.Vector3(x, 1, 5), new U.Vector3(x + 1, -1, 5) },
            uv = new[] { new U.Vector2(0, 0), new U.Vector2(.5f, 1), new U.Vector2(1, 0) },
            triangles = triangles,
        };
        AddChild(new MeshInstance3D { Mesh = MeshBridge.Build(mesh), MaterialOverride = MaterialBridge.Material(material) });
    }

    public override void _Process(double delta)
    {
        if (directory == null || ++frames < 10) return;
        var image = KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
        image.SavePng(Path.Combine(directory, "shadow.png"));
        int w = image.GetWidth(), h = image.GetHeight();
        // Triangle centroids project left and right of centre.
        var front = image.GetPixel(w / 2 - (int)(w * .17f), h / 2 + h / 20);
        var reversed = image.GetPixel(w / 2 + (int)(w * .17f), h / 2 + h / 20);
        float linearBlend = new Color(1 - .502f, 0, 0).LinearToSrgb().R;
        bool pass = Mathf.Abs(front.R - linearBlend) < .05f && reversed.R > .95f;
        File.WriteAllText(Path.Combine(directory, "shadow-result.json"), JsonSerializer.Serialize(new { pass, front = front.ToString(), reversed = reversed.ToString() }));
        GetTree().Quit(pass ? 0 : 1);
    }
}
