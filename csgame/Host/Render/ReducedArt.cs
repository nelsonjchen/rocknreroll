// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Smaller copies of a UI picture, for drawing it well below its own size.
///
/// REROLL draws its button prompts (320x160, no mipmaps) 3 to 7 times smaller
/// than they are. One bilinear sample per pixel skips most of the texels, so
/// glyphs come out stair-stepped and thin rims break up. A copy made from
/// REROLL's own pixels, about 1.5 times the size on screen, leaves a shrink a
/// single bilinear sample handles at any subpixel position: smooth, and
/// sharper than trilinear mipmaps (which blend in a level smaller than the
/// screen size) or a copy at exactly the drawn size (blurred by half a pixel).
///
/// Copies come in half-octave sizes and are made the first time a picture is
/// drawn that small. All of one picture's copies together take less than its
/// own RGBA pixels, and they go away with it. Pictures shrunk less than 1.7
/// times are drawn from the original texture, unchanged.
internal sealed class ReducedArt
{
    /// Leaves out the 512x512 loading picture and iris wipe: they zoom through every size, so they
    /// would need every copy, and each takes longer than a frame has to spare.
    const int MaxTexels = 448 * 448;
    const int MinSide = 32, Steps = 8;
    /// The least a copy is still shrunk on screen; the most is this times the square root of 2.
    const float Spare = 1.2f;

    internal static bool Fits(int width, int height) => (long)width * height <= MaxTexels && Math.Min(width, height) >= MinSide;

    /// Copies made so far and their pixel bytes, for tests.
    internal static int Made { get; private set; }
    internal static long MadeBytes { get; private set; }
    internal static double MadeMs { get; private set; }

    readonly Func<Image> source;
    readonly Image[] ready;
    Texture2D[] copies;

    /// `source` reads the full-size pixels, in the texture's own row order; the
    /// caller owns nothing afterwards. A compressed image is fine.
    /// `ready`: the copies of a large picture, by step, made beforehand by Copies.
    internal ReducedArt(Func<Image> source, Image[] ready = null) => (this.source, this.ready) = (source, ready);

    /// All copies of a picture; any thread.
    internal static Image[] Copies(Image picture)
    {
        var copies = new Image[Steps + 1];
        for (int step = 1; step <= Steps; step++) Shrink(copies[step] = (Image)picture.Duplicate(), step);
        return copies;
    }

    /// The full-size pixels; the caller disposes them.
    internal Image Read() => source();

    /// How many half octaves smaller than the picture the copy for this shrink is; 0 draws the picture itself.
    internal static int Step(float shrink) =>
        shrink < Spare * 1.41421356f ? 0 : Math.Min(Steps, (int)(2 * MathF.Log2(shrink / Spare)));

