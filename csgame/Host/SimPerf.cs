using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DefineEnum;
using Godot;
using N = SimulationNativeMethods;

namespace KatamariReroll.Host;

/// Opt-in `--sim-perf FILE` (measuring only): what Cleanroll costs in real play.
/// Without the flag nothing here runs: no node, no wrapped callback, no check that was not there before.
/// With it, each simulation callback is registered again behind a counting wrapper, and every Tick is, in random
/// order, one of three kinds: plain (counted only: the honest Tick time), rays (also times the rays and events) or
/// all (also times the four small hit getters). Plain against the others gives the timers' cost in place.
/// Everything is written into arrays made before play; the file is written after it.
///   --sim-perf-frames N   frames to measure (default 1800)
///   --sim-perf-collect N  first teleport onto props that fit until N are on the ball (debug-assisted)
///   --sim-perf-at X,Y,Z   then go to this place (default: back to where the ball stood)
///   --sim-perf-drop N     while measuring, knock up to 20 props off every N frames through the sim's own loss path
///   --sim-perf-burst S    after the file is written, call Tick back to back for S seconds, so a sampling profiler
///                         (`sample PID`) can see which part of the library the time goes to
/// Needs --start-mission; roll with --auto-roll. Not together with --record-spikes or --profile-frames.
public partial class SimPerf : Node
{
    internal static SimPerf Active { get; private set; }

    static readonly string[] Kinds = {
        "rayStage", "rayProps", "rayStageObjectsOff", "rayStageObjects", "rayWater",
        "hitCount", "hitPoint", "hitNormal", "hitAttribute",
        "generate", "motionEnd", "message", "sound", "visualFx", "vibration", "animation", "collected", "setCamera", "vsVolume", "debugLine", "debugSphere" };
    const int Getters = 5, Events = 9, K = 21, MaxTicks = 20000, MaxFrames = 40000;
    const byte Plain = 0, Rays = 1, All = 2;

    // One Tick in progress. Main thread only.
    static readonly int[] counts = new int[K];
    static readonly long[] times = new long[K];
    static long longestRay; static int rays, longestRayAt;
    static byte mode; static bool registering;

    // Finished Ticks and frames.
    readonly byte[] tickMode = new byte[MaxTicks], tickFlags = new byte[MaxTicks];
    readonly int[] tickFrame = new int[MaxTicks], tickNs = new int[MaxTicks], tickOffCpuNs = new int[MaxTicks], getsNs = new int[MaxTicks], tickGcNs = new int[MaxTicks];
    readonly int[] longestNs = new int[MaxTicks], longestAt = new int[MaxTicks], attached = new int[MaxTicks], moving = new int[MaxTicks], shown = new int[MaxTicks];
    readonly int[] kindCount = new int[MaxTicks * K], kindNs = new int[MaxTicks * K];
    readonly int[] frameNs = new int[MaxFrames], frameMainCpuNs = new int[MaxFrames], frameOwnNs = new int[MaxFrames];
    int ticks, frames, warmTicks;
    readonly List<object> machine = new(1024), notes = new(1024);
    long ownAllocated;

    readonly string path; readonly int wantFrames, wantAttached, dropEvery, burst; readonly float[] at;
    uint random = 2463534242;
    int phase, clock, tries, drops; long own, frameStart, markWall; ulong frameCpu, markCpu; TimeSpan markPause;
    UnityEngine.Vector3 home;
    readonly HashSet<AttachableProp> tried = new();
    object calibration; Rewired.TouchGamepad second;
    float[] matrices; byte[] props; readonly float[] before = new float[4000 * 3]; int lastProps;

    SimPerf(string path, int frames, int attached, int drop, int burst, float[] at)
    { this.burst = burst; this.path = path; wantFrames = frames; wantAttached = attached; dropEvery = drop; this.at = at; ProcessPriority = int.MinValue; }
    public SimPerf() { }

