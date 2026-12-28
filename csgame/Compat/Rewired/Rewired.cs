using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using KatamariReroll.Host.Render;

// The subset of the Rewired input API that Reroll calls, backed by Godot
// joypads. Actions map to the standard (Xbox-layout) gamepad element with
// the same name; the retail RewiredInputManager prefab uses that layout.
// Pragmatic choices, labelled: two players plus Rewired's System player,
// new joysticks auto-assigned in connection order.
namespace Rewired
{
    public enum ControllerType { Keyboard, Mouse, Joystick, Custom }

    public sealed class Joystick
    {
        internal readonly int device;
        internal readonly string hardwareGuid, rawName, serialNumber;
        readonly string displayName;
        readonly TouchGamepad touch;
        // Test pads: a real controller's identity driven by a TouchGamepad.
        readonly TouchGamepad source;
        readonly bool calibrateSticks;
        readonly float radialDeadZone;
        float left, right;
        // When this pad was last used, by a button, a trigger or a stick pushed well over, in stick reads (ReInput.GiveSparePad).
        internal ulong used;
        // Port: found both players with a pad when it came, and none has held and let go of it since (ReInput.UseOwnerlessPad).
        internal bool spare;
        // Port: plugged in for the friend while Player 1, without a pad, was on the keyboard (ReInput.AutoAssignJoystick).
        internal bool guest;
        // Port: Player 1, who has no pad of their own, has played with the friend's since, alone (ReInput.KeepPadInHand).
        internal bool alone;
        // Port: the friend has played with it, in a 2-player game while Player 1 had something else.
        internal bool friends;
        void Used() { used = stickReads; if (guest) ReInput.GuestUsed(this); }
        static ulong stickReads;

        internal Joystick(int device, int id, string hardwareGuid, string rawName, string serialNumber)
        {
            this.device = device;
            this.id = id;
            this.hardwareGuid = hardwareGuid;
            this.rawName = rawName;
            this.serialNumber = serialNumber;
            isPs3 = IsPs3(rawName, hardwareGuid);
            isNintendo = IsNintendo(rawName, hardwareGuid);
            isDualSense = rawName.Contains("DualSense", StringComparison.OrdinalIgnoreCase) || rawName.Contains("PS5", StringComparison.OrdinalIgnoreCase);
            displayName = IsSony(rawName, hardwareGuid) ? "Sony DualShock 4" : $"XInput Gamepad {id + 1}";
            calibrateSticks = !OperatingSystem.IsAndroid();
            if (calibrateSticks) radialDeadZone = GamepadStickCalibration.RadialDeadZone(rawName, hardwareGuid);
        }

        internal Joystick(TouchGamepad touch, int id) { this.touch = touch; device = -1; this.id = id; }
        internal Joystick(TouchGamepad source, int device, int id, string hardwareGuid, string rawName)
            : this(device, id, hardwareGuid, rawName, "") => this.source = source;
        internal bool IsTouch => touch != null;
        internal bool Button(JoyButton button)
        {
            bool down = (touch ?? source) is { } pad ? pad.Button(button) : Input.IsJoyButtonPressed(device, button) || PadTaps.Has(device, button);
            if (down) Used();
            return down;
        }
        internal float Axis(JoyAxis axis)
        {
            float value = (touch ?? source) is { } pad ? pad.Axis(axis) : PadTaps.Pulled(device, axis) ? 1f : Input.GetJoyAxis(device, axis);
            if (MathF.Abs(value) > 0.5f) Used();
            return value;
        }
        internal Vector2 Stick(bool leftStick)
        {
            var stick = leftStick ? new Vector2(Axis(JoyAxis.LeftX), Axis(JoyAxis.LeftY))
                : new Vector2(Axis(JoyAxis.RightX), Axis(JoyAxis.RightY));
            stickReads++;
            return calibrateSticks ? GamepadStickCalibration.Apply(stick, radialDeadZone, isPs3 ? GamepadStickCalibration.Ps3RestRadius : 0f)
                : new(GamepadStickCalibration.ApplyLegacyCutoff(stick.X), GamepadStickCalibration.ApplyLegacyCutoff(stick.Y));
        }

