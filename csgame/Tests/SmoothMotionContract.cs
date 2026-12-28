using System;
using System.Collections.Generic;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: where Smooth motion draws a katamari and what is stuck to it, between two ticks.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/smooth_motion_contract.tscn
/// - On a fast spin a stuck thing keeps its distance from the ball's centre and its place on the drawn ball.
/// - The tick that sticks or loses it, and everything loose, is blended straight, as before.
/// - When the ball jumps (a royal warp), what is stuck to it is drawn with it.
/// - The mark on a katamari under water, put at the tick's place every frame, is drawn at the drawn ball.
/// - A wheel or a windmill's sails turn between their two ticks, on a thing that stands, rolls or jumps; not from where
///   they were when the thing was last on show.
/// - A copy that its script puts at the tick's place each frame is drawn where its original is drawn.
/// - A dash, a jump view and a Quick Turn start at full speed: the katamari, what is stuck to it, its Prince and its
///   camera are drawn on the way. Put elsewhere, with word or without, they are drawn there at once.
/// - With two katamari each thing follows its own, or none: never the other player's.
public partial class SmoothMotionContract : Node
{
    int checks, failures;
    void Check(bool condition, string label) { checks++; if (!condition) failures++; GD.Print((condition ? "  ok " : "  NOT ") + label); }

    static readonly Dictionary<U.Transform, List<RendererBridge>> noDraws = new();
    readonly U.Transform ball = new U.GameObject("ball").transform, other = new U.GameObject("other ball").transform;
    readonly U.Transform pin = new U.GameObject("pin").transform, theirs = new U.GameObject("their pin").transform, loose = new U.GameObject("loose").transform;
    static readonly U.Vector3 offset = new(0, .3f, .1f), away = new(5, 0, 0);

    static U.Quaternion Turn(float degrees) => U.Quaternion.Euler(degrees, 0, 0);
    static void Put(U.Transform t, U.Vector3 position, U.Quaternion rotation) { t.position = position; t.rotation = rotation; }
    static U.Vector3 At(U.Transform t) { RenderInterpolation.Drawn(t, out var position, out _); return position; }
    static bool Near(U.Vector3 a, U.Vector3 b) => (a - b).magnitude < 1e-4f;
    /// Its distance from the ball as drawn, over the simulation's.
    static float Reach(U.Transform thing, U.Transform on) => (At(thing) - At(on)).magnitude / offset.magnitude;

    /// One tick of the simulation: the ball rolls forward, `stuck` things turn with it.
    void Tick(U.Vector3 centre, float degrees, bool stuck = true, bool two = false)
    {
        Put(ball, centre, Turn(degrees)); RenderInterpolation.TrackBall(ball);
        if (stuck) Put(pin, centre + Turn(degrees) * offset, Turn(degrees)); else pin.position += new U.Vector3(0, .2f, 0);
        RenderInterpolation.Track(pin, stuck);
        if (two)
        {
            Put(other, away - centre, Turn(-degrees)); RenderInterpolation.TrackBall(other);
            Put(theirs, away - centre + Turn(-degrees) * offset, Turn(-degrees)); RenderInterpolation.Track(theirs, true);
        }
        loose.position += new U.Vector3(.02f, 0, 0); RenderInterpolation.Track(loose);
        RenderInterpolation.EndTick();
    }

    static void Draw(float alpha) { RenderInterpolation.SetAlpha(alpha); RenderInterpolation.Present(noDraws); }

    void Fresh() { RenderInterpolation.Reset(); loose.position = U.Vector3.zero; }

