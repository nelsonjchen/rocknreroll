using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KatamariReroll.Host.UsMode;

/// English table overlay, applied once at asset enable so direct readers agree.
/// Disc text remains in the optional local manifest, never in this assembly.
public static class TextOverrides
{
    sealed record Entry(string English, string OriginalHash);
    static readonly Lazy<IReadOnlyDictionary<string, Entry>> table = new(Load);
    static readonly Regex protectedTokens = new(@"\{\d+(?::[^{}]+)?\}|<[^<>]*>", RegexOptions.CultureInvariant);
    static readonly Regex controls = new(@"\{(?:\^[0-9]{1,2}|#[0-7]|\?[0-9]|\+[0-9]|\$[tsakfdmwrpczyblengh]|&[an0-3estdfgh])\}", RegexOptions.CultureInvariant);

    static string ManifestPath => Path.GetFullPath(Path.Combine(
        Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? Godot.ProjectSettings.GlobalizePath("res://../local/imported/cs"),
        "../us/text/manifest.json"));

    public static void Apply(IEnumerable<Entity_king_text.Param> records)
    {
        // Do not touch the manifest, even its Lazy, in normal REROLL mode.
        if (!Platform.StandaloneSettings.UsLocalization || !File.Exists(ManifestPath)) return;
        foreach (var record in records)
        {
            if (record?.TEXT_ID == null || record.TEXT_DATA == null || record.TEXT_DATA.Count <= 1 ||
                !table.Value.TryGetValue(record.TEXT_ID, out var entry)) continue;
            string original = record.TEXT_DATA[1];
            if (original == null || Hash(original) != entry.OriginalHash || !Compatible(original, entry.English)) continue;
            // The US result stream includes line padding even under {$c}.
            // MsgSys centres each line including those spaces. Keep REROLL's
            // layout when padding is the only change, including for v1 imports.
            if (record.TEXT_ID.StartsWith("KG_", StringComparison.Ordinal) &&
                entry.English.Contains("\n ") && Regex.Replace(entry.English, "\n +", "\n") == original) continue;
            record.TEXT_DATA[1] = entry.English;
        }
    }

    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    static bool Compatible(string original, string replacement)
    {
        if (replacement == null || replacement.Length > 16384 || replacement.Contains('\0') || replacement.Contains('⟦')) return false;
        string[] Tokens(string value) => protectedTokens.Matches(value).Select(match => match.Value).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (!Tokens(original).SequenceEqual(Tokens(replacement), StringComparer.Ordinal)) return false;
        string remainder = controls.Replace(protectedTokens.Replace(replacement, ""), "");
        return remainder.IndexOfAny(new[] { '{', '}', '<', '>' }) < 0;
    }

    static IReadOnlyDictionary<string, Entry> Load()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            if (new FileInfo(ManifestPath).Length > 16 * 1024 * 1024) return entries;
            using var document = JsonDocument.Parse(File.ReadAllText(ManifestPath));
            var root = document.RootElement;
            if (root.GetProperty("schema_version").GetInt32() != 1) return entries;
            foreach (var property in root.GetProperty("english").EnumerateObject())
            {
                string english = property.Value.GetProperty("english").GetString();
                string originalHash = property.Value.GetProperty("reroll_sha256").GetString();
                if (english == null || originalHash == null || originalHash.Length != 64 ||
                    !entries.TryAdd(property.Name, new Entry(english, originalHash)))
                    return new Dictionary<string, Entry>();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        {
            // Optional/mismatched/corrupt imports leave every original slot intact.
            entries.Clear();
        }
        return entries;
    }
}