        public int id { get; }
        // The game recognises PlayStation pads by Rewired's "Sony DualShock 4"
        // name. Report every Sony pad (DualShock 4, DualSense, PS3) that way so they
        // get the original PlayStation glyphs and handling. Every other pad uses
        // the standard Xbox layout and takes PC Rewired's "XInput Gamepad N" name,
        // so KatamariPauseController.GetJoystickData lists it instead of clearing
        // it from both players; the number is cosmetic. Hardware checks use rawName.
        public string name => touch != null ? "Sony DualShock 4 (Touchscreen)" : displayName;
        /// A Sony pad (DualShock 4, DualSense or PS3), not the touchscreen pad.
        public bool isSony => touch == null && displayName != null && displayName.StartsWith("Sony DualShock", StringComparison.Ordinal);
        // Preserve the Rewired compatibility name while exposing the hardware family.
        public bool isDualSense { get; }
        // Not a real pad: the touchscreen's, or a harness's (ConnectTestJoystick).
        internal bool IsTest => touch != null || source != null;
        // Nintendo Switch Pro Controller: SDL name, or USB vendor 057e / product 2009.
        public bool isSwitchPro => touch == null && rawName != null &&
            (rawName.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase) && rawName.Contains("Nintendo", StringComparison.OrdinalIgnoreCase)
             || rawName.Contains("Switch Pro", StringComparison.OrdinalIgnoreCase)
             || hardwareGuid.Length >= 20 && hardwareGuid.Substring(8, 4).Equals("7e05", StringComparison.OrdinalIgnoreCase)
                && hardwareGuid.Substring(16, 4).Equals("0920", StringComparison.OrdinalIgnoreCase));
        // Any pad with Nintendo's buttons: a Switch Pro Controller, Joy-Con, or another maker's pad for the Switch.
        public bool isNintendo { get; }
        internal static bool IsNintendo(string joyName, string guid) =>
            guid.Length >= 12 && guid.Substring(8, 4).Equals("7e05", StringComparison.OrdinalIgnoreCase)
            || joyName.Contains("Nintendo", StringComparison.OrdinalIgnoreCase) || joyName.Contains("Switch", StringComparison.OrdinalIgnoreCase)
            || joyName.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase) || joyName.Trim().Equals("Pro Controller", StringComparison.OrdinalIgnoreCase);
        // PS3 pad: a Sixaxis or DualShock 3. Both are USB 054c:0268, so nothing tells them apart.
        public bool isPs3 { get; }
        internal static bool IsPs3(string joyName, string guid)
        {
            // An SDL GUID built from USB ids has zeros after the vendor and after the product;
            // one built from the name has letters there. Ids decide where a pad reports them:
            // clones and arcade sticks also use the "PS3 Controller" name.
            if (guid.Length >= 24 && guid.Substring(12, 4) == "0000" && guid.Substring(20, 4) == "0000" && guid.Substring(8, 4) != "0000")
                return guid.Substring(8, 4).Equals("4c05", StringComparison.OrdinalIgnoreCase) && guid.Substring(16, 4) == "6802";
            joyName = joyName.Trim();
            return joyName.Equals("PS3 Controller", StringComparison.OrdinalIgnoreCase) // SDL
                || joyName.Equals("PLAYSTATION(R)3 Controller", StringComparison.OrdinalIgnoreCase) // the pad's own, as in Rewired's map
                || joyName.Equals("Sony PLAYSTATION(R)3 Controller", StringComparison.OrdinalIgnoreCase);
        }
        internal static bool IsSony(string joyName, string guid)
        {
            if (IsPs3(joyName, guid)) return true;
            // SDL-style GUIDs store the USB vendor at hex 8..11, little-endian (054c → "4c05").
            return joyName.Contains("DualSense", StringComparison.OrdinalIgnoreCase) || joyName.Contains("DualShock", StringComparison.OrdinalIgnoreCase)
                || joyName.Contains("Sony PlayStation", StringComparison.OrdinalIgnoreCase)
                || joyName.Contains("PS4", StringComparison.Ordinal) || joyName.Contains("PS5", StringComparison.Ordinal)
                || guid.Length >= 12 && guid.Substring(8, 4).Equals("4c05", StringComparison.OrdinalIgnoreCase);
        }
        public string hardwareName => name;
        public Guid deviceInstanceGuid => touch != null ? new Guid("64c47748-6265-4989-88c7-f64882455302") : new(hardwareGuid.PadRight(32, '0').Substring(0, 32));
        public bool enabled { get; set; } = true;
        public bool isConnected => (touch ?? source) is { } pad ? pad.Active : ReInput.IsJoypadConnected(device);
        public ControllerType type => ControllerType.Joystick;
        public bool supportsVibration => touch == null;
        public int vibrationMotorCount => touch == null ? 2 : 0;

        public float vibrationLeftMotor
        {
            get => left;
            set { left = value; Rumble(); }
        }

        public float vibrationRightMotor
        {
            get => right;
            set { right = value; Rumble(); }
        }

        // Rewired's left motor is the low-frequency (strong) one.
        void Rumble()
        {
            if (touch != null || source != null) return;
            // Port: a DualSense's coils play REROLL's Switch clips; its plain
            // rumble goes there too, so SDL never switches it to rumble emulation.
            if (KatamariReroll.Host.DualSenseHaptics.Owns(this)) { EndGodotRumble(); KatamariReroll.Host.DualSenseHaptics.SetMotors(left, right); return; }
            if (left <= 0f && right <= 0f) { Input.StopJoyVibration(device); godotRumble = false; }
            else
            {
                if (!KatamariReroll.Host.DualSenseHaptics.TestRun) Input.StartJoyVibration(device, Mathf.Clamp(right, 0f, 1f), Mathf.Clamp(left, 0f, 1f), 0f);
                godotRumble = true;
            }
        }

        // Port: a rumble started through Godot (SDL re-sends it every 2 s until stopped) while the
        // DualSense coils were closed must still be stopped once the coils take the pad over
        // (spec/rumble.qnt, stopQuiet).
        bool godotRumble;
        // Still shaking: motor values set or a Godot rumble running (test contracts).
        internal bool Shaking => left > 0f || right > 0f || godotRumble;
        void EndGodotRumble()
        {
            if (!godotRumble) return;
            Input.StopJoyVibration(device);
            godotRumble = false;
            KatamariReroll.Host.DualSenseHaptics.AfterGodotRumbleStop();
        }

        public void StopVibration()
        {
            left = right = 0f;
            // Godot is only called for an owned DualSense when it rumbled through Godot: any SDL rumble
            // call puts a USB DualSense in rumble emulation, which mutes the coils.
            if (KatamariReroll.Host.DualSenseHaptics.Owns(this)) { EndGodotRumble(); KatamariReroll.Host.DualSenseHaptics.SetMotors(0f, 0f); }
            else if (touch == null && source == null) { Input.StopJoyVibration(device); godotRumble = false; }
        }
    }

    public sealed class Player
    {
        public sealed class ControllerHelper
        {
            internal readonly List<Joystick> joysticks = new();
            readonly int ownerId;
            internal ControllerHelper(int ownerId) => this.ownerId = ownerId;
            // Port: while pads are shared (Host.PadSharing), a Player 1 with no pad of its
            // own reports every connected pad, so REROLL's joystickCount == 0 keyboard branch
            // does not hide the other pads. Assignment below keeps using the real list.
            bool Shared => ownerId == 0 && joysticks.Count == 0 && ReInput.SharePlayerOnePads?.Invoke() == true;
            // Port: on the VS result only the winner can answer; without a pad they use the
            // other's (Host.PadSharing.LendPad).
            // Away from 2-player play a friend's pad is also that of a Player 1 without one, who would have
            // got it there: REROLL gives a new pad to the first player who has none.
            internal List<Joystick> Own => joysticks.Count == 0 && ownerId is (0 or 1) && (ReInput.LendPad?.Invoke(ownerId) == true || ownerId == 0 && ReInput.GuestPadFree)
                ? ReInput.players.GetPlayer(1 - ownerId).controllers.joysticks : joysticks;
            internal bool HasOwnPad => joysticks.Count > 0;
            public int joystickCount => Shared ? ReInput.controllers.joystickCount : Own.Count;
            public IList<Joystick> Joysticks => Shared ? ReInput.SharedJoystickList : Own;
            public bool hasKeyboard { get; set; } = true;
            public bool hasMouse { get; set; } = true;

            public void ClearControllersOfType(ControllerType type)
            {
                if (type != ControllerType.Joystick) return;
                foreach (var joystick in joysticks) joystick.spare = joystick.guest = false;
                joysticks.Clear();
            }

            public bool ContainsController(ControllerType type, int controllerId) =>
                type == ControllerType.Joystick && joysticks.Exists(j => j.id == controllerId);

            public void RemoveController(ControllerType type, int controllerId)
            {
                if (type != ControllerType.Joystick || joysticks.Find(j => j.id == controllerId) is not { } joystick) return;
                joystick.spare = joystick.guest = false;
                joysticks.Remove(joystick);
            }

            public void AddController(ControllerType type, int controllerId, bool removeFromOtherPlayers)
            {
                if (type != ControllerType.Joystick) return;
                var joystick = ReInput.controllers.GetJoystick(controllerId);
                if (joystick == null || ContainsController(type, controllerId)) return;
                if (removeFromOtherPlayers)
                    foreach (var other in ReInput.players.AllPlayers)
                        other.controllers.RemoveController(type, controllerId);
                joysticks.Add(joystick);
            }

            public void AddController(Joystick joystick, bool removeFromOtherPlayers) =>
                AddController(ControllerType.Joystick, joystick.id, removeFromOtherPlayers);
        }

        internal Player(int id, string name)
        {
            this.id = id;
            this.name = name;
            controllers = new(id);
        }

        public int id { get; }
        public string name { get; }
        public string descriptiveName => name;
        public bool isPlaying { get; set; } = true;
        public ControllerHelper controllers { get; }

        static readonly Dictionary<string, JoyButton> buttons = new()
        {
            ["A"] = JoyButton.A, ["B"] = JoyButton.B, ["X"] = JoyButton.X, ["Y"] = JoyButton.Y,
            ["LB"] = JoyButton.LeftShoulder, ["RB"] = JoyButton.RightShoulder,
            ["Back"] = JoyButton.Back, ["Start"] = JoyButton.Start,
            ["L3"] = JoyButton.LeftStick, ["R3"] = JoyButton.RightStick,
            ["Dpad Left"] = JoyButton.DpadLeft, ["Dpad Right"] = JoyButton.DpadRight,
            ["Dpad Up"] = JoyButton.DpadUp, ["Dpad Down"] = JoyButton.DpadDown,
        };

        static readonly Dictionary<string, JoyAxis> axes = new()
        {
            ["StickLeft Horizortal"] = JoyAxis.LeftX,
            ["StickLeft Vertical"] = JoyAxis.LeftY,
            ["StickRight Horizortal"] = JoyAxis.RightX,
            ["StickRight Vertical"] = JoyAxis.RightY,
            ["LT"] = JoyAxis.TriggerLeft,
            ["RT"] = JoyAxis.TriggerRight,
        };

        public bool GetButton(string actionName)
        {
            if (!buttons.TryGetValue(actionName, out var button))
            {
                if (axes.ContainsKey(actionName)) return GetAxis(actionName) > 0.5f;
                return false;
            }
            if (id == 0 && ReInput.Pulsed(button)) return true;
            foreach (var j in InputJoysticks)
            {
                if (!j.enabled) continue;
                if (j.Button(button)) return true;
                // PS4 REROLL's Back is the touchpad click (its pad table reads
                // DS4 button 13, and its text is "Pad Button", UI_SYS_191); PC
                // REROLL's is SHARE. Both work on a DualShock 4 or DualSense, and
                // the prompts show the touchpad (Host/PadPrompts).
                if (button == JoyButton.Back && j.isSony && !j.isPs3 && j.Button(JoyButton.Touchpad)) return true;
            }
            return false;
        }

        public float GetAxis(string actionName)
        {
            if (!axes.TryGetValue(actionName, out var axis))
                return GetButton(actionName) ? 1f : 0f;
            // Rewired's vertical axes are positive up; Godot's are positive down.
            switch (axis)
            {
                case JoyAxis.LeftX: return GetStick(leftStick: true).X;
                case JoyAxis.LeftY: return -GetStick(leftStick: true).Y;
                case JoyAxis.RightX: return GetStick(leftStick: false).X;
                case JoyAxis.RightY: return -GetStick(leftStick: false).Y;
            }
            var strongest = 0f;
            foreach (var j in InputJoysticks)
            {
                if (!j.enabled) continue;
                var value = GamepadStickCalibration.ApplyLegacyCutoff(j.Axis(axis));
                if (Math.Abs(value) > Math.Abs(strongest)) strongest = value;
            }
            return strongest;
        }

        // Godot coordinates, matching the internal stick fields in InputPadRewired.
        public Vector2 GetStick(bool leftStick)
        {
            var strongest = Vector2.Zero;
            foreach (var j in InputJoysticks)
            {
                if (!j.enabled) continue;
                var stick = j.Stick(leftStick);
                if (MathF.Abs(stick.X) > MathF.Abs(strongest.X)) strongest.X = stick.X;
                if (MathF.Abs(stick.Y) > MathF.Abs(strongest.Y)) strongest.Y = stick.Y;
            }
            return strongest;
        }

        internal bool HasStickClickChord(bool keyboardLeft, bool keyboardRight)
        {
            foreach (var j in InputJoysticks)
                if (j.enabled && (keyboardLeft || j.Button(JoyButton.LeftStick))
                    && (keyboardRight || j.Button(JoyButton.RightStick))) return true;
            return false;
        }

        // Port: outside 2-player play, Player 1 reads every connected pad (see Host.PadSharing).
        // A concrete List, so the per-frame poll's foreach uses its struct enumerator.
        internal List<Joystick> InputJoysticks =>
            id == 0 && ReInput.SharePlayerOnePads?.Invoke() == true ? ReInput.SharedJoysticks : controllers.Own;

        /// This pad is one the player plays with, and none of their others was used since.
        internal bool InHand(Joystick pad)
        {
            var pads = InputJoysticks;
            return pads.Contains(pad) && (pads.Count == 1 || pad.used > 0) && !pads.Exists(other => other.used > pad.used);
        }

        /// The player has a pad that was connected (numbered `id` or later) or used since.
        internal bool HasPadSince(int id, ulong used) => InputJoysticks.Exists(pad => pad.id >= id || pad.used > used);

        /// Of the pads this player plays with, the one used last; null without a pad.
        internal Joystick LastUsed
        {
            get
            {
                Joystick last = null;
                foreach (var pad in InputJoysticks) if (last == null || pad.used > last.used) last = pad;
                return last;
            }
        }

        public float GetAxisRaw(string actionName) => GetAxis(actionName);
        // No GetButtonDown/GetButtonUp: REROLL reads its pads through GetButton and
        // InputPadRewired's own previous-frame state, so the shim keeps no edge table.
    }

    public static class ReInput
    {
        public const int SystemPlayerId = 9999999;

        static readonly Player[] playerTable = { new(0, "Player0"), new(1, "Player1"), new(SystemPlayerId, "System") };
        static readonly Dictionary<int, Joystick> joysticks = new();
        // Capture actual assignments before disconnect removes them. In particular,
        // a keyboard-only Player0 is not an invitation to steal Player1's pad.
        sealed record JoystickAssignment(int Device, string HardwareGuid, string RawName, string SerialNumber, int[] Owners, bool Spare = false, bool Guest = false);
        static readonly List<JoystickAssignment> disconnected = new();
        static int nextJoystickId;
        internal static int NextJoystickId => nextJoystickId;
        static Joystick touchJoystick;
        static TouchGamepad touchState;
        public static int PhysicalJoystickCount => joysticks.Count;
        public static Func<bool> SharePlayerOnePads;

        internal static IEnumerable<Joystick> ConnectedJoysticks
        {
            get
            {
                foreach (var joystick in joysticks.Values) yield return joystick;
                if (touchState?.Active == true) yield return touchJoystick;
            }
        }
        public static uint ControllerRevision { get; private set; }

        static readonly List<Joystick> sharedJoysticks = new();
        static uint sharedJoysticksRevision;
        // Port: 2-player play is on (the cousin select or a VS game), and Player 1 is using the
        // keyboard. Unset, no pad changes hands (Host.PadSharing). `Selecting`: it is the cousin select, not a game.
        public static Func<bool> TwoPlayers, PlayerOneOnKeyboard, Selecting;
        /// Whether this player, holding no pad, may use the other player's for now.
        public static Func<int, bool> LendPad;
        static bool sharedJoysticksBuilt;
        // Cached so the per-frame input poll does not allocate.
        internal static IList<Joystick> SharedJoystickList => SharedJoysticks;
        internal static List<Joystick> SharedJoysticks
        {
            get
            {
                if (!sharedJoysticksBuilt || sharedJoysticksRevision != ControllerRevision)
                {
                    sharedJoysticks.Clear();
                    sharedJoysticks.AddRange(ConnectedJoysticks);
                    sharedJoysticksRevision = ControllerRevision;
                    sharedJoysticksBuilt = true;
                }
                return sharedJoysticks;
            }
        }

        // Godot's connected joypads, read at most once a frame (Joystick.isConnected
        // is polled every frame); hot-plug and Connect/Disconnect invalidate it.
        static readonly List<int> connectedPads = new();
        static ulong connectedPadsFrame = ulong.MaxValue;
        internal static bool IsJoypadConnected(int device)
        {
            ulong frame = Engine.GetProcessFrames();
            if (connectedPadsFrame != frame)
            {
                connectedPads.Clear();
                connectedPads.AddRange(EngineValues.ConnectedPads());
                connectedPadsFrame = frame;
            }
            return connectedPads.Contains(device);
        }
        internal static void ForgetConnectedPads() => connectedPadsFrame = ulong.MaxValue;

        // Port: one Player 1 pad button pressed by the host (Host/SystemPause: Android
        // Back, the pause on focus loss), held for `frames` frames in which the game
        // reads it, then released. Counted in process frames, assumed (not checked on a
        // device) to stop while Android has the app suspended, so a press made just before
        // a suspend still reaches the game when it resumes. The hold is one unbroken press: a frame the game skips reading it
        // (Player 1 between pads, its pad disabled) ends it, since the rest of the hold
        // would be a second press (pause, then unpause), and a press the game has not read
        // by the next frame lapses rather than landing in whatever the game shows by then
        // (spec/systempause.qnt).
        static JoyButton pulseButton = JoyButton.Invalid;
        static int pulseFrames;
        static ulong pulseFrame = ulong.MaxValue;
        static bool pulseHeldThisFrame;
        static ulong pulseRequested;
        public static void PulseButton(JoyButton button, int frames)
        {
            pulseButton = button; pulseFrames = Math.Max(1, frames);
            pulseFrame = ulong.MaxValue; pulseHeldThisFrame = false;
            pulseRequested = Engine.GetProcessFrames();
        }
        /// A host press is still waiting to be read or released.
        public static bool PulsePending
        {
            get
            {
                if (pulseButton != JoyButton.Invalid && PulseLapsed(Engine.GetProcessFrames())) pulseButton = JoyButton.Invalid;
                return pulseButton != JoyButton.Invalid;
            }
        }
        // Not read by the frame after the request, or a frame skipped since the last read.
        static bool PulseLapsed(ulong frame) =>
            pulseFrame == ulong.MaxValue ? frame > pulseRequested + 1 : frame > pulseFrame + 1;
        internal static bool Pulsed(JoyButton button)
        {
            if (button != pulseButton) return false;
            ulong frame = Engine.GetProcessFrames();
            if (frame != pulseFrame)
            {
                if (PulseLapsed(frame)) { pulseButton = JoyButton.Invalid; return false; }
                pulseFrame = frame;
                pulseHeldThisFrame = pulseFrames > 0;
                if (pulseHeldThisFrame) pulseFrames--;
                else pulseButton = JoyButton.Invalid;
            }
            return pulseHeldThisFrame;
        }

        public static void SetTouchGamepad(TouchGamepad state)
        {
            EnableTouchGamepad(false);
            touchState = state;
            touchJoystick = state == null ? null : new Joystick(state, nextJoystickId++);
        }

        public static void EnableTouchGamepad(bool enabled)
        {
            if (touchState == null) return;
            enabled &= joysticks.Count == 0;
            if (touchState.Active == enabled) return;
            touchState.ReleaseAll();
            touchState.Active = enabled;
            ControllerRevision++;
            foreach (var p in playerTable) p.controllers.joysticks.Remove(touchJoystick);
            if (enabled) playerTable[0].controllers.joysticks.Add(touchJoystick);
            RefreshPadTypes();
            var args = new ControllerStatusChangedEventArgs(touchJoystick.name, touchJoystick.id, ControllerType.Joystick);
            if (enabled) ControllerConnectedEvent?.Invoke(args);
            else ControllerDisconnectedEvent?.Invoke(args);
        }

        // Port: InputPadRewired reads its pad's icon type (and with it the confirm swap) again only after
        // a frame with no joystick. Player 1 can change pads without one: touch and a real pad swap in one
        // call, and with shared pads (Host.PadSharing) another connected pad takes over when its own is
        // unplugged, or hands back when it returns. Neither happens with real Rewired.
        static void RefreshPadTypes() => UnityEngine.Object.FindObjectOfType<MyGame.InputController>()?.Refresh();

        public static bool isReady { get; private set; }

        public static event Action<ControllerStatusChangedEventArgs> ControllerConnectedEvent;
        public static event Action<ControllerStatusChangedEventArgs> ControllerDisconnectedEvent;

        /// Called by the host once input is up; tracks joypad hot-plug.
        public static void Initialize()
        {
            if (isReady) return;
            isReady = true;
            foreach (var device in EngineValues.ConnectedPads()) Connect(device);
            Input.Singleton.JoyConnectionChanged += (device, connected) =>
            {
                ForgetConnectedPads();
                if (connected) Connect((int)device);
                else Disconnect((int)device);
            };
        }

        internal static void Connect(int device)
        {
            // Signal-only test devices have no Godot hardware metadata. Querying
            // GetJoyInfo for these emits an engine error; use their slot identity.
            if (Array.IndexOf(EngineValues.ConnectedPads(), device) < 0)
            {
                Connect(device, "", "");
                return;
            }
            var info = Input.GetJoyInfo(device);
            Variant key = "serial_number";
            using var ownInfo = info.Own(); using var ownKey = key.Own();
            string serial = "";
            if (info.TryGetValue(key, out var value)) using (value.Own()) serial = value.AsString();
            Connect(device, Input.GetJoyGuid(device), Input.GetJoyName(device), serial);
        }

        /// Test hook: connect a pad that reports a real controller's name and SDL
        /// GUID, driven by `source`, as if it were hot-plugged.
        public static Joystick ConnectTestJoystick(TouchGamepad source, string hardwareName, string hardwareGuid = "")
        {
            int device = -100 - nextJoystickId;
            source.Active = true;
            Connect(device, hardwareGuid, hardwareName, "", source);
            return joysticks[device];
        }

        public static void DisconnectTestJoystick(Joystick joystick) => Disconnect(joystick.device);

        internal static void Connect(int device, string hardwareGuid, string hardwareName, string serialNumber = "", TouchGamepad source = null)
        {
            if (joysticks.ContainsKey(device)) return;
            ForgetConnectedPads();
            // Release and unassign touch before selecting the first free player.
            EnableTouchGamepad(false);
            var joystick = source != null
                ? new Joystick(source, device, nextJoystickId++, hardwareGuid, hardwareName)
                : new Joystick(device, nextJoystickId++, hardwareGuid, hardwareName, serialNumber);
            joysticks[device] = joystick;
            ControllerRevision++;
            // Player 1's own pad wakes up while they play with the friend's: both are theirs, and the next select shares them out.
            // One that was Player 2's before comes as a new one does.
            if (FindDisconnected(joystick, true) is >= 0 and var known && disconnected[known].Owners is { Length: > 0 } owners)
            {
                bool own = Array.IndexOf(owners, 0) >= 0;
                if (!own || TwoPlayers?.Invoke() != true) KeepPadInHand(own);
            }
            if (!RestoreJoystick(joystick)) AutoAssignJoystick(joystick);
            else UseOwnerlessPad(joystick);
            GiveSparePad(joystick);
            RefreshPadTypes();
            ControllerConnectedEvent?.Invoke(new ControllerStatusChangedEventArgs(joystick.name, joystick.id, ControllerType.Joystick));
        }

        static void AutoAssignJoystick(Joystick joystick)
        {
            KeepPadInHand();
            // A new pad is for the friend when Player 1 plays on the keyboard.
            if (PlayerWithoutPad() is { } needy)
            {
                joystick.guest = needy.id == 1 && playerTable[0].controllers.joysticks.Count == 0;
                needy.controllers.joysticks.Add(joystick);
                return;
            }
            foreach (var p in playerTable)
            {
                if (p.id == SystemPlayerId || p.controllers.joysticks.Count > 0) continue;
                p.controllers.joysticks.Add(joystick);
                return;
            }
            joystick.spare = true;
        }

        // Port: another pad comes. The friend's that Player 1 plays with by now stays theirs, and a new one is Player 2's,
        // on the select too. But a friend who has played with it also presses its buttons after the match: then it is theirs
        // on the select, while Player 1 is at the keyboard, and when it is Player 1's `own` pad that comes back.
        static void KeepPadInHand(bool own = false)
        {
            var (one, two) = (playerTable[0].controllers.joysticks, playerTable[1].controllers.joysticks);
            if (one.Count > 0 || two.Find(pad => pad.guest && pad.alone) is not { } held) return;
            bool select = TwoPlayers?.Invoke() == true, keyboard = PlayerOneOnKeyboard?.Invoke() == true;
            if (held.friends && (select || keyboard || own) || select && keyboard) return;
            two.Remove(held);
            one.Add(held);
            held.guest = false;
        }

        // The friend's pad is used: by Player 1, or by the friend? On the select and in a match, Player 1 without anything
        // else came with it. On the select whoever plugged it in tries it, and that may be Player 1.
        internal static void GuestUsed(Joystick pad)
        {
            bool hasOwn = playerTable[0].controllers.joysticks.Count > 0;
            if (TwoPlayers?.Invoke() != true) pad.alone = !hasOwn;
            else if (hasOwn || PlayerOneOnKeyboard?.Invoke() == true) { pad.alone = false; pad.friends |= Selecting?.Invoke() != true; }
        }

        // Port: a spare pad (a third one, which found both players with one) comes back to nobody. While neither
        // player has a pad, and one of theirs is away, it is the only one there, so it is given out as a new pad
        // is. A pad a player let go of (the options screen's 'none') is not spare and stays nobody's, as does
        // one from settings saved before this was noted.
        static void UseOwnerlessPad(Joystick joystick)
        {
            if (!joystick.spare || Array.Exists(playerTable, p => p.controllers.joysticks.Count > 0)) return;
            if (disconnected.Exists(away => Array.Exists(away.Owners, owner => owner != SystemPlayerId))) AutoAssignJoystick(joystick);
        }

        // In 2-player play, the player who can't act for want of a pad while the other can. Player 1
        // can always use the keyboard, so counts only while not using it.
        static Player PlayerWithoutPad()
        {
            if (TwoPlayers?.Invoke() != true) return null;
            bool one = playerTable[0].controllers.joysticks.Count > 0 || PlayerOneOnKeyboard?.Invoke() == true;
            bool two = playerTable[1].controllers.joysticks.Count > 0;
            return one == two ? null : playerTable[one ? 1 : 0];
        }

        internal static bool GuestPad => playerTable[1].controllers.joysticks.Exists(pad => pad.guest);
        internal static bool GuestPadFree => GuestPad && TwoPlayers?.Invoke() != true;

        // Port: in 2-player play nobody is left without a pad while there is one to spare: a connected
        // pad nobody holds, or the second of the other player's two. A pad going back to its old owner
        // (RestoreJoystick) otherwise gave a Player 1 who had since picked up another pad both, and
        // Player 2, who had just plugged it in, none (spec/pads.qnt, nobodyStranded). `arrived` is the pad
        // just plugged in, the likeliest one meant; else the holder keeps the pad they used last (the
        // later of two that were never used).
        // Nobody's only pad is taken, so a pad still returns to its owner when they need it.
        static void GiveSparePad(Joystick arrived = null)
        {
            if (PlayerWithoutPad() is not { } needy) return;
            var held = playerTable[1 - needy.id].controllers.joysticks;
            Joystick spare = null;
            foreach (var joystick in joysticks.Values)
                if (!held.Contains(joystick) && (spare == null || joystick == arrived)) spare = joystick;
            if (held.Count > 1 && (spare == null || held.Contains(arrived)))
            {
                spare = held[0];
                foreach (var joystick in held) if (joystick == arrived || spare != arrived && joystick.used < spare.used) spare = joystick;
            }
            if (spare == null) return;
            held.Remove(spare);
            spare.guest = false;
            needy.controllers.joysticks.Add(spare);
            ControllerRevision++;
        }

        /// The cousin select opened: pads traded in one-player play are shared out again.
        public static void ShareOutPads()
        {
            uint before = ControllerRevision;
            GiveSparePad();
            if (ControllerRevision != before) RefreshPadTypes();
        }

        static bool RestoreJoystick(Joystick joystick, bool allowModelMatch = true)
        {
            int previous = FindDisconnected(joystick, allowModelMatch);
            if (previous < 0) return false;
            foreach (int owner in disconnected[previous].Owners)
                players.GetPlayer(owner).controllers.joysticks.Add(joystick);
            joystick.spare = disconnected[previous].Spare;
            joystick.guest = disconnected[previous].Guest;
            disconnected.RemoveAt(previous);
            return true;
        }

        static int FindDisconnected(Joystick joystick, bool allowModelMatch)
        {
            int candidate = -1, matches = 0;
            for (int i = 0; i < disconnected.Count; i++)
            {
                var old = disconnected[i];
                if (!string.Equals(old.HardwareGuid, joystick.hardwareGuid, StringComparison.OrdinalIgnoreCase)
                    || old.RawName != joystick.rawName || old.SerialNumber != joystick.serialNumber) continue;
                if (joystick.serialNumber.Length > 0) return i;
                // Godot's GUID describes a model, not a unique physical device. At launch
                // (the exact pass) the device slot, in discovery order, keeps identical pads
                // distinct. On hot-plug it does not: Godot hands out the lowest free slot, so a
                // twin that drops out and returns while the other is away lands in the other's
                // slot and took its players (Player 2's pad then drove Player 1 and Player 2 had
                // none, spec/pads.qnt replugKeepsOwners). Empty metadata (e.g. synthetic
                // signals) identifies only the slot.
                if ((!allowModelMatch || joystick.hardwareGuid.Length == 0) && old.Device == joystick.device) return i;
                if (candidate < 0 || old.Owners.Length > 0 || disconnected[candidate].Owners.Length == 0) candidate = i;
                matches++;
            }
            // One matching known pad identifies the pad. With several identical pads unplugged,
            // take the newest record with owners (else the newest): the pad unplugged last, or
            // one connected when the settings were saved. A pad plugged straight back is the
            // one unplugged last, so it returns to its players. Identical pads cannot be told
            // apart; consuming a record leaves the other for its twin. Auto-assigning gave a
            // keyboard-only Player 1 Player 2's pad and kept both records to resurface later
            // (spec/pads.qnt, ownersKept, keyboardP1KeepsOffP2Pads and ambiguousTwinTakesAnOwner).
            return allowModelMatch && matches > 0 && joystick.hardwareGuid.Length > 0 ? candidate : -1;
        }

        static JoystickAssignment CaptureAssignment(Joystick joystick)
        {
            var owners = Array.FindAll(playerTable, p => p.controllers.joysticks.Contains(joystick));
            return new(joystick.device, joystick.hardwareGuid, joystick.rawName, joystick.serialNumber,
                Array.ConvertAll(owners, p => p.id), owners.Length == 0 && joystick.spare, joystick.guest);
        }

        internal static string SaveJoystickAssignments()
        {
            // Keep absent pads so a save made while unplugged preserves their owners.
            var assignments = new List<JoystickAssignment>(disconnected);
            foreach (var joystick in joysticks.Values) assignments.Add(CaptureAssignment(joystick));
            return JsonSerializer.Serialize(assignments);
        }

        internal static void LoadJoystickAssignments(string json)
        {
            JoystickAssignment[] assignments;
            try { assignments = JsonSerializer.Deserialize<JoystickAssignment[]>(json); }
            catch (JsonException) { return; }
            if (assignments == null || Array.Exists(assignments, a => a?.HardwareGuid == null || a.RawName == null
                || a.SerialNumber == null || a.Owners == null || Array.Exists(a.Owners, owner => players.GetPlayer(owner) == null))) return;

            disconnected.Clear();
            disconnected.AddRange(assignments);
            if (joysticks.Count == 0) return;

            // Resolve all exact identities before matching by model or auto-assigning.
            foreach (var p in playerTable) p.controllers.joysticks.RemoveAll(j => !j.IsTouch);
            var unmatched = new List<Joystick>();
            foreach (var joystick in joysticks.Values)
                if (!RestoreJoystick(joystick, allowModelMatch: false)) unmatched.Add(joystick);
            unmatched.RemoveAll(joystick => RestoreJoystick(joystick));
            foreach (var joystick in unmatched) AutoAssignJoystick(joystick);
            foreach (var joystick in joysticks.Values) UseOwnerlessPad(joystick);
            ControllerRevision++;
        }

        internal static void Disconnect(int device)
        {
            if (!joysticks.TryGetValue(device, out var joystick)) return;
            ForgetConnectedPads();
            KatamariReroll.Host.LostPad.Going(joystick);
            disconnected.Add(CaptureAssignment(joystick));
            joysticks.Remove(device);
            ControllerRevision++;
            foreach (var p in playerTable) p.controllers.joysticks.Remove(joystick);
            GiveSparePad();
            RefreshPadTypes();
            ControllerDisconnectedEvent?.Invoke(new ControllerStatusChangedEventArgs(joystick.name, joystick.id, ControllerType.Joystick));
        }

        public static class players
        {
            internal static IEnumerable<Player> AllPlayers => playerTable;
            static Player[] allPlayers => playerTable;
            public static int playerCount => allPlayers.Length - 1;
            public static int allPlayerCount => allPlayers.Length;
            public static IList<Player> Players => Array.FindAll(allPlayers, p => p.id != SystemPlayerId);
            public static IList<Player> AllPlayersList => allPlayers;
            public static Player SystemPlayer => Array.Find(allPlayers, p => p.id == SystemPlayerId);
            public static Player GetPlayer(int playerId) => Array.Find(allPlayers, p => p.id == playerId);
            public static Player GetPlayer(string playerName) => Array.Find(allPlayers, p => p.name == playerName);
            public static int[] GetPlayerIds() => Array.ConvertAll(allPlayers, p => p.id);
            public static Player GetSystemPlayer() => SystemPlayer;
        }

        public static class controllers
        {
            public static int joystickCount => joysticks.Count + (touchState?.Active == true ? 1 : 0);
            public static IList<Joystick> Joysticks
            {
                get { var result = new List<Joystick>(joysticks.Values); if (touchState?.Active == true) result.Add(touchJoystick); return result; }
            }
            public static Joystick GetJoystick(int joystickId)
            {
                if (touchState?.Active == true && touchJoystick.id == joystickId) return touchJoystick;
                foreach (var j in joysticks.Values) if (j.id == joystickId) return j;
                return null;
            }
        }
    }

    public sealed class ControllerStatusChangedEventArgs : EventArgs
    {
        public ControllerStatusChangedEventArgs(string name, int controllerId, ControllerType controllerType)
        {
            this.name = name;
            this.controllerId = controllerId;
            this.controllerType = controllerType;
        }

        public string name { get; }
        public int controllerId { get; }
        public ControllerType controllerType { get; }
    }

    /// The Rewired Input Manager component on the RewiredInputManager prefab.
    public class InputManager : UnityEngine.MonoBehaviour
    {
        void Awake() => ReInput.Initialize();
    }
}

namespace Rewired.Data
{
    public abstract class UserDataStore : UnityEngine.MonoBehaviour
    {
        public abstract void Save();
        public abstract void Load();
    }

    /// Reroll's input settings store. The port adds Godot joystick assignments
    /// to the existing dictionary and uses the standard layout for remaps.
    public class UserDataStore_MCGame : UserDataStore
    {
        const string JoystickAssignmentsKey = "RocknReroll_v1_ControllerAssignments";
        [UnityEngine.SerializeField] bool isEnabled = true;
        Dictionary<string, string> saveData = new();

        public bool IsEnabled { get => isEnabled; set => isEnabled = value; }

        public Dictionary<string, string> GetInputSetting()
        {
            Save();
            return new(saveData);
        }

        public void SetInputSetting(Dictionary<string, string> data)
        {
            saveData = new(data);
            Load();
        }

        public override void Save()
        {
            if (isEnabled) saveData[JoystickAssignmentsKey] = ReInput.SaveJoystickAssignments();
        }

        public override void Load()
        {
            if (isEnabled && saveData.TryGetValue(JoystickAssignmentsKey, out var json) && !string.IsNullOrEmpty(json))
                ReInput.LoadJoystickAssignments(json);
        }
    }
}
