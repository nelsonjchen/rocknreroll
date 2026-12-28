using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using KatamariReroll.Data;

namespace KatamariReroll.Host.UsMode;

/// Optional, locally imported lettering. Both the mode and manifest are sampled
/// once per run. The disabled path never probes the manifest or replacement files.
public static class TextureOverrides
{
    static readonly Lazy<bool> enabled = new(() => Platform.GameSettings.UsSigns);
    static readonly Lazy<Manifest> manifest = new(ReadManifest);

    sealed record Entry(string File, int Width, int Height, int UnityFormat,
                        string SourceHash, string OutputHash);
    sealed record Manifest(string Root, Dictionary<string, Entry> Textures);

    /// A replacement is listed for this texture; Replace still checks that it fits.
    public static bool Has(SerializedFileData file, JsonElement record) =>
        enabled.Value && manifest.Value?.Textures.ContainsKey(file.Name + ":" + Import.ObjectId.Plain(record.GetProperty("id").GetString())) == true;

    public static Godot.Image Replace(SerializedFileData file, JsonElement record, Godot.Image original)
    {
        if (!enabled.Value || original == null) return null;
        var imported = manifest.Value;
        if (imported == null || !imported.Textures.TryGetValue(
                file.Name + ":" + Import.ObjectId.Plain(record.GetProperty("id").GetString()), out var entry)) return null;
        Godot.Image image = null;
        try
        {
            var source = file.SidePath(record, out var side);
            if (original.GetWidth() != entry.Width || original.GetHeight() != entry.Height ||
                side.GetProperty("format").GetInt32() != entry.UnityFormat ||
                source == null || !Matches(source, entry.SourceHash)) return null;
            var path = Path.Combine(imported.Root, entry.File);
            if (!Matches(path, entry.OutputHash)) return null;
            image = Godot.Image.LoadFromFile(path);
            if (image == null || image.IsEmpty() || image.GetWidth() != entry.Width || image.GetHeight() != entry.Height)
                return null;
            // The importer preserves every original alpha texel, including BC1
            // punch-through. RGB source formats retain their opaque behaviour.
            image.Convert(entry.UnityFormat is 3 or 7 ? Godot.Image.Format.Rgb8 : Godot.Image.Format.Rgba8);
            if (original.HasMipmaps() && image.GenerateMipmaps() != Godot.Error.Ok) return null;
            var replacement = image;
            image = null;
            return replacement;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                                    InvalidOperationException or KeyNotFoundException or FormatException)
        {
            UnityEngine.Debug.LogWarning($"US texture override skipped for {file.Name}: {e.Message}");
            return null;
        }
        finally { image?.Dispose(); }
    }

    static Manifest ReadManifest()
    {
        try
        {
            var importRoot = Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ??
                Path.GetFullPath(Path.Combine(UnityEngine.Application.DataRoot, "../../imported/cs"));
            var root = Path.GetFullPath(Path.Combine(importRoot, "../us/textures"));
            var path = Path.Combine(root, "manifest.json");
            if (!File.Exists(path)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var data = document.RootElement;
            if (data.GetProperty("format_version").GetInt32() != 1 ||
                data.GetProperty("row_order").GetString() != "unity_bottom_first") return null;
            // Unity externals can lowercase a serialized filename. Match the
            // same case-insensitive file identity used by DumpStore's cache.
            var textures = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in data.GetProperty("textures").EnumerateObject())
            {
                var value = property.Value;
                var filename = value.GetProperty("file").GetString();
                if (string.IsNullOrEmpty(filename) || Path.GetFileName(filename) != filename) continue;
                textures[Import.ObjectId.Plain(property.Name)] = new Entry(filename, value.GetProperty("width").GetInt32(),
                    value.GetProperty("height").GetInt32(), value.GetProperty("unity_format").GetInt32(),
                    value.GetProperty("source_sha256").GetString(), value.GetProperty("output_sha256").GetString());
            }
            return new Manifest(root, textures);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                                    InvalidOperationException or KeyNotFoundException or FormatException)
        {
            UnityEngine.Debug.LogWarning($"US texture manifest unavailable: {e.Message}");
            return null;
        }
    }

    static bool Matches(string path, string expected)
    {
        // An original side may be a locator into REROLL's files (SideFiles).
        if (KatamariReroll.Import.UnitySideReader.IsLocator(path))
            return KatamariReroll.Data.SideFiles.Read(path) is { } bytes &&
                string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected, StringComparison.OrdinalIgnoreCase);
        using var stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected, StringComparison.OrdinalIgnoreCase);
    }
}
