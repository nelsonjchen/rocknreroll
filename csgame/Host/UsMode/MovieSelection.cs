using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace KatamariReroll.Host.UsMode;

/// Selection runs only when a movie is loaded; playback keeps the same decoder.
public static class MovieSelection
{
    /// The US film dub for REROLL film `stem` (us/films, Import/UsFilms): the
    /// disc's English track to play over `usm`, or null for REROLL's own audio.
    public static KatamariReroll.Import.UsFilms.Film SelectFilm(string movieRoot, string usm, string stem, bool enabled, out string sshd)
    {
        sshd = null;
        if (!enabled || usm == null) return null;
        try
        {
            var root = Path.Combine(Path.GetFullPath(Path.Combine(movieRoot, "../..")), "us", "films");
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, KatamariReroll.Import.UsFilms.ManifestName)));
            var data = manifest.RootElement;
            if (data.GetProperty("format_version").GetInt32() != KatamariReroll.Import.UsFilms.FormatVersion ||
                !data.GetProperty("films").TryGetProperty(stem, out var entry)) return null;
            // The import hashed REROLL's .usm; a changed file shows in its size.
            if (new FileInfo(usm).Length != entry.GetProperty("reroll_usm_bytes").GetInt64()) return null;
            var film = KatamariReroll.Import.UsFilms.Parse(stem, System.Text.Json.Nodes.JsonNode.Parse(entry.GetRawText()).AsObject());
            var file = entry.GetProperty("file").GetString();
            if (string.IsNullOrEmpty(file) || Path.GetFileName(file) != file || file.Contains('\\')) return null;
            var path = Path.Combine(root, file);
            // The track must be the bytes the import checked (it decoded them):
            // a truncated or damaged one keeps REROLL's own audio and picture
            // timing, instead of a silent film.
            if (!File.Exists(path) || film.SshdSha256 == null || !Matches(path, film.SshdSha256)) return null;
            sshd = path;
            return film;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                                    InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    public static string Select(string movieRoot, string filename, bool enabled)
    {
        var original = Path.Combine(movieRoot, filename);
        if (!enabled || Path.GetFileName(filename) != filename) return original;
        try
        {
            var root = Path.Combine(Path.GetFullPath(Path.Combine(movieRoot, "../..")), "us", "movies");
            var candidate = Path.Combine(root, filename);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "movies.json")));
            var data = manifest.RootElement;
            if (data.GetProperty("format_version").GetInt32() != 1 ||
                !data.GetProperty("movies").TryGetProperty(Path.GetFileNameWithoutExtension(filename), out var entry) ||
                entry.GetProperty("file").GetString() != filename ||
                entry.GetProperty("validation").GetProperty("version").GetInt32() is not (2 or 3) ||
                !entry.GetProperty("sync").GetProperty("accepted").GetBoolean() ||
                !Matches(candidate, entry.GetProperty("output_sha256").GetString()) ||
                !Matches(original, entry.GetProperty("reroll_sha256").GetString())) return original;
            return candidate;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                                    InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            return original;
        }
    }

    static bool Matches(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected, StringComparison.OrdinalIgnoreCase);
    }
}