    void Sudden()
    {
        var prince = new U.GameObject("Prince").transform; var camera = new U.GameObject("camera").transform;
        static U.Vector3 Ahead(float z) => new(0, 0, z);
        // `size`: the katamari's diameter. The things stuck to it turn a tick before it does, as some dashes start.
        void Go(float size, float at, float eye, float degrees)
        {
            Put(ball, Ahead(at), Turn(0)); RenderInterpolation.TrackBall(ball, size);
            Put(prince, Ahead(at - size), Turn(0)); RenderInterpolation.TrackPlayer(prince, ball);
            Put(camera, new U.Vector3(0, eye, at - 2 * size), Turn(0)); RenderInterpolation.TrackPlayer(camera);
            Put(pin, Ahead(at) + Turn(degrees) * new U.Vector3(0, size / 2, 0), Turn(degrees)); RenderInterpolation.Track(pin, true);
            loose.position += new U.Vector3(.02f, 0, 0); RenderInterpolation.Track(loose);
            RenderInterpolation.EndTick();
        }
        void Drawn(string what, bool between, params (U.Transform Thing, U.Vector3 From)[] things)
        {
            foreach (float alpha in new[] { 0f, .5f })
            {
                Draw(alpha);
                foreach (var (thing, from) in things)
                {
                    var place = between ? U.Vector3.Lerp(from, thing.position, alpha) : thing.position;
                    Check(Near(At(thing), place), $"{what}, {alpha} between: the {thing.name} {(At(thing) - place).magnitude:0.00} m off");
                }
            }
        }

        // Recorded from the original: from 0 to half its diameter in one tick.
        foreach (float size in new[] { .2f, 1f, 3f, 30f })
        {
            Fresh();
            for (int tick = 0; tick < 5; tick++) Go(size, 0, 1, 0);
            var (was, his, eye, stuck) = (ball.position, prince.position, camera.position, pin.position);
            Go(size, .5f * size, 1, 100);
            Drawn($"A dash of a katamari of {size} m", true, (ball, was), (prince, his), (camera, eye), (pin, stuck));
            (was, his, eye) = (ball.position, prince.position, camera.position);
            Go(size, size, 1, 200);
            Drawn("    its second tick", true, (ball, was), (prince, his), (camera, eye));
        }

        Fresh();
        for (int tick = 0; tick < 5; tick++) Go(.1f, 0, 0, 0);
        var low = camera.position; Go(.1f, 0, 1.57f, 0);
        Drawn("A jump view", true, (camera, low), (ball, ball.position));
        low = camera.position; Go(.1f, 0, 3.13f, 0);
        Drawn("    its second tick", true, (camera, low));

        // He is lifted with the camera. What stops the view early puts him back at once, and the camera comes down.
        foreach (float size in new[] { .1f, 1f, 30f })
        {
            void Lift(float height, float eye, bool view = true)
            {
                Put(ball, Ahead(0), Turn(0)); RenderInterpolation.TrackBall(ball, size);
                Put(prince, new U.Vector3(0, height, -.7f * size), Turn(0)); RenderInterpolation.TrackPlayer(prince, ball, view);
                Put(camera, new U.Vector3(0, eye, -2 * size), Turn(0)); RenderInterpolation.TrackPlayer(camera);
                RenderInterpolation.EndTick();
            }
            Fresh();
            float top = Math.Max(3, 1.5f * size);
            for (int tick = 0; tick < 5; tick++) Lift(0, size, false);
            var stood = prince.position; Lift(.08f * top, 2 * size);
            Drawn($"Lifted from a katamari of {size} m", true, (prince, stood));
            for (int tick = 0; tick < 5; tick++) Lift(top, 2 * top);
            var high = camera.position; Lift(0, 1.6f * top, false);
            Drawn("    and put back", false, (prince, default));
            Drawn("    while the camera comes down", true, (camera, high));
        }

        // Beside a katamari of 500 m (Make a Star 10) he stands as far from its middle as he is lifted above it.
        Fresh();
        void Beside(float height, bool view = true)
        {
            Put(ball, U.Vector3.zero, Turn(0)); RenderInterpolation.TrackBall(ball, 500);
            Put(prince, new U.Vector3(0, height, -245), Turn(0)); RenderInterpolation.TrackPlayer(prince, ball, view);
            RenderInterpolation.EndTick();
        }
        for (int tick = 0; tick < 5; tick++) Beside(350);
        Beside(-250, false);
        Drawn("Put back beside a katamari of 500 m", false, (prince, default));
        Fresh();
        for (int tick = 0; tick < 5; tick++) Beside(350);
        foreach (float height in new[] { 200f, 50, -100, -250 }) // let down from the view in a few ticks
        {
            var from = prince.position; Beside(height);
            Drawn($"Let down to {height} m beside it", true, (prince, from));
        }

        // Rolling over a thing that sticks out: he stands as high as the point it turns on, and drops when that lets go. From a
        // recorded Make a Star 6: diameter, his height over the middle before and after, how far the ball rises and goes on.
        foreach (var (size, over, under, rises, on) in new[] { (2.89f, -1.445f, -2.245f, .05f, .067f), (2.2f, -.167f, -1.565f, .02f, .139f), (4.99f, -.294f, -2.495f, -.13f, .04f), (6.48f, -.002f, -3.24f, .19f, .024f) })
        {
            Fresh();
            float at = 0, up = 0;
            void Roll(float height)
            {
                Put(ball, new U.Vector3(0, up, at), Turn(0)); RenderInterpolation.TrackBall(ball, size);
                Put(prince, new U.Vector3(0, up + height, at - .5f * size), Turn(0)); RenderInterpolation.TrackPlayer(prince, ball);
                RenderInterpolation.EndTick();
            }
            for (int tick = 0; tick < 5; tick++) { at += on; Roll(over); }
            var (was, his) = (ball.position, prince.position);
            at += on; up += rises; Roll(under);
            Drawn($"Rolling, a katamari of {size} m comes off a thing", true, (ball, was), (prince, his));
        }

        // The royal warp recorded in mission 22, once with word of it.
        foreach (bool said in new[] { true, false })
        {
            Fresh();
            for (int tick = 0; tick < 5; tick++) Go(.83f, .1f * tick, 1, 10 * tick);
            if (said) RenderInterpolation.SnapAll();
            Go(.83f, 4.4f, 1.1f, 0);
            Drawn($"Put 4 m away{(said ? "" : ", and nobody said so")}", false, (ball, default), (prince, default), (camera, default), (pin, default));
            var (was, his) = (ball.position, prince.position);
            Go(.83f, 4.5f, 1.1f, 10);
            Drawn("    the next tick", true, (ball, was), (prince, his));
        }

        // Stuck to one katamari, and in the next tick to another.
        Fresh();
        for (int tick = 0; tick < 6; tick++)
        {
            Put(ball, U.Vector3.zero, Turn(0)); RenderInterpolation.TrackBall(ball, 1);
            Put(other, away, Turn(0)); RenderInterpolation.TrackBall(other, 1);
            Put(pin, (tick < 5 ? U.Vector3.zero : away) + new U.Vector3(0, .5f, 0), Turn(0)); RenderInterpolation.Track(pin, true);
            RenderInterpolation.EndTick();
        }
        Drawn("From one katamari to another", false, (pin, default));

        // A loose thing has only its own steps to tell.
        Fresh();
        for (int tick = 0; tick < 5; tick++) Go(1, 0, 1, 0);
        loose.position += new U.Vector3(3, 0, 0); Go(1, 0, 1, 0);
        Drawn("A loose thing put elsewhere", false, (loose, default));
        Fresh();
    }

