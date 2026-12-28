using System;

namespace KatamariReroll.Host;

/// Which VR controllers drive the Touch virtual pad (PadPrompts.QuestTouchName).
/// The pad keeps one name for every controller, so prompts and pad assignment
/// stay the same; this only picks the tutorial picture and the Options name.
public enum VrController { Touch, TouchPlus, TouchPro, Index, Frame }

public static class VrControllers
{
    /// The left hand's OpenXR interaction profile, set each frame by QuestScreen.
    public static string Profile = "";

    /// `KATAMARI_TEST_VR_CONTROLLER` (touch, touchplus, touchpro, index, frame)
    /// forces one for tests. Otherwise the interaction profile decides, and the
    /// headset model breaks a tie when the runtime reports plain Touch.
    public static VrController Current()
    {
        var forced = Environment.GetEnvironmentVariable("KATAMARI_TEST_VR_CONTROLLER");
        if (!string.IsNullOrEmpty(forced) && Enum.TryParse<VrController>(forced, true, out var test)) return test;
        return FromProfile(Profile, Godot.OS.GetModelName());
    }

    public static VrController FromProfile(string profile, string model)
    {
        profile ??= "";
        if (profile.Contains("touch_plus") || profile.Contains("touch_controller_plus")) return VrController.TouchPlus;
        if (profile.Contains("touch_pro") || profile.Contains("touch_controller_pro")) return VrController.TouchPro;
        if (profile.Contains("/valve/index")) return VrController.Index;
        if (profile.Contains("/valve/frame")) return VrController.Frame;
        // A runtime may report Touch Plus as the plain Touch profile when the
        // app's action map has no Touch Plus bindings: the headset tells them apart.
        if (profile.Length == 0 || profile.EndsWith("/oculus/touch_controller", StringComparison.Ordinal))
        {
            model ??= "";
            if (model.StartsWith("Quest 3", StringComparison.OrdinalIgnoreCase)) return VrController.TouchPlus;
            if (model.StartsWith("Quest Pro", StringComparison.OrdinalIgnoreCase)) return VrController.TouchPro;
        }
        return VrController.Touch;
    }

    public static string DisplayName(VrController controller) => controller switch
    {
        VrController.TouchPlus => "Meta Quest Touch Plus",
        VrController.TouchPro => "Meta Quest Touch Pro",
        VrController.Index => "Valve Index",
        VrController.Frame => "Steam Frame",
        _ => "Meta Quest Touch",
    };

    /// The tutorial art set: Touch Pro shares the ringless Touch Plus picture.
    public static string ArtPrefix(VrController controller) => controller switch
    {
        VrController.TouchPlus or VrController.TouchPro => "touchplus",
        VrController.Index => "index",
        VrController.Frame => "frame",
        _ => "touch",
    };
}
