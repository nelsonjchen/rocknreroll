using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KatamariReroll.Platform;

/// The port's own settings, kept in settings.json in the user data folder
/// next to REROLL's saves (the same file that already holds `language`,
/// `usLocalization` and `faithfulGameplay`). The Settings screen writes them;
/// the game reads them when it uses them, so most apply at once. Smooth motion, wide windows and
/// the "Over 10 cm" signs are read once, when the game starts.
///
/// With no settings written (development runs), the switches are Chef's choice.
public static class GameSettings
{
    static JsonObject data;
    static string loadedFrom;
    /// Changes TrySet couldn't write to loadedFrom's file. The next save that works takes them along.
    static JsonObject unsaved = new();
    /// The file was there and nothing in it could be read (an edit by hand gone wrong, a damaged file).
    static bool broken;
    /// Nobody knows what the file says: it can't be read, or it couldn't be opened yet (`lookAgain`).
    static bool Unknown => broken || lookAgain != 0;
    /// Autosave may have been off in a file that couldn't be read. It writes nothing, and the planet says so (SaveFlow),
    /// until the player sets it or picks a preset, or a file that was only shut can be opened. The next file has a mark
    /// for it, so that later launches know too. Versions before the mark ignore it.
    internal static bool AutosaveHeld
    {
        get
        {
            var now = Data; // sets `broken` and `lookAgain`
            return !SaysAutosave(now) && !Original && (Unknown || Get(HeldKey, false));
        }
    }
    static bool SaysAutosave(JsonObject settings) => settings.TryGetPropertyValue(AutosaveKey, out var value) && value is JsonValue v && v.TryGetValue(out bool _);
    /// The file couldn't be opened when it was to be read: the time to look again, else 0.
    static long lookAgain;
    /// The file couldn't be opened at the start and was read now: what was applied from it once is to be applied again.
    internal static event Action FoundLate;
    static void Found()
    {
        if (lookAgain == 0) return;
        lookAgain = 0;
        FoundLate?.Invoke();
    }
    static string FilePath => Path.Combine(UnityEngine.Application.persistentDataPath, "settings.json");

    /// The first read waits up to twice as long as others (3.8 s) for a program that holds the file: smooth motion, wide
    /// windows and more are read once, as the game starts, and would stay another player's until it is closed.
    const int FirstTries = FileRetry.Tries + 1;

    static JsonObject Data
    {
        get
        {
            // Harnesses move the user folder after startup; reload when it changes.
            // Compared by reference: this runs on input-polling paths and must not allocate.
            var root = UnityEngine.Application.persistentDataPath;
            if (lookAgain != 0 && loadedFrom == root && Environment.TickCount64 >= lookAgain)
            {
                lookAgain = Environment.TickCount64 + 1000;
                Reread();
            }
            if (data != null && ReferenceEquals(loadedFrom, root)) return data;
            // An equal path in a new string (UnityHost sets UserRoot again after the Launcher) keeps the cache,
            // with any value TrySet kept for this session after a failed write.
            if (data != null && loadedFrom == root) { loadedFrom = root; return data; }
            data = null;
            unsaved = new();
            loadedFrom = root;
            lookAgain = 0;
            broken = false;
            return data = Load() ?? new JsonObject();
        }
    }

    /// The file as the game starts, or null. Apart from Data, whose every read would allocate for the wait in it.
    static JsonObject Load()
    {
        string text = null;
        // Another program may read it for a moment: with the defaults, autosave would be on again for this session.
        // Closed for longer, it is read as soon as it can be: autosave mustn't write what the player turned off.
        try { FileRetry.Run(() => text = File.ReadAllText(FilePath), FirstTries); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lookAgain = Environment.TickCount64 + 1000; }
        if (text == null) return null;
        var found = Read(text);
        if (found == null) Broken();
        return found;
    }

