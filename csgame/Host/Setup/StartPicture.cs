using Godot;

namespace KatamariReroll.Setup;

/// The start picture (project.godot, application/boot_splash), which Godot draws once, for the size the window opens at.
/// It stays until the first frame, and setup takes a moment to build that: in a window that has changed its size since,
/// it stood in a corner.
static class StartPicture
{
    /// Draws it again in the middle of the main window as it is now, if it still shows.
    internal static void Redraw()
    {
        // Drawn outside the frames, as Godot does it at the start. Only where it was tried: a Mac and Windows.
        if (!(OS.HasFeature("macos") || OS.HasFeature("windows")) || Engine.GetFramesDrawn() > 0) return;
        string path = Setting("image", "").AsString();
        if (path == "" || Image.LoadFromFile(path) is not { } picture || picture.IsEmpty()) return;
        RenderingServer.SetBootImageWithStretch(picture, Setting("bg_color", Colors.Black).AsColor(),
            (RenderingServer.SplashStretchMode)Setting("stretch_mode", (int)RenderingServer.SplashStretchMode.Keep).AsInt32(), Setting("use_filter", true).AsBool());
    }

    static Variant Setting(string name, Variant otherwise) => ProjectSettings.GetSetting("application/boot_splash/" + name, otherwise);
}
