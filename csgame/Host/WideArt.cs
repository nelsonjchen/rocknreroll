using System;
using System.IO;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Wide screens: two REROLL images continued past their 16:9 edges to fill the wider picture,
/// here, at runtime, on the player's own textures. What ships for the Earth is new pixels
/// (csgame/Art/WideScreen, see its README); nothing ships for the King.
///
/// - HUD Earth (`Earth_back`, 512x256): 960 new columns to the right, which begin 26 columns earlier, more and more
///   opaque over REROLL's. Its columns 400..511 are evened out first (a darker patch, and steps in brightness).
/// - The King's judgement (Result2 `I_KingBody`, `king_result` 1610x886): 320 new columns of cape
///   to the left, made of the cape in the player's own picture (columns 0..140, rows 236..459).
public static class WideArt
{
    static U.Texture2D earth, king;
    static bool earthFailed, kingFailed;
    static volatile bool prepareKing;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Texture2D, Image> preparedKings = new();
    static readonly bool Trace = System.Environment.GetEnvironmentVariable("KATAMARI_WIDE_ART_DUMP") is { Length: > 0 };

    public static void Install()
    {
        prepareKing = true;
        U.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
        {
            // The HUD Earth may live outside the scene just loaded (as the experiment found it): search every loaded one.
            foreach (var sr in U.Object.FindObjectsOfType<U.SpriteRenderer>())
                if (sr.gameObject.name == "Earth_back") WidenEarth(sr);
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var sr in root.GetComponentsInChildren<U.SpriteRenderer>(true))
                    if (sr.gameObject.name == "Earth_back") WidenEarth(sr);
                if (scene.name == "Result2")
                    foreach (var image in root.GetComponentsInChildren<U.UI.Image>(true))
                        if (image.gameObject.name == "I_KingBody") WidenKing(image);
            }
        };
    }

    static void WidenEarth(U.SpriteRenderer sr)
    {
        var sprite = sr.sprite;
        if (Trace) GD.Print($"[wide-art] Earth_back sprite {sprite?.name} rect {sprite?.rect} tex {sprite?.texture?.width}x{sprite?.texture?.height}");
        if (!sprite || sprite.texture?.godotTexture == null || sprite.rect.width != 512 || sprite.rect.height != 256) return;
        if (earth == null && !earthFailed)
        {
            try { earth = BuildEarth(sprite.texture); }
            catch (Exception error) { earthFailed = true; GD.PushError($"[wide-art] Earth: {error.Message}"); }
        }
        if (earth == null) return;
        // The original 512 px stay where they were: the pivot keeps its pixel offset from the left.
        sr.sprite = U.Sprite.Create(earth, new U.Rect(0, 0, earth.width, earth.height),
            new U.Vector2(sprite.pivot.x / earth.width, sprite.pivot.y / sprite.rect.height), sprite.pixelsPerUnit);
    }

    // Result2's texture reader already has the original pixels. Stitch a
    // private copy there, before the first visible result frame. Key it by
    // the source texture so a discarded scene drops its unused preparation.
    internal static void PrepareKing(Texture2D source, Image decoded)
    {
        if (!prepareKing) return;
        try
        {
            using var copy = (Image)decoded.Duplicate();
            preparedKings.Add(source, BuildKing(TopFirst(copy, 1610, 886)));
        }
        catch (Exception error)
        {
            GD.PushWarning($"[wide-art] King preparation failed, retrying on load: {error.Message}");
        }
    }

    static void WidenKing(U.UI.Image image)
    {
        var sprite = image.sprite;
        if (Trace) GD.Print($"[wide-art] I_KingBody sprite {sprite?.name} rect {sprite?.rect} tex {sprite?.texture?.width}x{sprite?.texture?.height}");
        if (sprite == null || sprite.texture?.godotTexture == null || sprite.rect.width != 1610 || sprite.rect.height != 886) return;
        if (king == null && !kingFailed)
        {
            prepareKing = false;
            try
            {
                var source = sprite.texture;
                if (!preparedKings.TryGetValue(source.godotTexture, out var pixels))
                    pixels = BuildKing(Pixels(source, 1610, 886));
                else preparedKings.Remove(source.godotTexture);
                king = Texture("king_result_wide", pixels);
            }
            catch (Exception error) { kingFailed = true; GD.PushError($"[wide-art] King: {error.Message}"); }
        }
        if (king == null) return;
        float added = king.width - sprite.rect.width;
        image.sprite = U.Sprite.Create(king, new U.Rect(0, 0, king.width, king.height), new U.Vector2(.5f, .5f), sprite.pixelsPerUnit);
        // The body grows left; its original pixels and its children stay put.
        var t = image.rectTransform;
        t.sizeDelta += new U.Vector2(added, 0);
        t.anchoredPosition -= new U.Vector2(added / 2, 0);
        foreach (U.Transform child in t)
            if (child is U.RectTransform rc) rc.anchoredPosition += new U.Vector2(added / 2, 0);
    }

    static U.Texture2D BuildEarth(U.Texture2D source)
    {
        using var original = Pixels(source, 512, 256);
        return Texture("earth_back_wide", StitchEarth(original));
    }

    const int EarthWidth = 512, EarthJoin = 26, EarthNew = 960, EarthTone = 400, EarthPatch = 411, EarthPatchTop = 88;
    /// REROLL's picture has a darker patch right of column 411. How much brighter it has to be to go with the rest,
    /// in thousandths, every fourth row from row 88 down.
    static readonly int[] EarthLift =
    [
        1, 1, 2, 3, 5, 8, 12, 16, 20, 24, 28, 29, 28, 26, 27, 33, 42, 48, 49, 49, 55, 70, 95, 123, 150, 150, 150, 150, 150, 150, 150, 115, 68, 23, 0,
        0, 0, 33, 84, 134, 150, 150, 150,
    ];

    internal static Image StitchEarth(Image original)
    {
        using var extension = Art("earth_back_extension");
        using var correction = Art("earth_back_correction");
        const int tones = EarthWidth - EarthTone, painted = EarthJoin + EarthNew, width = EarthWidth + EarthNew, height = 256;
        if (extension.GetWidth() != painted || extension.GetHeight() != height || correction.GetWidth() != tones || correction.GetHeight() != height)
            throw new InvalidDataException("unexpected art size");
        using var canvas = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        canvas.BlitRect(original, new Rect2I(0, 0, EarthWidth, height), Vector2I.Zero);
        canvas.BlitRect(extension, new Rect2I(EarthJoin, 0, EarthNew, height), new Vector2I(EarthWidth, 0));
        var wide = canvas.GetData(); var tone = correction.GetData(); var paint = extension.GetData();
        for (int y = 0; y < height; y++)
        {
            double row = Math.Max(0, (y - EarthPatchTop) / 4.0);
            int step = Math.Min((int)row, EarthLift.Length - 2);
            double lift = y < EarthPatchTop ? 0 : (EarthLift[step] + (EarthLift[step + 1] - EarthLift[step]) * Math.Min(row - step, 1)) / 1000;
            for (int x = EarthTone; x < EarthWidth; x++)
            {
                int at = (y * width + x) * 4;
                if (wide[at + 3] <= 250) continue; // the glow around the planet stays REROLL's
                double gain = 1 + lift * Math.Clamp((x - EarthPatch) / 3.0, 0, 1);
                int over = (y * painted + x - EarthWidth + EarthJoin) * 4;
                double cover = x < EarthWidth - EarthJoin ? 0 : paint[over + 3] / 255.0;
                for (int c = 0; c < 3; c++)
                {
                    double own = Math.Min(Math.Round(wide[at + c] * gain), 255) + (tone[(y * tones + x - EarthTone) * 4 + c] - 128) * 2;
                    own = Math.Clamp(own, 0, 255);
                    wide[at + c] = (byte)Math.Round(cover > 0 ? own + (paint[over + c] - own) * cover : own);
                }
            }
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, wide);
    }

    const int CapeNew = 320, CapeJoin = 60, CapeRun = 80, CapeTop = 236, CapeBottom = 460;
    /// The cape's lower edge in REROLL's picture (row), from its cut end to where the King's own folds begin, and its height there.
    static double CapeFoot(double x) => 334.4 - .049 * x - .00057 * x * x;
    static double CapeHeight(double x) => x < CapeJoin ? CapeHeight(CapeJoin) : 67.1 - .1576 * x + .001256 * x * x;

    /// The cape goes on in the player's own pixels. Left of column 60 come columns 60..140 mirrored, back and
    /// forth twice, along the cape's slope with a droop towards the end, and then REROLL's own end of the cape.
    internal static Image BuildKing(Image original)
    {
        int width = CapeNew + 1610, height = 886;
        using var canvas = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        canvas.BlitRect(original, new Rect2I(0, 0, 1610, height), new Vector2I(CapeNew, 0));
        var from = canvas.GetData(); var wide = (byte[])from.Clone();
        for (int x = 0; x < CapeNew + CapeJoin; x++)
        {
            int left = CapeNew + CapeJoin - x, turn = left % (2 * CapeRun); // how far left of column 60
            int column = left > CapeNew ? CapeJoin + CapeNew - left : CapeJoin + Math.Min(turn, 2 * CapeRun - turn);
            double droop = Math.Clamp((left - 190) / 150.0, 0, 1);
            double foot = CapeFoot(CapeJoin) + .17 * left - 2.8 * (1 - Math.Exp(-left / 40.0)) + 45 * droop * droop * (3 - 2 * droop);
            double tall = CapeHeight(CapeJoin) + 4 * Math.Sin(Math.PI * Math.Min(left / (double)CapeNew, 1));
            // Further in than this, other cloth hangs under the cape.
            bool cut = column > 88;
            double ownFoot = CapeFoot(column), scale = CapeHeight(column) / tall;
            int last = cut ? (int)ownFoot : height - 2;
            for (int y = CapeTop; y < CapeBottom; y++)
            {
                int at = (y * width + x) * 4;
                wide[at] = wide[at + 1] = wide[at + 2] = wide[at + 3] = 0;
                double row = ownFoot + (y - foot) * scale;
                if (row < CapeTop || row > ownFoot + 4) continue;
                int above = Math.Min((int)row, last), below = Math.Min(above + 1, last);
                double part = row - (int)row;
                int a = (above * width + CapeNew + column) * 4, b = (below * width + CapeNew + column) * 4;
                double weightA = from[a + 3] * (1 - part), weightB = from[b + 3] * part, alpha = weightA + weightB;
                if (cut) alpha *= Math.Clamp(foot - y + .5, 0, 1);
                if (alpha < .5) continue;
                for (int c = 0; c < 3; c++) wide[at + c] = (byte)Math.Round((from[a + c] * weightA + from[b + c] * weightB) / (weightA + weightB));
                wide[at + 3] = (byte)Math.Round(alpha);
            }
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, wide);
    }

    /// The player's texture, decoded to RGBA with rows top-first.
    internal static Image Pixels(U.Texture2D source, int width, int height)
    {
        var image = source.godotTexture?.GetImage() ?? throw new InvalidDataException("texture has no pixels");
        return TopFirst(image, width, height);
    }

    static Image TopFirst(Image image, int width, int height)
    {
        if (image.IsCompressed()) image.Decompress();
        if (image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
        if (image.HasMipmaps()) image.ClearMipmaps();
        if (image.GetWidth() != width || image.GetHeight() != height) throw new InvalidDataException($"texture is {image.GetWidth()}x{image.GetHeight()}");
        // Imported textures keep Unity's row order (bottom row first); the art and PNG loading are top-first.
        image.FlipY();
        return image;
    }

    internal static U.Texture2D Texture(string name, Image image)
    {
        // (test) KATAMARI_WIDE_ART_DUMP=<dir>: write the stitched texture for comparison.
        if (System.Environment.GetEnvironmentVariable("KATAMARI_WIDE_ART_DUMP") is { Length: > 0 } dump) image.SavePng(Path.Combine(dump, name + ".png"));
        // Straight from the pixels: a PNG encode and decode of the 1930x886 King took most of
        // Result2's first-load frame (a ~220 ms hitch entering the clear's Select screen).
        var texture = new U.Texture2D(2, 2) { name = name };
        texture.LoadImage(image);
        GD.Print($"[wide-art] {name} {image.GetWidth()}x{image.GetHeight()}");
        return texture;
    }

    /// Exported builds carry the imported texture; harness projects have another res://, so they read the checkout.
    static Image Art(string name)
    {
        var resource = "res://Art/WideScreen/" + name + ".png";
        Image image;
        if (ResourceLoader.Exists(resource)) image = ResourceLoader.Load<Texture2D>(resource).GetImage();
        else
        {
            var repo = Directory.GetParent(Directory.GetParent(U.Application.DataRoot).FullName).Parent.FullName;
            image = Image.LoadFromFile(Path.Combine(repo, "csgame/Art/WideScreen", name + ".png"));
        }
        if (image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
        return image;
    }
}
