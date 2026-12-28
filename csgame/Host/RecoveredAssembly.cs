#if RECOVERED_ALC
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

[assembly: InternalsVisibleTo("Recovered")]

namespace KatamariReroll.Host;

/// Opt-in release-plan proof (build with -p:RecoveredMode=alc): the recovered
/// game code is not compiled into this assembly. It is rebuilt from the
/// player's own Assembly-CSharp.dll (tools/recovered-rebuild/Rebuild) into
/// Recovered.dll and loaded here, when a host type that names a recovered
/// type is first used.
///
///   KATAMARI_RECOVERED_DLL   path of Recovered.dll (default: the setup build's
///                            game-data/code/Recovered.dll)
///   KATAMARI_REBUILD_FROM    a REROLL folder: rebuild Recovered.dll in-process
///                            first when it is missing (or always, with
///                            KATAMARI_REBUILD_FORCE=1), once the engine is up
static class RecoveredAssembly
{
    public static Assembly Loaded { get; private set; }

    /// A developer chose the DLL or its rebuild: the launcher doesn't judge it.
    public static bool Overridden => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KATAMARI_REBUILD_FROM"))
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KATAMARI_RECOVERED_DLL"));

    /// Loads Recovered.dll now, before its first use would.
    public static Assembly EnsureLoaded() =>
        Load(AssemblyLoadContext.GetLoadContext(typeof(RecoveredAssembly).Assembly) ?? AssemblyLoadContext.Default);

    // Runs when this assembly's module is first touched, which is when Godot
    // looks up the project's script types: before UnityHost's static state.
    // In an exported app that is while Godot asks this assembly for its entry
    // point, before GodotSharp has the engine's functions: a Godot call here
    // jumps to address 0.
    [ModuleInitializer]
    internal static void Initialize()
    {
        // The app's user folder was renamed (Platform/AppFolder.cs); move it
        // before anything reads saves, settings or game-data.
        try { KatamariReroll.Platform.AppFolder.MoveFromOldName(); }
        catch (Exception e) { Console.Error.WriteLine($"[user-data] couldn't move the old folder: {e.Message}"); }
        var context = AssemblyLoadContext.GetLoadContext(typeof(RecoveredAssembly).Assembly) ?? AssemblyLoadContext.Default;
        context.Resolving += (loadContext, name) =>
        {
            if (name.Name != "Recovered") return null;
            return Load(loadContext);
        };
    }

    /// The Resolving handler calls this when the game first needs its code, not
    /// before: until then the launcher (Host/Setup/Launcher.cs) may still build
    /// it (a first run) or replace it (an app update). Without a DLL the app ends.
    static Assembly Load(AssemblyLoadContext context)
    {
        if (Loaded != null) return Loaded;
        var path = Environment.GetEnvironmentVariable("KATAMARI_RECOVERED_DLL") ?? DefaultPath();
        var rerollDir = Environment.GetEnvironmentVariable("KATAMARI_REBUILD_FROM");
        if (!string.IsNullOrEmpty(rerollDir) && (!File.Exists(path) || Environment.GetEnvironmentVariable("KATAMARI_REBUILD_FORCE") == "1"))
            Rebuild(rerollDir, Path.GetDirectoryName(path));
        if (!File.Exists(path)) Quit($"{path} is missing; set KATAMARI_RECOVERED_DLL or KATAMARI_REBUILD_FROM");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Loaded = context.LoadFromAssemblyPath(Path.GetFullPath(path));
        Console.WriteLine($"[recovered] loaded {path} into '{context.Name}' in {watch.Elapsed.TotalMilliseconds:F0} ms (mvid {Loaded.ManifestModule.ModuleVersionId})");
        return Loaded;
    }

