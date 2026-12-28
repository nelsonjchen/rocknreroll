using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// REROLL's films decoded straight from the player's .usm files by the native
/// library (native/rerollcore/rerollcore_movie.cpp: the USM's MPEG-1 video
/// through pl_mpeg). Not thread-safe: one thread uses a decoder at a time.
public sealed unsafe class FilmDecoder : IDisposable
{
    const int AbiVersion = 1;
    static readonly bool available;
    static readonly delegate* unmanaged[Cdecl]<byte*, void*> open;
    static readonly delegate* unmanaged[Cdecl]<void*, int*, int*, double*, void> info;
    static readonly delegate* unmanaged[Cdecl]<void*, byte*, int, double*, int> decode;
    static readonly delegate* unmanaged[Cdecl]<void*, void> rewind;
    static readonly delegate* unmanaged[Cdecl]<void*, void> close;

    static FilmDecoder()
    {
        var tried = new System.Collections.Generic.List<string>();
        foreach (var candidate in Candidates(ProjectSettings.GlobalizePath("res://")))
        {
            if (candidate == null) continue;
            tried.Add(candidate);
            IntPtr handle = IntPtr.Zero;
            bool loaded = OS.HasFeature("android")
                ? NativeLibrary.TryLoad(candidate, typeof(FilmDecoder).Assembly, null, out handle)
                : File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out handle);
            if (!loaded) continue;
            if (!NativeLibrary.TryGetExport(handle, "rc_movie_abi_version", out var version)
                || ((delegate* unmanaged[Cdecl]<int>)version)() != AbiVersion)
            {
                GD.PushWarning($"[film] {candidate} has no film decoder of ABI {AbiVersion}");
                return;
            }
            open = (delegate* unmanaged[Cdecl]<byte*, void*>)NativeLibrary.GetExport(handle, "rc_movie_open");
            info = (delegate* unmanaged[Cdecl]<void*, int*, int*, double*, void>)NativeLibrary.GetExport(handle, "rc_movie_info");
            decode = (delegate* unmanaged[Cdecl]<void*, byte*, int, double*, int>)NativeLibrary.GetExport(handle, "rc_movie_decode");
            rewind = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(handle, "rc_movie_rewind");
            close = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(handle, "rc_movie_close");
            available = true;
            return;
        }
        GD.PushWarning("[film] librerollcore not found; films need it (tools/build_rerollcore.py). Tried: " + string.Join(", ", tried));
    }

    /// The native core's locations, then a development checkout's build/bin
    /// found above the Godot project (test projects can
    /// sit deeper than csgame/).
    internal static System.Collections.Generic.IEnumerable<string> Candidates(string project)
    {
        foreach (var candidate in NativeCore.Candidates()) yield return candidate;
        // An exported game has no project folder on disk: Godot gives "" for it.
        if (OS.HasFeature("android") || string.IsNullOrEmpty(project)) yield break;
        string file = OperatingSystem.IsMacOS() ? "librerollcore.dylib" : OperatingSystem.IsWindows() ? "rerollcore.dll" : "librerollcore.so";
        for (var dir = new DirectoryInfo(project); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "build", "bin", file);
            if (File.Exists(path)) { yield return path; yield break; }
        }
    }

    public static bool Available => available;

    void* handle;
    public readonly int Width, Height;
    public readonly double FrameRate;

    FilmDecoder(void* handle)
    {
        this.handle = handle;
        int w, h;
        double fps;
        info(handle, &w, &h, &fps);
        Width = w;
        Height = h;
        FrameRate = fps;
    }

    /// Null when the library is missing or the file has no MPEG-1 video.
    public static FilmDecoder Open(string usmPath)
    {
        if (!available) return null;
        if (OperatingSystem.IsWindows()) usmPath = LongPath(Path.GetFullPath(usmPath));
        var path = System.Text.Encoding.UTF8.GetBytes(usmPath + "\0");
        void* h;
        fixed (byte* p = path) h = open(p);
        return h == null ? null : new FilmDecoder(h);
    }

    /// A full Windows path as the C library can open it on every PC. From 260 characters on, Windows wants the \\?\ form
    /// unless the PC allows long paths, which it does not by default. .NET adds it by itself, so only the film failed there.
    internal static string LongPath(string full) =>
        full.Length < 260 || full.StartsWith(@"\\?\") || full.StartsWith(@"\\.\") ? full
        : full.StartsWith(@"\\") ? @"\\?\UNC\" + full[2..]
        : @"\\?\" + full;

    /// Next frame (presentation order) as top-first RGBA rows; alpha bytes
    /// are left as they were. 1 = frame, 0 = end, -1 = damaged file.
    public int Decode(byte[] rgba, out double time)
    {
        double t;
        int result;
        fixed (byte* p = rgba) result = decode(handle, p, Width * 4, &t);
        time = t;
        return result;
    }

    public void Rewind() => rewind(handle);

    public void Dispose()
    {
        if (handle != null) close(handle);
        handle = null;
    }
}
