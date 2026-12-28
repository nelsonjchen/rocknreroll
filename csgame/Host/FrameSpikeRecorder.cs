using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Godot;
using UnityEngine.SceneManagement;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host;

/// --record-spikes PATH [--spike-ms N]. Only completed first-callback intervals
/// have a wall time. Serialize after the run so JSON and zstd don't create hitches.
internal sealed class FrameSpikeRecorder
{
    /// The runtime's JIT events: names of methods compiled since the last frame
    /// boundary, so a slow frame names its cold code. Spike recording only.
    /// Also the runtime's execution-engine suspensions (every GC, and the
    /// non-GC ones such as tiered compilation's call-counting cleanup) and its
    /// background tier-1 compilation, so a slow frame shows a stop of all
    /// managed threads that no collection count would reveal.
    sealed class JitNames : System.Diagnostics.Tracing.EventListener
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Names = new();
        readonly object gate = new();
        DateTime suspendBegin; int suspendReason = -1;
        // Per-reason suspension time (ms) and count since the last frame boundary.
        internal readonly double[] SuspendMs = new double[8];
        internal readonly int[] Suspends = new int[8];
        internal int BackgroundJitBatches, BackgroundJitMethods;
        // Each collection started since the last frame boundary as "gen/reason/type" (GCStart_V2:
        // reason 0 small alloc, 1 induced, 4 large alloc, 5/6 out of space; type 0 blocking,
        // 1 background, 2 foreground), so a long suspension shows why the GC blocked.
        string collections = "";
        internal double BackgroundJitMs;
        DateTime backgroundBegin;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                // JIT (0x10), GC (0x1) and TieredCompilation (0x1000000000).
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)0x1000000011);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            switch (e.EventName)
            {
                case "MethodJittingStarted_V1":
                    if (e.Payload == null || e.PayloadNames == null) return;
                    int ns = e.PayloadNames.IndexOf("MethodNamespace"), name = e.PayloadNames.IndexOf("MethodName");
                    if (ns >= 0 && name >= 0) Names.Enqueue($"{e.Payload[ns]}.{e.Payload[name]}");
                    return;
                case "GCSuspendEEBegin_V1":
                    lock (gate)
                    {
                        suspendBegin = e.TimeStamp;
                        int index = e.PayloadNames?.IndexOf("Reason") ?? -1;
                        suspendReason = index >= 0 ? Convert.ToInt32(e.Payload[index]) : 0;
                    }
                    return;
                case "GCRestartEEEnd_V1":
                    lock (gate)
                    {
                        if (suspendReason < 0) return;
                        int reason = Math.Clamp(suspendReason, 0, 7);
                        SuspendMs[reason] += (e.TimeStamp - suspendBegin).TotalMilliseconds;
                        Suspends[reason]++;
                        suspendReason = -1;
                    }
                    return;
                case "GCStart_V2":
                    lock (gate)
                    {
                        object Field(string field) { int i = e.PayloadNames?.IndexOf(field) ?? -1; return i >= 0 ? e.Payload[i] : "?"; }
                        if (collections.Length < 200) collections += $"{(collections.Length > 0 ? " " : "")}{Field("Depth")}/{Field("Reason")}/{Field("Type")}";
                    }
                    return;
                case "TieredCompilationBackgroundJitStart":
                    lock (gate) backgroundBegin = e.TimeStamp;
                    return;
                case "TieredCompilationBackgroundJitStop":
                    lock (gate)
                    {
                        BackgroundJitBatches++;
                        int index = e.PayloadNames?.IndexOf("JittedMethodCount") ?? -1;
                        if (index >= 0) BackgroundJitMethods += Convert.ToInt32(e.Payload[index]);
                        if (backgroundBegin != default) BackgroundJitMs += (e.TimeStamp - backgroundBegin).TotalMilliseconds;
                        backgroundBegin = default;
                    }
                    return;
            }
        }
        /// This frame's suspensions as "reason:ms/count" (0 other, 1 GC, 6 GC prep), then reset.
        internal (double ms, string detail, int bgBatches, int bgMethods, double bgMs, string collections) Take()
        {
            lock (gate)
            {
                double total = 0; string detail = "";
                for (int i = 0; i < SuspendMs.Length; i++)
                {
                    if (Suspends[i] == 0) continue;
                    total += SuspendMs[i];
                    detail += $"{(detail.Length > 0 ? " " : "")}{i}:{SuspendMs[i]:0.00}/{Suspends[i]}";
                    SuspendMs[i] = 0; Suspends[i] = 0;
                }
                var result = (total, detail, BackgroundJitBatches, BackgroundJitMethods, BackgroundJitMs, collections);
                BackgroundJitBatches = BackgroundJitMethods = 0; BackgroundJitMs = 0; collections = "";
                return result;
            }
        }
    }

    /// Process and machine CPU counters (macOS), read once per frame boundary in spike runs only.
    internal static class CpuCounters
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Rusage
        {
            internal long UserSec; internal long UserUsec; internal long SystemSec; internal long SystemUsec;
            internal long MaxRss, Ixrss, Idrss, Isrss, MinorFaults, MajorFaults, Swaps, InBlocks, OutBlocks, MsgSent, MsgReceived, Signals, VoluntarySwitches, InvoluntarySwitches;
        }
        [DllImport("libSystem.B.dylib")] static extern int getrusage(int who, out Rusage usage);
        [DllImport("libSystem.B.dylib")] static extern uint mach_host_self();
        [DllImport("libSystem.B.dylib")] static extern int host_statistics(uint host, int flavor, uint[] info, ref uint count);
        static readonly bool available = OperatingSystem.IsMacOS();
        static readonly uint host = available ? mach_host_self() : 0;
        static readonly uint[] ticks = new uint[4];
        internal static bool Read(out double processCpuMs, out long minorFaults, out long majorFaults, out long voluntary, out long involuntary, out ulong busyTicks, out ulong allTicks)
        {
            processCpuMs = 0; minorFaults = majorFaults = voluntary = involuntary = 0; busyTicks = allTicks = 0;
            if (!available || getrusage(0, out var usage) != 0) return false;
            processCpuMs = (usage.UserSec + usage.SystemSec) * 1000.0 + (usage.UserUsec + usage.SystemUsec) / 1000.0;
            minorFaults = usage.MinorFaults; majorFaults = usage.MajorFaults;
            voluntary = usage.VoluntarySwitches; involuntary = usage.InvoluntarySwitches;
            uint count = 4; // HOST_CPU_LOAD_INFO: user, system, idle, nice ticks summed over all cores.
            if (host_statistics(host, 3, ticks, ref count) == 0)
            {
                busyTicks = (ulong)ticks[0] + ticks[1] + ticks[3];
                allTicks = busyTicks + ticks[2];
            }
            return true;
        }
    }
    JitNames jitNames;
    readonly List<string> frameJit = new();
    readonly List<object> jitLog = new();
    readonly string path;
    internal readonly double Threshold;
    internal static FrameSpikeRecorder Active { get; private set; }
    readonly List<object> spikes = new();
    readonly List<string> loads = new();
    readonly List<ulong> removed = new();
    int added;
    TimeSpan pauseMark = GC.GetTotalPauseDuration();
    // Main-thread JIT: the first call of a cold method compiles it inside the frame.
    TimeSpan jitMark = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
    long jitMethodsMark = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
    long allocatedMark = GC.GetAllocatedBytesForCurrentThread();
    internal int Instantiations, MeshInstancesCreated, MeshInstancesFreed;
    // Main-thread CPU clock at the timeline's stamps (FrameTimeline sets them in spike runs).
    internal ulong CpuProcessEnd, CpuPreDraw, CpuPostDraw;
    ulong cpuProcessStart;
    double processCpuMark; long minorMark, majorMark, voluntaryMark, involuntaryMark; ulong busyMark, allMark;
    long jitProcessMethodsMark = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: false);
    TimeSpan jitProcessMark = System.Runtime.JitInfo.GetCompilationTime(currentThread: false);
    readonly List<float> frameMainCpuMs = new(), frameProcessCpuMs = new(), frameSuspendMs = new();
    // Cumulative machine-wide CPU ticks (all cores); the kernel updates them coarsely, so compare over windows.
    readonly List<ulong> machineBusyTicks = new(), machineAllTicks = new();
    readonly List<int> frameInvoluntary = new(), frameMajorFaults = new();

    // Time inside the simulation library's per-frame calls, for every frame (not only spikes).
    // Recovered DoTick and the sim callbacks check SimTiming, which only a spike run or --sim-perf (SimPerf.cs) sets.
    internal static bool SimTiming;
    static long simTick, simGets, simHit, simGenerate;
    static int simTicks, simHits, simGenerates;
    static readonly List<float> tickEachMs = new();
    readonly List<float> frameIntervalMs = new(), frameTickMs = new(), frameGetsMs = new(), frameHitMs = new(), frameGenerateMs = new();
    readonly List<int> frameTicks = new(), frameHits = new();
    readonly List<ulong> frameNumbers = new();
    static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    /// Cleanroll Tick, including the managed callbacks it makes (DoHit and MonoGenerate are also timed alone).
    internal static void SimTick(long start)
    {
        long end = System.Diagnostics.Stopwatch.GetTimestamp(), elapsed = end - start;
        if (SimPerf.Active is { } perf) { perf.Tick(start, end); return; }
        simTick += elapsed; simTicks++;
        if (tickEachMs.Count < 200000) tickEachMs.Add((float)Ms(elapsed));
    }
    /// GetKatamariCatchCountB, GetPropMatrices and GetPropAttached with their copies out.
    internal static void SimGets(long start)
    {
        long end = System.Diagnostics.Stopwatch.GetTimestamp();
        if (SimPerf.Active is { } perf) { perf.Gets(start, end); return; }
        simGets += end - start;
    }
    internal static void SimHit(long start) { simHit += System.Diagnostics.Stopwatch.GetTimestamp() - start; simHits++; }
    internal static void SimGenerate(long start) { simGenerate += System.Diagnostics.Stopwatch.GetTimestamp() - start; simGenerates++; }
    static readonly RS.RenderingInfo[] monitors = {
        RS.RenderingInfo.PipelineCompilationsCanvas, RS.RenderingInfo.PipelineCompilationsMesh,
        RS.RenderingInfo.PipelineCompilationsSurface, RS.RenderingInfo.PipelineCompilationsDraw,
        RS.RenderingInfo.PipelineCompilationsSpecialization, RS.RenderingInfo.TextureMemUsed,
        RS.RenderingInfo.BufferMemUsed,
    };
    readonly long[] previous = new long[monitors.Length], current = new long[monitors.Length];
    int frames;
    bool headless;
    SceneTree tree;
    RenderingDevice trackedDevice;
    long previousDriverAllocs, previousDeviceAllocs;

    FrameSpikeRecorder(string path, double threshold) { this.path = path; Threshold = threshold; }

    internal static FrameSpikeRecorder FromArgs(string[] args)
    {
        int file = Array.IndexOf(args, "--record-spikes");
        if (file < 0) return null;
        if (file + 1 >= args.Length || args[file + 1].StartsWith("--"))
            throw new ArgumentException("--record-spikes needs an output filename");
        double threshold = 25;
        int ms = Array.IndexOf(args, "--spike-ms");
        if (ms >= 0 && (ms + 1 >= args.Length || !double.TryParse(args[ms + 1], NumberStyles.Float,
            CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold) || threshold <= 0))
            throw new ArgumentException("--spike-ms needs a positive finite number");
        return new FrameSpikeRecorder(Path.GetFullPath(args[file + 1]), threshold);
    }

    internal void Start(SceneTree sceneTree)
    {
        tree = sceneTree;
        headless = DisplayServer.GetName() == "headless";
        if (!headless && OS.IsDebugBuild() && RS.GetCurrentRenderingDriverName() == "vulkan" &&
            Array.IndexOf(OS.GetCmdlineArgs(), "--extra-gpu-memory-tracking") >= 0)
        {
            var device = RS.GetRenderingDevice();
            if (device?.GetTrackedObjectTypeCount() > 0) trackedDevice = device;
        }
        tree.NodeRemoved += Removed;
        tree.NodeAdded += Added;
        jitNames = new JitNames();
        SimTiming = true;
        SceneManager.sceneLoaded += Loaded;
        Active = this;
    }

    void Removed(Node node) => removed.Add(node.GetInstanceId());
    void Added(Node node) => added++;
    void Loaded(Scene scene, LoadSceneMode mode) => loads.Add(scene.name);
    internal void Boundary(bool complete, ulong frame, double interval, double? nodes, double? toRender,
        double? render, double? work, double? gap, (int, int, int) gc, string phases, bool profileReport, double recorderMs)
    {
        if (!headless)
            for (int i = 0; i < monitors.Length; i++) current[i] = (long)RS.GetRenderingInfo(monitors[i]);
        long driverAllocs = (long)(trackedDevice?.GetDriverAllocationCount() ?? 0);
        long deviceAllocs = (long)(trackedDevice?.GetDeviceAllocationCount() ?? 0);
        frameJit.Clear();
        if (jitNames != null)
            while (jitNames.Names.TryDequeue(out var jitted))
            {
                if (frameJit.Count < 40) frameJit.Add(jitted);
                if (jitLog.Count < 50000) jitLog.Add(new { frame, method = jitted });
            }
        if (complete) frames++;
        ulong cpuNow = ThreadCpuClock.Nanoseconds();
        CpuCounters.Read(out double processCpu, out long minor, out long major, out long voluntary, out long involuntary, out ulong busy, out ulong all);
        var runtime = jitNames?.Take() ?? default;
        long jitProcessMethods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: false);
        var jitProcess = System.Runtime.JitInfo.GetCompilationTime(currentThread: false);
        double mainCpuMs = ThreadCpuClock.Milliseconds(cpuProcessStart, cpuNow);
        double? nodesCpuMs = ThreadCpuClock.Valid(cpuProcessStart, CpuProcessEnd) ? ThreadCpuClock.Milliseconds(cpuProcessStart, CpuProcessEnd) : null;
        double? renderCpuMs = ThreadCpuClock.Valid(cpuProcessStart, CpuPreDraw) && ThreadCpuClock.Valid(CpuPreDraw, CpuPostDraw) ? ThreadCpuClock.Milliseconds(CpuPreDraw, CpuPostDraw) : null;
        double processCpuMs = processCpu - processCpuMark;
        // Share of all cores busy machine-wide (any process) over this interval; ticks are 10 ms per core.
        double machineBusy = all > allMark ? (double)(busy - busyMark) / (all - allMark) : double.NaN;
        var pause = GC.GetTotalPauseDuration();
        var jit = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
        long jitMethods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        if (complete)
        {
            frameNumbers.Add(frame); frameIntervalMs.Add((float)interval);
            frameTickMs.Add((float)Ms(simTick)); frameTicks.Add(simTicks); frameGetsMs.Add((float)Ms(simGets));
            frameHitMs.Add((float)Ms(simHit)); frameHits.Add(simHits); frameGenerateMs.Add((float)Ms(simGenerate));
            frameMainCpuMs.Add((float)mainCpuMs); frameProcessCpuMs.Add((float)processCpuMs); machineBusyTicks.Add(busy); machineAllTicks.Add(all);
            frameSuspendMs.Add((float)runtime.ms); frameInvoluntary.Add((int)(involuntary - involuntaryMark)); frameMajorFaults.Add((int)(major - majorMark));
        }
        if (complete && interval > Threshold)
        {
            // Instance can construct a missing GlobalWork. Observing a frame must never create it.
            var global = SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;
            int freed = 0;
            foreach (var id in removed) if (!GodotObject.IsInstanceIdValid(id)) freed++;
            long Delta(int i) => current[i] - previous[i];
            spikes.Add(new {
                // Stopwatch ticks at the interval's end (CLOCK_UPTIME_RAW ns on macOS), to match native logs.
                endTicks = System.Diagnostics.Stopwatch.GetTimestamp(), frame, unityFrame = UnityEngine.Time.frameCount, interval, nodes, toRender, render, work, gap,
                recorderMs, profileReport, scene = SceneManager.GetActiveScene().name,
                mission = global == null ? (int?)null : (int)global.playMission, area = global?.playArea,
                state = global?.u8State.ToString(), diameterCm = global?.katamariDiameter?[0],
                gc = new[] { gc.Item1, gc.Item2, gc.Item3 }, gcPauseMs = (pause - pauseMark).TotalMilliseconds,
                simTickMs = Ms(simTick), simTicks, simGetsMs = Ms(simGets), simHitMs = Ms(simHit), simHits,
                simGenerateMs = Ms(simGenerate), simGenerates,
                jitMs = (jit - jitMark).TotalMilliseconds, jitMethods = jitMethods - jitMethodsMark,
                mainThreadAllocatedBytes = allocated - allocatedMark, jitted = frameJit.ToArray(),
                // Main thread on-CPU time: far below the interval means it waited or was descheduled.
                mainCpuMs, nodesCpuMs, renderCpuMs, processCpuMs, machineBusy = double.IsNaN(machineBusy) ? (double?)null : machineBusy,
                minorFaults = minor - minorMark, majorFaults = major - majorMark,
                voluntarySwitches = voluntary - voluntaryMark, involuntarySwitches = involuntary - involuntaryMark,
                suspendMs = runtime.ms, suspends = runtime.detail, gcStarts = runtime.collections,
                backgroundJitBatches = runtime.bgBatches, backgroundJitMethods = runtime.bgMethods, backgroundJitMs = runtime.bgMs,
                processJitMs = (jitProcess - jitProcessMark).TotalMilliseconds, processJitMethods = jitProcessMethods - jitProcessMethodsMark,
                // Godot's own timers for the previous iteration: _process and _physics_process callbacks.
                godotProcessMs = Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000,
                godotPhysicsMs = Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000,
                phases, sceneLoads = loads.ToArray(), treeNodesAdded = added,
                instantiations = Instantiations, treeNodesRemoved = removed.Count, treeNodesFreed = freed,
                meshInstanceRidsCreated = MeshInstancesCreated, meshInstanceRidsFreed = MeshInstancesFreed,
                pipelines = headless ? null : new { canvas = Delta(0), mesh = Delta(1), surface = Delta(2),
                    draw = Delta(3), specialization = Delta(4) },
                textureBytesDelta = headless ? (long?)null : Delta(5), bufferBytesDelta = headless ? (long?)null : Delta(6),
                driverAllocsDelta = trackedDevice == null ? (long?)null : driverAllocs - previousDriverAllocs,
                deviceAllocsDelta = trackedDevice == null ? (long?)null : deviceAllocs - previousDeviceAllocs
            });
        }
        Array.Copy(current, previous, current.Length);
        previousDriverAllocs = driverAllocs;
        previousDeviceAllocs = deviceAllocs;
        cpuProcessStart = cpuNow; processCpuMark = processCpu; minorMark = minor; majorMark = major;
        voluntaryMark = voluntary; involuntaryMark = involuntary; busyMark = busy; allMark = all;
        jitProcessMark = jitProcess; jitProcessMethodsMark = jitProcessMethods;
        loads.Clear(); removed.Clear(); added = 0; pauseMark = pause; jitMark = jit; jitMethodsMark = jitMethods; allocatedMark = allocated;
        Instantiations = MeshInstancesCreated = MeshInstancesFreed = 0;
        simTick = simGets = simHit = simGenerate = 0; simTicks = simHits = simGenerates = 0;
    }

    internal void Finish()
    {
        Active = null;
        SimTiming = false;
        SceneManager.sceneLoaded -= Loaded;
        tree.NodeRemoved -= Removed;
        tree.NodeAdded -= Added;
        jitNames?.Dispose();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var file = File.Create(path))
        using (var stream = new ZstdSharp.CompressionStream(file))
            JsonSerializer.Serialize(stream, new { version = 1, thresholdMs = Threshold, frames, headless,
                renderer = RS.GetCurrentRenderingMethod(), nativeCore = NativeCore.Diagnostics.LoadedPath,
                simulation = SimulationLibrary.ResolvedPath, spikes, jitLog,
                // One entry per completed interval; tickEachMs has one entry per Tick call.
                frameTimes = new { frame = frameNumbers, intervalMs = frameIntervalMs, simTickMs = frameTickMs,
                    simTicks = frameTicks, simGetsMs = frameGetsMs, simHitMs = frameHitMs, simHits = frameHits,
                    simGenerateMs = frameGenerateMs, mainCpuMs = frameMainCpuMs, processCpuMs = frameProcessCpuMs,
                    machineBusyTicks, machineAllTicks, suspendMs = frameSuspendMs, involuntarySwitches = frameInvoluntary,
                    majorFaults = frameMajorFaults, tickEachMs } });
        GD.Print($"[frame-spikes] {spikes.Count} of {frames} completed intervals -> {path}");
    }
}
