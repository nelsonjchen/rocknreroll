using System;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The King's talk hands a mission's surfaces to the renderer without drawing
/// them: a draw waits for a shader that is still compiling, which froze the talk
/// for seconds with an empty shader cache. Headless, authored fixture objects:
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/held_pipelines_contract.tscn
/// - While the talk runs, everything is submitted and nothing is drawn.
/// - When the load begins, all of it is drawn in one frame and released in the next.
/// - A talk cut short submits and draws the rest at once.
/// - Without a load to wait for, each object is still drawn right after it is submitted.
/// - A mission's scene without a camera takes the game camera's sample count, before GameMain is there to ask;
///   a scene that has cameras, like UI_HUD, keeps theirs.
public partial class HeldPipelinesContract : Node
{
    static readonly string[] Shaders = { "Unlit/Texture", "CustomStandard", "CustomBackGround" };
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override void _Ready()
    {
        try
        {
            var mesh = new U.Mesh
            {
                vertices = new[] { new U.Vector3(-1, -1, 0), new U.Vector3(1, -1, 0), new U.Vector3(0, 1, 0) },
                normals = new[] { U.Vector3.back, U.Vector3.back, U.Vector3.back },
                uv = new[] { U.Vector2.zero, U.Vector2.one, U.Vector2.up },
                triangles = new[] { 0, 1, 2 },
            };
            var texture = new U.Texture2D(1, 1);
            texture.SetPixel(0, 0, U.Color.white);
            texture.Apply();
            var renderer = new U.GameObject("fixture").AddComponent<U.MeshRenderer>();
            HomePlanetPipelines Make(Func<bool> loading)
            {
                var pipelines = new HomePlanetPipelines(this, msaa: Viewport.Msaa.Msaa4X, tag: "contract", drawHeld: loading);
                pipelines.Begin(static () => true);
                foreach (var shader in Shaders)
                    pipelines.Queue(renderer, mesh, 0, new U.Material(U.Shader.Find(shader)) { mainTexture = texture });
                pipelines.FinishQueue();
                return pipelines;
            }

            bool loading = false;
            var held = Make(() => loading);
            int submitting = 0;
            while (held.Frame() && submitting < 100) submitting++;
            Check(submitting == Shaders.Length, "The talk submits one surface a frame");
            for (int i = 0; i < 100; i++) held.Frame();
            Check(held.Pending == 0 && held.Undrawn == Shaders.Length && !held.Idle, "and draws none of them, however long it lasts");
            loading = true;
            Check(held.Frame() && held.Undrawn == 0 && !held.Idle, "The load's first frame draws them all");
            Check(GetChild<SubViewport>(0).Msaa3D == Viewport.Msaa.Msaa4X, "with the sample count it was given");
            Check(held.Frame() && held.Idle, "and the next one releases them");
            Check(!held.Frame(), "Nothing is left to do");

            var cut = Make(() => true);
            Check(cut.Frame() && cut.Pending == 0 && cut.Undrawn == Shaders.Length, "A talk cut short submits the rest at once");
            Check(cut.Frame() && cut.Undrawn == 0, "and draws it in the next frame");
            cut.Dispose();
            Check(cut.Idle, "A scene that takes over releases what is held");

            var plain = Make(null);
            Check(plain.Frame() && plain.Pending == Shaders.Length - 1 && plain.Undrawn == 0, "Without a load to wait for, one surface is submitted");
            Check(plain.Frame() && plain.Pending == Shaders.Length - 1, "and drawn before the next one");
            plain.Dispose();

            // A session's first stage: the game's texture isn't made yet.
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .SetValue(null, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork)));
            U.QualitySettings.antiAliasing = 4;
            Viewport.Msaa Count(bool mission, params U.Component[] scene)
            {
                var samples = new NativeRenderHost.SceneSamples();
                foreach (var component in scene) samples.See(component);
                return samples.Count(mission);
            }
            var rough = new U.GameObject("HUD Camera").AddComponent<U.Camera>(); rough.allowMSAA = false;
            var smooth = new U.GameObject("Camera").AddComponent<U.Camera>(); smooth.allowMSAA = true;
            var idle = new U.GameObject("GameManager"); idle.SetActive(false);
            var game = idle.AddComponent<SetupRenderTexture>();
            var rows = new (Viewport.Msaa Drawn, Viewport.Msaa Expected, string Label)[]
            {
                (Count(true, renderer), Viewport.Msaa.Msaa4X, "A stage without a camera is drawn as the game's camera will draw it"),
                (Count(true, renderer, rough), Viewport.Msaa.Disabled, "A HUD keeps its own cameras' count"),
                (Count(true, rough, game), Viewport.Msaa.Msaa4X, "GameMain's camera is smoothed only once its stage opens"),
                (Count(false, renderer), Viewport.Msaa.Disabled, "Outside a mission, a scene without a camera is not smoothed"),
                (Count(false, renderer, rough, smooth), Viewport.Msaa.Msaa4X, "and one with cameras has the highest of theirs"),
            };
            foreach (var (drawn, expected, label) in rows) GD.Print($"  {(drawn == expected ? "as expected" : "WRONG")}: {drawn} {label}");
            foreach (var (drawn, expected, label) in rows) Check(drawn == expected, label);

            GD.Print($"HeldPipelinesContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
