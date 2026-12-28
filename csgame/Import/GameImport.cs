using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace KatamariReroll.Import;

/// The setup build's import: converts the player's REROLL copy into the
/// game-data folder the port loads. Stages run in order and each is recorded
/// in build.json when it finishes, so a quit build resumes at the stage it
/// stopped in. A stage reruns when REROLL's game code or this importer's
/// version changes, art and sound also when the lengths of their files do. Films need no stage: they play from REROLL's .usm files.
///
///   game-data/build.json         this record
///   game-data/code/Recovered.dll REROLL's game code, rebuilt (RecoveredBuild);
///                                only when CodeInputs is set (the split app)
///   game-data/cs/                Unity object graph (UnityDump); textures,
///                                meshes, fonts and text stay in REROLL's
///                                files (UnitySideReader)
///   game-data/reroll/audio/      sound manifest (AudioImport); clips are
///                                decoded from REROLL's banks (RerollAudio)
///   game-data/us/                US PS2 disc extras (UsImport); only when
///                                UsDiscPath is set. The game runs without it.
public sealed class GameImport
{
    /// Bump when a stage's output changes so existing builds redo it.
    /// 2: graph-only Unity data and audio manifest (payloads read from REROLL).
    /// 3: graph documents compressed with a long window (about 3x smaller).
    public const int Version = 3;
    public const string RecordName = "build.json";

    public static readonly string[] Stages = { "unity", "audio" };
    public static readonly string[] AllStages = { "code", "unity", "audio" };

    /// What the code stage compiles with: the selection and edit list texts
    /// (csgame/recovered-sources.json, csgame/patches/recovered.editlist.json)
    /// and the app's own assemblies as references. Null in a development
    /// build, which compiles the recovered code into the game itself.
    public sealed class CodeInputs
    {
        public string SourcesJson, EditListJson;
        public List<string> References = new();

