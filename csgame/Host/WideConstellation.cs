using System;
using System.Collections.Generic;
using DefineEnum;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Screens taller than 16:9: the judgement's Pisces, Virgo and Ursa Major stay clear of their names. The stars are as
/// large as the screen is high, the page with the name as it is wide, so on a taller screen the lowest star comes down
/// onto the name. REROLL draws Pisces and Ursa Major smaller for that, but only in full screen on a screen of exactly
/// 4:3, and only when they appear; it forgot Virgo, which at three quarters hangs as low as at 16:9. Here the screen's
/// shape decides, from that size at 4:3 to the full one at 16:9, again at each change.
public static class WideConstellation
{
    static readonly List<(U.Transform stars, float at4To3)> shown = new();

    /// ResultController, when it has set up the new constellation or its copy of the last clear's.
    public static void Shown(U.GameObject stars, GAMEINFO_MIS mission)
    {
        float at4To3 = mission switch { GAMEINFO_MIS.GAMEINFO_MIS_15 or GAMEINFO_MIS.GAMEINFO_MIS_16 => .75f, GAMEINFO_MIS.GAMEINFO_MIS_17 => .85f, _ => 1 };
        if (!Platform.AspectSettings.WidePreview || at4To3 == 1) return;
        shown.Add((stars.transform, at4To3));
        Fit();
    }

    /// The screen has another shape.
    internal static void Fit()
    {
        shown.RemoveAll(one => one.stars == null);
        const float wide = 16f / 9;
        float taller = Math.Clamp((wide - (float)U.Screen.width / U.Screen.height) / (wide - WideScreen.MinAspect), 0, 1);
        foreach (var (stars, at4To3) in shown)
        {
            float before = stars.localScale.x, now = 1 + (at4To3 - 1) * taller;
            if (now == before) continue;
            stars.localScale = U.Vector3.one * now;
            // StarLine puts a line's ends where its stars are once, and only the end being drawn again.
            foreach (var line in stars.GetComponentsInChildren<U.LineRenderer>(true))
                for (int i = 0; i < line.positionCount; i++)
                    line.SetPosition(i, stars.position + (line.GetPosition(i) - stars.position) * (now / before));
        }
    }
}
