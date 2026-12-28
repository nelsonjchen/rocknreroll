using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host.Render;
using static Godot.Control;

namespace KatamariReroll.Setup;

/// The first-run setup and the Settings screens (docs/release-plan.md), laid
/// out on a 680x470 base. The launcher shows setup in the app's window; in the
/// game, Settings opens over the paused game (SettingsOverlay).
///
/// Setup finds REROLL (Steam's folders, a dropped or chosen folder, or
/// --reroll-dir), checks its game code's hash and builds the game data with
/// Import.GameImport (StartBuild).
///
/// --qa-output DIR walks every screen, saves one PNG per screen and quits.
/// Only that tour, or a run without a REROLL folder, simulates the build.
public sealed class SetupScreen
{
    /// Setting key for the PlayStation confirm button: "auto" (default),
    /// "cross" or "circle". Here so the standalone setup tool builds without Host.
    public const string PsConfirmSetting = "psConfirm";

    readonly Control root;
    /// In the game: closes the overlay ("Back to game", "Play"). Null in the
    /// standalone app, where those buttons quit.
    public System.Action Close;
    bool InGame => Close != null;
    /// The Settings panel over the running game (SettingsOverlay), which closes itself on B and Esc.
    /// In setup, Close starts the game, and Settings goes back to setup's page.
    public bool OverGame;

    public SetupScreen(Control root) { this.root = root; }

    void Finish() { if (Close != null) Close(); else root.GetTree().Quit(); }

    /// Opens straight onto a Settings tab (the game's options row and ⌘,).
    /// The game's saved settings, keyed by the switch names used here
    /// ("smooth", "padsharing", "dub", ...). Null when no host supplies
    /// settings: then switches only change the screen.
    public Func<string, bool?> LoadSetting;
    public Action<string, bool> SaveSetting;
    /// Keeps the path of the US disc a build is to import, "" for none: a build that is quit before then goes on with it.
    public Action<string> SaveWaitingDisc;
    /// Whether the switch was ever saved; one that wasn't is the preset's.
    public Func<string, bool> HasSetting;
    /// The slot to continue, 0-2, or -1 for the newest save.
    public Func<int> LoadSlot;
    public Action<int> SaveSlot;
    /// The slot of the game being played (-1 when none yet), where autosave writes while it is on; read-only.
    public Func<int> SessionSlot;
    /// Saves whether a US disc is added (its own setting, not the import cache).
    public Action<bool> SaveDisc;
    /// In the game: whether the extras of a disc imported before are all there. Null in setup.
    public Func<bool> HasImportedDisc;
    /// Whether the films of a disc imported before are there: a damaged disc can give everything but them.
    public Func<bool> HasImportedFilms;
    /// Whether a saved game is there to go on with.
    public Func<bool> HasSave;
    /// Whether the last-played one is known and there: only that one loads by itself.
    public Func<bool> HasLastGame;
    public Func<string> LoadPreset;
    public Action<string> SavePreset;
    /// Saved multiple-choice settings by settings.json key (the PlayStation
    /// confirm button). Null when no host supplies settings.
    public Func<string, string> LoadChoice;
    public Action<string, string> SaveChoice;
    string psConfirm = "auto";

    /// Switches for features that aren't built yet: shown, but greyed out.
    static readonly HashSet<string> NotBuilt = new();

    /// In the game: an imported US PS2 disc, so the US switches can be used.
    public void UseImportedDisc(string name) { disc = Disc.Image; discName = name; discVerdict = "known"; discPath = null; }

    public void ShowSettings(string tab = "Play")
    {
        LoadSaved();
        settings = true;
        settingsTab = tab;
        Render();
    }
    // ---- palette (matches the mockup) ----
    static readonly Color Ground = new("#0d1230"), Panel = new("#161d45"), Raised = new("#1f2858"),
        Line = new("#2f3a78"), Ink = new("#eef0ff"), Mute = new("#9aa3d6"), Body = new("#d6daf7"),
        Pink = new("#ff5fa2"), PinkInk = new("#2a0618"), Lime = new("#b6f04a"), Amber = new("#ffc54d"), Red = new("#ef3a3a");
    static readonly Color[] Rainbow = { new("#2e7cf6"), new("#ffd400"), new("#ef3a3a"), new("#ff9d1c"), new("#24b24b"), new("#8a3fd1") };

    const string AppId = "848350", DepotId = "848351";
    const string KnownGameCode = "b8e181cf130b6fddb3670f03af6c15ecf8bc2e22689ea6ccc9624dee1c4de03b";
    static bool Windows => RerollSearch.Windows;

    enum Preset { Chef, Original }
    enum Disc { None, Image, Drive }

    int step;            // 0 Welcome, 1 Find REROLL, 2 Disc, 3 Preset, 4 Build, 5 Ready
    int guide;           // Find REROLL, not found: 0 install/open console, 1 download command
    bool settings;
    string settingsTab = "Play";
    string refocusTab;   // a tab picked in the list keeps the focus there
    Control railFocus;
    string licenseView;  // About: "godot", "others" or null (closed)
    string licensePress; // the one whose button was just pressed
    string rerollDir;    // a verified REROLL folder, or null
    string rerollHash;   // its game-code hash when found
    bool codeUnfinished; // the file of that code is still (partly) blank, or cut short: no version of its own
    bool Unsupported => rerollHash != KnownGameCode && !codeUnfinished;
    string pickedDir;    // the one the player chose or dropped last
    string blockedDir;   // a REROLL folder whose files the app isn't allowed to read, or null
    List<string> rerollMissing = new();  // files it lacks (a download still running, or cut short)
    List<string> rerollGaps = new();     // files with a long blank part: unfinished, or a mod's
    readonly HashSet<string> gapsAccepted = new(); // those the player said to use as they are, in any folder
    List<string> GapsOpen => rerollGaps.Where(gap => !gapsAccepted.Contains(gap)).ToList();
    bool RerollReady => rerollHash == KnownGameCode && rerollMissing.Count == 0 && GapsOpen.Count == 0;
    string problem;      // why the folder or disc just picked can't be used; until the next pick or page
    Disc disc;
    string discName;
    // The .iso or mounted disc folder, for the build's US stage (null when
    // the game reopens setup with an already imported disc).
    string discPath;
    string discVerdict;  // "known", "other", "unreadable" or "blocked" (the app isn't allowed to read it)
    // Why setup opened again after the first run: "option" (Option held at launch),
    // "shift" (Shift held at launch on Windows),
    // "rerun" (Settings → Run setup again), "unfinished", "missing", "changed", "lacking", "blocked" or "update" (opened by itself).
    // "first", the launcher's reason on a new install, is the plain first run.
    string openReason;
    bool Asked => openReason is "option" or "shift" or "rerun"; // by the player, over a game that works
    Preset preset = Preset.Chef;
    bool built;
    readonly Dictionary<string, bool> toggles = new();

    Theme theme;
    VBoxContainer rail, content;
    ScrollContainer scroll;
    HBoxContainer actions;
    Label heading;
    double pollTimer;
    string qaOutput;

    static readonly string[] Steps = { "Welcome", "Find REROLL", "US PS2 disc", "Preset", "Build", "Play" };
    static readonly string[] AllTabs = { "Play", "Controls", "Presentation", "US disc extras", "Saves", "Advanced", "About" };
    /// Controls shows only in the game, which supplies its rows.
    IEnumerable<string> Tabs => GameControls == null ? AllTabs.Where(tab => tab != "Controls") : AllTabs;

    /// A multiple-choice row the game supplies (Settings → Controls): the
    /// game's own setting, read and written through the game, so this screen
    /// names no game type. A disabled row shows DisabledNote instead of a choice.
    public sealed class GameChoice
    {
        public string Label;
        public string[] Options;
        public Func<int> Get;
        public Action<int> Set;
        public Func<bool> Enabled;
        public string DisabledNote;
    }
    /// A 0-1 level the game supplies (Settings → Play, under Sound): the game's
    /// own volume, read and written through the game. Step is the game's own increment.
    public sealed class GameLevel
    {
        public string Label;
        public Func<float> Get;
        public Action<float> Set;
        public float Step = 0.01f;
    }
    /// Volume rows shown under Sound while the game runs. Null shows none.
    public Func<IReadOnlyList<GameLevel>> GameVolumes;
    public Func<string> GameVolumesNote;
    /// The Controls tab's rows and its footnote, from the game. Null hides the tab.
    public Func<IReadOnlyList<GameChoice>> GameControls;
    public Func<string> GameControlsNote;
    /// The game's own button picture for a prompt in the footer: "L1", "R1",
    /// "Enter" or "Cancel", as REROLL draws it for the pad (or keys) in use.
    /// Null, or a null picture, falls back to a keycap. Smooth, when set, keeps the
    /// picture smooth at the size its control is drawn.
    public Func<string, (Texture2D Texture, Action<TextureRect> Smooth)> PromptIcon;
    /// The name of a prompt's button on this pad (its Godot device), for a keycap where there is no picture. Null: keys only.
    public Func<string, int, string> PadPrompt;
    int padInUse = -1; // the device pressed last, or -1 for the keyboard
    /// The PromptIcon pictures are stored upside down (REROLL's, from Unity).
    public bool FlipPromptIcons;
    /// Whether a key press is the game's key for "L1" or "R1" (the keys its
    /// pictures show). Null: Q and E, REROLL's default keys on QWERTY.
    public Func<string, InputEventKey, bool> IsPromptKey;

    /// Settings: the next (+1) or previous (-1) tab, focusing its first control.
    /// L1/R1 on a pad; on the keyboard the game's keys for them (IsPromptKey), else Q/E.
    public void CycleTab(int direction)
    {
        if (!settings) return;
        var tabs = Tabs.ToList();
        int index = Math.Max(0, tabs.IndexOf(settingsTab));
        settingsTab = tabs[(index + direction + tabs.Count) % tabs.Count];
        licenseView = null;
        problem = null;
        Render();
    }