    /// The streak of a thing knocked off, sampled as the renderer does it: after the frame's poses are known.
    void Streak()
    {
        var streak = new U.GameObject("streak").AddComponent<U.TrailRenderer>();
        streak.time = .4f; streak.minVertexDistance = .001f; streak.transform.SetParent(loose, false);
        using var bridge = new TrailBridge(streak, GetViewport().FindWorld3D().Scenario);
        var history = (TrailHistory)typeof(TrailBridge).GetField("history", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(bridge);
        Fresh();
        float worst = 0, jumped = -1;
        for (int frame = 0; frame < 24; frame++)
        {
            if (frame % 2 == 0)
            {
                loose.position += new U.Vector3(frame == 16 ? 5 : .05f, 0, 0);
                RenderInterpolation.Track(loose); RenderInterpolation.EndTick();
            }
            Draw(frame % 2 * .5f);
            U.PlayerLoop.time += 1 / 60f; U.PlayerLoop.frameCount++;
            bridge.Flush(1);
            if (frame < 4) continue;
            float off = (history.Visible[^1] - At(loose)).magnitude;
            worst = Math.Max(worst, off);
            if (frame == 16) jumped = (history.Visible[^1] - loose.position).magnitude;
        }
        Check(worst < 1e-4f, $"A streak starts at the thing as it is drawn: {worst:0.000} m off at most");
        Check(jumped is >= 0 and < 1e-4f, $"    also where it is put elsewhere: {jumped:0.000} m off its new place");
        U.Object.DestroyImmediate(streak.gameObject);
        Fresh();
    }

    void PartsAndCopies()
    {
        static bool Same(U.Quaternion a, U.Quaternion b) => Math.Abs(U.Quaternion.Dot(a, b)) > .99999f;
        U.Quaternion Facing(U.Transform t) { RenderInterpolation.Drawn(t, out _, out var facing); return facing; }
        U.Quaternion Sail(float degrees) => U.Quaternion.Euler(0, 0, degrees);
        var hub = new U.Vector3(0, .5f, .2f);
        var wheel = new U.GameObject("wheel").transform; var bolt = new U.GameObject("bolt").transform;
        bolt.SetParent(wheel, false); bolt.localPosition = new U.Vector3(.1f, 0, 0);

        Fresh();
        var mill = new U.GameObject("windmill").transform; mill.position = new U.Vector3(3, 0, 0); mill.rotation = Turn(30); mill.localScale = new U.Vector3(2, 2, 2);
        wheel.SetParent(mill, false);
        RenderInterpolation.PlacePart(wheel, hub, Sail(0)); RenderInterpolation.EndTick();
        for (int tick = 1; tick < 4; tick++) { RenderInterpolation.PlacePart(wheel, hub, Sail(8 * tick)); RenderInterpolation.EndTick(); }
        foreach (float alpha in new[] { 0f, .25f, .5f, 1f })
        {
            Draw(alpha);
            var turn = Sail(16 + 8 * alpha);
            Check(Same(Facing(wheel), mill.rotation * turn) && Near(At(wheel), wheel.position), $"A windmill's sails, {alpha} between two ticks");
            Check(Near(At(bolt), mill.TransformPoint(hub + turn * bolt.localPosition)), "    and what is on them");
        }
        Check(RenderInterpolation.ActiveCount == 1, "    the windmill itself is not blended");
        RenderInterpolation.PlacePart(wheel, hub, Sail(24)); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Same(Facing(wheel), wheel.rotation), "    they stop: drawn at rest");
        RenderInterpolation.PlacePart(wheel, hub, Sail(24)); RenderInterpolation.EndTick();
        Check(RenderInterpolation.ActiveCount == 0, "    and no longer blended");
        RenderInterpolation.PlacePart(wheel, hub, Sail(32)); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Same(Facing(wheel), mill.rotation * Sail(28)), "    they start: blended from the first tick");
        wheel.localRotation = Sail(90); Draw(.5f);
        Check(Same(Facing(wheel), wheel.rotation), "    turned outside a tick: drawn as it is");

