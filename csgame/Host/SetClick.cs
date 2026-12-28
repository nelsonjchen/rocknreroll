using UnityEngine;

namespace KatamariReroll.Host;

/// The Collection's categories by mouse. With a set lit, REROLL opened it at any press of the left button, wherever
/// the pointer was, so nobody could click another thing or the page's arrow. In Chef's choice a click on the lit set
/// itself opens it. Confirm on keys and pads opens it as before, and Original REROLL keeps its rule.
public static class SetClick
{
    static int clicked = -1;

    /// The lit set was clicked. False: REROLL goes on, and lights it again.
    public static bool Clicked()
    {
        if (!RerollFixes.On) return false;
        clicked = Time.frameCount;
        return true;
    }

    /// Whether the lit set opens in this frame. The EventSystem hands out the clicks before MonoScene runs.
    public static bool Opens(MyGame.InputController input) => clicked == Time.frameCount || input.IsSelectDown(0, isMouse: !RerollFixes.On);
}
