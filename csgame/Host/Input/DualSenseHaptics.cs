using System;
using System.IO;
using System.Threading;
using Godot;

namespace KatamariReroll.Host;

/// DualSense HD rumble (Mac only): REROLL's Switch HD Rumble clips on a DualSense's voice coils, over USB or
/// Bluetooth. It has no switch of its own: it is on in every preset while
/// REROLL's Vibration option is on and a DualSense is connected. With Vibration off the pad isn't touched.
///
/// Each bnvib sample is two bands (amplitude, frequency) and is rendered as two phase-continuous sines,
/// as a Switch actuator plays it. Clips advance the way the Switch build sent
/// them: one value per 30 fps frame, 3 samples per frame, 4 when the position
/// is a multiple of 10 (VibrationData.GetVibrationValue, traced).
///
/// While a pad is driven here, its plain rumble is rendered on the coils too
/// (Rewired shim), so SDL never switches the pad to rumble emulation, which
/// would silence the audio haptics. Every other pad keeps plain rumble through
/// SDL.
///
/// Finding, opening and closing the pad's devices takes milliseconds, so it runs on a worker thread (Tick,
/// Work); the game's thread only reads `backend`. Until the coils are open, rumble is REROLL's plain one.
/// The Mac's devices are in DualSenseMac.cs.
public static class DualSenseHaptics
{
    public static bool Available => OperatingSystem.IsMacOS();
    /// A test run never shakes a real pad: one with no window, or a capture run (KATAMARI_CAPTURE_NO_FOCUS=1).
    /// KATAMARI_RUMBLE=0 makes any other launch one, and KATAMARI_RUMBLE=1 lets a test shake the pad after all.
    /// Contracts with their own Devices turn it off here.
    internal static bool TestRun = System.Environment.GetEnvironmentVariable("KATAMARI_RUMBLE") switch
    {
        "1" => false,
        "0" => true,
        _ => System.Environment.GetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS") == "1" || DisplayServer.GetName() == "headless",
    };
    // (test only) KATAMARI_HAPTICS_TRACE=1 logs every clip, motor change and
    // audio-stream stats with Unix-ms timestamps for test_ingame_haptics.py.
    internal static readonly bool Trace = System.Environment.GetEnvironmentVariable("KATAMARI_HAPTICS_TRACE") == "1";
    // The game quit without waiting for a hung device: a thread that comes back must not call Godot any more.
    static volatile bool gone;
    static void Log(string text) { if (!gone) GD.Print($"[dualsense-haptics] t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} {text}"); }
    internal static void Warn(string text) { if (!gone) GD.PushWarning($"[dualsense-haptics] {text}"); }

    const double FrameRate = 30.0;         // the Switch build's frame rate
    // Plain rumble on the coils: strong motor as Nintendo's default low band,
    // weak motor as its default high band (guessed rendering of motor values).
    const double MotorLowHz = 160.0, MotorHighHz = 320.0;

    /// The Mac's side of the pad, called only off the game's thread (Wake aside), one call at a time.
    /// Contracts put their own in place.
    internal interface IDevices
    {
        /// A connected DualSense's sound device (USB only); `uid` stays the same when it is plugged in again.
        bool FindUsb(out uint id, out string uid, out double rate);
        bool OpenUsb(string uid, double rate);
        /// The open stream still asks for sound. A pad gone, or a Mac that slept, can stop it for good.
        bool UsbRuns { get; }
        void CloseUsb();
        /// Takes a USB pad out of SDL's rumble emulation, which mutes the coils.
        void SelectHaptics();
        /// The device's output volume, or -1.
        float Volume(uint id);
        bool SetVolume(uint id, float volume);
        /// The Mac plays its sound, or its alerts, there.
        bool IsMacOutput(uint id);
        bool OpenBluetooth();
        bool BluetoothRuns { get; }
        void CloseBluetooth();
        /// Something starts to shake: the Bluetooth sender may be waiting for that.
        void Wake();
    }
    internal static IDevices Devices = OperatingSystem.IsMacOS() ? new DualSenseMac() : null;

