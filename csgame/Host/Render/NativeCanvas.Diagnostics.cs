// SPDX-License-Identifier: MIT
using System;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

public partial class NativeCanvas
{
    // Optional detailed attribution for rare draw spikes. References avoid
    // formatting names or text in the measured span. The harness can resolve
    // identities after timing; default rendering takes no clocks/counters.
    public enum DrawStage { Graphic, TextLayout }
    public readonly record struct GraphicMeasurement(U.Camera Camera,U.Canvas Canvas,UI.Graphic Graphic,
        double WallMs,long AllocatedBytes,double CpuMs,bool HasThreadCpuTime)
    {
        public DrawStage Stage { get; init; }
        public string Text { get; init; }
        public int FontSize { get; init; }
    }
    public static Action<GraphicMeasurement> DebugGraphicDetails;

    void DrawGraphicMeasured(UI.Graphic graphic,U.Canvas canvas,float scale,float alpha)
    {
        var measure=DebugGraphicDetails;
        long ticks=System.Diagnostics.Stopwatch.GetTimestamp();
        long bytes=GC.GetAllocatedBytesForCurrentThread();
        ulong cpuBegin=ThreadCpuClock.Nanoseconds();
        DrawGraphic(graphic,canvas,scale,alpha);
        ulong cpuEnd=ThreadCpuClock.Nanoseconds();
        double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-ticks)*1000.0/System.Diagnostics.Stopwatch.Frequency;
        long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
        measure?.Invoke(new GraphicMeasurement(RenderCamera,canvas,graphic,ms,allocated,
            ThreadCpuClock.Milliseconds(cpuBegin,cpuEnd),ThreadCpuClock.Valid(cpuBegin,cpuEnd)));
    }

    NativeTextLayout ReplaceTextLayoutMeasured(UI.Text text,NativeTextLayout previous,NativeTextLayout.Key spec)
    {
        var measure=DebugGraphicDetails;
        long ticks=System.Diagnostics.Stopwatch.GetTimestamp();
        long bytes=GC.GetAllocatedBytesForCurrentThread();
        ulong cpuBegin=ThreadCpuClock.Nanoseconds();
        previous?.Dispose();
        var layout=new NativeTextLayout(spec);
        ulong cpuEnd=ThreadCpuClock.Nanoseconds();
        double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-ticks)*1000.0/System.Diagnostics.Stopwatch.Frequency;
        long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
        measure?.Invoke(new GraphicMeasurement(RenderCamera,null,text,ms,allocated,
            ThreadCpuClock.Milliseconds(cpuBegin,cpuEnd),ThreadCpuClock.Valid(cpuBegin,cpuEnd))
            { Stage=DrawStage.TextLayout, Text=spec.Text, FontSize=layout.FontSize });
        return layout;
    }
}