    /// Builds the screen. `standalone`: this window is the setup app, so size
    /// and lock it; otherwise the root is a panel inside the game.
    public void Start(string[] args, bool standalone)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--qa-output") qaOutput = args[++i];
            else if (args[i] == "--qa-build") qaRealBuild = true;
            else if (args[i] == "--code-from")
            {
                // Standalone setup app: rebuild the game code for a split game
                // build (csgame folder, then its assemblies with --code-ref).
                var project = args[++i];
                var refs = new List<string>();
                CodeInputs = () => new KatamariReroll.Import.GameImport.CodeInputs
                {
                    SourcesJson = File.ReadAllText(Path.Combine(project, "recovered-sources.json")),
                    EditListJson = File.ReadAllText(Path.Combine(project, "patches/recovered.editlist.json")),
                    References = refs,
                };
                codeRefs = refs;
            }
            else if (args[i] == "--code-ref") codeRefs?.Add(args[++i]);
            else if (args[i] == "--reroll-dir") TryUse(args[++i]);
            else if (args[i] == "--reason") openReason = args[++i];
            // QA: the language of setup's "change it later" lines (english, japanese, ...).
            else if (args[i] == "--qa-language") { var chosen = args[++i]; WhereToChange.Language = () => chosen; }
            else if (args[i] == "--disc")
            {
                // Adds a US PS2 disc (.iso or mounted disc folder), as the disc step does.
                var target = args[++i];
                UseDisc(Directory.Exists(target) ? Disc.Drive : Disc.Image, target);
            }
            else if (args[i] == "--check-disc")
            {
                // Prints the US-disc verdict for an .iso or a mounted disc folder, then quits.
                var target = args[++i];
                UseDisc(Directory.Exists(target) ? Disc.Drive : Disc.Image, target);
                GD.Print($"check-disc {target}: {discVerdict}");
                root.GetTree().Quit(discVerdict == "known" ? 0 : 1);
                return;
            }
        }
        if (rerollDir == null) TrySteam();
        // In the shipped app the game checks this at launch and opens setup instead of booting.
        if (openReason == null && SetupKeyHeld()) openReason = Windows ? "shift" : "option";

        var window = root.GetWindow();
        Action<double> follow = null;
        if (standalone)
        {
            window.Title = "Rock and Reroll for Katamari Damacy — Setup";
            // 850x588 points (the 680x470 layout drawn 25% larger) on any
            // display: Godot sizes windows in pixels, so multiply by the
            // window's pixels per point (2 with a Retina screen connected,
            // 1 otherwise), and again when the screens' scale changes.
            bool placed = false;
            float fitted = 0;
            void Fit()
            {
                // Alt+Enter on Windows; the window keeps its size for the way back.
                if (window.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen) return;
                const float Zoom = 1.25f;
                float scale = fitted = ScreenScale(window.CurrentScreen);
                var size = new Vector2I((int)(680 * Zoom * scale), (int)(470 * Zoom * scale));
                if (qaOutput != null || DisplayServer.GetName() == "headless") { window.Size = size; return; }
                // Windows' scaling can make that taller than the screen: the buttons would be behind the taskbar.
                var usable = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
                var topLeft = DisplayServer.WindowGetPosition() - DisplayServer.WindowGetPositionWithDecorations();
                var borders = DisplayServer.WindowGetSizeWithDecorations() - DisplayServer.WindowGetSize();
                (size, var centre) = FitScreen(size, usable, borders, topLeft);
                if (window.Size != size) window.Size = size;
                // Later (another screen, or its scale changed) it stays where the player put it, if all of it shows.
                if (!placed || !usable.Encloses(new Rect2I(window.Position - topLeft, size + borders))) window.Position = centre;
                placed = true;
            }
            window.Unresizable = true; // first: it changes the frame
            Fit();
            StartPicture.Redraw();
            window.DpiChanged += Fit;
            root.TreeExiting += () => window.DpiChanged -= Fit;
            // Windows has no such signal. The window is fitted once it lies still: not while the player drags it across.
            var (place, still) = (window.Position, 0.0);
            follow = delta =>
            {
                still = window.Position == place ? still + delta : 0;
                place = window.Position;
                if (still < .3 || ScreenScale(window.CurrentScreen) == fitted) return;
                if (window.Mode != Window.ModeEnum.Minimized || DisplayServer.GetName() == "headless") Fit(); // without a screen it counts as minimized
            };
        }
        window.FilesDropped += OnFilesDropped;
        root.TreeExiting += () => window.FilesDropped -= OnFilesDropped;
        root.AddChild(new PadUi.Watch());
        window.WindowInput += OnWindowInput;
        root.TreeExiting += () => window.WindowInput -= OnWindowInput;
        var tree = root.GetTree();
        void Tick() { double delta = root.GetProcessDeltaTime(); follow?.Invoke(delta); Process(delta); PhysicsProcess(delta); }
        tree.ProcessFrame += Tick;
        root.TreeExiting += () => tree.ProcessFrame -= Tick;

        BuildTheme();
        root.Theme = theme;
        BuildFrame();
        ApplyPreset();
        Render();
        if (qaOutput != null) _ = QaTourLogged();
    }

    /// Window pixels per point on a screen. The first-run contract stands in for it.
    internal static Func<int, float> ScreenScale = Platform.DisplayDensity.PixelsPerPoint;

    /// `size` made smaller, in its own shape, to fit `usable` with the window's frame round it, and the place
    /// that centres it there. `usable` is the screen without the taskbar, or the menu bar and Dock.
    internal static (Vector2I Size, Vector2I Position) FitScreen(Vector2I size, Rect2I usable, Vector2I borders, Vector2I topLeft)
    {
        var room = usable.Size - borders;
        if (room.X <= 0 || room.Y <= 0) return (size, usable.Position); // no screen (headless)
        float fit = Mathf.Min(1f, Mathf.Min((float)room.X / size.X, (float)room.Y / size.Y));
        if (fit < 1) size = new Vector2I((int)(size.X * fit), (int)(size.Y * fit));
        return (size, usable.Position + topLeft + (room - size) / 2);
    }

    // Controls rows that can turn on or off while they show (Vibration, with a pad's plug), as drawn.
    readonly List<(Func<bool> Enabled, bool On)> shownChoices = new();

    // Shift is the Windows escape hatch into setup; macOS keeps its shipped
    // Option behaviour exactly. Kept here so the launcher and setup screen
    // cannot disagree about why setup opened, and so the standalone setup app
    // builds without the launcher.
    // Godot knows only keys pressed since the app was there, so the system is asked too.
    internal static bool SetupKeyHeld() => (OS.HasFeature("windows") ? Input.IsKeyPressed(Key.Shift) : Input.IsKeyPressed(Key.Alt)) || SystemKeyHeld();

    /// Whether the key is down now, whatever window it was pressed in. Not in test runs, where whoever uses the
    /// computer may be typing. The first-run contract stands in for it.
    internal static Func<bool> SystemKeyHeld = () =>
    {
        if (DisplayServer.GetName() == "headless" || System.Environment.GetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS") == "1") return false;
        if (OperatingSystem.IsWindows()) return (GetAsyncKeyState(0x10) & 0x8000) != 0; // VK_SHIFT
        return OperatingSystem.IsMacOS() && (CGEventSourceKeyState(0, 58) || CGEventSourceKeyState(0, 61)); // left and right Option
    };
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [return: MarshalAs(UnmanagedType.I1)] static extern bool CGEventSourceKeyState(int source, ushort key);

    void Process(double delta)
    {
        if (settings && settingsTab == "Controls" && shownChoices.Exists(choice => choice.Enabled() != choice.On))
        {
            if (rail.IsAncestorOf(root.GetViewport().GuiGetFocusOwner() ?? root)) refocusTab = settingsTab;
            Render();
        }
        // Waiting for Steam's download (or install): look for the files every two seconds.
        if (settings || step != 1 || (rerollDir != null && RerollReady) || qaOutput != null) return;
        pollTimer += delta;
        if (pollTimer < 2) return;
        pollTimer = 0;
        if (rerollDir != null)
        {
            // Found before Steam had written all of it: carry on when it changes, or when Steam finished another.
            // One the player picked is only left when it is gone, or emptied: the folder itself can stay behind.
            var before = (rerollDir, rerollHash, rerollMissing.Count, rerollGaps.Count);
            if (!Directory.Exists(Path.Combine(rerollDir, "katamari_Data")))
            {
                (rerollDir, rerollHash, codeUnfinished, rerollMissing, rerollGaps) = (null, null, false, new(), new());
                TrySteam();
            }
            else if ((!TryUse(rerollDir) || !RerollReady) && InSteam(rerollDir) && rerollDir != pickedDir) TrySteam();
            if (before != (rerollDir, rerollHash, rerollMissing.Count, rerollGaps.Count)) Render();
        }
        else
        {
            var blocked = blockedDir;
            if (TrySteam()) { guide = 0; problem = null; Render(); }
            else if (blocked != blockedDir) Render();
        }
    }

    /// Looks in the folder in use, the one the player picked (gone, it may come back), the last build's, then where Steam puts REROLL: on macOS the download_depot folders; on
    /// Windows every Steam library (registry, libraryfolders.vdf, the default
    /// install). Takes the first copy that is finished, else the first there is.
    /// Only reads the player's own files.
    bool TrySteam()
    {
        string unfinished = null, blocked = blockedDir;
        blockedDir = null;
        foreach (var dir in (Windows ? RerollSearch.WindowsCandidates() : RerollSearch.MacCandidates()).Prepend(LastReroll).Prepend(pickedDir).Prepend(rerollDir).Prepend(blocked))
        {
            if (!TryUse(dir)) continue;
            if (RerollReady) return true;
            unfinished ??= dir;
        }
        return TryUse(unfinished);
    }

    /// Whether a folder is where Steam keeps REROLL (however it was found:
    /// the search, a choice, or the last build's --reroll-dir).
    static bool InSteam(string dir)
    {
        if (dir == null) return false;
        if (!Windows) return RerollSearch.MacCandidates().Contains(dir.TrimEnd('/'));
        // The folder chooser and drops can hand back forward slashes.
        string target;
        try { target = Path.GetFullPath(dir).TrimEnd('/', '\\'); }
        catch (Exception) { return false; }
        // Each render asks; the registry and libraryfolders.vdf are read once per folder.
        if (!string.Equals(target, inSteamFor, StringComparison.OrdinalIgnoreCase))
        {
            inSteamFor = target;
            inSteam = RerollSearch.WindowsCandidates().Any(c => string.Equals(c.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase));
        }
        return inSteam;
    }
    static string inSteamFor;
    static bool inSteam;

    // ---------------- REROLL detection ----------------

    bool TryUse(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        var code = Path.Combine(dir, "katamari_Data", "Managed", "Assembly-CSharp.dll");
        if (!File.Exists(code) || !File.Exists(Path.Combine(dir, "katamari.exe"))) return false;
        // Steam may be writing the DLL (an install or update in progress): try again on the next poll.
        string hash;
        try { hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(code))).ToLowerInvariant(); }
        catch (UnauthorizedAccessException) { blockedDir ??= dir; return false; }
        catch (IOException) { return false; }
        blockedDir = null;
        rerollDir = dir;
        rerollHash = hash;
        (rerollMissing, rerollGaps) = KatamariReroll.Import.RerollCopy.Look(dir);
        codeUnfinished = hash != KnownGameCode && !KatamariReroll.Import.RerollCopy.Whole(code);
        if (codeUnfinished) rerollMissing.Insert(0, Path.GetFileName(code));
        if (rerollGaps.Count > 0) gapsAccepted.UnionWith(KatamariReroll.Import.GameImport.RecordedGaps(KatamariReroll.Platform.GameDataFolder.Root));
        return true;
    }

    /// A folder the player chose or dropped: the REROLL folder, or something
    /// directly inside it (katamari_Data, katamari.exe). Says so when it is neither.
    void UseFolder(string path)
    {
        blockedDir = null;
        if (TryUse(path) || TryUse(Path.GetDirectoryName(path)))
        {
            pickedDir = rerollDir;
            guide = 0;
            problem = null;
        }
        else if (blockedDir != null) problem = rerollDir == null ? null : BlockedText; // the page itself says it
        else problem = $"REROLL isn't in {RerollSearch.Display(path)}. Choose the folder that holds katamari.exe and katamari_Data.";
        Render();
    }

    string BlockedText => $"REROLL is in {RerollSearch.Display(blockedDir)}, but Rock and Reroll isn't allowed to read it.";

    /// A disc image the player chose or dropped.
    void UseDiscFile(string path)
    {
        problem = IsDiscFile(path) ? null : $"{Path.GetFileName(path)} isn't an .iso disc image.";
        if (problem == null) PickDisc(Disc.Image, path);
        Render();
    }

    void UseDrive()
    {
        var volume = FindDiscInDrive();
        problem = volume == null ? "There is no PS2 disc in a drive that this computer can read." : null;
        if (volume != null) PickDisc(Disc.Drive, volume);
        Render();
    }

    /// The disc of a build that was quit before its import, if it is still there. The player's switches stay as they are.
    public void UseWaitingDisc(string path)
    {
        if (string.IsNullOrEmpty(path) || !IsDiscFile(path) && !Directory.Exists(path)) return;
        var before = (disc, discName, discPath, discVerdict);
        var (used, whole) = (UsDiscUsable, HadUsExtras);
        UseDisc(IsDiscFile(path) ? Disc.Image : Disc.Drive, path);
        if (UsDiscKnown) (extrasUsed, extrasWhole) = (used, whole);
        else (disc, discName, discPath, discVerdict) = before;
    }

    /// All parts were imported once, or an older version's: with that the switches were turned on. An import that was
    /// quit in its last part, the films, has the voices already, and didn't get to the switches; one whose films failed did.
    static bool HadUsExtras
    {
        get
        {
            var root = KatamariReroll.Platform.GameDataFolder.Root;
            return KatamariReroll.Import.GameImport.HasUsExtras(root)
                && (File.Exists(Path.Combine(root, "us", "films", KatamariReroll.Import.UsFilms.ManifestName)) || KatamariReroll.Import.GameImport.HasUsFilms(Path.Combine(root, "us"))
                    || KatamariReroll.Import.GameImport.UsFilmsFailed(root));
        }
    }

    /// A disc that can't be used doesn't take the place of the one the extras are from.
    void PickDisc(Disc kind, string path)
    {
        var (before, had, used) = ((disc, discName, discPath, discVerdict), UsDiscKnown, UsDiscUsable);
        // Asked before a build redoes them. A disc picked over another one that waits changes nothing.
        bool whole = discPath == null ? HadUsExtras : extrasWhole;
        UseDisc(kind, path);
        if (had && !UsDiscKnown)
        {
            problem = discVerdict == "blocked" ? $"Rock and Reroll isn't allowed to read {discName}. {AllowDisc}" : discVerdict == "unreadable" ? $"Couldn't read {discName}." : $"{discName} isn't the US Katamari Damacy disc.";
            (disc, discName, discPath, discVerdict) = before;
        }
        else
        {
            (extrasUsed, extrasWhole) = (used, whole);
            if (usBuildError != null) builtDisc = null; // the same disc too: added again, it is tried again
            ApplyDisc();
        }
    }
    // The disc was picked while US extras were in use, which play on until it is imported;
    // and they had been imported whole, so their switches were turned on once.
    bool extrasUsed, extrasWhole;

    void OnFilesDropped(string[] files)
    {
        if (settings || files.Length == 0 || !root.IsVisibleInTree()) return;
        if (step == 1) UseFolder(files[0]);
        else if (step == 2) UseDiscFile(files.FirstOrDefault(IsDiscFile) ?? files[0]);
    }

    static bool IsDiscFile(string f) =>
        File.Exists(f) && f.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

    static string FindDiscInDrive()
    {
        // Every PlayStation 2 disc has that file: the US disc, or the first there is, so that the page can name it.
        var discs = DiscVolumes().Where(top => File.Exists(Path.Combine(top, "SYSTEM.CNF"))).ToList();
        return (discs.Count > 1 ? discs.Find(top => Verdict(Disc.Drive, top) == "known") : null) ?? discs.FirstOrDefault();
    }

    /// The folders a disc in a drive can be: Windows' DVD drives, a Mac's volumes. The first-run contract stands in for it.
    internal static Func<List<string>> DiscVolumes = () =>
    {
        var found = new List<string>();
        if (Windows)
        {
            foreach (var drive in DriveInfo.GetDrives())
                try { if (drive.DriveType == DriveType.CDRom && drive.IsReady) found.Add(drive.RootDirectory.FullName); }
                catch (Exception) { }
            return found;
        }
        // Reading inside a removable volume is what triggers macOS's one-time prompt.
        try { found.AddRange(Directory.GetDirectories("/Volumes")); }
        catch (Exception) { }
        return found;
    };

    // SHA-256 of the US disc's (SLUS-21008) boot files, from the user's own disc image,
    // 2026-11-16. FILE_00.BIN and FILE_01.BIN (the data the importers read) are checked
    // during the build; their hashes are listed here for that step.
    static readonly Dictionary<string, string> UsDisc = new()
    {
        ["SYSTEM.CNF"] = "e3bfe456fefc3df8ffa091208b3636eb876d85a13c7a60982c012059478ece53",
        ["SLUS_210.08"] = "27b1b166a39aa428ccfe855d89b2415a292e58904a92711713be847bcc34188a",
    };
    public static readonly Dictionary<string, (long Size, string Sha256)> UsDiscData = new()
    {
        ["FILE_00.BIN"] = (624951296, "7c54bc20ebc264df59eb69245517010cf20f15794078c36c35c7485b410f25d3"),
        ["FILE_01.BIN"] = (897667072, "e82b40ab8b1222a78b52ff2d0f0039e3f5e88b1dd2d81ca33735bd81ad17b4f3"),
    };

    void UseDisc(Disc kind, string path)
    {
        disc = kind;
        discName = DiscName(path);
        discPath = path;
        discVerdict = Verdict(kind, path);
    }

    static string AllowDisc => Windows ? "Check its permissions, then add it again." : "Allow it in System Settings → Privacy & Security → Files and Folders, then add it again.";

    static string Verdict(Disc kind, string path)
    {
        try
        {
            bool all = true;
            foreach (var (name, expected) in UsDisc)
            {
                var bytes = kind == Disc.Drive ? ReadVolumeFile(path, name) : ReadIsoFile(path, name);
                if (bytes == null || Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != expected) all = false;
            }
            return all ? "known" : "other";
        }
        catch (UnauthorizedAccessException) { return "blocked"; }
        catch (Exception) { return "unreadable"; }
    }

    /// The disc's name: the .iso's or folder's file name, or for a drive root
    /// on Windows ("D:\\") the disc's volume label.
    static string DiscName(string path)
    {
        if (!Windows) return Path.GetFileName(path.TrimEnd('/'));
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (!string.IsNullOrEmpty(name)) return name;
        try
        {
            var label = new DriveInfo(path).VolumeLabel;
            if (!string.IsNullOrEmpty(label)) return label;
        }
        catch (Exception) { }
        return path.TrimEnd('/', '\\');
    }

    static byte[] ReadVolumeFile(string volume, string name)
    {
        var file = Path.Combine(volume, name);
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    /// Reads one file from an ISO 9660 image's root directory.
    static byte[] ReadIsoFile(string iso, string name)
    {
        const int Sector = 2048;
        using var stream = File.OpenRead(iso);
        var pvd = new byte[Sector];
        stream.Position = 16L * Sector;
        if (stream.Read(pvd, 0, Sector) != Sector || pvd[1] != 'C' || pvd[2] != 'D') return null;
        uint rootLba = BitConverter.ToUInt32(pvd, 156 + 2), rootSize = BitConverter.ToUInt32(pvd, 156 + 10);
        var dir = new byte[rootSize];
        stream.Position = (long)rootLba * Sector;
        stream.ReadExactly(dir);
        for (int i = 0; i < dir.Length;)
        {
            int length = dir[i];
            if (length == 0) { i = (i / Sector + 1) * Sector; continue; }
            int nameLength = dir[i + 32];
            var entry = System.Text.Encoding.ASCII.GetString(dir, i + 33, nameLength).Split(';')[0];
            if (entry == name)
            {
                uint lba = BitConverter.ToUInt32(dir, i + 2), size = BitConverter.ToUInt32(dir, i + 10);
                var data = new byte[size];
                stream.Position = (long)lba * Sector;
                stream.ReadExactly(data);
                return data;
            }
            i += length;
        }
        return null;
    }

    // ---------------- theme and frame ----------------

    // One font per weight, kept for the session: every SystemFont reads its own
    // copy of the system's font files (one opened panel: about 300 MB), which stay until the
    // garbage collector happens to run.
    static readonly Dictionary<int, SystemFont> fonts = new();
    static SystemFont monospace;
    static SystemFont Font(int weight) => fonts.TryGetValue(weight, out var font) ? font : fonts[weight] = new()
    {
        // Keep the macOS list in its existing order. Segoe UI is Windows'
        // system UI face and avoids relying on an Apple-only fallback there.
        FontNames = Windows ? new[] { "Segoe UI", "Arial" } : new[] { ".AppleSystemUIFont", "SF Pro Text", "Helvetica Neue" },
        FontWeight = weight,
    };
    internal static SystemFont Monospace => monospace ??= new() { FontNames = Windows ? new[] { "Consolas", "Courier New" } : new[] { "SF Mono", "Menlo", "Monaco" } };

    static StyleBoxFlat Box(Color bg, int radius = 8, Color? border = null, int borderWidth = 0, float padX = 12, float padY = 8)
    {
        var box = new StyleBoxFlat { BgColor = bg, BorderColor = border ?? bg };
        box.SetCornerRadiusAll(radius);
        box.SetBorderWidthAll(borderWidth);
        box.ContentMarginLeft = box.ContentMarginRight = padX;
        box.ContentMarginTop = box.ContentMarginBottom = padY;
        return box;
    }

    void BuildTheme()
    {
        theme = new Theme { DefaultFont = Font(400), DefaultFontSize = 13 };
        theme.SetColor(EngineValues.Keep("font_color"), EngineValues.Keep("Label"), Body);
        foreach (var type in new[] { "Button", "CheckButton" })
        {
            theme.SetColor(EngineValues.Keep("font_color"), EngineValues.Keep(type), Ink);
            theme.SetColor(EngineValues.Keep("font_hover_color"), EngineValues.Keep(type), Ink);
            theme.SetColor(EngineValues.Keep("font_pressed_color"), EngineValues.Keep(type), Ink);
            theme.SetColor(EngineValues.Keep("font_focus_color"), EngineValues.Keep(type), Ink);
            theme.SetColor(EngineValues.Keep("font_disabled_color"), EngineValues.Keep(type), Mute);
        }
        theme.SetStylebox(EngineValues.Keep("normal"), EngineValues.Keep("Button"), Box(Panel, 9, Line, 1, 14, 6));
        theme.SetStylebox(EngineValues.Keep("hover"), EngineValues.Keep("Button"), Box(Raised, 9, Line, 1, 14, 6));
        theme.SetStylebox(EngineValues.Keep("pressed"), EngineValues.Keep("Button"), Box(Raised, 9, Pink, 1, 14, 6));
        theme.SetStylebox(EngineValues.Keep("disabled"), EngineValues.Keep("Button"), Box(Panel, 9, Line, 1, 14, 6));
        theme.SetStylebox(EngineValues.Keep("focus"), EngineValues.Keep("Button"), Box(new Color(0, 0, 0, 0), 9, Pink, 2, 14, 6));
        theme.SetFont(EngineValues.Keep("font"), EngineValues.Keep("Button"), Font(600));
        foreach (var name in new[] { "normal", "hover", "pressed", "focus", "disabled", "hover_pressed" })
            theme.SetStylebox(EngineValues.Keep(name), EngineValues.Keep("CheckButton"), new StyleBoxEmpty());
    }

    void BuildFrame()
    {
        var bg = new ColorRect { Color = Panel };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        root.AddChild(bg);

        var outer = new VBoxContainer();
        outer.SetAnchorsPreset(LayoutPreset.FullRect);
        outer.AddThemeConstantOverride(EngineValues.Keep("separation"), 0);
        root.AddChild(outer);

        var band = new HBoxContainer { CustomMinimumSize = new Vector2(0, 4) };
        band.AddThemeConstantOverride(EngineValues.Keep("separation"), 0);
        foreach (var c in Rainbow) band.AddChild(new ColorRect { Color = c, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        outer.AddChild(band);

        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride(EngineValues.Keep("separation"), 0);
        outer.AddChild(body);

        var railPanel = new PanelContainer { CustomMinimumSize = new Vector2(168, 0) };
        railPanel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), RailBox());
        body.AddChild(railPanel);
        rail = new VBoxContainer();
        rail.AddThemeConstantOverride(EngineValues.Keep("separation"), 2);
        railPanel.AddChild(rail);

        var main = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        main.AddThemeConstantOverride(EngineValues.Keep("separation"), 0);
        body.AddChild(main);

        var headPad = Pad(16, 14, 16, 4);
        heading = new Label();
        heading.AddThemeFontOverride(EngineValues.Keep("font"), Font(700));
        heading.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 18);
        heading.AddThemeColorOverride(EngineValues.Keep("font_color"), Ink);
        headPad.AddChild(heading);
        main.AddChild(headPad);

        var contentPad = Pad(16, 8, 16, 8);
        contentPad.SizeFlagsVertical = SizeFlags.ExpandFill;
        contentPad.ClipContents = true;
        // Long pages (Play during a game, with REROLL's volumes) scroll, and
        // follow the pad/keyboard focus so a focused row is always on screen.
        scroll = new ScrollContainer { FollowFocus = true, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        contentPad.AddChild(scroll);
        content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        content.AddThemeConstantOverride(EngineValues.Keep("separation"), 10);
        scroll.AddChild(content);
        main.AddChild(contentPad);

        var actionsPanel = new PanelContainer();
        var actionsBox = Box(new Color("#141a40"), 0, null, 0, 16, 9);
        actionsBox.BorderColor = Line;
        actionsBox.BorderWidthTop = 1;
        actionsPanel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), actionsBox);
        actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride(EngineValues.Keep("separation"), 8);
        actionsPanel.AddChild(actions);
        main.AddChild(actionsPanel);
    }

    static StyleBoxFlat RailBox()
    {
        var box = Box(new Color("#131a40"), 0, null, 0, 10, 14);
        box.BorderColor = Line;
        box.BorderWidthRight = 1;
        return box;
    }

    static MarginContainer Pad(int l, int t, int r, int b)
    {
        var m = new MarginContainer();
        m.AddThemeConstantOverride(EngineValues.Keep("margin_left"), l);
        m.AddThemeConstantOverride(EngineValues.Keep("margin_top"), t);
        m.AddThemeConstantOverride(EngineValues.Keep("margin_right"), r);
        m.AddThemeConstantOverride(EngineValues.Keep("margin_bottom"), b);
        return m;
    }

    // ---------------- widgets ----------------

    Label Text(string text, int size = 13, Color? color = null, int weight = 400)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), size);
        if (color != null) label.AddThemeColorOverride(EngineValues.Keep("font_color"), color.Value);
        if (weight != 400) label.AddThemeFontOverride(EngineValues.Keep("font"), Font(weight));
        content.AddChild(label);
        return label;
    }

    void Muted(string text) => Text(text, 12, Mute);

    /// Body text whose {key} parts are drawn as keycaps ("{⌘}{,}"). It wraps
    /// word by word, so a shortcut's caps stay together on one line.
    HFlowContainer KeyText(string text, int size = 13, Color? color = null)
    {
        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride(EngineValues.Keep("h_separation"), WordGap(size)); // a space, matching the plain labels nearby
        flow.AddThemeConstantOverride(EngineValues.Keep("v_separation"), 3);
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var group = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
            group.AddThemeConstantOverride(EngineValues.Keep("separation"), 3);
            foreach (var part in System.Text.RegularExpressions.Regex.Split(word, @"(\{[^}]+\})"))
            {
                if (part.Length == 0) continue;
                if (part[0] == '{' && part[^1] == '}') { group.AddChild(Keycap(part[1..^1], size)); continue; }
                var label = new Label { Text = part, SizeFlagsVertical = SizeFlags.ShrinkCenter };
                label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), size);
                if (color != null) label.AddThemeColorOverride(EngineValues.Keep("font_color"), color.Value);
                group.AddChild(label);
            }
            flow.AddChild(group);
        }
        content.AddChild(flow);
        return flow;
    }

    /// The font's own space: Segoe UI's is wider than San Francisco's.
    static int WordGap(int size) => Windows ? (int)Font(400).GetStringSize(" ", fontSize: size).X : (int)Math.Round(size * 0.16);

    static PanelContainer Keycap(string key, int size)
    {
        var cap = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        // A light key on the dark page, like the keys themselves.
        var box = Box(Ink, 5, new Color("#a9b0d8"), 1, 6, 0);
        box.BorderWidthBottom = 3; // the key's front edge
        box.ContentMarginTop = 1; box.ContentMarginBottom = 2;
        box.CornerDetail = 4;
        cap.AddThemeStyleboxOverride(EngineValues.Keep("panel"), box);
        var label = new Label { Text = key, HorizontalAlignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(size * 0.9f, 0) };
        label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), size - 1);
        label.AddThemeFontOverride(EngineValues.Keep("font"), Font(600));
        label.AddThemeColorOverride(EngineValues.Keep("font_color"), Ground);
        cap.AddChild(label);
        return cap;
    }

    /// A row: optional status dot, text, optional right-hand note or control. The text is shown as it is (it may
    /// be a path or a file's name); only `gate`, what a switch waits for, has a color of its own.
    HBoxContainer Row(string text, Color? dot = null, string note = null, Control right = null, string boldLead = null, string gate = null)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), Box(Raised, 9, null, 0, 12, 8));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride(EngineValues.Keep("separation"), 10);
        panel.AddChild(row);
        if (dot != null)
        {
            var d = new Panel { CustomMinimumSize = new Vector2(9, 9), SizeFlagsVertical = SizeFlags.ShrinkCenter };
            d.AddThemeStyleboxOverride(EngineValues.Keep("panel"), Box(dot.Value, 5, null, 0, 0, 0));
            row.AddChild(d);
        }
        var label = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeColorOverride(EngineValues.Keep("default_color"), Body);
        label.AddThemeFontSizeOverride(EngineValues.Keep("normal_font_size"), 13);
        label.AddThemeFontSizeOverride(EngineValues.Keep("bold_font_size"), 13);
        label.AddThemeFontOverride(EngineValues.Keep("bold_font"), Font(600));
        label.Text = (boldLead != null ? $"[color=#eef0ff][b]{boldLead}[/b][/color] " : "") + text.Replace("[", "[lb]")
            + (gate != null ? $"   [color=#ffc54d][font_size=10]{gate}[/font_size][/color]" : "");
        row.AddChild(label);
        if (note != null)
        {
            var n = new Label { Text = note, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            n.AddThemeColorOverride(EngineValues.Keep("font_color"), Mute);
            n.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
            row.AddChild(n);
        }
        if (right != null)
        {
            right.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(right);
            // Across a room the focused row has to stand out, not just its
            // control: the whole row takes a pink outline while it has focus.
            var normal = Box(Raised, 9, null, 0, 12, 8);
            var focused = Box(Raised.Lightened(0.06f), 9, Pink, 2, 12, 8);
            foreach (var control in Focusables(right))
            {
                control.FocusEntered += () =>
                {
                    panel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), focused);
                    // Not under a mouse press: the button would move away from the pointer before its release.
                    if (scroll.FollowFocus && !Input.IsMouseButtonPressed(MouseButton.Left)) Callable.From(() => ShowRow(panel)).CallDeferred();
                };
                control.FocusExited += () => panel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), normal);
            }
        }
        content.AddChild(panel);
        return row;
    }

    /// Following the focus brings only the control into view: show its whole row, and the note or license text under it.
    void ShowRow(Control row)
    {
        if (!GodotObject.IsInstanceValid(row) || row.IsQueuedForDeletion()) return;
        var last = row.GetIndex() + 1 < content.GetChildCount() && content.GetChild<Control>(row.GetIndex() + 1) is var under and (Label or TextEdit) ? under : row;
        double end = last.Position.Y + last.Size.Y - scroll.Size.Y;
        scroll.ScrollVertical = (int)Math.Min(row.Position.Y, Math.Max(scroll.ScrollVertical, Math.Ceiling(end)));
    }

    /// The page's first control. The page just drawn: the last page's rows
    /// are still children until the end of the frame.
    Control FirstFocusable() => content.Children().Where(child => !child.IsQueuedForDeletion()).SelectMany(Focusables).FirstOrDefault();

    static IEnumerable<Control> Focusables(Node node)
    {
        if (node is Control { FocusMode: FocusModeEnum.All } control) yield return control;
        foreach (var child in node.Children())
            foreach (var inner in Focusables(child)) yield return inner;
    }

    /// A choice that steps through its options with Left/Right (pad, stick or
    /// arrows), or Enter for the next one, instead of a drop-down list: lists
    /// that pop up are hard to use from a sofa. A click on its left third goes
    /// back, anywhere else forward.
    Button Cycler(string[] options, int selected, Action<int> onChange, bool enabled = true) => Cycler(options, selected, onChange, out _, enabled);

    /// `show` changes its options and the one that shows, without calling onChange, and draws it as Disabled now says.
    Button Cycler(string[] options, int selected, Action<int> onChange, out Action<string[], int> show, bool enabled = true)
    {
        int index = Math.Clamp(selected, 0, options.Length - 1);
        var button = new Button { FocusMode = FocusModeEnum.All, Disabled = !enabled, CustomMinimumSize = new Vector2(236, 30) };
        button.AddThemeStyleboxOverride(EngineValues.Keep("normal"), Box(Panel, 9, Line, 1, 10, 4));
        button.AddThemeStyleboxOverride(EngineValues.Keep("hover"), Box(Raised, 9, Line, 1, 10, 4));
        button.AddThemeStyleboxOverride(EngineValues.Keep("pressed"), Box(Raised, 9, Line, 1, 10, 4));
        button.AddThemeStyleboxOverride(EngineValues.Keep("disabled"), Box(Panel, 9, Line, 1, 10, 4));
        button.AddThemeStyleboxOverride(EngineValues.Keep("focus"), Box(new Color(0, 0, 0, 0), 9, Pink, 2, 10, 4));
        var inside = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        inside.SetAnchorsPreset(LayoutPreset.FullRect);
        inside.OffsetLeft = 10; inside.OffsetRight = -10;
        Label Part(string text, bool expand)
        {
            var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
            if (expand) label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            label.AddThemeFontOverride(EngineValues.Keep("font"), Font(expand ? 600 : 700));
            inside.AddChild(label);
            return label;
        }
        var (left, value, right) = (Part("‹", false), Part(options[index], true), Part("›", false));
        void Paint()
        {
            foreach (var label in new[] { left, value, right })
                label.AddThemeColorOverride(EngineValues.Keep("font_color"), button.Disabled ? Mute : label == value ? Ink : Pink);
        }
        Paint();
        button.AddChild(inside);
        void Step(int by)
        {
            index = (index + by + options.Length) % options.Length;
            value.Text = options[index];
            onChange(index);
        }
        show = (names, at) => { (options, index) = (names, at); value.Text = options[index]; Paint(); };
        button.GuiInput += input =>
        {
            if (button.Disabled) return;
            int by = 0;
            if (Pressed(input, "ui_left")) by = -1;
            else if (Pressed(input, "ui_right") || Pressed(input, "ui_accept")) by = 1;
            else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
            {
                by = click.Position.X < button.Size.X / 3 ? -1 : 1;
                button.GrabFocus();
            }
            if (by == 0) return;
            button.AcceptEvent();
            Step(by);
        };
        return button;
    }

    /// The action went down with this event. A stick sends a stream of motion
    /// events while held; only the first one counts, so it steps once per push.
    /// A held arrow key steps on; a held Return (the one that opened the panel) does not.
    static bool Pressed(InputEvent input, string action) =>
        input.IsActionPressed(EngineValues.Keep(action), allowEcho: action != "ui_accept") && (input is not InputEventJoypadMotion || Input.IsActionJustPressed(EngineValues.Keep(action)));

    /// The guide shows the buttons of what the player used last.
    void FollowDevice(InputEvent input)
    {
        int now = input switch
        {
            InputEventJoypadButton { Pressed: true } when !PadUi.Away => input.Device,
            InputEventJoypadMotion { AxisValue: > .5f or < -.5f } when !PadUi.Away => input.Device,
            InputEventKey { Pressed: true } => -1,
            _ => padInUse,
        };
        if (now == padInUse) return;
        padInUse = now;
        RedrawLegend();
    }

    void OnWindowInput(InputEvent input)
    {
        if (!GodotObject.IsInstanceValid(root) || !root.IsVisibleInTree()) return;
        if (PadPrompt != null) FollowDevice(input);
        if (ScrollPast(input)) { root.GetViewport().SetInputAsHandled(); return; }
        // B and Esc: a setup page's own Back, or out of Settings. The panel over the game closes itself
        // (OverGame). A file dialog has its own cancel, and a press doesn't leave a running build.
        if (!OverGame && input.IsActionPressed(EngineValues.Keep("ui_cancel")) && !input.IsEcho()
            && chooser == null && !root.GetWindow().GetEmbeddedSubwindows().Any(sub => sub.Visible))
        {
            Action back = settings ? SettingsBack : buildRunning ? null : backAction;
            if (back == null) return;
            root.GetViewport().SetInputAsHandled();
            Callable.From(back).CallDeferred();
            return;
        }
        if (!settings) return;
        int direction = input switch
        {
            InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.LeftShoulder } when !PadUi.Away => -1,
            InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.RightShoulder } when !PadUi.Away => 1,
            InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, MetaPressed: false, AltPressed: false } key when TabKey("L1", key) => -1,
            InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, MetaPressed: false, AltPressed: false } key when TabKey("R1", key) => 1,
            _ => 0,
        };
        if (direction == 0 || root.GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit { Editable: true }) return;
        root.GetViewport().SetInputAsHandled();
        CycleTab(direction);
    }

    /// Down and Up move between a page's controls, and the page follows. Past
    /// the last (or first) one they scroll the text beyond it, which only a
    /// mouse wheel reached; in the license box a pad scrolls the box first.
    bool ScrollPast(InputEvent input)
    {
        int step = Pressed(input, "ui_down") ? 1 : Pressed(input, "ui_up") ? -1 : 0;
        if (step == 0 || root.GetViewport().GuiGetFocusOwner() is not { } owner || !scroll.IsAncestorOf(owner)) return false;
        if (owner is TextEdit box && (input is InputEventKey || Scrolls(box, step))) return false; // the arrow keys move its caret
        if (owner.FindValidFocusNeighbor(step > 0 ? Side.Bottom : Side.Top) is { } next && scroll.IsAncestorOf(next)) return false;
        int before = scroll.ScrollVertical;
        scroll.ScrollVertical += step * 48;
        return scroll.ScrollVertical != before;
    }

    static bool Scrolls(TextEdit box, int step)
    {
        var bar = box.GetVScrollBar();
        return step < 0 ? box.ScrollVertical > 0 : box.ScrollVertical < bar.MaxValue - bar.Page;
    }

    internal bool TabKey(string prompt, InputEventKey key) =>
        IsPromptKey?.Invoke(prompt, key) ?? key.Keycode == (prompt == "L1" ? Key.Q : Key.E);

    /// The footer's button guide: the game's own button pictures (or keycaps)
    /// for switching tabs, choosing and going back.
    void Legend()
    {
        var legend = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        legend.AddThemeConstantOverride(EngineValues.Keep("separation"), 4);
        void Icon(string prompt, string key)
        {
            var (texture, smooth) = PromptIcon?.Invoke(prompt) ?? default;
            if (texture != null)
            {
                var icon = new TextureRect
                {
                    // REROLL's textures are stored bottom row first, as Unity keeps them.
                    Texture = texture, FlipV = FlipPromptIcons, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    CustomMinimumSize = new Vector2(24f * texture.GetWidth() / Math.Max(1, texture.GetHeight()), 24), SizeFlagsVertical = SizeFlags.ShrinkCenter,
                };
                smooth?.Invoke(icon);
                legend.AddChild(icon);
            }
            else legend.AddChild(Keycap((padInUse >= 0 ? PadPrompt?.Invoke(prompt, padInUse) : null) ?? key, 12));
        }
        void Say(string text, bool last = false)
        {
            var label = new Label { Text = text, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            label.AddThemeColorOverride(EngineValues.Keep("font_color"), Body);
            label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
            legend.AddChild(label);
            if (!last) legend.AddChild(new Control { CustomMinimumSize = new Vector2(10, 0) });
        }
        Icon("L1", "Q"); Icon("R1", "E"); Say("Tab");
        Icon("Enter", "Enter"); Say("Select");
        // Back is a button too, for the mouse: the only way out, so the panel
        // needs no separate "Back to game" button a pad would have to reach.
        var back = new Button { FocusMode = FocusModeEnum.None, Flat = true, MouseDefaultCursorShape = CursorShape.PointingHand };
        back.AddThemeStyleboxOverride(EngineValues.Keep("hover"), Box(Raised, 8, null, 0, 6, 2));
        back.AddThemeStyleboxOverride(EngineValues.Keep("pressed"), Box(Line, 8, null, 0, 6, 2));
        back.AddThemeStyleboxOverride(EngineValues.Keep("normal"), Box(new Color(0, 0, 0, 0), 8, null, 0, 6, 2));
        var backRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        backRow.AddThemeConstantOverride(EngineValues.Keep("separation"), 4);
        var items = legend;
        legend = backRow;
        Icon("Cancel", "Esc"); Say(OverGame ? "Back to game" : "Back", last: true);
        legend = items;
        foreach (var child in backRow.Children().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;
        back.AddChild(backRow);
        back.Pressed += SettingsBack;
        // The button sizes to its row (a container child doesn't size a Button).
        backRow.Resized += () => back.CustomMinimumSize = backRow.GetCombinedMinimumSize() + new Vector2(12, 4);
        backRow.Position = new Vector2(6, 2);
        legend.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        legend.AddChild(back);
        actions.AddChild(legend);
    }

    /// The guide again, when its pictures changed under an open page.
    public void RedrawLegend()
    {
        if (!settings) return;
        foreach (var child in actions.Children()) { actions.RemoveChild(child); child.QueueFree(); }
        Legend();
    }

    /// A monospace line with a Copy button.
    void CopyLine(string value)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), Box(new Color("#0f1433"), 7, Line, 1, 10, 6));
        var row = new HBoxContainer();
        panel.AddChild(row);
        var code = new Label { Text = value, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        code.AddThemeFontOverride(EngineValues.Keep("font"), Monospace);
        code.AddThemeColorOverride(EngineValues.Keep("font_color"), new Color("#cdd3ff"));
        code.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
        row.AddChild(code);
        var copy = SmallButton("Copy");
        copy.Pressed += () => { DisplayServer.ClipboardSet(value); copy.Text = "Copied"; };
        row.AddChild(copy);
        content.AddChild(panel);
    }

    Button SmallButton(string text)
    {
        var b = new Button { Text = text, FocusMode = FocusModeEnum.All };
        b.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 11);
        foreach (var s in new[] { "normal", "hover", "pressed" })
            b.AddThemeStyleboxOverride(EngineValues.Keep(s), Box(s == "normal" ? Raised : Line, 6, Line, 1, 9, 3));
        return b;
    }

    void Action(string text, Action onPress, bool primary = false, bool disabled = false)
    {
        var b = new Button { Text = text, Disabled = disabled, FocusMode = FocusModeEnum.All };
        b.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 13);
        if (primary)
        {
            b.AddThemeStyleboxOverride(EngineValues.Keep("normal"), Box(Pink, 9, null, 0, 16, 6));
            b.AddThemeStyleboxOverride(EngineValues.Keep("hover"), Box(Pink.Lightened(0.12f), 9, null, 0, 16, 6));
            b.AddThemeStyleboxOverride(EngineValues.Keep("pressed"), Box(Pink.Darkened(0.1f), 9, null, 0, 16, 6));
            b.AddThemeStyleboxOverride(EngineValues.Keep("disabled"), Box(new Color(Pink, 0.35f), 9, null, 0, 16, 6));
            b.AddThemeColorOverride(EngineValues.Keep("font_color"), PinkInk);
            b.AddThemeColorOverride(EngineValues.Keep("font_hover_color"), PinkInk);
            b.AddThemeColorOverride(EngineValues.Keep("font_pressed_color"), PinkInk);
            b.AddThemeColorOverride(EngineValues.Keep("font_focus_color"), PinkInk);
            b.AddThemeColorOverride(EngineValues.Keep("font_disabled_color"), new Color(PinkInk, 0.6f));
        }
        // Presses made while setup stood still over a disc come all at once, before the next page's button has the
        // focus: only the first is this button's.
        if (onPress != null) b.Pressed += () => { if (!b.IsQueuedForDeletion()) onPress(); };
        actions.AddChild(b);
        if (primary) mainAction = b;
        if (text == "Back") backAction = onPress;
    }
    Button mainAction;
    Action backAction;

    /// Where the keyboard and a pad start on a setup page: the button that goes on. While that one
    /// waits (for the download, for the right disc), another that can be pressed: Copy, or the last
    /// one in the row. While it builds, still the button that will go on: a second press on "Build"
    /// must not go back.
    Control SetupFocus()
    {
        if (step == 4 || mainAction is not { Disabled: true }) return mainAction;
        static bool CanPress(Node node) => node is Button { Disabled: false } && !node.IsQueuedForDeletion();
        return (Control)(content.Children().Where(child => !child.IsQueuedForDeletion()).SelectMany(Focusables).FirstOrDefault(CanPress) ?? actions.Children().LastOrDefault(CanPress));
    }

    CheckButton Toggle(string key, bool enabled = true)
    {
        var t = new CheckButton { ButtonPressed = enabled && toggles.GetValueOrDefault(key), Disabled = !enabled, FocusMode = FocusModeEnum.All };
        t.Toggled += on => { toggles[key] = on; SaveSetting?.Invoke(key, on); refreshPage?.Invoke(); };
        return t;
    }

    // ---------------- rendering ----------------

    void Render()
    {
        foreach (var c in rail.Children()) c.QueueFree();
        foreach (var c in content.Children()) c.QueueFree();
        foreach (var c in actions.Children()) c.QueueFree();
        RenderRail();
        mainAction = null;
        backAction = null;
        refreshPage = null;
        if (settings)
        {
            Legend();
            RenderSettings();
            // Focus starts on the page's first control (a pad has no pointer),
            // or stays on the tab the player just picked in the list.
            Control first = railFocus ?? FirstFocusable();
            railFocus = null;
            // The page opens at its top. Following this first focus would scroll
            // to where it stands before the old page is gone.
            scroll.FollowFocus = false;
            scroll.ScrollVertical = 0;
            first?.CallDeferred(Control.MethodName.GrabFocus);
            scroll.SetDeferred(ScrollContainer.PropertyName.FollowFocus, true);
        }
        else
        {
            switch (step)
            {
                case 0: Welcome(); break;
                case 1: FindReroll(); break;
                case 2: DiscStep(); break;
                case 3: PresetStep(); break;
                case 4: BuildStep(); break;
                case 5: Ready(); break;
            }
            SetupFocus()?.CallDeferred(Control.MethodName.GrabFocus);
        }
    }

    void RenderRail()
    {
        var title = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, Text = "Rock [color=#ff5fa2]&[/color] Reroll" };
        title.AddThemeFontOverride(EngineValues.Keep("normal_font"), Font(700));
        title.AddThemeFontSizeOverride(EngineValues.Keep("normal_font_size"), 15);
        title.AddThemeColorOverride(EngineValues.Keep("default_color"), Ink);
        rail.AddChild(title);
        rail.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });

        if (settings)
        {
            foreach (var tab in Tabs)
            {
                var b = new Button { Text = tab, Alignment = HorizontalAlignment.Left, FocusMode = FocusModeEnum.All };
                var on = tab == settingsTab;
                b.AddThemeStyleboxOverride(EngineValues.Keep("normal"), Box(on ? Raised : new Color(0, 0, 0, 0), 8, null, 0, 10, 6));
                b.AddThemeStyleboxOverride(EngineValues.Keep("hover"), Box(Raised, 8, null, 0, 10, 6));
                b.AddThemeColorOverride(EngineValues.Keep("font_color"), on ? Ink : Mute);
                b.AddThemeFontOverride(EngineValues.Keep("font"), Font(500));
                var t = tab;
                b.Pressed += () => { settingsTab = t; licenseView = null; refocusTab = t; problem = null; Render(); };
                if (refocusTab == tab) { railFocus = b; refocusTab = null; }
                rail.AddChild(b);
            }
            return;
        }

        for (int i = 0; i < Steps.Length; i++)
        {
            var row = new PanelContainer();
            row.AddThemeStyleboxOverride(EngineValues.Keep("panel"), Box(i == step ? Raised : new Color(0, 0, 0, 0), 8, null, 0, 8, 5));
            var h = new HBoxContainer();
            h.AddThemeConstantOverride(EngineValues.Keep("separation"), 8);
            row.AddChild(h);
            var badge = new Label { Text = i < step ? "✓" : (i + 1).ToString(), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, CustomMinimumSize = new Vector2(20, 20) };
            var badgeBox = new PanelContainer();
            badgeBox.AddThemeStyleboxOverride(EngineValues.Keep("panel"), Box(i < step ? Lime : new Color(0, 0, 0, 0), 10, i < step ? Lime : i == step ? Pink : Line, 1, 0, 0));
            badge.AddThemeColorOverride(EngineValues.Keep("font_color"), i < step ? new Color("#14200a") : i == step ? Pink : Mute);
            badge.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 11);
            badge.AddThemeFontOverride(EngineValues.Keep("font"), Font(700));
            badgeBox.AddChild(badge);
            h.AddChild(badgeBox);
            var name = new Label { Text = Steps[i], SizeFlagsVertical = SizeFlags.ShrinkCenter };
            name.AddThemeColorOverride(EngineValues.Keep("font_color"), i <= step ? Ink : Mute);
            name.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
            name.AddThemeFontOverride(EngineValues.Keep("font"), Font(500));
            h.AddChild(name);
            rail.AddChild(row);
        }
    }

    void Next() { step++; problem = null; Render(); }
    void Back() { step = Math.Max(0, step - 1); problem = null; Render(); }

    static readonly Dictionary<string, string> Reasons = new()
    {
        ["option"] = "You held Option at launch, so setup opened instead of the game.",
        ["shift"] = "You held Shift at launch, so setup opened instead of the game.",
        ["rerun"] = "Running setup again. Your saves and settings are kept.",
        ["rebuild"] = "You asked to rebuild everything. Your saves and settings are kept.",
        ["unfinished"] = "Setup didn't finish building your game data last time. Choose Continue, and it goes on from where it stopped.",
        ["missing"] = "Your converted game data is missing or damaged. It needs a rebuild.",
        ["changed"] = "REROLL's files have changed, maybe after a Steam update. The game needs a rebuild.",
        ["moved"] = "Your copy of REROLL isn't where it was. The game plays its art and sound from there. Put the copy back, or show setup where it is now.",
        ["lacking"] = "Files are missing from your copy of REROLL, or cut short. The game plays its films and sound from there. Put them back, or download REROLL again.",
        ["incomplete"] = "Rock and Reroll was updated and needs to rebuild the game's code. But katamari.exe is missing from your copy of REROLL. Put it back, or choose another copy.",
        ["blocked"] = "Rock and Reroll isn't allowed to read your copy of REROLL. Allow it, or choose the folder again.",
        ["unsupported"] = "REROLL has changed, maybe after a Steam update. This version isn't supported yet.",
        ["update"] = "This version of Rock and Reroll needs to rebuild your game data once.",
        ["code"] = "Rock and Reroll was updated. It rebuilds the game's code once, then the game opens by itself.",
    };

    /// Android, which has no setup: the "missing" reason on setup's colours, with
    /// `detail` on how to bring the data back, as a plain page in `root`.
    public static void ShowMissingData(Control root, string detail)
    {
        var ground = new ColorRect { Color = Ground };
        ground.SetAnchorsPreset(LayoutPreset.FullRect);
        root.AddChild(ground);
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride(EngineValues.Keep("margin_" + side), 64);
        root.AddChild(margin);
        var column = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        column.AddThemeConstantOverride(EngineValues.Keep("separation"), 20);
        margin.AddChild(column);
        void Add(string text, int size, Color color)
        {
            var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), size);
            label.AddThemeColorOverride(EngineValues.Keep("font_color"), color);
            column.AddChild(label);
        }
        Add("Rock and Reroll", 36, Ink);
        Add(Reasons["missing"], 26, Amber);
        Add(detail, 22, Body);
    }

    void Welcome()
    {
        bool unsupported = openReason == "changed" && rerollDir != null && Unsupported;
        if (openReason != null && Reasons.TryGetValue(unsupported ? "unsupported" : openReason, out var why))
        {
            heading.Text = "Setup";
            Row(why, Amber);
            bool unfinished = openReason == "unfinished";
            Text("Setup has the same steps as the first time: your REROLL copy, the optional US PS2 disc, the preset, then "
                + (unfinished ? "the rest of the build." : Asked ? "the build. It keeps what is already converted; its page can rebuild everything."
                : openReason == "lacking" ? "the build. It keeps what is already converted." : "a rebuild."));
            Muted("Fan project. Not affiliated with or endorsed by Bandai Namco.");
            // The launcher's "back" starts the game for good: not under a running import.
            if (!buildRunning && (Asked || openReason is "rebuild" or "lacking") && (OverGame || OldCodeFrom != null || StillWhole())) Action("Back to game", BackToGame);
            Action(unfinished ? "Continue" : "Start", Next, primary: true);
            return;
        }
        heading.Text = "Welcome";
        if (Windows)
        {
            Text("Rock and Reroll turns your own Steam copy of Katamari Damacy REROLL into a native game on this PC.", 14, Ink);
            Text("To do that, it reads the game's code from your copy, adapts it, and rebuilds it here. It also converts some of the game's data. Don't delete your copy: the game plays its art, sound and films from there. Nothing from REROLL comes with this download, and nothing leaves your PC.");
        }
        else
        {
            Text("Rock and Reroll turns your own Steam copy of Katamari Damacy REROLL for Windows into a native Mac app.", 14, Ink);
            Text("To do that, it reads the game's code from your copy, adapts it to run on this Mac, and rebuilds it here. It also converts some of the game's data. Don't delete your copy: the game plays its art, sound and films from there. Nothing from REROLL comes with this download, and nothing leaves your Mac.");
        }
        var store = new LinkButton { Text = "Steam store page ↗", Underline = LinkButton.UnderlineMode.OnHover };
        store.AddThemeColorOverride(EngineValues.Keep("font_color"), Pink);
        store.AddThemeColorOverride(EngineValues.Keep("font_hover_color"), Pink.Lightened(0.15f));
        store.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
        store.FocusMode = FocusModeEnum.All; // a link has none of its own
        store.Pressed += () => OS.ShellOpen($"https://store.steampowered.com/app/{AppId}/");
        Row("your own copy of REROLL from Steam", right: store, boldLead: "You need:");
        Row("your US PS2 disc adds the US voices, the dub and some graphics", boldLead: "Optional:");
        Muted("Fan project. Not affiliated with or endorsed by Bandai Namco.");
        Action("Start", Next, primary: true);
    }

    void Problem() { if (problem != null) Text(problem, 13, Red); }

    void FindReroll()
    {
        Problem();
        if (rerollDir != null)
        {
            heading.Text = "Found your copy";
            bool known = rerollHash == KnownGameCode;
            Text("Found REROLL.", 14, Ink);
            Row(RerollSearch.Display(rerollDir), Lime, !InSteam(rerollDir) ? "Chosen folder" : rerollDir.Contains("depot_" + DepotId) ? "Steam download" : "Steam library");
            Row("Game code  Assembly-CSharp.dll", known ? Lime : Red, known ? "Known version ✓" : Unsupported ? "Unsupported version" : "Unfinished");
            if (Unsupported) Text("This version of REROLL isn't supported yet. Did Steam just update the game? Then look for a newer Rock and Reroll, or choose a copy of the version it knows. Were these files modified or damaged? Then download them again.", 13, Amber);
            else if (rerollMissing.Count > 0)
            {
                Row("This copy is incomplete", Red);
                Muted(KatamariReroll.Import.RerollCopy.Describe(rerollMissing) + ". If Steam is still downloading, wait: setup continues when it finishes. If not, download REROLL again.");
            }
            else if (GapsOpen is { Count: > 0 } open)
            {
                Row("This copy may be unfinished", Amber);
                Muted(KatamariReroll.Import.RerollCopy.DescribeGaps(open) + ". If Steam is still downloading, wait: setup continues when it finishes. If not, download REROLL again. " + MeantToBe);
            }
            else
            {
                if (rerollGaps.Count > 0) Row(KatamariReroll.Import.RerollCopy.DescribeGaps(rerollGaps), Amber, "Used anyway");
                Muted("Don't delete this folder: the game plays REROLL's art, sound and films from it.");
            }
            Muted("Do you want to use a different copy? Drop its folder on this window, or choose it.");
            Action("Back", Back);
            // Not where the focus starts (SetupFocus): a press too many doesn't say yes.
            if (known && rerollMissing.Count == 0 && !RerollReady) Action("Use it anyway", () => { gapsAccepted.UnionWith(rerollGaps); Render(); });
            Action("Choose another…", ChooseFolder);
            Action("Continue", Next, primary: true, disabled: !RerollReady);
            return;
        }
        heading.Text = "Where is REROLL?";
        if (blockedDir != null)
        {
            Text(BlockedText, 14, Ink);
            Text(Windows ? "Check the folder's permissions, or choose another copy." : "Allow it in System Settings → Privacy & Security → Files and Folders, or choose the folder here.");
            Row("Waiting for permission…", Amber);
            Action("Back", Back);
            Action("Choose folder…", ChooseFolder);
            Action("Continue", null, primary: true, disabled: true);
            return;
        }
        var gone = LastReroll != null ? $"REROLL isn't in {RerollSearch.Display(LastReroll)}. Put it back, and setup continues by itself" : null;
        if (Windows)
        {
            Text(gone != null ? gone + ". Or choose the folder it's in now." : "REROLL isn't on this PC yet. Install Katamari Damacy REROLL with Steam, or choose the folder it's in.", 14, Ink);
            Text("Setup looks in every Steam library on this PC. It continues as soon as the game is there.");
            Muted("Is it installed somewhere else, or copied from another PC? Drop its folder on this window, or choose it.");
            Row("Waiting for REROLL…", Amber);
            Action("Back", Back);
            Action("Choose folder…", ChooseFolder);
            Action("Continue", null, primary: true, disabled: true);
            return;
        }
        if (guide == 0)
        {
            Text(gone != null ? gone + ". Or choose the folder it's in now. Steam for Mac can also download the Windows files again."
                : "REROLL isn't on this Mac yet. Steam sells it only for Windows. But if you own the game, Steam for Mac can download the Windows files.", 14, Ink);
            Text("1.  Install Steam for Mac. Sign in with the account that owns REROLL.");
            Text("2.  Open Safari or another web browser (not the one inside Steam). Paste this into its address bar and press Return. Let it open Steam, and Steam shows its hidden console.");
            CopyLine("steam://nav/console");
            Muted("Do you already have the game on a Windows PC? Copy its folder to this Mac and drop it on this window.");
            Action("Back", Back);
            Action("Choose folder…", ChooseFolder);
            Action("Next", () => { guide = 1; Render(); }, primary: true);
            return;
        }
        Text("In Steam's Console tab, paste this and press Return:", 14, Ink);
        CopyLine($"download_depot {AppId} {DepotId}");
        Muted("Steam shows no progress bar. The console prints a line when the download finishes. Steam's Library still says that REROLL isn't installed. That's normal: setup needs only the files.");
        Muted("That line names the folder. If setup doesn't find it by itself, choose that folder, or drop it on this window.");
        Row("Waiting for the download…", Amber);
        Action("Back", () => { guide = 0; Render(); });
        Action("Choose folder…", ChooseFolder);
        Action("Continue", null, primary: true, disabled: true);
    }

    const string MeantToBe = "Is this a modded copy that is meant to be like this? Then use it anyway.";

    void ChooseFolder() => Choose(new FileDialog { FileMode = FileDialog.FileModeEnum.OpenDir, Title = "Choose your REROLL folder" }, UseFolder);

    FileDialog chooser;
    /// The Mac's or Windows' file chooser is open.
    internal bool Choosing => chooser != null && GodotObject.IsInstanceValid(chooser);

    /// The Mac's or Windows' own chooser. It opens without blocking the page: a second press while it is open does nothing.
    void Choose(FileDialog dialog, Action<string> use)
    {
        if (Choosing) { dialog.Free(); return; }
        chooser = dialog;
        var page = (settings, settingsTab, step);
        dialog.Access = FileDialog.AccessEnum.Filesystem; dialog.UseNativeDialog = true;
        void Close() { if (chooser == dialog) chooser = null; dialog.QueueFree(); }
        // A pad still works the page behind it: what is picked is for the page it was opened from.
        void Use(string path) { Close(); (settings, settingsTab, step) = page; use(path); }
        dialog.DirSelected += Use;
        dialog.FileSelected += Use;
        dialog.Canceled += Close;
        root.AddChild(dialog);
        dialog.PopupCentered();
    }

    void DiscStep()
    {
        heading.Text = "US PS2 disc (optional)";
        Problem();
        Text("Add your US PS2 disc to unlock the US English family dub, the pickup voices and the \"over 10 cm\" signs.", 14, Ink);
        bool again = UsNeedsDisc;
        if (disc == Disc.None) Row("No disc added", Amber, "US options stay off");
        else if (again)
        {
            Row(discName, Amber, "Needs the disc again");
            Text(UsNeedsDiscText, 13, Amber);
        }
        else
        {
            Row(discName, discVerdict == "known" ? Lime : Red, disc == Disc.Drive ? "In your DVD drive" : "Disc image");
            if (discVerdict == "known") Row("Katamari Damacy, US release (SLUS-21008)", Lime, "Known disc ✓");
            else if (discVerdict == "blocked")
            {
                Row("Rock and Reroll isn't allowed to read this disc", Red);
                Text(AllowDisc, 13, Amber);
            }
            else Row(discVerdict == "unreadable" ? "Couldn't read this disc" : "This isn't the US Katamari Damacy disc", Red);
        }
        Muted(Windows ? "Use an .iso disc image, or put the disc in a DVD drive."
            : "Use an .iso disc image, or put the disc in a USB DVD drive. The first time the app reads a disc, macOS asks for permission.");
        KeyText(WhereToChange.DiscLine(Windows), 12, Mute);
        Action("Back", Back);
        if (disc == Disc.None || again)
        {
            Action("Choose disc image…", ChooseDisc);
            Action("Use my disc drive", UseDrive);
            Action(again ? "Continue" : "Skip for now", Next, primary: true);
        }
        else
        {
            Action("Remove", RemoveDisc);
            Action("Continue", Next, primary: true, disabled: discVerdict != "known");
        }
    }

    void ChooseDisc() => Choose(new FileDialog { FileMode = FileDialog.FileModeEnum.OpenFile, Title = "Choose your US PS2 disc image", Filters = new[] { "*.iso ; Disc images" } }, UseDiscFile);

    void PresetStep()
    {
        heading.Text = "Pick how it plays";
        var cards = new HBoxContainer();
        cards.AddThemeConstantOverride(EngineValues.Keep("separation"), 10);
        content.AddChild(cards);
        cards.AddChild(PresetCard(Preset.Chef, "RECOMMENDED", "Chef's choice", new[]
            { "Smooth 60 fps motion", "Autosave and autoload", "Pad sharing, smooth globe, Easy tutorial art", disc == Disc.None ? "US dub and voices (with a disc)" : "US dub and voices" }));
        cards.AddChild(PresetCard(Preset.Original, "CLOSE TO REROLL", "Original REROLL", new[]
            { "30 Hz motion, as REROLL draws it", "PS2-style shadow and distance blur, but none of the Chef's choice extras" }));
        if (IsCustom)
        {
            var undo = SmallButton("Undo my changes");
            undo.Pressed += () => { ChoosePreset(preset); Render(); };
            Row($"Custom: {(preset == Preset.Chef ? "Chef's choice" : "Original REROLL")} with your own changes", Amber, right: undo);
        }
        else if (own != null)
        {
            var back = SmallButton("Bring them back");
            back.Pressed += () => { ChoosePreset(null); Render(); };
            Row("Your own changes are set aside", Amber, right: back);
        }
        // Where each choice can be changed later, in the game's language (WhereToChange).
        KeyText(WhereToChange.PanelLine(Windows), 12, Mute);
        KeyText(WhereToChange.PagesLine(Windows), 12, Mute);
        Action("Back", Back);
        Action("Build", Next, primary: true);
    }

    Control PresetCard(Preset value, string tag, string title, string[] lines)
    {
        bool on = preset == value;
        var card = new Button { ToggleMode = true, ButtonPressed = on, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 170), FocusMode = FocusModeEnum.All };
        foreach (var s in new[] { "normal", "hover", "pressed", "hover_pressed" })
            card.AddThemeStyleboxOverride(EngineValues.Keep(s), Box(Raised, 12, on ? Pink : Line, 2, 12, 10));
        // Pink says which card is chosen, so the keyboard's or pad's outline is a light one just inside it.
        var focus = Box(new Color(0, 0, 0, 0), 8, Ink, 2);
        focus.SetExpandMarginAll(-4);
        card.AddThemeStyleboxOverride(EngineValues.Keep("focus"), focus);
        // The chosen card again changes nothing; back to it from the other one, its own switches return.
        card.Pressed += () => { if (value != preset) ChoosePreset(own != null && ownPreset == value ? null : value); Render(); };
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.SetAnchorsPreset(LayoutPreset.FullRect);
        v.OffsetLeft = 14; v.OffsetTop = 10; v.OffsetRight = -12; v.OffsetBottom = -10;
        v.AddThemeConstantOverride(EngineValues.Keep("separation"), 3);
        card.AddChild(v);
        var t = new Label { Text = tag, MouseFilter = MouseFilterEnum.Ignore };
        t.AddThemeColorOverride(EngineValues.Keep("font_color"), Pink);
        t.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 10);
        t.AddThemeFontOverride(EngineValues.Keep("font"), Font(700));
        v.AddChild(t);
        var h = new Label { Text = title, MouseFilter = MouseFilterEnum.Ignore };
        h.AddThemeColorOverride(EngineValues.Keep("font_color"), Ink);
        h.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 16);
        h.AddThemeFontOverride(EngineValues.Keep("font"), Font(700));
        v.AddChild(h);
        foreach (var line in lines)
        {
            var l = new Label { Text = "•  " + line, AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore };
            l.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
            l.AddThemeColorOverride(EngineValues.Keep("font_color"), new Color("#cdd2f2"));
            v.AddChild(l);
        }
        return card;
    }

    /// Its failed import goes with it; the same disc, added again, is tried again.
    void RemoveDisc()
    {
        bool second = discPath != null && extrasUsed && HasImportedDisc != null;
        disc = Disc.None;
        discName = discPath = discVerdict = null;
        if (usBuildError != null) usBuildError = builtDisc = null;
        // One that was to update the extras in use, or failed to: those play on. Remove once more turns them off.
        if (second && KatamariReroll.Import.GameImport.HasUsExtras(KatamariReroll.Platform.GameDataFolder.Root))
        {
            SaveWaitingDisc?.Invoke(""); // or it would wait again at the next start
            UseImportedDisc("Imported US PS2 disc");
        }
        else ApplyDisc();
        Render();
    }

    /// A disc was added or removed: only the US switches follow it, and the
    /// choice is saved. Other switches keep their values.
    void ApplyDisc()
    {
        if (disc == Disc.None) SaveWaitingDisc?.Invoke("");
        if (disc != Disc.None && !UsDiscKnown) return;
        if (HasImportedDisc != null && discPath != null)
        {
            // The game has no whole, current extras of it yet: they are switched on when a build has imported the disc.
            if (!HasImportedDisc() || KatamariReroll.Import.GameImport.UsExtrasNeedDisc(KatamariReroll.Platform.GameDataFolder.Root)) return;
            UseImportedDisc("Imported US PS2 disc");
        }
        SwitchUsExtras();
    }

    void SwitchUsExtras()
    {
        // Extras in use have the player's own switches: the disc added again to update them leaves those alone.
        var switches = new[] { "dub", "voices", "signs" };
        // All three off is the player's choice too, unless an import that was cut short never turned them on.
        bool chosen = switches.Any(key => toggles.GetValueOrDefault(key))
            || extrasUsed && extrasWhole && switches.Any(key => HasSetting?.Invoke(key) ?? true);
        if (!UsDiscKnown || !chosen)
            foreach (var key in switches)
            {
                toggles[key] = preset == Preset.Chef && UsDiscKnown;
                if (SaveSetting != null && !NotBuilt.Contains(key)) SaveSetting(key, toggles[key]);
            }
        SaveDisc?.Invoke(UsDiscKnown);
    }

    internal void ApplyPreset()
    {
        foreach (var key in PresetKeys) toggles[key] = preset == Preset.Chef;
        toggles["controllerart"] = true;
        // Sound is the player's own choice, on until they turn it off: no preset changes it.
        toggles.TryAdd("sound", true);
        foreach (var key in UsKeys) toggles[key] = preset == Preset.Chef && UsDiscUsable;
    }

    // Chef's choice has these on, Original REROLL off; the US ones need a disc.
    static readonly string[] PresetKeys = { "smooth", "autosave", "autoload", "padsharing", "smoothglobe", "easyart", "padcolors", "kinglines", "tutorialsong", "widescreen", "pauseretry", "tutorialreplay", "planetmenu" };
    static readonly string[] UsKeys = { "dub", "voices", "signs" };
    // A disc picked in the game, not imported yet.
    bool UsDiscWaits => UsDiscKnown && HasImportedDisc != null && discPath != null;
    bool UsDiscUsable => UsDiscKnown && (!UsDiscWaits || extrasUsed);
    // The extras in use have no film dub: its switch keeps the player's choice for the day a disc brings the films, and
    // shows off until then. A disc picked in setup and not built yet still brings them.
    bool DubNeedsDisc => HasImportedFilms?.Invoke() == false && qaOutput == null
        && (discPath == null || HasImportedDisc != null || usBuildError != null && usFilmsOnly);
    IEnumerable<string> Switchable => UsDiscUsable ? PresetKeys.Concat(UsKeys) : PresetKeys;

    /// The player changed a switch by hand. The preset saved stays the one it was changed from:
    /// what has no row here goes by it.
    bool IsCustom => Switchable.Any(key => toggles.GetValueOrDefault(key) != (preset == Preset.Chef) && (HasSetting?.Invoke(key) ?? true));

    // The player's own switches, while the screen is open, from before they tried a preset.
    Dictionary<string, bool> own;
    Preset ownPreset;

    /// The player picked a preset, or (null) their own switches again: apply it and save every switch.
    /// Only a player's choice saves; building the screen and the QA tour only apply.
    void ChoosePreset(Preset? pick)
    {
        var (back, backPreset) = (own, ownPreset);
        if (IsCustom) (own, ownPreset) = (Switchable.ToDictionary(key => key, key => toggles.GetValueOrDefault(key)), preset);
        preset = pick ?? backPreset;
        ApplyPreset();
        if (pick == null)
            foreach (var key in Switchable) if (back.TryGetValue(key, out bool on)) toggles[key] = on;
        SaveAll();
    }

    /// The Preset row's choices, and the one that is on.
    (string[] Options, int Index) PresetChoices()
    {
        bool custom = IsCustom;
        return (custom || own != null ? new[] { "Chef's choice", "Original REROLL", "Custom" } : new[] { "Chef's choice", "Original REROLL" },
            custom ? 2 : preset == Preset.Chef ? 0 : 1);
    }
    Action refreshPage;

    /// Takes the saved preset and switches through the hooks (nothing saved: the preset's).
    public void LoadSaved()
    {
        if (LoadPreset?.Invoke() is { } savedPreset) preset = savedPreset == "original" ? Preset.Original : Preset.Chef;
        if (LoadSetting != null)
            foreach (var key in toggles.Keys.ToList())
                if (LoadSetting(key) is { } saved) toggles[key] = saved;
    }

    /// Saves every switch and the preset as the screen shows them (`include`:
    /// only the switches it accepts).
    public void SaveAll(Func<string, bool, bool> include = null)
    {
        if (SaveSetting != null)
            foreach (var (key, on) in toggles.ToList())
                if (!NotBuilt.Contains(key) && (include == null || include(key, on))) SaveSetting(key, on);
        SavePreset?.Invoke(preset == Preset.Chef ? "chef" : "original");
    }

    // Rows 1-3 are the code stage (decompile; patch; compile), run when the
    // app loads its game code from game-data (CodeInputs set). Rows 4 and 5
    // read the data (art, sound and films stay in the copy). Row 6 imports the
    // US PS2 disc extras when a known US disc was added. Each row is done when
    // its stage reaches Until. Times: the 2026-11-18 importer runs.
    static readonly (string Name, string Stage, double Until, string Shown)[] BuildSteps =
    {
        ("Check your copy", null, 1, "0.01 s"),
        ("Read the game code", "code", 0.4, "about 3 s"),
        (Windows ? "Adapt it for this PC" : "Adapt it for Mac", "code", 0.8, "0.1 s"),
        ("Rebuild it", "code", 1, "about 1.5 s"),
        ("Read art and stages", "unity", 1, "about 20 s"),
        ("List the sounds", "audio", 1, "about 45 s"),
        ("Check and add US PS2 disc extras", "us", 1, "about 12 s"),
    };

    /// The code stage's inputs in an app that loads its game code from
    /// game-data; null (rows 1-3 not built) in a development build.
    public Func<KatamariReroll.Import.GameImport.CodeInputs> CodeInputs;

    ProgressBar meter;
    Label[] buildIcons, buildTimes;
    bool buildRunning;
    /// The import is running. The game's Settings then keeps this screen when it
    /// closes (SettingsOverlay), so there is never a second one into the same folder.
    public bool Building => buildRunning;
    /// The game's Settings: the import has ended, well or not, perhaps with nobody there.
    public Action BuildEnded;
    void BuildOver() { buildRunning = false; BuildEnded?.Invoke(); }

    /// Setup opened only because another version of the app built the game code:
    /// builds it again without asking (a few seconds) and goes on to the game.
    bool updating;
    public void UpdateCode()
    {
        // The copy on record can't be built from any more, and Steam's places have no other: setup asks for one.
        if (rerollDir == null)
        {
            openReason = "incomplete";
            step = 0;
            Render();
            return;
        }
        updating = true;
        step = 4;
        Render();
    }

    /// The launcher sets this when setup opened with the key held, and another version of the app
    /// built the game code: the REROLL copy on record. "Back to game" then builds the code first.
    public string OldCodeFrom;
    /// The REROLL folder of the last build, null before the first, also when it is gone: setup looks there first, and finds it when it is put back.
    public string LastReroll;
    void BackToGame()
    {
        SaveWaitingDisc?.Invoke("");
        if (OldCodeFrom == null) { Finish(); return; }
        // A copy or disc picked here and not built isn't part of the game to go back to.
        if (rerollDir != OldCodeFrom) TryUse(OldCodeFrom);
        if (discPath != null) { disc = Disc.None; discName = discPath = discVerdict = null; }
        buildError = null;
        UpdateCode();
    }

    /// Settings opens again on a kept screen: the build page, when the import is
    /// still running or ended with something to say. False when there is nothing to show.
    public bool ShowUnfinishedBuild()
    {
        // Or another copy or disc was chosen while it ran, and Build pressed: that build is still to come.
        if (!buildRunning && buildError == null && usBuildError == null && !(step == 4 && !settings && BuildStale)) return false;
        LoadSaved(); // the bird's options or the pause screen may have changed some meanwhile
        settings = false;
        step = rerollDir == null ? 1 : 4; // the copy picked meanwhile is gone
        Render();
        return true;
    }
    // What the last build read. Another copy or disc picked since needs a build of its own.
    string builtReroll, builtDisc;
    bool BuildStale => (built || buildError != null) && !buildSimulated
        && (builtReroll != rerollDir || (UsDiscKnown && discPath != null && builtDisc != discPath));
    string buildError;
    // The blank parts of REROLL's files it stopped at, or null: the player can say to go on.
    List<string> buildGaps;
    // The stage it stopped in; null for the check of the copy, "" for none.
    string buildErrorStage;
    // The US disc extras failed; the rest of the build is usable.
    string usBuildError;
    bool usFilmsOnly; // only their last part, the film dub
    bool buildSimulated;
    // Written by the import thread, read each frame.
    readonly Dictionary<string, double> stageDone = new();
    readonly Dictionary<string, double> stageSeconds = new();
    readonly object buildGate = new();

    /// A row that does real work in this build.
    bool Wired(int i) => i == 0 || BuildSteps[i].Stage is "unity" or "audio" or "us" || (BuildSteps[i].Stage == "code" && CodeInputs != null);
    bool UsDiscKnown => disc != Disc.None && discVerdict == "known";
    // A disc the game already imported has no path to read again; its extras stay.
    bool UsDiscAlreadyImported => UsDiscKnown && discPath == null && !(buildSimulated || qaOutput != null || rerollDir == null);
    // Imported extras that an app update left behind, or that a quit cut short: in use, but only the disc can redo them.
    bool UsNeedsDisc => UsDiscKnown && discPath == null && qaOutput == null
        && (KatamariReroll.Import.GameImport.UsExtrasNeedDisc(KatamariReroll.Platform.GameDataFolder.Root) || HasImportedDisc != null && !HasImportedDisc());
    const string UsNeedsDiscText = "Your US extras are from an older version of Rock and Reroll, or some of them are missing. The game still uses them as they are. To update them, add your US PS2 disc again.";
    bool RowSkipped(int i) => !Wired(i) || (i == 6 && (!UsDiscKnown || UsDiscAlreadyImported));

    void BuildStep()
    {
        if (BuildStale) { built = false; buildError = null; }
        if (!built && buildError == null) usBuildError = null; // a new build starts below: the last one's failure is over
        heading.Text = built ? "Ready" : buildError != null ? "The build stopped" : Windows ? "Building your PC version" : "Building your Mac version";
        meter = new ProgressBar { MaxValue = 1, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 8) };
        meter.AddThemeStyleboxOverride(EngineValues.Keep("background"), Box(new Color("#0f1433"), 4, Line, 1, 0, 0));
        meter.AddThemeStyleboxOverride(EngineValues.Keep("fill"), Box(Pink, 4, null, 0, 0, 0));
        content.AddChild(meter);
        buildIcons = new Label[BuildSteps.Length];
        buildTimes = new Label[BuildSteps.Length];
        for (int i = 0; i < BuildSteps.Length; i++)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride(EngineValues.Keep("separation"), 8);
            var icon = new Label { CustomMinimumSize = new Vector2(16, 0) };
            buildIcons[i] = icon;
            row.AddChild(icon);
            bool skipped = RowSkipped(i);
            var note = i == 6 && disc == Disc.None ? "  (skipped: no disc)" : i == 6 && !UsDiscKnown ? "  (skipped: not the US disc)" : i == 6 && UsNeedsDisc ? "  (needs the disc again)" : i == 6 && UsDiscAlreadyImported ? "  (already added)" : !Wired(i) ? "  (not built yet)" : "";
            var name = new Label { Text = BuildSteps[i].Name + note, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            name.AddThemeColorOverride(EngineValues.Keep("font_color"), skipped ? Mute : Ink);
            row.AddChild(name);
            var time = new Label { Text = skipped ? "—" : BuildSteps[i].Shown };
            time.AddThemeColorOverride(EngineValues.Keep("font_color"), Mute);
            time.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
            buildTimes[i] = time;
            row.AddChild(time);
            content.AddChild(row);
        }
        if (updating && buildError == null) Text(Reasons["code"], 13, Amber);
        if (buildError != null) Text(buildError, 13, buildGaps != null ? Amber : Red);
        if (built && keptArt && Asked) OfferRebuild();
        if (UsNeedsDisc) Text(UsNeedsDiscText, 13, Amber);
        if (usBuildError != null) Text(usFilmsOnly
            ? $"Added the US voices and signs, but not the English film dub: {usBuildError.TrimEnd('.')}. The game is ready without the dub. To try again, add the disc again in Settings."
            : $"Couldn't add the US disc extras: {usBuildError.TrimEnd('.')}. The game is ready {(extrasUsed ? "with the ones it had" : "without them")}. To try again, add the disc again in Settings.", 13, Amber);
        Muted(buildSimulated
            ? "Tour: the steps are simulated here."
            // The disc's extras aren't needed to play: setup won't open again for them.
            : UsDiscKnown && discPath != null ? "Safe to quit: the build continues at the step where it stopped. Keep the US disc where it is until its step is done. If you quit during that step, go on with it in Settings → US disc extras."
            : CodeInputs != null ? "Safe to quit: the build continues at the step where it stopped."
            : "Safe to quit: the build continues at the step where it stopped. This development build has the game code built in.");
        if (!updating || buildError != null) Action("Back", Back);
        if (built && usBuildError != null) Action("Try the disc again", () => { built = false; Render(); });
        if (buildError != null && buildGaps != null) Action("Use it anyway", () => { gapsAccepted.UnionWith(buildGaps); buildError = null; StartBuild(); Render(); });
        if (buildError != null) Action("Try again", () => { buildError = null; StartBuild(); Render(); }, primary: true);
        else Action(built ? "Continue" : "Building…", Next, primary: true, disabled: !built);
        if (!built && !buildRunning && buildError == null) StartBuild();
        UpdateBuild();
    }

    // The last build found everything converted already, and changed nothing.
    bool nothingRebuilt;
    // Or at most built the game code again, as after an update of the app.
    bool keptArt;
    // "Rebuild everything" was pressed; the build that does it is the next one.
    bool startOver;

    /// The game on record is whole, whatever copy is picked here: the player can go back to it. So also while a
    /// rebuild asked for in the game can't begin (a REROLL copy that lacks a file); not after one that began and stopped.
    static bool Whole(string root, KatamariReroll.Import.GameImport.CodeInputs code) =>
        KatamariReroll.Import.GameImport.ReadRecord(root)?["reroll"]?.GetValue<string>() is { } built
        && KatamariReroll.Import.GameImport.Complete(root, built, code != null, code?.Key);
    bool StillWhole() => Whole(KatamariReroll.Platform.GameDataFolder.Root, CodeInputs?.Invoke());

    /// The check behind a build finds what is gone, not what is damaged inside: that is the player's to say.
    void OfferRebuild()
    {
        var root = KatamariReroll.Platform.GameDataFolder.Root;
        if (OverGame && KatamariReroll.Import.GameImport.RebuildAsked(root))
        {
            Text("Rock and Reroll rebuilds everything the next time you start it.", 13, Amber);
            return;
        }
        var again = SmallButton(OverGame ? "Rebuild at the next start" : "Rebuild everything");
        again.Pressed += () =>
        {
            if (!OverGame) { startOver = true; built = false; }
            else
            {
                try { KatamariReroll.Import.GameImport.AskForRebuild(root); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { buildError = "Couldn't note the rebuild: " + KatamariReroll.Import.GameImport.Reason(e); }
            }
            Render();
        };
        Row((nothingRebuilt ? "Your game data was already complete, so setup didn't convert it again." : "Setup rebuilt the game's code and kept the art and sounds it had converted before.") + " Is something in the game missing or wrong?", right: again);
    }

    void StartBuild()
    {
        buildRunning = true;
        usBuildError = null;
        buildGaps = null;
        nothingRebuilt = keptArt = false;
        lock (buildGate) { stageDone.Clear(); stageSeconds.Clear(); }
        buildSimulated = qaOutput != null || rerollDir == null;
        if (buildSimulated)
        {
            // The screenshot tour, or no REROLL folder.
            _ = SimulateBuild();
            return;
        }
        builtReroll = rerollDir;
        builtDisc = UsDiscKnown ? discPath : null;
        SaveWaitingDisc?.Invoke(builtDisc ?? "");
        var import = new KatamariReroll.Import.GameImport(rerollDir, KatamariReroll.Platform.GameDataFolder.Root)
        {
            Code = CodeInputs?.Invoke(),
            UsDiscPath = builtDisc,
            GapsAccepted = new(gapsAccepted),
            GameRunning = OverGame,
            StartOver = startOver || !OverGame && KatamariReroll.Import.GameImport.RebuildAsked(KatamariReroll.Platform.GameDataFolder.Root),
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string current = null;
        double startedAt = 0;
        import.Log = line => GD.Print("[setup-build] " + line);
        import.Progress = (stage, fraction) =>
        {
            lock (buildGate)
            {
                if (stage != current) { current = stage; startedAt = clock.Elapsed.TotalSeconds; }
                stageDone[stage] = fraction;
                stageSeconds[stage] = clock.Elapsed.TotalSeconds - startedAt;
            }
        };
        Task.Run(() => import.Run()).ContinueWith(task =>
        {
            Callable.From(() =>
            {
                BuildOver();
                startOver = import.StartOver; // still to do when it stopped before it began
                if (task.Exception is { } failure)
                {
                    // One failure of many alike, when parallel work hit the same cause.
                    var e = failure.Flatten().InnerExceptions[0];
                    GD.PushError("[setup-build] " + e);
                    // Before the first stage only a bad copy fails the check; a locked game-data folder is no step's fault.
                    buildErrorStage = current ?? (e is InvalidDataException or KatamariReroll.Import.GameImport.GapsException ? null : "");
                    buildGaps = (e as KatamariReroll.Import.GameImport.GapsException)?.Files;
                    buildError = buildGaps != null ? e.Message + " Let Steam finish, or download REROLL again. Then try again. " + MeantToBe
                        : "Couldn't convert your copy: " + KatamariReroll.Import.GameImport.Reason(e);
                }
                else
                {
                    built = true;
                    SaveWaitingDisc?.Invoke(""); // imported, or it failed and the page says so
                    (nothingRebuilt, keptArt) = (import.WasComplete, import.KeptArt);
                    OldCodeFrom = null;
                    if (UsDiscKnown) (usBuildError, usFilmsOnly) = (import.UsError, import.UsFilmsOnly);
                    else if (import.UsError != null) builtDisc = null; // the disc was removed meanwhile
                    if (UsDiscKnown && discPath != null && (usBuildError == null || usFilmsOnly) && HasImportedDisc != null)
                    {
                        if (!HasImportedDisc()) (usBuildError, usFilmsOnly) = ("The extras are unavailable in the game's active data folder.", false);
                        else if (!usFilmsOnly) ApplyDisc();
                        else
                        {
                            // The voices and signs are there. The disc still waits, to be tried again for the films.
                            SwitchUsExtras();
                            extrasUsed = extrasWhole = true;
                        }
                    }
                }
                if (updating && built && usBuildError == null) { Finish(); return; }
                updating = false; // a failure is setup's to sort out, page by page
                // Settings can be closed meanwhile; it draws the page when it opens again.
                if (step is 0 or 4 && !settings && GodotObject.IsInstanceValid(root) && root.IsVisibleInTree()) Render();
            }).CallDeferred();
        });
    }

    async Task SimulateBuild()
    {
        var stages = KatamariReroll.Import.GameImport.AllStages.ToList();
        if (UsDiscKnown) stages.Add(KatamariReroll.Import.GameImport.UsStage);
        foreach (var stage in stages)
            for (int k = 1; k <= 10; k++)
            {
                await root.ToSignal(root.GetTree().CreateTimer(qaOutput != null ? 0.02 : 0.2), SceneTreeTimer.SignalName.Timeout);
                lock (buildGate) stageDone[stage] = k / 10.0;
            }
        BuildOver();
        built = true;
        if (step == 4 && !settings) Render();
    }

    void UpdateBuild()
    {
        if (buildIcons == null) return;
        double total = 0, done = 0;
        bool reachedCurrent = false, stopped = buildError != null && !built;
        lock (buildGate)
        {
            for (int i = 0; i < BuildSteps.Length; i++)
            {
                bool skipped = RowSkipped(i);
                var stage = BuildSteps[i].Stage;
                double reached = built || stage == null ? 1 : stageDone.TryGetValue(stage, out var f) ? f : 0;
                double fraction = Math.Min(1, reached / BuildSteps[i].Until);
                if (stage != null && !skipped) { total += 1; done += fraction; }
                bool lastRow = i + 1 == BuildSteps.Length || BuildSteps[i + 1].Stage != stage;
                // A stage can count all its files and still fail: then its last row did.
                bool stoppedHere = stopped && !skipped && stage == buildErrorStage && (fraction < 1 || lastRow);
                if (stoppedHere) stopped = false;
                bool finished = !skipped && !stoppedHere && fraction >= 1;
                bool active = !skipped && !finished && !reachedCurrent && buildRunning;
                if (active) reachedCurrent = true;
                var icon = buildIcons[i];
                if (!GodotObject.IsInstanceValid(icon)) return;
                bool failed = stoppedHere || i == 6 && usBuildError != null;
                icon.Text = skipped ? "–" : failed ? "✗" : finished ? "✓" : active ? "◌" : "○";
                icon.AddThemeColorOverride(EngineValues.Keep("font_color"), skipped ? Mute : failed ? Red : finished ? Lime : active ? Pink : Mute);
                // A stage's time goes on its last row; rows before it just tick.
                if (!skipped && stage != null && stageSeconds.TryGetValue(stage, out var seconds) && GodotObject.IsInstanceValid(buildTimes[i]))
                    buildTimes[i].Text = stoppedHere || finished && lastRow ? $"{seconds:F1} s" : finished ? "✓" : $"{fraction * 100:F0}%";
            }
        }
        if (GodotObject.IsInstanceValid(meter)) meter.Value = total > 0 ? done / total : 1;
    }

    void PhysicsProcess(double delta)
    {
        if (buildRunning && step == 4 && !settings) UpdateBuild();
    }

    void Ready()
    {
        heading.Text = "Ready to roll";
        if (OverGame)
        {
            Text("Setup is done. The game goes on where you left it.", 14, Ink);
            Text("To use everything that setup built, quit Rock and Reroll and start it again.", 14, Ink);
        }
        else ReadyToStart();
        // \u00a0 keeps each arrow on the line of the word before it.
        int size = Windows ? 12 : 13; // Segoe UI is wider: at 13 the last line needs scrolling
        KeyText(WhereToChange.PanelLine(Windows), size, Ink);
        KeyText(WhereToChange.PagesLine(Windows), size, Ink);
        KeyText(WhereToChange.RerunLine(Windows), size, Ink);
        Muted("After an app update, a quick rebuild runs before the game starts.");
        Action("Settings", () => { settings = true; settingsTab = "Play"; Render(); });
        Action(OverGame ? "Back to game" : "Play", Finish, primary: true);
    }

    /// What Play does.
    void ReadyToStart()
    {
        Text(Windows ? "Your PC version is built. From now on the app opens straight into the game." : "Your Mac version is built. From now on the app opens straight into the game.", 14, Ink);
        if (HasSave?.Invoke() ?? false)
        {
            Row(toggles.GetValueOrDefault("autoload") && (HasLastGame?.Invoke() ?? false) ? "Your last game loads after a short countdown." : "REROLL's save screen: choose a game.", boldLead: "1 · Your game");
            Row("REROLL's film and title. Press Start to go to the Prince's planet.", boldLead: "2 · Title");
        }
        else
        {
            Row("REROLL's opening film.", boldLead: "1 · Film");
            Row("Press Start, and the King teaches you to roll.", boldLead: "2 · Tutorial");
        }
    }

    // ---------------- Settings ----------------

    void StartSetupAgain()
    {
        openReason = "rerun";
        settings = false;
        step = 0;
        built = false;
        buildError = null;
        Render();
    }

    void SettingRow(string label, string key, string detail = null, bool enabled = true, string gate = null)
    {
        if (NotBuilt.Contains(key)) { enabled = false; gate = "NOT BUILT YET"; }
        Row(label, right: Toggle(key, enabled), gate: gate);
        if (detail != null) Muted(detail);
    }

    void RenderSettings()
    {
        heading.Text = settingsTab;
        bool hasDisc = UsDiscUsable;
        switch (settingsTab)
        {
            case "Play":
                var (presets, picked) = PresetChoices();
                var presetPicker = Cycler(presets, picked, i =>
                {
                    ChoosePreset(i switch { 0 => Preset.Chef, 1 => Preset.Original, _ => null });
                    // Redraw the switches the preset changed, keeping the focus on it.
                    Callable.From(Render).CallDeferred();
                }, out var showPreset);
                refreshPage = () => { var (options, index) = PresetChoices(); showPreset(options, index); };
                Row("Preset", right: presetPicker);
                Muted(InGame ? "Most changes apply at once or the next time they are used. Smooth motion, wide windows and the \"Over 10 cm\" signs apply the next time the game starts."
                    : "Switching takes effect at the next safe point: the planet, the title, or the next level.");
                SettingRow("Smooth 60 fps motion", "smooth", "The game still thinks at 30 Hz; the in-between frames are drawn. Applies the next time the game starts.");
                SettingRow("Retry on the pause screen", "pauseretry", "Select/Back on the pause screen restarts the mission, after a Yes/No question. A new game's first level and 2-player games have no Retry.");
                SettingRow("Tutorial on the planet's options screen", "tutorialreplay", "A Tutorial row on the bird's options screen replays the first tutorial.");
                SettingRow("Quick menu on the planets", "planetmenu", "Select/Back on the Home Planet or Earth lists every unlocked place except the Space Mushroom (2 players); the Prince goes to the one you pick.");
                SettingRow("Sound", "sound", "Applies at once. REROLL's own volumes still apply.");
                foreach (var level in GameVolumes?.Invoke() ?? Array.Empty<GameLevel>())
                {
                    var slider = new HSlider { MinValue = 0, MaxValue = 1, Step = level.Step, Value = level.Get(), FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(220, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter };
                    var set = level.Set;
                    slider.ValueChanged += value => set((float)value);
                    slider.Scrollable = false; // the wheel is the page's
                    Row(level.Label, right: slider);
                }
                if (GameVolumes != null && GameVolumesNote != null) Muted(GameVolumesNote());
                Row("Simulation", note: "Cleanroll");
                break;
            case "Controls":
                shownChoices.Clear();
                foreach (var choice in GameControls?.Invoke() ?? Array.Empty<GameChoice>())
                {
                    bool on = choice.Enabled?.Invoke() ?? true;
                    if (choice.Enabled != null) shownChoices.Add((choice.Enabled, on));
                    if (!on) { Row(choice.Label, note: choice.DisabledNote); continue; }
                    var set = choice.Set;
                    Row(choice.Label, right: Cycler(choice.Options, choice.Get(), i => set(i)));
                }
                if (GameControlsNote != null) Muted(GameControlsNote());
                break;
            case "Presentation":
                SettingRow("Fill wide and tall windows", "widescreen",
                    "From 4:3 to 32:9 (super ultrawide). REROLL itself is 16:9 with black bars. Applies the next time the game starts.");
                SettingRow("Every pad drives the Prince", "padsharing");
                SettingRow("PlayStation and Xbox button colors", "padcolors",
                    "In button prompts. Nintendo pads keep REROLL's white letters. Applies at once.");
                SettingRow("Smooth Earth globe on the planet", "smoothglobe");
                SettingRow("Easy-controls tutorial pictures", "easyart");
                SettingRow("The King's keyboard talk in the first tutorial", "kinglines",
                    "With a keyboard, he talks about it instead of a controller's vibration. The words are ours, not REROLL's. Applies at once.");
                SettingRow("WANDA WANDA in the first level", "tutorialsong",
                    "Only the first time, when a new game goes from the tutorial to Make a Star 1. As on the US PS2; REROLL plays You Are Smart there. Uses REROLL's own track.");
                psConfirm = LoadChoice?.Invoke(PsConfirmSetting) ?? psConfirm;
                var confirm = Cycler(new[] { "Auto: Circle in Japanese", "Cross", "Circle" }, psConfirm switch { "cross" => 1, "circle" => 2, _ => 0 }, i =>
                {
                    psConfirm = i switch { 1 => "cross", 2 => "circle", _ => "auto" };
                    SaveChoice?.Invoke(PsConfirmSetting, psConfirm);
                });
                Row("PlayStation confirm button", right: confirm);
                Muted("Auto follows REROLL: Circle confirms and Cross cancels when the game is in Japanese, as on Japanese consoles.");
                break;
            case "US disc extras":
                Problem();
                foreach (var (label, key, detail) in new[]
                {
                    ("US English family dub", "dub", null),
                    ("Pickup voices", "voices", InGame ? "After a disc import during the game, they may need the game to start again." : null),
                    ("\"Over 10 cm\" signs", "signs", "Applies the next time the game starts."),
                })
                {
                    bool usable = hasDisc && !(key == "dub" && DubNeedsDisc);
                    SettingRow(label, key, detail, enabled: usable, gate: usable ? null : "NEEDS DISC");
                }
                if (hasDisc && !UsDiscWaits)
                {
                    var remove = SmallButton("Remove");
                    remove.Pressed += RemoveDisc;
                    Row(discName, discVerdict == "known" ? Lime : Red, right: remove);
                    if (UsNeedsDisc)
                    {
                        var update = SmallButton("Run setup again…");
                        update.Pressed += StartSetupAgain;
                        Row("Needs the disc again", Amber, right: update);
                        Muted(UsNeedsDiscText);
                    }
                }
                else
                {
                    if (UsDiscKnown)
                    {
                        var setup = SmallButton("Import in setup…");
                        setup.Pressed += StartSetupAgain;
                        Row(discName, Amber, right: setup);
                    }
                    else if (disc != Disc.None)
                    {
                        Row(discName, Red, discVerdict == "blocked" ? "Rock and Reroll isn't allowed to read it" : "Could not verify the US PS2 disc");
                        if (discVerdict == "blocked") Muted(AllowDisc);
                    }
                    var buttons = new HBoxContainer();
                    buttons.AddThemeConstantOverride(EngineValues.Keep("separation"), 6);
                    var image = SmallButton("Add US PS2 disc…");
                    image.Pressed += ChooseDisc;
                    var drive = SmallButton("Use my disc drive");
                    drive.Pressed += UseDrive;
                    buttons.AddChild(image);
                    buttons.AddChild(drive);
                    Row(UsDiscKnown ? "Another US PS2 disc" : "No US PS2 disc", Amber, right: buttons);
                }
                break;
            case "Saves":
                SettingRow("Autosave", "autosave");
                SettingRow("Autoload your last game at start", "autoload");
                var slot = Cycler(new[] { "Off" }, 0, i => SaveSlot?.Invoke(i - 1), out var showSlot);
                // Without Autoload no slot is continued. The choice is kept.
                void FollowAutoload()
                {
                    bool on = toggles.GetValueOrDefault("autoload");
                    slot.Disabled = !on || SaveSlot == null;
                    if (on) showSlot(new[] { "Newest save", "Slot 1", "Slot 2", "Slot 3" }, (LoadSlot?.Invoke() ?? -1) + 1);
                    else showSlot(new[] { "Off" }, 0);
                }
                FollowAutoload();
                refreshPage = FollowAutoload;
                // This picks the next launch's slot; it doesn't
                // change the slot being played. That stays REROLL's own
                // choice on its Data screen.
                Row("Slot to continue on next launch", right: slot);
                if (SessionSlot != null)
                {
                    string To() => !toggles.GetValueOrDefault("autosave") ? "Off" : SessionSlot() is >= 0 and <= 2 and var current ? $"Slot {current + 1}" : "No slot yet";
                    var note = (Label)Row("Autosaving to", note: To()).GetChild(-1);
                    refreshPage += () => note.Text = To();
                }
                Muted("Autoload continues the slot above after 3 seconds. To choose another, move at the title. With Newest save, or a slot without a game, the title starts at the newest save and waits for you. Autosave saves when you come back to the planet from a mission, or change something there. It uses the slot you last loaded or saved. A new game takes the first empty slot. If all three are full, save once at your house first.");
                break;
            case "About":
                Text("Rock and Reroll for Katamari Damacy", 15, Ink, 700);
                var setting = ProjectSettings.GetSetting("application/config/version");
                var version = setting.VariantType == Variant.Type.String ? setting.AsString() : "";
                setting.Own().Dispose();
                Muted((version.Length > 0 ? $"Version {version}. " : "") +
                    "A Godot port of Katamari Damacy REROLL, produced by AI: most of its code was written by AI coding agents " +
                    "(Anthropic's Claude and OpenAI's GPT models), directed and checked by one person.");
                Muted("Copyright (C) 2026 Nelson Chen. Rock and Reroll is licensed under the GNU GPL, version 3 only (GPL-3.0-only), and Cleanroll under the GNU LGPL, version 3 only (LGPL-3.0-only). " +
                    "Two folders of the source code, csgame/Shim and csgame/Host/Render, are under the MIT license, except for files that name another one.");
                Muted("Source code of this version: github.com/nelsonjchen/rocknreroll, tag v0.1.1.");
                Muted("Fan project. Not affiliated with or endorsed by Bandai Namco. Plays from your own copy of Katamari Damacy REROLL from Steam.");
                LicenseRow("godot", "Made with Godot Engine (.NET build)", "MIT");
                LicenseRow("others", ".NET, Cleanroll, Roslyn, ILSpy's decompiler, Mono.Cecil, AssetsTools.NET, NVorbis, ZstdSharp, pl_mpeg, MoltenVK, UnityPy, AssetStudio, SciPy, NumPy, Pillow, Python, FFmpeg, Rust crates, Unity's shaders, KinoObscurance and ACES");
                Muted("Thanks to The0x539's KatamariMods for documenting what REROLL lost from the PS2 game. The fixes here are separate and take no code from it: " +
                    "the shadow works another way, and the blur borrows a few ideas.");
                Muted("DualSense tutorial picture: rendered from a modified \"PS5 Controller\" model by Taohid Animation (Sketchfab), " +
                    "CC BY 4.0; the picture is CC BY 4.0 too. PlayStation and DualSense are trademarks of Sony Interactive Entertainment.");
                Muted("The Godot Engine logo on the start screen is by Andrea Calabró (2017), CC BY 4.0.");
                break;
            case "Advanced":
                SettingRow("Original simulation (exact)", "exactsim", Windows ? "Planned for after v0.1." : "Planned for after v0.1. Rebuilds REROLL's own simulation DLL on this Mac; needs Xcode command-line tools.", enabled: false);
                var rerun = SmallButton("Run setup again…");
                rerun.Pressed += StartSetupAgain;
                Row("Pick another REROLL copy, change the disc, or rebuild", right: rerun);
                break;
        }
    }

    /// Leaves Settings: back to the game, or to setup's last page in the setup app. A disc
    /// added here after the build needs one of its own first.
    void SettingsBack()
    {
        if (OverGame) { Finish(); return; }
        settings = false;
        if (step == 5 && BuildStale) step = 4;
        Render();
    }

    // ---------------- About: licenses ----------------

    /// Godot's own notice plus every component built into the engine, read
    /// from the running engine so it always matches the shipped build.
    static string GodotLicenses()
    {
        var text = new StringBuilder();
        text.AppendLine(Engine.GetLicenseText()).AppendLine();
        text.AppendLine("Third-party components in Godot Engine").AppendLine();
        foreach (var component in Engine.GetCopyrightInfo())
        {
            text.AppendLine(component["name"].AsString());
            foreach (var part in component["parts"].AsGodotArray<Godot.Collections.Dictionary>())
            {
                foreach (var holder in part["copyright"].AsStringArray()) text.AppendLine("  (c) " + holder);
                text.AppendLine("  License: " + part["license"].AsString());
            }
            text.AppendLine();
        }
        text.AppendLine("License texts").AppendLine();
        foreach (var (name, body) in Engine.GetLicenseInfo())
            text.AppendLine(name.AsString()).AppendLine().AppendLine(body.AsString()).AppendLine();
        return text.ToString();
    }

    /// Everything else the app ships: csgame/Licenses/THIRD-PARTY-NOTICES.txt,
    /// made by tools/third_party_notices.py and embedded in this assembly.
    static string OtherLicenses()
    {
        using var stream = typeof(SetupScreen).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt");
        if (stream == null) return "The license notices are missing from this build.";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// A row whose button opens its license text right under it, and keeps the focus.
    void LicenseRow(string which, string text, string note = null)
    {
        var button = SmallButton(licenseView == which ? "Hide" : "Licenses…");
        button.Pressed += () => { licenseView = licenseView == which ? null : which; licensePress = which; Render(); };
        var panel = Row(text, note: note, right: button).GetParent<Control>();
        if (licenseView == which) LicenseBox(which == "godot" ? GodotLicenses() : OtherLicenses());
        if (licensePress != which) return;
        licensePress = null;
        railFocus = button;
        _ = ShowRowSoon(panel);
    }

    /// Rows of the page before this one take up room until the next frame.
    async Task ShowRowSoon(Control row)
    {
        var tree = root.GetTree();
        for (int i = 0; i < 2; i++) await row.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        ShowRow(row);
    }

    void LicenseBox(string text)
    {
        var box = new TextEdit
        {
            Text = text, Editable = false, ContextMenuEnabled = true, SelectingEnabled = true,
            // The notices are hard-wrapped at 78 columns; scroll sideways rather than rewrap.
            WrapMode = TextEdit.LineWrappingMode.None,
            // As tall as fits on the page with its row above.
            CustomMinimumSize = new Vector2(0, 240), FocusMode = FocusModeEnum.All,
        };
        box.AddThemeFontOverride(EngineValues.Keep("font"), Monospace);
        box.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 10);
        box.AddThemeColorOverride(EngineValues.Keep("font_readonly_color"), Body);
        foreach (var state in new[] { "normal", "read_only", "focus" })
            box.AddThemeStyleboxOverride(EngineValues.Keep(state), Box(new Color("#0f1433"), 7, Line, 1, 10, 8));
        // Taken here: only the control itself can keep a pad's press from moving the focus on as well.
        // An arrow key moves the caret, and past the first or last line it leaves the box, as a pad does at its ends.
        box.GuiInput += input =>
        {
            int step = Pressed(input, "ui_down") ? 1 : Pressed(input, "ui_up") ? -1 : 0;
            if (step == 0) return;
            if (input is InputEventKey key)
            {
                if (key.GetModifiersMask() != 0 || box.GetCaretLine() != (step < 0 ? 0 : box.GetLineCount() - 1)) return;
                if (box.FindValidFocusNeighbor(step > 0 ? Side.Bottom : Side.Top) is not { } next) return;
                next.GrabFocus();
            }
            else if (Scrolls(box, step)) box.ScrollVertical += step * 4;
            else return;
            box.AcceptEvent();
        };
        content.AddChild(box);
    }

    // ---------------- QA tour ----------------

    async Task QaTourLogged()
    {
        try { await QaTour(); }
        catch (Exception e)
        {
            Directory.CreateDirectory(qaOutput);
            File.WriteAllText(Path.Combine(qaOutput, "tour-error.txt"), e.ToString());
            GD.PrintErr(e.ToString());
            root.GetTree().Quit(1);
        }
    }

    /// --qa-build: run the real build from the Build step (KATAMARI_GAME_DATA
    /// should name a folder made for the test), screenshot it while running and
    /// when done, and write build.json's stages and the step times.
    bool qaRealBuild;
    List<string> codeRefs;

    async Task QaBuild(Func<string, Task> shot)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // The pages a first run passes through, as found: why setup opened,
        // then the REROLL folder the search found by itself (or none).
        step = 0; Render(); await shot("welcome");
        step = 1; guide = 0; Render(); await shot("find-reroll");
        var outputDir = qaOutput;
        qaOutput = null; // the build below is the real one
        step = 4; Render();
        bool midShot = false;
        while (!built && buildError == null)
        {
            await root.ToSignal(root.GetTree(), SceneTree.SignalName.ProcessFrame);
            double unity;
            lock (buildGate) stageDone.TryGetValue("unity", out unity);
            if (!midShot && unity > 0.3) { midShot = true; qaOutput = outputDir; await shot("build-running"); qaOutput = null; }
        }
        qaOutput = outputDir;
        Render();
        await shot(built ? "build-done" : "build-error");
        var seconds = new Dictionary<string, double>();
        lock (buildGate) foreach (var (k, v) in stageSeconds) seconds[k] = Math.Round(v, 1);
        File.WriteAllText(Path.Combine(qaOutput, "build-result.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            built, error = buildError, total = Math.Round(clock.Elapsed.TotalSeconds, 1), stages = seconds,
            reroll = rerollDir, gameCodeKnown = rerollHash == KnownGameCode, reason = openReason, simulated = buildSimulated,
            gameData = KatamariReroll.Platform.GameDataFolder.Root,
            record = KatamariReroll.Import.GameImport.ReadRecord(KatamariReroll.Platform.GameDataFolder.Root)?.ToJsonString(),
        }));
        // In the app's launcher: press Play, so the run goes on into the game.
        if (InGame && built) { step = 5; Render(); await shot("ready"); Finish(); return; }
        root.GetTree().Quit(built ? 0 : 1);
    }

    async Task QaTour()
    {
        Directory.CreateDirectory(qaOutput);
        var shots = new List<string>();
        async Task Shot(string name)
        {
            for (int i = 0; i < 3; i++) await root.ToSignal(root.GetTree(), SceneTree.SignalName.ProcessFrame);
            RenderingServer.ForceDraw(false);
            var path = Path.Combine(qaOutput, name + ".png");
            // Headless has no picture; the pages still run.
            if (DisplayServer.GetName() != "headless") root.GetViewport().GetTexture().GetImage().SavePng(path);
            shots.Add(name);
        }
        if (qaRealBuild) { await QaBuild(Shot); return; }
        string found = rerollDir;
        step = 0; Render(); await Shot("01-welcome");
        rerollDir = null; step = 1; guide = 0; Render(); await Shot("02-find-guide");
        guide = 1; Render(); await Shot("03-find-waiting");
        rerollDir = found; if (found != null) { Render(); await Shot("04-find-found"); }
        step = 2; Render(); await Shot("05-disc-none");
        disc = Disc.Image; discName = "Katamari Damacy (USA).iso"; discVerdict = "known"; ApplyPreset(); Render(); await Shot("06-disc-added");
        step = 3; Render(); await Shot("07-preset");
        step = 4; Render();
        while (!built) await root.ToSignal(root.GetTree(), SceneTree.SignalName.ProcessFrame);
        await Shot("08-build-done");
        step = 5; Render(); await Shot("09-ready");
        settings = true;
        foreach (var tab in Tabs) { settingsTab = tab; Render(); await Shot("10-settings-" + tab.ToLowerInvariant().Replace(' ', '-')); }
        settingsTab = "About";
        licenseView = licensePress = "godot"; Render(); await Shot("10-settings-about-godot-licenses");
        licenseView = licensePress = "others"; Render(); await Shot("10-settings-about-other-licenses");
        licenseView = null;
        disc = Disc.None; discName = null; discPath = null; discVerdict = null; ApplyPreset();
        settingsTab = "US disc extras"; Render(); await Shot("11-settings-no-disc");
        settings = false; step = 0; openReason = "changed"; Render(); await Shot("12-reopened-changed");
        openReason = "option"; Render(); await Shot("13-reopened-option");
        File.WriteAllText(Path.Combine(qaOutput, "tour.json"),
            "{\"screens\":[" + string.Join(",", shots.Select(s => $"\"{s}\"")) + $"],\"rerollFound\":{(found != null ? "true" : "false")},\"gameCodeKnown\":{(rerollHash == KnownGameCode ? "true" : "false")}" + "}");
        root.GetTree().Quit();
    }
}

