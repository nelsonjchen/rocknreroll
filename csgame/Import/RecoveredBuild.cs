using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace KatamariReroll.Import;

/// Rebuilds REROLL's game code as Recovered.dll from the player's own
/// Assembly-CSharp.dll, entirely in-process: hash check, ICSharpCode.Decompiler
/// project decompile (the settings of ilspycmd 8.2.0.7535 `-p`), source
/// selection (csgame/recovered-sources.json), the hash-anchored edit list
/// (csgame/patches/recovered.editlist.json, made from recovered.patch by
/// tools/patch_editlist.py) and a Roslyn compile. The decompiled source
/// never ships: the edit list carries hashes and the lines the port puts in, some
/// of which repeat most of the line they replace.
public sealed class RecoveredBuild
{
    /// SHA-256 of the Assembly-CSharp.dll the patch was made against.
    public const string KnownAssemblyHash = "b8e181cf130b6fddb3670f03af6c15ecf8bc2e22689ea6ccc9624dee1c4de03b";
    public const string AssemblyName = "Recovered";

    public string RerollDir;          // folder containing katamari_Data
    public string OutputDir;          // scratch data folder
    public string SourcesConfigJson;  // contents of csgame/recovered-sources.json
    public string EditListJson;       // contents of csgame/patches/recovered.editlist.json
    public List<string> References = new(); // host assembly, GodotSharp, ZstdSharp
    public string RuntimeDirectory;   // folder with System.Runtime.dll etc. (default: this process's runtime)
    public bool AllowUnknownHash;
    /// Whether a running game keeps its Recovered.dll from being replaced. The first-run contract sets it.
    internal bool Windows = OperatingSystem.IsWindows();
    /// Opens an output file. The first-run contract fills the disk with it.
    internal Func<string, Stream> Create = File.Create;
    /// Dev-side bootstrap only: emit a metadata-only reference assembly (no
    /// method bodies) so the split host can be compiled against it.
    public bool MetadataOnly;
    public Action<string> Log = Console.WriteLine;

    public readonly Dictionary<string, object> Report = new();
    readonly Stopwatch total = new();

    public string DecompiledDir => Path.Combine(OutputDir, "decompiled");
    public string PatchedDir => Path.Combine(OutputDir, "patched");
    public string DllPath => Path.Combine(OutputDir, AssemblyName + ".dll");

