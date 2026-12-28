using System;

namespace KatamariReroll.Host;

/// REROLL turns the game camera's smoothing on only where it makes the game's render texture (SetupRenderTexture).
/// The texture is made once and kept, so the camera of every later stage, by Retry too, kept its scene's setting:
/// off. A new game spent the smoothing on the tutorial, and mission 1 had rough edges from the start; in a 2-player
/// game the second player's half never had any.
///
/// The Antialiasing row of Display Settings was read only as the texture was made, so a change waited for a restart.
/// Now the next stage has it.
///
/// The result's camera has it off in REROLL's own scene, so a constellation's lines were jagged in its star picture.
///
/// It is off for the Home Planet and the title's Earth too, so the row changed nothing on the very screen it is on, and
/// the Prince's photos were rougher than the view he framed.
///
/// Here the cameras of every stage, the result, the planets and the title have it, and the photos. Chef's choice only: Original REROLL, US mode and PS2-faithful mode keep
/// REROLL's behaviour. It has no row in Settings.
public static class EdgeSmoothing
{
    static bool Enabled => Platform.GameSettings.EdgeSmoothing
        && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    /// Contracts set this.
    internal static bool Mac = OperatingSystem.IsMacOS();
    static bool stepDown;

    /// As a stage opens, for each of its game cameras.
    public static void Stage(UnityEngine.Camera camera)
    {
        bool on = Enabled;
        stepDown = on && Mac;
        if (!on) return;
        camera.allowMSAA = true;
        foreach (var kept in SingletonMonoBehaviour<GlobalWork>.Instance.renderTexture ?? Array.Empty<UnityEngine.RenderTexture>())
            if (kept != null) kept.antiAliasing = UnityEngine.Mathf.Clamp(QualitySetting.Instance.AntialiasingNo, 2, 8); // as SetupRenderTexture makes it
    }

    public static void Install() => UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
    {
        if (scene.name is "Result2" or "Title3") Screen(scene);
        else if (scene.name == "UI_MainMenu")
            foreach (var root in scene.GetRootGameObjects())
                if (root.GetComponentInChildren<StartsMover>(true) is { } planets) Planet(planets._cameraMain);
    };

    /// The planets' camera: as they open, and before, when the renderer makes its buffers ready. Their other cameras
    /// have no edges to smooth.
    internal static void Planet(UnityEngine.Camera camera) { if (Enabled) camera.allowMSAA = true; }

    /// The Prince's photo, which has a texture of its own.
    public static void Photo(UnityEngine.RenderTexture photo)
    {
        if (Enabled) photo.antiAliasing = UnityEngine.Mathf.Clamp(QualitySetting.Instance.AntialiasingNo, 2, 8);
    }

    // Only the camera of the whole screen: the others draw the caught things' pictures, whose textures have no samples.
    static void Screen(UnityEngine.SceneManagement.Scene scene)
    {
        if (!Enabled) return;
        foreach (var root in scene.GetRootGameObjects())
            foreach (var camera in root.GetComponentsInChildren<UnityEngine.Camera>(true))
                if (camera.targetTexture == null) camera.allowMSAA = true;
    }

    // A Mac's game image is 2560x1440 at most on a 5K screen, where x4 costs little, but 3024x1701 in a MacBook's own
    // full screen. There a frame of Make the Moon took 17.5 ms without smoothing, 18.2 with x2 and 19.1 with x4
    // (M4 Pro). So one step less than was chosen: x8 becomes x4, x4 becomes x2.
    const int LargestFull = 4_000_000;

    /// The samples a camera draws this texture with.
    internal static int Samples(UnityEngine.RenderTexture target) => Step(stepDown, target, target.antiAliasing);
    static int Step(bool down, UnityEngine.RenderTexture target, int samples) =>
        down && samples > 2 && target.width * target.height > LargestFull ? samples / 2 : samples;

    /// The samples the next stage's game camera will draw with, asked before that camera exists. `kept` is the
    /// session's texture; its first stage makes it, always with smoothing, in a size that isn't known yet.
    internal static int NextStage(UnityEngine.RenderTexture kept, int chosen) =>
        kept == null ? chosen : Enabled ? Step(Mac, kept, chosen) : 1;
}
