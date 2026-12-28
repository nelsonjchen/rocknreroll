using System;
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Screens taller than 16:9: pages whose pictures stop at the 16:9 box's upper or lower edge go on to the screen's.
/// Everything in the box stays where REROLL has it, so what stands on a page's ground still does. Only what the
/// player's own pictures already show is drawn:
///
/// - the Collection's ground bar goes on downward with its lowest band, mirrored;
/// - the Collection menu's round hill goes on downward with its rings (WideHill). Grown instead, its leaves come under the prompts;
/// - the first visit's save card goes on with its first and last rows, stretched;
/// - the great tree grows from its foot.
///
/// At 16:9 and wider nothing here is drawn or moved.
static class WidePage
{
    /// Trees, a fire, flowers or a Prince stand on these pages' ground, so it and the prompts on it stay in the box.
    /// The other Collection pages' bar moves to the screen's edge (WideScreen).
    internal static bool GroundStays(string scene) =>
        scene is "UI_Collection_Top" or "UI_Collection_Size" or "UI_Collection_Memory" or "UI_Collection_Spot" or "UI_Collection_Name";

    /// The rows of the ground bar's lowest band that go on, clear of the band above it: the picture is 120 high, the band 54.
    const float BarHeight = 120, BarBand = 50;

    /// A strip along a picture's upper or lower edge.
    static readonly List<U.UI.RawImage> strips = new();
    /// The Collection menu's hill, until a tall screen first needs its rows below, and their strip.
    static readonly List<U.UI.Image> hills = new();
    static readonly List<U.UI.RawImage> hillStrips = new();
    /// A tree that grows, with its own place and size.
    static readonly List<(U.RectTransform t, U.Vector2 place, U.Vector3 scale)> growing = new();

    /// A scene has loaded: its pages, shown or not.
    public static void Find(IEnumerable<U.UI.Graphic> graphics, string scene)
    {
        bool ground = GroundStays(scene);
        foreach (var g in graphics)
            if (g is U.UI.Image { sprite: { } sprite } image)
                switch (sprite.name)
                {
                    case "colle_bar" when ground: Strip(image, -1, new U.Rect(0, BarBand / BarHeight, 1, -BarBand / BarHeight)); break;
                    case "colle_ground" when ground: hills.Add(image); break;
                    case "save_caution": LastRow(image, 1); LastRow(image, -1); break;
                    case "colle_tree" when ground: growing.Add((image.rectTransform, image.rectTransform.anchoredPosition, image.rectTransform.localScale)); break;
                }
        Fit();
    }

    /// A strip of the picture's outermost row, from the middle of its pixels.
    static void LastRow(U.UI.Image image, int side)
    {
        float row = .5f / image.sprite.rect.height;
        Strip(image, side, new U.Rect(0, side < 0 ? row : 1 - row, 1, 0));
    }

    static U.UI.RawImage Strip(U.UI.Image image, int side, U.Rect rows)
    {
        var added = new U.GameObject("WideStrip", true) { layer = image.gameObject.layer };
        added.AddComponent<U.CanvasRenderer>();
        var strip = added.AddComponent<U.UI.RawImage>();
        var t = (U.RectTransform)added.transform;
        t.SetParent(image.transform, false);
        t.SetAsFirstSibling();
        float edge = side < 0 ? 0 : 1;
        (t.anchorMin, t.anchorMax, t.pivot) = (new U.Vector2(0, edge), new U.Vector2(1, edge), new U.Vector2(.5f, 1 - edge));
        t.anchoredPosition = U.Vector2.zero;
        strip.texture = image.sprite.texture; strip.uvRect = rows;
        strip.color = image.color; strip.material = image.material; strip.raycastTarget = false;
        strips.Add(strip);
        return strip;
    }

    /// The pages found so far, for the screen's shape now.
    public static void Fit()
    {
        float extra = WideScreen.ExtraHeight();
        hills.RemoveAll(hill => hill == null);
        if (extra > 0)
        {
            foreach (var hill in hills)
            {
                if (WideHill.Below(hill.sprite) is not { } below) { LastRow(hill, -1); continue; }
                var strip = Strip(hill, -1, default);
                strip.texture = below;
                hillStrips.Add(strip);
            }
            hills.Clear();
        }
        strips.RemoveAll(strip => strip == null);
        hillStrips.RemoveAll(strip => strip == null);
        // From their top, one row to a unit, as REROLL's own are.
        foreach (var strip in hillStrips) strip.uvRect = new U.Rect(0, 1 - (extra + 1) / WideHill.Rows, 1, (extra + 1) / WideHill.Rows);
        foreach (var strip in strips)
        {
            strip.gameObject.SetActive(extra > 0);
            strip.rectTransform.sizeDelta = new U.Vector2(0, extra + 1); // the size chart's bar ends a little short
        }
        growing.RemoveAll(part => part.t == null);
        foreach (var (t, place, scale) in growing)
        {
            float larger = 1 + extra / (t.rect.height * scale.y);
            t.localScale = new U.Vector3(scale.x * larger, scale.y * larger, scale.z);
            t.anchoredPosition = place + new U.Vector2(0, extra * t.pivot.y);
        }
    }
}