    public bool Run()
    {
        total.Start();
        var managed = Path.Combine(RerollDir, "katamari_Data", "Managed");
        var input = Path.Combine(managed, "Assembly-CSharp.dll");
        Report["decompiler"] = typeof(WholeProjectDecompiler).Assembly.GetName().Version?.ToString();
        Report["roslyn"] = typeof(CSharpCompilation).Assembly.GetName().Version?.ToString();
        Report["runtime"] = Environment.Version.ToString();

        // 1. Hash check.
        var hash = Stage("hash", () => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input))).ToLowerInvariant());
        Report["assembly_sha256"] = hash;
        if (hash != KnownAssemblyHash)
        {
            Log($"Assembly-CSharp.dll hash {hash} is not the known REROLL build {KnownAssemblyHash}");
            if (!AllowUnknownHash) return false;
        }

        // 2. Decompile (all types, one file per type, exactly as ilspycmd -p).
        // Only this tool's own outputs are replaced.
        foreach (var dir in new[] { DecompiledDir, PatchedDir }) Platform.FileRetry.DeleteFolder(dir);
        Directory.CreateDirectory(DecompiledDir);
        Stage("decompile", () =>
        {
            // The decompiler names variables with the culture's small letters.
            var culture = CultureInfo.CurrentCulture;
            try { CultureInfo.CurrentCulture = CultureInfo.InvariantCulture; Decompile(input, DecompiledDir); }
            finally { CultureInfo.CurrentCulture = culture; }
            return 0;
        });
        Report["decompiled_files"] = Directory.GetFiles(DecompiledDir, "*.cs", SearchOption.AllDirectories).Length;

        // 3. Select + patch.
        var selected = Stage("select", () => SelectFiles(DecompiledDir, SourcesConfigJson));
        Report["selected_files"] = selected.Count;
        var sources = Stage("patch", () => ApplyPatch(selected));
        Report["patched_files"] = sources.Count(s => s.Value.patched);

        // 4. Compile.
        var ok = Stage("compile", () => Compile(sources));
        Report["dll_bytes"] = ok ? new FileInfo(DllPath).Length : 0;
        Report["total_seconds"] = Math.Round(total.Elapsed.TotalSeconds, 2);
        Report["peak_working_set_mb"] = peakWorkingSet / (1024 * 1024);
        Report["output_disk_bytes"] = DirectoryBytes(OutputDir);
        File.WriteAllText(Path.Combine(OutputDir, "rebuild.json"),
            JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
        return ok;
    }

    long peakWorkingSet;

    T Stage<T>(string name, Func<T> work)
    {
        var watch = Stopwatch.StartNew();
        // macOS reports no PeakWorkingSet64, so sample the working set.
        using var sampler = new System.Threading.Timer(_ => peakWorkingSet = Math.Max(peakWorkingSet, Environment.WorkingSet), null, 0, 50);
        var result = work();
        peakWorkingSet = Math.Max(peakWorkingSet, Environment.WorkingSet);
        Report[name + "_seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 2);
        Log($"[rebuild] {name}: {watch.Elapsed.TotalSeconds:F2} s, working set {Environment.WorkingSet / (1024 * 1024)} MB");
        return result;
    }

    /// Mirrors ilspycmd 8.2.0.7535 DecompileAsProject with default options:
    /// DecompilerSettings(LanguageVersion.Latest) { ThrowOnAssemblyResolveErrors
    /// = false, RemoveDeadCode = false, RemoveDeadStores = false,
    /// UseSdkStyleProjectFormat = CanUseSdkStyleProjectFormat(module),
    /// UseNestedDirectoriesForNamespaces = false } and a UniversalAssemblyResolver
    /// rooted at the input with no extra search directories.
    static void Decompile(string input, string targetDirectory)
    {
        var module = new PEFile(input);
        var resolver = new UniversalAssemblyResolver(input, false, module.Metadata.DetectTargetFrameworkId());
        var settings = new DecompilerSettings(ICSharpCode.Decompiler.CSharp.LanguageVersion.Latest)
        {
            ThrowOnAssemblyResolveErrors = false,
            RemoveDeadCode = false,
            RemoveDeadStores = false,
            UseSdkStyleProjectFormat = WholeProjectDecompiler.CanUseSdkStyleProjectFormat(module),
            UseNestedDirectoriesForNamespaces = false,
        };
        var decompiler = new WholeProjectDecompiler(settings, resolver, resolver, null);
        var projectFile = Path.Combine(targetDirectory, "Assembly-CSharp.csproj");
        using var writer = new StreamWriter(File.OpenWrite(projectFile));
        decompiler.DecompileProject(module, targetDirectory, writer);
    }

    /// The .cs files csgame/recovered-sources.json selects: its include folders, without its excludes.
    public static List<string> SelectFiles(string root, string configJson)
    {
        using var config = JsonDocument.Parse(configJson);
        var excludes = config.RootElement.GetProperty("exclude").EnumerateArray().Select(e => e.GetString()).ToList();
        var files = new List<string>();
        foreach (var entry in config.RootElement.GetProperty("include").EnumerateArray())
        {
            var dir = entry.GetProperty("dir").GetString();
            var recursive = entry.TryGetProperty("recursive", out var r) && r.GetBoolean();
            HashSet<string> only = entry.TryGetProperty("only", out var o) ? o.EnumerateArray().Select(e => e.GetString()).ToHashSet() : null;
            var baseDir = dir == "." ? root : Path.Combine(root, dir);
            if (!Directory.Exists(baseDir)) continue;
            foreach (var path in Directory.GetFiles(baseDir, "*.cs", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (excludes.Any(x => relative == x || relative.StartsWith(x.TrimEnd('/') + "/", StringComparison.Ordinal))) continue;
                if (only != null && !only.Contains(Path.GetFileName(path))) continue;
                files.Add(relative);
            }
        }
        return files;
    }

    Dictionary<string, (string text, bool patched)> ApplyPatch(List<string> selected)
    {
        var sources = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        foreach (var relative in selected)
            sources[relative] = (EditList.ToLf(Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(DecompiledDir, relative)))), false);
        var patched = EditList.Apply(EditListJson, sources.ToDictionary(s => s.Key, s => s.Value.Item1, StringComparer.Ordinal));
        foreach (var (relative, text) in patched)
            if (text != sources[relative].Item1) sources[relative] = (text, true);
        foreach (var (relative, (text, _)) in sources)
        {
            var target = Path.Combine(PatchedDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllText(target, text, new UTF8Encoding(false));
        }
        return sources;
    }

    // csgame/KatamariReroll.csproj NoWarn list (decompiled code warnings).
    static readonly string[] NoWarn =
        { "CS0649", "CS0067", "CS0169", "CS0414", "CS0108", "CS0114", "CS0162", "CS0168", "CS0219", "CS0618", "CS0612", "CS0672", "SYSLIB0050", "SYSLIB0022", "CS1701", "CS1702" };

    // Authored, not recovered: lets the host see internal recovered types and
    // the recovered code see host internals (the monolithic build had both).
    const string AssemblyAttributes =
        "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"KatamariReroll\")]\n" +
        "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\n";

    bool Compile(Dictionary<string, (string text, bool patched)> sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.None);
        var trees = sources.OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => CSharpSyntaxTree.ParseText(s.Value.text, parse, Path.Combine("Recovered", s.Key), Encoding.UTF8))
            .Append(CSharpSyntaxTree.ParseText(AssemblyAttributes, parse, "Recovered/RecoveredAssemblyInfo.cs", Encoding.UTF8))
            .ToList();
        var runtimeDir = RuntimeDirectory ?? Path.GetDirectoryName(typeof(object).Assembly.Location);
        var metadata = Directory.GetFiles(runtimeDir, "*.dll")
            .Where(IsManagedAssembly)
            .Concat(References)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release,
                allowUnsafe: true,
                nullableContextOptions: NullableContextOptions.Disable,
                deterministic: true)
            .WithSpecificDiagnosticOptions(NoWarn.ToDictionary(id => id, _ => ReportDiagnostic.Suppress));
        var compilation = CSharpCompilation.Create(AssemblyName, trees, metadata, options);
        // Written beside and renamed over the old files. A running game may have
        // the old Recovered.dll open: macOS replaces it all the same, Windows refuses.
        var dllTemp = DllPath + ".new";
        var pdbPath = Path.ChangeExtension(DllPath, ".pdb");
        var pdbTemp = pdbPath + ".new";
        // Compiled in memory (1.5 MB): Emit makes a compile error of a disk that is full, instead of passing on what stopped it.
        var dll = new MemoryStream();
        var pdb = MetadataOnly ? null : new MemoryStream();
        var emit = MetadataOnly
            ? new EmitOptions(metadataOnly: true, includePrivateMembers: true)
            : new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb);
        var result = compilation.Emit(dll, pdb, options: emit);
        var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var warnings = result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
        Report["compile_errors"] = errors.Count;
        Report["compile_warnings"] = warnings;
        foreach (var error in errors.Take(40)) Log("[rebuild] " + error);
        if (!result.Success) return false;
        try
        {
            Write(dll, dllTemp);
            if (pdb != null) Write(pdb, pdbTemp);
        }
        catch
        {
            File.Delete(dllTemp);
            File.Delete(pdbTemp);
            throw;
        }
        try { Platform.FileRetry.Move(dllTemp, DllPath); }
        catch (Exception e) when (Windows && e is IOException or UnauthorizedAccessException)
        {
            File.Delete(dllTemp);
            if (pdb != null) File.Delete(pdbTemp);
            throw new InvalidOperationException("the game's code is in use. If Rock and Reroll is already open, quit it, then try again.", e);
        }
        if (pdb != null) Platform.FileRetry.Move(pdbTemp, pdbPath);
        return true;
    }

    void Write(MemoryStream from, string path)
    {
        using var file = Create(path);
        from.WriteTo(file);
        if (file is FileStream disk) disk.Flush(true); // before the rename
    }

    static bool IsManagedAssembly(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            return pe.HasMetadata && pe.GetMetadataReader().IsAssembly;
        }
        catch { return false; }
    }

    static long DirectoryBytes(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
}