        /// Names this app's version of the game code: the texts above and the
        /// assemblies it is compiled against. An app update changes it.
        public string Key => key ??= MakeKey();
        string key;
        string MakeKey()
        {
            var parts = new List<string> { SourcesJson, EditListJson };
            foreach (var path in References)
            {
                using var file = new PEReader(File.OpenRead(path));
                var metadata = file.GetMetadataReader();
                parts.Add(metadata.GetGuid(metadata.GetModuleDefinition().Mvid).ToString());
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts)))).ToLowerInvariant();
        }
    }
    public CodeInputs Code;

    public string[] RunStages => Code != null ? AllStages : Stages;

    /// The optional "us" stage: text, placements, sign textures and pickup
    /// voices from the player's US PS2 disc (an .iso or a mounted disc folder).
    /// It isn't in Stages, so a build without a disc is complete.
    public const string UsStage = "us";
    public string UsDiscPath;
    /// Why the "us" stage failed (the rest of the build stands), or null.
    public string UsError;
    /// It failed in its last part, the films: the voices and signs were added, and the game uses them.
    public bool UsFilmsOnly;

    /// Convert everything again, whatever is there: a file damaged inside looks
    /// finished. Without the disc the US extras stay, as only it can redo them. False again once under way.
    public bool StartOver;
    /// The game is running on the converted data. When the copy's files have changed, or another copy with
    /// other files was chosen, the next start converts them.
    public bool GameRunning;
    /// Files with a blank part that the player chose to use as they are (RerollCopy.Look's Gaps).
    /// The record keeps them, so a later build of the same copy goes on by itself.
    public HashSet<string> GapsAccepted = new();
    public static IEnumerable<string> RecordedGaps(string outRoot) => ReadRecord(outRoot)?["gapsAccepted"] is JsonArray files
        ? files.OfType<JsonValue>().Select(f => f.TryGetValue(out string path) ? path : null).Where(path => path != null) : Array.Empty<string>();

    /// The copy has blank parts nobody has accepted yet. Nothing was changed.
    public sealed class GapsException : Exception
    {
        public readonly List<string> Files;
        public GapsException(List<string> files) : base($"{RerollCopy.DescribeGaps(files)}, so the download may be unfinished.") => Files = files;
    }

    /// Every stage was done before this run, so it converted none of REROLL again.
    public bool WasComplete { get; private set; }
    /// The art and sound were done before it; at most the game code was built.
    public bool KeptArt { get; private set; }

    readonly string rerollDir;
    readonly string outRoot;
    string files; // RerollCopy.Lengths of the copy that the art and sound were converted from
    bool rebuildLater;
    string codeHash; // of the game code this run built

    /// Stage name and its fraction done (0..1), from a worker thread.
    public Action<string, double> Progress;
    public Action<string> Log = Console.WriteLine;

    public GameImport(string rerollDir, string outRoot)
    {
        this.rerollDir = rerollDir;
        this.outRoot = outRoot;
    }

    /// Why `error` stopped the import, for the player.
    /// The decompiler wraps what stopped it (a full disk) in "Error decompiling for 'some file'".
    public static string Reason(Exception error)
    {
        for (var e = error; e != null; e = e is ICSharpCode.Decompiler.DecompilerException or AggregateException ? e.InnerException : null)
        {
            if (e is OutOfMemoryException) return "the computer ran out of memory. Close other apps, then try again.";
            if (e is IOException or UnauthorizedAccessException) return e.Message;
        }
        return error.Message;
    }

    public string DataDir => Path.Combine(rerollDir, "katamari_Data");

    /// SHA-256 of REROLL's game code, which identifies the copy being built.
    public static string GameCode(string rerollDir) => Convert.ToHexString(SHA256.HashData(
        File.ReadAllBytes(Path.Combine(rerollDir, "katamari_Data", "Managed", "Assembly-CSharp.dll")))).ToLowerInvariant();

    /// The record of a finished or partial build, or null.
    public static JsonObject ReadRecord(string outRoot)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(outRoot, RecordName))) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// The art, stage or sound files aren't those that were converted. Older records don't say, and count as unchanged.
    public static bool FilesChanged(string outRoot, string rerollDir) =>
        ReadRecord(outRoot)?["files"]?.GetValue<string>() is { } converted && converted != RerollCopy.Lengths(rerollDir);

    /// The films and the sounds can be played from this copy.
    public static bool StillPlayable(string rerollDir) => RerollCopy.NotPlayable(rerollDir).Count == 0;

    /// Stages already done for this copy and importer version. With `codeKey`
    /// (CodeInputs.Key), game code another version of the app built isn't.
    public static HashSet<string> Done(string outRoot, string gameCode, string codeKey = null)
    {
        var done = new HashSet<string>();
        var record = ReadRecord(outRoot);
        if (record == null || record["version"]?.GetValue<int>() != Version || record["gameCode"]?.GetValue<string>() != gameCode) return done;
        if (record["stages"] is JsonArray stages)
            foreach (var s in stages) if (s?.GetValue<string>() is { } name) done.Add(name);
        // Older builds could record the Unity stage even when the index listed missing objects.
        if (done.Contains("unity") && !HasCompleteUnityDump(outRoot)) done.Remove("unity");
        // A stage whose output was deleted or emptied since (a cleanup tool, an antivirus) runs again.
        foreach (var (stage, output) in Outputs)
            if (done.Contains(stage) && new FileInfo(Path.Combine(outRoot, output)) is not { Exists: true, Length: > 0 }) done.Remove(stage);
        if (done.Contains(UsStage) && !HasEveryUsFile(outRoot)) done.Remove(UsStage);
        // Damaged since (a power cut, a bad disk), the app couldn't start with it, nor say why.
        if (done.Contains("code") && record["codeHash"]?.GetValue<string>() is { } hash && hash != CodeHash(outRoot)) done.Remove("code");
        if (codeKey != null && record["codeKey"]?.GetValue<string>() != codeKey) done.Remove("code");
        return done;
    }

    static string CodeHash(string outRoot)
    {
        try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(outRoot, "code", "Recovered.dll")))).ToLowerInvariant(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // The file each stage writes last.
    static readonly (string Stage, string Output)[] Outputs =
        { ("code", "code/Recovered.dll"), ("audio", "reroll/audio/host_manifest.json") };

    /// The US disc extras are there, made by this version or an older one: the game uses them.
    public static bool HasUsExtras(string outRoot) => File.Exists(Path.Combine(outRoot, "us", "voices", "manifest.json"));

    /// The film dub is there (`us`: the extras' folder), or the whole films that older versions made.
    public static bool HasUsFilms(string us) => File.Exists(Path.Combine(us, "films", UsFilms.ManifestName)) && !UsFilms.None(us) || File.Exists(Path.Combine(us, "movies", "movies.json"));

    /// Signs or prop edits were left out, as this copy's files weren't REROLL's own (UsTextures, UsPlacements).
    static bool UsLeftOut(string outRoot) => new[] { "textures", "placements" }.Any(part =>
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(outRoot, "us", part, "manifest.json")))?["left_out"] is JsonArray { Count: > 0 }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    });

    /// A film had no dub made for it, as this copy's file wasn't REROLL's own (UsFilms), and another file is there now.
    static bool LeftOutFilmIsBack(string outRoot, string rerollDir) =>
        UsFilms.LeftOutChanged(Path.Combine(outRoot, "us"), Path.Combine(rerollDir, "katamari_Data", "StreamingAssets", "Movies"));

    /// The last import from a disc failed in its films, not before: the rest of it was switched on then.
    public static bool UsFilmsFailed(string outRoot) => ReadRecord(outRoot)?["usFilmsFailed"] is JsonValue failed && failed.TryGetValue(out bool yes) && yes;

    /// The list each part of the extras writes last, and the files it names.
    static bool HasEveryUsFile(string outRoot)
    {
        static bool Whole(string dir, JsonNode node) => node switch
        {
            JsonObject entry => entry.All(p => p.Key == "file" ? new FileInfo(Path.Combine(dir, p.Value?.GetValue<string>() ?? "")) is { Exists: true, Length: > 0 } : Whole(dir, p.Value)),
            _ => true,
        };
        try
        {
            foreach (var part in UsImport.Stages)
            {
                var list = Path.Combine(outRoot, "us", part, part == "films" ? UsFilms.ManifestName : "manifest.json");
                // The text's and the placements' lists hold everything themselves.
                if (part is "text" or "placements" ? new FileInfo(list) is not { Exists: true, Length: > 0 } : !Whole(Path.GetDirectoryName(list), JsonNode.Parse(File.ReadAllText(list)))) return false;
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }

    /// Those extras are an older version's, lost files since, lack a film that a mod had changed, or come from an import that didn't finish: a
    /// rebuild without the disc keeps them as they are and leaves them out of the record.
    public static bool UsExtrasNeedDisc(string outRoot) => HasUsExtras(outRoot) &&
        !(ReadRecord(outRoot) is { } record && record["version"]?.GetValue<int>() == Version
          && record["stages"] is JsonArray stages && stages.Any(s => s?.GetValue<string>() == UsStage)
          && HasEveryUsFile(outRoot)
          && !(record["reroll"]?.GetValue<string>() is { } reroll && LeftOutFilmIsBack(outRoot, reroll)));

    static bool HasCompleteUnityDump(string outRoot)
    {
        try
        {
            var index = JsonNode.Parse(File.ReadAllText(Path.Combine(outRoot, "cs", "index.json"))) as JsonObject;
            if (index?["sources"] is not JsonObject sources || sources.Count == 0) return false;
            foreach (var source in sources)
            {
                if (source.Value is not JsonObject entry || entry["failures"] is not JsonArray { Count: 0 }) return false;
                // The converted files themselves: a cleanup tool can take one and leave the index.
                if (entry["group"]?.GetValue<string>() is not { } group || entry["files"] is not JsonArray files) return false;
                foreach (var file in files)
                    if (new FileInfo(Path.Combine(outRoot, "cs", group, file.GetValue<string>() + ".json.zst")) is not { Exists: true, Length: > 0 }) return false;
            }
            // An import from an incomplete copy listed only the files it found; one from a copy with backups listed those too.
            return sources.Count == RerollCopy.UnitySources.Count && RerollCopy.UnitySources.All(sources.ContainsKey);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }

    /// True when every stage is done for this copy (the game can load it).
    /// `withCode`: the app loads its game code from game-data (split build);
    /// `codeKey`: and it must be this version of the app's.
    public static bool Complete(string outRoot, string rerollDir, bool withCode = false, string codeKey = null)
    {
        try { return Done(outRoot, GameCode(rerollDir), codeKey).IsSupersetOf(withCode ? AllStages : Stages); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// True when the record says a build was quit before all its stages were done.
    /// Output that went missing after its stage was recorded is damage instead.
    public static bool Unfinished(string outRoot, bool withCode = false) =>
        ReadRecord(outRoot)?["stages"] is JsonArray stages
        && !(withCode ? AllStages : Stages).All(stage => stages.Any(s => s?.GetValue<string>() == stage));

    /// A rebuild of everything, for the next start: the running game reads the
    /// files it would replace, and on Windows holds its code. An import before
    /// then (a US disc added) keeps it in the record; one that starts over fulfils it.
    public static void AskForRebuild(string outRoot)
    {
        using var folder = HoldFolder(outRoot);
        if (ReadRecord(outRoot) is not { } record) return; // nothing built: the next start builds anyway
        record["rebuild"] = JsonValue.Create(true);
        SaveRecord(outRoot, record);
    }
    public static bool RebuildAsked(string outRoot) => ReadRecord(outRoot)?["rebuild"] is JsonValue asked && asked.TryGetValue(out bool yes) && yes;

    /// One import at a time into a folder: a second open copy of the app would
    /// delete the files the first is writing. Held open while the import runs;
    /// the system lets go of it when the app quits or is killed.
    static FileStream HoldFolder(string outRoot)
    {
        try { return File.Open(Path.Combine(outRoot, ".import.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
        // In use: Windows' sharing violation, or EWOULDBLOCK (macOS 35, Linux 11).
        catch (IOException e) when ((e.HResult & 0xFFFF) == (OperatingSystem.IsWindows() ? 32 : OperatingSystem.IsMacOS() ? 35 : 11))
        {
            throw new InvalidOperationException("another open copy of Rock and Reroll is building the game data. Let it finish or quit it, then try again.", e);
        }
    }

    /// Runs in the invariant culture, and gives the player's back: the decompiler names variables with the culture's
    /// small letters (Turkish "ınstance" isn't in the edit list), and numbers written to files must read the same later.
    public void Run(CancellationToken cancel = default)
    {
        var (culture, texts) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            RunAll(cancel);
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, texts); }
    }

    void RunAll(CancellationToken cancel)
    {
        Directory.CreateDirectory(outRoot);
        using var folder = HoldFolder(outRoot);
        var gameCode = GameCode(rerollDir);
        var done = Done(outRoot, gameCode, Code?.Key);
        if (StartOver) done.IntersectWith(UsDiscPath == null ? new[] { UsStage } : Array.Empty<string>());
        bool changed = FilesChanged(outRoot, rerollDir);
        if (changed && GameRunning) rebuildLater = true;
        else if (changed)
        {
            done.ExceptWith(Stages);
            // What a mod kept out may fit now. Only the disc can bring it in: setup and Settings ask for it.
            if (UsLeftOut(outRoot)) done.Remove(UsStage);
        }
        // Taken before the first file is read: one that changes meanwhile is noticed at the next start.
        files = done.Contains("unity") ? ReadRecord(outRoot)?["files"]?.GetValue<string>() : RerollCopy.Lengths(rerollDir);
        if (LeftOutFilmIsBack(outRoot, rerollDir)) done.Remove(UsStage); // the lengths above don't tell
        WasComplete = done.IsSupersetOf(RunStages);
        KeptArt = done.IsSupersetOf(Stages);
        var recorded = RecordedGaps(outRoot).ToHashSet();
        bool newlyAccepted = !GapsAccepted.IsSubsetOf(recorded);
        GapsAccepted.UnionWith(recorded);
        // Also when everything is done already: a copy downloaded again has the lengths on record from the start, and holes
        // until all of it is there.
        var (missing, gaps) = RerollCopy.Look(rerollDir, thorough: true);
        // On record all the same when nothing else is, or only another copy that stopped here: quit here and
        // repaired, setup knows the copy.
        bool nothingBuilt = !File.Exists(Path.Combine(outRoot, RecordName)) || ReadRecord(outRoot) is { } before && before["files"] == null && before["stages"] is JsonArray { Count: 0 };
        if ((missing.Count > 0 || !gaps.All(GapsAccepted.Contains)) && nothingBuilt)
        {
            var lengths = files;
            files = null; // of files that aren't right yet
            WriteRecord(gameCode, done);
            files = lengths;
        }
        if (missing.Count > 0) throw new InvalidDataException($"this copy of REROLL is incomplete. {RerollCopy.Describe(missing)}. Let Steam finish, or download REROLL again. Then try again.");
        if (gaps.Where(gap => !GapsAccepted.Contains(gap)).ToList() is { Count: > 0 } asked) throw new GapsException(asked);
        // On record before the first stage: after a quit or a failure it carries on from here.
        if (StartOver) { WriteRecord(gameCode, done); StartOver = false; }
        // Finished stages are reused when the same REROLL moved: the game reads
        // its files, and the launcher checks them, where the record says. The first
        // build is on record from the start: quit in its first stage, setup knows the copy. Changed files
        // too: quit while they are converted, the older ones put back would seem to fit what is there.
        var record = ReadRecord(outRoot);
        if (newlyAccepted || changed || record?["reroll"]?.GetValue<string>() != rerollDir || done.Count == 0 && record["files"] == null) WriteRecord(gameCode, done);
        var classes = ClassLayouts.Embedded();
        foreach (var stage in RunStages)
        {
            cancel.ThrowIfCancellationRequested();
            if (done.Contains(stage)) { Progress?.Invoke(stage, 1); continue; }
            Progress?.Invoke(stage, 0);
            switch (stage)
            {
                case "code":
                {
                    var build = new RecoveredBuild
                    {
                        RerollDir = rerollDir,
                        OutputDir = Path.Combine(outRoot, "code"),
                        SourcesConfigJson = Code.SourcesJson,
                        EditListJson = Code.EditListJson,
                        References = new List<string>(Code.References),
                    };
                    // Five sub-steps: hash, decompile, select, patch, compile.
                    int step = 0;
                    build.Log = line => { Log(line); if (line.StartsWith("[rebuild] ")) Progress?.Invoke(stage, Math.Min(0.99, ++step / 5.0)); };
                    try
                    {
                        if (!build.Run()) throw new InvalidDataException("REROLL's game code could not be rebuilt (see the log)");
                    }
                    // The game code is the known one, so what the decompiler reads beside it isn't.
                    catch (EditList.MismatchException e)
                    {
                        Log(e.Message);
                        throw new InvalidDataException("a file beside REROLL's game code, in katamari_Data/Managed, seems to be damaged. Download REROLL again, then try again.", e);
                    }
                    codeHash = CodeHash(outRoot);
                    // The decompiled text is only an intermediate: keep the DLL.
                    foreach (var dir in new[] { build.DecompiledDir, build.PatchedDir }) Platform.FileRetry.ClearFolder(dir, Log);
                    break;
                }
                case "unity":
                {
                    var dump = new UnityDump(DataDir, Path.Combine(outRoot, "cs"), classes)
                    {
                        // The object graph only: the game reads textures, meshes,
                        // fonts and text from REROLL's files (UnitySideReader).
                        WritePayloads = false,
                        Log = Log,
                        Progress = fraction => Progress?.Invoke(stage, fraction),
                    };
                    int failed = dump.Run(null, 0, cancel);
                    if (failed > 0) throw new InvalidDataException(Unconverted(failed, dump.FirstFailure));
                    break;
                }
                case "audio":
                {
                    var audio = new AudioImport(DataDir, Path.Combine(rerollDir, "UnityPlayer.dll"), Path.Combine(outRoot, "reroll", "audio"), classes);
                    audio.Log = Log;
                    // No WAV files: the game decodes clips from REROLL's banks (RerollAudio).
                    audio.WritePcm = false;
                    audio.GapsAccepted = GapsAccepted;
                    audio.Progress = fraction => Progress?.Invoke(stage, fraction);
                    audio.Run();
                    break;
                }
            }
            done.Add(stage);
            WriteRecord(gameCode, done);
            Progress?.Invoke(stage, 1);
        }
        if (UsDiscPath != null)
        {
            cancel.ThrowIfCancellationRequested();
            if (done.Contains(UsStage)) { Progress?.Invoke(UsStage, 1); return; }
            Progress?.Invoke(UsStage, 0);
            // The game is complete without the extras, so a disc that can't be
            // read, or running out of memory, leaves UsError set instead of failing the build.
            string part = null;
            try
            {
                using var disc = new UsDisc(UsDiscPath);
                var us = new UsImport(disc, Path.Combine(outRoot, "cs"), Path.Combine(outRoot, "us"))
                {
                    Log = Log,
                    RerollMovies = Path.Combine(DataDir, "StreamingAssets", "Movies"),
                    RerollData = DataDir,
                };
                us.Verify();
                for (int i = 0; i < UsImport.Stages.Length; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    us.RunStage(part = UsImport.Stages[i]);
                    Progress?.Invoke(UsStage, Math.Min(0.99, (i + 1.0) / UsImport.Stages.Length));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                          or ArgumentException or KeyNotFoundException or JsonException or FormatException or OutOfMemoryException)
            {
                UsError = Reason(e);
                UsFilmsOnly = part == "films";
                if (UsFilmsOnly) WriteRecord(gameCode, done);
                Log("US disc extras failed: " + e);
                return;
            }
            done.Add(UsStage);
            WriteRecord(gameCode, done);
            Progress?.Invoke(UsStage, 1);
        }
    }

    /// Names the file: with a REROLL copy whose version is known, what can't be read in it is damaged.
    /// A full disk or too little memory fails a whole file as well, and says so itself.
    static string Unconverted(int failed, UnityDump.Failure first)
    {
        var files = failed == 1 ? first.File : $"{first.File} and {failed - 1} more of REROLL's data files";
        return CantConvert(files, first.Error);
    }

    internal static string CantConvert(string files, Exception e) =>
        $"{files} {(Damaged(e) ? "can't be read" : "could not be converted")}: {Reason(e).TrimEnd('.')}." + (Damaged(e) ? " This copy of REROLL seems to be damaged. Download REROLL again, then try again." : "");
    internal static bool Damaged(Exception e) => e is EndOfStreamException or not (IOException or UnauthorizedAccessException or OutOfMemoryException);

    void WriteRecord(string gameCode, HashSet<string> done)
    {
        var stages = new JsonArray();
        // JsonValue.Create(string), not the generic JsonArray.Add<T>: generic
        // values need a reflection type resolver when written.
        foreach (var s in AllStages) if (done.Contains(s)) stages.Add(JsonValue.Create(s));
        if (done.Contains(UsStage)) stages.Add(UsStage);
        var record = new JsonObject
        {
            ["version"] = JsonValue.Create(Version),
            ["gameCode"] = JsonValue.Create(gameCode),
            ["reroll"] = JsonValue.Create(rerollDir),
            ["codeKey"] = done.Contains("code") && (Code?.Key ?? ReadRecord(outRoot)?["codeKey"]?.GetValue<string>()) is { } codeKey ? JsonValue.Create(codeKey) : null,
            ["codeHash"] = done.Contains("code") && (codeHash ?? ReadRecord(outRoot)?["codeHash"]?.GetValue<string>()) is { } hash ? JsonValue.Create(hash) : null,
            ["files"] = files != null ? JsonValue.Create(files) : null,
            ["stages"] = stages,
            ["updated"] = JsonValue.Create(DateTime.UtcNow.ToString("o")),
        };
        if (GapsAccepted.Count > 0) record["gapsAccepted"] = new JsonArray(GapsAccepted.Order(StringComparer.Ordinal).Select(f => (JsonNode)JsonValue.Create(f)).ToArray());
        if (!done.Contains(UsStage) && (UsFilmsOnly || UsFilmsFailed(outRoot))) record["usFilmsFailed"] = JsonValue.Create(true);
        if (!StartOver && (rebuildLater || RebuildAsked(outRoot))) record["rebuild"] = JsonValue.Create(true);
        SaveRecord(outRoot, record);
    }

    static void SaveRecord(string outRoot, JsonObject record)
    {
        var path = Path.Combine(outRoot, RecordName);
        var temp = path + ".tmp";
        using (var file = File.Create(temp))
        {
            file.Write(Encoding.UTF8.GetBytes(record.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
            file.Flush(true); // before the rename: after a power cut the record is the old one or this one
        }
        Platform.FileRetry.Move(temp, path);
    }
}
