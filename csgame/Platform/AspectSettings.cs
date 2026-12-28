using System;

namespace KatamariReroll.Platform;

/// An explicit mobile presentation preference; desktop keeps each source camera's aspect.
public static class AspectSettings
{
    /// Wide screens (desktop): the game fills windows from 4:3 to 32:9 instead of REROLL's 16:9 pillarbox
    /// (Host/WideScreen). Settings > Presentation "Fill wide and tall windows" (`wideScreen`, on in Chef's choice);
    /// read once at startup. KATAMARI_WIDE_PREVIEW=0/1 overrides it for tests.
    public static readonly bool WidePreview = System.Environment.GetEnvironmentVariable("KATAMARI_WIDE_PREVIEW") is { Length: > 0 } forced
        ? forced == "1"
        : !Godot.OS.HasFeature("android") && GameSettings.WideScreen;
    /// Screen size changed (live window resizes): CameraAspectFixed and the main render target lay out again.
    public static void NotifyResized() => Changed?.Invoke();
    public static float? Override { get; private set; }
    public static bool Enabled { get; private set; }
    public static event Action Changed;
    public static void SetTouchMode(bool touch)
    {
        Enabled = true; Override = touch ? 4f / 3f : null;
        // Also notify on viewport resizes, even when the preferred ratio is unchanged.
        Changed?.Invoke();
    }
    public static void Disable() { Enabled = false; Override = null; Changed?.Invoke(); }
}
