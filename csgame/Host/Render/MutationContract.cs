// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

/// Native synthetic fixture for the actual RID renderer update path.
public partial class MutationContract : Node2D
{
    SubViewport viewport;
    RendererBridge draw;
    U.MeshRenderer renderer;
    U.MeshFilter filter;
    U.Mesh quad, displaced;
    U.Material source;
    U.MaterialPropertyBlock block;
    readonly List<object> results = new();
    bool passed = true;
    int stage, frames;
    string directory;
    uint layer = 1;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--capture-title") directory = args[i + 1];
        if (directory == null || DisplayServer.GetName() == "headless") { GD.PushError("MutationContract requires native guarded capture and explicit output"); GetTree().Quit(1); return; }
        viewport = new SubViewport { Size = new Vector2I(128, 128), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always }; AddChild(viewport);
        viewport.AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black, TonemapMode = Godot.Environment.ToneMapper.Linear } });
        viewport.AddChild(new Camera3D { Position = new Vector3(0, 0, 3), Projection = Camera3D.ProjectionType.Orthogonal, Size = 2, CullMask = 1 });
        var go = new U.GameObject("live-renderer"); filter = go.AddComponent<U.MeshFilter>(); renderer = go.AddComponent<U.MeshRenderer>();
        source = new U.Material(U.Shader.Find("CustomStandardTransparent")) { color = U.Color.white }; source.SetFloat("_Cutoff", .5f); renderer.sharedMaterial = source;
        // Viewer-clockwise front faces, matching MeshBridge's source winding.
        U.Mesh Quad(float x) => new() { vertices = new[] { new U.Vector3(x-1,-1,0), new U.Vector3(x+1,-1,0), new U.Vector3(x+1,1,0), new U.Vector3(x-1,1,0) }, triangles = new[] { 0,2,1,0,3,2 } };
        quad = Quad(0); displaced = Quad(5);
        draw = new RendererBridge(renderer, viewport.FindWorld3D().Scenario);
        // Assign after renderer activation: initial null mesh must not lose the draw.
        filter.sharedMesh = quad;
    }
    public override void _Process(double delta)
    {
        if (directory == null || draw == null || ++frames % 3 != 0) return;
        string name;
        Func<Color, bool> accept;
        bool White(Color c) => c.R > .95f && c.G > .95f && c.B > .95f;
        bool Black(Color c) => c.R < .01f && c.G < .01f && c.B < .01f;
        switch (stage)
        {
            case 0: name = "late mesh assignment"; accept = White; break;
            case 1:
                name = "copied renderer property block"; block = new U.MaterialPropertyBlock(); block.SetFloat("_AlphaRatio", .25f); renderer.SetPropertyBlock(block); block.SetFloat("_AlphaRatio", 1);
                accept = c => c.R > .5f && c.R < .57f; break;
            case 2:
                name = "null clears block"; renderer.SetPropertyBlock(null); accept = White; break;
            case 3:
                name = "changed render layer"; layer = 2; accept = Black; break;
            case 4:
                name = "replaced mesh geometry"; layer = 1; filter.sharedMesh = displaced; accept = Black; break;
            case 5:
                name = "restored mesh geometry"; filter.sharedMesh = quad; accept = White; break;
            case 6:
                name = "null mesh hides renderer"; filter.sharedMesh = null; accept = Black; break;
            case 7:
                name = "rebind after null and material mutation"; filter.sharedMesh = quad; source.color = new U.Color(1,0,0,1); accept = c => c.R > .95f && c.G < .01f; break;
            case 8:
                name = "material slot replacement"; renderer.sharedMaterial = new U.Material(source) { color = new U.Color(0,1,0,1) }; accept = c => c.G > .95f && c.R < .01f; break;
            case 9:
                name = "forceRenderingOff"; renderer.forceRenderingOff = true; accept = Black; break;
            case 10:
                name = "visible again"; renderer.forceRenderingOff = false; accept = c => c.G > .95f && c.R < .01f; break;
            case 11:
                name="disabled mesh grows surface count";renderer.enabled=false;draw.Hide();
                var twoSurfaces=new ArrayMesh();var arrays=((ArrayMesh)quad.godotMesh).SurfaceGetArrays(0);
                twoSurfaces.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles,arrays);twoSurfaces.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles,arrays);
                filter.sharedMesh=new U.Mesh {godotMesh=twoSurfaces};renderer.sharedMaterials=new[]{renderer.sharedMaterial,renderer.sharedMaterial};accept=Black;break;
            case 12:
                name="re-enabled mesh rebinds all new surfaces";renderer.enabled=true;accept=c=>c.G>.95f && c.R<.01f;break;
            case 13:
                name="disabled null mesh clears publication cache";renderer.enabled=false;draw.Hide();filter.sharedMesh=null;accept=Black;break;
            case 14:
                name="late mesh after disabled null returns visible";filter.sharedMesh=quad;renderer.enabled=true;accept=c=>c.G>.95f && c.R<.01f;break;
            default: Finish(); return;
        }
        draw.Flush(layer); RenderingServer.ForceDraw();
        var image = KatamariReroll.Host.Render.ViewportImage.Read(viewport); var pixel = image.GetPixel(64,64); bool ok = accept(pixel); passed &= ok;
        results.Add(new { name, passed = ok, rgba = new[] { pixel.R, pixel.G, pixel.B, pixel.A } });
        AddChild(new TextureRect { Texture = ImageTexture.CreateFromImage(image), Position = new Vector2(stage % 8 * 128, stage / 8 * 128), Size = new Vector2(128,128) });
        stage++;
    }
    void Finish()
    {
        Directory.CreateDirectory(directory); RenderingServer.ForceDraw();
        KatamariReroll.Host.Render.ViewportImage.Read(GetViewport()).SavePng(Path.Combine(directory, "title.png"));
        File.WriteAllText(Path.Combine(directory, "mutation-contract.json"), JsonSerializer.Serialize(new { scope = "synthetic renderer mutation diagnostic; not retail gameplay acceptance", passed, cases = results }, new JsonSerializerOptions { WriteIndented = true }));
        draw.Dispose(); draw = null;
        GD.Print($"MUTATION_CONTRACT {(passed ? "PASS" : "FAIL")} {results.Count}"); GetTree().Quit(passed ? 0 : 1);
    }
}
