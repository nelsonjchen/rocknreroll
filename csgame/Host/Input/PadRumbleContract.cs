using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Rewired;

namespace KatamariReroll.Host;

// PadRumble: a pad REROLL set shaking is zeroed once it leaves the pad object's list
// (spec/rumble.qnt, noOrphan). Run in a separate headless Dummy process: synthetic devices never
// poll hardware.
public partial class PadRumbleContract : Node
{
    public override void _Ready()
    {
        var share = ReInput.SharePlayerOnePads;
        try
        {
            int checks = 0;
            void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
            var p0 = ReInput.players.GetPlayer(0).controllers;
            Joystick Pad(int device) => ReInput.controllers.Joysticks.Single(j => j.device == device);
            void Connect(int device, string model, string serial) => ReInput.Connect(device, model, model, serial);
            var shaken = new List<Joystick>();
            // What IVibration does each frame: write the motors on the list, remember them, zero the rest.
            void Tick()
            {
                foreach (var j in PadRumble.Pads(ReInput.players.GetPlayer(0))) { j.vibrationLeftMotor = .5f; j.vibrationRightMotor = .5f; PadRumble.Track(shaken, j); }
                PadRumble.ZeroStale(shaken, PadRumble.Pads(ReInput.players.GetPlayer(0)));
            }
            ReInput.SharePlayerOnePads = () => true;

            // Player 1's pad is unplugged and Player 2 owns the other one; Player 1 shares it and shakes it.
            Connect(50, "rumble-xbox", "rumble-p1");
            Connect(51, "rumble-sony", "rumble-p2");
            ReInput.players.GetPlayer(1).controllers.AddController(Pad(51), true);
            ReInput.Disconnect(50);
            Check(p0.Joysticks.Contains(Pad(51)), "P1 shares P2's pad while its own is unplugged");
            Tick();
            Check(Pad(51).Shaking, "The shared pad shakes");

            // Player 1's pad comes back. Both still drive the Prince, so both shake.
            Connect(50, "rumble-xbox", "rumble-p1");
            Tick();
            Check(Pad(50).Shaking && Pad(51).Shaking, "P1's own pad and the one it shares shake");

            // A 2-player game begins: P1's list is its own pad only, and P2 still holds pad 51.
            ReInput.SharePlayerOnePads = () => false;
            Check(!p0.Joysticks.Contains(Pad(51)), "P1 reads only its own pad again");
            Tick();
            Check(!Pad(51).Shaking, "The pad that left P1's list is zeroed");
            Check(Pad(50).Shaking, "P1's own pad shakes");
            Check(shaken.Count == 1, "Only P1's own pad is remembered");

            // A stop after a list change zeroes what REROLL's own loop cannot reach.
            ReInput.players.GetPlayer(0).controllers.RemoveController(ControllerType.Joystick, Pad(50).id);
            ReInput.players.GetPlayer(1).controllers.AddController(Pad(50), false);
            ReInput.SharePlayerOnePads = () => false;
            Check(p0.joystickCount == 0, "VS: P1 has no pad of its own");
            PadRumble.ZeroAll(shaken);
            Check(!Pad(50).Shaking && shaken.Count == 0, "ZeroAll reaches a pad outside the list");

            // A friend's pad, plugged in for the Space Mushroom while Player 1 was on the keyboard, with sharing off.
            // Away from there it is also Player 1's (ReInput.GuestPad), and shakes for them; back there it is only the friend's.
            foreach (var j in ReInput.controllers.Joysticks.ToArray()) ReInput.Disconnect(j.device);
            ReInput.LoadJoystickAssignments("[]");
            var (twoPlayers, onKeyboard) = (ReInput.TwoPlayers, ReInput.PlayerOneOnKeyboard);
            try
            {
                bool mushroom = true;
                ReInput.TwoPlayers = () => mushroom; ReInput.PlayerOneOnKeyboard = () => true;
                Connect(70, "rumble-guest", "rumble-guest");
                Tick();
                Check(!Pad(70).Shaking && ReInput.players.GetPlayer(1).controllers.Joysticks.Contains(Pad(70)), "On the Mushroom the friend's pad doesn't shake for Player 1");
                mushroom = false;
                Tick();
                Check(Pad(70).Shaking, "Away from it Player 1 plays with it, and it shakes");
                mushroom = true;
                Tick();
                Check(!Pad(70).Shaking && shaken.Count == 0, "Back on the Mushroom it is zeroed, once");
                Pad(70).vibrationLeftMotor = .5f; // the friend's own
                Tick();
                PadRumble.ZeroAll(shaken);
                Check(Pad(70).Shaking, "and Player 1's stop doesn't end the friend's rumble");
            }
            finally { (ReInput.TwoPlayers, ReInput.PlayerOneOnKeyboard) = (twoPlayers, onKeyboard); }

            // A DualSense unplugged mid-rumble: its clip and motors must not carry on when a DualSense
            // is back before the next look at the devices (2 s). The backend is posed as open, with no device.
            foreach (var j in ReInput.controllers.Joysticks.ToArray()) ReInput.Disconnect(j.device);
            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            System.Reflection.FieldInfo Haptics(string name) => typeof(DualSenseHaptics).GetField(name, Private);
            try
            {
                Haptics("backend").SetValue(null, Enum.Parse(Haptics("backend").FieldType, "Usb"));
                Connect(60, "DualSense Wireless Controller", "coil");
                Check(DualSenseHaptics.Owns(Pad(60)), "The posed backend drives the DualSense");
                DualSenseHaptics.SetMotors(.5f, .5f);
                Haptics("clip").SetValue(null, new byte[4]);
                Check(DualSenseHaptics.Owns(Pad(60)) && (float)Haptics("motorStrong").GetValue(null) == .5f, "The rumble runs while the pad stays");
                ReInput.Disconnect(60);
                Connect(60, "DualSense Wireless Controller", "coil");
                Check(DualSenseHaptics.Owns(Pad(60)), "The replugged DualSense has the coils");
                Check((float)Haptics("motorStrong").GetValue(null) == 0f && (float)Haptics("motorWeak").GetValue(null) == 0f, "The old rumble ended with the unplug");
                Check(Haptics("clip").GetValue(null) == null, "The old clip ended with the unplug");
            }
            finally
            {
                Haptics("backend").SetValue(null, Enum.Parse(Haptics("backend").FieldType, "None"));
            }

            foreach (var j in ReInput.controllers.Joysticks.ToArray()) ReInput.Disconnect(j.device);
            GD.Print($"PadRumbleContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { ReInput.SharePlayerOnePads = share; }
    }
}