/// The hash-anchored edit list (format rocknreroll-editlist/1), the C# form of
/// tools/patch_editlist.py `apply`. Each edit names original lines by number
/// and SHA-256 only; the list also pins each edited file's SHA-256, so any
/// other REROLL build or decompiler is refused before anything is written.
public static class EditList
{
    public const string Format = "rocknreroll-editlist/1";

    /// The decompiled text isn't what the list was made for.
    public sealed class MismatchException(string message) : Exception(message);

    static string Digest(IEnumerable<string> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(line).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    /// The decompiler writes the platform's line ending (CRLF on Windows); the
    /// pins and edits are taken over LF text.
    internal static string ToLf(string text) => text.Contains('\r') ? text.Replace("\r\n", "\n") : text;

    internal static List<string> Lines(string text)
    {
        text = ToLf(text);
        if (text.Contains('\r')) throw new InvalidDataException("a lone CR in the decompiled source; the edit list expects LF or CRLF line endings");
        var lines = text.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1] == "") lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    sealed record Edit(string File, int At, int Count, string RemoveHash, string Before, string After, List<string> Insert);

    static bool Matches(List<string> lines, int start, Edit e)
    {
        if (start < 0 || start + e.Count > lines.Count) return false;
        if (Digest(lines.GetRange(start, e.Count)) != e.RemoveHash) return false;
        if (e.Before != null ? start == 0 || Digest(lines.GetRange(start - 1, 1)) != e.Before : start != 0) return false;
        int end = start + e.Count;
        if (e.After != null ? end >= lines.Count || Digest(lines.GetRange(end, 1)) != e.After : end != lines.Count) return false;
        return true;
    }

