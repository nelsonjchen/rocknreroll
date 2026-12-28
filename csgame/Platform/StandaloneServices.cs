using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace KatamariReroll.Platform;

/// Standalone replacements for the PC build's Steam services. All state
/// lives in the user's data directory.
public static class StandaloneSettings
{
    /// Steam-style language code ("english", "japanese", ...). Taken from
    /// settings.json `language`, then the computer's languages (SystemLanguages); English otherwise.
    public static string GameLanguage => language ??= Resolve();

    public static bool UsLocalization => ReadMode("usLocalization", "KATAMARI_US_MODE");
    public static bool FaithfulGameplay => ReadMode("faithfulGameplay", "KATAMARI_FAITHFUL_MODE");

    static bool ReadMode(string key, string variable) => Host.UsMode.LocalizationSettings.ReadFlag(
        Path.Combine(UnityEngine.Application.persistentDataPath, "settings.json"), key,
        Environment.GetEnvironmentVariable(variable));

    static string language;

    static string Resolve()
    {
        if (GameSettings.GetString("language", "") is { Length: > 0 } chosen) return chosen.ToLowerInvariant();
        return SystemLanguages.Choose(SystemLanguages.All());
    }
}

/// The save-folder identity Steam's account id provided on PC.
public static class StandaloneProfile
{
    public static string AccountId => "local";
}

/// Achievements kept locally (Reroll unlocks them through gameplay).
/// achievements.json holds the unlocked ids.
///
/// Unlocks only accumulate: every write reads the file again and adds this
/// copy's unlocks to what is there, so an unlock another running copy of the
/// game saved, or one this copy couldn't read at startup, is never written
/// over. A read that fails (IOException, permissions) writes nothing (a
/// graceful exit retries once); a file that won't parse is kept as
/// achievements.json.unreadable (-2, -3...) before it is replaced. Written to
/// a temporary file of this process, flushed and renamed, so a crash never
/// leaves a half-written or empty achievements.json. The one removal is the
/// GameDebug menu's clear-all (AchievementManager.AllClearAchievement), which
/// removes exactly the ids it cleared.
public static class LocalAchievements
{
    public static bool Available => true;

    static Dictionary<string, bool> unlocked;
    static HashSet<string> cleared = new();
    static string loadedFrom;
    static Task<StatsWrite> pendingWrite = Task.FromResult<StatsWrite>(null);
    sealed record StatsWrite(string Path, string[] Unlocked, string[] Cleared);
    static string FilePath => Path.Combine(UnityEngine.Application.persistentDataPath, "achievements.json");

    static Dictionary<string, bool> State
    {
        get
        {
            // Harnesses move the user folder after startup; reload when it changes.
            var root = UnityEngine.Application.persistentDataPath;
            if (unlocked != null && loadedFrom == root) return unlocked;
            loadedFrom = root;
            cleared = new HashSet<string>();
            unlocked = new Dictionary<string, bool>();
            try
            {
                if (File.Exists(FilePath))
                    unlocked = JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(FilePath)) ?? unlocked;
            }
            catch (Exception e)
            {
                // Only what this copy shows: the next write merges with the file.
                UnityEngine.Debug.LogWarning($"achievements.json unreadable: {e.Message}");
            }
            return unlocked;
        }
    }

    public static bool GetAchievement(string id, out bool achieved)
    {
        achieved = State.TryGetValue(id, out var value) && value;
        return true;
    }

    public static bool SetAchievement(string id)
    {
        State[id] = true;
        cleared.Remove(id);
        return true;
    }

    public static bool ClearAchievement(string id)
    {
        State.Remove(id);
        cleared.Add(id);
        return true;
    }

    public static bool StoreStats()
    {
        // Use this callback's profile and achievement values even if the
        // main thread changes them before the writer runs.
        var state = State;
        var request = new StatsWrite(FilePath,
            state.Where(entry => entry.Value).Select(entry => entry.Key).ToArray(), cleared.ToArray());
        cleared = new HashSet<string>();
        pendingWrite = pendingWrite.ContinueWith(_ => WriteStats(request), TaskScheduler.Default);
        return true;
    }

    internal static void FinishPendingWrites()
    {
        // A graceful exit still publishes the latest state. Retry it once if
        // the background write hit a filesystem error.
        if (pendingWrite.GetAwaiter().GetResult() is { } failed)
            pendingWrite = Task.FromResult(WriteStats(failed));
    }

    static StatsWrite WriteStats(StatsWrite request)
    {
        try
        {
            var path = request.Path;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            var merged = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            if (File.Exists(path))
            {
                // Throws on a failed read: nothing is written.
                var text = File.ReadAllText(path);
                Dictionary<string, bool> current = null;
                try { current = JsonSerializer.Deserialize<Dictionary<string, bool>>(text); }
                catch (JsonException) { }
                if (current == null)
                {
                    var aside = path + ".unreadable";
                    for (int n = 2; File.Exists(aside); n++) aside = path + ".unreadable-" + n;
                    File.Copy(path, aside);
                }
                else
                {
                    foreach (var (id, achieved) in current)
                        if (achieved) merged[id] = true;
                }
            }
            foreach (var id in request.Unlocked) merged[id] = true;
            foreach (var id in request.Cleared) merged.Remove(id);
            // This process's own temp name: another copy's write can't mix into it.
            var staged = path + "." + Environment.ProcessId + ".tmp";
            using (var stream = new FileStream(staged, FileMode.Create, FileAccess.Write))
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(merged);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            FileRetry.Move(staged, path);
            return null;
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning($"achievements not saved: {e.Message}");
            return request;
        }
    }
}
