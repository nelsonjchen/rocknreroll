using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace KatamariReroll.Host;

internal static class ManagedGc
{
    internal static bool SceneTransitionActive { get; private set; }

    /// A phone or a headset: .NET is Mono there, whose GC.Collect stops the game for a full collection even with
    /// blocking:false. Nothing here asks for one: a headset would show the stop, on a black screen too. Mono
    /// collects by itself as the next load grows the game. Contracts set this.
    internal static bool Mono = OperatingSystem.IsAndroid();

    internal static void BeginSceneTransition()
    {
        // Mono (Android) always answers Batch, and throws when another mode is set.
        if (SceneTransitionActive || GCSettings.LatencyMode != GCLatencyMode.Interactive) return;
        // Retired scene data can be reclaimed by a background generation-2
        // collection. An induced collection can block in the visible handoff
        // even when requested with blocking:false.
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        SceneTransitionActive = true;
    }

    // A mission leaves about 0.4 GB of large arrays behind. The collector did not act on them until the next
    // mission was read, whose own arrays then grew the game beside them. The Home Planet fades in from black:
    // let them go there, in the background.
    static bool collectRetired;
    internal static void HomePlanetBuilt() => collectRetired = true;

    /// The scenes before the Home Planet are gone.
    internal static void CollectRetired(Action releaseMission)
    {
        if (!collectRetired) return;
        collectRetired = false;
        if (SingletonMonoBehaviour<GlobalWork>.IsGenerated() && SingletonMonoBehaviour<GlobalWork>.Instance is { } work) ForgetProps(work);
        var (release, compact) = Policy(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, PressureLevel(), Mono);
        // Kept in case the same mission is played again.
        if (release) releaseMission();
        if (compact)
        {
            // The holes between the large arrays that stay, up to 0.8 GB, for one pause as the planet starts to
            // fade in: 0.03 to 0.2 s on a quiet Mac, up to about 1 s on a busy one.
            Compact();
        }
        else CollectInBackground();
    }

    // A mission's load leaves as much garbage as the mission keeps, and the few large arrays that stay lie between
    // it: 0.4 to 0.6 GB that no background collection gives back. Before a mission shows, REROLL has
    // the King's still loading picture on black, or only black on a Retry: one pause there, beside those of the
    // scenes opening. Never on a phone or a headset, where it has not been measured.
    static bool collectLoad;
    internal static void MissionBuilt() => collectLoad = !Mono;

    /// The mission's scenes are open, and nothing of it has been shown.
    internal static void CollectLoad(Action forgetFiles)
    {
        if (!collectLoad) return;
        collectLoad = false;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        forgetFiles();
        Compact();
        if (UnityEngine.FrameProfile.Enabled) Godot.GD.Print($"[gc] mission built: {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms frame {Godot.Engine.GetProcessFrames()} live {GC.GetTotalMemory(false) >> 20} MB");
    }

    static void Compact()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// Under 12 GB swapping costs more than the pause. A larger machine whose system says that memory is
    /// running out gives up only what costs no frame. So does a phone or a headset, whatever its memory: the
    /// pause has not been measured there, and in a headset it would be seen.
    /// Never `Compact` on Android: Mono throws at the compaction mode too.
    internal static (bool Release, bool Compact) Policy(long memory, int pressure, bool android)
    {
        bool small = memory is > 0 and < 12L << 30;
        return (small || pressure > 1, small && !android);
    }

    // macOS: 1 normal, 2 warning, 4 critical.
    static int PressureLevel()
    {
        int level = 0; nint size = sizeof(int);
        return OperatingSystem.IsMacOS() && sysctlbyname("kern.memorystatus_vm_pressure_level", ref level, ref size, 0, 0) == 0 ? level : 0;
    }

    [DllImport("libc")] static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name, ref int value, ref nint size, nint newValue, nint newSize);

    // GlobalWork outlives the mission, and REROLL replaces these only when the next one loads. In Unity a
    // destroyed prop is a husk. Here it still has its meshes and their query trees: about 150 MB of a large mission.
    static void ForgetProps(GlobalWork work)
    {
        Forget(work.listProp);
        Forget(work.monoCtrlIndex);
        work.dicPropMaterial = new();
        static void Forget(AttachableProp[] props)
        {
            for (int i = 0; i < props?.Length; i++) if (!props[i]) props[i] = null;
        }
    }

    internal static void EndSceneTransition()
    {
        if (!SceneTransitionActive) return;
        SceneTransitionActive = false;
        GCSettings.LatencyMode = GCLatencyMode.Interactive;
    }

    // What a load leaves behind is mostly large arrays (parsed text, pictures, sounds): 0.3 to 0.6 GB in a
    // mission, which the collector left alone until the next load, since a game in play hardly allocates.
    const long WorthCollecting = 16L << 20;

    /// A load is over and let go of `letGo` bytes of its files' text: collect in the background.
    internal static void LoadSettled(long letGo)
    {
        if (letGo >= WorthCollecting) CollectInBackground();
    }

    static void CollectInBackground()
    {
        if (!Mono) GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }
}
