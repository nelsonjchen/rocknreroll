using System;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// Headless, no game data: the King's cape past his picture's left edge on wide screens (Host/WideArt), from a drawn
/// stand-in for REROLL's picture that is a plain green cape.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/king_cape_contract.tscn
/// - All of the new cape is made of the player's own picture: a green one goes on green, an empty one stays empty.
/// - It goes on without a gap, and the King himself is not touched.
public partial class KingCapeContract : Node
{
    const int Width = 1610, Height = 886, Added = 320, Join = 60;
    int checks, failures;
    void Check(bool condition, string label) { checks++; if (!condition) failures++; GD.Print((condition ? "  ok " : "  NOT ") + label); }

    public override void _Ready()
    {
        int code = 0;
        try
        {
            var picture = new byte[Width * Height * 4];
            for (int y = 236; y < 400; y++)
                for (int x = 0; x < Width; x++)
                {
                    // The cape lies as in REROLL's picture. What hangs under it further in is not cape, and blue.
                    double foot = 335 - .049 * x - .00057 * x * x, crown = foot - 62;
                    int at = (y * Width + x) * 4;
                    if (y < crown || y > foot && x < 95) continue;
                    if (y > foot) picture[at + 2] = 255; else picture[at + 1] = (byte)(100 + y % 50);
                    picture[at + 3] = 255;
                }
            using var original = Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, picture);
            using var stitched = WideArt.BuildKing(original);
            var wide = stitched.GetData();
            Check(stitched.GetWidth() == Width + Added && stitched.GetHeight() == Height, $"The picture grows by {Added} columns to the left ({stitched.GetWidth()}x{stitched.GetHeight()})");
            int touched = 0, strange = 0, thin = 0;
            for (int x = 0; x < Width + Added; x++)
            {
                int cloth = 0;
                for (int y = 0; y < Height; y++)
                {
                    int at = (y * (Width + Added) + x) * 4;
                    if (x >= Added + Join)
                    {
                        int from = (y * Width + x - Added) * 4;
                        for (int c = 0; c < 4; c++) if (wide[at + c] != picture[from + c]) { touched++; break; }
                    }
                    else if (wide[at + 3] > 0)
                    {
                        if (wide[at] > 0 || wide[at + 1] is < 90 or > 160 || wide[at + 2] > 0) strange++;
                        if (wide[at + 3] > 128) cloth++;
                    }
                }
                if (x is >= 10 and < Added + Join && cloth < 40) thin++;
            }
            Check(touched == 0, $"The King himself stays as he is ({touched} pixels changed)");
            Check(strange == 0, $"A green cape goes on green ({strange} pixels are not from the player's picture)");
            Check(thin == 0, $"It goes on without a gap to its end ({thin} columns are thin)");

            using var none = Image.CreateEmpty(Width, Height, false, Image.Format.Rgba8);
            using var empty = WideArt.BuildKing(none);
            int drawn = 0; var bytes = empty.GetData();
            for (int at = 3; at < bytes.Length; at += 4) if (bytes[at] != 0) drawn++;
            Check(drawn == 0, $"Nothing is drawn without a picture ({drawn} pixels)");
            Check(!ResourceLoader.Exists("res://Art/WideScreen/king_result_cape.png"), "No picture of the cape ships");
            if (failures == 0) GD.Print($"king-cape-contract: PASS {checks}");
            else { GD.PrintErr($"king-cape-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("king-cape-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
