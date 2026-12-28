// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// Where interface pictures land: the constellations' caught count, squeezed and standing on its box, and the
/// Earth's grey Eternal tag among the clouds and the circling moon, the nearest in front.
public partial class InterfacePixelContract : Node3D
{
    NativeCanvas canvas;
    SpriteBridge tag, moon, halo;
    MeshInstance3D cloud;
    string output;
    int frames;

    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--qa-output") output = args[i + 1];
        if (output == null || DisplayServer.GetName() == "headless") { GD.PushError("InterfacePixelContract needs a window and --qa-output"); GetTree().Quit(1); return; }
        // UI_HUD Canvas/Katamari/Ani2/MaxSizeText: katamari_size at 100, lower right by geometry, .8 wide.
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "local/imported/cs");
        var root = new U.GameObject("interface pixels", true); root.AddComponent<U.Canvas>();
        var go = new U.GameObject("caught count", true); go.transform.SetParent(root.transform, false);
        var rect = (U.RectTransform)go.transform;
        rect.sizeDelta = new U.Vector2(100, 60); rect.anchoredPosition = new U.Vector2(300 - 640, 360 - 330); rect.localScale = new U.Vector3(.8f, 1, 1);
        var text = go.AddComponent<UI.Text>();
        text.font = new U.Font { godotFont = U.Font.FontFile(File.ReadAllBytes(Path.Combine(import, "bundle__ui_hud/BuildPlayer-UI_HUD.sharedAssets.335.ttf"))) };
        text.fontSize = 100; text.alignment = U.TextAnchor.LowerRight; text.alignByGeometry = true; text.text = "85";
        text.horizontalOverflow = UI.HorizontalWrapMode.Overflow; text.verticalOverflow = UI.VerticalWrapMode.Overflow;
        canvas = new NativeCanvas(); AddChild(canvas);

        AddChild(new Camera3D { Position = new Vector3(0, 0, 3), Projection = Camera3D.ProjectionType.Orthogonal, Size = 3,
            Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black, TonemapMode = Godot.Environment.ToneMapper.Linear } });
        using var white = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8); white.Fill(Colors.White);
        var texture = new U.Texture2D(8, 8) { godotTexture = ImageTexture.CreateFromImage(white) };
        var sprite = new U.GameObject("tag").AddComponent<U.SpriteRenderer>();
        sprite.sprite = U.Sprite.Create(texture, new U.Rect(0, 0, 8, 8), new U.Vector2(.5f, .5f), 8); sprite.color = new U.Color(.377f, .377f, .377f, 1);
        sprite.drawMode = U.SpriteDrawMode.Sliced; sprite.size = new U.Vector2(.5f, .5f);
        sprite.transform.position = new U.Vector3(1, 0, -1); // Unity's z points away from this camera
        tag = new SpriteBridge(sprite, GetWorld3D().Scenario);
        // The moon one step nearer than the tag, over its upper right corner; the halo one step behind it, at its lower right.
        var circling = new U.GameObject("GO_moonRotation2"); var holder = new U.GameObject("pre_moon"); holder.transform.SetParent(circling.transform, false);
        SpriteBridge Moon(string name, U.Color color, U.Vector3 position)
        {
            var part = new U.GameObject(name); part.transform.SetParent(holder.transform, false); part.transform.position = position; part.transform.localScale = new U.Vector3(.3f, .3f, 0);
            var picture = part.AddComponent<U.SpriteRenderer>(); picture.sprite = sprite.sprite; picture.color = color;
            return new SpriteBridge(picture, GetWorld3D().Scenario);
        }
        moon = Moon("sprite_moon", U.Color.green, new U.Vector3(1.25f, .25f, -1.5f)); halo = Moon("ozon_moon", U.Color.red, new U.Vector3(1.25f, -.25f, -.5f));
        var clouds = new U.Material(U.Shader.Find("Particles/Additive")) { mainTexture = U.Texture2D.whiteTexture };
        var mesh = new U.Mesh { vertices = new[] { new U.Vector3(-.5f, -.5f, 0), new U.Vector3(.5f, -.5f, 0), new U.Vector3(.5f, .5f, 0), new U.Vector3(-.5f, .5f, 0) },
            uv = new[] { U.Vector2.zero, new U.Vector2(1, 0), U.Vector2.one, new U.Vector2(0, 1) }, triangles = new[] { 0, 1, 2, 0, 2, 3 } };
        cloud = new MeshInstance3D { Mesh = MeshBridge.Build(mesh), Position = new Vector3(1, 0, 0), MaterialOverride = MaterialBridge.Material(clouds, null, null) }; AddChild(cloud);
    }

    public override void _Process(double delta)
    {
        if (canvas == null) return;
        canvas.Refresh(1280, 720); tag.Flush(1); moon.Flush(1); halo.Flush(1);
        if (++frames != 12) return;
        RenderingServer.ForceDraw();
        using var image = ViewportImage.Read(GetViewport());
        image.SavePng(Path.Combine(output, "interface-pixels.png"));
        int left = 1280, right = -1, top = 720, bottom = -1;
        for (int y = 200; y < 420; y++) for (int x = 100; x < 480; x++)
            if (image.GetPixel(x, y).R > .5f) { left = Math.Min(left, x); right = Math.Max(right, x + 1); top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1); }
        // The box is x 260-340, y 300-360. The digits are 116 wide before the squeeze, and stand 2 above the box's edge.
        bool count = Math.Abs(right - left - 93) <= 1 && Math.Abs(right - 338.5f) <= 1 && bottom == 358 && Math.Abs(bottom - top - 62.5f) <= 1;
        float over = image.GetPixel(880, 360).R, beside = image.GetPixel(780, 360).R;
        bool covered = Math.Abs(over - .377f) < .01f && beside > .3f;
        // Both over the tag's corners and beside them: the moon hides the tag, the tag hides the halo, both hide the cloud.
        Color nearer = image.GetPixel(925, 315), farther = image.GetPixel(925, 405), moonAlone = image.GetPixel(955, 285), haloAlone = image.GetPixel(955, 435);
        bool byDistance = nearer.G > .9f && nearer.R < .1f && Math.Abs(farther.R - .377f) < .01f && Math.Abs(farther.G - .377f) < .01f && moonAlone.R < .1f && haloAlone.R > .9f;
        GD.Print($"INTERFACE_PIXEL_CONTRACT {(count && covered && byDistance ? "PASS" : "FAIL")} count {(count ? "ok" : "wrong")} x {left}-{right} y {top}-{bottom}; tag {(covered ? "ok" : "wrong")} {over:0.000}, cloud {beside:0.000}; moon {(byDistance ? "ok" : "wrong")} over the tag {nearer}, halo behind it {farther}, alone {moonAlone} {haloAlone}");
        GetTree().Quit(count && covered && byDistance ? 0 : 1);
    }
    public override void _ExitTree() { tag?.Dispose(); moon?.Dispose(); halo?.Dispose(); cloud?.MaterialOverride?.Dispose(); cloud?.Mesh?.Dispose(); }
}
