using System;
using System.IO;

namespace KatamariReroll.Host;

/// REROLL's own settings files (Setting/input.setting, Setting/quality.setting),
/// written through FileManager.Write and read once by AppStart.
///
/// REROLL opened them with FileMode.OpenOrCreate and wrote from the start
/// without truncating, so a shorter save (a controller list that shrank, a
/// key with fewer digits) left the old file's tail behind, and a crash part
/// way left a mix. Either fails to decrypt or parse, and LoadSetting throws
/// inside AppStart's coroutine, which then ends: Title2 never loads.
/// - Replace: the file is written to a temporary file, flushed and renamed.
/// - Load: a settings file that can't be read leaves the defaults in place
///   (the next save replaces it) instead of stopping the launch.
public static class SettingFiles
{
    public static void Replace(string path, byte[] data, int offset, int length)
    {
        // One the player locked: refused at once, without FileRetry's wait.
        Platform.FileRetry.RefuseLocked(path);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            stream.Write(data, offset, length);
            stream.Flush(flushToDisk: true);
        }
        Platform.FileRetry.Move(temp, path);
    }

    /// FileManager.Write with seek 0: replaces the whole file. An IOException, or a
    /// read-only or locked file, fails the save and is logged as REROLL did.
    public static bool TryReplace(string path, byte[] data, int offset, int length)
    {
        try
        {
            Replace(path, data, offset, length);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UnityEngine.Debug.Log("FilesManager:" + e);
            return false;
        }
    }

    /// FileManager.Write, which makes the file's folder first. REROLL's page (the bird's options, Display Settings)
    /// didn't close when that failed (a full disk, a protected folder): in Chef's choice the save fails like any other.
    public static bool HasFolder(Action make)
    {
        try { make(); return true; }
        catch (Exception e) when (RerollFixes.On && e is (IOException or UnauthorizedAccessException))
        {
            UnityEngine.Debug.Log("FilesManager:" + e);
            return false;
        }
    }

    /// The window is closing. REROLL saves the keys and pads only when the bird's options are left, and the display
    /// settings when their page is, so closing the game on one of them lost what was changed there.
    internal static void KeepOpenScreens()
    {
        if (!RerollFixes.On) return;
        SaveFlow.KeepKeys();
        try
        {
            if (UnityEngine.Object.FindObjectOfType<QualityManager>() != null) MacFullScreen.SaveRows();
        }
        catch (Exception e) { Godot.GD.PushWarning($"[settings] Could not save while closing. {e.Message}"); }
    }

    /// REROLL toggled the window to full screen and back at start-up; the port's
    /// window service applies the mode itself, so AppStart only refreshes.
    public static bool ToggleFullScreenAtStart => false;

    public static void Load(Action load, string name)
    {
        try { Platform.FileRetry.Run(load); } // another program may read it for a moment
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning($"[settings] {name} unreadable, using the defaults until it is saved again: {e.Message}");
        }
        if (name == "quality.setting") MacFullScreen.Loaded();
    }
}
