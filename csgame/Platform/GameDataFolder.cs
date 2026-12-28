using System.IO;
using Godot;

namespace KatamariReroll.Platform;

/// Where the setup build puts the converted game data, shared by the setup
/// app and the game. It sits in the game's user folder (saves and settings
/// live beside it), which the setup app reaches by name because its own
/// Godot user folder differs.
public static class GameDataFolder
{
    /// csgame/project.godot's custom_user_dir_name.
    public const string AppDirName = AppFolder.Name;

    public static string AppDir => OS.HasFeature("android") ? OS.GetUserDataDir() : AppFolder.Dir;

    /// game-data/: build.json, cs/ (Unity data) and reroll/audio/.
    /// KATAMARI_GAME_DATA (tests) puts it elsewhere.
    /// Android's game-data/ (copied from a computer),
    /// and the Unity data import inside it, which the game needs to start.
    public static string AndroidData => Path.Combine(OS.GetUserDataDir(), "game-data");
    public static string AndroidImport => System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? Path.Combine(AndroidData, "cs");

    public static string Root => System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA") is { Length: > 0 } custom
        ? custom : Path.Combine(AppDir, "game-data");
}
