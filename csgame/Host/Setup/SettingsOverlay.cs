using System;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host.Render;
using KatamariReroll.Host;

namespace KatamariReroll.Setup;

/// The port's Settings, shown over the paused game: from the "Rock and
/// Reroll" row on REROLL's options screen (TutorialReplay's extra rows) or
/// with ⌘, anywhere. It is the same screen as the standalone setup app
/// (SetupScreen), drawn in a centred 680x470 panel scaled to the window.
/// "Back to game" closes it and unpauses.
///
/// Switches are saved to settings.json (Platform.GameSettings) as they change.
public static class SettingsOverlay
{
    static CanvasLayer layer;
    static Control panel;
    static SetupScreen screen;
    static bool cancelHeld;

    public static bool IsOpen => Kept && layer.Visible;
    // Closed during an import, the screen stays, hidden, until the next Open.
    static bool Kept => layer != null && GodotObject.IsInstanceValid(layer);
    /// "Run setup again" is importing, behind the open or the closed panel.
    internal static bool Building => Kept && screen is { Building: true };

    /// ⌘, and the Mac's Settings… menu item.
    /// Not under the Mac's or Windows' file chooser, which has its own cancel: the file chosen in it would be lost.
    public static void Toggle()
    {
        if (!IsOpen) Open();
        else if (!screen.Choosing) Close();
    }

    /// ⌘, on a Mac, where Control is a game key; Ctrl+, (or the Windows key) elsewhere.
    internal static bool IsShortcut(InputEvent input, bool mac) =>
        input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Comma } key && (key.MetaPressed || key.CtrlPressed && !mac);

    /// Ctrl and comma are both controls that the player uses now: together they are play, as an Alt is that is one
    /// (WindowsFullScreen). REROLL's right stick click is left Ctrl, and its keyboard setup lets comma be a control.
    /// So is AltGr with that comma: its Ctrl is Windows' own, which the game doesn't get (NativeInputBackend.IsAltGrsControl).
    static bool IsPlay(InputEvent input, Window window) => input is InputEventKey { MetaPressed: false } && !window.GetTree().Paused
        && WindowsFullScreen.IsControl(UnityEngine.KeyCode.Comma)
        && (HeldControl(UnityEngine.KeyCode.LeftControl) || HeldControl(UnityEngine.KeyCode.RightControl)
            || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightAlt));
    static bool HeldControl(UnityEngine.KeyCode key) => UnityEngine.Input.GetKey(key) && WindowsFullScreen.IsControl(key);

    /// Hooks the shortcut on the game window. Called once at startup.
    public static void InstallShortcut(Window window)
    {
        window.WindowInput += input =>
        {
            if (IsOpen && IsPanelKey(input)) keyPressed = true;
            if (IsShortcut(input, NativeInputBackend.Mac) && (IsOpen || !IsPlay(input, window)))
            {
                Toggle();
                window.SetInputAsHandled();
            }
            // Circle/B (and Esc) close the panel like its "Back to game"
            // button, so a pad player who opened it from the pause screen can
            // leave it. It closes on the release, so the game never sees the
            // button held when it resumes (on the options screen Circle/B
            // would also back out). An open dropdown and a file chooser keep their own cancel.
            else if (IsOpen && input.IsActionPressed(EngineValues.Keep("ui_cancel")) && !input.IsEcho() &&
                     !screen.Choosing && !window.GetEmbeddedSubwindows().Any(sub => sub.Visible))
            {
                cancelHeld = true;
                window.SetInputAsHandled();
            }
            else if (IsOpen && cancelHeld && input.IsActionReleased(EngineValues.Keep("ui_cancel")))
            {
                Close();
                window.SetInputAsHandled();
            }
        };
    }

    public static void Open(string tab = "Play")
    {
        if (IsOpen || Engine.GetMainLoop() is not SceneTree tree) return;
        if (Kept)
        {
            layer.Visible = true;
            if (screen.ShowUnfinishedBuild()) { Enter(tree); return; }
            layer.QueueFree();
        }
        layer = new CanvasLayer { Name = EngineValues.Keep("RockAndRerollSettings"), Layer = 120, ProcessMode = Node.ProcessModeEnum.Always };
        // Strong enough that REROLL's bright hint bar recedes behind the panel.
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.85f), MouseFilter = Control.MouseFilterEnum.Stop };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(dim);

        panel = new Control { Size = new Vector2(680, 470), ClipContents = true };
        layer.AddChild(panel);
        tree.Root.AddChild(layer);
        Enter(tree);
        screen = new SetupScreen(panel) { Close = Close, OverGame = true, BuildEnded = () => BackgroundPause.Apply(tree) };
