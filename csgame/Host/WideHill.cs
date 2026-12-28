using System;
using System.Threading.Tasks;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Screens taller than 16:9: more of the round hill at the foot of the Collection menu. REROLL's picture of it
/// (`colle_ground`) ends at the 16:9 box's edge, in the middle of its rings. The rows below are drawn here from the
/// player's own picture: each ring goes on round its own circle, in its own colour and grain. Its leaves stay the
/// only ones. No new art ships.
static class WideHill
{
    /// 4:3 shows 180 rows more, 5:4 228. The last row goes on below them.
    public const int Rows = 260;
    const int Width = 1920, Height = 147;

    /// The circles between the rings, from the outside in, measured in the picture (within 1.5 pixels), and a place
    /// inside each ring without leaves, by rows, from Left to Right.
    const float CentreX = 959.5f;
    static readonly (float CentreY, float Radius)[] circles = { (3338.4f, 3309.7f), (3268.6f, 3206.7f), (3158.9f, 3031.1f) };
    static readonly (int Top, int Bottom)[] samples = { (6, 26), (34, 58), (68, 122), (132, 147) };
    const int Left = 900, Right = 1020;

    static U.Texture2D made;
    static bool failed;

    /// The rows below the picture, or null when it isn't the one measured.
    public static U.Texture2D Below(U.Sprite hill)
    {
        if (made != null || failed || hill.texture is { godotTexture: null }) return made; // or its file couldn't be read yet
        try
        {
            if (hill.rect.width != Width || hill.rect.height != Height) throw new Exception($"it is {hill.rect.width}x{hill.rect.height}");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var source = WideArt.Pixels(hill.texture, Width, Height);
            made = WideArt.Texture("colle_ground_below", Image.CreateFromData(Width, Rows, false, Image.Format.Rgba8, Draw(source.GetData())));
            made.wrapMode = U.TextureWrapMode.Clamp;
            GD.Print($"[wide-hill] {Rows} rows in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception error) { failed = true; GD.PushError($"[wide-hill] {error.Message}"); }
        return made;
    }

    /// How far inside a ring's outer circle a pixel is; the outermost ring has none.
    static float Inside(int ring, int x, int y)
    {
        var (centre, radius) = circles[ring - 1];
        return radius - MathF.Sqrt((x - CentreX) * (x - CentreX) + (centre - y) * (centre - y));
    }

    internal static byte[] Draw(byte[] picture)
    {
        var colours = new float[samples.Length * 3];
        for (int ring = 0; ring < samples.Length; ring++)
        {
            var (top, bottom) = samples[ring];
            for (int y = top; y < bottom; y++) for (int x = Left; x < Right; x++) for (int c = 0; c < 3; c++) colours[ring * 3 + c] += picture[(y * Width + x) * 4 + c];
            for (int c = 0; c < 3; c++) colours[ring * 3 + c] /= (bottom - top) * (Right - Left);
        }

        var below = new byte[Width * Rows * 4];
        Parallel.For(0, Rows, row =>
        {
            int y = Height + row;
            // Its grain is the picture's, mirrored at the seam and again higher up.
            int fold = row % 156, mirrored = Height - 1 - (fold < 78 ? fold : 155 - fold);
            Span<float> colour = stackalloc float[3], grain = stackalloc float[3];
            for (int x = 0; x < Width; x++)
            {
                colour[0] = colours[0]; colour[1] = colours[1]; colour[2] = colours[2];
                for (int ring = 1; ring < samples.Length; ring++)
                {
                    float share = Math.Clamp(Inside(ring, x, y) + .5f, 0, 1);
                    for (int c = 0; c < 3; c++) colour[c] += (colours[ring * 3 + c] - colour[c]) * share;
                }
                Grain(picture, colours, x, mirrored, grain);
                int at = (row * Width + x) * 4;
                for (int c = 0; c < 3; c++) below[at + c] = (byte)Math.Clamp(MathF.Round(colour[c] + grain[c]), 0, 255);
                below[at + 3] = 255;
            }
        });
        return below;
    }

    /// The paper's grain at a place of the picture; where a leaf, the sky or a ring's edge is, from nearer the middle and higher or lower.
    static void Grain(byte[] picture, float[] colours, int x, int y, Span<float> grain)
    {
        for (int tries = 0; tries < 6; tries++, x += x < CentreX ? 167 : -167, y += y > 100 ? -29 : 29)
        {
            int ring = 0, at = (y * Width + x) * 4;
            bool plain = picture[at + 3] == 255;
            for (int i = 1; i < samples.Length; i++)
            {
                float inside = Inside(i, x, y);
                if (inside > 0) ring = i;
                plain &= Math.Abs(inside) > 2.5f;
            }
            for (int c = 0; c < 3; c++) { grain[c] = picture[at + c] - colours[ring * 3 + c]; plain &= Math.Abs(grain[c]) < 14; }
            if (plain) return;
        }
        grain.Clear();
    }
}
