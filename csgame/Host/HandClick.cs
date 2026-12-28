using UnityEngine;

namespace KatamariReroll.Host;

/// The Collection's menu, Locations, Size Chart and Photo Album: a hand glides after the mouse pointer for about a second, and REROLL
/// opens what the hand is on, so that a quick click opened the entry the pointer had left, one on the way, or none. In
/// Chef's choice the click brings the hand to the pointer first, and what it touches there is opened. A hand at rest,
/// or moved by the stick, chooses as before. Original REROLL keeps its own way.
internal static class HandClick
{
    static Cursor coming;
    static float step;
    static bool placed;

    /// Whether to open what the hand is on now. `down`: confirm or a click came in this frame. `steps`: the physics steps after
    /// which the page knows what that is; the Photo Album takes what the hand stays on, one step after it touched it.
    public static bool Select(Cursor hand, bool down, int steps = 1)
    {
        if (coming != null && coming == hand)
        {
            // By now the page has held the hand back at its edge, as it does whenever the pointer lies further out. The hand
            // touches things in the physics step: until then it stays there.
            if (!placed) { placed = true; step = Time.fixedTime; return false; }
            if (Time.fixedTime - step < (steps - .5f) * Time.fixedDeltaTime) return false;
            coming = null;
            hand.enabled = true;
            return true;
        }
        coming = null;
        if (!down || !RerollFixes.On || !Input.GetMouseButtonDown(0) || !hand.PortArrive()) return down;
        coming = hand;
        placed = false;
        step = Time.fixedTime;
        hand.enabled = false;
        return false;
    }
}