        // A thing out of sight keeps its parts as they were; the simulation turns on.
        Fresh();
        RenderInterpolation.PlacePart(wheel, hub, Sail(24)); RenderInterpolation.EndTick(); Draw(1f);
        RenderInterpolation.PlacePart(wheel, hub, Sail(150)); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Same(Facing(wheel), wheel.rotation), "    on show again: drawn where they are, without a sweep from where they were last seen");
        RenderInterpolation.PlacePart(wheel, hub, Sail(158)); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Same(Facing(wheel), mill.rotation * Sail(154)), "    and blended from the next tick");

        // A car on a fast ball: its wheels turn, then stand.
        Fresh();
        wheel.SetParent(pin, false); pin.localScale = new U.Vector3(.5f, .5f, .5f);
        for (int tick = 0; tick < 8; tick++)
        {
            Put(ball, new U.Vector3(0, 0, .1f * tick), Turn(60 * tick)); RenderInterpolation.TrackBall(ball);
            Put(pin, ball.position + Turn(60 * tick) * offset, Turn(60 * tick)); RenderInterpolation.Track(pin, true);
            float angle = 20 * Math.Min(tick, 4);
            RenderInterpolation.PlacePart(wheel, hub, Sail(angle)); RenderInterpolation.EndTick();
            if (tick < 2) continue;
            Draw(.5f);
            var turn = Sail(tick <= 4 ? angle - 10 : angle);
            RenderInterpolation.Drawn(pin, out var place, out var facing);
            if (!Same(Facing(wheel), facing * turn) || !Near(At(wheel), place + facing * hub * .5f) || !Near(At(bolt), place + facing * (hub + turn * bolt.localPosition) * .5f))
                Check(false, $"A wheel of a car on a fast ball, tick {tick}: {(At(wheel) - place - facing * hub * .5f).magnitude:0.0000} off the car");
        }
        Check(true, "A wheel of a car on a fast ball");
        // The car jumps.
        Put(ball, new U.Vector3(50, 0, 0), Turn(0)); RenderInterpolation.TrackBall(ball);
        Put(pin, ball.position + offset, Turn(0)); RenderInterpolation.Track(pin, true);
        RenderInterpolation.PlacePart(wheel, hub, Sail(100)); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Near(At(wheel), wheel.position), "    the ball jumps: the wheel stays on the car");
        wheel.SetParent(null, false); pin.localScale = U.Vector3.one;

        // Whichever of the two was tracked first.
        foreach (bool first in new[] { true, false })
        {
            Fresh();
            var copy = new U.GameObject("copy").transform; var hat = new U.GameObject("hat").transform; hat.SetParent(copy, false); hat.localPosition = hub;
            if (first) RenderInterpolation.Copy(copy, loose);
            for (int tick = 0; tick < 3; tick++) { Put(loose, new U.Vector3(.02f * tick, 0, 0), Turn(10 * tick)); RenderInterpolation.Track(loose); RenderInterpolation.EndTick(); }
            foreach (float alpha in new[] { .25f, .5f, 1f })
            {
                Put(copy, loose.position, loose.rotation); RenderInterpolation.Copy(copy, loose); Draw(alpha);
                Check(Near(At(copy), At(loose)) && Same(Facing(copy), Facing(loose)) && Near(At(hat), At(loose) + Facing(loose) * hub), $"A copy, {alpha} between: where its original is drawn");
            }
            Draw(.5f);
            Check(Near(At(copy), At(loose)), "    and in a frame in which its script does nothing");
        }
        loose.rotation = Turn(0);
        Fresh();
    }

    /// What stood still and is moved by a tick. `size`: the katamari's diameter, which rolls a quarter of it in a tick, faster than any dash.
    void FirstSteps()
    {
        foreach (float size in new[] { .1f, 1f, 30f }) foreach (bool sticks in new[] { true, false })
        {
            Fresh();
            U.Vector3 Centre(int tick) => new(0, 0, .25f * size * tick);
            var stood = Centre(4) + new U.Vector3(0, .1f * size, .5f * size);
            Put(pin, stood, Turn(0));
            for (int tick = 0; tick < 5; tick++) { Put(ball, Centre(tick), Turn(30 * tick)); RenderInterpolation.TrackBall(ball); RenderInterpolation.EndTick(); }
            void Move(int tick)
            {
                Put(ball, Centre(tick), Turn(30 * tick)); RenderInterpolation.TrackBall(ball);
                RenderInterpolation.Starts(pin);
                Put(pin, sticks ? Centre(tick) + Turn(30 * (tick - 4)) * (stood - Centre(4)) : stood + new U.Vector3(0, 0, .4f * size * (tick - 4)), Turn(30 * (tick - 4)));
                RenderInterpolation.Track(pin, sticks); RenderInterpolation.EndTick();
            }
            string what = $"{(sticks ? "Rolled up" : "Bumped away")} by a katamari of {size} m";
            Move(5);
            foreach (float alpha in new[] { 0f, .5f, 1f })
            {
                Draw(alpha);
                RenderInterpolation.Drawn(pin, out var place, out var facing);
                float off = (place - U.Vector3.Lerp(stood, pin.position, alpha)).magnitude / size;
                Check(off < 1e-3f && Math.Abs(U.Quaternion.Dot(facing, Turn(30 * alpha))) > .9999f, $"{what}, {alpha} into its first tick: {off:0.00} of the katamari's size off its way");
            }
            var from = pin.position; var held = ball.position; Move(6); Draw(.5f);
            var next = sticks ? At(ball) + Turn(45) * (stood - Centre(4)) : U.Vector3.Lerp(from, pin.position, .5f);
            Check((At(pin) - next).magnitude < 1e-3f * size, "    and its second");
        }
        // The katamari stood still for a while, and what is on it is no longer tracked; a charge from rest turns it 117 degrees at once.
        foreach (float degrees in new[] { 30f, 117f })
        {
            Fresh();
            for (int tick = 0; tick < 5; tick++) Tick(U.Vector3.zero, 0);
            Draw(1);
            for (int tick = 0; tick < 3; tick++) { RenderInterpolation.TrackBall(ball); RenderInterpolation.EndTick(); }
            Check(RenderInterpolation.ActiveCount == 1, $"A katamari at rest: only it is tracked ({RenderInterpolation.ActiveCount})");
            Put(ball, new(0, 0, .1f), Turn(degrees)); RenderInterpolation.TrackBall(ball);
            RenderInterpolation.Starts(pin, true);
            Put(pin, ball.position + Turn(degrees) * offset, Turn(degrees)); RenderInterpolation.Track(pin, true);
            RenderInterpolation.EndTick();
            foreach (float alpha in new[] { .25f, .5f })
            {
                Draw(alpha);
                Check(Math.Abs(Reach(pin, ball) - 1) < 1e-3f, $"Long on the katamari, which starts with {degrees} degrees, {alpha} into it: {Reach(pin, ball):0.00} of its distance from the centre ({(At(ball) - ball.position).magnitude:0.000}, {(At(pin) - pin.position).magnitude:0.000} m behind the tick)");
            }
        }
        // One that walks is knocked away much faster than it walked: drawn on its way, as one that stood is.
        foreach (float size in new[] { .1f, 2f, 30f })
        {
            Fresh();
            U.Vector3 step = new(0, .1f * size, .15f * size), stood = default;
            for (int tick = 0; tick < 6; tick++)
            {
                Put(ball, new U.Vector3(0, 0, .13f * size * (tick - 5)), Turn(30 * tick)); RenderInterpolation.TrackBall(ball, size);
                stood = pin.position;
                Put(pin, tick < 5 ? new U.Vector3(.02f * size * tick, 0, .5f * size) : stood + step, Turn(0));
                RenderInterpolation.Track(pin);
                if (tick == 4) stood = pin.position;
                RenderInterpolation.EndTick();
                if (tick == 4) RenderInterpolation.Starts(pin);
            }
            foreach (float alpha in new[] { 0f, .5f })
            {
                Draw(alpha);
                Check((At(pin) - U.Vector3.Lerp(stood, pin.position, alpha)).magnitude < 1e-3f * size, $"A walker knocked away by a katamari of {size} m, {alpha} into the tick: {(At(pin) - U.Vector3.Lerp(stood, pin.position, alpha)).magnitude / size:0.00} of its size off its way");
            }
        }
        // Put elsewhere: no way there is drawn, whether it moved before or not.
        Fresh();
        for (int tick = 0; tick < 4; tick++) { Put(ball, U.Vector3.zero, Turn(0)); RenderInterpolation.TrackBall(ball, 1); loose.position = new U.Vector3(0, 0, 20 + .05f * tick); RenderInterpolation.Track(loose); RenderInterpolation.EndTick(); }
        RenderInterpolation.Starts(loose); loose.position = new U.Vector3(0, 0, 35); RenderInterpolation.Track(loose); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Near(At(loose), loose.position), "A walker put far away: drawn there at once");
        Fresh();
        Tick(U.Vector3.zero, 0); loose.position = new U.Vector3(0, 0, 1); RenderInterpolation.EndTick(); RenderInterpolation.EndTick();
        RenderInterpolation.Starts(loose); loose.position = new U.Vector3(0, 0, 40); RenderInterpolation.Track(loose); RenderInterpolation.EndTick(); Draw(.5f);
        Check(Near(At(loose), loose.position), "A standing thing put far away: drawn there at once");
        Fresh();
    }

    public override void _Ready()
    {
        int code = 0;
        try
        {
            if (!RenderInterpolation.Enabled) throw new Exception("Smooth motion is off here: run this with a scratch HOME");
            U.Vector3 Roll(int tick) => new(0, 0, .1f * tick);

            for (int tick = 0; tick < 5; tick++) Tick(Roll(tick), 60 * tick);
            foreach (float alpha in new[] { .25f, .5f, .75f })
            {
                Draw(alpha);
                Check(Math.Abs(Reach(pin, ball) - 1) < 1e-3f, $"60 degrees a tick, {alpha} between: a pin is {Reach(pin, ball):0.0000} of its distance from the centre");
                RenderInterpolation.Drawn(ball, out var centre, out var turned); RenderInterpolation.Drawn(pin, out var place, out var facing);
                Check(Near(place, centre + turned * offset), $"{alpha} between: in its place on the drawn ball");
                Check(Math.Abs(U.Quaternion.Dot(turned, facing)) > .99999f, $"{alpha} between: turned with it");
                Check(Near(centre, U.Vector3.Lerp(Roll(3), Roll(4), alpha)), $"{alpha} between: the ball itself where it was drawn before");
                Check(Near(At(loose), new U.Vector3(.02f * (4 + alpha), 0, 0)), $"{alpha} between: a loose thing blended straight");
            }
            Draw(1);
            Check(Near(At(pin), pin.position), "At the tick, the tick's own place");

            // Lost, then picked up again: that tick's step is a straight one.
            var before = pin.position; Tick(Roll(5), 300, stuck: false); Draw(.5f);
            Check(Near(At(pin), U.Vector3.Lerp(before, pin.position, .5f)), "The tick that loses it: blended straight");
            before = pin.position; Tick(Roll(6), 360); Draw(.5f);
            Check(Near(At(pin), U.Vector3.Lerp(before, pin.position, .5f)), "The tick that sticks it: blended straight");
            Tick(Roll(7), 420); Draw(.5f);
            Check(Math.Abs(Reach(pin, ball) - 1) < 1e-3f, $"The next tick: {Reach(pin, ball):0.0000}");

            var mark = new U.GameObject("mark").transform;
            foreach (float alpha in new[] { .25f, .5f, 1f })
            {
                // Its script turns it to the camera, so it is written again each frame, and stands still in none.
                Put(mark, ball.position, Turn(20 + 10 * alpha)); RenderInterpolation.Follow(mark, ball); Draw(alpha);
                RenderInterpolation.Drawn(mark, out var place, out var facing);
                Check(Near(place, At(ball)) && (alpha == 1 || !Near(place, ball.position)), $"The mark, {alpha} between: {(place - At(ball)).magnitude:0.0000} off the drawn ball");
                Check(Math.Abs(U.Quaternion.Dot(facing, mark.rotation)) > .99999f, "    turned as its script turned it");
            }

            // Far away in one tick.
            Tick(new U.Vector3(50, 0, 0), 480); Draw(.5f);
            Put(mark, ball.position, Turn(0)); RenderInterpolation.Follow(mark, ball); Draw(.5f);
            Check(Near(At(mark), ball.position), "    and so is the mark");
            Check(Near(At(ball), ball.position) && Near(At(pin), pin.position), $"The ball jumps: it and the pin are at the new place ({(At(pin) - pin.position).magnitude:0.####} off)");
            Tick(new U.Vector3(50, 0, .1f), 540); Draw(.5f);
            Check(Math.Abs(Reach(pin, ball) - 1) < 1e-3f, $"After the jump: {Reach(pin, ball):0.0000}");

            // A slow ball starting to spin: the pin's own step grows more than fourfold, which alone would look like a jump.
            Fresh();
            Tick(Roll(0), 0); Tick(Roll(0), 1); Tick(Roll(0), 2); Tick(Roll(0), 72); Draw(.5f);
            Check(Near(At(pin), Turn(37) * offset), "A sudden spin: the pin is blended with the ball");

            // Moved by something other than a tick.
            Tick(Roll(1), 100); ball.position += new U.Vector3(0, 1, 0); Draw(.5f);
            Check(Near(At(pin), pin.position), "The ball moved outside a tick: the pin at its own place");

            Fresh();
            for (int tick = 0; tick < 4; tick++) Tick(Roll(tick), 50 * tick, two: true);
            Draw(.5f);
            Check(Math.Abs(Reach(pin, ball) - 1) < 1e-3f && Math.Abs(Reach(theirs, other) - 1) < 1e-3f, $"Two katamari: {Reach(pin, ball):0.0000} and {Reach(theirs, other):0.0000}");

            // A dash can turn the stuck things a tick before the ball. For those two ticks a thing is not in its own ball's
            // frame, and is blended straight (37 % short at 102 degrees, as ever): the other ball must not carry it off.
            const float reach = .05f; float worst = 0; string worstAt = "nowhere";
            foreach (float far in new[] { .1f, .15f, .25f, .35f, .5f, 1f, 2f, 4f, 8f }) foreach (float spin in new[] { -100f, -60f, -40f, -25f, -20f, -15f, -10f, -5f, 0f, 5f, 10f, 15f, 20f, 25f, 40f, 60f, 100f })
            for (int start = 0; start < 360; start += 15) foreach (var axis in new[] { U.Vector3.right, U.Vector3.up, U.Vector3.forward })
            {
                Fresh(); var there = new U.Vector3(0, 0, far); U.Vector3 was = default;
                for (int tick = 0; tick < 6; tick++)
                {
                    Put(ball, U.Vector3.zero, Turn(tick >= 5 ? 102 : 0)); RenderInterpolation.TrackBall(ball);
                    var turn = Turn(start + (tick >= 4 ? 102 : 0));
                    was = pin.position; Put(pin, turn * new U.Vector3(0, reach, 0), turn); RenderInterpolation.Track(pin, true);
                    Put(other, there + new U.Vector3(.0009f * spin * tick, 0, 0), U.Quaternion.AngleAxis(spin * tick, axis)); RenderInterpolation.TrackBall(other);
                    RenderInterpolation.EndTick();
                    if (tick < 4) continue;
                    Draw(.5f);
                    float off = (At(pin) - U.Vector3.Lerp(was, pin.position, .5f)).magnitude / reach;
                    if (off > worst) { worst = off; worstAt = $"the other ball {far} away, {spin} degrees a tick about {axis}, start {start}, tick {tick}"; }
                }
            }
            Check(worst < .1f, $"Turned a tick before its ball, another ball near: at most {worst:0.000} of its distance off the straight blend ({worstAt})");

            // On a big katamari, right beside a small one: nearer to the small one's centre than to its own.
            Fresh();
            var side = new U.Vector3(0, 0, 1);
            for (int tick = 0; tick < 4; tick++)
            {
                var turn = Turn(40 * (tick - 3));
                Put(ball, U.Vector3.zero, turn); RenderInterpolation.TrackBall(ball);
                Put(other, new U.Vector3(0, 0, 1.2f), Turn(20 * tick)); RenderInterpolation.TrackBall(other);
                Put(pin, turn * side, turn); RenderInterpolation.Track(pin, true);
                RenderInterpolation.EndTick();
            }
            Draw(.5f);
            Check(Near(At(pin), Turn(-20) * side), $"On a big ball beside a small one: {At(pin).magnitude:0.0000} of its distance");

            // No katamari is known: a jump is still shown as one.
            Fresh();
            for (int tick = 0; tick < 4; tick++)
            {
                Put(pin, new U.Vector3(tick == 3 ? 50 : .01f * tick, 0, 0), Turn(0)); RenderInterpolation.Track(pin, true);
                RenderInterpolation.EndTick();
            }
            Draw(.5f);
            Check(Near(At(pin), pin.position), $"Stuck, but no ball is tracked, and it jumps: {(At(pin) - pin.position).magnitude:0.####} off its new place");

            FirstSteps();

            // What it costs: a big ball's worth of things, one drawn frame.
            Fresh();
            var many = new U.Transform[3000];
            for (int i = 0; i < many.Length; i++) many[i] = new U.GameObject("thing").transform;
            for (int tick = 0; tick < 3; tick++)
            {
                Put(ball, Roll(tick), Turn(30 * tick)); RenderInterpolation.TrackBall(ball);
                foreach (var thing in many) { Put(thing, Roll(tick) + Turn(30 * tick) * offset, Turn(30 * tick)); RenderInterpolation.Track(thing, true); }
                RenderInterpolation.EndTick();
            }
            for (int round = 0; round < 60; round++) Draw(.3f + round % 2 * .2f);
            long bytes = GC.GetAllocatedBytesForCurrentThread(); var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int round = 0; round < 100; round++) Draw(.3f + round % 2 * .2f);
            GD.Print($"[cost] {many.Length} stuck things: {clock.Elapsed.TotalMilliseconds / 100:0.000} ms a frame");
            Check(GC.GetAllocatedBytesForCurrentThread() - bytes < 4096, "Nothing is allocated per frame");

            PartsAndCopies();
            Sudden();
            Streak();
            RenderInterpolation.Reset();
            if (failures == 0) GD.Print($"SMOOTH_MOTION_CONTRACT_PASS {checks}");
            else { GD.PrintErr($"smooth-motion-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("smooth-motion-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
