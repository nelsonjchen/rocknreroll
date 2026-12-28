using System;
using System.IO;
using Godot;

namespace KatamariReroll.Host;

/// One running game per user folder. A second one, opened by mistake, would go on with the game it
/// loaded and save it over what the first saved since. It says so and quits before it reads a save.
/// The lock is a file beside settings.json, held open for as long as the game runs; the system lets
/// go of it when the game quits, crashes or is killed.
static class OneGame
{
    internal const string FileName = ".running.lock";
    // The game just quit may still be finishing its last writes.
    const int Patience = 3000;

    static FileStream held;

    /// At the first scene, when the user folder is settled. False when this game is quitting.
    internal static bool Start()
    {
        // Phones run one copy by themselves; test runs may share a folder.
        if (BackgroundPause.RunsInBackground(LaunchArgs.Get()) || DebugProgress.Enabled) return true;
        if (Hold(UnityEngine.Application.persistentDataPath, Patience)) return true;
        UnityHost.Instance.SetProcess(false); // no script runs any more
        Refuse();
        return false;
    }

    static void Refuse()
    {
        GD.PrintErr("[one-game] already open: this copy quits");
        if (DisplayServer.GetName() != "headless")
            OS.Alert("Rock and Reroll is already open. Quit that one first: two open copies would save over each other's game.", "Rock and Reroll");
        ((SceneTree)Engine.GetMainLoop()).Quit(1);
    }

    /// The launcher, about to open setup: its build takes minutes and replaces the files that the open game reads.
    /// False when this copy is quitting.
    internal static bool StartSetup()
    {
        if (!OpenElsewhere(Patience)) return true;
        Refuse();
        return false;
    }

    /// Another running game has this player's folder, now and for `patience` ms. This copy doesn't take it.
    internal static bool OpenElsewhere(int patience) =>
        !BackgroundPause.RunsInBackground(LaunchArgs.Get()) && !DebugProgress.Enabled && OpenElsewhere(Path.Combine(OS.GetUserDataDir(), "reroll"), patience);

    internal static bool OpenElsewhere(string folder, int patience)
    {
        if (held != null || !Directory.Exists(folder)) return false;
        bool free = Hold(folder, patience);
        held?.Dispose();
        held = null;
        return !free;
    }

    /// False only when another running game has the folder. Any other trouble with the file doesn't stop the player.
    internal static bool Hold(string folder, int patience)
    {
        for (long giveUp = System.Environment.TickCount64 + patience; ; System.Threading.Thread.Sleep(100))
            try
            {
                held = Open(folder);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                bool inUse = e is IOException io && InUse(io);
                if ((inUse || OperatingSystem.IsWindows()) && System.Environment.TickCount64 < giveUp) continue;
                if (inUse) return false;
                GD.PushWarning($"[one-game] could not tell whether another copy is open. {e.Message}");
                return true;
            }
    }

    /// Throws when it is held, or can't be opened. On Windows any program reading the file (a virus scan, a sync)
    /// would refuse an exclusive open, so there the game shares the file and locks a byte of it, as only it does.
    internal static FileStream Open(string folder)
    {
        var file = new FileStream(Path.Combine(folder, FileName), FileMode.OpenOrCreate, System.IO.FileAccess.Write, OperatingSystem.IsWindows() ? FileShare.ReadWrite | FileShare.Delete : FileShare.None);
        if (OperatingSystem.IsWindows())
            try { file.Lock(0, 1); }
            catch { file.Dispose(); throw; }
        return file;
    }

    /// Windows' lock violation, or EWOULDBLOCK (macOS 35, Linux 11).
    static bool InUse(IOException e) => (e.HResult & 0xFFFF) == (OperatingSystem.IsWindows() ? 33 : OperatingSystem.IsMacOS() ? 35 : 11);
}
