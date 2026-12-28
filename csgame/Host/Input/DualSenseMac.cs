using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace KatamariReroll.Host;

/// The DualSense's coils on a Mac (DualSenseHaptics.IDevices).
///
/// Over USB macOS shows the DualSense as a 4-channel audio device; channels 3
/// and 4 drive the left and right voice coils, channels 1 and 2 are its
/// speaker and headphone jack and get silence from here.
///
/// Over Bluetooth there is no audio device; the coils take HID output report
/// 0x32 instead (layout after egormanga's SAxense, MPL-2.0,
/// https://apps.sdore.me/SAxense): signed 8-bit stereo at 3 kHz, two 64-byte
/// frames per report, sent from a thread here through IOHID. macOS delivers
/// only about 33 reports a second where 47 are needed (measured 2026-12-06),
/// so the pad gets about 70% of the stream; the sender skips ahead instead of
/// falling behind.
///
/// Nothing here makes macOS ask the player for anything: it plays sound to the pad and opens a game controller's
/// HID device, which needs no Input Monitoring (macOS marks keyboards and mice as needing it; MayOpen), and
/// Bluetooth's own frameworks, which would ask, aren't used.
sealed class DualSenseMac : DualSenseHaptics.IDevices
{
    static bool Trace => DualSenseHaptics.Trace;
    const int Channels = 4;
    const int BufferFrames = 480;          // 10 ms at 48 kHz
    const int BufferCount = 3;

    static IntPtr queue, usbHid;
    static double sampleRate = 48000.0;
    static long renderCalls, renderErrors, seenCalls, seenAt;
    static float renderPeak;
    static long lastRenderLog;

    public unsafe bool OpenUsb(string uid, double rate)
    {
        var format = new AudioStreamBasicDescription
        {
            mSampleRate = rate, mFormatID = FourCC("lpcm"), mFormatFlags = 1 | 8, // float, packed
            mBytesPerPacket = 4 * Channels, mFramesPerPacket = 1, mBytesPerFrame = 4 * Channels,
            mChannelsPerFrame = Channels, mBitsPerChannel = 32,
        };
        var status = AudioQueueNewOutput(ref format, &Fill, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var created);
        if (status != 0) { DualSenseHaptics.Warn($"AudioQueueNewOutput {status}"); return false; }
        var uidRef = CFStr(uid);
        status = AudioQueueSetProperty(created, FourCC("aqcd"), ref uidRef, (uint)IntPtr.Size);
        CFRelease(uidRef);
        if (status != 0) { AudioQueueDispose(created, true); DualSenseHaptics.Warn($"set device {status}"); return false; }
        queue = created;
        sampleRate = rate;
        for (var i = 0; i < BufferCount; i++)
        {
            AudioQueueAllocateBuffer(queue, BufferFrames * 4 * Channels, out var buffer);
            Render(queue, buffer);
        }
        if (FindPad("USB", 48, out var hid))
        {
            if (MayOpen(hid) && IOHIDDeviceOpen(hid, 0) == 0) usbHid = hid;
            else CFRelease(hid);
        }
        status = AudioQueueStart(queue, IntPtr.Zero);
        (seenCalls, seenAt) = (Interlocked(ref renderCalls), System.Environment.TickCount64);
        if (status == 0) return true;
        DualSenseHaptics.Warn($"AudioQueueStart {status}");
        CloseUsb();
        return false;
    }

    public bool UsbRuns
    {
        get
        {
            var now = System.Environment.TickCount64;
            if (now - seenAt < 1000) return true;
            var calls = Interlocked(ref renderCalls);
            var runs = calls != seenCalls;
            (seenCalls, seenAt) = (calls, now);
            return runs;
        }
    }
    static long Interlocked(ref long value) => System.Threading.Interlocked.Read(ref value);

    public void CloseUsb()
    {
        if (queue == IntPtr.Zero) return;
        AudioQueueStop(queue, true);
        AudioQueueDispose(queue, true);
        queue = IntPtr.Zero;
        if (usbHid != IntPtr.Zero) { IOHIDDeviceClose(usbHid, 0); CFRelease(usbHid); usbHid = IntPtr.Zero; }
    }

