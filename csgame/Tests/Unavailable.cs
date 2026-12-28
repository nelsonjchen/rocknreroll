using System;
using System.IO;
using System.Linq;

namespace KatamariReroll.Tests;

/// Until disposed, a file can't be opened, or a folder's contents can't be moved. On Windows another
/// program holds the file (or one inside the folder) open; elsewhere the permissions say so.
public sealed class Unavailable : IDisposable
{
    readonly string path;
    readonly FileStream held;
    readonly UnixFileMode mode;

    public Unavailable(string path)
    {
        this.path = path;
        bool folder = Directory.Exists(path);
        if (OperatingSystem.IsWindows())
        {
            var file = folder ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).First() : path;
            held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return;
        }
        mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, folder ? UnixFileMode.UserRead | UnixFileMode.UserExecute : UnixFileMode.None);
    }

    public void Dispose()
    {
        held?.Dispose();
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }
}