    /// Ends the app with a message. Not Environment.Exit off Windows: that runs the engine's own exit
    /// handlers under its running threads, which abort (a crash report instead of the message). Nothing
    /// of the game's is open yet.
    static void Quit(string message)
    {
        Console.Error.WriteLine("[recovered] " + message);
        Console.Error.Flush();
        Console.Out.Flush();
        if (!OperatingSystem.IsWindows()) ExitNow(3);
        Environment.Exit(3);
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")] static extern void ExitNow(int code);

    // Platform/GameDataFolder without touching Godot: this runs before the
    // engine has initialised the project's scripts.
    static string DefaultPath()
    {
        var root = Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        if (string.IsNullOrEmpty(root)) root = Path.Combine(KatamariReroll.Platform.AppFolder.Dir ?? "", "game-data");
        return Path.Combine(root, "code", "Recovered.dll");
    }

    /// What the setup build's code stage compiles with in this app.
    public static KatamariReroll.Import.GameImport.CodeInputs Inputs(string project)
    {
        var inputs = new KatamariReroll.Import.GameImport.CodeInputs
        {
            SourcesJson = ProjectFile(project, "recovered-sources.json"),
            EditListJson = ProjectFile(project, "patches/recovered.editlist.json"),
        };
        inputs.References.Add(AssemblyFile(typeof(RecoveredAssembly).Assembly, project));
        inputs.References.Add(AssemblyFile(typeof(Godot.GodotObject).Assembly, project));
        inputs.References.Add(AssemblyFile(typeof(ZstdSharp.Compressor).Assembly, project));
        return inputs;
    }

    static void Rebuild(string rerollDir, string outputDir)
    {
        // The port's own sources ship with the app; here they are read from the
        // project folder next to this build.
        var project = Environment.GetEnvironmentVariable("KATAMARI_PROJECT_DIR") ?? Directory.GetCurrentDirectory();
        var inputs = Inputs(project);
        var rebuilder = new KatamariReroll.Import.RecoveredBuild
        {
            RerollDir = rerollDir,
            OutputDir = outputDir,
            SourcesConfigJson = inputs.SourcesJson,
            EditListJson = inputs.EditListJson,
            References = inputs.References,
            Log = line => Console.WriteLine(line),
        };
        Console.WriteLine($"[recovered] rebuilding {outputDir} from {rerollDir} in-process");
        bool ok;
        try { ok = rebuilder.Run(); }
        catch (Exception error) { Console.Error.WriteLine(error); ok = false; }
        if (!ok)
        {
            // Never run on with half the game missing.
            Quit("rebuild failed; exiting");
        }
    }

    // The project folder in development; the exported pack (res://) in an
    // exported app, whose export filter includes these files.
    static string ProjectFile(string project, string relative)
    {
        var path = Path.Combine(project, relative);
        if (File.Exists(path)) return File.ReadAllText(path);
        var text = Godot.FileAccess.GetFileAsString("res://" + relative);
        if (string.IsNullOrEmpty(text)) throw new FileNotFoundException("not in the project or the app's pack: " + relative);
        return text;
    }

    // Godot loads the project assembly from memory, so its Location is empty;
    // reference the file in the build output, or in an exported app the
    // data_<project>_<platform> folder beside the executable.
    static string AssemblyFile(Assembly assembly, string project)
    {
        if (!string.IsNullOrEmpty(assembly.Location)) return assembly.Location;
        var name = assembly.GetName().Name + ".dll";
        var dirs = new System.Collections.Generic.List<string> { Path.Combine(project, ".godot/mono/temp/bin/Debug"), AppContext.BaseDirectory };
        var exeDir = Path.GetDirectoryName(Godot.OS.GetExecutablePath());
        if (Directory.Exists(exeDir)) dirs.AddRange(Directory.GetDirectories(exeDir, "data_*"));
        // macOS bundles: Contents/MacOS/<exe> with Contents/Resources/data_*.
        var resources = Path.Combine(exeDir ?? "", "..", "Resources");
        if (Directory.Exists(resources)) dirs.AddRange(Directory.GetDirectories(resources, "data_*"));
        foreach (var dir in dirs)
            if (File.Exists(Path.Combine(dir, name))) return Path.Combine(dir, name);
        throw new FileNotFoundException("no file for " + name);
    }
}
#endif
