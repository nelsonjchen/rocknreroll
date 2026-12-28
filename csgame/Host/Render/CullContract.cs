// SPDX-License-Identifier: MIT
using System.IO;
using System.Text.Json;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

/// Explicit native diagnostic: Unity-convention triangles through MeshBridge.
/// The Unity camera looks down +Z; a triangle clockwise as seen from it is a
/// Unity front face and must stay visible after conversion, while the same
/// triangle with reversed winding must be culled by a back-culling material.
public partial class CullContract : Node3D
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
        AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black } });
        // Unity camera at the origin looking +Z maps to a Godot camera looking -Z.
        AddChild(new Camera3D { Transform = MeshBridge.Transform(U.Matrix4x4.identity), Fov = 60, Current = true });
        var tex = new U.Texture2D(1, 1); tex.SetPixel(0, 0, U.Color.white); tex.Apply();
        var material = new U.Material(U.Shader.Find("Unlit/Texture")) { mainTexture = tex };
        material.SetFloat("_Cull", 2);
        // Viewer-clockwise in Unity screen space: bottom-left, top, bottom-right.
        AddTriangle(-1.5f, new[] { 0, 1, 2 }, material);
        AddTriangle(1.5f, new[] { 0, 2, 1 }, material);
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
        image.SavePng(Path.Combine(directory, "cull.png"));
        int w = image.GetWidth(), h = image.GetHeight();
        // Triangle centroids project left and right of centre.
        var front = image.GetPixel(w / 2 - (int)(w * .17f), h / 2 + h / 20);
        var reversed = image.GetPixel(w / 2 + (int)(w * .17f), h / 2 + h / 20);
        bool pass = front.R > .9f && reversed.R < .1f;
        File.WriteAllText(Path.Combine(directory, "cull-result.json"), JsonSerializer.Serialize(new { pass, front = front.ToString(), reversed = reversed.ToString() }));
        GetTree().Quit(pass ? 0 : 1);
    }
}
