using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace KatamariReroll.Host.UsMode;

/// Validated mission-bank/GameBank slot to imported clip metadata.
/// Used at clip resolution; it changes no dispatch.
public static class VoiceReplacementTable
{
    public sealed record BankClip(string Path, int Samples, int Rate);

    public static int MissionBank(int mission) => mission is >= 1 and <= 24 ? mission + 5 : mission == 25 ? 4 : -1;

    /// Each entry is checked on its own (its WAV's hash included): a bad one
    /// is logged and left out, so that slot plays REROLL's clip and the rest
    /// still play the US takes. A bad manifest gives an empty table.
    /// The import keeps back a level's own copy of a line that differs too much from the reference copy (`withheld`).
    /// All 70 are the same recording, stored at a lower rate: such a level plays the reference copy, or one item would
    /// speak English when bumped and Japanese when rolled up.
    public static IReadOnlyDictionary<(int Bank, int Slot), BankClip> LoadBanks(string root, bool enabled)
    {
        var result = new Dictionary<(int, int), BankClip>();
        if (!enabled) return result;
        var references = new Dictionary<int, (double Likeness, BankClip Clip)>();
        try
        {
            using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
            if (data.RootElement.GetProperty("format_version").GetInt32() != 2) return result;
            foreach (var bank in data.RootElement.GetProperty("banks").EnumerateObject())
            {
                if (!int.TryParse(bank.Name, out int bankIndex) || bankIndex is not (4 or >= 6 and <= 29))
                {
                    Skip($"bank {bank.Name}", "unsupported bank");
                    continue;
                }
                foreach (var item in bank.Value.EnumerateObject())
                {
                    try
                    {
                        if (!int.TryParse(item.Name, out int slot)) throw new FormatException("slot is not a number");
                        var clip = BankEntry(root, bankIndex, slot, item.Value);
                        if (!result.TryAdd((bankIndex, slot), clip)) throw new FormatException("duplicate slot");
                        double likeness = item.Value.GetProperty("canonical_take_match").TryGetProperty("ncc", out var ncc) ? ncc.GetDouble() : 0;
                        if (!references.TryGetValue(slot, out var best) || likeness > best.Likeness) references[slot] = (likeness, clip);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
                                                 KeyNotFoundException or FormatException or OverflowException or ArgumentException)
                    {
                        Skip($"bank {bankIndex} slot {item.Name} ({FileOf(item.Value)})", e.Message);
                    }
                }
            }
            if (data.RootElement.TryGetProperty("withheld", out var withheld) && withheld.ValueKind == JsonValueKind.Object)
                foreach (var key in withheld.EnumerateObject())
                    if (key.Name.Split(':') is [var level, var line] && int.TryParse(level, out int bankIndex) && int.TryParse(line, out int slot) &&
                        bankIndex is 4 or >= 6 and <= 29 && references.TryGetValue(slot, out var reference))
                        result.TryAdd((bankIndex, slot), reference.Clip);
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or
                                     KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        {
            Skip(Path.Combine(root, "manifest.json"), e.Message);
            return new Dictionary<(int, int), BankClip>();
        }
    }

    static BankClip BankEntry(string root, int bankIndex, int slot, JsonElement entry)
    {
        if (slot < 120 || slot > 515 ||
            entry.GetProperty("bank_index").GetInt32() != bankIndex || entry.GetProperty("gamebank_slot").GetInt32() != slot ||
            entry.GetProperty("validation_version").GetInt32() != 2 ||
            entry.GetProperty("classification").GetString() is not ("different_english_take" or "different_usa_take") ||
            !entry.GetProperty("canonical_take_match").GetProperty("accepted").GetBoolean() ||
            entry.GetProperty("channels").GetInt32() != 1 || entry.GetProperty("sample_rate").GetInt32() != 48000)
            throw new FormatException("not a validated mono 48 kHz US take for this slot");
        int kind = entry.GetProperty("scream_kind").GetInt32();
        bool hit = entry.GetProperty("event").GetString() == "hit";
        if (kind is < 1 or > 198 or 149 or 162 || (entry.GetProperty("event").GetString() is not ("collect" or "hit")) ||
            slot != 120 + (kind - 1) * 2 + (hit ? 1 : 0)) throw new FormatException("scream kind and event don't match the slot");
        var filename = entry.GetProperty("file").GetString();
        if (string.IsNullOrEmpty(filename) || Path.GetFileName(filename) != filename || filename.Contains('\\') || Path.GetExtension(filename) != ".wav")
            throw new FormatException("not a plain .wav file name");
        var path = Path.Combine(root, filename);
        using (var stream = File.OpenRead(path))
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), entry.GetProperty("output_sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new FormatException("its hash differs from the import's");
        int samples = entry.GetProperty("samples").GetInt32();
        if (samples <= 0) throw new FormatException("no samples");
        return new(path, samples, 48000);
    }

    static string FileOf(JsonElement entry) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.String
            ? file.GetString() : "no file";

    static void Skip(string what, string why) => Godot.GD.PushWarning($"[us voices] skipping {what}: {why}");

    public static IReadOnlyDictionary<int, string> Load(string voiceRoot, bool enabled)
    {
        var result = new Dictionary<int, string>();
        if (!enabled) return result;
        try
        {
            using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(voiceRoot, "manifest.json")));
            if (data.RootElement.GetProperty("format_version").GetInt32() != 1) return result;
            foreach (var entry in data.RootElement.GetProperty("voices").EnumerateObject())
            {
                if (!int.TryParse(entry.Name, out var slot) || slot < 120 || slot > 515) return new Dictionary<int, string>();
                var value = entry.Value;
                var filename = value.GetProperty("file").GetString();
                if (string.IsNullOrEmpty(filename) || Path.GetFileName(filename) != filename || filename.Contains('\\') ||
                    Path.GetExtension(filename) != ".wav" || value.GetProperty("gamebank_slot").GetInt32() != slot ||
                    value.GetProperty("validation_version").GetInt32() != 1 ||
                    value.GetProperty("classification").GetString() != "different_english_take") return new Dictionary<int, string>();
                var path = Path.Combine(voiceRoot, filename);
                using var stream = File.OpenRead(path);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), value.GetProperty("output_sha256").GetString(),
                                   StringComparison.OrdinalIgnoreCase) || !result.TryAdd(slot, path))
                    return new Dictionary<int, string>();
            }
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                                    InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        {
            return new Dictionary<int, string>();
        }
    }
}
