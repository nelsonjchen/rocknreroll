using System.IO;
using Godot;

namespace KatamariReroll.Host;

/// The port was renamed from "KATAMARI DAMACY REROLL" to "Katamari Damacy: Rock and Reroll"
/// (since 2026-12-03 "Rock and Reroll for Katamari Damacy") and keeps its user data in its own folder
/// instead of Godot's app_userdata. Bring saves, settings and the audio choice
/// across once; caches and logs are rebuilt.
public static class RenamedUserData
{
    const string OldName = "KATAMARI DAMACY REROLL", NewName = "Rock and Reroll for Katamari Damacy";
    static readonly string[] Kept = { "reroll", "audio.cfg" };

    public static void Migrate()
    {
        // Only the renamed game itself: test projects host the game under their own names.
        if ((string)ProjectSettings.GetSetting("application/config/name") != NewName) return;
        var current = OS.GetUserDataDir();
        var old = Path.Combine(OS.GetDataDir(), "Godot", "app_userdata", OldName);
        if (!Directory.Exists(old)) return;
        Directory.CreateDirectory(current);
        foreach (var name in Kept)
        {
            string from = Path.Combine(old, name), to = Path.Combine(current, name);
            if (File.Exists(to) || Directory.Exists(to)) continue;
            if (Directory.Exists(from)) Directory.Move(from, to);
            else if (File.Exists(from)) File.Move(from, to);
            else continue;
            GD.Print($"[user-data] moved {name} from {old}");
        }
    }
}
