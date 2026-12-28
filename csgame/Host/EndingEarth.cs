using KatamariReroll.Host.Render;
using UnityEngine;

namespace KatamariReroll.Host;

/// The globe of the playable credits, with Smooth motion. Its script turns it every drawn frame, before the tick: the
/// countries, which the tick places, lie where the globe was a tick ago. So the tick gives the globe the turn that its
/// script read just before, and both are drawn blended between the same two.
public static class EndingEarth
{
    static Transform globe;
    static Quaternion turn;

    /// The globe's script, each frame.
    public static void Turn(Transform transform, Quaternion rotation)
    {
        globe = transform;
        turn = rotation;
        if (!RenderInterpolation.Enabled || transform.interpolationSlot < 0) transform.rotation = rotation;
    }

    /// A tick has placed the countries.
    public static void Tick()
    {
        if (!RenderInterpolation.Enabled || ReferenceEquals(globe, null)) return;
        if (globe.destroyed) { globe = null; return; }
        globe.rotation = turn;
        RenderInterpolation.Track(globe);
    }
}
