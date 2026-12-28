using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// The port's native gameplay-core library (native/rerollcore, built by
/// tools/build_rerollcore.py): per-frame kernels over typed rows, called
/// through a C ABI. Today it runs the ray query's candidate scan and mesh
/// tests, most of GameManager.Update's time (REROLL's see-through check casts
/// 8 rays a frame against every stage object and prop).
///
/// On by default when the library loads. `--no-native-gm` keeps the C# path
/// (the regression reference). `--verify-native-gm` (debug/test) runs both
/// and compares every ray bit for bit.
public static unsafe class NativeCore
{
    const string LibraryName = "rerollcore";
    const int AbiVersion = 1;

    /// The native kernels run (library loaded, ABI matched, not opted out).
    public static readonly bool Enabled;
    /// Debug/test: also run the C# reference for every native query and compare.
    public static readonly bool Verify;
    public static readonly string LoadedPath;
    // A diagnostic reader must not initialize NativeCore on application exit.
    internal static class Diagnostics { internal static string LoadedPath; }

    static readonly delegate* unmanaged[Cdecl]<void*, int, float*, float*, float, int, void*, int> raycast;

    static NativeCore()
    {
        var args = LaunchArgs.Get();
        if (Array.IndexOf(args, "--no-native-gm") >= 0)
        {
            GD.Print("[native-gm] off (--no-native-gm): C# ray queries");
            return;
        }
        foreach (var candidate in Candidates())
        {
            if (candidate == null) continue;
            IntPtr handle = IntPtr.Zero;
            bool loaded = OS.HasFeature("android")
                ? NativeLibrary.TryLoad(candidate, typeof(NativeCore).Assembly, null, out handle)
                : File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out handle);
            if (!loaded) continue;
            if (!NativeLibrary.TryGetExport(handle, "rc_abi_version", out var versionExport)
                || ((delegate* unmanaged[Cdecl]<int>)versionExport)() != AbiVersion
                || !NativeLibrary.TryGetExport(handle, "rc_raycast", out var raycastExport))
            {
                GD.PushWarning($"[native-gm] {candidate} has a different ABI; using C# ray queries");
                return;
            }
            raycast = (delegate* unmanaged[Cdecl]<void*, int, float*, float*, float, int, void*, int>)raycastExport;
            Diagnostics.LoadedPath = LoadedPath = candidate;
            Enabled = true;
            Verify = Array.IndexOf(args, "--verify-native-gm") >= 0;
            GD.Print($"[native-gm] loaded {candidate}{(Verify ? " (verify: C# reference runs too)" : "")}");
            return;
        }
        GD.PushWarning("[native-gm] librerollcore not found; using C# ray queries (build it with tools/build_rerollcore.py)");
    }

    internal static string[] Candidates()
    {
        if (OS.HasFeature("android")) return new[] { $"lib{LibraryName}.so" };
        string file = OperatingSystem.IsMacOS() ? $"lib{LibraryName}.dylib" : OperatingSystem.IsWindows() ? $"{LibraryName}.dll" : $"lib{LibraryName}.so";
        var executableDir = Path.GetDirectoryName(OS.GetExecutablePath());
        return new[]
        {
            System.Environment.GetEnvironmentVariable("KATAMARI_REROLLCORE_LIBRARY"),
            // Exported app bundle: Contents/MacOS/<exe> next to Contents/Frameworks.
            Path.Combine(executableDir, "..", "Frameworks", file),
            Path.Combine(executableDir, file),
            // Development checkout: csgame/ beside build/bin/.
            Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "build", "bin", file),
        };
    }

    /// Row kinds (native/rerollcore/rerollcore.cpp).
    public const int KindManagedAlways = 0, KindManagedAfterSlab = 1, KindMesh = 2, KindNever = 3;
    /// Event kinds.
    public const int EventManaged = 0, EventMeshHit = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Row
    {
        public UnityEngine.Vector3 min, max;
        /// World-to-local, row-major 3x4.
        public fixed float m[12];
        public int kind, pad;
        public void* mesh;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public int index, kind;
        public float u;
        public int triangle;
    }

    /// One ray over `count` rows; at most one event per row, in row order.
    public static int Raycast(Row* rows, int count, UnityEngine.Vector3 origin, UnityEngine.Vector3 dir, float length, bool backfaces, Event* events)
        => raycast(rows, count, (float*)&origin, (float*)&dir, length, backfaces ? 1 : 0, events);
}
