using UnityEngine.PostProcessing;

namespace KatamariReroll.Host;

/// The playable credits' ambient occlusion. REROLL sets it for every area of a mission, but not for the credits, which
/// have what the mission scene comes with: REROLL loads that scene's files anew each time. The port keeps them loaded,
/// and with them the last mission's values. After Make the Moon's last area, those put a black edge on the coasts and
/// blackened the Prince. So this is the port's own fault, put right in every preset.
public static class CreditsShade
{
    /// The mission scene's own profile (TestPostGameMain). Whether it is on stays the player's setting (PpsChange).
    public static void Restore(PostProcessingProfile profile)
    {
        var settings = profile.ambientOcclusion.settings;
        settings.intensity = .5f;
        settings.radius = .03f;
        profile.ambientOcclusion.settings = settings;
    }
}
