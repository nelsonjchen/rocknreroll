using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DefineEnum;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host.UsMode;

/// Event-level clip substitution only. SoundController retains all dispatch,
/// channel, gain, requested pitch/time, and playback ownership.
public static class VoiceReplacements
{
    // The US pickup voices switch is read at each pickup, so changing it in
    // Settings applies from the next pickup. The table (it hashes every US voice
    // WAV) is built once on a worker: at boot when the switch is on, else when a
    // pickup first finds it on; REROLL's clip plays until the table is ready.
    static Task<IReadOnlyDictionary<(int Bank, int Slot), VoiceReplacementTable.BankClip>> table;
    static readonly Dictionary<(int Bank, int Slot), AudioClip> clips = new();

    static Task<IReadOnlyDictionary<(int Bank, int Slot), VoiceReplacementTable.BankClip>> Table() =>
        table ??= Task.Run(() => VoiceReplacementTable.LoadBanks(Path.GetFullPath(Path.Combine(
            Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? ImportRoot,
            "../us/voices")), true));
    // Read on the main thread (ProjectSettings is a Godot call).
    static readonly string ImportRoot = Godot.ProjectSettings.GlobalizePath("res://../local/imported/cs");

    /// Starts building the table at boot when the switch is on, so the first pickup doesn't wait.
    public static void Prewarm()
    {
        if (Platform.GameSettings.UsVoices) Table();
    }

    public static AudioClip Resolve(int slot, AudioClip original)
    {
        if (original == null || !Platform.GameSettings.UsVoices || !SingletonMonoBehaviour<GlobalWork>.IsGenerated() ||
            !SceneManager.GetSceneByName("GameMain").isLoaded || SceneManager.GetSceneByName("MonoScene").isLoaded)
            return original;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (work.loadMission != work.playMission || work.u8GameMode != GI_GMODE.GI_GMODE_NORMAL ||
            work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_1P) return original;
        var ready = Table();
        if (!ready.IsCompleted) return original;
        if (!ready.IsCompletedSuccessfully) { _ = ready.Exception; return original; }
        return Select(ready.Result, clips, (int)work.playMission, slot, original);
    }

    public static AudioClip Select(IReadOnlyDictionary<(int Bank, int Slot), VoiceReplacementTable.BankClip> source,
        IDictionary<(int Bank, int Slot), AudioClip> cache, int mission, int slot, AudioClip original)
    {
        int bank = VoiceReplacementTable.MissionBank(mission);
        if (original == null || bank < 0 || !source.TryGetValue((bank, slot), out var entry)) return original;
        if (!cache.TryGetValue((bank, slot), out var clip))
            cache[(bank, slot)] = clip = new AudioClip { name = original.name, importedPath = entry.Path,
                samples = entry.Samples, frequency = entry.Rate, channels = 1, length = entry.Samples / (float)entry.Rate };
        return clip;
    }
}
