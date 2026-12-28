using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Screens taller than 16:9: more of the big Earth at the foot of the King's talk, his judgement and Game Over.
/// REROLL's pictures of it (`earth_back2`, `earth_back3`) end just below the 16:9 box, in a straight line. The rows
/// below are drawn here from the player's own picture: its horizon goes on outward and down round the same circle,
/// and its land and clouds go on as they get nearer. No new art ships.
static class WideGround
{
    static readonly List<(U.UI.Image earth, U.UI.Image ground)> grounds = new();
    /// By picture, for the whole run. Null: it could not be made.
    static readonly Dictionary<string, U.Sprite> pictures = new();

    /// A scene has loaded: its Earths, shown or not.
    public static void Find(IEnumerable<U.UI.Graphic> graphics)
    {
        foreach (var g in graphics)
            if (g is U.UI.Image { sprite.name: "earth_back2" or "earth_back3" } earth && !grounds.Exists(e => e.earth == earth)) grounds.Add((earth, null));
        Fit();
    }

    /// The Earths found so far, for the screen's shape now. At 16:9 and wider REROLL's picture is all there is.
    public static void Fit()
    {
        bool tall = U.Screen.width * 9 < U.Screen.height * 16;
        for (int i = grounds.Count - 1; i >= 0; i--)
        {
            var (earth, ground) = grounds[i];
            if (earth == null) { grounds.RemoveAt(i); continue; }
            if (ground == null && tall && Picture(earth.sprite) is { } picture) grounds[i] = (earth, ground = Add(earth, picture));
            if (ground == null) continue;
            ground.gameObject.SetActive(tall);
            // The added rows go on from the middle of the picture's last good row, and the picture ends there: where
            // two see-through pictures lie over each other the glow is brighter, a line across the screen.
            (earth.type, earth.fillMethod, earth.fillOrigin) = (tall ? U.UI.Image.Type.Filled : U.UI.Image.Type.Simple, U.UI.Image.FillMethod.Vertical, (int)U.UI.Image.OriginVertical.Top);
            // Filled counts the rows that the sprite keeps: Unity left out the empty ones at its top.
            earth.fillAmount = tall ? 1 - (Height - Cut - earth.sprite.textureRectOffset.y) / earth.sprite.textureRect.height : 1;
        }
        Follow();
    }

    /// Each frame, after the animators: the Earth's colour and fades.
    public static void Follow()
    {
        foreach (var (earth, ground) in grounds)
        {
            if (earth == null || ground == null) continue;
            if (ground.color != earth.color) ground.color = earth.color;
            if (ground.enabled != earth.enabled) ground.enabled = earth.enabled;
        }
    }

    /// Under the Earth's clouds, which are its children.
    static U.UI.Image Add(U.UI.Image earth, U.Sprite picture)
    {
        var added = new U.GameObject("WideGround", true) { layer = earth.gameObject.layer };
        added.AddComponent<U.CanvasRenderer>();
        var ground = added.AddComponent<U.UI.Image>();
        var t = (U.RectTransform)added.transform;
        t.SetParent(earth.transform, false);
        t.SetAsFirstSibling();
        float row = earth.rectTransform.rect.height / Height;
        (t.anchorMin, t.anchorMax, t.pivot) = (new U.Vector2(0, 0), new U.Vector2(1, 0), new U.Vector2(.5f, 1));
        (t.sizeDelta, t.anchoredPosition) = (new U.Vector2(0, (Rows - .5f) * row), new U.Vector2(0, (Height - Cut) * row));
        ground.sprite = picture; ground.material = earth.material; ground.raycastTarget = false;
        return ground;
    }

