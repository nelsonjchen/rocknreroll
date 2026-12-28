using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using KatamariReroll.Data;
using UnityEngine;

namespace KatamariReroll.Host.UsMode;

/// Optional source-file substitution shared by script arrays and MeshBridge.
/// The disabled path never initializes the manifest or reads mesh files.
public static class MeshOverrides
{
    static readonly Lazy<bool> enabled = new(() => Platform.StandaloneSettings.UsLocalization);
    static readonly Lazy<Manifest> manifest = new(ReadManifest);
    sealed record Entry(string File, string SourceHash, string OutputHash, JsonElement SourceLayout,
                        JsonElement Layout, Vector3 Center, Vector3 Size);
    sealed record Manifest(string Root, Dictionary<string, Entry> Meshes);

    public static MeshSource Replace(SerializedFileData file, JsonElement record, Mesh mesh, string originalPath, JsonElement originalLayout)
    {
        if (!enabled.Value) return null;
        var imported = manifest.Value;
        if (imported == null || !imported.Meshes.TryGetValue(file.Name + ":" + Import.ObjectId.Plain(record.GetProperty("id").GetString()), out var entry)) return null;
        try
        {
            if (!Equal(originalLayout, entry.SourceLayout) || !Matches(originalPath, entry.SourceHash)) return null;
            var path = Path.Combine(imported.Root, entry.File);
            if (!Matches(path, entry.OutputHash)) return null;
            var length = new FileInfo(path).Length;
            if (!ValidLayout(entry.Layout, length) || !Compatible(originalLayout, entry.Layout)) return null;
            mesh.bounds = new Bounds(entry.Center, entry.Size);
            return new MeshSource(path, entry.Layout);
        }
        catch (Exception e) when (Invalid(e))
        {
            Debug.LogWarning($"US mesh override skipped for {file.Name}: {e.Message}");
            return null;
        }
    }

    static bool Invalid(Exception e) => e is IOException or UnauthorizedAccessException or JsonException or
        InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException;

    static Manifest ReadManifest()
    {
        try
        {
            var importRoot = Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ??
                Path.GetFullPath(Path.Combine(Application.DataRoot, "../../imported/cs"));
            var root = Path.GetFullPath(Path.Combine(importRoot, "../us/meshes"));
            var path = Path.Combine(root, "manifest.json");
            if (!File.Exists(path)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var data = document.RootElement;
            if (data.GetProperty("format_version").GetInt32() != 1 || data.GetProperty("coordinate_space").GetString() != "unity") return null;
            var meshes = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in data.GetProperty("meshes").EnumerateObject())
            {
                var value = property.Value;
                var filename = value.GetProperty("file").GetString();
                if (string.IsNullOrEmpty(filename) || Path.GetFileName(filename) != filename || filename.Contains('\\') || Path.GetExtension(filename) != ".mesh") continue;
                var bounds = value.GetProperty("bounds");
                Vector3 Vector(string name)
                {
                    var a = bounds.GetProperty(name);
                    if (a.GetArrayLength() != 3) throw new FormatException();
                    var v = new Vector3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
                    if (!float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)) throw new FormatException();
                    return v;
                }
                var center = Vector("center"); var size = Vector("size");
                if (size.x < 0 || size.y < 0 || size.z < 0) throw new FormatException();
                meshes.Add(Import.ObjectId.Plain(property.Name), new Entry(filename, value.GetProperty("source_sha256").GetString(),
                    value.GetProperty("output_sha256").GetString(), value.GetProperty("source_layout").Clone(),
                    value.GetProperty("layout").Clone(), center, size));
            }
            return new Manifest(root, meshes);
        }
        catch (Exception e) when (Invalid(e))
        {
            Debug.LogWarning($"US mesh manifest unavailable: {e.Message}");
            return null;
        }
    }

    static bool Compatible(JsonElement original, JsonElement replacement)
    {
        if (!Equal(original.GetProperty("streams"), replacement.GetProperty("streams"))) return false;
        foreach (var item in original.EnumerateObject())
            if (item.Name is not ("data" or "submeshes" or "streams") &&
                (!replacement.TryGetProperty(item.Name, out var value) || !Equal(item.Value, value))) return false;
        var before = original.GetProperty("submeshes"); var after = replacement.GetProperty("submeshes");
        if (before.GetArrayLength() != after.GetArrayLength()) return false;
        for (int i = 0; i < before.GetArrayLength(); i++)
            if (before[i].GetProperty("offset").GetInt32() != after[i].GetProperty("offset").GetInt32() ||
                after[i].GetProperty("count").GetInt32() > before[i].GetProperty("count").GetInt32()) return false;
        return true;
    }

    static bool ValidLayout(JsonElement layout, long length)
    {
        foreach (var item in layout.GetProperty("streams").EnumerateObject())
        {
            var s = item.Value;
            long offset = s.GetProperty("offset").GetInt32(), count = s.GetProperty("count").GetInt32(), width = s.GetProperty("width").GetInt32();
            if (offset < 0 || count < 0 || width < 1 || width > 4 || offset + count * width * 4 > length ||
                s.GetProperty("type").GetString() is not ("f" or "i")) return false;
        }
        foreach (var s in layout.GetProperty("submeshes").EnumerateArray())
        {
            long offset = s.GetProperty("offset").GetInt32(), count = s.GetProperty("count").GetInt32();
            if (offset < 0 || count <= 0 || count % 3 != 0 || offset + count * 4 > length) return false;
        }
        return true;
    }

    static bool Equal(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        if (a.ValueKind == JsonValueKind.Object)
        {
            if (a.EnumerateObject().Count() != b.EnumerateObject().Count()) return false;
            foreach (var p in a.EnumerateObject()) if (!b.TryGetProperty(p.Name, out var v) || !Equal(p.Value, v)) return false;
            return true;
        }
        if (a.ValueKind == JsonValueKind.Array)
        {
            if (a.GetArrayLength() != b.GetArrayLength()) return false;
            for (int i = 0; i < a.GetArrayLength(); i++) if (!Equal(a[i], b[i])) return false;
            return true;
        }
        return a.GetRawText() == b.GetRawText();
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
