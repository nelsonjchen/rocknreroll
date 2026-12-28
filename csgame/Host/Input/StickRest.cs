using System;
using UnityEngine;

namespace KatamariReroll.Host;

/// REROLL's cousin select takes Confirm, and listens to Player 2's right stick, only while a stick reads
/// exactly zero. A worn stick that comes to rest past its pad's dead zone (15% on a DualShock 4, DualSense
/// or Switch Pro, 20% on an Xbox One pad, 25% on a 360's) never does, so its player could not choose a cousin.
/// Those two places ask this instead. Nothing the game rolls or points with changes.
public static class StickRest
{
    // After the dead zone. Rest at 32% of the travel on a 15% pad still counts, and half of REROLL's own
    // threshold for a pushed direction (0.4) is still a push.
    const float Limit = 0.2f;

    public static bool AtRest(Vector2 axis) => MathF.Abs(axis.x) < Limit && MathF.Abs(axis.y) < Limit;

    // The star sky turns at full speed for any stick that isn't exactly zero, and settles on a star only for one
    // that is. A small push aims there too, so a stick counts as let go only once it has also kept still.
    const float SkyLimit = 0.1f, Still = 0.02f, Seconds = 0.5f;
    static Vector2 stillAt;
    static float stillSince;

    /// Player 1's left stick for the star sky: zero while it only rests off centre (Chef's choice).
    public static Vector2 Pushed(MyGame.InputPadBase pad)
    {
        var axis = pad.GetAxis(MyGame.InputStatus.StickMap.StickLeft);
        if (axis == Vector2.zero || !PadFixes.On) return axis;
        bool still = MathF.Abs(axis.x - stillAt.x) < Still && MathF.Abs(axis.y - stillAt.y) < Still;
        if (!still || MathF.Abs(axis.x) >= SkyLimit || MathF.Abs(axis.y) >= SkyLimit) (stillAt, stillSince) = (axis, Time.unscaledTime);
        return Time.unscaledTime - stillSince >= Seconds ? Vector2.zero : axis;
    }
}