    static void Broken()
    {
        broken = true;
        Godot.GD.PushWarning("[settings] settings.json can't be read. The game starts with the defaults, but Autosave stays off until it is set in Settings. "
            + "The next setting that is saved keeps the old file beside it, as settings.json.unreadable.");
    }

    /// The settings in a file, or null. A comma or a comment too many (an edit by hand) doesn't lose them.
    static JsonObject Read(string text)
    {
        try { return Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException) { return null; }
    }

    /// Null when the text isn't an object. A key written twice (an edit by hand)
    /// keeps its last value; JsonObject throws on it at the first read.
    static JsonObject Parse(string text, JsonDocumentOptions options = default)
    {
        using var document = JsonDocument.Parse(text, options);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
        var parsed = new JsonObject();
        foreach (var property in document.RootElement.EnumerateObject()) parsed[property.Name] = JsonNode.Parse(property.Value.GetRawText(), documentOptions: options);
        return parsed;
    }

    public static bool Get(string key, bool fallback) =>
        Data.TryGetPropertyValue(key, out var value) && value is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    public static int GetInt(string key, int fallback) =>
        Data.TryGetPropertyValue(key, out var value) && value is JsonValue v && v.TryGetValue(out int i) ? i : fallback;

    public static string GetString(string key, string fallback) =>
        Data.TryGetPropertyValue(key, out var value) && value is JsonValue v && v.TryGetValue(out string s) ? s : fallback;

    /// Writes one value, keeping every other key. The file is read again first,
    /// so a value another copy of the game saved since this one loaded the file
    /// isn't written back over; only the changes TrySet couldn't save go with this
    /// one. A file this copy couldn't read isn't replaced by one holding a single
    /// key: a file that won't parse is kept as settings.json.unreadable (-2, -3...
    /// when taken), and a read that fails (IOException) writes nothing. Written to
    /// a temporary file, flushed and renamed, so a crash never leaves a
    /// half-written settings.json.
    public static void Set(string key, JsonNode value) => Write(key, value, FileRetry.Tries);