    internal static SimPerf FromArgs(string[] args)
    {
        string Value(string name) { int i = Array.IndexOf(args, name); return i < 0 ? null : i + 1 < args.Length ? args[i + 1] : throw new ArgumentException(name + " needs a value"); }
        int Number(string name, int fallback) => Value(name) is { } text ? int.Parse(text) : fallback;
        if (Value("--sim-perf") is not { } file) return null;
        if (Array.IndexOf(args, "--record-spikes") >= 0 || Array.IndexOf(args, "--profile-frames") >= 0) throw new ArgumentException("--sim-perf measures alone: leave out --record-spikes and --profile-frames");
        if (Array.IndexOf(args, "--start-mission") < 0) throw new ArgumentException("--sim-perf needs --start-mission");
        return new SimPerf(Path.GetFullPath(file), Math.Min(Number("--sim-perf-frames", 1800), MaxFrames), Number("--sim-perf-collect", 0), Number("--sim-perf-drop", 0), Number("--sim-perf-burst", 0),
            Value("--sim-perf-at")?.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
    }

    static int Ns(long ticks) => (int)Math.Min(int.MaxValue, ticks * (1e9 / Stopwatch.Frequency));

    // ---- the callbacks, behind counters ----
    static T Original<T>(string name) where T : Delegate => typeof(N).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).CreateDelegate<T>();
    static readonly N.myCallbackDoHitDelegate hit0 = Original<N.myCallbackDoHitDelegate>("CallbackDoHit"), hit1 = Hit;
    static readonly N.myCallbackGetHitCountDelegate count0 = Original<N.myCallbackGetHitCountDelegate>("CallbackGetHitCount"), count1 = HitCount;
    static readonly N.myCallbackGetImpactPointDelegate point0 = Original<N.myCallbackGetImpactPointDelegate>("CallbackGetImpactPoint"), point1 = Point;
    static readonly N.myCallbackGetImpactNormalDelegate normal0 = Original<N.myCallbackGetImpactNormalDelegate>("CallbackGetImpactNormal"), normal1 = Normal;
    static readonly N.myCallbackGetHitAttributeDelegate attribute0 = Original<N.myCallbackGetHitAttributeDelegate>("CallbackGetHitAttribute"), attribute1 = Attribute;
    static readonly N.myCallbackMonoGenerateDelegate generate0 = Original<N.myCallbackMonoGenerateDelegate>("CallbackMonoGenerate"), generate1 = Generate;
    static readonly N.myCallbackMotionEndDelegate motion0 = Original<N.myCallbackMotionEndDelegate>("CallbackMotionEnd"), motion1 = MotionEnd;
    static readonly N.myCallbackMessageRequestDelegate message0 = Original<N.myCallbackMessageRequestDelegate>("CallbackMessageRequest"), message1 = Message;
    static readonly N.myCallbackGetCallbackPlaySoundFX sound0 = Original<N.myCallbackGetCallbackPlaySoundFX>("CallbackPlaySoundFX"), sound1 = Sound;
    static readonly N.myCallbackGetCallbackPlayVisualFX visual0 = Original<N.myCallbackGetCallbackPlayVisualFX>("CallbackPlayVisualFX"), visual1 = Visual;
    static readonly N.myCallbackGetCallbackVibration vibration0 = Original<N.myCallbackGetCallbackVibration>("CallbackVibration"), vibration1 = Vibration;
    static readonly N.myCallbackGetCallbackPlayAnimation animation0 = Original<N.myCallbackGetCallbackPlayAnimation>("CallbackPlayAnimation"), animation1 = Animation;
    static readonly N.myCallbackGetCallbackLogPropCollected collected0 = Original<N.myCallbackGetCallbackLogPropCollected>("CallbackLogPropCollected"), collected1 = Collected;
    static readonly N.myCallbackGetCallbackSetCamera camera0 = Original<N.myCallbackGetCallbackSetCamera>("CallbackSetCamera"), camera1 = SetCamera;
    static readonly N.myCallbackVsVolumeDiff volume0 = Original<N.myCallbackVsVolumeDiff>("CallbackVsVolumeDiff"), volume1 = Volume;
    static readonly N.myCallbackDrawDebugLineDelegate line0 = Original<N.myCallbackDrawDebugLineDelegate>("CallbackDrawDebugLine"), line1 = Line;
    static readonly N.myCallbackDrawDebugSphereDelegate sphere0 = Original<N.myCallbackDrawDebugSphereDelegate>("CallbackDrawDebugSphere"), sphere1 = Sphere;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long Begin(int kind) { counts[kind]++; return mode >= (kind is >= Getters and < Events ? All : Rays) ? Stopwatch.GetTimestamp() : 0; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void End(int kind, long start) { if (start != 0) times[kind] += Stopwatch.GetTimestamp() - start; }

    static int Hit(float ax, float ay, float az, float bx, float by, float bz, int objects, int draw, int callType)
    {
        if (registering) return 0;
        int kind = callType == 0 ? objects == 1 ? 1 : 0 : callType == 1 ? objects == 1 ? 3 : 2 : 4;
        rays++;
        long start = Begin(kind);
        FrameSpikeRecorder.SimTiming = false; // the recorder's own ray timer stays out
        int result = hit0(ax, ay, az, bx, by, bz, objects, draw, callType);
        FrameSpikeRecorder.SimTiming = true;
        if (start != 0)
        {
            long took = Stopwatch.GetTimestamp() - start;
            times[kind] += took;
            if (took > longestRay) { longestRay = took; longestRayAt = rays; }
        }
        return result;
    }
    static int HitCount() { if (registering) return 0; long t = Begin(5); int n = count0(); End(5, t); return n; }
    static void Point(int i, ref float x, ref float y, ref float z) { if (registering) return; long t = Begin(6); point0(i, ref x, ref y, ref z); End(6, t); }
    static void Normal(int i, ref float x, ref float y, ref float z) { if (registering) return; long t = Begin(7); normal0(i, ref x, ref y, ref z); End(7, t); }
    static void Attribute(int i, ref int value) { if (registering) return; long t = Begin(8); attribute0(i, ref value); End(8, t); }
    static void Generate(int index, int name) { if (registering) return; long t = Begin(9); FrameSpikeRecorder.SimTiming = false; generate0(index, name); FrameSpikeRecorder.SimTiming = true; End(9, t); }
    static int MotionEnd(int player) { if (registering) return 0; long t = Begin(10); int n = motion0(player); End(10, t); return n; }
    static void Message(int no) { if (registering) return; long t = Begin(11); message0(no); End(11, t); }
    static void Sound(int id, float volume, int pan) { if (registering) return; long t = Begin(12); sound0(id, volume, pan); End(12, t); }
    static void Visual(int id, float a, float b, float c, float d, float e, float f, float scale, int attach, int player) { if (registering) return; long t = Begin(13); visual0(id, a, b, c, d, e, f, scale, attach, player); End(13, t); }
    static void Vibration(int player, float ratio, float time, int no) { if (registering) return; long t = Begin(14); vibration0(player, ratio, time, no); End(14, t); }
    static void Animation(int player, int id, float speed, int repeat) { if (registering) return; long t = Begin(15); animation0(player, id, speed, repeat); End(15, t); }
    static void Collected(int index) { if (registering) return; long t = Begin(16); collected0(index); End(16, t); }
    static void SetCamera(float a, float b, float c, float d, float e, float f, float g, float h, float i, float j, float k, float l) { if (registering) return; long t = Begin(17); camera0(a, b, c, d, e, f, g, h, i, j, k, l); End(17, t); }
    static void Volume(int a, int b, int c, float ratio, float time, int recover) { if (registering) return; long t = Begin(18); volume0(a, b, c, ratio, time, recover); End(18, t); }
    static void Line(float a, float b, float c, float d, float e, float f, int type) { if (registering) return; long t = Begin(19); line0(a, b, c, d, e, f, type); End(19, t); }
    static void Sphere(float a, float b, float c, float radius) { if (registering) return; long t = Begin(20); sphere0(a, b, c, radius); End(20, t); }

    /// Puts the wrappers in the place of REROLL's callbacks: each goes to the one function that takes its kind.
    /// The library may call a new one back at once, with the zeros that it gets here: a wrapper ignores that (`registering`).
    static void Register()
    {
        var wrappers = new Delegate[] { hit1, count1, point1, normal1, attribute1, generate1, motion1, message1, sound1, visual1, vibration1, animation1, collected1, camera1, volume1, line1, sphere1 };
        var takers = typeof(N).GetMethods(BindingFlags.Static | BindingFlags.Public).Where(m => m.Name.StartsWith("TakesCallback")).ToDictionary(m => m.GetParameters()[0].ParameterType);
        registering = true;
        foreach (var wrapper in wrappers)
        {
            var taker = takers[wrapper.GetType()];
            var arguments = taker.GetParameters().Select(p => p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType)
                .Select(type => type.IsValueType ? Activator.CreateInstance(type) : wrapper).ToArray();
            taker.Invoke(null, arguments);
        }
        registering = false;
    }

    // ---- per Tick: called by FrameSpikeRecorder's two existing hooks, which only run while SimTiming is set ----
    internal void Tick(long start, long end)
    {
        ulong cpu = ThreadCpuClock.Nanoseconds(); long wall = Stopwatch.GetTimestamp(), allocated = GC.GetAllocatedBytesForCurrentThread();
        var pause = GC.GetTotalPauseDuration();
        warmTicks++;
        if (phase == 4 && ticks < MaxTicks)
        {
            int t = ticks;
            tickMode[t] = mode; tickFrame[t] = frames; tickNs[t] = Ns(end - start);
            tickOffCpuNs[t] = Math.Max(0, Ns(wall - markWall) - (int)Math.Min(int.MaxValue, cpu - markCpu));
            tickGcNs[t] = (int)Math.Min(int.MaxValue, (pause - markPause).TotalNanoseconds);
            longestNs[t] = Ns(longestRay); longestAt[t] = longestRayAt;
            for (int k = 0; k < K; k++) { kindCount[t * K + k] = counts[k]; kindNs[t * K + k] = Ns(times[k]); }
        }
        Clear();
        random ^= random << 13; random ^= random >> 17; random ^= random << 5;
        mode = (random >> 8 & 3) switch { 0 => Rays, 1 => All, _ => Plain };
        ownAllocated += GC.GetAllocatedBytesForCurrentThread() - allocated;
        own += Stopwatch.GetTimestamp() - end;
    }

    static void Clear() { Array.Clear(counts); Array.Clear(times); longestRay = 0; rays = longestRayAt = 0; }

    /// After GetKatamariCatchCountB, GetPropMatrices and GetPropAttached with their copies.
    internal void Gets(long start, long end)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        if (phase == 4 && ticks < MaxTicks)
        {
            int t = ticks++;
            getsNs[t] = Ns(end - start);
            var global = SingletonMonoBehaviour<GlobalWork>.Instance;
            int on = 0, move = 0, seen = 0, count = Math.Min(global.listProp.Length, 4000);
            for (int i = 0; i < count; i++)
            {
                int status = props[i * 3], m = i * 16 + 12;
                float x = matrices[m], y = matrices[m + 1], z = matrices[m + 2];
                if ((status & 1) != 0) on++;
                else if (x != before[i * 3] || y != before[i * 3 + 1] || z != before[i * 3 + 2]) move++;
                if ((status & 0x10) != 0) seen++;
                before[i * 3] = x; before[i * 3 + 1] = y; before[i * 3 + 2] = z;
            }
            attached[t] = on; moving[t] = move; shown[t] = seen; lastProps = count;
            tickFlags[t] = (byte)((global.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY ? 1 : 0) | (global.u8SwMapChange != 0 ? 2 : 0) | (global.u8SwFreeze != 0 ? 4 : 0) | (global.u8Pause != 0 ? 8 : 0));
        }
        markPause = GC.GetTotalPauseDuration();
        markCpu = ThreadCpuClock.Nanoseconds(); markWall = Stopwatch.GetTimestamp();
        ownAllocated += GC.GetAllocatedBytesForCurrentThread() - allocated;
        own += markWall - end;
    }

