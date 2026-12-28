// SPDX-License-Identifier: MIT
using System.Collections;
using System.Reflection;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Headless, no game data: the two halves of a 2-player picture reach its edges at every width, with the rectangles
/// GameManager gives the cameras (a gap of .004 between them), also while the halves change size.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Render/split_edge_contract.tscn
public partial class SplitEdgeContract : Node
{
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    static U.Camera Camera(string name) => new U.GameObject(name).AddComponent<U.Camera>();

    public override void _Ready()
    {
        var host = new RenderTextureContractHost(); AddChild(host);
        var renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
        var views = (IDictionary)typeof(NativeRenderHost).GetField("views", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(renderer);
        T Of<T>(U.Camera camera, string field) => (T)views[camera].GetType().GetField(field).GetValue(views[camera]);
        U.Camera left = Camera("player 1"), right = Camera("player 2");
        left.clearFlags = right.clearFlags = U.CameraClearFlags.Color;
        foreach (int width in new[] { 1280, 1440, 1512, 1513, 1600, 1710, 1728, 1920, 2560, 3024, 3200, 3440, 3840, 5120 })
        {
            left.targetTexture = right.targetTexture = new U.RenderTexture(width, 720, 24);
            foreach (float share in new[] { .498f, .5f, .4987f, .398f, .611f })
            {
                float start = share == .5f ? .5f : share + .004f;
                left.rect = new U.Rect(0, 0, share, 1);
                right.rect = new U.Rect(start, 0, 1 - start, 1);
                renderer.Flush();
                var first = Of<TextureRect>(left, "Output"); var second = Of<TextureRect>(right, "Output"); var clear = Of<ColorRect>(right, "TargetClear");
                bool whole(Control c) => c.Position == c.Position.Round() && c.Size == c.Size.Round();
                float end = second.Position.X + second.Size.X, clearEnd = clear.Position.X + clear.Size.X, gap = second.Position.X - first.Size.X;
                Check(first.Position == Vector2.Zero && end == width && clearEnd == width && whole(second) && whole(clear) && second.Size.Y == 720 && right.pixelWidth == (int)second.Size.X,
                    $"{width} wide, player 1 has {share}: player 2's picture goes from {second.Position.X} to {end}, its background to {clearEnd}");
                Check(share == .5f ? gap == 0 : Mathf.Abs(gap - .004f * width) <= 1, $"    {gap} pixels between the halves");
            }
        }
        renderer.Dispose(); U.RenderHost.Current = null;
        if (failures == 0) GD.Print($"split-edge-contract: PASS {checks}");
        else GD.PrintErr($"split-edge-contract: FAIL {failures} of {checks}");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