/// Where the player's own REROLL may be, and how a folder is shown. Only reads
/// files and the registry.
/// No Godot calls, so the parsing is testable headless.
public static class RerollSearch
{
    public const string InstallFolder = "Katamari Damacy REROLL";
    const string DefaultSteam = @"C:\Program Files (x86)\Steam";

    /// The first-run contract sets it, to see both guides.
    public static bool Windows { get; internal set; } = OperatingSystem.IsWindows();

    /// The home folder that paths are shortened against (HOME); null when unset.
    public static string Home => System.Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home ? home : null;

    /// A folder for the screen: on macOS and Linux, "~" for the home folder;
    /// on Windows, the full path.
    public static string Display(string path) => Windows ? path : Shorten(path, Home);

    /// `path` with a leading `home` folder written as "~". Unchanged when home
    /// is empty or isn't a whole-folder prefix of path.
    public static string Shorten(string path, string home)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(home)) return path;
        home = home.TrimEnd('/');
        if (home.Length == 0) return path;
        if (path == home) return "~";
        return path.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    /// The library folders in Steam's steamapps/libraryfolders.vdf: the
    /// current form ("0" { "path" "D:\\SteamLibrary" ... }) and the old one
    /// ("1" "D:\\SteamLibrary"). Backslash escapes are undone.
    public static List<string> ParseLibraryFolders(string vdf)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(vdf)) return found;
        // Tokens: quoted strings, braces.
        var tokens = new List<string>();
        for (int i = 0; i < vdf.Length; i++)
        {
            char c = vdf[i];
            if (c == '{' || c == '}') tokens.Add(c.ToString());
            else if (c == '"')
            {
                var text = new StringBuilder();
                for (i++; i < vdf.Length && vdf[i] != '"'; i++)
                {
                    if (vdf[i] == '\\' && i + 1 < vdf.Length) i++;
                    text.Append(vdf[i]);
                }
                tokens.Add("\"" + text);
            }
            else if (c == '/' && i + 1 < vdf.Length && vdf[i + 1] == '/')
                while (i < vdf.Length && vdf[i] != '\n') i++;
        }
        int depth = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token == "{") { depth++; continue; }
            if (token == "}") { depth--; continue; }
            if (i + 1 >= tokens.Count || !tokens[i + 1].StartsWith('"')) continue;
            var key = token[1..];
            var value = tokens[i + 1][1..];
            // New form: "path" inside a numbered library block (depth 2).
            // Old form: a numbered key with a folder as its value (depth 1).
            if ((depth == 2 && key.Equals("path", StringComparison.OrdinalIgnoreCase)) ||
                (depth == 1 && key.Length > 0 && key.All(char.IsAsciiDigit)))
                if (value.Length > 0 && !found.Contains(value, StringComparer.OrdinalIgnoreCase)) found.Add(value);
            i++;
        }
        return found;
    }

    /// Steam's appmanifest_848350.acf records the actual `installdir`.
    /// Steam normally uses InstallFolder, but its manifest is authoritative
    /// after a moved or restored library. This parser stays file-system free so
    /// the setup contract can exercise escaped Windows paths on every host.
    public static string ParseInstallDir(string manifest)
    {
        if (string.IsNullOrEmpty(manifest)) return null;
        var strings = new List<string>();
        for (int i = 0; i < manifest.Length; i++)
        {
            if (manifest[i] != '"') continue;
            var value = new StringBuilder();
            for (i++; i < manifest.Length && manifest[i] != '"'; i++)
            {
                if (manifest[i] == '\\' && i + 1 < manifest.Length) i++;
                value.Append(manifest[i]);
            }
            strings.Add(value.ToString());
        }
        for (int i = 0; i + 1 < strings.Count; i++)
            if (strings[i].Equals("installdir", StringComparison.OrdinalIgnoreCase) && strings[i + 1].Length > 0)
                return strings[i + 1];
        return null;
    }

    /// Steam install folders on Windows: the registry's (current user, then
    /// machine) and the default.
    public static List<string> WindowsSteamRoots()
    {
        var roots = new List<string>();
        void Add(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try { dir = Path.GetFullPath(dir.Trim()); } catch (Exception) { return; }
            if (!roots.Contains(dir, StringComparer.OrdinalIgnoreCase)) roots.Add(dir);
        }
        if (OperatingSystem.IsWindows())
        {
            try { Add(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string); } catch (Exception) { }
            try { Add(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string); } catch (Exception) { }
        }
        Add(DefaultSteam);
        return roots;
    }

    /// Where Steam for Mac's download_depot may put REROLL, most likely first: below its own program, which is
    /// where the client's code builds the path from, or in its data folder. Empty without a home folder.
    public static List<string> MacCandidates()
    {
        if (Home is not { } home) return new();
        var steam = Path.Combine(home, "Library/Application Support/Steam");
        const string Depot = "steamapps/content/app_848350/depot_848351";
        return new() { Path.Combine(steam, "Steam.AppBundle/Steam/Contents/MacOS", Depot), Path.Combine(steam, Depot) };
    }

    /// Folders that may hold REROLL on Windows, most likely first: each Steam
    /// library's steamapps/common/Katamari Damacy REROLL, then a download_depot copy.
    public static List<string> WindowsCandidates()
    {
        var libraries = new List<string>();
        var depots = new List<string>();
        void AddLibrary(string dir)
        {
            try { dir = Path.GetFullPath(dir); } catch (Exception) { return; }
            if (!libraries.Contains(dir, StringComparer.OrdinalIgnoreCase)) libraries.Add(dir);
        }
        foreach (var steam in WindowsSteamRoots())
        {
            AddLibrary(steam);
            try
            {
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf)) foreach (var library in ParseLibraryFolders(File.ReadAllText(vdf))) AddLibrary(library);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            depots.Add(Path.Combine(steam, "steamapps", "content", "app_848350", "depot_848351"));
        }
        return WindowsCandidates(libraries, library =>
        {
            try
            {
                var manifest = Path.Combine(library, "steamapps", "appmanifest_848350.acf");
                return File.Exists(manifest) ? File.ReadAllText(manifest) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }).Concat(depots).ToList();
    }

    /// Candidate folders from already-discovered Steam libraries. The
    /// conventional install folder is retained when a partial library lacks a
    /// manifest. Public and file-system free for the headless contract.
    public static List<string> WindowsCandidates(IEnumerable<string> libraries, Func<string, string> readManifest)
    {
        var candidates = new List<string>();
        void Add(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && !candidates.Contains(path, StringComparer.OrdinalIgnoreCase)) candidates.Add(path);
        }
        foreach (var library in libraries ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(library)) continue;
            string install = null;
            try { install = ParseInstallDir(readManifest?.Invoke(library)); } catch (Exception) { }
            if (!string.IsNullOrWhiteSpace(install)) Add(Path.Combine(library, "steamapps", "common", install));
            Add(Path.Combine(library, "steamapps", "common", InstallFolder));
        }
        return candidates;
    }
}
