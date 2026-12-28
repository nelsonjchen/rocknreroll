using System;
using System.IO;
using Godot;
using KatamariReroll.Import;
using KatamariReroll.Platform;

namespace KatamariReroll.Setup;

/// The app's first scene. It opens setup instead of the game when the
/// converted game-data is missing, was built from a different REROLL copy,
/// or was built by an older app (docs/release-plan.md, "Getting back to
/// setup"), and when ⌥ Option (macOS) or Shift (Windows) is held at launch. Otherwise it goes straight to
/// Host/boot.tscn. It names no recovered game type, so it runs before the
/// game code exists.
///
/// A development checkout (local/imported beside the project), Android, and
/// the KATAMARI_IMPORT / KATAMARI_DATA overrides boot straight away.
public partial class Launcher : Control
{
    // Back on Android's missing-data page leaves the app (quit_on_go_back is off for the game's own Back).
    bool missingData;
    public override void _Notification(int what)
    {
        if (what == NotificationWMGoBackRequest && missingData) GetTree().Quit();
    }

    const string Boot = "res://Host/boot.tscn";
    Vector2I gameSize;
    Window.ContentScaleModeEnum gameScaleMode;
    Window.ContentScaleAspectEnum gameScaleAspect;
    Vector2I gameScaleSize;