    static U.Sprite Picture(U.Sprite earth)
    {
        if (pictures.TryGetValue(earth.name, out var made)) return made;
        if (earth.texture is { godotTexture: null }) return null; // its file couldn't be read yet
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var source = WideArt.Pixels(earth.texture, Width, Height);
            var texture = WideArt.Texture(earth.name + "_ground", Image.CreateFromData(Width, Rows, false, Image.Format.Rgba8, Draw(source.GetData())));
            texture.wrapMode = U.TextureWrapMode.Clamp;
            made = U.Sprite.Create(texture, new U.Rect(0, 0, Width, Rows - .5f), new U.Vector2(.5f, .5f), earth.pixelsPerUnit);
            GD.Print($"[wide-ground] {earth.name}: {Rows} rows in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception error) { GD.PushError($"[wide-ground] {earth.name}: {error.Message}"); }
        return pictures[earth.name] = made;
    }

    // Both pictures are the same drawing, 1920x256. Its horizon is a circle, measured in the picture (within 3 pixels
    // from the top of the Earth to where the horizon leaves the picture, 150 pixels in from each side).
    const int Width = 1920, Height = 256, CentreX = 966, CentreY = 2640, Rim = 2525;
    /// The last good row: the two below it are brighter than the glow's way down, a line of their own. 4:3 shows 147 rows more.
    const int Seam = 253, Rows = 162;
    /// The middle of that row, from the picture's top.
    const float Cut = Seam + .5f;
    /// The light by distance from the centre: the glow, the rim, the blue, the dark. Nearer the centre than the
    /// picture shows well, it stays as dark.
    const int Inner = 2400, Outer = 2700;

    static byte[] Draw(byte[] picture)
    {
        var light = new float[(Outer - Inner + 1) * 4];
        var weights = new float[Outer - Inner + 1];
        static float Distance(float x, float y) => MathF.Sqrt((x - CentreX) * (x - CentreX) + (CentreY - y) * (CentreY - y));
        static int Ring(float distance) => Math.Clamp((int)MathF.Round(distance), Inner, Outer) - Inner;
        for (int y = 0; y <= Seam; y++)
            for (int x = 0; x < Width; x++)
            {
                int ring = Ring(Distance(x, y));
                float weight = y < 225 ? 1 : 40; // the light goes on from the picture's end
                weights[ring] += weight;
                for (int c = 0; c < 4; c++) light[ring * 4 + c] += picture[(y * Width + x) * 4 + c] * weight;
            }
        for (int i = 0; i < light.Length; i++) light[i] /= Math.Max(1, weights[i / 4]);

        static float Smooth(float v) { v = Math.Clamp(v, 0, 1); return v * v * (3 - 2 * v); }
        // How far a pixel of the picture is from the light at its distance: the land and clouds.
        float Land(int x, int y, int c, int ring) => picture[(y * Width + x) * 4 + c] - light[ring * 4 + c];

        var ground = new byte[Width * Rows * 4];
        Parallel.For(0, Rows, row =>
        {
            int y = Seam + row, mirrored = Seam - row;
            float fromSeam = 1 - Smooth((row - 4) / 36f);
            for (int x = 0; x < Width; x++)
            {
                float distance = Distance(x, y);
                int ring = Ring(distance), at = (row * Width + x) * 4;
                // Next to the seam the picture's own land, mirrored, without the rim it would bring along ...
                float above = Distance(x, mirrored);
                int aboveRing = Ring(above);
                float near = Smooth((Rim - above - 10) / 20) * fromSeam;
                // ... at the rim and in the glow what the picture has at that distance, so the horizon goes on without a step ...
                float side = MathF.Sqrt(Math.Max(0, distance * distance - (CentreY - Seam) * (CentreY - Seam)));
                float sx = Math.Clamp(x < CentreX ? CentreX - side : CentreX + side, 0, Width - 1.01f), edge = fromSeam - near;
                int s0 = (int)sx;
                sx -= s0;
                float Along(int c) => (Land(s0, Seam, c, ring) * (1 - sx) + Land(s0 + 1, Seam, c, ring) * sx) * edge;
                // ... and further down land from the other side of the picture, larger because it is nearer.
                float angle = MathF.Atan2(x - CentreX, CentreY - y) * -.55f, sin = MathF.Sin(angle), cos = MathF.Cos(angle);
                float depth = (Rim - (CentreY - Seam) / cos) * (.25f + .72f * Math.Clamp((Rim - distance) / 300, 0, 1));
                float fx = CentreX + (Rim - depth) * sin, fy = CentreY - (Rim - depth) * cos;
                int x0 = (int)fx, y0 = Math.Min((int)fy, Seam - 1), farRing = Ring(Rim - depth);
                fx -= x0; fy = Math.Clamp(fy - y0, 0, 1);
                float far = Smooth((Rim - distance) / 60) * (1 - fromSeam);
                for (int c = 0; c < 3; c++)
                {
                    float land = far == 0 ? 0 : (Land(x0, y0, c, farRing) * (1 - fx) + Land(x0 + 1, y0, c, farRing) * fx) * (1 - fy)
                        + (Land(x0, y0 + 1, c, farRing) * (1 - fx) + Land(x0 + 1, y0 + 1, c, farRing) * fx) * fy;
                    ground[at + c] = (byte)Math.Clamp(light[ring * 4 + c] + Along(c) + Land(x, mirrored, c, aboveRing) * near + land * far, 0, 255);
                }
                ground[at + 3] = (byte)Math.Clamp(light[ring * 4 + 3] + Along(3), 0, 255);
            }
        });
        return ground;
    }
}
