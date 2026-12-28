using UnityEngine;
using UnityEngine.PostProcessing;

namespace KatamariReroll.Host;

/// The Home Planet's picture follows the Vignette and SSAO rows of Display Settings, which are opened right there:
/// as the planet opens, and as a row is changed. REROLL reads both rows in a mission only, so the planet kept its dark
/// corners and its shading at OFF. Chef's choice only. The title has neither.
public static class PlanetPicture
{
    /// The planet's own, kept loaded from one visit to the next, and what REROLL's file has on.
    static PostProcessingProfile profile;
    static bool corners, shade;

    public static void Install() => UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
    {
        if (scene.name != "UI_MainMenu") return;
        foreach (var root in scene.GetRootGameObjects())
            if (root.GetComponentInChildren<StartsMover>(true) is { } planets && planets._cameraMain.GetComponent<PostProcessingBehaviour>() is { } effects)
                Open(effects.profile);
    };

    static void Open(PostProcessingProfile planets)
    {
        if (!ReferenceEquals(profile, planets)) (profile, corners, shade) = (planets, planets.vignette.enabled, planets.ambientOcclusion.enabled);
        profile.vignette.enabled = corners;
        profile.ambientOcclusion.enabled = shade;
        Rows(QualitySetting.Instance);
    }

    /// QualitySetting.Set: the rows as they are now.
    public static void Rows(QualitySetting rows)
    {
        if (profile == null || !RerollFixes.On) return;
        profile.vignette.enabled = corners && rows.IsVignette;
        profile.ambientOcclusion.enabled = shade && rows.IsSsao;
    }
}
