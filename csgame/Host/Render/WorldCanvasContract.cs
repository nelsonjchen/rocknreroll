// SPDX-License-Identifier: MIT
using System;
using System.Reflection;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// A canvas that stands in the world, like the "Eternal 1" tags on the Earth: it is drawn with at least the pixels its
/// camera shows it with, at most twice as many (its picture has no smaller copies), and shown smoothly.
public partial class WorldCanvasContract : Node
{
    NativeRenderHost renderer;
    int failures;
    void Check(bool right, string label) { if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

    public override void _Ready()
    {
        var host = new RenderTextureContractHost(); AddChild(host);
        renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        // As the Earth shows a tag on its near side: 30 degrees, 3.7 away, .00573 of the world a unit.
        const float distance = 3.7f, unit = .00573f;
        var camera = new U.GameObject("camera").AddComponent<U.Camera>();
        camera.fieldOfView = 30; camera.cullingMask = 1 << 3; camera.transform.position = new U.Vector3(0, 0, -distance);
        var canvas = new U.GameObject("tag", true) { layer = 3 }.AddComponent<U.Canvas>();
        canvas.renderMode = U.RenderMode.WorldSpace;
        var words = new U.GameObject("words", true) { layer = 3 }; words.transform.SetParent(canvas.transform, false);
        ((U.RectTransform)words.transform).sizeDelta = new U.Vector2(60, 12); words.AddComponent<UI.Image>();
        SubViewport picture = null;
        float Drawn() => picture.Size.X / (60 * 1.5f); // its content and a quarter on each side
        foreach (int lines in new[] { 720, 1080, 1964, 2160, 2880 })
        {
            camera.targetTexture = new U.RenderTexture(lines * 16 / 9, lines, 0);
            canvas.transform.localScale = new U.Vector3(unit, unit, unit);
            renderer.Flush();
            picture ??= (SubViewport)FindChildren("WorldCanvas*", "SubViewport", true, false)[0];
            float shown = lines * unit / (2 * distance * MathF.Tan(15 * MathF.PI / 180));
            Check(Drawn() >= shown * .99f && Drawn() <= shown * 2, $"{lines} lines: shown with {shown:0.0} pixels a unit, drawn with {Drawn():0.0}");
        }
        // The chosen tag swells to twice its size and back, all the time. Its picture is not made anew for that.
        int made = 0; bool enough = true;
        for (int i = 0; i < 240; i++)
        {
            float swell = 1.5f + .5f * MathF.Sin(i * .1f), shown = 2880 * unit * swell / (2 * distance * MathF.Tan(15 * MathF.PI / 180));
            canvas.transform.localScale = new U.Vector3(unit, unit, unit) * swell;
            var before = picture.Size; renderer.Flush();
            if (picture.Size != before) made++;
            enough &= Drawn() >= shown * .99f;
        }
        Check(enough && made <= 3, $"swelling and shrinking for four seconds, it is made anew {made} times and {(enough ? "always" : "not always")} has pixels enough");
        var planes = (System.Collections.IDictionary)typeof(NativeRenderHost).GetField("worldCanvases", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(renderer);
        foreach (var plane in planes.Values)
        {
            var material = (ShaderMaterial)plane.GetType().GetField("material", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(plane);
            Check(material.Shader.Code.Contains("filter_linear") && !material.Shader.Code.Contains("filter_nearest"), "it is shown smoothly");
        }
        GD.Print(failures == 0 ? "WORLD_CANVAS_CONTRACT_PASS" : "WORLD_CANVAS_CONTRACT_FAIL"); GetTree().Quit(failures == 0 ? 0 : 1);
    }
    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
