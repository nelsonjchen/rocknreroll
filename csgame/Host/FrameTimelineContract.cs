using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;

namespace KatamariReroll.Host;

/// The opt-in frame profile's own reports must not look like the game leaking: after a
/// ten-minute session each one left 3 MB of large arrays behind. Headless.
public partial class FrameTimelineContract : Node
{
    public override void _Ready()
    {
        int failures = 0;
        void Check(bool passed, string what)
        {
            if (passed) return;
            failures++;
            GD.PrintErr($"[frame-timeline-contract] {what}");
        }
        using var timeline = new FrameTimeline();
        List<float> Values(string name) => (List<float>)typeof(FrameTimeline).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(timeline);
        void Window() { for (int i = 120; i > 0; i--) Values("windowInterval").Add(i); }
        foreach (string run in new[] { "runInterval", "runWork", "runRender", "runGap", "runNodes", "runPre" })
            for (int i = 36000; i > 0; i--) Values(run).Add(i);
        Window(); timeline.Report(); // the first report may size its buffer
        Window();
        long before = GC.GetAllocatedBytesForCurrentThread();
        timeline.Report();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes < 64 << 10, $"a report after ten minutes allocates {bytes >> 10} KB");
        string Text(string name, params object[] arguments) => (string)typeof(FrameTimeline).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, arguments);
        Check(Text("Wide", "x", Values("runWork")) == "x=18000.0/32400.0/34200.0/35640.0/36000.0", "percentiles " + Text("Wide", "x", Values("runWork")));
        Check(Text("Window", "x", new List<float>()) == "x=0.0/0.0", "an empty list");
        Check(Values("runWork")[0] == 36000, "the session's own list was reordered");
        GD.Print($"[frame-timeline-contract] {failures} failed, {bytes} bytes a report");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
