namespace KatamariReroll.Host;

/// REROLL's own faults with pads that come and go, put right in Chef's choice; Original REROLL keeps them.
/// `padFixes` in settings.json; it has no row in Settings.
public static class PadFixes
{
    public static bool On => Platform.GameSettings.PadFixes;

    /// Whether the game switches this pad's Vibration off, as REROLL does while no pad is connected (on the
    /// planets, on the options screen and after a load) without ever switching it on again: a pad that woke
    /// late, or a friend's, never shook, and the next save kept that. Vibration is the player's to choose,
    /// and with no pad nothing shakes anyway.
    public static bool TurnsVibrationOff(MyGame.InputPadBase pad) => pad.ConnectCount == 0 && !On;

    /// The hands of the cousin select and the collection's size screen lie on overlay canvases, which are measured
    /// in pixels, so in Full Screen at 3840x2160 they took three times as long to cross the screen as in a window,
    /// which is 1280x720 to the game. The collection's other hands (the front menu, the Spot and Memory screens) lie
    /// on a camera's canvas and are as fast at any resolution.
    /// `hand` is the picture that moves: the script need not lie on its canvas.
    public static float CursorScale(UnityEngine.Component hand) =>
        On && hand.GetComponentInParent<UnityEngine.Canvas>()?.rootCanvas is { renderMode: UnityEngine.RenderMode.ScreenSpaceOverlay }
            ? System.Math.Max(1f, System.Math.Min(UnityEngine.Screen.width / 1280f, UnityEngine.Screen.height / 720f)) : 1f;

    /// The size screen's row of trees had the same fault, and its way round was measured in pixels too. `from`:
    /// where the row stood before REROLL moved it in this frame.
    public static void ScrollTrees(UnityEngine.GameObject row, float from)
    {
        var trees = (UnityEngine.RectTransform)row.transform;
        float scale = CursorScale(trees);
        if (scale == 1f) return;
        var position = trees.position;
        position.x = from + (position.x - from) * scale;
        trees.position = position;
        var place = trees.localPosition;
        if (System.Math.Abs(place.x) <= UnityEngine.Screen.width / 2f / scale + trees.sizeDelta.x / 2f + 500f) return;
        place.x = place.x > 0 ? -3500f : 3500f; // REROLL's own places to come back at
        trees.localPosition = place;
    }
}
