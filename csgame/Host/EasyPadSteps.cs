using System;
using System.Collections.Generic;
using UnityEngine;

namespace KatamariReroll.Host;

/// Easy controls count frames: the time allowed between two flicks, and the
/// wiggle that charges a dash. REROLL was made for 60 a second. Above that
/// the flicks ran out of time and the wiggle was too quick to count; below it
/// the wiggle was slow, twice as slow at 30. Run them 60 times a second at
/// most, and the wiggle exactly that often. The flicks keep the longer time
/// that a lower frame rate gives them.
internal static class EasyPadSteps
{
    const float Step = 1f / 60f;
    static readonly float[] next = new float[2];

    /// Steps to run in this rendered frame, one at a steady 60 fps. The
    /// simulation takes one 30 Hz step a frame at most and makes up lost time
    /// in later frames, so a wiggle takes two at most and does the same.
    /// wiggle: it taps by itself in 1-player. In 2-player the hands do, and it
    /// ends 45 steps after the last pinch.
    /// ended: the dash started or the Prince is worn out. The simulation says
    /// so for one step only, so a frame that shows it always counts. Not in
    /// 2-player, where neither ends the wiggle and extra steps would shorten it.
    public static int Count(int player, bool wiggle, bool ended) => Count(player, wiggle, ended, Time.time);

    internal static int Count(int player, bool wiggle, bool ended, float now)
    {
        if (now - next[player] > 0.25f) next[player] = now; // Play begins, or a long stall.
        int steps = 0, most = wiggle ? 2 : 1;
        // A quarter step early still counts, so uneven 60 fps frames all do.
        for (; steps < most && now + Step / 4 >= next[player]; steps++) next[player] += Step;
        if (!wiggle) next[player] = Math.Max(next[player], now);
        return wiggle && ended ? Math.Max(steps, 1) : steps;
    }

    // Strokes of the 2-player wiggle (the left stick's way, 1 or -1) that the simulation has not read, and whether the first is on the sticks.
    static readonly Queue<float>[] strokes = { new(), new() };
    static readonly bool[] shown = new bool[2];

    /// In 2-player each pinch and each release pushes the sticks for one frame,
    /// and the simulation reads them 30 times a second. REROLL lost every second
    /// stroke at 60 fps, and a charge needs four with at most 0.2 s between them,
    /// so ordinary pinches charged at 30 fps only. Keep a stroke on the sticks
    /// until it is read, as REROLL keeps a quick turn; one more waits behind it.
    public static void Stroke(int player, ref float left, ref float right)
    {
        var waiting = strokes[player];
        if (left != 0f) waiting.Enqueue(left);
        shown[player] = waiting.Count > 0;
        left = shown[player] ? waiting.Peek() : 0f;
        right = shown[player] ? -left : 0f;
    }

    /// The simulation has read the sticks.
    public static void StrokeRead(int player)
    {
        if (shown[player]) strokes[player].Dequeue();
        shown[player] = false;
    }

    /// Play stopped, or the control type changed.
    public static void DropStrokes(int player)
    {
        strokes[player].Clear();
        shown[player] = false;
    }

    // How far a player's sticks went, for each pad they used: the left stick's left and right, then the right stick's.
    struct Reach { public int stops; public float since, peak; public bool near, stopped, full; }
    static readonly Dictionary<int, Reach[]>[] reaches = { new(), new() };
    static uint reachRevision;

    /// REROLL's pinch and spread want both sticks past 0.8 after easing: 92% of an Xbox 360 stick's
    /// travel, and 91% on Sony pads. A worn stick that stops just short never dashed or turned. Once a
    /// stick was held between 0.64 (80 to 85% of its travel) and there, and went no further, in three such
    /// pushes, that is far enough from then on. A stick that once went past 0.9 is not worn: its pushes
    /// stay REROLL's until the pads change. Each pad has its own sticks, and the keyboard, which always pushes all
    /// the way, says nothing about any. Only a pinch or spread is touched; steering and Normal controls are not.
    public static void WornSticks(int player, ref Vector2 left, ref Vector2 right)
    {
        if (reachRevision != Rewired.ReInput.ControllerRevision)
        {
            reachRevision = Rewired.ReInput.ControllerRevision;
            ForgetSticks();
        }
        WornSticks(player, ref left, ref right, Time.time, Hand(player));
    }

    internal static void ForgetSticks() { foreach (var pads in reaches) pads.Clear(); }

