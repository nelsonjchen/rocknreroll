using System;
using Godot;

namespace KatamariReroll.Host;

/// Meta Application SpaceWarp on the Quest (XR_FB_space_warp, from the Godot
/// OpenXR Vendors plugin's `OpenXRFbSpaceWarpExtension`). While it is on, the
/// runtime shows every rendered frame twice (30 fps at 60 Hz) and synthesizes
/// the second from the frame's motion vectors and depth. Motion vectors come
/// from geometry moving in the headset's scene, so the immersive look views get
/// synthesized motion, while the 3D screen (a still quad whose texture changes)
/// gets none: its picture would simply update at the half rate.
/// So by default it is on only while an immersive view is shown (Look Around,
/// the jump overview) and off on the 3D screen, switched at the view change
/// behind the fade. Launch-args lines: `--spacewarp` keeps it on everywhere,
/// `--no-spacewarp` keeps it off.
public static class QuestSpaceWarp
{
    public enum Mode { Views, Always, Never }
    const string Singleton = "OpenXRFbSpaceWarpExtension";
    static GodotObject extension;
    static bool settled, enabled = true, immersive;
    public static Mode Choice { get; private set; } = Mode.Views;

    /// Read the choice at startup. The extension starts enabled whenever the
    /// project setting is on, and it must stay on until the OpenXR session has
    /// drawn: turned off before then, the plugin (5.1.0) skips its swapchains
    /// and the game crashes on the first headset frame (Quest 2, Godot 4.7.2,
    /// 2026-11-12). Settle() applies the choice once the headset has drawn frames.
    public static void Configure()
    {
        var args = LaunchArgs.Get();
        Choice = Array.IndexOf(args, "--no-spacewarp") >= 0 ? Mode.Never : Array.IndexOf(args, "--spacewarp") >= 0 ? Mode.Always : Mode.Views;
        if (Engine.HasSingleton(Singleton)) extension = Engine.GetSingleton(Singleton);
        else if (Choice != Mode.Never) GD.PrintErr("[quest] spacewarp: the OpenXR Vendors plugin is not in this build");
    }

    /// Call after 60 frames drawn in the headset: applies the choice for the current view.
    public static void Settle()
    {
        settled = true;
        Apply("settle");
    }

    /// The headset switched between the 3D screen and an immersive view (at full black).
    public static void SetImmersive(bool shown)
    {
        immersive = shown;
        if (settled) Apply(shown ? "view on" : "view off");
    }

    static void Apply(string reason)
    {
        bool want = Choice == Mode.Always || Choice == Mode.Views && immersive;
        if (extension != null && want != enabled)
        {
            extension.Call(Render.EngineValues.Keep("set_space_warp_enabled"), want);
            enabled = want;
        }
        GD.Print($"[quest] spacewarp {reason}: mode {Choice}; wanted: {want}; active: {Active}");
    }

    /// Whether frames are submitted with space-warp data (false if the runtime
    /// lacks the extension or the renderer is unsupported).
    public static bool Active => extension != null && extension.Call(Render.EngineValues.Keep("is_enabled")).AsBool();

    /// Don't synthesize from the next frame (the view jumped: a cut, a teleport,
    /// or the switch between the screen and an immersive view).
    public static void SkipFrame()
    {
        if (enabled && extension != null) extension.Call(Render.EngineValues.Keep("skip_space_warp_frame"));
    }
}
