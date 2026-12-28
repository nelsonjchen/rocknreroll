using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace KatamariReroll.Platform;

/// The app's own user folder (saves, settings, game-data), named by
/// csgame/project.godot's custom_user_dir_name. No Godot calls: the
/// recovered-code loader uses it before the engine has set up scripts.
public static class AppFolder
{
    public const string Name = "Rock and Reroll";

    /// The folder's name before the app became "Rock and Reroll for Katamari
    /// Damacy".
    public const string OldName = "KATAMARI DAMACY ROCK AND REROLL";

    /// The folder that holds per-app user folders: Application Support on
    /// macOS, %APPDATA% on Windows, XDG data on Linux. Null on Android, where
    /// the folder belongs to the package and has no name of its own.
    public static string Parent()
    {
        if (OperatingSystem.IsAndroid()) return null;
        if (OperatingSystem.IsMacOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
        // Godot's user:// on Windows is %APPDATA% read from the environment;
        // .NET's ApplicationData asks the shell instead and ignores the
        // variable. Read it the same way so saves, logs and game-data can never
        // land in two different folders.
        if (OperatingSystem.IsWindows())
            return WindowsParent(Environment.GetEnvironmentVariable("APPDATA"),
                () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return string.IsNullOrEmpty(xdg)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share") : xdg;
    }

    /// %APPDATA% when set (as Godot reads it), else the shell's Roaming folder.
    /// No file-system calls, so the setup contract can check it on any host.
    public static string WindowsParent(string appDataVariable, Func<string> shellFolder) =>
        string.IsNullOrWhiteSpace(appDataVariable) ? shellFolder() : appDataVariable;

    public static string Dir => Parent() is { } parent ? Path.Combine(parent, Name) : null;

    /// Moves everything from the old-named folder into the new one, once.
    /// Godot may already have made the new folder (for its logs) by now, so
    /// each entry moves on its own and an entry the new folder already has
    /// stays where it is. The old folder is removed only when it ends up empty.
    public static void MoveFromOldName() => MoveContents(
        Parent() is { } parent ? Path.Combine(parent, OldName) : null,
        Dir);

    // Runs when Godot loads this assembly, before any script reads saves,
    // settings or game-data (dev builds included; Host/RecoveredAssembly.cs
    // also calls it, which is harmless: the second call finds nothing).
    [ModuleInitializer]
    internal static void MoveAtStartup()
    {
        try { MoveFromOldName(); }
        catch (Exception e) { Console.Error.WriteLine($"[user-data] couldn't move the old folder: {e.Message}"); }
    }

    /// Separate from MoveFromOldName so a test can run it on scratch folders.
    /// reroll/ (saves and settings) goes first, and each entry moves on its
    /// own: one that fails (game-data that can't be moved, say) is reported and
    /// the rest still move, so the game never starts on an empty folder while
    /// the player's saves wait behind something else. A folder both sides have
    /// is merged; a file both sides have stays in the old folder, which then
    /// isn't removed, except an old log, which moves in under another name
    /// (Godot has always opened the new folder's logs/godot.log by now).
    /// A Save folder moves whole, never file by file: REROLL keeps every slot's
    /// checksum in systemData, so a slot without its own systemData would be
    /// reported damaged and wiped.
    public static int MoveContents(string from, string to)
    {
        if (to != null) FinishSaveSwaps(to);
        if (from == null || to == null || !Directory.Exists(from)) return 0;
        int moved = Merge(from, to);
        if (Directory.Exists(from)) Console.WriteLine($"[user-data] left in {from}: files the new folder already had, or that couldn't be moved");
        if (moved > 0) Console.WriteLine($"[user-data] moved {moved} entries from {from} to {to}");
        return moved;
    }

    static int Merge(string from, string to)
    {
        Directory.CreateDirectory(to);
        int moved = 0;
        var entries = new List<string>(Directory.EnumerateFileSystemEntries(from));
        entries.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
        foreach (var entry in entries)
        {
            try { moved += MoveEntry(entry, Path.Combine(to, Path.GetFileName(entry))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"[user-data] couldn't move {entry}: {e.Message}");
            }
        }
        using (var left = Directory.EnumerateFileSystemEntries(from).GetEnumerator())
            if (!left.MoveNext()) Directory.Delete(from);
        return moved;
    }

    // The game's root (saves, settings) before everything else.
    static int Rank(string entry) => Path.GetFileName(entry) == "reroll" ? 0 : 1;

    static int MoveEntry(string entry, string target)
    {
        bool isDir = Directory.Exists(entry);
        if (isDir && Directory.Exists(target) && IsSaveSet(entry)) return MoveSaveSet(entry, target);
        if (isDir && Directory.Exists(target)) return Merge(entry, target);
        if (File.Exists(target) || Directory.Exists(target))
        {
            if (isDir || Path.GetFileName(Path.GetDirectoryName(entry)) != "logs") return 0;
            // An old log the new folder already has a file of that name for: "godot (old folder).log",
            // then "(old folder 2)" and so on, so a later run (an older build used again) still empties the folder.
            var dir = Path.GetDirectoryName(target);
            var stem = Path.GetFileNameWithoutExtension(entry);
            var ext = Path.GetExtension(entry);
            target = Path.Combine(dir, stem + " (old folder)" + ext);
            for (int n = 2; File.Exists(target) || Directory.Exists(target); n++)
                target = Path.Combine(dir, $"{stem} (old folder {n}){ext}");
        }
        if (isDir) Directory.Move(entry, target);
        else File.Move(entry, target);
        return 1;
    }

    /// Both folders have a Save folder. One with saves of its own stays, and the
    /// old one is left where it is with a warning. One without slots (a fresh
    /// start's systemData) is replaced: first the old Save folder moves to
    /// Save.moving beside it (the step that can fail, a file held open on
    /// Windows, while nothing has changed yet), then the new one is put aside
    /// as Save.before-move and Save.moving takes its name. A failure in the
    /// last two steps is rolled back (both folders as they were); a crash
    /// between them is finished by FinishSaveSwaps at the next launch.
    static int MoveSaveSet(string entry, string target)
    {
        if (HasSlots(target))
        {
            Console.Error.WriteLine($"[user-data] saves left in {entry}: {target} has saves of its own");
            return 0;
        }
        var moving = target + ".moving";
        if (Directory.Exists(moving) || File.Exists(moving))
        {
            Console.Error.WriteLine($"[user-data] saves left in {entry}: {moving} is in the way");
            return 0;
        }
        Directory.Move(entry, moving);
        try { Swap(moving, target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Back to the old folder: this launch changed nothing, the next one tries again.
            try { Directory.Move(moving, entry); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
            throw;
        }
        Console.WriteLine($"[user-data] moved the saves from {entry}");
        return 1;
    }

    // Save.moving (the old saves, already in the new folder) replaces Save,
    // which is put aside as Save.before-move unless it is missing.
    static void Swap(string moving, string target)
    {
        string aside = null;
        if (Directory.Exists(target))
        {
            aside = target + ".before-move";
            for (int n = 2; Directory.Exists(aside) || File.Exists(aside); n++) aside = target + ".before-move-" + n;
            Directory.Move(target, aside);
        }
        try { Directory.Move(moving, target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (aside != null) Directory.Move(aside, target);
            Console.Error.WriteLine($"[user-data] couldn't move {moving} to {target}: {e.Message}");
            throw;
        }
        if (aside != null) Console.WriteLine($"[user-data] the new folder's own systemData is in {aside}");
    }

    /// A launch that stopped between MoveSaveSet's renames left the old saves
    /// in Save.moving: finish the swap (over a Save folder without slots).
    static void FinishSaveSwaps(string to)
    {
        var games = Path.Combine(to, "reroll", "Saved", "SaveGames");
        if (!Directory.Exists(games)) return;
        foreach (var account in Directory.EnumerateDirectories(games))
        {
            var moving = Path.Combine(account, "Save.moving");
            if (!Directory.Exists(moving)) continue;
            var target = Path.Combine(account, "Save");
            try
            {
                if (Directory.Exists(target) && HasSlots(target))
                    Console.Error.WriteLine($"[user-data] saves left in {moving}: {target} has saves of its own");
                else Swap(moving, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"[user-data] couldn't finish moving {moving}: {e.Message}");
            }
        }
    }

    // REROLL's slot files: saveDataONE, saveDataTWO, saveDataTHREE (not their .bak or .tmp).
    static readonly string[] SlotNames = { "saveDataONE", "saveDataTWO", "saveDataTHREE" };
    // Lists the folder, where File.Exists says no for one that can't be looked into: that throws, and nothing moves.
    static bool HasSlots(string dir) => Directory.EnumerateFiles(dir).Any(file => SlotNames.Contains(Path.GetFileName(file)));

    // REROLL's save folder (reroll/Saved/SaveGames/<account>/Save) holding saves.
    static bool IsSaveSet(string dir) =>
        Path.GetFileName(dir) == "Save"
        && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(dir))) == "SaveGames"
        && (File.Exists(Path.Combine(dir, "systemData")) || HasSlots(dir));
}
