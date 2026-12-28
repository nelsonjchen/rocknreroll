using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;

namespace KatamariReroll.Host;

/// Opt-in (`--profile-frames`, debug/test only): where each frame's wall time
/// goes on the main thread. Per frame it records the interval between the
/// first process callback of consecutive frames, the work from that callback
/// to the end of Godot's render (`FramePostDraw`), the render itself
/// (`FramePreDraw` to `FramePostDraw`), the nodes' process callbacks (first
/// to last), the time between the last callback and the render (Godot's own
/// process work, transform and message flushes), and the gap from the end of
/// the render to the next frame's first callback (XR wait, physics, swap).
/// Each profile report logs this window's medians and maxima and the whole
/// run's percentiles, so the slowest 1% of frames is visible. Frames that
/// write a profile report are left out.
public partial class FrameTimeline : Node
{
    readonly List<float> runInterval = new(), runWork = new(), runRender = new(), runGap = new(), runNodes = new(), runPre = new();
    readonly List<float> windowInterval = new(), windowWork = new(), windowRender = new(), windowGap = new(), windowNodes = new(), windowPre = new();
    long processStart, processEnd, preDraw, postDraw;
    readonly Last last;
    internal FrameSpikeRecorder Spikes;
    internal bool ProfileWindows = true;
    string phasesBeforeReset;
    ulong frame;
    double recorderMs;
    internal void BeforeProfileReset()
    {
        if (Spikes != null) phasesBeforeReset = UnityEngine.FrameProfile.SinceMark(12);
    }
    /// The report itself costs time: leave its frame out of the statistics.
    bool reportFrame;
    static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public FrameTimeline() { ProcessPriority = int.MinValue; last = new Last(this); }
    /// Runs after every other node's process callback.
    partial class Last : Node
    {
        readonly FrameTimeline owner;
        public Last() { }
        public Last(FrameTimeline owner) { this.owner = owner; ProcessPriority = int.MaxValue; }
        public override void _Process(double delta)
        {
            if (owner == null) return;
            owner.processEnd = Stopwatch.GetTimestamp();
            if (owner.Spikes != null) owner.Spikes.CpuProcessEnd = ThreadCpuClock.Nanoseconds();
        }
    }
    public override void _Ready() => AddChild(last);
    public override void _EnterTree()
    {
        Spikes?.Start(GetTree());
        RenderingServer.FramePreDraw += PreDraw;
        RenderingServer.FramePostDraw += PostDraw;
    }
    public override void _ExitTree()
    {
        RenderingServer.FramePreDraw -= PreDraw;
        RenderingServer.FramePostDraw -= PostDraw;
        Spikes?.Finish();
    }
    void PreDraw()
    {
        preDraw = Stopwatch.GetTimestamp();
        if (Spikes != null) Spikes.CpuPreDraw = ThreadCpuClock.Nanoseconds();
    }
    void PostDraw()
    {
        postDraw = Stopwatch.GetTimestamp();
        if (Spikes != null) Spikes.CpuPostDraw = ThreadCpuClock.Nanoseconds();
        if (Render.RenderPipelineTrace.Enabled) Render.RenderPipelineTrace.EndFrame(Ms(postDraw - preDraw));
    }

    public override void _Process(double delta)
    {
        long now = Stopwatch.GetTimestamp();
        bool complete = processStart != 0;
        bool drawn = complete && preDraw >= processStart && postDraw >= preDraw;
        bool processed = complete && processEnd >= processStart;
        double interval = complete ? Ms(now - processStart) : 0;
        bool logHitch = ProfileWindows && drawn && !reportFrame && interval > HitchMs;
        bool spike = Spikes != null && interval > Spikes.Threshold;
        string phases = UnityEngine.FrameProfile.SinceMark(spike || logHitch ? 12 : 0);
        var counts = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var gc = (counts.Item1 - gcMark.Item1, counts.Item2 - gcMark.Item2, counts.Item3 - gcMark.Item3);
        Spikes?.Boundary(complete, frame, interval, processed ? Ms(processEnd - processStart) : null,
            drawn && processed && preDraw >= processEnd ? Ms(preDraw - processEnd) : null,
            drawn ? Ms(postDraw - preDraw) : null, drawn ? Ms(postDraw - processStart) : null,
            drawn ? Ms(now - postDraw) : null, gc,
            phasesBeforeReset == null ? phases : phasesBeforeReset + " " + phases, reportFrame, recorderMs);
        phasesBeforeReset = null;
        if (ProfileWindows && drawn && !reportFrame)
        {
            Add(windowInterval, runInterval, interval);
            if (logHitch) GD.Print($"[hitch] frame={frame} interval={interval:0.0} work={Ms(postDraw-processStart):0.0} render={Ms(postDraw-preDraw):0.0}"
                + $" nodes={(processed ? Ms(processEnd-processStart) : -1):0.0} gap={Ms(now-postDraw):0.0}"
                + $" gc={gc.Item1}/{gc.Item2}/{gc.Item3} | {phases}");
            Add(windowWork, runWork, Ms(postDraw - processStart));
            Add(windowRender, runRender, Ms(postDraw - preDraw));
            Add(windowGap, runGap, Ms(now - postDraw));
            if (processEnd > processStart && preDraw >= processEnd)
            {
                Add(windowNodes, runNodes, Ms(processEnd - processStart));
                Add(windowPre, runPre, Ms(preDraw - processEnd));
            }
        }
        if (UnityEngine.FrameProfile.EndMount() is { } mount)
            GD.Print($"[mount-profile] frame={frame} interval={interval:0.00} drawn={drawn} {mount}");
        processStart = now; reportFrame = false;
        frame = Engine.GetProcessFrames();
        gcMark = counts;
        if (Spikes != null) recorderMs = Ms(Stopwatch.GetTimestamp() - now);
    }

