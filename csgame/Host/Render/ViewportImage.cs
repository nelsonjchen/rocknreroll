// SPDX-License-Identifier: MIT
using System;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host.Render;

/// Reads a viewport as display-encoded RGBA8. Viewports with HDR 2D (the game
/// window, whose UI blends in linear space as REROLL's linear-color-space Canvas
/// does) hold linear half floats; screenshots and Unity readbacks expect sRGB.
public static class ViewportImage
{
    const int Steps = 1 << 16;
    static byte[] encode;

    public static Image Read(Viewport viewport)
    {
        // Dummy runs camera callbacks but has no viewport pixels to read.
        // Let Texture2D.Capture use its missing-image fallback.
        if (DisplayServer.GetName() == "headless") return null;
        var image = viewport?.GetTexture()?.GetImage();
        if (image == null || !viewport.UseHdr2D) return image;
        if (encode == null)
        {
            var table = new byte[Steps + 1];
            for (int i = 0; i <= Steps; i++)
            {
                float value = i / (float)Steps;
                value = value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
                table[i] = (byte)Math.Clamp((int)MathF.Round(value * 255), 0, 255);
            }
            encode = table;
        }
        image.Convert(Image.Format.Rgbaf);
        var floats = MemoryMarshal.Cast<byte, float>(image.GetData().AsSpan());
        var bytes = new byte[floats.Length];
        for (int i = 0; i < floats.Length; i++)
        {
            float value = Math.Clamp(floats[i], 0f, 1f);
            bytes[i] = (i & 3) == 3 ? (byte)MathF.Round(value * 255) : encode[(int)(value * Steps)];
        }
        return Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, bytes);
    }
}
