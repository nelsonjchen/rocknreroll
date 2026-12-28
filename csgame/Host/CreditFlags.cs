using System;
using KatamariReroll.Host.Render;
using UnityEngine;

namespace KatamariReroll.Host;

/// The flags of the countries rolled up in the playable credits (REROLL's CountryScroller). The list is the world of
/// March 2004, when the first game came out. One design was years out of date even then, on the PS2's USA disc as in
/// REROLL: the Comoros have the green one of 1996, which a new constitution replaced on 23 December 2001. Chef's choice
/// shows the new one, drawn here from plain shapes; Original REROLL keeps REROLL's picture. No pixels of REROLL's are
/// used. Georgia's dark red one was replaced on 14 January 2004, only weeks before the release: it stays.
///
/// The flag is really 3:5. As REROLL did with the others, it is fitted to 2:3: the triangle still ends in the middle,
/// and the crescent and the stars stay round.
public static class CreditFlags
{
    const int Comoros = 103;
    static Sprite comoros;

    /// The flag to show for a country of the list, counted from 0.
    public static Sprite Of(int country, Sprite rerolls) => country == Comoros && RerollFixes.On ? comoros ??= Draw() : rerolls;

    /// REROLL's flags are 66x44 and shown 45x30 on a 1920x1080 screen, 120x80 on a 5K one: this is twice as fine as that.
    const int Fine = 4, Width = 66 * Fine, Height = 44 * Fine;

    // The flag is 54x36 units. Places and sizes follow the drawing in common use (Wikipedia, "Flag of the Comoros").
    const float Unit = Height / 36f, Middle = 18;
    // The crescent: a disc less another one, whose edges meet at its tips, 12.5 from the hoist, where the stars stand.
    const float Tips = 12.52f, Disc = 11.53f, DiscSize = 8.25f, Bite = 14.8f, BiteSize = 8.5f, StarSize = 1.75f;

    // The colours other flags of REROLL's have, so that it looks like one of them.
    static readonly Color32 Yellow = new(255, 209, 0, 255), White = new(255, 255, 255, 255), Red = new(230, 6, 17, 255),
        Blue = new(0, 69, 153, 255), Green = new(0, 134, 58, 255);

    static Sprite Draw()
    {
        var pixels = new byte[Width * Height * 4];
        // The triangle's upper edge: 18 down for 27 across.
        float slope = MathF.Sqrt(18 * 18 + 27 * 27);
        for (int row = 0, i = 0; row < Height; row++)
        for (int column = 0; column < Width; column++, i += 4)
        {
            float x = (column + .5f) / Unit, y = (row + .5f) / Unit;
            var color = (row * 4 / Height) switch { 0 => Yellow, 1 => White, 2 => Red, _ => Blue };
            // How far outside a shape this is, in units; less than 0 is inside.
            float triangle = (18 * x + 27 * MathF.Abs(y - Middle) - 27 * 18) / slope;
            color = Color32.Lerp(color, Green, Cover(triangle));
            if (triangle < 0)
            {
                float crescent = MathF.Max(Away(x, y, Disc) - DiscSize, BiteSize - Away(x, y, Bite));
                float ink = crescent;
                for (int star = 0; star < 4; star++) ink = MathF.Min(ink, Star(x - Tips, y - (12.5f + 3.75f * star)));
                color = Color32.Lerp(color, White, Cover(ink));
            }
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.r, color.g, color.b, 255);
        }
        var texture = new Texture2D(2, 2) { name = "flag103_2001", wrapMode = TextureWrapMode.Clamp };
        texture.LoadImage(Godot.Image.CreateFromData(Width, Height, false, Godot.Image.Format.Rgba8, pixels));
        texture.Reduced = new ReducedArt(texture.BottomRowFirst);
        return Sprite.Create(texture, new Rect(0, 0, Width, Height), new Vector2(.5f, .5f), 100 * Fine);
    }

    /// How much of a pixel a shape's edge leaves inside.
    static float Cover(float away) => Math.Clamp(.5f - away * Unit, 0, 1);

    static float Away(float x, float y, float centre) => MathF.Sqrt((x - centre) * (x - centre) + (y - Middle) * (y - Middle));

    /// A star with a point up. Inside it, a point is behind at least four of the five lines it is drawn with.
    static float Star(float x, float y)
    {
        float first = float.MinValue, second = float.MinValue;
        for (int point = 0; point < 5; point++)
        {
            var (sin, cos) = MathF.SinCos(point * MathF.Tau / 5);
            float line = x * sin - y * cos;
            if (line > first) (first, second) = (line, first);
            else if (line > second) second = line;
        }
        return second - StarSize * .309017f; // cos 72°
    }
}