    /// Intervals above this log one `[hitch]` line: the frame's split, its
    /// costliest profile sections and scripts, and garbage collections in it.
    const double HitchMs = 25;
    (int, int, int) gcMark;
    static void Add(List<float> window, List<float> run, double value) { window.Add((float)value); run.Add((float)value); }

    // One sorted copy per list, in a buffer every report shares. A copy for each percentile
    // grew with the session. From about six minutes of play each was a large array, which only a
    // full collection frees: the memory that seemed to leak on a still screen was this report's own.
    static float[] sorted = Array.Empty<float>();
    static string Percentiles(string name, List<float> values, params ReadOnlySpan<double> fractions)
    {
        int count = values.Count;
        if (sorted.Length < count) sorted = new float[Math.Max(count * 2, 4096)];
        values.CopyTo(sorted); Array.Sort(sorted, 0, count);
        var text = new System.Text.StringBuilder(name).Append('=');
        for (int i = 0; i < fractions.Length; i++)
        {
            float value = count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(fractions[i] * count) - 1, 0, count - 1)];
            text.Append(i == 0 ? "" : "/").Append(value.ToString("0.0"));
        }
        return text.ToString();
    }
    static string Window(string name, List<float> values) => Percentiles(name, values, .5, 1);
    static string Run(string name, List<float> values) => Percentiles(name, values, .5, .99, 1);
    static string Wide(string name, List<float> values) => Percentiles(name, values, .5, .9, .95, .99, 1);

    /// One log line: window medians/maxima, then run percentiles (ms), late frames
    /// (interval over 1.25 frames) and frames whose work exceeded 16.7 ms.
    public void Report()
    {
        reportFrame = true;
        if (windowInterval.Count == 0) return;
        // Late: an interval over 1.25 frames (a display refresh missed). Over budget: more work than one 60 Hz frame.
        int over = 0; foreach (var interval in runInterval) if (interval > 1000.0 / 60 * 1.25) over++;
        int overBudget = 0; foreach (var work in runWork) if (work > 1000.0 / 60) overBudget++;
        int over25 = 0, over33 = 0; foreach (var interval in runInterval) { if (interval > 25) over25++; if (interval > 1000.0 / 30) over33++; }
        GD.Print($"[frame-timeline] window med/max {Window("interval", windowInterval)} {Window("work", windowWork)} {Window("render", windowRender)} {Window("gap", windowGap)} {Window("nodes", windowNodes)} {Window("toRender", windowPre)}"
            + $" | run p50/p90/p95/p99/max {Wide("interval", runInterval)} {Wide("work", runWork)} | p50/p99/max {Run("render", runRender)} {Run("gap", runGap)} {Run("nodes", runNodes)} {Run("toRender", runPre)} frames={runInterval.Count} late={over} overBudget={overBudget} over25={over25} over33={over33}");
        windowInterval.Clear(); windowWork.Clear(); windowRender.Clear(); windowGap.Clear(); windowNodes.Clear(); windowPre.Clear();
    }
    /// Start the run's statistics again (when the mission is ready).
    public void ResetRun() { runInterval.Clear(); runWork.Clear(); runRender.Clear(); runGap.Clear(); runNodes.Clear(); runPre.Clear(); }
}
