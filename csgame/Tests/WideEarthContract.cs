using System;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// Headless, no game data: the HUD's Earth past its picture's right edge on wide screens (Host/WideArt), from a drawn
/// stand-in for REROLL's picture: a grey planet with fine dots, under a half clear sky.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/wide_earth_contract.tscn
/// - What evens out REROLL's columns holds slow changes of tone only, no detail of a picture.
/// - The player's own detail stays in those columns; everything left of them, and the sky, is not touched.
public partial class WideEarthContract : Node
{
    const int Width = 512, Height = 256, Added = 960, Sky = 110;
    int checks, failures;
    void Check(bool condition, string label) { checks++; if (!condition) failures++; GD.Print((condition ? "  ok " : "  NOT ") + label); }

    public override void _Ready()
    {
        int code = 0;
        try
        {
            using var correction = ResourceLoader.Load<Texture2D>("res://Art/WideScreen/earth_back_correction.png").GetImage();
            correction.Convert(Image.Format.Rgba8);
            var tone = correction.GetData(); int columns = correction.GetWidth(), rough = 0;
            for (int y = 160; y < Height; y++) // clear of the planet's edge
                for (int x = 0; x < columns; x++)
                    for (int c = 0; c < 3; c++)
                        if (Math.Abs(tone[(y * columns + x) * 4 + c] - tone[((y - 1) * columns + x) * 4 + c]) > 2) rough++;
            Check(rough == 0, $"The correction changes slowly from row to row ({rough} leaps)");

            var picture = new byte[Width * Height * 4];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    int at = (y * Width + x) * 4;
                    picture[at] = picture[at + 1] = picture[at + 2] = (byte)(y < Sky ? 60 : Dot(x, y) ? 140 : 100);
                    picture[at + 3] = (byte)(y < Sky ? 128 : 255);
                }
            using var original = Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, picture);
            using var stitched = WideArt.StitchEarth(original);
            var wide = stitched.GetData();
            Check(stitched.GetWidth() == Width + Added && stitched.GetHeight() == Height, $"The picture grows by {Added} columns to the right ({stitched.GetWidth()}x{stitched.GetHeight()})");
            int touched = 0, lost = 0, dots = 0;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    int at = (y * (Width + Added) + x) * 4, from = (y * Width + x) * 4;
                    if (x < 400 || y < Sky)
                        for (int c = 0; c < 4; c++) { if (wide[at + c] != picture[from + c]) { touched++; break; } }
                    else if (x < 484 && Dot(x, y)) { dots++; if (wide[at + 1] - wide[at - 3] is < 30 or > 60) lost++; }
                }
            Check(touched == 0, $"The sky and what is left of column 400 stay as they are ({touched} pixels changed)");
            Check(dots > 100 && lost == 0, $"The player's own dots are still there ({lost} of {dots} lost)");
            if (failures == 0) GD.Print($"wide-earth-contract: PASS {checks}");
            else { GD.PrintErr($"wide-earth-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("wide-earth-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    static bool Dot(int x, int y) => x % 8 == 4 && y % 8 == 4;
}