    public override void _EnterTree() => Active = this;
    public override void _ExitTree() { FrameSpikeRecorder.SimTiming = false; Active = null; }

    // ---- per frame, before every other node: the plan, and the frame's CPU time ----
    public override void _Process(double delta)
    {
        long now = Stopwatch.GetTimestamp(); ulong cpu = ThreadCpuClock.Nanoseconds();
        if (phase == 4)
        {
            if (clock > 0) { frameNs[frames] = Ns(now - frameStart); frameMainCpuNs[frames] = (int)(cpu - frameCpu); frameOwnNs[frames] = Ns(own); frames++; }
            if (clock % 60 == 0) Machine();
        }
        frameStart = now; frameCpu = cpu; own = 0;
        var global = SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;
        if (global != null && global.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS) SecondPad(global);
        if (global != null) Plan(global);
        clock++;
        own += Stopwatch.GetTimestamp() - now;
        markPause = GC.GetTotalPauseDuration(); markCpu = ThreadCpuClock.Nanoseconds(); markWall = Stopwatch.GetTimestamp();
    }

    void Next(int to) { phase = to; clock = -1; }

    void Plan(GlobalWork global)
    {
        bool playing = global.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY && global.listProp != null;
        switch (phase)
        {
            case 0: // the mission is ready; let the size jump settle
                if (!DebugMission.Ready || !playing) { clock = 0; return; }
                if (clock < 180) return;
                if (global.s32RemainTime > 0) global.s32RemainTime = Math.Max(global.s32RemainTime, 54000);
                home = global.katamariPosition;
                Next(1); return;
            case 1: // collect
                int on = global.listProp.Count(p => p != null && p.IsAttachedToKatamari);
                if (on < wantAttached && clock < 60 * 90 && playing)
                {
                    if (clock % 6 != 0 || global.u8SwMapChange != 0 || global.u8SwFreeze != 0) return;
                    int size = global.katamariDiameterInt[0];
                    var target = global.listProp.FirstOrDefault(p => p != null && !p.IsAttachedToKatamari && p.gameObject.activeInHierarchy && !tried.Contains(p) && p.s32KataCatchDiameter > 0 && p.s32KataCatchDiameter < size);
                    if (target != null)
                    {
                        tried.Add(target); tries++;
                        var to = target.transform.position;
                        DebugSnapshot.Teleport(to.x, to.y + size * .0002f, to.z, out _);
                        return;
                    }
                    if (tried.Count == 0 || clock > 60 * 60) { } else { tried.Clear(); return; }
                }
                Note(global, $"collected attached={on} of {wantAttached} after {tries} teleports");
                var place = at != null ? new UnityEngine.Vector3(at[0], at[1], at[2]) : home;
                if (wantAttached > 0 || at != null) { bool moved = DebugSnapshot.Teleport(place.x, place.y + (at == null ? global.katamariDiameter[0] * .005f : 0), place.z, out var reason); Note(global, moved ? $"placed at {place}" : reason); }
                Next(2); return;
            case 2: // wrap the callbacks and warm everything up
                if (clock == 0)
                {
                    var simulation = typeof(N).GetField("mSimulation", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                    matrices = (float[])typeof(PS2KatamariSimulation).GetField("destination", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(simulation);
                    props = (byte[])typeof(PS2KatamariSimulation).GetField("mPropStatus", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(simulation);
                    Calibrate(); // the first round only compiles
                    Register(); Clear(); ownAllocated = 0;
                    FrameSpikeRecorder.SimTiming = true;
                }
                if (clock < 600) return;
                calibration = Calibrate(); Clear();
                Next(3); return;
            case 3:
                if (clock < 60) return;
                Note(global, "measuring"); GD.Print("[sim-perf] measuring"); ownAllocated = 0;
                Next(4); return;
            case 4:
                if (dropEvery > 0 && clock % dropEvery == dropEvery / 2)
                {
                    int off = 0; for (int i = 0; i < 4; i++) off += DebugSnapshot.DetachProps();
                    drops++; Note(global, $"drop off={off}");
                }
                if (frames < wantFrames && playing) return;
                Note(global, "end"); Machine();
                FrameSpikeRecorder.SimTiming = false;
                Write(global); Next(5);
                if (burst > 0) Burst();
                GetTree().Quit(); return;
        }
    }

    void Burst()
    {
        mode = Plain; Clear();
        GD.Print($"[sim-perf] burst pid={System.Environment.ProcessId}");
        long start = Stopwatch.GetTimestamp(), end = start + burst * Stopwatch.Frequency, now = start; int n = 0;
        for (; now < end; now = Stopwatch.GetTimestamp(), n++) N.Tick(0.03333333f);
        GD.Print($"[sim-perf] burst done: {n} Ticks, {(now - start) * 1e6 / Stopwatch.Frequency / n:0.0} us each, {counts.Take(5).Sum() / (double)n:0.0} rays each");
    }

    void Note(GlobalWork g, string text) => notes.Add(new { tick = ticks, frame = frames, text, state = g.u8State.ToString(), mission = g.playMission.ToString(), area = g.playArea, diameterMm = g.katamariDiameterInt.ToArray(), position = g.katamariPosition.ToString("F2") });

    void Machine()
    {
        if (!FrameSpikeRecorder.CpuCounters.Read(out double process, out _, out long major, out _, out long involuntary, out ulong busy, out ulong all)) return;
        machine.Add(new { frame = frames, wall = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency, process, busy, all, involuntary, major, gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2) });
    }

    /// VS: player 2's pad pushes the same way as the --auto-roll pad, with its turns the other way round.
    void SecondPad(GlobalWork global)
    {
        if (second == null) { second = new(); Rewired.ReInput.ConnectTestJoystick(second, "Sim Perf Pad 2"); }
        second.EndFrame();
        float turn = (float)(Time.GetTicksMsec() / 1000.0 % 8);
        second.SetButton(JoyButton.A, Time.GetTicksMsec() % 1500 < 100);
        second.SetAxis(JoyAxis.LeftY, turn < 5.5f ? -1 : turn < 7 ? 1 : 0); second.SetAxis(JoyAxis.RightY, turn < 7 ? -1 : 0);
    }

    // ---- what the measuring itself costs, and one crossing of the language boundary ----
    const int Loops = 20000;
    static unsafe object Calibrate()
    {
        var pair = new double[9]; var inside = new double[9]; var native = new double[9]; var pinvoke = new double[9]; var plain = new double[9]; var wrapped = new double[9];
        double each = 1e9 / Stopwatch.Frequency / Loops;
        byte keep = mode; mode = Plain;
        var abs = (delegate* unmanaged<int, int>)NativeLibrary.GetExport(NativeLibrary.Load(OperatingSystem.IsMacOS() ? "libSystem.B.dylib" : "libc.so.6"), "abs");
        var original = (delegate* unmanaged<int>)Marshal.GetFunctionPointerForDelegate(count0);
        var counted = (delegate* unmanaged<int>)Marshal.GetFunctionPointerForDelegate(count1);
        int sum = 0;
        for (int r = 0; r < 9; r++)
        {
            long total = 0, start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Loops; i++) { long t = Stopwatch.GetTimestamp(); total += Stopwatch.GetTimestamp() - t; }
            pair[r] = (Stopwatch.GetTimestamp() - start) * each; inside[r] = total * each;
            start = Stopwatch.GetTimestamp(); for (int i = 0; i < Loops; i++) sum += abs(i); native[r] = (Stopwatch.GetTimestamp() - start) * each;
            start = Stopwatch.GetTimestamp(); for (int i = 0; i < Loops; i++) sum += (int)N.GetKatamariRadius(0); pinvoke[r] = (Stopwatch.GetTimestamp() - start) * each;
            start = Stopwatch.GetTimestamp(); for (int i = 0; i < Loops; i++) sum += original(); plain[r] = (Stopwatch.GetTimestamp() - start) * each;
            start = Stopwatch.GetTimestamp(); for (int i = 0; i < Loops; i++) sum += counted(); wrapped[r] = (Stopwatch.GetTimestamp() - start) * each;
        }
        mode = keep;
        double Median(double[] v) { Array.Sort(v); return Math.Round(v[4], 2); }
        return new { timerPairNs = Median(pair), timerInsideNs = Median(inside), nativeCallNs = Median(native), getKatamariRadiusNs = Median(pinvoke), callbackRoundTripNs = Median(plain), countedRoundTripNs = Median(wrapped), sum };
    }

    void Write(GlobalWork global)
    {
        static bool Optimized(Assembly a) => a.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
        int[] Cut(int[] v, int n) => v.AsSpan(0, n).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var file = File.Create(path);
        using var stream = new ZstdSharp.CompressionStream(file);
        JsonSerializer.Serialize(stream, new
        {
            version = 1, args = LaunchArgs.Get(), kinds = Kinds, props = lastProps, drops, ownAllocated, warmTicks, calibration, notes, machine, cores = System.Environment.ProcessorCount,
            build = new
            {
                godotDebug = OS.IsDebugBuild(), editor = OS.HasFeature("editor"), headless = DisplayServer.GetName() == "headless", runtime = System.Environment.Version.ToString(),
                hostOptimized = Optimized(typeof(SimPerf).Assembly), gameOptimized = Optimized(typeof(GlobalWork).Assembly), host = typeof(SimPerf).Assembly.ManifestModule.ModuleVersionId,
                simulation = SimulationLibrary.ResolvedPath, simulationSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(SimulationLibrary.ResolvedPath))).ToLowerInvariant(),
                rayCore = NativeCore.Diagnostics.LoadedPath, window = DisplayServer.WindowGetSize().ToString(), refresh = DisplayServer.ScreenGetRefreshRate(), vsync = DisplayServer.WindowGetVsyncMode().ToString(),
            },
            tickMode = tickMode.AsSpan(0, ticks).ToArray().Select(v => (int)v), tickFlags = tickFlags.AsSpan(0, ticks).ToArray().Select(v => (int)v), tickFrame = Cut(tickFrame, ticks), tickNs = Cut(tickNs, ticks), tickOffCpuNs = Cut(tickOffCpuNs, ticks),
            tickGcNs = Cut(tickGcNs, ticks), getsNs = Cut(getsNs, ticks), longestNs = Cut(longestNs, ticks), longestAt = Cut(longestAt, ticks), attached = Cut(attached, ticks), moving = Cut(moving, ticks), shown = Cut(shown, ticks),
            kindCount = Cut(kindCount, ticks * K), kindNs = Cut(kindNs, ticks * K), frameNs = Cut(frameNs, frames), frameMainCpuNs = Cut(frameMainCpuNs, frames), frameOwnNs = Cut(frameOwnNs, frames),
        });
        GD.Print($"[sim-perf] {ticks} Ticks in {frames} frames, state {global.u8State} -> {path}");
    }
}
