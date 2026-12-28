using System;
using System.IO;
using System.Text.Json;

namespace KatamariReroll.Host.UsMode;

public static class LocalizationSettings
{
    public static bool ReadFlag(string path, string key, string environmentValue)
    {
        if (environmentValue == "1") return true;
        try
        {
            using var settings = JsonDocument.Parse(File.ReadAllText(path));
            return settings.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }
}