    internal enum Backend { None, Usb, Bluetooth }
    static volatile Backend backend;

    // What plays. Shared with the audio thread, under `gate`.
    static readonly object gate = new();
    static byte[] clip;          // 4 bytes per sample: low amp, low freq, high amp, high freq
    static int clipSamples;
    static int clipPos;          // sample position, advanced once per 30 fps frame
    static double clipTickFrames; // output frames into the current 30 fps frame
    static float motorStrong, motorWeak;
    static double phaseLow, phaseHigh, phaseMotorLow, phaseMotorHigh;

    static ulong lastMotorLog;

    // ---- Which pad ----

    /// `player` plays with the DualSense driven here, so the Switch clips are its rumble. They are the only
    /// rumble then, and other pads don't play them: when the player holds another of their pads, it is REROLL's rumble for all.
    public static bool Owns(Rewired.Player player)
    {
        if (backend == Backend.None || player == null || CoilPad() is not { } coil) return false;
        var pads = PadRumble.Pads(player);
        if (!pads.Contains(coil) || !Owns(coil)) return false;
        for (var i = 0; i < pads.Count; i++)
            if (pads[i].used > coil.used) return false;
        return true;
    }

    public static bool Owns(Rewired.Joystick joystick) =>
        backend != Backend.None && joystick != null && joystick == CoilPad();

    static uint coilPadRevision = uint.MaxValue;
    static Rewired.Joystick coilPad;
    /// The one DualSense there. With two, nothing here tells which of the Mac's devices is whose pad, and Player 1's
    /// bumps could shake Player 2's: both keep REROLL's rumble. A harness's pad has no coils.
    static Rewired.Joystick CoilPad()
    {
        if (coilPadRevision != Rewired.ReInput.ControllerRevision)
        {
            coilPadRevision = Rewired.ReInput.ControllerRevision;
            Rewired.Joystick pad = null;
            var count = 0;
            foreach (var j in Rewired.ReInput.controllers.Joysticks)
                if (j.isDualSense && !j.IsTest) { pad = j; count++; }
            if (count != 1) pad = null;
            // A rumble ends with its pad: the device stays open until the next look, so a quick replug
            // would carry it on.
            if (pad != coilPad) SetMotors(0f, 0f);
            coilPad = pad;
            nextLook = 0;
        }
        return coilPad;
    }

    // ---- What it plays ----

    /// Starts a bnvib clip, replacing any clip that is playing. Returns its
    /// length in seconds as the Switch build played it.
    public static float Play(byte[] bnvib)
    {
        if (backend == Backend.None || !Parse(bnvib, out var data, out var samples))
        {
            if (Trace) Log($"clip not played (ready {backend != Backend.None}, bytes {bnvib?.Length ?? -1})");
            return 0f;
        }
        if (Trace) Log($"clip {samples} samples");
        Starting();
        lock (gate)
        {
            clip = data;
            clipSamples = samples;
            clipPos = 0;
            clipTickFrames = 0;
        }
        return (float)(FramesFor(samples) / FrameRate);
    }

    /// Plain rumble from REROLL's motor values (0..1). Both zero also stops a clip.
    public static void SetMotors(float strong, float weak)
    {
        if (strong > 0f || weak > 0f) Starting();
        lock (gate)
        {
            motorStrong = Math.Clamp(strong, 0f, 1f);
            motorWeak = Math.Clamp(weak, 0f, 1f);
            if (Trace && (motorStrong > 0f || motorWeak > 0f) && Time.GetTicksMsec() - lastMotorLog > 1000)
            {
                lastMotorLog = Time.GetTicksMsec();
                Log($"motors {motorStrong:0.00}/{motorWeak:0.00}");
            }
            if (motorStrong <= 0f && motorWeak <= 0f) clip = null;
        }
    }

