using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: worn sticks, and the 2-player Easy wiggle (EasyPadSteps) at every frame rate. The simulation reads the sticks
/// 30 times a second, at most once a frame and before the frame's input, as GameManager.Update does.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/easy_pad_contract.tscn
public partial class EasyPadContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }

    public override void _Ready()
    {
        try
        {
            foreach (int player in new[] { 0, 1 })
            {
                var random = new Random(7);
                var rates = new (string Name, Func<float> Frame)[]
                {
                    ("30", () => 1 / 30f), ("45", () => 1 / 45f), ("60", () => 1 / 60f), ("90", () => 1 / 90f), ("120", () => 1 / 120f), ("240", () => 1 / 240f),
                    ("30 to 60", () => 1f / random.Next(30, 61)), ("50 to 144", () => 1f / random.Next(50, 145)),
                };
                foreach (var (name, frame) in rates)
                {
                    // A stroke every 90 ms (an ordinary pinch and its release), and a quick release 40 ms after each pinch.
                    Strokes(player, name, frame, .09f, .09f);
                    Strokes(player, name, frame, .04f, .12f);
                    Window(player, name, frame);
                }
            }
            Together();
            // Every modern Xbox pad has the Xbox One dead zone, by its ids or, where a pad has none of its own, by its name.
            foreach (var (name, guid) in new[] { ("Xbox Series Controller", "030000005e040000130b000001050000"), ("", "030000005e040000130b000000000000"), ("", "030000005e040000120b000000000000"), ("PowerA Xbox Series X Controller", ""),
                ("Xbox Elite Controller Series 2", "030000005e040000050b000003090000"), ("", "030000005e040000220b000013050000"), ("", "030000005e040000200b000011050000") })
            {
                float zone = Rewired.GamepadStickCalibration.RadialDeadZone(name, guid);
                Check(zone == .2f && Rewired.GamepadStickCalibration.Apply(new(.15f, 0), zone) == Vector2.Zero && Rewired.GamepadStickCalibration.Apply(new(1, 0), zone).X == 1, $"'{name}' {guid}: dead zone {zone}");
            }
            foreach (float rate in new[] { 30f, 60f, 144f }) foreach (var (name, guid) in Pads) Sticks(rate, name, Rewired.GamepadStickCalibration.RadialDeadZone(name, guid));
            var wrong = Others();
            if (wrong.Count > 0) throw new Exception(string.Join("\n", wrong));
            GD.Print($"EasyPadContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    static float clock = 100; // Steps are due by the clock, for both players and all rates.

    // Every stroke reaches the simulation, once, in order and in time, with the sticks let go in between or pushed the other way.
    void Strokes(int player, string rate, Func<float> frame, float first, float second)
    {
        EasyPadSteps.DropStrokes(player);
        var given = new List<float>(); var read = new List<float>(); float tick = 0, due = 0, last = 0, left = 0, right = 0;
        int most = 0;
        for (float t = 0; t < 6;)
        {
            float dt = frame(); clock += dt; t += dt; tick += dt;
            if (tick >= 1 / 30f)
            {
                tick -= 1 / 30f;
                if (left != 0 && left != last) read.Add(left);
                Check(right == -left && !float.IsNegative(left + right), "The sticks are opposed");
                last = left; EasyPadSteps.StrokeRead(player);
            }
            most = Math.Max(most, given.Count - read.Count);
            for (int steps = EasyPadSteps.Count(player, true, false, clock); steps > 0; steps--)
            {
                left = right = 0;
                if (t < 5.5f && t >= due) { left = given.Count % 2 == 0 ? -1 : 1; right = -left; due += given.Count % 2 == 0 ? first : second; given.Add(left); }
                EasyPadSteps.Stroke(player, ref left, ref right);
            }
        }
        Check(given.Count > 60 && given.SequenceEqual(read), $"At {rate} fps the simulation reads {read.Count} of {given.Count} strokes");
        Check(most <= 2, $"At {rate} fps {most} strokes wait");
        Check(left == 0 && right == 0, "The sticks are let go after the last stroke");
    }

    // The wiggle's 45 steps after the last pinch take 0.75 s.
    void Window(int player, string rate, Func<float> frame)
    {
        float time = 0;
        for (int steps = 0; steps < 45;) { float dt = frame(); clock += dt; time += dt; steps += EasyPadSteps.Count(player, true, false, clock); }
        Check(time is > .70f and < .82f, $"At {rate} fps the wiggle ends {time:F2} s after the last pinch");
    }

    static readonly (string, string)[] Pads =
    {
        ("Xbox 360 Controller", "030000005e0400008e02000000010000"), ("Xbox One Controller", "030000005e040000ea02000000000000"), ("Xbox Series X Controller", "030000005e040000130b000001050000"), ("PS3 Controller", "03007a2e4c0500006802000000016800"),
        ("PS4 Controller", "030000004c050000cc09000000010000"), ("Nintendo Switch Pro Controller", "030000007e0500000920000000000000"), ("Some Pad", "03000000888800000803000000000000"),
    };

    // A worn stick's pinches and spreads count from the third on. Everything else a stick does reads as REROLL reads it.
    void Sticks(float rate, string pad, float zone)
    {
        bool changed = false;
        // One push of both sticks: up, hold and down in ms. True when REROLL's rule (both past 0.8) is met.
        bool Push(int player, Vector2 left, Vector2 right, float rise = 25, float hold = 60)
        {
            U.Vector2 Eased(Vector2 raw) { var v = Rewired.GamepadStickCalibration.Apply(raw, zone); return new(v.X * Math.Abs(v.X), v.Y * Math.Abs(v.Y)); }
            bool met = false;
            for (float t = 0; t < 2 * rise + hold + 70; t += 1000 / rate)
            {
                float at = t < rise ? t / rise : t < rise + hold ? 1 : Math.Max(0, 1 - (t - rise - hold) / rise);
                U.Vector2 l = Eased(left * at), r = Eased(right * at), l0 = l, r0 = r; clock += 1 / rate;
                EasyPadSteps.WornSticks(player, ref l, ref r, clock);
                changed |= l != l0 || r != r0; met |= Math.Abs(l.x) > .8f && Math.Abs(r.x) > .8f && l.x * r.x < 0;
            }
            return met;
        }
        foreach (int way in new[] { 1, -1 })
        {
            string what = $"{pad} at {rate} fps, {(way > 0 ? "pinch" : "spread")}: ";
            Vector2 In(float travel) => new(way * travel, .05f); Vector2 Out(float travel) => new(-way * travel, -.05f);
            foreach (float travel in new[] { .9f, .88f, .86f })
            {
                EasyPadSteps.ForgetSticks(); changed = false;
                for (int i = 0; i < 12; i++) { Push(0, In(travel), In(travel)); Push(0, In(travel), default); Push(0, new(0, travel), new(0, -travel)); Push(0, new(travel * .7f, travel * .7f), new(-travel * .7f, travel * .7f)); }
                Check(!changed && !Push(0, In(travel), Out(travel)), what + "steering with a short stick teaches and changes nothing");
                Push(0, In(travel), Out(travel)); Push(0, In(travel), Out(travel));
                Check(Push(0, In(travel), Out(travel)), what + $"a stick that stops at {travel} counts after three");
                Check(Push(0, In(1), Out(travel)), what + "so does one worn stick beside a good one");
                changed = false; Push(0, In(travel), In(travel)); Push(0, In(travel), default); Push(0, new(0, travel), new(0, -travel)); Push(1, In(travel), Out(travel));
                Check(!changed, what + "steering stays REROLL's, and so does the other player");
                Push(0, In(1), Out(1)); changed = false;
                Check(!Push(0, In(.88f), Out(.88f)) && !changed, what + "a full pinch gives both sticks back to REROLL");
            }
            // Short of full travel, but past REROLL's rule: not worn, at any speed.
            foreach (float travel in new[] { .93f, .95f }) foreach (float rise in new[] { 10f, 25f, 60f, 150f, 300f })
            {
                EasyPadSteps.ForgetSticks(); changed = false; bool all = true;
                for (int i = 0; i < 12; i++) all &= Push(0, In(travel), Out(travel), rise);
                Check(all && !changed, what + $"a stick that reaches {travel} reads as before with {rise} ms flicks");
            }
            // A good stick, first pushed fully or on the way: any speed, slant and weak pinches after it.
            foreach (float rise in new[] { 10f, 25f, 60f, 150f })
            {
                EasyPadSteps.ForgetSticks(); changed = false;
                for (int i = 0; i < 12; i++) Push(0, In(1).Rotated(i % 5 * .1f), Out(1).Rotated(i % 5 * .1f), rise, 40);
                for (int i = 0; i < 12; i++) Push(0, In(.88f), Out(.88f), rise);
                Check(!changed, what + $"a good stick reads as before with {rise} ms flicks");
                EasyPadSteps.ForgetSticks();
                for (int i = 0; i < 12; i++) Push(0, In(1).Rotated(way * .5f), Out(1).Rotated(way * .5f), rise);
                Check(!changed, what + $"full pinches at a slant are not a worn stick ({rise} ms)");
            }
        }
    }

    // The keyboard pushes a stick all the way, and so may another of the player's pads: neither says anything about a worn pad's stick.
    List<string> Others()
    {
        var wrong = new List<string>();
        void Is(bool condition, string label) { checks++; if (!condition) wrong.Add(label); }
        bool Pinch(float travel, int hand)
        {
            bool met = false; float eased = travel * travel;
            for (float t = 0; t < 180; t += 1000 / 60f)
            {
                U.Vector2 l = new(t < 85 ? eased : 0, 0), r = -l; clock += 1 / 60f;
                EasyPadSteps.WornSticks(0, ref l, ref r, clock, hand);
                met |= l.x > .8f && r.x < -.8f;
            }
            return met;
        }
        const float Worn = .85f;
        foreach (int player in new[] { 1, 2 }) // the pads' numbers
        {
            EasyPadSteps.ForgetSticks();
            void Learn() { for (int i = 0; i < 3; i++) Pinch(Worn, player); }
            Learn(); Is(Pinch(Worn, player), "a worn stick counts after three pinches");
            U.Vector2 left = new(1, 0), right = default; EasyPadSteps.WornSticks(0, ref left, ref right, clock += 1 / 60f, EasyPadSteps.Keys);
            Is(left.x == 1 && right.x == 0, "the keyboard's push stays as it is");
            Is(Pinch(Worn, player), "a worn stick still counts after the keyboard steered");
            Pinch(1, EasyPadSteps.Keys);
            Is(Pinch(Worn, player), "and after a pinch on the keyboard");
            Is(Pinch(1, 3), "a good pad's pinch counts");
            Is(!Pinch(Worn, 3), "that pad's stick is not worn");
            Is(Pinch(Worn, player), "a worn stick still counts after another pad was used");
            Is(Pinch(1, player) && !Pinch(Worn, player), "a full pinch counts"); Learn(); Is(!Pinch(Worn, player), "a full pinch on the same pad gives its sticks back to REROLL");
        }
        EasyPadSteps.ForgetSticks();

        // Whose push it is, from REROLL's own key table and the pads that drive Player 1.
        var keys = new NativeInputBackend(); var was = U.Input.backend; U.Input.backend = keys;
        var input = (MyGame.InputController)Activator.CreateInstance(typeof(MyGame.InputController), nonPublic: true);
        input.KeyboardInitialize();
        var instance = typeof(SingletonMonoBehaviour<MyGame.InputController>).GetField("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var share = Rewired.ReInput.SharePlayerOnePads;
        Rewired.TouchGamepad one = new(), two = new();
        try
        {
            instance.SetValue(null, input);
            Rewired.ReInput.SharePlayerOnePads = () => true;
            var a = Rewired.ReInput.ConnectTestJoystick(one, "Xbox One Controller"); var b = Rewired.ReInput.ConnectTestJoystick(two, "PS4 Controller");
            var player = Rewired.ReInput.players.GetPlayer(0);
            int Push(Rewired.TouchGamepad pad) { one.ReleaseAll(); two.ReleaseAll(); pad?.SetAxis(JoyAxis.LeftX, .9f); player.GetStick(true); player.GetStick(false); return EasyPadSteps.Hand(0); }
            Is(Push(one) == a.id && Push(two) == b.id && Push(null) == b.id && Push(one) == a.id, "the pad pushed last is the one in hand");
            void Key(Key key, bool pressed) { using var e = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed }; keys.HandleEvent(e, 720); }
            foreach (var key in new[] { Godot.Key.A, Godot.Key.D, Godot.Key.J, Godot.Key.L })
            {
                Key(key, true); Is(EasyPadSteps.Hand(0) == EasyPadSteps.Keys && EasyPadSteps.Hand(1) != EasyPadSteps.Keys, $"{key} is Player 1's keyboard");
                Key(key, false); keys.EndFrame(); Is(EasyPadSteps.Hand(0) == a.id, $"{key} let go: the pad again");
            }
            Key(Godot.Key.Tab, true); Is(EasyPadSteps.Hand(0) == a.id, "a key that is no stick's leaves the pad in hand"); Key(Godot.Key.Tab, false);
            // A worn pad's pinches while a button of another pad is held, read in the game's order.
            EasyPadSteps.ForgetSticks(); one.ReleaseAll(); two.ReleaseAll(); two.SetButton(JoyButton.LeftShoulder, true);
            bool last = false;
            for (int i = 0; i < 4; i++)
            {
                last = false;
                for (float t = 0; t < 180; t += 1000 / 60f)
                {
                    float at = t < 85 ? .88f : 0; one.SetAxis(JoyAxis.LeftX, at); one.SetAxis(JoyAxis.RightX, -at);
                    player.GetButton("LB"); var l = player.GetStick(true); var r = player.GetStick(false); clock += 1 / 60f;
                    U.Vector2 left = new(l.X * Math.Abs(l.X), 0), right = new(r.X * Math.Abs(r.X), 0);
                    EasyPadSteps.WornSticks(0, ref left, ref right, clock, EasyPadSteps.Hand(0));
                    last |= left.x > .8f && right.x < -.8f;
                }
            }
            Is(last, "a worn stick counts after three pinches while a button of another pad is held");
            Rewired.ReInput.DisconnectTestJoystick(a); Rewired.ReInput.DisconnectTestJoystick(b); EasyPadSteps.ForgetSticks();
        }
        finally { instance.SetValue(null, null); Rewired.ReInput.SharePlayerOnePads = share; U.Input.backend = was; }
        return wrong;
    }

    // One player's strokes and reads leave the other's alone, and stopping drops what waits.
    void Together()
    {
        float a = -1, b = 1, other = 1, none = 0;
        EasyPadSteps.Stroke(0, ref a, ref b); EasyPadSteps.Stroke(1, ref other, ref none);
        EasyPadSteps.StrokeRead(0); a = other = 0;
        EasyPadSteps.Stroke(0, ref a, ref b); EasyPadSteps.Stroke(1, ref other, ref none);
        Check(a == 0 && other == 1 && none == -1, "Each player has his own strokes");
        EasyPadSteps.DropStrokes(1); other = 0; EasyPadSteps.Stroke(1, ref other, ref none);
        Check(other == 0 && none == 0, "Dropped strokes are gone");
        // A read without the stroke on the sticks takes nothing.
        a = 1; EasyPadSteps.Stroke(0, ref a, ref b); a = -1; EasyPadSteps.Stroke(0, ref a, ref b);
        EasyPadSteps.StrokeRead(0); EasyPadSteps.StrokeRead(0); a = 0; EasyPadSteps.Stroke(0, ref a, ref b);
        Check(a == -1, "A stroke that was not shown yet waits"); EasyPadSteps.DropStrokes(0);
    }
}