    /// An all-zero output report 0x02 clears the emulation.
    public unsafe void SelectHaptics()
    {
        if (usbHid == IntPtr.Zero) return;
        var report = stackalloc byte[63];
        new Span<byte>(report, 63).Clear();
        report[0] = 0x02;
        var result = IOHIDDeviceSetReport(usbHid, 1 /* output */, 0x02, report, 63);
        if (result != 0) DualSenseHaptics.Warn($"USB haptics select 0x{result:x8}");
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void Fill(IntPtr user, IntPtr aq, IntPtr buffer) => Render(aq, buffer);

    static unsafe void Render(IntPtr aq, IntPtr buffer)
    {
        var header = (AudioQueueBuffer*)buffer;
        var frames = (int)(header->mAudioDataBytesCapacity / (4 * Channels));
        renderPeak = Math.Max(renderPeak, DualSenseHaptics.RenderUsb((float*)header->mAudioData, frames, Channels, sampleRate));
        header->mAudioDataByteSize = (uint)(frames * 4 * Channels);
        var enqueue = AudioQueueEnqueueBuffer(aq, buffer, 0, IntPtr.Zero);
        System.Threading.Interlocked.Increment(ref renderCalls);
        if (enqueue != 0) renderErrors++;
        var nowMs = System.Environment.TickCount64;
        if (Trace && nowMs - lastRenderLog > 2000)
        {
            Console.WriteLine($"[dualsense-haptics] t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} render calls {renderCalls}, enqueue errors {renderErrors}, peak {renderPeak:0.00}, capacity {header->mAudioDataBytesCapacity}");
            lastRenderLog = nowMs; renderPeak = 0;
        }
    }

    // --- Bluetooth: HID output report 0x32 ----------------------------------

    const double BtRate = 3000.0;
    const int BtFrames = 64;                 // stereo frames per report (two 64-byte blocks)
    const int BtReportSize = 142;
    const double BtIdleTailSeconds = 0.5;    // keep streaming silence this long after activity
    static readonly double BtPeriodSeconds = BtFrames / BtRate;  // 21.3 ms

    static IntPtr btDevice;
    static System.Threading.Thread btThread;
    static volatile bool btRunning, btFailed;
    static readonly System.Threading.AutoResetEvent btWake = new(false);
    static byte btSeq, btCounter;
    static readonly uint[] crcTable = BuildCrcTable();

    public bool BluetoothRuns => !btFailed;
    public void Wake() => btWake.Set();

    public unsafe bool OpenBluetooth()
    {
        if (!FindPad("Bluetooth", BtReportSize, out var device)) return false;
        if (!MayOpen(device)) { CFRelease(device); return false; }
        var status = IOHIDDeviceOpen(device, 0);
        if (status != 0) { CFRelease(device); DualSenseHaptics.Warn($"IOHIDDeviceOpen 0x{status:x8}"); return false; }
        btDevice = device;
        // The calibration feature report puts a freshly paired pad in full
        // report mode (as Linux and SDL do); the haptics stream follows it.
        var calibration = stackalloc byte[41];
        calibration[0] = 0x05;
        nint length = 41;
        IOHIDDeviceGetReport(btDevice, 2 /* feature */, 0x05, calibration, ref length);
        StartSender();
        return true;
    }

    static void StartSender()
    {
        btFailed = false;
        btRunning = true;
        var generation = ++btGeneration;
        var device = btDevice;
        btThread = new System.Threading.Thread(() => BluetoothLoop(device, generation)) { IsBackground = true, Name = "DualSense haptics", Priority = System.Threading.ThreadPriority.Highest };
        btThread.Start();
    }

    public void CloseBluetooth()
    {
        if (btDevice == IntPtr.Zero) return;
        btRunning = false;
        btGeneration++;
        btWake.Set();
        // A thread stuck in a report send past the join keeps its device: it sends nothing more
        // (its generation is gone), and releasing the device under it could crash.
        var stuck = btThread != null && !btThread.Join(500);
        btThread = null;
        if (!stuck)
        {
            // Leave the pad in its normal rumble state: plain rumble, motors off.
            SendState(btDevice, 0x03);
            IOHIDDeviceClose(btDevice, 0);
            CFRelease(btDevice);
        }
        btDevice = IntPtr.Zero;
    }

    static volatile int btGeneration;
    /// The device is the thread's own: btDevice may be gone, or another pad's, when a send that hung returns.
    static void BluetoothLoop(IntPtr device, int generation)
    {
        var clock = Stopwatch.StartNew();
        var report = new byte[BtReportSize];
        var streaming = false;
        double deadline = 0, lastActive = -1e9;
        var failures = 0;
        while (btRunning && generation == btGeneration)
        {
            var now = clock.Elapsed.TotalSeconds;
            if (DualSenseHaptics.Active) lastActive = now;
            if (now - lastActive > BtIdleTailSeconds)
            {
                streaming = false;
                btWake.WaitOne(100);
                continue;
            }
            if (!streaming)
            {
                // A report with no valid flags takes the pad out of rumble
                // emulation; until then it ignores report 0x32 (witnessed).
                SendState(device, 0x00);
                streaming = true;
                deadline = clock.Elapsed.TotalSeconds;
            }
            now = clock.Elapsed.TotalSeconds;
            if (now < deadline) System.Threading.Thread.Sleep(TimeSpan.FromSeconds(deadline - now));
            else if (now - deadline > 3 * BtPeriodSeconds)
            {
                // macOS fell behind: skip the missed audio rather than lag.
                DualSenseHaptics.Skip((int)((now - deadline) * BtRate), BtRate);
                deadline = now;
            }
            if (generation != btGeneration) break;
            FillHapticsReport(report);
            if (SendReport(device, report) != 0)
            {
                if (generation != btGeneration) break;
                if (++failures >= 10) { btFailed = true; break; }
            }
            else failures = 0;
            deadline += BtPeriodSeconds;
        }
    }

    static void FillHapticsReport(byte[] r)
    {
        Array.Clear(r);
        r[0] = 0x32;
        r[1] = (byte)(btSeq << 4); btSeq = (byte)((btSeq + 1) & 0x0F);
        // Sub-packet 0x11 (bit 7: sized), 4 bytes: config, buffer lengths, counter.
        r[2] = 0x91; r[3] = 4; r[4] = 0x66; r[5] = 48; r[6] = 48; r[7] = btCounter;
        btCounter += 2;
        // Sub-packet 0x12 with bit 6 (two frames), 2 x 64 bytes of stereo int8.
        r[8] = 0xD2; r[9] = 64;
        DualSenseHaptics.RenderBluetooth(r.AsSpan(10, 2 * BtFrames), BtRate);
        SealCrc(r);
    }

    // Report 0x31 with valid_flag0 only: 0x00 selects audio haptics, 0x03
    // (compatible vibration + haptics select, motors 0) is plain rumble off.
    static void SendState(IntPtr device, byte validFlag0)
    {
        var r = new byte[78];
        r[0] = 0x31;
        r[1] = (byte)(btSeq << 4); btSeq = (byte)((btSeq + 1) & 0x0F);
        r[2] = 0x10;
        r[3] = validFlag0;
        SealCrc(r);
        SendReport(device, r);
    }

    /// (contract only) Takes the reports in the pad's place.
    internal static Func<IntPtr, byte[], int> SendTo;

    static unsafe int SendReport(IntPtr device, byte[] r)
    {
        if (SendTo != null) return SendTo(device, r);
        fixed (byte* p = r) return IOHIDDeviceSetReport(device, 1 /* output */, r[0], p, r.Length);
    }

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var b = 0; b < 8; b++) c = (c >> 1) ^ (0xEDB88320u & (uint)-(int)(c & 1));
            table[i] = c;
        }
        return table;
    }

    // CRC-32 over the Bluetooth HID header byte 0xA2 and the report, stored
    // little endian in its last 4 bytes.
    static void SealCrc(byte[] r)
    {
        var crc = ~0xEADA2D49u; // state after 0xA2
        for (var i = 0; i < r.Length - 4; i++) crc = (crc >> 8) ^ crcTable[(crc ^ r[i]) & 0xFF];
        crc = ~crc;
        r[^4] = (byte)crc; r[^3] = (byte)(crc >> 8); r[^2] = (byte)(crc >> 16); r[^1] = (byte)(crc >> 24);
    }

    // A DualSense (or Edge) HID device on `transport`; returns it retained.
    static unsafe bool FindPad(string transport, int minOutput, out IntPtr device)
    {
        device = IntPtr.Zero;
        // A new one each time: a manager without a run loop only knows the pads that were there when it was made.
        var manager = IOHIDManagerCreate(IntPtr.Zero, 0);
        if (manager == IntPtr.Zero) return false;
        var set = IntPtr.Zero;
        try
        {
            var key = CFStr("VendorID");
            var vendor = 0x054C;
            var value = CFNumberCreate(IntPtr.Zero, 3 /* SInt32 */, ref vendor);
            var dict = CFDictionaryCreate(IntPtr.Zero, new[] { key }, new[] { value }, 1, keyCallbacks, valueCallbacks);
            IOHIDManagerSetDeviceMatching(manager, dict);
            CFRelease(dict); CFRelease(key); CFRelease(value);
            set = IOHIDManagerCopyDevices(manager);
            if (set == IntPtr.Zero) return false;
            var count = (int)CFSetGetCount(set);
            var devices = new IntPtr[count];
            CFSetGetValues(set, devices);
            foreach (var candidate in devices)
            {
                var product = IntProperty(candidate, "ProductID");
                if (product != 0x0CE6 && product != 0x0DF2) continue;
                if (StringProperty(candidate, "Transport") != transport) continue;
                if (IntProperty(candidate, "MaxOutputReportSize") < minOutput) continue;
                device = CFRetain(candidate);
                return true;
            }
            return false;
        }
        finally { if (set != IntPtr.Zero) CFRelease(set); CFRelease(manager); }
    }
    static readonly IntPtr coreFoundation = NativeLibrary.Load(CoreFoundation);
    static readonly IntPtr keyCallbacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks"),
        valueCallbacks = NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks");

    /// Opening the device can't make macOS ask for Input Monitoring: it doesn't need it, or the player has allowed it.
    static bool MayOpen(IntPtr device)
    {
        var key = CFStr("RequiresTCCAuthorization");
        var value = IOHIDDeviceGetProperty(device, key);
        CFRelease(key);
        return value == IntPtr.Zero || !CFEqual(value, Marshal.ReadIntPtr(NativeLibrary.GetExport(coreFoundation, "kCFBooleanTrue")))
            || IOHIDCheckAccess(1 /* listen to input */) == 0;
    }

    static IntPtr CFStr(string s) => CFStringCreateWithCString(IntPtr.Zero, s, 0x08000100);

    static int IntProperty(IntPtr device, string name)
    {
        var key = CFStr(name);
        var value = IOHIDDeviceGetProperty(device, key);
        CFRelease(key);
        return value != IntPtr.Zero && CFNumberGetValue(value, 3, out var n) ? n : 0;
    }

    static string StringProperty(IntPtr device, string name)
    {
        var key = CFStr(name);
        var value = IOHIDDeviceGetProperty(device, key);
        CFRelease(key);
        return CFString(value);
    }

    // A "DualSense" output device with at least 4 channels (USB only).
    public unsafe bool FindUsb(out uint id, out string uid, out double rate)
    {
        id = 0; uid = null; rate = 48000;
        var devices = new Address(FourCC("dev#"), FourCC("glob"));
        if (AudioObjectGetPropertyDataSize(1, ref devices, 0, IntPtr.Zero, out var size) != 0 || size == 0) return false;
        var ids = new uint[size / 4];
        fixed (uint* p = ids)
            if (AudioObjectGetPropertyData(1, ref devices, 0, IntPtr.Zero, ref size, (IntPtr)p) != 0) return false;
        foreach (var candidate in ids)
        {
            var nameAddress = new Address(FourCC("lnam"), FourCC("glob"));
            IntPtr name = IntPtr.Zero;
            uint nameSize = (uint)IntPtr.Size;
            if (AudioObjectGetPropertyData(candidate, ref nameAddress, 0, IntPtr.Zero, ref nameSize, (IntPtr)(&name)) != 0) continue;
            var label = CFString(name);
            CFRelease(name);
            if (label == null || !label.Contains("DualSense", StringComparison.OrdinalIgnoreCase)) continue;
            if (OutputChannels(candidate) < Channels) continue;
            var uidAddress = new Address(FourCC("uid "), FourCC("glob"));
            IntPtr uidValue = IntPtr.Zero;
            uint uidSize = (uint)IntPtr.Size;
            if (AudioObjectGetPropertyData(candidate, ref uidAddress, 0, IntPtr.Zero, ref uidSize, (IntPtr)(&uidValue)) != 0) continue;
            var rateAddress = new Address(FourCC("nsrt"), FourCC("glob"));
            double nominal = 48000;
            uint rateSize = 8;
            AudioObjectGetPropertyData(candidate, ref rateAddress, 0, IntPtr.Zero, ref rateSize, (IntPtr)(&nominal));
            id = candidate; uid = CFString(uidValue); CFRelease(uidValue); rate = nominal > 0 ? nominal : 48000;
            return true;
        }
        return false;
    }

    static unsafe int OutputChannels(uint device)
    {
        var address = new Address(FourCC("slay"), FourCC("outp"));
        if (AudioObjectGetPropertyDataSize(device, ref address, 0, IntPtr.Zero, out var size) != 0 || size < 8) return 0;
        var list = Marshal.AllocHGlobal((int)size);
        try
        {
            if (AudioObjectGetPropertyData(device, ref address, 0, IntPtr.Zero, ref size, list) != 0) return 0;
            var count = Marshal.ReadInt32(list);
            var channels = 0;
            for (var i = 0; i < count; i++) channels += Marshal.ReadInt32(list, 8 + i * 16); // AudioBuffer.mNumberChannels
            return channels;
        }
        finally { Marshal.FreeHGlobal(list); }
    }

    public unsafe float Volume(uint device)
    {
        var address = new Address(FourCC("volm"), FourCC("outp"));
        float volume = -1f;
        uint size = 4;
        return AudioObjectGetPropertyData(device, ref address, 0, IntPtr.Zero, ref size, (IntPtr)(&volume)) == 0 ? volume : -1f;
    }

    public unsafe bool SetVolume(uint device, float volume)
    {
        var address = new Address(FourCC("volm"), FourCC("outp"));
        return AudioObjectSetPropertyData(device, ref address, 0, IntPtr.Zero, 4, (IntPtr)(&volume)) == 0;
    }

    public unsafe bool IsMacOutput(uint device)
    {
        foreach (var selector in new[] { "dOut", "sOut" })
        {
            var address = new Address(FourCC(selector), FourCC("glob"));
            uint output = 0, size = 4;
            if (AudioObjectGetPropertyData(1, ref address, 0, IntPtr.Zero, ref size, (IntPtr)(&output)) == 0 && output == device) return true;
        }
        return false;
    }

    static string CFString(IntPtr value)
    {
        if (value == IntPtr.Zero) return null;
        var buffer = new byte[512];
        return CFStringGetCString(value, buffer, buffer.Length, 0x08000100) ? Encoding.UTF8.GetString(buffer).TrimEnd('\0') : null;
    }

    static uint FourCC(string code) => (uint)(code[0] << 24 | code[1] << 16 | code[2] << 8 | code[3]);

    [StructLayout(LayoutKind.Sequential)]
    struct Address
    {
        public uint mSelector, mScope, mElement;
        public Address(uint selector, uint scope) { mSelector = selector; mScope = scope; mElement = 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioStreamBasicDescription
    {
        public double mSampleRate;
        public uint mFormatID, mFormatFlags, mBytesPerPacket, mFramesPerPacket, mBytesPerFrame, mChannelsPerFrame, mBitsPerChannel, mReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct AudioQueueBuffer
    {
        public uint mAudioDataBytesCapacity;
        public void* mAudioData;
        public uint mAudioDataByteSize;
    }

    const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(AudioToolbox)]
    static extern unsafe int AudioQueueNewOutput(ref AudioStreamBasicDescription format,
        delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> callback, IntPtr userData,
        IntPtr runLoop, IntPtr runLoopMode, uint flags, out IntPtr queue);
    [DllImport(AudioToolbox)] static extern int AudioQueueSetProperty(IntPtr queue, uint id, ref IntPtr data, uint size);
    [DllImport(AudioToolbox)] static extern int AudioQueueAllocateBuffer(IntPtr queue, uint size, out IntPtr buffer);
    [DllImport(AudioToolbox)] static extern int AudioQueueEnqueueBuffer(IntPtr queue, IntPtr buffer, uint descriptions, IntPtr packets);
    [DllImport(AudioToolbox)] static extern int AudioQueueStart(IntPtr queue, IntPtr startTime);
    [DllImport(AudioToolbox)] static extern int AudioQueueStop(IntPtr queue, [MarshalAs(UnmanagedType.U1)] bool immediate);
    [DllImport(AudioToolbox)] static extern int AudioQueueDispose(IntPtr queue, [MarshalAs(UnmanagedType.U1)] bool immediate);
    [DllImport(CoreAudio)] static extern int AudioObjectGetPropertyDataSize(uint obj, ref Address address, uint qualifierSize, IntPtr qualifier, out uint size);
    [DllImport(CoreAudio)] static extern int AudioObjectGetPropertyData(uint obj, ref Address address, uint qualifierSize, IntPtr qualifier, ref uint size, IntPtr data);
    [DllImport(CoreAudio)] static extern int AudioObjectSetPropertyData(uint obj, ref Address address, uint qualifierSize, IntPtr qualifier, uint size, IntPtr data);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);
    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool CFEqual(IntPtr a, IntPtr b);
    [DllImport(CoreFoundation)] static extern IntPtr CFRetain(IntPtr value);
    [DllImport(CoreFoundation)] static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CoreFoundation)] static extern IntPtr CFNumberCreate(IntPtr allocator, int type, ref int value);
    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool CFNumberGetValue(IntPtr number, int type, out int value);
    [DllImport(CoreFoundation)] static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count, IntPtr keyCallbacks, IntPtr valueCallbacks);
    [DllImport(CoreFoundation)] static extern nint CFSetGetCount(IntPtr set);
    [DllImport(CoreFoundation)] static extern void CFSetGetValues(IntPtr set, IntPtr[] values);
    const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    [DllImport(IOKit)] static extern IntPtr IOHIDManagerCreate(IntPtr allocator, uint options);
    [DllImport(IOKit)] static extern void IOHIDManagerSetDeviceMatching(IntPtr manager, IntPtr matching);
    [DllImport(IOKit)] static extern IntPtr IOHIDManagerCopyDevices(IntPtr manager);
    [DllImport(IOKit)] static extern IntPtr IOHIDDeviceGetProperty(IntPtr device, IntPtr key);
    [DllImport(IOKit)] static extern int IOHIDCheckAccess(int request);
    [DllImport(IOKit)] static extern int IOHIDDeviceOpen(IntPtr device, uint options);
    [DllImport(IOKit)] static extern int IOHIDDeviceClose(IntPtr device, uint options);
    [DllImport(IOKit)] static extern unsafe int IOHIDDeviceSetReport(IntPtr device, int type, nint reportId, byte* report, nint length);
    [DllImport(IOKit)] static extern unsafe int IOHIDDeviceGetReport(IntPtr device, int type, nint reportId, byte* report, ref nint length);
    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool CFStringGetCString(IntPtr value, byte[] buffer, nint size, uint encoding);
}