    /// How long the clip still runs: 100 samples a second, as the Switch build played them.
    internal static float ClipLeft { get { lock (gate) return clip == null ? 0f : (clipSamples - clipPos) / 100f; } }

    // Number of 30 fps frames until the Switch player's position passes the end.
    static int FramesFor(int samples)
    {
        var frames = 0;
        for (var pos = 0; pos < samples; pos += pos % 10 == 0 ? 4 : 3) frames++;
        return frames;
    }

    static bool Parse(byte[] d, out byte[] data, out int samples)
    {
        data = null; samples = 0;
        if (d == null || d.Length < 12) return false;
        var off = BitConverter.ToUInt32(d, 0) == 0xC ? 16 : 8;
        if (d.Length < off + 4) return false;
        var size = (int)BitConverter.ToUInt32(d, off);
        off += 4;
        if (size < 4 || off + size > d.Length) return false;
        data = new byte[size];
        Array.Copy(d, off, data, 0, size);
        samples = size / 4;
        return true;
    }

    // ---- The devices ----

    // How often the worker looks for the pad's devices, or whether they are still there.
    internal static long LookMsec = 2000;
    static long nextLook, reselectAt, lastActivity;
    static volatile bool wanted, down;
    static int working;
    internal static bool Busy => Volatile.Read(ref working) != 0;
    // One worker at a time, and Shutdown.
    static readonly object devicesGate = new();
    static uint usbId;

    /// Once a frame. Opens the coils when there is a DualSense to shake, and lets go of it when it
    /// has gone, Vibration is switched off, or a second DualSense comes.
    public static void Tick()
    {
        if (!Available) return;
        var want = !TestRun && CoilPad() is { } pad && PadRumble.VibrationOn(pad);
        if (want != wanted) { wanted = want; nextLook = 0; }
        if (!want && backend == Backend.None) return;
        var now = System.Environment.TickCount64;
        if (reselectAt != 0 && now >= reselectAt) { reselectAt = 0; Select(); }
        if (now < nextLook || Interlocked.CompareExchange(ref working, 1, 0) != 0) return;
        nextLook = now + LookMsec;
        ThreadPool.UnsafeQueueUserWorkItem(work, null);
    }

    /// The game stands still behind another app or the Settings panel, and has no frames then: the looks go on, or a
    /// pad that becomes the Mac's sound output meanwhile would play it at full volume.
    public static void Install(Node host)
    {
        if (!Available) return;
        var timer = new Godot.Timer { Name = "DualSenseHaptics", WaitTime = 0.5, Autostart = true, ProcessMode = Node.ProcessModeEnum.Always };
        timer.Timeout += () => { if (host.GetTree().Paused) Tick(); };
        host.AddChild(timer);
    }

    static readonly WaitCallback work = _ =>
    {
        try { lock (devicesGate) if (!down) Look(); }
        catch (Exception e) { Warn(e.Message); }
        finally { Volatile.Write(ref working, 0); }
    };

    static void Look()
    {
        if (!wanted) { Close(); return; }
        var usb = Devices.FindUsb(out var id, out var uid, out var rate);
        if (down) return; // the game quit meanwhile: Shutdown closes what is open
        if (backend == Backend.Usb && !(usb && id == usbId && Devices.UsbRuns)) Close();
        if (usb && Muted(id, uid)) { Close(); return; }
        if (backend == Backend.Usb) { CheckVolume(id, uid); return; }
        // Plugging in the cable moves the pad to USB, which is better.
        if (backend == Backend.Bluetooth && !usb && Devices.BluetoothRuns) return;
        Close();
        if (usb && Devices.OpenUsb(uid, rate))
        {
            usbId = id;
            CheckVolume(id, uid);
            Opened(Backend.Usb, $"USB DualSense coils open ({rate} Hz)");
            // SDL leaves a USB pad in rumble emulation (witnessed 2026-12-06).
            Devices.SelectHaptics();
            if (System.Environment.GetEnvironmentVariable("KATAMARI_HAPTICS_SELFTEST") == "1")
            {
                // (test only) one second of the strong motor at open.
                SetMotors(1f, 0f);
                new System.Threading.Timer(_ => SetMotors(0f, 0f), null, 1000, Timeout.Infinite);
            }
        }
        else if (!usb && Devices.OpenBluetooth()) Opened(Backend.Bluetooth, "Bluetooth DualSense coils open (report 0x32, 3 kHz)");
    }

