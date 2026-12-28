using System;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// Headless, no game data: the rows that go on below the Collection menu's hill (Host/WideHill), from a drawn stand-in
/// for REROLL's picture with the same rings, a grain and a few leaves.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/wide_hill_contract.tscn
/// - Every ring goes on round its own circle, in its own colour, from the picture's edge down.
/// - The grain goes on too, without a leaf, a stripe or a flat patch.
public partial class WideHillContract : Node
{
    const int Width = 1920, Height = 147;
    static readonly byte[][] colours = { new byte[] { 20, 92, 33 }, new byte[] { 7, 95, 98 }, new byte[] { 8, 80, 85 }, new byte[] { 8, 92, 58 } };
    static readonly (double CentreY, double Radius)[] circles = { (3338.4, 3309.7), (3268.6, 3206.7), (3158.9, 3031.1) };
    int checks, failures;
    void Check(bool condition, string label) { checks++; if (!condition) failures++; GD.Print((condition ? "  ok " : "  NOT ") + label); }

    /// The ring at a place, and how near the closest edge is.
    static int Ring(int x, int y, out double edge)
    {
        int ring = 0; edge = double.PositiveInfinity;
        for (int i = 0; i < circles.Length; i++)
        {
            double inside = circles[i].Radius - Math.Sqrt((x - 959.5) * (x - 959.5) + (circles[i].CentreY - y) * (circles[i].CentreY - y));
            if (inside > 0) ring = i + 1;
            edge = Math.Min(edge, Math.Abs(inside));
        }
        return ring;
    }

    public override void _Ready()
    {
        int code = 0;
        try
        {
            var random = new Random(1);
            var picture = new byte[Width * Height * 4];
            for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
            {
                int at = (y * Width + x) * 4, ring = Ring(x, y, out _);
                bool sky = 3381.8 < Math.Sqrt((x - 959.5) * (x - 959.5) + (3381.8 - y) * (3381.8 - y)), leaf = Math.Abs(x - 507) < 24 && Math.Abs(y - 128) < 9;
                for (int c = 0; c < 3; c++) picture[at + c] = leaf ? (byte)(c == 1 ? 140 : 60) : (byte)Math.Max(0, colours[ring][c] + random.Next(-6, 7));
                picture[at + 3] = (byte)(sky ? 0 : 255);
            }
            // REROLL's drive was away: the hill has no picture yet, and gets it later.
            var hill = new UnityEngine.Texture2D(Width, Height) { godotTexture = null };
            var sprite = UnityEngine.Sprite.Create(hill, new UnityEngine.Rect(0, 0, Width, Height), new UnityEngine.Vector2(.5f, .5f));
            bool none = WideHill.Below(sprite) == null;
            hill.godotTexture = ImageTexture.CreateFromImage(Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, picture));
            Check(none && WideHill.Below(sprite) != null, "A hill whose picture comes late gets its rows then");
            var below = WideHill.Draw(picture);

            int wrong = 0, flat = 0, seen = 0;
            for (int row = 0; row < WideHill.Rows; row++) for (int x = 0; x < Width; x++)
            {
                int at = (row * Width + x) * 4, ring = Ring(x, Height + row, out double edge);
                if (below[at + 3] != 255) wrong++;
                if (edge < 1) continue;
                seen |= 1 << ring;
                for (int c = 1; c < 3; c++) if (Math.Abs(below[at + c] - colours[ring][c]) > 9) { wrong++; break; }
                if (x >= 8)
                {
                    bool same = true;
                    for (int back = 1; back <= 8 && same; back++) same = below[at + 1] == below[at + 1 - back * 4];
                    if (same) flat++;
                }
            }
            Check(wrong == 0, $"Each ring goes on round its circle, whole and without a leaf ({wrong} pixels are not)");
            Check(seen == 15, $"All four rings come below the picture's edge (seen {seen})");
            Check(flat < WideHill.Rows, $"The grain goes on ({flat} flat places)");
            int striped = 0;
            for (int x = 0; x < Width; x++)
            {
                bool same = true;
                for (int row = 1; row < 6 && same; row++) same = below[(row * Width + x) * 4 + 1] == below[x * 4 + 1];
                if (same) striped++;
            }
            Check(striped < 10, $"No upright stripes ({striped} columns)");
            if (failures == 0) GD.Print($"WIDE_HILL_CONTRACT_PASS {checks}");
            else { GD.PrintErr($"wide-hill-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("wide-hill-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
