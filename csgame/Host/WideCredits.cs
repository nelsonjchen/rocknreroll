using System;
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Screens taller than 16:9: the credits come in and leave beyond the screen's edges, not the 16:9 box's.
///
/// - The playable credits (UI_Ending, REROLL's XScroller): the list's top row waits above the screen, two more empty rows
///   reach below it, and the logo waits and ends outside. The list rolls on until its last line has left.
/// - The Memorial's staff credits (UI_Moon): the texts run lower by the height the screen has below the box, so the
///   first line no longer stands under the logo page.
///
/// At 16:9 and wider everything is where REROLL has it.
static class WideCredits
{
    /// REROLL's own places in UI_Ending: the lower edge of the list's top row, half the logo's height.
    const float TopRow = 590, HalfLogo = 62, Margin = 10;
    const int Rows = 40;

    static U.RectTransform list, parent, logo, target;
    static float parentPlace, logoPlace, targetPlace;
    /// Where the logo was last put to wait.
    static float waiting;
    /// The staff credits' texts, with the height their animation gave them and the one they have now.
    static readonly List<(U.RectTransform text, float place, float now)> staff = new();

    public static void Find(U.SceneManagement.Scene scene)
    {
        if (scene.name is not ("UI_Ending" or "UI_Moon")) return;
        foreach (var root in scene.GetRootGameObjects())
            foreach (var t in root.GetComponentsInChildren<U.RectTransform>(true))
                switch (t.name)
                {
                    case "GO_scrollParent": (parent, parentPlace, list) = (t, t.anchoredPosition.y, t.GetChild(0) as U.RectTransform); break;
                    case "Image_namco": logo = t; logoPlace = waiting = t.anchoredPosition.y; break;
                    case "GO_targetPosition": (target, targetPlace) = (t, t.anchoredPosition.y); break;
                    case "Text0" or "Text1" or "Text2" when t.parent?.name is "Staffroll" or "Staffroll_en":
                        staff.Add((t, t.anchoredPosition.y, t.anchoredPosition.y));
                        break;
                }
        Fit();
        Follow();
    }

    /// For the screen's shape now.
    public static void Fit()
    {
        if (parent == null || logo == null || target == null) return;
        float half = 540 + WideScreen.ExtraHeight();
        bool tall = half > 540;
        Place(parent, parentPlace + Math.Max(0, half - TopRow));
        for (int rows = list.childCount; half > TopRow + Margin && rows < Rows + 2; rows++)
            U.Object.Instantiate(list.GetChild(rows - 1).gameObject, list, false).GetComponent<U.UI.Text>().text = "";
        // The logo moves only from its place to the target: one of the two, unless it is on its way.
        float outside = half + HalfLogo + Margin, at = logo.anchoredPosition.y;
        bool waits = Math.Abs(at - waiting) < .1f, landed = Math.Abs(at - target.anchoredPosition.y) < .1f;
        Place(target, tall ? -outside : targetPlace);
        if (waits) Place(logo, waiting = tall ? outside : logoPlace);
        else if (landed) Place(logo, target.anchoredPosition.y);
    }

    static void Place(U.RectTransform t, float y) => t.anchoredPosition = new U.Vector2(t.anchoredPosition.x, y);

    /// XScroller, once the list has moved as far as in REROLL: is its last line still on the screen?
    public static bool LinesLeft()
    {
        float extra = Platform.AspectSettings.WidePreview ? WideScreen.ExtraHeight() : 0;
        if (extra <= 0 || list == null || list.childCount == 0) return false;
        // The list hangs from its own upper edge.
        float top = parent.anchoredPosition.y + list.anchoredPosition.y + list.rect.height / 2;
        return top > -(540 + extra + Margin);
    }

    /// Each frame, after the animators.
    public static void Follow()
    {
        if (staff.Count == 0) return;
        float extra = WideScreen.ExtraHeight();
        for (int i = staff.Count - 1; i >= 0; i--)
        {
            var (text, place, now) = staff[i];
            if (text == null) { staff.RemoveAt(i); continue; }
            float at = text.anchoredPosition.y;
            if (at != now) place = at; // the animation's
            now = place - extra;
            if (at != now) Place(text, now);
            staff[i] = (text, place, text.anchoredPosition.y);
        }
    }
}