    static void Opened(Backend now, string text)
    {
        Quiet();
        backend = now;
        Log(text);
    }

    static void Close()
    {
        var was = backend;
        if (was == Backend.None) return;
        backend = Backend.None;
        Quiet();
        if (was == Backend.Usb) { Devices.CloseUsb(); RestoreVolume(); }
        else Devices.CloseBluetooth();
        Log(was == Backend.Usb ? "USB coils closed" : "Bluetooth coils closed");
    }

    static void Quiet() { lock (gate) { clip = null; motorStrong = motorWeak = 0f; } }

    /// The game quits: the pad stops and gets its volume back. A device call that hangs, the worker's or one of
    /// the closing, holds the quit for 1.5 s at most.
    public static void Shutdown()
    {
        down = true;
        if (backend == Backend.None && !Busy) return;
        Quiet();
        var closer = new Thread(static () =>
        {
            try { lock (devicesGate) Close(); }
            catch (Exception e) { Warn(e.Message); }
        }) { IsBackground = true, Name = "DualSense closing" };
        closer.Start();
        gone = !closer.Join(1500);
    }

    /// The port just stopped a rumble SDL was running on the pad (Rewired Joystick.EndGodotRumble). SDL's report
    /// lands a little later and puts the pad back in rumble emulation: select the coils again after it.
    public static void AfterGodotRumbleStop() => reselectAt = System.Environment.TickCount64 + 100;

    /// Something is about to shake: after half a second of quiet, SDL may have sent the pad a report of its own.
    static void Starting()
    {
        var now = System.Environment.TickCount64;
        if (now - lastActivity > 500) { Select(); Devices.Wake(); }
        lastActivity = now;
    }

    static void Select()
    {
        if (backend == Backend.Usb) ThreadPool.UnsafeQueueUserWorkItem(select, null);
    }
    static readonly WaitCallback select = _ =>
    {
        lock (devicesGate) if (backend == Backend.Usb) Devices.SelectHaptics();
    };

    // ---- The pad's volume ----

    // macOS keeps the pad's output volume at 0 by default, which also silences the coils, so it is full while
    // the coils are open. It is the pad's speaker's and headphones' volume too: when the Mac plays its sound there,
    // it is the player's and stays. The coils follow it, and at 0 the pad has REROLL's rumble instead.
    // The volume to give back is kept in a file as well: macOS remembers a pad's volume, and it can only be
    // set while the pad is there, so after a cable pulled out or a crash the next time puts it right.
    static float ownVolume = -1f;
    static string VolumeFile => Path.Combine(UnityEngine.Application.persistentDataPath, "dualsense-volume.txt");

    /// The Mac plays its sound through the pad, so the pad's volume is the player's, and it is 0.
    static bool Muted(uint id, string uid)
    {
        if (!Devices.IsMacOutput(id)) return false;
        if (ownVolume < 0f) TakeUpVolume(id, uid);
        RestoreVolume(id);
        return Devices.Volume(id) == 0f;
    }

