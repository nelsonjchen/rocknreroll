// SPDX-License-Identifier: MIT
using System.IO;
using System.Text.Json;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

/// Explicit native diagnostic: the katamari's PS2 shadow (GroundShadow) on a floor seen from above. The PS2
/// darkens whatever lies inside the cone; only the ball, the Prince and stuck props, drawn after it, stay lit.
/// Left: a ball that has sunk to half its radius, as in water. Right: one that rests on the floor. Both shadows
/// are filled discs. The right half of the floor has the tutorial room's own shader. A stuck prop's draw (reroll_no_shadow) on the left disc stays lit.
public partial class GroundShadowContract : Node3D
{
    const float Radius = 1, Apart = 2, Sunk = .5f;
    int frames;
    string directory;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++) if (args[i] is "--qa-output" or "--capture-title") directory = args[i + 1];
        if (directory == null) { GD.PushError("Diagnostic requires explicit ignored output via --qa-output"); GetTree().Quit(1); return; }
        AddChild(new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 4, Position = new(0, 10, 0), RotationDegrees = new(-90, 0, 0), Current = true });
        AddQuad(-3, 0, 0, 3); AddQuad(3, 0, 0, 3, "CustomTutorial");
        var stuck = AddQuad(-Apart, .01f, .3f, .15f);
        RenderingServer.InstanceGeometrySetShaderParameter(stuck.GetInstance(), "reroll_no_shadow", 1f);
        Ball("reroll_shadow_0", new(-Apart, Sunk, 0)); Ball("reroll_shadow_1", new(Apart, Radius, 0));
        RenderingServer.GlobalShaderParameterSet("reroll_shadow_layer", 1);
    }

    // As GroundShadow.Publish lays a ball out.
    static void Ball(string slot, Vector3 at) => RenderingServer.GlobalShaderParameterSet(slot, new Projection(
        new Vector4(at.X, at.Y, at.Z, Radius), new Vector4(GroundShadow.RingScale * Radius, at.Y - GroundShadow.ApexDepthScale * Radius, at.Y, 1), Vector4.Zero, Vector4.Zero));

    MeshInstance3D AddQuad(float x, float y, float z, float half, string shader = "Unlit/Texture")
    {
        var white = new U.Texture2D(1, 1); white.SetPixel(0, 0, U.Color.white); white.Apply();
        var mesh = new U.Mesh
        {
            vertices = new[] { new U.Vector3(x - half, y, z - half), new U.Vector3(x - half, y, z + half), new U.Vector3(x + half, y, z + half), new U.Vector3(x + half, y, z - half) },
            normals = new[] { U.Vector3.up, U.Vector3.up, U.Vector3.up, U.Vector3.up },
            uv = new[] { new U.Vector2(0, 0), new U.Vector2(0, 1), new U.Vector2(1, 1), new U.Vector2(1, 0) },
            triangles = new[] { 0, 1, 2, 0, 2, 3 },
        };
        var quad = new MeshInstance3D { Mesh = MeshBridge.Build(mesh), MaterialOverride = MaterialBridge.Material(new U.Material(U.Shader.Find(shader)) { mainTexture = white, color = shader == "CustomTutorial" ? U.Color.black : U.Color.white }) };
        AddChild(quad);
        return quad;
    }

    public override void _Process(double delta)
    {
        if (directory == null || ++frames < 10) return;
        var image = ViewportImage.Read(GetViewport());
        image.SavePng(Path.Combine(directory, "ground-shadow.png"));
        int w = image.GetWidth(), h = image.GetHeight();
        // Godot's -Z is up in the picture; Unity's +Z is Godot's -Z.
        float At(float x, float up) => image.GetPixel(w / 2 + (int)(x * h / 4), h / 2 - (int)(up * h / 4)).R;
        float lit = At(-.1f, 0), tutorial = At(.1f, 0);
        bool Dark(float value) => Mathf.Abs(value / lit - .726f) < .05f; // the PS2's 1 - 35/128
        bool Lit(float value) => value / lit > .98f;
        float sunkCentre = At(-Apart, 0), sunkRim = At(-Apart - .6f, 0), sunkOut = At(-Apart - .85f, 0), stuck = At(-Apart, .3f);
        float centre = At(Apart, 0), rim = At(Apart + .6f, 0), outside = At(Apart + .85f, 0);
        bool pass = lit > .2f && Mathf.Abs(tutorial - lit) < .02f && Dark(sunkCentre) && Dark(sunkRim) && Lit(sunkOut) && Lit(stuck) && Dark(centre) && Dark(rim) && Lit(outside);
        string result = JsonSerializer.Serialize(new { pass, lit, tutorial, sunkCentre, sunkRim, sunkOut, stuck, centre, rim, outside });
        File.WriteAllText(Path.Combine(directory, "ground-shadow-result.json"), result);
        GD.Print((pass ? "PASS " : "FAIL ") + result);
        GetTree().Quit(pass ? 0 : 1);
    }
}