    /// Writes what TrySet couldn't, if anything: there may be room again, and maybe no other setting changes any more.
    /// `tries`: for a file that is held (FileRetry).
    internal static void SaveRefused(int tries)
    {
        _ = Data; // empties `unsaved` when the user folder changed
        if (unsaved.Count == 0) return;
        try { Write(null, null, tries); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // TrySet has said so
    }

    /// Without a key, only the changes that were refused.
    static void Write(string key, JsonNode value, int tries)
    {
        _ = Data; // whether the file could be read as the game started
        var root = UnityEngine.Application.persistentDataPath;
        var path = FilePath;
        // Not FileRetry's wait: the player locked it, and a preset writes many values, one by one.
        FileRetry.RefuseLocked(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        JsonObject current = null;
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path);
            try { current = Parse(text); }
            catch (JsonException) { }
            if (current == null)
            {
                KeepAside(path);
                current = Read(text);
            }
        }
        bool mark = Unknown && current == null; // else put right meanwhile: what it says counts
        // The file (or its whole folder) went away while the game runs: write back what it held.
        current ??= data != null && loadedFrom == root ? (JsonObject)data.DeepClone() : new JsonObject();
        if (loadedFrom == root)
            foreach (var (name, refused) in unsaved) current[name] = refused?.DeepClone();
        if (key != null) current[key] = value;
        if (SaysAutosave(current)) current.Remove(HeldKey);
        else if (mark) current[HeldKey] = true;
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(current.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        FileRetry.Move(temp, path, tries);
        data = current;
        unsaved = new();
        loadedFrom = root;
        broken = false;
        Found();
    }

    /// One copy of each: a save that fails after this is tried again and again (SaveRefused).
    static void KeepAside(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var aside = path + ".unreadable";
        for (int n = 2; File.Exists(aside); n++)
        {
            if (File.ReadAllBytes(aside).AsSpan().SequenceEqual(bytes)) return;
            aside = path + ".unreadable-" + n;
        }
        try { File.WriteAllBytes(aside, bytes); }
        catch { try { File.Delete(aside); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; } // a full disk: no part of it
        Godot.GD.PushWarning($"[settings] the old settings.json is kept as {Path.GetFileName(aside)}: it has a mistake in it.");
    }

    /// Reads the file again, for what another open copy of the app saved since. What this one couldn't save stays.
    public static void Reread()
    {
        _ = Data; // empties `unsaved` when the user folder changed
        try
        {
            if (Read(File.ReadAllText(FilePath)) is not { } fresh)
            {
                if (lookAgain != 0) { Broken(); Found(); } // held at the start, and this is the first look into it
                return;
            }
            foreach (var (name, refused) in unsaved) fresh[name] = refused?.DeepClone();
            data = fresh;
            broken = false; // put right meanwhile
            Found();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// The player picked `lastSlot` in Settings, for the next launch: until then, playing another slot leaves it.
    internal static bool NextSlotPicked;

    /// Whether settings.json holds this key.
    public static bool Has(string key) => Data.ContainsKey(key);

    /// Set for the UI: a save that fails (the file can't be read or written) is
    /// logged and the value still applies this session, so what the screen
    /// shows is what the game uses. It reaches the disk with the next save that
    /// works, or when SaveRefused can write it (after an autosave, and as the game closes). False when not saved.
    public static bool TrySet(string key, JsonNode value)
    {
        try { Set(key, value); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Data[key] = value?.DeepClone(); // Data first: it empties `unsaved` when the user folder changed
            unsaved[key] = value?.DeepClone();
            Godot.GD.PushWarning($"[settings] {key} not saved (it applies until the game closes, and is saved when it can be): {e.Message}");
            return false;
        }
    }

    /// The first run: no settings.json, or an empty object, read successfully.
    /// A file that can't be read or parsed is not a first run.
    public static bool IsFirstRun()
    {
        var path = FilePath;
        try
        {
            if (!File.Exists(path)) return true;
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return false;
            return Parse(text) is { Count: 0 };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    /// The Sound switch: on unless the player turned it off (Host/AudioOutput).
    public static bool Sound => Get(SoundKey, true) || SetupSavedSound;
    internal const string SoundKey = "sound", SoundChosenKey = "soundChosen";

    /// The player turned it off, for certain: `--enable-audio` doesn't turn it on again.
    public static bool SoundChosenOff => Has(SoundChosenKey) && !Get(SoundKey, true);

    /// The player used the Sound switch.
    public static void ChooseSound(bool on)
    {
        TrySet(SoundChosenKey, true);
        TrySet(SoundKey, on);
    }

    /// Whether `sound` is nobody's choice. From 2026-12-10 to 24 sound was off until turned on, and setup's first
    /// run, or the first preset picked, saved it with every other switch: after them, and before the preset. Anywhere
    /// else the switch itself may have saved it, so it holds. It has written `soundChosen` since.
    static bool SetupSavedSound
    {
        get
        {
            if (Has(SoundChosenKey)) return false;
            var before = new System.Collections.Generic.HashSet<string>();
            bool found = false;
            foreach (var (key, _) in Data)
            {
                if (key == SoundKey) found = true;
                else if (!found) before.Add(key);
                else if (key == "preset")
                    return before.IsSupersetOf(new[] { "smoothMotion", "autosave", "autoload", "padSharing", "smoothGlobe", "tutorialEasyArt", "wideScreen", "pauseRetry" });
            }
            return false;
        }
    }

    public static string Preset => GetString("preset", "chef");
    /// A switch that was never saved is the preset's: on in Chef's choice, off in
    /// Original REROLL. That is a profile the game wrote before setup did, or one
    /// from a version that didn't have the switch yet.
    static bool PresetSwitch(string key) => Get(key, !Original);

    // Preset == "original" without allocating: input polling reads PadSharing.
    internal static bool Original => Data.TryGetPropertyValue("preset", out var value) && value is JsonValue v &&
        (v.TryGetValue(out JsonElement element) ? element.ValueKind == JsonValueKind.String && element.ValueEquals("original")
            : v.TryGetValue(out string text) && text == "original");
    public static bool SmoothMotion => PresetSwitch("smoothMotion");
    public static bool PadSharing => PresetSwitch("padSharing");
    public static bool SmoothGlobe => PresetSwitch("smoothGlobe");
    public static bool WideScreen => PresetSwitch("wideScreen");
    public static bool TutorialEasyArt => PresetSwitch("tutorialEasyArt");
    /// PlayStation's and Xbox's button colors on REROLL's prompts (Host/PadColors).
    public static bool PadColors => PresetSwitch("padColors");
    /// The King's keyboard lines in the first tutorial (Host/KingLines).
    public static bool KingKeyboardLines => PresetSwitch("kingKeyboardLines");
    /// Retry on the pause screen.
    public static bool PauseRetry => PresetSwitch("pauseRetry");
    /// Esc pauses from the keyboard (Host/Input/EscPause). It has no row in Settings.
    public static bool EscPause => PresetSwitch("escPause");
    /// REROLL's faults with pads that come and go (Host/Input/PadFixes). It has no row in Settings.
    public static bool PadFixes => PresetSwitch("padFixes");
    /// A replayed bear or cow mission starts with its own goal (Host/MissionGoal). It has no row in Settings.
    public static bool FreshMissionGoal => PresetSwitch("freshMissionGoal");
    /// A comet's record changes only when the result shows the new comet (Host/CometRecord). It has no row in Settings.
    public static bool CometRecords => PresetSwitch("cometRecords");
    /// The King's size-change talks begin without an old press of Start (Host/TalkPresses). It has no row in Settings.
    public static bool FreshTalkPresses => PresetSwitch("freshTalkPresses");
    /// A word a little too wide for its box is drawn smaller, not broken, and a text a little too long for it whole, not cut (Host/Render/NativeTextLayout). It has no row in Settings.
    public static bool WholeWords => PresetSwitch("wholeWords");
    /// Every stage has the edge smoothing of a session's first (Host/EdgeSmoothing). It has no row in Settings.
    public static bool EdgeSmoothing => PresetSwitch("edgeSmoothing");
    /// The Tutorial row on the planet's options screen.
    public static bool TutorialReplay => PresetSwitch("tutorialReplay");
    /// The Back-button quick menu on the planets.
    public static bool PlanetMenu => PresetSwitch("planetMenu");
    /// Host/SaveFlow.
    public static bool Autosave => Get(AutosaveKey, !Original && !AutosaveHeld);
    const string AutosaveKey = "autosave", HeldKey = "autosaveHeld";
    public static bool Autoload => PresetSwitch("autoload");
    // The US pieces each have their own switch. Without one, the old single
    // usLocalization switch (or KATAMARI_US_MODE) still turns them all on.
    // Read from the cached settings, like the switches themselves, so a check
    // made during play (the pickup voices) reads no file.
    public static bool UsDub => Get("usDub", UsLegacy);
    public static bool UsVoices => Get("usVoices", UsLegacy);
    public static bool UsSigns => Get("usSigns", UsLegacy);
    // WANDA WANDA the first time in Make a Star 1, which a new game goes to from the tutorial,
    // as on the US PS2. The tutorial itself has its own song either way. Uses REROLL's own track,
    // so it needs no disc and Chef's choice has it on.
    public static bool UsTutorialSong => Get("usTutorialSong", UsLegacy || !Original);

    // StandaloneSettings.UsLocalization's rule (KATAMARI_US_MODE=1, else a JSON
    // true) without reading settings.json again. The environment is fixed for the run.
    static readonly bool usModeVariable = Environment.GetEnvironmentVariable("KATAMARI_US_MODE") == "1";
    static bool UsLegacy => usModeVariable || Get("usLocalization", false);
}
