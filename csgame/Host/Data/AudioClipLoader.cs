using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace KatamariReroll.Data;

/// Reuses the exact source/path-ID mappings and PCM that the
/// import wrote (Import/AudioImport.cs); clip names alone are not stable identities.
public sealed class AudioClipLoader
{
    readonly Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    System.Threading.Tasks.Task headers;
    // A phone's or headset's songs: beside, or instead of, each song's WAV.
    readonly HashSet<string> oggs = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> sources = new(StringComparer.OrdinalIgnoreCase);

    public AudioClipLoader(string importRoot)
    {
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(importRoot, "index.json")));
        foreach (var source in index.RootElement.GetProperty("sources").EnumerateObject())
            foreach (var file in source.Value.GetProperty("files").EnumerateArray())
                sources[file.GetString()] = source.Name.StartsWith("bundle/") ? source.Name.Substring(7) : source.Name;
        var root = Environment.GetEnvironmentVariable("KATAMARI_AUDIO") ?? Path.GetFullPath(Path.Combine(importRoot, "../reroll/audio"));
        var manifest = Path.Combine(root, "host_manifest.json");
        if (!File.Exists(manifest)) return;
        var clipFolder = Path.Combine(root, "clips");
        if (Directory.Exists(clipFolder)) oggs.UnionWith(Directory.EnumerateFiles(clipFolder, "*.ogg"));
        using var data = JsonDocument.Parse(File.ReadAllText(manifest));
        foreach (var clip in data.RootElement.GetProperty("clips").EnumerateObject())
        {
            // A setup build's clips are locators into REROLL's banks (Import.RerollAudio).
            var file = clip.Value.GetProperty("file").GetString();
            paths[Import.ObjectId.Plain(clip.Name)] = Import.RerollAudio.IsLocator(file) ? file : Path.Combine(root, file);
        }
    }

    public AudioClip Create(SerializedFileData file, JsonElement record, JsonElement data)
    {
        var clip = new AudioClip
        {
            length = FieldReader.F(data, "m_Length"),
            channels = data.GetProperty("m_Channels").GetInt32(),
            frequency = data.GetProperty("m_Frequency").GetInt32(),
        };
        clip.samples = (int)(clip.length * clip.frequency);
        // The clip in REROLL's own bank, streamed from there.
        string Bank() => data.TryGetProperty("m_Resource", out var bank)
            ? Import.RerollAudio.Locator(Path.GetFileName(file.Directory), bank.GetProperty("m_Source").GetString(),
                bank.GetProperty("m_Offset").GetInt64(), bank.GetProperty("m_Size").GetInt64(), 44 + 2L * clip.samples * clip.channels) : null;
        if (!sources.TryGetValue(file.Name, out var source)) return clip;
        if (paths.TryGetValue(source + ":" + Import.ObjectId.Plain(record.GetProperty("id").GetString()), out var path))
        {
            clip.importedPath = path;
            if (!Import.RerollAudio.IsLocator(path) && Path.ChangeExtension(path, ".ogg") is var ogg && oggs.Contains(ogg))
            {
                if (ogg != path) (clip.importedPath, clip.importedWav) = (ogg, path);
            }
            // An older import's WAV music is up to 268 MB a song in memory, and
            // several times that while it loads: play the bank it came from.
            else if (2L * clip.samples * clip.channels >= Host.NativeAudioBackend.BackgroundLoadBytes && !Import.RerollAudio.IsLocator(path)
                && Import.RerollAudio.HasBank(Application.DataRoot, Path.GetFileName(file.Directory)) && Bank() is { } music) (clip.importedPath, clip.importedWav) = (music, path);
        }
        else if (Bank() is { } locator)
        {
            // The manifest has SoundData's clips. A scene's own (the six sounds
            // of the TutorialC lesson, sharedassets23) play from REROLL's bank.
            clip.importedPath = locator;
            // Read FMOD's setup headers off the main thread, before the first of them plays.
            var rerollData = Application.DataRoot;
            headers ??= System.Threading.Tasks.Task.Run(() => { try { Import.RerollAudio.SetupHeaders(rerollData); } catch (Exception) { } });
        }
        return clip;
    }
}
