using System;
using System.Linq;
using Godot;

namespace KatamariReroll.Host;

/// Launcher arguments plus, for Android (which strips them), the opt-in lines
/// of user://launch-args that adb can write (one argument per line). Debug and
/// test use only, e.g. `--start-mission MIS_01 --auto-roll` on a headset.
public static class LaunchArgs
{
    static string[] cached;
    public static string[] Get()
    {
        if (cached != null) return cached;
        var args = OS.GetCmdlineUserArgs();
        if (Godot.FileAccess.FileExists("user://launch-args"))
        {
            var extra = Godot.FileAccess.GetFileAsString("user://launch-args")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            GD.Print($"[launch-args] user://launch-args: {string.Join(' ', extra)}");
            args = args.Concat(extra).ToArray();
        }
        return cached = args;
    }
}
