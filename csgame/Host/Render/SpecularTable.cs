// SPDX-License-Identifier: MIT
using System;
using System.Runtime.InteropServices;

namespace KatamariReroll.Host.Render;

/// The strength of a highlight for each roughness, as a table that the Standard material's program looks up.
/// Across: the fourth power of the cosine between the mirrored eye direction and the light. Down: roughness. Both 0 to 1.
static class SpecularTable
{
    /// The power of the lobe at roughness 0. A round number, fitted by comparison: it keeps the highlight at
    /// roughness 0.5, which nearly every material has, close to the look the game had before.
    const double LargestPower = 900;

    /// The lobe strength that a stored 1 stands for: the program's factor of 16, made linear with a plain 2.2 power.
    /// This scale, like the sRGB encoding below, was fitted to the look the game had before. It comes from no paper.
    static readonly double FullScale = Math.Pow(16, 2.2);

    /// height rows of width 32-bit floats: roughness 0 first.
    internal static byte[] Generate(int width, int height)
    {
        var bytes = new byte[width * height * sizeof(float)];
        var cells = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        // Row 0 stays 0: a perfect mirror has no highlight from a light without size.
        for (int y = 1; y < height; y++)
        {
            double smoothness = 1 - y / (height - 1.0);
            // Each step of smoothness multiplies the power by the same factor.
            double power = Math.Pow(LargestPower, smoothness);
            // The lobe is cosⁿ over its own sum on the hemisphere, the integral of cosⁿ · cos = 2π / (n + 2), so that
            // a smoother surface sends back no more light, only a narrower peak.
            double peak = (power + 2) / (2 * Math.PI) / FullScale;
            var row = cells.Slice(y * width, width);
            for (int x = 0; x < width; x++)
                row[x] = (float)Encode(peak * Math.Pow(x / (width - 1.0), power / 4)); // the column is cos⁴
        }
        return bytes;
    }

    /// A linear number in the sRGB encoding (IEC 61966-2-1), limited to 1.
    static double Encode(double linear) =>
        linear >= 1 ? 1 : linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
}
