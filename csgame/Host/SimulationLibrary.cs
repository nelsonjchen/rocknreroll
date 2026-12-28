using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// Points the original `[DllImport("PS2KatamariSimulation")]` declarations at
/// the simulation library, Cleanroll, so recovered code keeps its P/Invoke
/// surface. KATAMARI_SIM_LIBRARY names another build of it to load instead.
public static class SimulationLibrary
{
    public const string OriginalName = "PS2KatamariSimulation";
    const string EnvironmentOverride = "KATAMARI_SIM_LIBRARY";
    static readonly string LibraryFile =
        OperatingSystem.IsWindows() ? "cleanroll.dll" : OperatingSystem.IsMacOS() ? "libcleanroll.dylib" : "libcleanroll.so";

    static bool installed;
    static string resolvedPath;
    static bool overrideReported;

    public static string ResolvedPath => resolvedPath;
    public static bool TraceBindings;

    public static void Install()
    {
        if (installed) return;
        installed = true;
        NativeLibrary.SetDllImportResolver(typeof(SimulationLibrary).Assembly, Resolve);
#if RECOVERED_ALC
        // SimulationNativeMethods' imports live in the loaded Recovered.dll.
        NativeLibrary.SetDllImportResolver(RecoveredAssembly.EnsureLoaded(), Resolve);
#endif
    }

    /// Loads the simulation at startup, so a missing library fails with a message instead of a black
    /// screen at the first mission (the load would otherwise throw inside the mission-load coroutine).
    public static bool Probe(out string error)
    {
        error = null;
        try { Resolve(OriginalName, typeof(SimulationLibrary).Assembly, null); return true; }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException) { error = e.Message; return false; }
    }

    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != OriginalName) return IntPtr.Zero;
        if (TraceBindings) GD.Print($"[simulation-bind] {System.Environment.StackTrace}");
        if (OS.HasFeature("android"))
        {
            if (NativeLibrary.TryLoad(LibraryFile, assembly, searchPath, out var androidHandle))
            {
                resolvedPath = LibraryFile;
                GD.Print($"[simulation] loaded Android ARM64 {LibraryFile}");
                ReportMissingExports(androidHandle, assembly);
                return androidHandle;
            }
        }
        var explicitLibrary = System.Environment.GetEnvironmentVariable(EnvironmentOverride);
        string refused = null;  // the first file that is there but doesn't load, and why
        foreach (var candidate in Candidates())
        {
            if (candidate == null) continue;
            string problem = File.Exists(candidate) ? null : "no such file";
            IntPtr handle = IntPtr.Zero;
            if (problem == null)
            {
                try { handle = NativeLibrary.Load(candidate); }
                catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
                {
                    problem = e.Message;
                    refused ??= $"{candidate} did not load.\n\n{e.Message}";
                }
            }
            if (problem != null && candidate == explicitLibrary && !overrideReported)
            {
                overrideReported = true;  // each import resolves anew
                GD.PushError($"[simulation] {EnvironmentOverride} names {candidate}: {problem}");
            }
            if (handle != IntPtr.Zero)
            {
                resolvedPath = candidate;
                GD.Print($"[simulation] loaded {candidate}");
                ReportMissingExports(handle, assembly);
                return handle;
            }
        }
        throw new DllNotFoundException(refused ?? $"{LibraryFile} not found. If you downloaded the app, get it again. If you run it from source, build Cleanroll "
            + $"and copy the library into build/bin (docs/build-from-source.md, step 2), or set {EnvironmentOverride}.");
    }

    static string[] Candidates()
    {
        var executableDir = Path.GetDirectoryName(OS.GetExecutablePath());
        return new[]
        {
            System.Environment.GetEnvironmentVariable(EnvironmentOverride),
            // Exported app bundle: Contents/MacOS/<exe> next to Contents/Frameworks.
            Path.Combine(executableDir, "..", "Frameworks", LibraryFile),
            // Exported Windows or Linux build: the library beside the executable.
            Path.Combine(executableDir, LibraryFile),
            // Development checkout: csgame/ beside build/bin/.
            Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "build", "bin", LibraryFile),
        };
    }

    /// Lists every P/Invoke in the game and host that names the simulation
    /// library and reports the entry points the loaded library lacks, once,
    /// at load. A missing export otherwise only surfaces as repeated
    /// EntryPointNotFoundException wherever the game first calls it
    /// (2026-11-05: two private random-placement imports).
    static readonly System.Collections.Generic.HashSet<Assembly> exportsReported = new();

    static void ReportMissingExports(IntPtr handle, Assembly assembly)
    {
        if (!exportsReported.Add(assembly)) return;  // per assembly: the startup Probe scans the host's, RECOVERED_ALC's game imports live in Recovered.dll
        var missing = new System.Collections.Generic.SortedSet<string>();
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Type[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, t => t != null); }
        foreach (var type in types)
        foreach (var method in type.GetMethods(all))
        {
            var import = method.GetCustomAttribute<DllImportAttribute>();
            if (import == null || import.Value != OriginalName) continue;
            var entry = string.IsNullOrEmpty(import.EntryPoint) ? method.Name : import.EntryPoint;
            if (!NativeLibrary.TryGetExport(handle, entry, out _)) missing.Add($"{entry} ({type.Name})");
        }
        if (missing.Count > 0)
            GD.PushError($"[simulation] {resolvedPath} lacks {missing.Count} imported export(s): {string.Join(", ", missing)}");
    }

    const string MissionBytesVariable = "KATAMARI_SIM_MISSION_BYTES";

    [DllImport("libc", EntryPoint = "setenv")]
    static extern int SetEnv(string name, string value, int overwrite);

    /// The retail ABI passes the mission buffer to MonoInitStart without a
    /// length. Cleanroll reads the buffer's byte count from
    /// the process environment (its runner sets the same variable); other
    /// libraries ignore it. On Unix and Android .NET keeps its own copy of the
    /// environment, so call libc setenv directly; on Windows the managed call
    /// writes the real process environment that Cleanroll reads.
    public static void ProvideMissionByteCount(int length)
    {
        if (length <= 0) return;
        var value = length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows()) System.Environment.SetEnvironmentVariable(MissionBytesVariable, value);
        else SetEnv(MissionBytesVariable, value, 1);
    }
}