    /// Returns the selection with the edits applied, or throws without
    /// changing anything when a file or an edit does not match.
    public static Dictionary<string, string> Apply(string json, IReadOnlyDictionary<string, string> source)
    {
        source = source.ToDictionary(s => s.Key, s => ToLf(s.Value), StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("format").GetString() != Format) throw new InvalidDataException("unsupported edit list format");
        var changed = new List<string>();
        foreach (var file in root.GetProperty("sources").EnumerateObject())
            if (!source.TryGetValue(file.Name, out var text) ||
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant() != file.Value.GetString())
                changed.Add(file.Name);
        if (changed.Count > 0)
            throw new MismatchException("decompiled files differ from the expected ones; nothing written: " + string.Join(", ", changed));
        var edits = new List<Edit>();
        foreach (var e in root.GetProperty("edits").EnumerateArray())
        {
            var anchor = e.GetProperty("anchor");
            edits.Add(new Edit(e.GetProperty("file").GetString(), e.GetProperty("at").GetInt32(),
                e.GetProperty("remove").GetProperty("count").GetInt32(), e.GetProperty("remove").GetProperty("sha256").GetString(),
                anchor.GetProperty("before").ValueKind == JsonValueKind.Null ? null : anchor.GetProperty("before").GetString(),
                anchor.GetProperty("after").ValueKind == JsonValueKind.Null ? null : anchor.GetProperty("after").GetString(),
                e.GetProperty("insert").EnumerateArray().Select(l => l.GetString()).ToList()));
        }
        var result = new Dictionary<string, string>(source, StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (var group in edits.GroupBy(e => e.File))
        {
            if (!source.TryGetValue(group.Key, out var text)) { failures.Add(group.Key + ": missing from the decompiled source"); continue; }
            var lines = Lines(text);
            foreach (var edit in group.OrderByDescending(e => e.At))
            {
                int start = edit.At - 1;
                if (!Matches(lines, start, edit))
                {
                    var found = Enumerable.Range(0, lines.Count + 1).Where(i => Matches(lines, i, edit)).ToList();
                    if (found.Count != 1) { failures.Add($"{edit.File}:{edit.At}: {found.Count} matching positions"); continue; }
                    start = found[0];
                }
                lines.RemoveRange(start, edit.Count);
                lines.InsertRange(start, edit.Insert);
            }
            result[group.Key] = string.Concat(lines.Select(l => l + "\n"));
        }
        if (failures.Count > 0) throw new MismatchException("edit list does not match this decompile; nothing written: " + string.Join("; ", failures));
        return result;
    }
}
