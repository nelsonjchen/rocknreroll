using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Godot;
using MyGame;
using Rewired;
using GS = KatamariReroll.Platform.GameSettings;

namespace KatamariReroll.Host;

/// DualSense HD rumble as a player meets it, on a Mac without one: the pads are names, the pad's devices are `Fake`.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/hd_rumble_contract.tscn
public partial class HdRumbleContract : Node
{
    int checks;
    void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); GD.Print("  ok " + message); }

    /// The Mac with a DualSense on its cable (`Usb`) or on Bluetooth (`Air`).
    sealed class Fake : DualSenseHaptics.IDevices
    {
        public bool Usb, Air, Runs = true, MacOutput;
        public uint Id = 7;
        public float Level = .25f;
        public int Looks, Selects, Wakes, UsbOpens, UsbCloses, AirOpens, AirCloses;
        public int GameThread, OnGameThread;
        public ManualResetEventSlim Hang, HangClose;
        void Called() { if (System.Environment.CurrentManagedThreadId == GameThread) OnGameThread++; }
        public bool FindUsb(out uint id, out string uid, out double rate)
        {
            Called(); Looks++; Hang?.Wait();
            (id, uid, rate) = (Id, "DualSense:1", 48000);
            return Usb;
        }
        public bool OpenUsb(string uid, double rate) { Called(); UsbOpens++; return Runs = true; }
        public bool UsbRuns => Runs;
        public void CloseUsb() { Called(); HangClose?.Wait(); UsbCloses++; }
        public void SelectHaptics() { Called(); Selects++; }
        public float Volume(uint id) { Called(); return Usb && id == Id ? Level : -1f; }
        public bool SetVolume(uint id, float volume) { Called(); if (!Usb || id != Id) return false; Level = volume; return true; }
        public bool IsMacOutput(uint id) => MacOutput;
        public bool OpenBluetooth() { Called(); if (Air) AirOpens++; return Air; }
        public bool BluetoothRuns => Air;
        public void CloseBluetooth() { Called(); AirCloses++; }
        public void Wake() => Wakes++;
    }

    const string DualSense = "DualSense Wireless Controller";
    static Joystick Pad(int device) => ReInput.controllers.Joysticks.Single(j => j.device == device);
    static void Connect(int device, string model, string serial = "") => ReInput.Connect(device, model, model, serial);
    const BindingFlags Inside = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    static object Read(string name) => typeof(DualSenseHaptics).GetField(name, Inside).GetValue(null);
    static float Motor => (float)Read("motorStrong");
    static bool Driven => DualSenseHaptics.Owns(ReInput.controllers.Joysticks.FirstOrDefault(j => j.isDualSense));

    /// Frames, with a look at the devices in each, until the worker has done its part.
    static void Frames(int count = 3)
    {
        for (int i = 0; i < count; i++)
        {
            DualSenseHaptics.Tick();
            if (!SpinWait.SpinUntil(() => !DualSenseHaptics.Busy, 5000)) throw new Exception("the worker is stuck");
        }
        Thread.Sleep(5); // a Select on its own way
    }

    /// Bluetooth: a report the Mac doesn't take holds the sender while the coils are closed, and then comes back.
    /// The pad is a number, and DualSenseMac must not hand it to the Mac: SendTo takes the reports.
    void StuckSender()
    {
        var pad = new IntPtr(0x1234);
        var mac = new DualSenseMac();
        var sent = new System.Collections.Concurrent.ConcurrentQueue<(IntPtr Device, byte Report)>();
        using var stuck = new ManualResetEventSlim();
        System.Reflection.FieldInfo Field(string name) => typeof(DualSenseMac).GetField(name, Inside);
        DualSenseMac.SendTo = (device, report) => { sent.Enqueue((device, report[0])); if (sent.Count == 1) stuck.Wait(); return 0; };
        try
        {
            Field("btDevice").SetValue(null, pad);
            typeof(DualSenseMac).GetMethod("StartSender", Inside).Invoke(null, null);
            var sender = (Thread)Field("btThread").GetValue(null);
            DualSenseHaptics.SetMotors(1f, 1f); mac.Wake();
            Check(SpinWait.SpinUntil(() => sent.Count == 1, 2000), "Bluetooth: the first report hangs");
            mac.CloseBluetooth();
            Check(sender.IsAlive && (IntPtr)Field("btDevice").GetValue(null) == IntPtr.Zero, "the coils close without it");
            stuck.Set();
            Check(sender.Join(2000), "it comes back, and the sender ends");
            Check(sent.All(s => s.Device == pad), "nothing is sent to a pad that is gone");
            Check(sent.Count == 1, "nor anything more to the one that hung");
        }
        finally { stuck.Set(); DualSenseHaptics.SetMotors(0f, 0f); DualSenseMac.SendTo = null; }
    }

    public override void _Ready()
    {
        var folder = Path.Combine(Path.GetTempPath(), "katamari-hd-rumble-" + Guid.NewGuid().ToString("N"));
        var fake = new Fake { GameThread = System.Environment.CurrentManagedThreadId };
        try
        {
            Directory.CreateDirectory(folder); UnityEngine.Application.UserRoot = folder;
            string volumeFile = Path.Combine(folder, "dualsense-volume.txt");
            DualSenseHaptics.Devices = fake;
            DualSenseHaptics.LookMsec = 0;
            bool testRun = DualSenseHaptics.TestRun;
            DualSenseHaptics.TestRun = false; // the pad here is no real one
            bool sharing = true;
            ReInput.SharePlayerOnePads = () => sharing;
            var input = (InputController)Activator.CreateInstance(typeof(InputController), nonPublic: true);
            typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Inside).SetValue(null, input);
            var holder = new UnityEngine.GameObject("pads");
            var pads = (InputPadBase[])typeof(InputController).GetField("gamePad", Inside).GetValue(input);
            for (int i = 0; i < 2; i++) { pads[i] = holder.AddComponent<InputPadRewired>(); pads[i].ID = i; }
            var p1 = ReInput.players.GetPlayer(0);
            bool Owns() => DualSenseHaptics.Owns(p1);
            var work = (GlobalWork)Activator.CreateInstance(typeof(GlobalWork), nonPublic: true);
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
            // As REROLL's options write it.
            void Vibration(int player, bool on) { work.isVibration[player] = on; pads[player].IsVibration = on; }

            // A test run, as this one is by itself, never opens a pad.
            Check(testRun, "a run without a window is a test run");
            fake.Usb = true; Connect(2, DualSense, "a"); Vibration(0, true);
            DualSenseHaptics.TestRun = true; Frames(20);
            Check(fake.Looks == 0 && !Driven && fake.Level == .25f, "a test run never looks at the pad's devices");
            DualSenseHaptics.TestRun = false;

            // REROLL's Vibration option is the only switch: the presets, and a key left by a test build, change nothing.
            foreach (var preset in new[] { "original", "chef" })
                foreach (var left in new bool?[] { null, true, false })
                {
                    if (left is { } value) GS.Set("hdRumble", value);
                    GS.Set("preset", preset); Frames();
                    Check(Driven && Owns(), $"{preset}, Vibration on and a DualSense there: HD rumble (hdRumble in settings.json: {left?.ToString() ?? "none"})");
                }
            DualSenseHaptics.SetMotors(.5f, .5f); Vibration(0, false); Frames();
            Check(!Driven && Motor == 0f && fake.Level == .25f, "Vibration off: silent, and the pad let go of");
            Vibration(1, true); Frames();
            Check(!Driven, "Player 2's Vibration is not for Player 1's pad");
            pads[0].IsVibration = true; Frames();
            Check(!Driven, "nor is a pad object REROLL starts as shaking, before the option reaches it");
            Vibration(1, false); Vibration(0, false);
            ReInput.Disconnect(2); Frames();
            foreach (var key in new[] { "UsbOpens", "UsbCloses", "Looks", "Selects" }) typeof(Fake).GetField(key).SetValue(fake, 0);
            fake.Usb = false;

            // Nothing to do: nothing is looked at.
            Vibration(0, true);
            Frames(50); Connect(1, "Xbox Wireless Controller"); Frames(50);
            Check(fake.Looks == 0, "no pad, or another one: the Mac's devices are never looked at");
            ReInput.Disconnect(1);
            fake.Usb = true; Vibration(0, false); Connect(2, DualSense, "a"); Frames();
            Check(fake.Looks == 0 && fake.Level == .25f && !Driven, "Vibration off: the DualSense isn't touched");

            // The cable.
            Vibration(0, true); Frames();
            Check(Driven && fake is { UsbOpens: 1, Level: 1f } && fake.Selects >= 1, "Vibration on: its coils open, at full volume");
            Check(DualSenseHaptics.Owns(p1), "and the player's rumble is the Switch's");
            Frames(20);
            Check(fake is { UsbOpens: 1, UsbCloses: 0 }, "they stay open");
            Check(fake.OnGameThread == 0, "the game's thread never waits for a device");

            // Vibration switched off while it shakes.
            DualSenseHaptics.SetMotors(.5f, .5f);
            PadRumble.TrackCoils(((InputPadRewired)pads[0]).PortShaken, p1.controllers.Joysticks);
            Vibration(0, false); pads[0].StopVibration();
            Check(Motor == 0f, "Vibration off in the options: silent at once");
            Frames();
            Check(!Driven && Motor == 0f && fake is { UsbCloses: 1, Level: .25f } && !File.Exists(volumeFile), "and the coils close, and the pad's volume is its own again");
            Vibration(0, true); Frames();
            Check(Driven && fake.UsbOpens == 2, "and on again at once");

            // Two DualSenses.
            DualSenseHaptics.SetMotors(.5f, .5f);
            Connect(3, DualSense, "b"); Frames();
            Check(!DualSenseHaptics.Owns(Pad(2)) && !DualSenseHaptics.Owns(Pad(3)) && Motor == 0f && fake.Level == .25f, "two DualSenses: REROLL's rumble for both, for nothing tells whose coils they are");
            ReInput.Disconnect(3); Frames();
            Check(Driven, "one again: its coils");

            // Another pad in the player's hands.
            foreach (var player in ReInput.players.AllPlayers) player.controllers.ClearControllersOfType(ControllerType.Joystick);
            Connect(1, "Xbox Wireless Controller");
            foreach (var player in ReInput.players.AllPlayers) player.controllers.ClearControllersOfType(ControllerType.Joystick);
            Pad(2).used = 5; Pad(1).used = 4;
            Check(p1.controllers.joystickCount == 2 && DualSenseHaptics.Owns(p1), "with two pads, the DualSense in hand: the Switch's clips");
            Pad(1).used = 6;
            Check(!DualSenseHaptics.Owns(p1) && Driven, "the Xbox pad in hand: REROLL's rumble, which it can play");

            // One player, two pads: the first is Player 1's and lies on the desk, the second is Player 2's and drives the Prince.
            p1.controllers.AddController(Pad(1), true); ReInput.players.GetPlayer(1).controllers.AddController(Pad(2), true);
            Pad(2).used = 7; Frames();
            Check(p1.controllers.joystickCount == 1 && Driven && Owns(), "Player 2's DualSense in Player 1's hands: its coils, and the Switch's clips");
            typeof(InputPadRewired).GetField("player", Inside).SetValue(pads[0], p1);
            typeof(ReInput).GetProperty("isReady").SetValue(null, true); // without a look at this Mac's pads
            void Bump() { pads[0].StopVibration(); pads[0].Vibration(1f); }
            Pad(1).used = 8; Bump();
            Check(!Owns() && Pad(1).Shaking && Pad(2).Shaking, "the other pad in hand: a bump shakes both");
            ReInput.Disconnect(2); Connect(3, "Xbox Wireless Controller", "c"); ReInput.players.GetPlayer(1).controllers.AddController(Pad(3), true);
            Pad(3).used = 9; Bump();
            Check(Pad(1).Shaking && Pad(3).Shaking, "two Xbox pads: a bump shakes the one in hand");
            pads[0].StopVibration();
            Check(!Pad(1).Shaking && !Pad(3).Shaking, "and both are still again");
            Bump();
            ((System.Collections.IEnumerator)typeof(InputPadRewired).GetMethod("IVibration", Inside).Invoke(pads[0], [0f])).MoveNext();
            Check(!Pad(1).Shaking && !Pad(3).Shaking, "also when a bump's time runs out");
            sharing = false; Bump();
            Check(Pad(1).Shaking && !Pad(3).Shaking, "2 players, or 'Every pad drives the Prince' off: only Player 1's own");
            pads[0].StopVibration(); sharing = true;
            foreach (var player in ReInput.players.AllPlayers) player.controllers.ClearControllersOfType(ControllerType.Joystick);
            ReInput.Disconnect(3); ReInput.Disconnect(1);
            Connect(2, DualSense, "a"); foreach (var player in ReInput.players.AllPlayers) player.controllers.ClearControllersOfType(ControllerType.Joystick);
            Frames(); int closed = fake.UsbCloses;

            // The cable pulled while it shakes, and plugged in again.
            DualSenseHaptics.SetMotors(.5f, .5f);
            fake.Usb = false; ReInput.Disconnect(2); Frames();
            Check(Motor == 0f && fake.UsbCloses == closed + 1 && File.Exists(volumeFile), "unplugged while it shakes: over, and its volume is noted for the next time");
            fake.Usb = true; fake.Id = 9; Connect(2, DualSense, "a"); Frames();
            Check(Driven && fake.Level == 1f && Motor == 0f, "plugged in again: its coils are back, and still");
            Vibration(0, false); Frames();
            Check(fake.Level == .25f && !File.Exists(volumeFile), "and the volume from before the unplugging comes back");
            Vibration(0, true); Frames();

            // From the cable to Bluetooth and back.
            fake.Usb = false; fake.Air = true; Frames();
            Check(Driven && fake.AirOpens == 1, "the cable goes and Bluetooth is there: over Bluetooth");
            int wakes = fake.Wakes; Thread.Sleep(550); DualSenseHaptics.SetMotors(.5f, 0f);
            Check(fake.Wakes == wakes + 1, "a bump wakes the Bluetooth sender at once");
            fake.Usb = true; Frames();
            Check(Driven && fake is { AirCloses: 1 } && fake.Level == 1f && Motor == 0f, "the cable comes back: over the cable");
            fake.Air = false;

            // The Mac slept, or the sound system dropped the stream.
            int opens = fake.UsbOpens; fake.Runs = false; Frames();
            Check(Driven && fake.UsbOpens == opens + 1, "a stream that no longer asks for sound is opened again");

            // The Mac's sound comes out of the pad.
            fake.MacOutput = true; Frames();
            Check(Driven && fake.Level == .25f, "the pad becomes the Mac's sound output: its volume is the player's");
            fake.Level = .6f; Frames();
            Check(fake.Level == .6f, "and stays");
            fake.MacOutput = false; Frames(); fake.Level = .4f; Vibration(0, false); Frames();
            Check(fake.Level == .4f, "a volume the player set meanwhile isn't undone");
            File.WriteAllLines(volumeFile, new[] { "DualSense:1", "0.1" }); fake.Level = 1f; fake.MacOutput = true; Vibration(0, true); Frames();
            Check(fake.Level == .1f, "left at full by a crash, it is put right even where the Mac's sound comes out");

            // At volume 0 the coils are mute, and that volume is the player's: REROLL's rumble then.
            fake.Level = 0f; Frames();
            Check(!Driven && !Owns() && fake.Level == 0f, "the Mac's sound comes out of the pad, at volume 0: REROLL's rumble");
            opens = fake.UsbOpens; Frames(20);
            Check(fake.UsbOpens == opens, "and the coils aren't tried again and again");
            fake.Level = .5f; Frames();
            Check(Driven && Owns() && fake.Level == .5f, "turned up: its coils, at the player's volume");
            fake.MacOutput = false; fake.Level = 0f; Vibration(0, false); Frames(); Vibration(0, true); Frames();
            Check(Driven && fake.Level == 1f, "at 0 but not the Mac's output, as macOS keeps it: full");
            fake.MacOutput = true; Frames();
            Check(!Driven && fake.Level == 0f && !File.Exists(volumeFile), "it becomes the Mac's output: 0 again, and REROLL's rumble");
            fake.Usb = false; fake.Air = true; Frames();
            Check(Driven, "the cable goes: Bluetooth, which has no volume");
            fake.Usb = true; fake.Air = false; fake.Level = .1f; Frames();
            fake.MacOutput = false; Frames();

            // Frames cost nothing worth measuring, and leave no garbage.
            DualSenseHaptics.LookMsec = 1000000; Frames(2);
            for (int i = 0; i < 1000; i++) Cost();
            long bytes = GC.GetAllocatedBytesForCurrentThread(); var clock = Stopwatch.StartNew();
            for (int i = 0; i < 10000; i++) Cost();
            double each = clock.Elapsed.TotalMilliseconds / 10;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            GD.Print($"  a frame: {each:0.00} µs, {bytes / 10000.0:0.0} bytes");
            Check(each < 50 && bytes < 10000, "a frame of it is under 0.05 ms and leaves no garbage");
            void Cost() { DualSenseHaptics.Tick(); DualSenseHaptics.Owns(p1); DualSenseHaptics.SetMotors(.1f, .1f); }

            // A harness's pad is no DualSense of the player's.
            ReInput.Disconnect(2); DualSenseHaptics.LookMsec = 0; Frames();
            int looks = fake.Looks;
            var test = ReInput.ConnectTestJoystick(new TouchGamepad(), DualSense); Frames();
            Check(test.isDualSense && !DualSenseHaptics.Owns(test) && fake.Looks == looks, "a harness's DualSense never opens a real one");
            ReInput.DisconnectTestJoystick(test);

            // Quitting, also while the Mac hangs.
            Connect(2, DualSense, "a"); fake.Level = .25f; Frames();
            DualSenseHaptics.SetMotors(1f, 1f);
            Check(fake.Level == 1f, "open again");
            fake.Hang = new(); DualSenseHaptics.Tick();
            Check(SpinWait.SpinUntil(() => DualSenseHaptics.Busy, 1000), "the Mac hangs");
            clock.Restart(); for (int i = 0; i < 100; i++) DualSenseHaptics.Tick();
            Check(clock.ElapsedMilliseconds < 50, "the game goes on");
            new System.Threading.Timer(_ => fake.Hang.Set(), null, 300, Timeout.Infinite);
            clock.Restart(); DualSenseHaptics.Shutdown();
            Check(clock.ElapsedMilliseconds < 1400 && Motor == 0f && fake.Level == .25f, "quitting while it shakes: the pad is still, with its own volume");
            looks = fake.UsbOpens; Frames();
            Check(fake.UsbOpens == looks, "and nothing opens after that");
            fake.Hang = null;
            void Reopen() { typeof(DualSenseHaptics).GetField("down", Inside).SetValue(null, false); Frames(); Check(Driven, "open once more"); DualSenseHaptics.SetMotors(1f, 1f); }
            Reopen(); int closes = fake.UsbCloses;
            fake.HangClose = new();
            using (new System.Threading.Timer(_ => fake.HangClose.Set(), null, 20000, Timeout.Infinite))
            {
                clock.Restart(); DualSenseHaptics.Shutdown();
                Check(!fake.HangClose.IsSet && Motor == 0f, "a pad that hangs while it is closed doesn't hold the quit");
                GD.Print($"  the quit waited {clock.ElapsedMilliseconds} ms (1500, more on a busy Mac)");
                fake.HangClose.Set();
                Check(SpinWait.SpinUntil(() => fake.Level == .25f && !File.Exists(volumeFile), 5000) && fake.UsbCloses == closes + 1, "and is closed all the same if it comes back");
            }
            fake.HangClose = null;
            Reopen(); DualSenseHaptics.Shutdown();
            Check(!(bool)Read("gone") && fake.Level == .25f && !Driven, "with nothing hanging the quit waits for the closing, no longer");
            Check(fake.OnGameThread == 0, "nor does the game's thread call a device to quit");

            StuckSender();

            GD.Print($"HdRumbleContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { fake.Hang?.Set(); fake.HangClose?.Set(); GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { Directory.Delete(folder, true); }
    }
}
