using System;
using UnityEngine;

namespace KatamariReroll.Host;

/// REROLL counts drawn frames where it means time: the combo effect, the fallen Prince, the washtub. It was made for
/// 60 a second. With V Sync off or on a slow computer they ran too fast or too slow. In Chef's choice this says how
/// many 1/60 s steps a drawn frame holds: always one in Original REROLL and at an even 60. A very uneven 60 can give
/// none and then two, but takes as long. None in a pause, where REROLL's sparkle ran out unseen. One of these per counter.
public struct FrameSteps
{
    const float Step = 1f / 60f;
    /// After a stall the rest is dropped, so that nothing skips most of its way.
    const int Most = 4;

    float owed;

    public int Take(float delta)
    {
        if (!RerollFixes.On) return 1;
        float frame = delta / Step;
        if (Math.Abs(frame - 1) < .05f) frame = 1; // a 59.94 Hz screen, and a frame a little early or late
        owed += frame;
        // The nearest whole step, so that frames of 10 and 23 ms in turn, still 60 a second, have one each.
        int steps = Math.Max(0, (int)Math.Floor(owed + .5f));
        owed -= steps;
        return Math.Min(steps, Most);
    }

    /// The time of one step, for what adds up time once a step: in Original REROLL the frame's own.
    public static float Length(float delta) => RerollFixes.On ? Step : delta;

    /// The object beside "Current, 3 Egg difference" in 2-player, in degrees. REROLL turns it `tick` each 1/30 s, but
    /// in the pause, where time stands still, each drawn frame. In Chef's choice the pause turns it as fast as the
    /// result does, and as the 1-player pause does.
    public static float Turn(float tick, bool paused) => paused && RerollFixes.On ? 120f * Time.unscaledDeltaTime : tick;

    public static void CountDown(ref int count, int steps) => count = Math.Max(0, count - steps);

    /// The dash glow in 2-player, half a second from nothing to full or back.
    public static void Glow(ref float strength, int steps) => strength = Mathf.Clamp(strength + steps / 30f, 0f, 1f);

    /// GameManager, after each 1/30 s of the mission clock. The simulation takes one such step a drawn frame and makes
    /// up the rest in later frames, a third of a second at most. REROLL's clock took them all at once: under 30 fps
    /// the ball rolled slower and the time ran on. True: this frame has had its step, and the clock waits as the ball does.
    public static bool ClockWaits(ref float owed)
    {
        if (!RerollFixes.On) return false;
        if (owed >= 1f / 3) owed = 0;
        return true;
    }

    /// The Prince's fall at Game Over: 120 steps, and in the one numbered 119 he takes hold of the Earth. No frame
    /// jumps over it, and only one draws it.
    public static int Fall(int step, int steps) => step < 119 ? Math.Min(step + steps, 119) : step + Math.Max(steps, 1);

    /// The washtub on the loser's head: no further than `head`, where it bounces off.
    public static void Drop(Transform tub, ref Vector3 speed, float gravity, float head, int steps)
    {
        for (; steps > 0; steps--)
        {
            speed += new Vector3(0f, gravity, 0f);
            tub.localPosition += speed;
            if (tub.localPosition.y <= head) return;
        }
    }
}
