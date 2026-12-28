using System.Collections.Generic;
using System.Linq;
using KatamariReroll.Platform;

namespace KatamariReroll.Host;

/// REROLL's Display Settings save Resolution as its place in the row, and the row lists only the sizes that fit
/// the screen, the largest first. On another screen the same place is another size: 1920x1080, first on a 1080p
/// laptop, came back as 3840x2160 beside a 4K monitor.
///
/// quality.setting stays as REROLL writes it. settings.json keeps the size beside it, with the place it was saved
/// in: when that is still the place in the file, the size decides. On a screen too small for it, the largest size
/// there is used and the choice is kept for the way back, until another size is saved.
///
/// REROLL also lists the sizes once, for the screen the game starts on. The window can be moved: Display Settings
/// opens with the sizes of the screen it is on now. Started on a 1080p laptop, Full Screen on a 4K monitor was
/// 1920x1080 at most, and blurred.
public static class SavedResolution
{
    const string Key = "resolutionRow";

    static int[] chosen;
    static List<string> names;
    static List<int> widths, heights;
    // The size last read, and the row used for it.
    static (int Width, int Row)? kept;

    /// QualitySetting's chosen rows, Resolution first, and that row's sizes: as it shows them, widths, heights.
    internal static void Bind(int[] status, List<string> shown, List<int> wide, List<int> high) =>
        (chosen, names, widths, heights, kept) = (status, shown, wide, high, null);

    // REROLL's list; the last is there on every screen.
    static readonly (int Width, int Height)[] sizes = { (3840, 2160), (2560, 1440), (1920, 1080), (1600, 900), (1280, 720) };

    public static void Install() => UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Quality") Refill(); };

    /// Before the page is first drawn. The window stays as it is.
    static void Refill()
    {
        if (!RerollFixes.On || chosen == null) return;
        int wide = Win32Window.GetSystemMetrics(0), high = Win32Window.GetSystemMetrics(1);
        var fit = sizes.Where(size => size.Width <= wide && size.Height <= high || size == sizes[^1]).ToList();
        if (fit.Select(size => size.Width).SequenceEqual(widths)) return;
        var old = new Godot.Vector2I(widths[chosen[0]], heights[chosen[0]]);
        int width = kept is { } was && was.Row == chosen[0] ? was.Width : old.X;
        names.Clear(); widths.Clear(); heights.Clear();
        foreach (var size in fit) { names.Add($"{size.Width}x{size.Height}"); widths.Add(size.Width); heights.Add(size.Height); }
        kept = (width, chosen[0] = Place(width));
        // Another row changed now must not size the window anew (WindowService.KeepsWindow).
        if (WindowService.windowedSize == old) WindowService.windowedSize = new(widths[chosen[0]], heights[chosen[0]]);
    }

    /// The largest size listed that is no wider than this.
    static int Place(int width) => widths.FindIndex(listed => listed <= width) is >= 0 and var found ? found : widths.Count - 1;

    /// QualitySetting.Load's place, for this screen.
    internal static int Row(int saved)
    {
        if (!RerollFixes.On || widths == null || GameSettings.GetString(Key, "").Split(' ') is not [var row, var size]
            || !int.TryParse(row, out int place) || place != saved || !int.TryParse(size, out int width)) return saved;
        int found = Place(width);
        kept = (width, found);
        return found;
    }

    /// QualitySetting.Save, once it has written its file.
    public static void Save()
    {
        MacFullScreen.Written();
        if (chosen == null || chosen[0] < 0 || chosen[0] >= widths.Count) return;
        if (kept?.Row != chosen[0]) kept = null;
        int width = kept?.Width ?? widths[chosen[0]];
        var value = $"{chosen[0]} {width}";
        if (GameSettings.GetString(Key, "") != value) GameSettings.TrySet(Key, value);
    }
}
