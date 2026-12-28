using System;
using System.Linq;
using Godot;
using Rewired;
using Rewired.Data;

namespace KatamariReroll.Host;

// Run in a separate headless Dummy process: synthetic devices never poll hardware.
public partial class RewiredReconnectContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
            var p0 = ReInput.players.GetPlayer(0).controllers;
            var p1 = ReInput.players.GetPlayer(1).controllers;
            Joystick Pad(int device) => ReInput.controllers.Joysticks.Single(j => j.device == device);
            void Assign(int device, int player) => ReInput.players.GetPlayer(player).controllers.AddController(Pad(device), true);
            void Connect(int device, string model = "pad-a", string serial = "") => ReInput.Connect(device, model, model, serial);
            void Counts(int a, int b, string why) => Check(p0.joystickCount == a && p1.joystickCount == b, why);
            void Clear()
            {
                foreach (var j in ReInput.controllers.Joysticks.ToArray()) ReInput.Disconnect(j.device);
            }

            Connect(15); Assign(15, 1);
            Counts(0, 1, "Keyboard P1 and explicit P2 pad");
            string disconnectedName = null;
            ReInput.ControllerDisconnectedEvent += e => disconnectedName = e.name;
            ReInput.Disconnect(15);
            Counts(0, 0, "Disconnect removes live assignments");
            Check(disconnectedName?.StartsWith("XInput Gamepad") == true, "Disconnect retains device metadata");
            bool callbackSawOwner = false;
            ReInput.ControllerConnectedEvent += e => callbackSawOwner = p1.ContainsController(ControllerType.Joystick, e.controllerId);
            Connect(15);
            Counts(0, 1, "Reconnect restores P2 despite empty P1 joystick list");
            Check(callbackSawOwner, "Restore before connection callbacks");
            Connect(15); Counts(0, 1, "Duplicate connection is idempotent");
            using (var button = new InputEventJoypadButton { Device = 15, ButtonIndex = JoyButton.Start, Pressed = true }) Input.ParseInputEvent(button);
            using (var axis = new InputEventJoypadMotion { Device = 15, Axis = JoyAxis.LeftY, AxisValue = -1 }) Input.ParseInputEvent(axis);
            Input.FlushBufferedEvents();
            Check(ReInput.players.GetPlayer(1).GetButton("Start") && !ReInput.players.GetPlayer(0).GetButton("Start"), "Pause reaches restored owner only");
            Check(ReInput.players.GetPlayer(1).GetAxis("StickLeft Vertical") == 1 && ReInput.players.GetPlayer(0).GetAxis("StickLeft Vertical") == 0, "Movement reaches restored owner only");

            Assign(15, 0); ReInput.Disconnect(15); Connect(15);
            Counts(1, 0, "Explicit reassignment replaces previous owner");
            p0.RemoveController(ControllerType.Joystick, Pad(15).id);
            ReInput.Disconnect(15); Connect(15);
            Counts(0, 0, "Deliberately unassigned pad stays unassigned");
            Assign(15, 1); p1.ClearControllersOfType(ControllerType.Joystick);
            ReInput.Disconnect(15); Connect(15);
            Counts(0, 0, "ClearControllers does not resurrect old assignment");
            Assign(15, 1); ReInput.Disconnect(15); Connect(13);
            Counts(0, 1, "Unique model reconnect restores owner after device-slot change");
            Clear();

            Connect(10, "identical"); Assign(10, 1);
            Connect(11, "identical"); Assign(11, 0);
            ReInput.Disconnect(10); ReInput.Disconnect(11);
            Connect(11, "identical"); Connect(10, "identical");
            Check(p0.ContainsController(ControllerType.Joystick, Pad(11).id) && p1.ContainsController(ControllerType.Joystick, Pad(10).id), "Reverse reconnect: the twin unplugged last comes back to its player first");
            Clear();

            // spec/pads.qnt replugKeepsOwners: Player 1's twin is away; Player 2's twin drops out
            // and Godot gives it the lowest free slot, Player 1's old one. It stays Player 2's.
            Connect(10, "dropout-twin"); Connect(11, "dropout-twin");
            Counts(1, 1, "Twins on P1 (slot 10) and P2 (slot 11)");
            ReInput.Disconnect(10); ReInput.Disconnect(11);
            Connect(10, "dropout-twin");
            Check(p1.ContainsController(ControllerType.Joystick, Pad(10).id) && p0.joystickCount == 0,
                "VS: Player 2's twin back in Player 1's slot keeps Player 2");
            Connect(11, "dropout-twin");
            Check(p0.ContainsController(ControllerType.Joystick, Pad(11).id) && p1.joystickCount == 1, "Player 1's twin returns to Player 1");
            Clear();

            Connect(8, "serial-pad", "left"); Assign(8, 1);
            Connect(9, "serial-pad", "right"); Assign(9, 0);
            ReInput.Disconnect(8); ReInput.Disconnect(9);
            Connect(8, "serial-pad", "right"); Connect(9, "serial-pad", "left");
            Check(p0.ContainsController(ControllerType.Joystick, Pad(8).id) && p1.ContainsController(ControllerType.Joystick, Pad(9).id), "Serial distinguishes identical pads when slots swap");
            Clear();

            Connect(7, "removed-model"); Assign(7, 1); ReInput.Disconnect(7);
            Connect(7, "different-model");
            Counts(1, 0, "Different device reusing slot gets normal new-pad assignment");
            Clear();
            ReInput.Connect(6, "", ""); Assign(6, 1); ReInput.Disconnect(6); ReInput.Connect(6, "", "");
            Counts(0, 1, "Q4 synthetic empty metadata reconnect matches its slot");
            Clear();
            ReInput.Connect(5); Assign(5, 1); ReInput.Disconnect(5); ReInput.Connect(5);
            Counts(0, 1, "Production connection entry tolerates signal-only test devices");
            Clear();
            // KatamariPauseController.GetJoystickData lists only "XInput Gamepad"/"Sony DualShock" names.
            ReInput.Connect(4, "030000004c050000e60c000000000000", "DualSense Wireless Controller");
            Check(Pad(4).name.StartsWith("Sony DualShock"), "Sony pads keep Rewired's DualShock name");
            ReInput.Connect(3, "", "Nintendo Switch Pro Controller");
            Check(Pad(3).name.StartsWith("XInput Gamepad") && Pad(3).isSwitchPro, "Non-Sony pads take Rewired's XInput name; hardware family stays visible");
            ReInput.Connect(2, "", "Xbox Series X Controller");
            Check(Pad(2).name.StartsWith("XInput Gamepad"), "Xbox pads are listed by the options screen");
            Clear();

            // Pad sharing: Player 1 still reads Player 2's pad after its own pad leaves.
            var share = ReInput.SharePlayerOnePads;
            ReInput.SharePlayerOnePads = () => true;
            Connect(20, "share-a"); Connect(21, "share-b");
            Check(p0.ContainsController(ControllerType.Joystick, Pad(20).id) && p1.ContainsController(ControllerType.Joystick, Pad(21).id), "Pads assigned in connect order");
            ReInput.Disconnect(20);
            Check(p0.joystickCount == 1 && p0.Joysticks[0] == Pad(21), "Shared P1 reports the remaining pad");
            Check(p1.joystickCount == 1 && !p0.ContainsController(ControllerType.Joystick, Pad(21).id), "Shared view does not take P2's pad");
            using (var button = new InputEventJoypadButton { Device = 21, ButtonIndex = JoyButton.A, Pressed = true }) Input.ParseInputEvent(button);
            Input.FlushBufferedEvents();
            Check(ReInput.players.GetPlayer(0).GetButton("A"), "Shared pad drives P1");
            Connect(22, "share-c");
            Check(p0.ContainsController(ControllerType.Joystick, Pad(22).id) && p0.joystickCount == 1 && p0.Joysticks[0] == Pad(22), "New pad goes to P1's own list");
            ReInput.Disconnect(22);
            ReInput.SharePlayerOnePads = () => false;
            Check(p0.joystickCount == 0, "Without sharing P1 has no pad, as in REROLL");
            ReInput.SharePlayerOnePads = share;
            Clear();

            // Loading an old settings dictionary preserves unknown entries and
            // the default assignment for a pad already present at startup.
            var store = new UserDataStore_MCGame();
            Connect(30, "settings-xbox", "persisted-xbox");
            store.SetInputSetting(new() { ["legacy-map"] = "original" });
            Counts(1, 0, "Legacy settings keep the default assignment");
            Assign(30, 1);
            ReInput.SharePlayerOnePads = () => true;
            Check(p0.Joysticks.Contains(Pad(30)), "P1 shares the P2-only pad in single player");
            var onePadSettings = store.GetInputSetting();
            Check(onePadSettings["legacy-map"] == "original", "Saving assignments preserves existing settings entries");
            ReInput.SharePlayerOnePads = () => false;
            Assign(30, 0);
            store.SetInputSetting(onePadSettings);
            Counts(0, 1, "Load restores actual P2 ownership despite the shared P1 view at save time");

            ReInput.Disconnect(30);
            store.SetInputSetting(onePadSettings);
            var unpluggedSettings = store.GetInputSetting();
            store.SetInputSetting(unpluggedSettings);
            Connect(31, "settings-xbox", "persisted-xbox");
            Counts(0, 1, "Saving while unplugged preserves ownership for a late pad in a different slot");
            Check(callbackSawOwner, "Late pad has its saved owner before connection callbacks");

            Connect(32, "settings-sony");
            var twoPadSettings = store.GetInputSetting();
            Assign(31, 0); Assign(32, 1);
            store.SetInputSetting(twoPadSettings);
            Check(p0.ContainsController(ControllerType.Joystick, Pad(32).id) && p1.ContainsController(ControllerType.Joystick, Pad(31).id),
                "Load restores both physical owners when the pads are already present");
            ReInput.SharePlayerOnePads = share;
            Clear();

            // spec/pads.qnt, keyboardP1KeepsOffP2Pads: two identical pads without serials, one
            // Player 2's and one unassigned and unplugged, saved with a keyboard-only Player 1.
            // The next launch numbers the pads differently, so neither record matches by slot.
            ReInput.LoadJoystickAssignments("[]");
            Connect(50, "launch-serial", "launch-c1"); Connect(51, "launch-twin"); Connect(52, "launch-twin");
            Counts(1, 1, "Launch pads assigned in connect order");
            ReInput.Disconnect(52);
            p0.ClearControllersOfType(ControllerType.Joystick);
            var launchSettings = store.GetInputSetting();
            Clear(); ReInput.LoadJoystickAssignments("[]");
            Connect(50, "launch-twin"); Connect(51, "launch-serial", "launch-c1");
            store.SetInputSetting(launchSettings);
            Check(p1.ContainsController(ControllerType.Joystick, Pad(50).id) && p0.joystickCount == 0,
                "Relaunch: Player 2's twin pad stays Player 2's, keyboard Player 1 takes nothing");
            Connect(52, "launch-twin");
            Check(p0.joystickCount == 0 && p1.joystickCount == 1,
                "Relaunch: the unassigned twin returns unassigned (its record was not left stale)");
            Clear(); ReInput.LoadJoystickAssignments("[]");

            // spec/pads.qnt, ownersKept: both twins unplugged, then plugged back into new slots.
            Connect(60, "hotplug-twin"); Connect(61, "hotplug-twin");
            p0.ClearControllersOfType(ControllerType.Joystick);
            Counts(0, 1, "Keyboard P1, twin on P2");
            ReInput.Disconnect(60); ReInput.Disconnect(61);
            Connect(70, "hotplug-twin");
            Check(p0.joystickCount == 0, "Hot-plug: an ambiguous twin does not go to keyboard Player 1");
            Connect(71, "hotplug-twin");
            Counts(0, 1, "Hot-plug: Player 2 gets one twin back, Player 1 none");
            Clear(); ReInput.LoadJoystickAssignments("[]");

            // spec/pads.qnt, ambiguousTwinTakesAnOwner: Player 2's twin and a newer unassigned
            // twin's records; the returning twin takes Player 2's, not the newer empty one.
            Connect(80, "spare-serial", "spare-c1"); Connect(81, "spare-twin"); Connect(82, "spare-twin");
            Counts(1, 1, "Serial pad on P1, twin on P2, spare twin unassigned");
            ReInput.Disconnect(81); ReInput.Disconnect(82);
            Connect(83, "spare-twin");
            Counts(1, 1, "Ambiguous twin takes the record with an owner");
            Connect(84, "spare-twin");
            Counts(1, 1, "The other twin takes the unassigned record");
            Clear(); ReInput.LoadJoystickAssignments("[]");

            // spec/pads.qnt, nobodyStranded: 2-player play never leaves one player two pads and the other none.
            var (twoPlayers, onKeyboard, selecting) = (ReInput.TwoPlayers, ReInput.PlayerOneOnKeyboard, ReInput.Selecting);
            bool two = true, keyboard = false;
            ReInput.TwoPlayers = () => two; ReInput.PlayerOneOnKeyboard = () => keyboard;
            void Owners(string why, int[] one, int[] other) => Check(
                p0.joysticks.Select(j => j.device).Order().SequenceEqual(one) && p1.joysticks.Select(j => j.device).Order().SequenceEqual(other),
                $"{why}: P1=[{string.Join(",", p0.joysticks.Select(j => j.device))}] P2=[{string.Join(",", p1.joysticks.Select(j => j.device))}]");
            void Start(params string[] models) { Clear(); ReInput.LoadJoystickAssignments("[]"); for (int i = 0; i < models.Length; i++) Connect(90 + i, models[i]); }

            Start("360", "one"); ReInput.Disconnect(90); Connect(92, "ds4"); ReInput.Disconnect(91); Connect(90, "360");
            Owners("Player 2 plugs in the pad Player 1 used to hold", [92], [90]);
            Connect(91, "one"); Owners("Player 2's own pad comes back to them", [92], [90, 91]);
            ReInput.Disconnect(92); Owners("Player 1's pad goes: one of Player 2's two is theirs", [90], [91]);
            Start("360", "one"); ReInput.Disconnect(91); Connect(92, "ds4"); ReInput.Disconnect(90); Connect(91, "one");
            Owners("Player 1 plugs in the pad Player 2 used to hold", [91], [92]);
            Start("360", "one"); ReInput.Disconnect(90); Connect(92, "ds4"); Connect(90, "360");
            Owners("A pad returns to its owner when nobody lacks one", [90, 92], [91]);
            Check(p0.joysticks[0] == Pad(92), "the stand-in was there first"); ReInput.Disconnect(91);
            Owners("Player 2's pad goes: they get Player 1's stand-in", [90], [92]);
            Start("360", "one"); ReInput.Disconnect(90); ReInput.Disconnect(91); Connect(90, "360"); Connect(91, "one");
            Owners("Both asleep, both back", [90], [91]);
            ReInput.Disconnect(90); ReInput.Disconnect(91); Connect(91, "one"); Connect(90, "360");
            Owners("and the other way round", [90], [91]);
            Start("360", "one", "third"); Owners("A third pad is nobody's", [90], [91]); ReInput.Disconnect(91);
            Owners("until a player needs it", [90], [92]);
            Start("360", "one", "third"); ReInput.Disconnect(92); ReInput.Disconnect(91); Connect(92, "third");
            Owners("also when it is plugged in after", [90], [92]);
            Start("twin", "twin"); ReInput.Disconnect(90); Connect(92, "ds4"); ReInput.Disconnect(91); Connect(90, "twin");
            Owners("Identical pads: Player 2's record first", [92], [90]); Connect(91, "twin"); Owners("then Player 1's old one", [91, 92], [90]);

            // A third pad, nobody's, is the only one that comes back. In 2-player play:
            Start("360", "one", "third"); ReInput.Disconnect(92); ReInput.Disconnect(90); ReInput.Disconnect(91); Connect(92, "third");
            Owners("Both pads flat, the spare is plugged in: Player 1's", [92], []); Connect(91, "one"); Owners("Player 2's own comes back", [92], [91]);
            Connect(90, "360"); Owners("and Player 1's", [90, 92], [91]);
            // In one-player play, without shared pads, at once and after a restart.
            two = false; Start("360", "one", "third"); foreach (int device in new[] { 90, 91, 92 }) ReInput.Disconnect(device);
            var asleep = store.GetInputSetting(); Connect(92, "third"); Owners("Three asleep, the third one wakes", [92], []);
            Clear(); ReInput.LoadJoystickAssignments("[]"); Connect(93, "third"); store.SetInputSetting(asleep); Owners("and at the next launch", [93], []);
            Start("360"); p0.ClearControllersOfType(ControllerType.Joystick); ReInput.Disconnect(90); Connect(90, "360"); Owners("A pad let go of on the options screen stays nobody's", [], []);
            // One let go of is not a spare one, also when another player's pad is asleep.
            Start("mine", "phantom"); p1.RemoveController(ControllerType.Joystick, Pad(91).id); ReInput.Disconnect(90); ReInput.Disconnect(91);
            asleep = store.GetInputSetting(); Connect(91, "phantom"); Owners("A pad taken off Player 2 comes back alone: nobody's", [], []);
            Connect(90, "mine"); Owners("and Player 1 gets their own only", [90], []);
            Clear(); ReInput.LoadJoystickAssignments("[]"); Connect(93, "phantom"); store.SetInputSetting(asleep); Owners("nor at the next launch", [], []);
            ReInput.Disconnect(93); asleep = store.GetInputSetting(); store.SetInputSetting(asleep); Connect(93, "phantom"); Owners("nor after another save", [], []);
            // Settings from before spare pads were noted: owners as saved, and nobody's pad stays nobody's.
            string Old(string model, string owners) => $"{{\"Device\":90,\"HardwareGuid\":\"{model}\",\"RawName\":\"{model}\",\"SerialNumber\":\"\",\"Owners\":[{owners}]}}";
            Clear(); ReInput.LoadJoystickAssignments("[]"); Connect(95, "old"); ReInput.LoadJoystickAssignments($"[{Old("old", "1")},{Old("extra", "")}]"); Owners("Older settings keep their owner", [], [95]);
            ReInput.Disconnect(95); Connect(96, "extra"); Owners("and their pad without one", [], []);
            Start("360", "one", "third"); Assign(92, 0); p0.ClearControllersOfType(ControllerType.Joystick); foreach (int device in new[] { 90, 91, 92 }) ReInput.Disconnect(device);
            Connect(92, "third"); Owners("A third pad held once and let go of is nobody's too", [], []);
            Start("360", "one", "third"); foreach (int device in new[] { 92, 90, 91 }) ReInput.Disconnect(device); Connect(92, "third"); ReInput.Disconnect(92); Connect(92, "third");
            Owners("The spare given out is Player 1's from then on", [92], []);
            two = true;

            // Player 1 on the keyboard holds no pad and lacks none; their own pad still comes back to them.
            Start("360", "one"); p0.ClearControllersOfType(ControllerType.Joystick); ReInput.Disconnect(90); keyboard = true;
            Connect(92, "ds4"); ReInput.Disconnect(92); ReInput.Disconnect(91); Connect(93, "new");
            Owners("Keyboard Player 1, Player 2's new pad", [], [93]); Connect(91, "one"); Owners("Player 2 may hold two", [], [91, 93]);
            keyboard = false; Start("360"); keyboard = true; ReInput.Disconnect(90); Connect(90, "360"); Owners("Keyboard Player 1's own pad returns to them", [90], []);
            keyboard = false;

            // The pad plugged in on the cousin select is the friend's there. Alone again, without shared pads, it is Player 1's too.
            var shared = ReInput.SharePlayerOnePads; ReInput.SharePlayerOnePads = () => false;
            bool Press(int player, int device)
            {
                void Send(bool down) { using var press = new InputEventJoypadButton { Device = device, ButtonIndex = JoyButton.A, Pressed = down }; Input.ParseInputEvent(press); Input.FlushBufferedEvents(); }
                Send(true); bool seen = ReInput.players.GetPlayer(player).GetButton("A"); Send(false); return seen;
            }
            void PlayerOneHas(int device, bool has, string why) => Check(p0.joystickCount == (has ? 1 : 0) && Press(0, device) == has && Press(1, device), why);
            Start(); two = keyboard = true; Connect(90, "guest"); PlayerOneHas(90, false, "On the select the new pad is only the friend's");
            two = false; PlayerOneHas(90, true, "Away from it Player 1 plays with it");
            ReInput.Disconnect(90); Connect(91, "guest"); PlayerOneHas(91, true, "also after it is plugged in again");
            two = true; PlayerOneHas(91, false, "Back on the select it is the friend's again");
            ReInput.Disconnect(91); two = false; Connect(91, "guest"); PlayerOneHas(91, true, "also when it was unplugged there");
            asleep = store.GetInputSetting(); Clear(); ReInput.LoadJoystickAssignments("[]"); Connect(92, "guest"); store.SetInputSetting(asleep); Owners("The next launch knows whose it is", [], [92]); PlayerOneHas(92, true, "and Player 1 has it there");
            Connect(93, "second"); Owners("Player 1 plays with it: a second pad is Player 2's", [92], [93]); Check(Press(0, 92) && !Press(0, 93), "and Player 1's goes on working");
            Clear(); ReInput.LoadJoystickAssignments("[]"); Connect(92, "guest"); store.SetInputSetting(asleep);
            Connect(93, "mine"); Owners("Player 1's own pad, before the friend's was used", [93], [92]); Check(!Press(0, 92) && Press(0, 93), "is then the only one Player 1 uses"); ReInput.Disconnect(93);
            Start(); two = keyboard = true; Connect(92, "guest"); Press(1, 92); two = false; Connect(93, "mine"); Owners("Only the friend has used it: Player 1 gets the new pad", [93], [92]);

            // Two pads, two players. `keyboard` is what Player 1 used last; away from the select any pad they read ends it.
            // The friend's pad, plugged in on the select, and used there by the friend or not at all; then by someone away from it.
            void Guest(bool friend, bool pressed)
            {
                Start(); two = keyboard = true; Connect(92, "guest"); if (friend) Press(1, 92); two = false;
                if (pressed) { keyboard = false; Press(0, 92); }
            }
            void Select() { two = true; ReInput.ShareOutPads(); }
            Guest(false, true); Select(); Press(1, 92); Connect(93, "friend");
            Owners("Flown to the select with the only pad: a new one there is the friend's", [92], [93]);
            Guest(false, false); keyboard = false; Select(); Connect(93, "mine");
            Owners("Nobody played alone with the friend's: a new one there is Player 1's", [93], [92]);
            Guest(false, true); keyboard = true; Select(); Connect(93, "mine");
            Owners("nor when Player 1 is at the keys there", [93], [92]);
            Guest(false, true); keyboard = true; Connect(93, "second"); Owners("In a level, a key pressed before the new pad came changes nothing", [92], [93]);
            Check(Press(0, 92), "and the pad in hand goes on");
            Guest(true, true); keyboard = true; Connect(93, "mine");
            Owners("The friend's presses after the match, Player 1 at the keys: the new pad is Player 1's", [93], [92]);
            // Player 1's goes flat in the next match.
            keyboard = false; Select(); Press(1, 92); ReInput.Disconnect(93); Connect(94, "newer"); Owners("Player 1's new pad in a match replaces theirs", [94], [92]);
            foreach (bool keys in new[] { false, true }) { Guest(true, true); keyboard = keys; Select(); Connect(93, "mine"); Owners($"also on the select, {(keys ? "at the keys" : "before a key is pressed")}", [93], [92]); }
            Guest(true, true); Connect(93, "second"); Owners("In a level, no key since: Player 1 may play with it by now", [92], [93]);

            // Whoever tries the pad on the select, where it moves Player 2's cousin, may be Player 1: only a game tells.
            bool choosing = true; ReInput.Selecting = () => choosing;
            Guest(true, true); Select(); Connect(93, "friend"); Owners("Tried on the select, then played with alone: a new one there is the friend's", [92], [93]);
            choosing = false; Guest(true, true); choosing = true; Select(); Connect(93, "mine"); Owners("The friend's from a game: a new one there is Player 1's", [93], [92]);
            ReInput.Selecting = selecting;

            // The friend comes with a pad that was Player 2's before.
            foreach (bool select in new[] { true, false })
            {
                Start(); two = keyboard = true; Connect(91, "friend"); ReInput.Disconnect(91); Connect(92, "guest"); two = keyboard = false; Press(0, 92);
                if (select) Select();
                Connect(91, "friend"); if (!select) { Check(Press(0, 92), "the pad in hand goes on"); Select(); }
                Owners($"The friend's own pad from before, {(select ? "on the select" : "in a level")}: Player 1 keeps the one in hand", [92], [91]);
            }

            // The pad that comes back is Player 1's own from before.
            void Back(bool select, bool friend = false)
            {
                Start("mine"); ReInput.Disconnect(90); two = keyboard = true; Connect(92, "guest"); if (friend) Press(1, 92); two = keyboard = false;
                Check(Press(0, 92), "Player 1 plays with the friend's pad"); two = select; Connect(90, "mine");
            }
            Back(false); Check(Press(0, 92) && Press(0, 90), "Player 1's own pad wakes up in a level: the one in hand goes on, and so does theirs");
            ReInput.players.GetPlayer(0).GetStick(true); Press(0, 92); two = true; ReInput.ShareOutPads(); Owners("on the select Player 1 keeps the one in hand", [92], [90]);
            Back(false); ReInput.players.GetPlayer(0).GetStick(true); Press(0, 90); two = true; ReInput.ShareOutPads(); Owners("whichever it is", [90], [92]);
            Back(true); Owners("Back on the select, it is Player 1's as it was", [90], [92]);
            Back(false, friend: true); Owners("A pad the friend has played with stays theirs then", [90], [92]);
            Back(false); ReInput.Disconnect(92); Check(Press(0, 90), "and it goes on when the other is flat");
            Start("mine"); ReInput.Disconnect(90); two = keyboard = true; Connect(92, "guest"); two = false; Connect(90, "mine");
            Owners("Player 1 at the keys: theirs is theirs, the friend's the friend's", [90], [92]);

            Clear(); ReInput.LoadJoystickAssignments("[]"); keyboard = two = true; Connect(92, "guest"); two = false;
            Assign(92, 0); Assign(92, 1); PlayerOneHas(92, false, "Given to Player 2 on the options screen it is only theirs");
            Start("360"); p0.ClearControllersOfType(ControllerType.Joystick); Assign(90, 1); PlayerOneHas(90, false, "as in REROLL");
            ReInput.SharePlayerOnePads = shared; keyboard = false;

            // One person, two pads, the first one back from sleep: they keep the one in hand, even if they only pressed a button on it.
            foreach (string use in new[] { "button", "trigger", "stick" })
            {
                Clear(); ReInput.LoadJoystickAssignments("[]"); two = false; TouchGamepad a = new(), b = new();
                Joystick Plug(TouchGamepad pad, string model) => ReInput.ConnectTestJoystick(pad, model, model);
                ReInput.DisconnectTestJoystick(Plug(a, "a")); var other = Plug(b, "b"); var inHand = Plug(a, "a");
                Check(p0.joysticks.SequenceEqual(new[] { other, inHand }), "both are Player 1's");
                b.SetAxis(JoyAxis.LeftX, 1); other.Stick(true); b.SetAxis(JoyAxis.LeftX, 0); other.Stick(true); inHand.Stick(true);
                if (use == "button") { a.SetButton(JoyButton.LeftShoulder, true); inHand.Button(JoyButton.LeftShoulder); }
                else if (use == "trigger") { a.SetAxis(JoyAxis.TriggerLeft, 1); inHand.Axis(JoyAxis.TriggerLeft); }
                else { a.SetAxis(JoyAxis.LeftY, 1); inHand.Stick(true); }
                two = true; ReInput.ShareOutPads();
                Check(p0.joysticks.SequenceEqual(new[] { inHand }) && p1.joysticks.SequenceEqual(new[] { other }), $"Player 1 keeps the pad in hand after a {use}");
                ReInput.DisconnectTestJoystick(inHand); ReInput.DisconnectTestJoystick(other);
            }

            // Traded in one-player play, shared out when the cousin select opens; outside 2-player play nothing moves.
            two = false; Start("360"); ReInput.Disconnect(90); Connect(91, "ds4"); Connect(90, "360");
            Owners("One-player play is as before", [90, 91], []); ReInput.ShareOutPads(); Owners("and stays so", [90, 91], []);
            two = true; ReInput.ShareOutPads(); Owners("the cousin select shares them out", [90], [91]);
            var tradedSettings = store.GetInputSetting(); Clear(); two = false; Connect(90, "360"); Connect(91, "ds4");
            store.SetInputSetting(tradedSettings); Owners("Traded pads are saved and loaded with their new players", [90], [91]);
            (ReInput.TwoPlayers, ReInput.PlayerOneOnKeyboard) = (twoPlayers, onKeyboard);
            Clear(); ReInput.LoadJoystickAssignments("[]");
            GD.Print($"RewiredReconnectContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