    public override void _Ready()
    {
        GD.Print($"[launcher] version {ProjectSettings.GetSetting("application/config/version").AsString()}");
        GD.Print($"[launcher] reflection JSON {System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault}");
        // Saves and logs (Godot's user://) and game-data (AppFolder) must share one folder.
        if (AppFolder.Dir is { } appDir)
        {
            bool same = string.Equals(Path.GetFullPath(appDir).TrimEnd('/', '\\'), Path.GetFullPath(OS.GetUserDataDir()).TrimEnd('/', '\\'),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (same) GD.Print($"[launcher] user folder {appDir}");
            else GD.Print($"[launcher] user folder mismatch: app {appDir}, Godot {OS.GetUserDataDir()}");
        }
        Host.WindowsFullScreen.Install(GetWindow());
        Host.EngineQuit.Install(GetTree().Root);
        Host.MacMenu.Install(this);
        // Opened from the disk image (or a translocated download): on macOS,
        // offer to move to Applications first. A Windows zip is runnable where
        // it was unpacked, so there is deliberately no equivalent prompt.
        if (!OS.HasFeature("macos") || !MoveToApplications.Offer(this, Continue)) Continue();
    }

    void Continue()
    {
        // Android has no setup: without the copied game data the game cannot start
        // (UnityHost reads its index.json first), so say so instead of a black screen.
        if (OS.HasFeature("android") && !File.Exists(Path.Combine(GameDataFolder.AndroidImport, "index.json")))
        {
            GD.PrintErr($"[launcher] no game data at {GameDataFolder.AndroidImport}");
            SetAnchorsPreset(LayoutPreset.FullRect);
            SetupScreen.ShowMissingData(this,
                "This device has no setup: the game data is made on a computer from your own copy of REROLL "
                + "and copied here. Copy it again, then reopen the app.");
            missingData = true;
            return;
        }
#if RECOVERED_ALC
        // A developer's rebuild, before the check below misses the game code.
        if (Host.RecoveredAssembly.Overridden) Host.RecoveredAssembly.EnsureLoaded();
#endif
        var (reason, reroll, oldCode) = Check();
        if (reason == null)
        {
            CallDeferred(MethodName.StartGame);
            return;
        }
        if (!Host.OneGame.StartSetup()) return;
        GD.Print($"[launcher] opening setup: {reason}");
        SetAnchorsPreset(LayoutPreset.FullRect);
        // The game stretches a 1280x720 viewport. Setup is laid out on a
        // 680x470 base, stretched to its window, so it stays sharp and full size on
        // Retina screens.
        var window = GetWindow();
        gameSize = window.Size;
        gameScaleMode = window.ContentScaleMode;
        gameScaleAspect = window.ContentScaleAspect;
        gameScaleSize = window.ContentScaleSize;
        window.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        window.ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
        window.ContentScaleSize = new Vector2I(680, 470);
        PadUi.Map(circleConfirms: false); // Godot's own menu actions have keyboard keys only
        var screen = new SetupScreen(this) { LastReroll = reroll };
#if RECOVERED_ALC
        screen.CodeInputs = CodeInputs;
#endif
        var args = new System.Collections.Generic.List<string>(OS.GetCmdlineUserArgs()) { "--reason", reason };
        if (reroll != null && Directory.Exists(reroll)) { args.Add("--reroll-dir"); args.Add(reroll); }
        if (oldCode) screen.OldCodeFrom = reroll;
        screen.Start(args.ToArray(), standalone: true);
        // The game sets this too; setup saves settings.json before the game starts.
        if (string.IsNullOrEmpty(UnityEngine.Application.UserRoot))
            UnityEngine.Application.UserRoot = Path.Combine(OS.GetUserDataDir(), "reroll");
        // The QA tour (--qa-output) walks every page with the real user folder: it never saves.
        if (args.Contains("--qa-output")) screen.Close = StartGame;
        else SettingsOverlay.WireSetup(screen, StartGame);
        if (reason == "code") screen.UpdateCode();
    }

#if RECOVERED_ALC
    static GameImport.CodeInputs CodeInputs() => Host.RecoveredAssembly.Inputs(ProjectSettings.GlobalizePath("res://"));
#endif

    /// Why setup must open, the REROLL folder the last build used, and whether
    /// another version of the app built the game code.
    static (string Reason, string Reroll, bool OldCode) Check()
    {
        if (OS.HasFeature("android")) return default;
        if (System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") != null || System.Environment.GetEnvironmentVariable("KATAMARI_DATA") != null) return default;
        var repo = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), ".."));
        if (Directory.Exists(Path.Combine(repo, "local/imported/cs"))) return default;
#if RECOVERED_ALC
        return CheckGameData(GameDataFolder.Root, Host.RecoveredAssembly.Overridden ? null : CodeInputs().Key);
#else
        return CheckGameData(GameDataFolder.Root);
#endif
    }

    /// `codeKey` names the game code this version of the app builds; null when it is compiled in.
    internal static (string Reason, string Reroll, bool OldCode) CheckGameData(string root, string codeKey = null)
    {
        var (reason, reroll) = NeedsSetup(root, codeKey);
        // The held key opens setup in place of a game that would start. When setup
        // is needed anyway it says why, and has no "Back to game".
        if (reason is null or "code" && SetupScreen.SetupKeyHeld()) return (OS.HasFeature("windows") ? "shift" : "option", reroll, reason == "code");
        return (reason, reroll, reason == "code");
    }

    static (string Reason, string Reroll) NeedsSetup(string root, string codeKey)
    {
        var record = GameImport.ReadRecord(root);
        var reroll = record?["reroll"]?.GetValue<string>();
        // Nothing converted yet: a new player gets the welcome page, not a repair notice.
        if (record == null && !Directory.Exists(Path.Combine(root, "cs"))) return ("first", null);
        if (record == null || reroll == null) return ("missing", reroll);
        if (record["version"]?.GetValue<int>() != GameImport.Version) return ("update", reroll);
        // Deleted, renamed, or on a drive that isn't connected.
        if (!Directory.Exists(Path.Combine(reroll, "katamari_Data"))) return ("moved", reroll);
        try
        {
            if (record["gameCode"]?.GetValue<string>() != GameImport.GameCode(reroll) || GameImport.FilesChanged(root, reroll)) return ("changed", reroll);
        }
        catch (UnauthorizedAccessException) { return ("blocked", reroll); }
        catch (IOException) { return ("changed", reroll); }
        if (GameImport.RebuildAsked(root)) return ("rebuild", reroll);
        bool withCode = codeKey != null;
        if (GameImport.Complete(root, reroll, withCode, codeKey)) return (GameImport.StillPlayable(reroll) ? null : "lacking", reroll);
        // Another version of the app built the game code; everything else stands.
        if (withCode && GameImport.Complete(root, reroll, withCode)) return ("code", reroll);
        return (GameImport.Unfinished(root, withCode) ? "unfinished" : "missing", reroll);
    }

    void StartGame()
    {
        var window = GetWindow();
        if (gameSize != default)
        {
            window.ContentScaleMode = gameScaleMode;
            window.ContentScaleAspect = gameScaleAspect;
            window.ContentScaleSize = gameScaleSize;
            window.Unresizable = false;
            // In full screen (Alt+Enter) the game sizes its window when it leaves it.
            if (!WindowService.FullScreen) window.Size = gameSize;
            window.Title = (string)ProjectSettings.GetSetting("application/config/name");
            if (!WindowService.FullScreen) window.MoveToCenter();
        }
        GetTree().ChangeSceneToFile(Boot);
    }
}
