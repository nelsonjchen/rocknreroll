using System;
using System.IO;
using System.Threading;

namespace KatamariReroll.Platform;

/// Renames and folder deletes that ride out a brief lock. On Windows, a rename over an existing
/// file fails while another process (antivirus, the search indexer) has it
/// open for a moment, so a save or settings write would be lost to a scan.
/// So does moving or deleting a folder with such a file in it.
/// Retries only those transient failures (IOException and
/// UnauthorizedAccessException, not a missing file or folder), backing off
/// from 30 ms and doubling, about two seconds in all, then lets the last
/// failure through. Measured on Windows (2026-12-10): a scan-length lock of
/// ~1 s outlasted the old 4 x 30 ms (~100 ms) window and lost the save.
/// The wait only happens while a file is actually locked.
/// No Godot calls: the importer and setup app compile it too.
public static class FileRetry
{
    public const int Tries = 7;     // waits 30+60+120+240+480+960 ms
    public const int DelayMs = 30;  // the first wait; each next one doubles

    /// File.Move(source, destination, overwrite: true), retried.
    public static void Move(string source, string destination, int tries = Tries) =>
        Run(() => File.Move(source, destination, overwrite: true), tries);

    /// Deletes a folder, if it is there, retried.
    public static void DeleteFolder(string folder) =>
        Run(() => { if (Directory.Exists(folder)) Directory.Delete(folder, true); });

    /// The same for one that isn't needed any more: if it can't be deleted it is left, and the log says so.
    public static void ClearFolder(string folder, Action<string> log)
    {
        try { DeleteFolder(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"Left {folder}: {e.Message}"); }
    }

    /// Runs `action`, retrying transient file-system failures.
    public static void Run(Action action, int tries = Tries, int delayMs = DelayMs)
    {
        int wait = delayMs;
        for (int attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception e) when (attempt < tries && IsTransient(e))
            {
                Thread.Sleep(wait);
                wait *= 2;
            }
        }
    }

    /// Locked in Finder (Get Info), or read-only in Windows' Properties: it opens, but can't be replaced.
    public static bool IsLocked(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        // EPERM. Wrong permissions are EACCES, and don't stop a file from being replaced.
        catch (UnauthorizedAccessException e) { return e.InnerException is IOException { HResult: 1 }; }
        catch (IOException) { return false; }
    }

    public static void RefuseLocked(string path)
    {
        if (IsLocked(path)) throw new UnauthorizedAccessException($"The file is locked: {path}");
    }

    /// A missing file or folder won't appear by waiting (and a shared temp
    /// file another writer renamed away must stay a failure).
    static bool IsTransient(Exception e) =>
        e is UnauthorizedAccessException ||
        (e is IOException && e is not FileNotFoundException && e is not DirectoryNotFoundException);
}