#if RECOVERED_ALC
        // This app loads its game code from game-data: "Run setup again"
        // rebuilds it too.
        screen.CodeInputs = () => Host.RecoveredAssembly.Inputs(ProjectSettings.GlobalizePath("res://"));
#endif
        screen.GameControls = SettingsControls.Rows;
        screen.GameControlsNote = () => SaveFlow.Playing ? SettingsControls.Note : SettingsControls.TitleNote;
        screen.GameVolumes = SettingsControls.Volumes;
        screen.GameVolumesNote = () => SaveFlow.Playing ? SettingsControls.VolumesNote : SettingsControls.TitleNote;
        screen.PromptIcon = SettingsControls.PromptIcon;
        screen.IsPromptKey = SettingsControls.IsPromptKey;
        screen.FlipPromptIcons = true;
        // "Run setup again" starts from the copy the game was built from, as the launcher does.
        var reroll = Import.GameImport.ReadRecord(Platform.GameDataFolder.Root)?["reroll"]?.GetValue<string>();
        screen.LastReroll = reroll;
        screen.Start(reroll == null ? Array.Empty<string>() : new[] { "--reroll-dir", reroll }, standalone: false);
        Wire(screen);
        screen.SessionSlot = () => SaveFlow.CurrentSlot;
        screen.HasImportedDisc = UsImportComplete;
        screen.HasImportedFilms = HasUsFilms;
        // Legacy profiles infer the choice from the cache until the player
        // explicitly adds or removes a disc. Opening Settings only reads it.
        if (HasUsDisc())
            screen.UseImportedDisc("Imported US PS2 disc");
        screen.UseWaitingDisc(Platform.GameSettings.GetString(WaitingDisc, ""));
        screen.ShowSettings(tab);
    }

    static void Fit()
    {
        if (!Kept) return;
        var visible = layer.GetViewport().GetVisibleRect().Size;
        float scale = Math.Min(visible.X * 0.8f / 680f, visible.Y * 0.85f / 470f);
        panel.Scale = new Vector2(scale, scale);
        panel.Position = (visible - panel.Size * scale) / 2;
    }

    /// Pauses the game under the panel and fits it to the window, now and when the window changes.
    static void Enter(SceneTree tree)
    {
        Fit();
        tree.Root.SizeChanged += Fit;
        tree.Paused = true;
        cancelHeld = keyPressed = false;
        prompts = SettingsControls.PromptState();
        tree.ProcessFrame += FollowPad;
        PadUi.Map(PadUi.CircleConfirms());
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    /// Another pad, or the keyboard, under the open panel: the footer shows its buttons, and they confirm and cancel as shown.
    static void FollowPad()
    {
        if (!IsOpen) return;
        SettingsControls.FollowDevice(keyPressed);
        keyPressed = false;
        var now = SettingsControls.PromptState();
        if (now == prompts) return;
        prompts = now;
        PadUi.Map(PadUi.CircleConfirms());
        screen.RedrawLegend();
    }
    static int prompts;
    static bool keyPressed;

    static readonly StringName[] menuActions = { "ui_accept", "ui_cancel", "ui_up", "ui_down", "ui_left", "ui_right", "ui_focus_next", "ui_focus_prev" };
    /// A key the panel answers, not one of the Mac's or Windows' shortcuts.
    static bool IsPanelKey(InputEvent input) =>
        input is InputEventKey { Pressed: true, Echo: false, MetaPressed: false, CtrlPressed: false, AltPressed: false } key &&
        (menuActions.Any(action => key.IsAction(action)) || SettingsControls.IsPromptKey("L1", key) || SettingsControls.IsPromptKey("R1", key));

    /// Connects a Settings screen to settings.json (Platform.GameSettings). Call
    /// after Start, so building the screen doesn't overwrite saved values.
    /// Names no game type: first-run setup uses it before the game code exists.
    public static void Wire(SetupScreen screen)
    {
        WhereToChange.Language = () => Platform.StandaloneSettings.GameLanguage;
        WhereToChange.SoundOn = () => Host.AudioOutput.Enabled;
        screen.LoadSetting = key => Keys.TryGetValue(key, out var name) ? Read(name) : null;
        // TrySet: a save that fails is logged and still applies this session, so
        // the screen and the game agree; the rest of the switches still save.
        // Autosave held off after a damaged settings.json isn't the preset's: the row says Custom, and the preset can be picked.
        screen.HasSetting = key => Keys.TryGetValue(key, out var name) && (Platform.GameSettings.Has(name) || key == "autosave" && Platform.GameSettings.AutosaveHeld);
        screen.SaveSetting = (key, on) =>
        {
            if (!Keys.TryGetValue(key, out var name)) return;
            if (key == "sound") { Host.AudioOutput.Choose(on); return; }
            Platform.GameSettings.TrySet(name, on);
            if (key == "easyart") Host.TutorialFixes.EasyArt = Host.TutorialFixes.EasyArtFlag || on;
        };
        screen.LoadChoice = key => Platform.GameSettings.GetString(key, "auto");
        screen.SaveChoice = (key, value) => Platform.GameSettings.TrySet(key, value);
        screen.LoadSlot = () => Platform.GameSettings.GetInt("lastSlot", -1) is >= 0 and <= 2 and var slot ? slot : -1;
        screen.SaveSlot = slot => { Platform.GameSettings.NextSlotPicked = true; Platform.GameSettings.TrySet("lastSlot", slot); };
        screen.HasSave = () => Enumerable.Range(0, 3).Any(HasSave);
        screen.HasLastGame = () => HasSave(Platform.GameSettings.GetInt("lastSlot", -1));
        screen.LoadPreset = () => Platform.GameSettings.Preset;
        screen.SavePreset = value => Platform.GameSettings.TrySet("preset", value);
        // Only a change is written: most builds have no disc.
        screen.SaveWaitingDisc = path => { if (path != Platform.GameSettings.GetString(WaitingDisc, "")) Platform.GameSettings.TrySet(WaitingDisc, path); };
        screen.SaveDisc = present => Platform.GameSettings.TrySet("usDisc", present);
    }

    const string WaitingDisc = "usDiscWaiting";

    /// REROLL's file for a slot (0-2), or its backup (SafeSave), without the game's own types.
    /// Whether it can be read is only known in the game.
    static bool HasSave(int slot)
    {
        if (slot is < 0 or > 2) return false;
        var path = Path.Combine(UnityEngine.Application.persistentDataPath, "Saved/SaveGames",
            Platform.StandaloneProfile.AccountId, "Save", "saveData" + new[] { "ONE", "TWO", "THREE" }[slot]);
        return new[] { path, path + ".bak" }.Any(file => new FileInfo(file) is { Exists: true, Length: > 0 });
    }

    /// The app's setup (Launcher) before the game starts: the same settings as
    /// the in-game screen, starting from the saved ones. On the first run (no
    /// settings.json, or an empty one, read successfully), closing saves every
    /// switch as shown, so the preset's promises (Chef's autosave, autoload)
    /// hold even if the player changed nothing. The US switches are saved only
    /// when on: off is what a profile without them falls back to unless
    /// KATAMARI_US_MODE says otherwise, and that must keep working. Any other
    /// profile (a legacy one with only language or usLocalization, or one that
    /// couldn't be read) loads its values and is not written over.
    public static void WireSetup(SetupScreen screen, Action startGame)
    {
        Wire(screen);
        // Q and E, before the game has keys of its own.
        screen.IsPromptKey = (prompt, key) => NativeInputBackend.Code(key) == (prompt == "L1" ? UnityEngine.KeyCode.Q : UnityEngine.KeyCode.E);
        // REROLL's button pictures come with the game: until then a pad's buttons go by name.
        screen.PadPrompt = PadUi.ButtonName;
        // Extras an earlier build made: the game goes on using them, so setup shows them too.
        if (Platform.GameSettings.Get("usDisc", true) && Import.GameImport.HasUsExtras(Platform.GameDataFolder.Root))
            screen.UseImportedDisc("Imported US PS2 disc");
        screen.HasImportedFilms = () => Import.GameImport.HasUsFilms(Path.Combine(Platform.GameDataFolder.Root, "us"));
        screen.UseWaitingDisc(Platform.GameSettings.GetString(WaitingDisc, ""));
        bool firstRun = Platform.GameSettings.IsFirstRun();
        // The preset again, now that the extras are known; or the saved switches.
        if (firstRun) screen.ApplyPreset(); else screen.LoadSaved();
        screen.Close = () =>
        {
            // Each change was saved when it was made, a preset with all its switches: only what isn't there yet is left.
            // Another copy of the app, open in setup too, may have saved a whole choice meanwhile.
            if (firstRun) Platform.GameSettings.Reread();
            if (firstRun && !Platform.GameSettings.Has("preset"))
                screen.SaveAll((key, on) => !screen.HasSetting(key) && (on || !UsKeys.Contains(key)));
            startGame();
        };
    }

    // Switches whose absence falls back to usLocalization / KATAMARI_US_MODE.
    static readonly string[] UsKeys = { "dub", "voices", "signs", "tutorialsong" };

    /// Settings screen switch -> settings.json key.
    static readonly System.Collections.Generic.Dictionary<string, string> Keys = new()
    {
        ["smooth"] = "smoothMotion", ["padsharing"] = "padSharing", ["smoothglobe"] = "smoothGlobe",
        ["easyart"] = "tutorialEasyArt", ["padcolors"] = "padColors", ["kinglines"] = "kingKeyboardLines", ["dub"] = "usDub", ["voices"] = "usVoices", ["signs"] = "usSigns", ["tutorialsong"] = "usTutorialSong",
        ["autosave"] = "autosave", ["autoload"] = "autoload", ["widescreen"] = "wideScreen",
        ["pauseretry"] = "pauseRetry", ["tutorialreplay"] = "tutorialReplay", ["planetmenu"] = "planetMenu", ["sound"] = Host.AudioOutput.SoundSetting,
    };

    static bool? Read(string name) => name switch
    {
        "smoothMotion" => Platform.GameSettings.SmoothMotion,
        "padSharing" => Platform.GameSettings.PadSharing,
        "smoothGlobe" => Platform.GameSettings.SmoothGlobe,
        "tutorialEasyArt" => Platform.GameSettings.TutorialEasyArt,
        "padColors" => Platform.GameSettings.PadColors,
        "kingKeyboardLines" => Platform.GameSettings.KingKeyboardLines,
        "usDub" => Platform.GameSettings.UsDub,
        "usVoices" => Platform.GameSettings.UsVoices,
        "usSigns" => Platform.GameSettings.UsSigns,
        "usTutorialSong" => Platform.GameSettings.UsTutorialSong,
        "autosave" => Platform.GameSettings.Autosave,
        "autoload" => Platform.GameSettings.Autoload,
        "wideScreen" => Platform.GameSettings.WideScreen,
        "pauseRetry" => Platform.GameSettings.PauseRetry,
        "tutorialReplay" => Platform.GameSettings.TutorialReplay,
        "planetMenu" => Platform.GameSettings.PlanetMenu,
        "sound" => Host.AudioOutput.Enabled,
        _ => null,
    };

    /// The US disc extras apply: a disc was imported and not removed in Settings.
    public static bool HasUsDisc() => Platform.GameSettings.Get("usDisc", true) && UsImportExists();

    /// The dub can be heard: the disc's films were imported too.
    public static bool HasUsFilms() => Import.GameImport.HasUsFilms(UsImport);

    /// The importers write under imported/us.
    static string UsImport => Path.GetFullPath(Path.Combine(System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")
        ?? Path.Combine(UnityEngine.Application.DataRoot, "../../imported/cs"), "../us"));

    /// The import got as far as the list of its voices, which the game needs and which is written after them.
    static bool UsImportComplete() => File.Exists(Path.Combine(UsImport, "voices", "manifest.json"));

    /// The US PS2 disc has been imported, at least in part.
    static bool UsImportExists()
    {
        var us = UsImport;
        try
        {
            var movies = Path.Combine(us, "movies");
            var voices = Path.Combine(us, "voices");
            return (Directory.Exists(movies) && Directory.EnumerateFiles(movies, "*.ogv").Any())
                || (Directory.Exists(voices) && Directory.EnumerateFiles(voices, "*.wav").Any());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Close()
    {
        if (!IsOpen) return;
        var tree = layer.GetTree();
        if (tree != null) { tree.Root.SizeChanged -= Fit; tree.ProcessFrame -= FollowPad; }
        if (screen.Building) layer.Visible = false;
        else
        {
            layer.QueueFree();
            layer = null;
        }
        cancelHeld = false;
        SettingsControls.StopVolumeExample();
        TutorialReplay.PanelClosed();
        SaveFlow.SettingsClosed();
        if (tree != null) BackgroundPause.Apply(tree);
    }
}