    static void CheckVolume(uint id, string uid)
    {
        if (ownVolume >= 0f || Devices.IsMacOutput(id)) return;
        TakeUpVolume(id, uid);
        var volume = Devices.Volume(id);
        if (volume < 0f || volume > .99f) return;
        ownVolume = volume;
        try { File.WriteAllLines(VolumeFile, new[] { uid, volume.ToString("R", System.Globalization.CultureInfo.InvariantCulture) }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Devices.SetVolume(id, 1f);
    }

    /// The pad still has the full volume it was given before: its own is in the file.
    static void TakeUpVolume(uint id, string uid)
    {
        try
        {
            if (!File.Exists(VolumeFile) || File.ReadAllLines(VolumeFile) is not [var kept, var text, ..] || kept != uid) return;
            if (Devices.Volume(id) > .99f && float.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var volume))
                ownVolume = Math.Clamp(volume, 0f, 1f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void RestoreVolume() => RestoreVolume(usbId);
    static void RestoreVolume(uint id)
    {
        if (ownVolume < 0f) return;
        var volume = ownVolume;
        ownVolume = -1f;
        // Gone: the file keeps it for the next time.
        var now = Devices.Volume(id);
        if (now < 0f) return;
        // Not full any more: the player has set it since.
        if (now > .99f && !Devices.SetVolume(id, volume)) return;
        try { File.Delete(VolumeFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- The waves ----

    internal static bool Active { get { lock (gate) return clip != null || motorStrong > 0f || motorWeak > 0f; } }

    /// The next samples as signed 8-bit stereo at `rate`: the Bluetooth pad's coils.
    internal static void RenderBluetooth(Span<byte> output, double rate)
    {
        lock (gate)
        {
            for (var i = 0; i < output.Length; i += 2) output[i] = output[i + 1] = (byte)(sbyte)Math.Round(Next(rate) * 127);
            WrapPhases();
        }
    }

    /// Skip what the Mac was too late to send.
    internal static void Skip(int frames, double rate)
    {
        lock (gate) { for (var i = 0; i < frames; i++) Next(rate); WrapPhases(); }
    }

    /// The next samples as floats at channels 3 and 4 of `channels`: the USB pad's coils.
    internal static unsafe float RenderUsb(float* output, int frames, int channels, double rate)
    {
        var peak = 0f;
        lock (gate)
        {
            for (var f = 0; f < frames; f++)
            {
                var sample = (float)Next(rate);
                peak = Math.Max(peak, Math.Abs(sample));
                var o = output + f * channels;
                o[0] = 0f; o[1] = 0f; o[2] = sample; o[3] = sample;
            }
            WrapPhases();
        }
        return peak;
    }

    /// One output sample (-1..1) at `rate` Hz; caller holds `gate`. Bands at or
    /// above Nyquist are left out (the 3 kHz Bluetooth stream would alias them).
    static double Next(double rate)
    {
        var step = 2 * Math.PI / rate;
        var nyquist = rate / 2;
        double value = 0;
        if (clip != null)
        {
            // Switch: one value per 30 fps frame, held until the next.
            if (clipTickFrames >= rate / FrameRate)
            {
                clipTickFrames -= rate / FrameRate;
                clipPos += clipPos % 10 == 0 ? 4 : 3;
            }
            if (clipPos >= clipSamples) clip = null;
            else
            {
                var i = clipPos * 4;
                double low = Hz(clip[i + 1]), high = Hz(clip[i + 3]);
                phaseLow += step * low;
                phaseHigh += step * high;
                if (low < nyquist) value += clip[i] / 255.0 * Math.Sin(phaseLow);
                if (high < nyquist) value += clip[i + 2] / 255.0 * Math.Sin(phaseHigh);
                clipTickFrames++;
            }
        }
        if (motorStrong > 0f || motorWeak > 0f)
        {
            phaseMotorLow += step * MotorLowHz;
            phaseMotorHigh += step * MotorHighHz;
            value += motorStrong * Math.Sin(phaseMotorLow) + motorWeak * Math.Sin(phaseMotorHigh);
        }
        return Math.Clamp(value, -1.0, 1.0);
    }

    static void WrapPhases()
    {
        phaseLow %= 2 * Math.PI; phaseHigh %= 2 * Math.PI;
        phaseMotorLow %= 2 * Math.PI; phaseMotorHigh %= 2 * Math.PI;
    }

    static double Hz(byte b) => 10.0 * Math.Pow(2.0, b / 32.0);
}