    internal const int Keys = -1;
    const uint StickKeys = 0xFFu << (int)MyGame.InputStatus.KeyMap.StickLeftLeft; // both sticks' directions
    static readonly int[] hands = new int[2];

    /// Whose sticks these are: the number of the pad this player used last, or Keys while a stick's key is down.
    internal static int Hand(int player) =>
        player == 0 && SingletonMonoBehaviour<MyGame.InputController>.Instance is { } input && (input.GetKeyboardInput() & StickKeys) != 0 ? Keys
            : Rewired.ReInput.players.GetPlayer(player).LastUsed?.id ?? 0;

    internal static void WornSticks(int player, ref Vector2 left, ref Vector2 right, float now, int hand = 0)
    {
        if (hand == Keys) return;
        if (hands[player] != hand)
        {
            var before = Sides(player, hands[player]);
            for (int i = 0; i < before.Length; i++) EndPush(ref before[i]); // the pad is let go
            hands[player] = hand;
        }
        var sides = Sides(player, hand);
        bool opposed = left.x * right.x < 0 && Mathf.Abs(left.y) < 0.3f && Mathf.Abs(right.y) < 0.3f;
        bool l = Reaches(sides, 0, left, opposed, now), r = Reaches(sides, 2, right, opposed, now);
        if (!l || !r) return;
        if (Mathf.Abs(left.x) <= 0.8f) left.x = Mathf.Sign(left.x) * 0.81f;
        if (Mathf.Abs(right.x) <= 0.8f) right.x = Mathf.Sign(right.x) * 0.81f;
    }

    static Reach[] Sides(int player, int hand)
    {
        if (!reaches[player].TryGetValue(hand, out var sides)) reaches[player][hand] = sides = new Reach[4];
        return sides;
    }

    // Whether this stick is pushed far enough for a pinch or spread, by REROLL's rule or for a worn stick.
    static bool Reaches(Reach[] sides, int stick, Vector2 at, bool opposed, float now)
    {
        ref var side = ref sides[at.x < 0 ? stick : stick + 1];
        ref var other = ref sides[at.x < 0 ? stick + 1 : stick];
        EndPush(ref other);
        float push = Mathf.Abs(at.x);
        side.full |= push > 0.9f;
        side.peak = Mathf.Max(side.peak, push);
        if (push < 0.3f) EndPush(ref side);
        // Easing squared both parts, so their sum is the square of how far the stick is from its center.
        if (!opposed || push < 0.64f || push + Mathf.Abs(at.y) > 0.9f) side.near = false;
        else
        {
            if (!side.near) { side.near = true; side.since = now; }
            // Held there, not on the way through.
            side.stopped |= now - side.since >= 0.015f;
        }
        return opposed && (push > 0.8f || side.near && !side.full && side.stops >= 3);
    }

    // A push that met REROLL's rule at any point teaches nothing: that stick reaches far enough.
    static void EndPush(ref Reach side)
    {
        if (side.stopped && side.peak <= 0.8f) side.stops++;
        side.near = side.stopped = false; side.peak = 0;
    }

    /// Whether a stick is still pushed after a flick. REROLL waited for both
    /// sticks to read exactly zero in one frame, so a worn stick that rests off
    /// center never turned or dashed, and thumbs that let go one after the
    /// other often did not. Its own 2-player wiggle calls a stick let go below
    /// 0.3 (after easing, which squares it).
    public static bool Pushed(Vector2 stick) => stick.sqrMagnitude > 0.3f;

    /// REROLL ignores the sticks until the dash starts. A bump cancels the
    /// charge, over and over while the katamari rubs along a wall, and tutorial
    /// page 1 never lets it start. After two seconds, longer than two full
    /// charges at any size, any push but the pinch takes the Prince over again.
    /// The sticks are eased here, and 0.3 is what REROLL lets end a pinch.
    public static bool TakesOver(int steps, Vector2 left, Vector2 right) => steps > 120 && (Far(left) || Far(right)) && !Pinch(left, right);

    static bool Far(Vector2 stick) => Mathf.Abs(stick.x) >= 0.3f || Mathf.Abs(stick.y) >= 0.3f;

    // The dash move: the left stick right and the right stick left.
    static bool Pinch(Vector2 left, Vector2 right) =>
        left.x >= 0.3f && right.x <= -0.3f && Mathf.Abs(left.y) < 0.3f && Mathf.Abs(right.y) < 0.3f;
}