    /// The texture to draw `original` with when each screen pixel covers `shrink` of its texels.
    /// `later`: the caller asks again every frame, so once this frame has spent its time on new
    /// copies the original stands in. A 320x160 prompt takes about 0.7 ms with its read and upload
    /// (a 448x448 picture 2 or more), and REROLL's key settings show some 25 new ones at once.
    internal Texture2D For(Texture2D original, float shrink, bool later = false)
    {
        int step = Step(shrink);
        if (step == 0) return original;
        if (copies?[step] is { } made) return made;
        ulong now = Engine.GetProcessFrames();
        if (now != frame) { frame = now; frameMs = 0; }
        if (later && (frameMs >= FrameMs || !again.Now)) return original;
        copies ??= new Texture2D[Steps + 1];
        try { return copies[step] = Make(step) ?? original; }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            again.Failed();
            return original;
        }
    }

    /// Draws `original` in a Godot control at the control's own on-screen size, again whenever the window changes size.
    internal void Follow(TextureRect rect, Texture2D original)
    {
        void Pick()
        {
            if (!GodotObject.IsInstanceValid(rect) || !rect.IsInsideTree()) return;
            float pixels = rect.CustomMinimumSize.Y * (rect.GetViewportTransform() * rect.GetGlobalTransform()).Y.Length();
            if (pixels > 0) rect.Texture = For(original, original.GetHeight() / pixels);
        }
        // Deferred: the control's parents scale on the same signal.
        void Resized() => Callable.From(Pick).CallDeferred();
        rect.TreeEntered += () => { Pick(); rect.GetTree().Root.SizeChanged += Resized; };
        rect.TreeExiting += () => rect.GetTree().Root.SizeChanged -= Resized;
    }

    /// Enough for every prompt of the pause screen in the frame it opens.
    const double FrameMs = 6;
    /// The game's files can't be read just now: no picture asks for a second.
    static U.ReadAgain again;
    static ulong frame;
    static double frameMs;

    Texture2D Make(int step)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        using var image = step < ready?.Length ? ready[step] : Small(step);
        if (image == null) return null;
        if (step < ready?.Length) ready[step] = null;
        var copy = ImageTexture.CreateFromImage(image);
        Made++;
        MadeBytes += image.GetDataSize();
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        MadeMs += ms;
        frameMs += ms;
        return copy;
    }

    Image Small(int step)
    {
        var image = source();
        if (image == null || image.IsEmpty()) return null;
        Shrink(image, step);
        return image;
    }

    static void Shrink(Image image, int step)
    {
        float scale = MathF.Pow(2, -step / 2f);
        Reduce(image, Math.Max(1, (int)MathF.Round(image.GetWidth() * scale)), Math.Max(1, (int)MathF.Round(image.GetHeight() * scale)));
    }

    /// The picture has new pixels of the same size: so do its copies, wherever they are drawn.
    internal void Refresh()
    {
        for (int step = 1; copies != null && step <= Steps; step++)
        {
            if (copies[step] is not ImageTexture copy) continue;
            using var image = Small(step);
            if (image != null) copy.Update(image);
        }
    }

    /// Resizes with colours weighted by alpha, so the black REROLL keeps under
    /// transparent texels does not darken the edges.
    internal static void Reduce(Image image, int width, int height)
    {
        if (image.IsCompressed()) image.Decompress();
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        image.PremultiplyAlpha();
        image.Resize(width, height, Image.Interpolation.Lanczos);
        var pixels = image.GetData();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha is 0 or 255) continue;
            for (int c = i; c < i + 3; c++) pixels[c] = (byte)Math.Min(255, (pixels[c] * 255 + alpha / 2) / alpha);
        }
        image.SetData(width, height, false, Image.Format.Rgba8, pixels);
    }
}

public partial class NativeCanvas
{
    /// Screen pixels per canvas unit: the window's stretch, or a camera canvas plane's raster density.
    float pixelScale = 1;
    void MeasurePixels() => pixelScale = width <= 0 ? 0 // not sized yet: reduce nothing
        : RasterPixels.X > 0 ? (float)RasterPixels.X / width : GetViewport().GetStretchTransform().X.Length();

    /// The picture's own texture, or its reduced copy when `quad` is much smaller than the `uv` part
    /// it shows. Unity trims the clear border off most sprites, so `uv` may be less than the picture
    /// even when `sprite` is all of it. A part of an atlas keeps the original: reducing it would mix
    /// in its neighbours.
    Texture2D ArtFor(U.Texture2D picture, Texture2D texture, U.Rect sprite, U.Rect uv, Vector2[] quad)
    {
        if (picture?.Reduced is not { } reduced || sprite.x != 0 || sprite.y != 0 || sprite.width != picture.width || sprite.height != picture.height
            || !ReferenceEquals(texture, picture.godotTexture)) return texture;
        float across = picture.width * uv.width / ((quad[1] - quad[0]).Length() * pixelScale);
        float down = picture.height * uv.height / ((quad[2] - quad[1]).Length() * pixelScale);
        float shrink = Math.Min(across, down);
        // Growing in from nothing: too small to see.
        return shrink < 24 ? reduced.For(texture, shrink, later: true) : texture;
    }
}
