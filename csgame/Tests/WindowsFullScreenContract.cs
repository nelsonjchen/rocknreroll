#if !RECOVERED_ALC // drives REROLL's own QualitySetting, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using KatamariReroll.Setup;
using MyGame;
using MyGame.InputStatus;
using Mode = Godot.DisplayServer.WindowMode;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Alt+Enter on Windows (Host/WindowsFullScreen). Headless, with a stand-in for the window: key events go in
/// as Godot gives them, through the root window to Godot's own controls and the game's keyboard.
/// Goes on after a failure, so that a run without the feature names every rule it breaks.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/windows_full_screen_contract.tscn
public partial class WindowsFullScreenContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const KeyLocation Left = KeyLocation.Left, Right = KeyLocation.Right;
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    /// Windows' side: the window goes where it is put, and may lose focus as it changes.
    sealed class Desk : WindowService.GameWindow
    {
        public Mode Now = Mode.Windowed;
        public Rect2I Rect = new(100, 100, 1280, 720), Screen = new(0, 0, 3840, 2100);
        public bool Front = true;
        public int Changes;
        public Action Changed;
        public override bool Present => true;
        public override bool Focused => Front;
        public override Rect2I Usable => Screen;
        public override bool OnScreen(Rect2I frame) => Screen.HasPoint(frame.GetCenter());
        public override void ShowBorder() { }
        public override Rect2I Frame { get => Full ? new(0, 0, 3840, 2160) : Rect; set { if (!Full) Rect = value; } }
        public bool Full => Now is Mode.Fullscreen or Mode.ExclusiveFullscreen;
        public override Mode Mode { get => Now; set { if (Now == value) return; Now = value; Changes++; Changed?.Invoke(); } }
    }

    /// UnityHost's part: the game's keyboard, stopped while the tree is, and told of the focus.
    sealed partial class Game : Node
    {
        public readonly NativeInputBackend Keys = new();
        public bool Enter, Alt, Any;
        public string Text = "";
        public override void _Input(InputEvent e) => Keys.HandleEvent(e, 720);
        public override void _Process(double delta)
        {
            Enter |= Keys.GetKey(U.KeyCode.Return) || Keys.GetKey(U.KeyCode.KeypadEnter);
            Alt |= Keys.GetKey(U.KeyCode.LeftAlt) || Keys.GetKey(U.KeyCode.RightAlt);
            Any |= Keys.anyKeyDown;
            Text += Keys.inputString;
            Keys.EndFrame();
        }
        public override void _Notification(int what)
        {
            if (what == NotificationWMWindowFocusOut) Keys.ReleaseAll();
            else if (what == NotificationApplicationFocusOut || what == NotificationApplicationFocusIn) BackgroundPause.Focus(GetTree(), what == NotificationApplicationFocusIn);
            else if (what == NotificationPaused) Keys.Pause();
        }
        public void Clear() { Enter = Alt = Any = false; Text = ""; }
    }

    Desk desk;
    Game game;
    QualitySetting setting;
    InputController input;

    async Task Frames(int count = 2) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    /// One key event as Windows' Godot sends it. Its modifiers are what is held.
    readonly HashSet<Key> held = new();
    void Send(Key key, bool down, KeyLocation side = KeyLocation.Unspecified, bool echo = false)
    {
        if (down) held.Add(key); else held.Remove(key);
        Input.ParseInputEvent(new InputEventKey
        {
            Keycode = key, PhysicalKeycode = key, KeyLabel = key, Location = side, Pressed = down, Echo = echo,
            AltPressed = held.Contains(Key.Alt), CtrlPressed = held.Contains(Key.Ctrl), ShiftPressed = held.Contains(Key.Shift), MetaPressed = held.Contains(Key.Meta),
            Unicode = down && key is Key.Enter or Key.KpEnter ? 13 : 0,
        });
    }

    /// Alt down, Enter down and up, Alt up, over some frames.
    async Task AltEnter(Key enter = Key.Enter, KeyLocation side = Left)
    {
        Send(Key.Alt, true, side); await Frames();
        Send(enter, true); await Frames();
        Send(enter, false); await Frames();
        Send(Key.Alt, false, side); await Frames();
    }

    async Task Reset(Mode mode = Mode.Windowed)
    {
        held.Clear();
        foreach (var key in new[] { Key.Enter, Key.KpEnter, Key.Ctrl, Key.Shift, Key.Meta }) Send(key, false);
        Send(Key.Alt, false, Left); Send(Key.Alt, false, Right);
        await Frames();
        game.Keys.ReleaseAll();
        if (setting != null)
        {
            MacFullScreenContract.Status(setting)[1] = mode switch { Mode.ExclusiveFullscreen => 0, Mode.Fullscreen => 2, _ => 1 };
            setting.Refresh();
            setting.Save();
        }
        else desk.Now = mode;
        desk.Changes = 0;
        await Frames();
        game.Clear();
    }

    /// The Window Type in the file: what the next launch opens in.
    static int SavedType() => Path.Combine(FileManager.SaveTemporaryPath, "Setting/quality.setting") is var file && File.Exists(file) ? int.Parse(Crypt.Decrypt(File.ReadAllText(file)).Split(',')[1]) : -1;

    public override async void _Ready()
    {
        var (root, scratch) = (GetTree().Root, Path.Combine(Path.GetTempPath(), "rocknreroll-windows-full-screen-" + Guid.NewGuid().ToString("N")));
        int code = 0;
        try
        {
            U.Application.UserRoot = scratch;
            U.Application.runInBackground = false;
            WindowService.MacFullScreen = NativeInputBackend.Mac = false;
            WindowService.Desktop = desk = new Desk();
            U.Input.backend = null;
            AddChild(game = new Game());
            await Frames();

            WindowsFullScreen.Windows = false;
            WindowsFullScreen.Install(root);
            U.Input.backend = game.Keys;
            await AltEnter();
            Check(desk.Changes == 0 && game.Enter && game.Alt, "Mac: Option-Return is the game's, as before");
            WindowsFullScreen.Windows = true;
            WindowsFullScreen.Install(root);
            WindowsFullScreen.Install(root); // the launcher and the game both do

            await Reset();
            await Setup();
            await Keys();
            await Settings();
            await Controls();
            await Assigned();
            await Comma();
            await KeySetup();
            await Focus();
            await Busy();
            await Planet();
            FromAMac();
            if (failures == 0) GD.Print($"windows-full-screen-contract: PASS {checks}");
            else { GD.PrintErr($"windows-full-screen-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("windows-full-screen-contract: FAIL " + e); code = 1; }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
        GetTree().Quit(code);
    }

    /// First-run setup: the game has no settings yet. They then take over what the player did there.
    async Task Setup()
    {
        desk.Rect = new(700, 300, 850, 588);
        await AltEnter();
        Check(desk.Now == Mode.Fullscreen, "setup: Alt+Enter fills the screen");
        await AltEnter();
        Check(desk.Now == Mode.Windowed && desk.Rect == new Rect2I(700, 300, 850, 588), "setup: and gives its window back as it was");
        await AltEnter();
        setting = MacFullScreenContract.Settings();
        Check(desk.Now == Mode.Fullscreen && setting.IsFullScreenWindow, "setup's full screen goes on into the game");
        SettingFiles.Load(setting.Load, "quality.setting");
        setting.Refresh();
        Check(SavedType() == 2, "and is saved, with no settings file before it");

        // Setup opened again, over a file that says a window and no V Sync.
        MacFullScreenContract.Status(setting = MacFullScreenContract.Settings())[2] = 0;
        setting.Save();
        typeof(MacFullScreen).GetField("chosen", Any).SetValue(null, null);
        desk.Now = Mode.Windowed;
        await AltEnter();
        setting = MacFullScreenContract.Settings();
        SettingFiles.Load(setting.Load, "quality.setting");
        setting.Refresh();
        Check(desk.Now == Mode.Fullscreen && setting.IsFullScreenWindow && MacFullScreenContract.Status(setting)[2] == 0, "setup's full screen is newer than the saved window, and the other rows stay");
        await AltEnter();
        Check(desk.Now == Mode.Windowed && desk.Rect.Size == new Vector2I((int)setting.Resolution.x, (int)setting.Resolution.y), "the game's window then has its own size, not setup's");

        // Setup opened again, over a file that says Full Screen at a size below the screen's own.
        var rows = MacFullScreenContract.Status(setting);
        (int size, int type) = (rows[0], rows[1]);
        int last = ((List<List<string>>)typeof(QualitySetting).GetField("itemName", Any).GetValue(setting))[0].Count - 1;
        (rows[0], rows[1]) = (last, 0);
        setting.Save();
        typeof(MacFullScreen).GetField("chosen", Any).SetValue(null, null);
        WindowService.LastFullScreen = U.FullScreenMode.FullScreenWindow;
        WindowService.SetExclusiveResolution(null);
        desk.Now = Mode.Windowed;
        await AltEnter();
        setting = MacFullScreenContract.Settings();
        SettingFiles.Load(setting.Load, "quality.setting");
        setting.Refresh();
        Check(desk.Now == Mode.ExclusiveFullscreen && setting.IsFullScreen && SavedType() == 0, $"setup's full screen leaves a saved Full Screen as the player chose it ({desk.Now}, saved {SavedType()})");
        Check(WindowService.ExclusiveResolution == new Vector2I((int)setting.Resolution.x, (int)setting.Resolution.y) && MacFullScreenContract.Status(setting)[0] == last, $"drawn at the size chosen for it ({WindowService.ExclusiveResolution})");
        rows = MacFullScreenContract.Status(setting);
        (rows[0], rows[1]) = (size, type);
        setting.Refresh();
        setting.Save();
        WindowService.LastFullScreen = U.FullScreenMode.FullScreenWindow; // the tests below are a session's first switch
    }

    /// The settings folder was moved from a Mac. Its one full screen draws the display's own pixels, as Full-Screen Window
    /// does here; Full Screen would use the Resolution row, which the Mac never showed.
    void FromAMac()
    {
        void Load()
        {
            typeof(MacFullScreen).GetField("chosen", Any).SetValue(null, null);
            WindowService.LastFullScreen = U.FullScreenMode.FullScreenWindow;
            WindowService.SetExclusiveResolution(null);
            desk.Now = Mode.Windowed;
            setting = MacFullScreenContract.Settings();
            SettingFiles.Load(setting.Load, "quality.setting");
            setting.Refresh();
        }
        var (root, mac) = (U.Application.UserRoot, WindowService.MacFullScreen);
        try
        {
            foreach (var preset in new[] { "chef", "original" })
            {
                U.Application.UserRoot = Path.Combine(root, "from-a-mac-" + preset);
                Directory.CreateDirectory(U.Application.UserRoot);
                GameSettings.TrySet("preset", preset);
                WindowService.MacFullScreen = true;
                setting = MacFullScreenContract.Settings();
                WindowService.FullScreenApplied = false;
                MacFullScreen.Follow(true);
                Check(SavedType() == 0, $"{preset}, a Mac: its full screen is saved as REROLL's Full Screen");
                WindowService.MacFullScreen = false;
                for (int start = 1; start <= 2; start++)
                {
                    Load();
                    Check(desk.Now == Mode.Fullscreen && setting.IsFullScreenWindow && WindowService.ExclusiveResolution == null, $"{preset}, start {start} on a PC with the Mac's files: Full-Screen Window at the screen's own size ({desk.Now}, {WindowService.ExclusiveResolution?.ToString() ?? "its own"})");
                    if (start == 1) MacFullScreenContract.Status(setting)[2] ^= 1; // another row is changed there, and saved
                    setting.Save();
                }
                // The player picks Full Screen there.
                MacFullScreenContract.Status(setting)[1] = 0;
                setting.Refresh();
                setting.Save();
                Load();
                Check(desk.Now == Mode.ExclusiveFullscreen && setting.IsFullScreen && WindowService.ExclusiveResolution != null, $"{preset}: Full Screen chosen on the PC stays Full Screen ({desk.Now})");
                // Back on the Mac, and a window saved there.
                WindowService.MacFullScreen = true;
                Load();
                Check(setting.IsFullScreen, $"{preset}: the PC's Full Screen is the Mac's");
                MacFullScreenContract.Status(setting)[1] = 1;
                setting.Save();
                WindowService.MacFullScreen = false;
                Load();
                Check(desk.Now == Mode.Windowed && setting.IsWindowScreen, $"{preset}: the Mac's window is a window on the PC");
            }
            // A file that nothing says it of (REROLL's, or an older build's): Full Screen is what it says.
            U.Application.UserRoot = Path.Combine(root, "from-reroll");
            setting = MacFullScreenContract.Settings();
            MacFullScreenContract.Status(setting)[1] = 0;
            setting.Save();
            Check(!File.ReadAllText(Path.Combine(U.Application.UserRoot, "settings.json")).Contains("mac", StringComparison.OrdinalIgnoreCase), "a PC that never had a Mac's files says nothing of one");
            File.Delete(Path.Combine(U.Application.UserRoot, "settings.json"));
            GameSettings.Reread();
            Load();
            Check(desk.Now == Mode.ExclusiveFullscreen && setting.IsFullScreen, $"no word of who saved it: Full Screen stays Full Screen ({desk.Now})");
        }
        finally { (U.Application.UserRoot, WindowService.MacFullScreen) = (root, mac); WindowService.SetExclusiveResolution(null); desk.Now = Mode.Windowed; }
    }

    async Task Keys()
    {
        foreach (var (enter, side, name) in new[] { (Key.Enter, Left, "left Alt, Enter"), (Key.Enter, Right, "right Alt, Enter"), (Key.KpEnter, Left, "left Alt, the keypad's Enter"), (Key.KpEnter, Right, "right Alt, the keypad's Enter") })
        {
            await Reset();
            await AltEnter(enter, side);
            Check(desk.Full && desk.Changes == 1, $"{name}: full screen, once");
            Check(!game.Enter && game.Text == "", $"{name}: the game never sees the Enter");
            Check(!game.Keys.anyKey && !HeldKeys.Has(Key.Alt, side) && !HeldKeys.Has(enter, KeyLocation.Unspecified), $"{name}: nothing stays down or lit");
            await AltEnter(enter, side);
            Check(!desk.Full && desk.Changes == 2, $"{name}: and back");
        }

        async Task Not(string name, params (Key Key, KeyLocation Side)[] first)
        {
            await Reset();
            foreach (var (key, side) in first) Send(key, true, side);
            await Frames();
            Send(Key.Enter, true); await Frames();
            Check(desk.Changes == 0 && game.Enter, $"{name} is an Enter like any other");
        }
        await Not("Enter alone");
        await Not("AltGr+Enter", (Key.Ctrl, Left), (Key.Alt, Right));
        await Not("Control+Alt+Enter", (Key.Ctrl, Right), (Key.Alt, Left));
        await Not("Alt+Shift+Enter", (Key.Alt, Left), (Key.Shift, Left));
        // Were its Control left out of the Enter, as Godot does for a letter typed with AltGr.
        await Reset();
        Send(Key.Ctrl, true, Left); Send(Key.Alt, true, Right); held.Remove(Key.Ctrl); await Frames();
        Send(Key.Enter, true); await Frames();
        Check(desk.Changes == 0 && game.Enter, "AltGr is known by its own press too");
        Send(Key.Enter, false); Send(Key.Ctrl, false, Left); Send(Key.Alt, false, Right); await Frames();

        await Reset();
        Send(Key.Alt, true, Left); Send(Key.Enter, true); await Frames();
        for (int i = 0; i < 20; i++) { Send(Key.Enter, true, echo: true); await Frames(1); }
        Check(desk.Changes == 1 && !game.Enter, "a held Alt+Enter switches once");
        Check(!HeldKeys.Has(Key.Alt, Left) && !game.Keys.GetKey(U.KeyCode.LeftAlt), "its Alt is let go at once");
        Send(Key.Alt, false, Left); await Frames();
        for (int i = 0; i < 20; i++) { Send(Key.Enter, true, echo: true); await Frames(1); }
        Check(desk.Changes == 1 && !game.Enter && game.Text == "", "an Enter still held after Alt does nothing");
        Send(Key.Enter, false); await Frames();
        Send(Key.Enter, true); await Frames();
        Check(desk.Changes == 1 && game.Enter, "the next Enter is OK again");

        await Reset();
        Send(Key.Enter, true); await Frames();
        Send(Key.Alt, true, Left); Send(Key.Enter, true, echo: true); await Frames();
        Check(desk.Changes == 0 && game.Keys.GetKey(U.KeyCode.Return), "Alt pressed under a held Enter doesn't switch");

        await Reset();
        Send(Key.Alt, true, Left); await Frames();
        for (int i = 0; i < 3; i++) { Send(Key.Enter, true); await Frames(); Send(Key.Enter, false); await Frames(); }
        Check(desk.Changes == 3 && !game.Enter, "three presses under one Alt switch three times");
        Send(Key.Alt, false, Left); await Frames();
        Send(Key.Alt, true, Left); await Frames();
        Check(game.Keys.GetKey(U.KeyCode.LeftAlt), "Alt alone is a key again");

        await Reset();
        Send(Key.W, true); Send(Key.Alt, true, Left); Send(Key.Enter, true); await Frames();
        Check(desk.Full && game.Keys.GetKey(U.KeyCode.W) && HeldKeys.Has(Key.W, KeyLocation.Unspecified), "a key the player rolls with stays down");
        Send(Key.W, false);

        await Reset();
        bool allowed = WindowService.AllowFullscreen;
        WindowService.AllowFullscreen = false;
        await AltEnter();
        WindowService.AllowFullscreen = allowed;
        Check(desk.Changes == 0, "a test window never goes full screen");
    }

    /// The Display Settings row, the file and the window say the same.
    async Task Settings()
    {
        await Reset();
        var own = new Rect2I(411, 222, 1500, 900);
        desk.Rect = own;
        var others = (int[])MacFullScreenContract.Status(setting).Clone();
        U.Application.targetFrameRate = -1;
        await AltEnter();
        Check(desk.Now == Mode.Fullscreen && setting.IsFullScreenWindow, "the first time: REROLL's borderless full screen, and its row says so");
        Check(U.Application.targetFrameRate == -1, "a frame rate a mission has freed stays free");
        Check(SavedType() == 2, "it is saved");
        setting.ChangeIndex(5, 1); setting.ChangeIndex(5, 1);
        Check(desk.Now == Mode.Fullscreen, "another row then leaves full screen alone");
        for (int row = 0; row < others.Length; row++) if (row != 1) Check(MacFullScreenContract.Status(setting)[row] == others[row], $"row {row} is unchanged");
        await AltEnter();
        Check(desk.Now == Mode.Windowed && setting.IsWindowScreen && SavedType() == 1, "and back to the window, saved too");
        Check(desk.Rect == own, $"where and as large as the player had it ({desk.Rect})");
        setting.ChangeIndex(5, 1); setting.ChangeIndex(5, 1);
        Check(desk.Rect == own, "and it stays there when another row changes");

        setting.ChangeIndex(1, 1); // the row: borderless
        setting.ChangeIndex(1, 1); // exclusive
        Check(desk.Now == Mode.ExclusiveFullscreen && WindowService.ExclusiveResolution != null, "the row's own Full Screen");
        await AltEnter();
        Check(desk.Now == Mode.Windowed && desk.Rect == own && WindowService.ExclusiveResolution == null, "Alt+Enter leaves it for the same window, unscaled");
        await AltEnter();
        Check(desk.Now == Mode.ExclusiveFullscreen && setting.IsFullScreen, "and goes back to the full screen the player chose");
        setting.ChangeIndex(1, 1);
        Check(desk.Now == Mode.Windowed && desk.Rect == own, "the row leaves full screen for the same window too");

        desk.Mode = Mode.Maximized;
        await AltEnter(); await AltEnter();
        Check(desk.Now == Mode.Maximized && setting.IsWindowScreen, "a maximized window comes back maximized");
        desk.Mode = Mode.Windowed;

        var size = new Vector2I((int)setting.Resolution.x, (int)setting.Resolution.y);
        await Reset(Mode.ExclusiveFullscreen);
        setting.ChangeIndex(0, 1); setting.ChangeIndex(0, -1);
        if (MacFullScreenContract.Status(setting)[0] == others[0])
        {
            await AltEnter();
            Check(desk.Rect == own, "a resolution changed and changed back is no change");
        }
        await Reset(Mode.ExclusiveFullscreen);
        setting.ChangeIndex(0, 1);
        var other = new Vector2I((int)setting.Resolution.x, (int)setting.Resolution.y);
        await AltEnter();
        Check(other != size && desk.Rect.Size == other, $"a resolution chosen in full screen is the window's on the way back ({desk.Rect.Size})");
        setting.ChangeIndex(0, -1);
        desk.Rect = new(5000, 100, 1500, 900); // on a second screen
        desk.Screen = new(5000, 0, 1920, 1040);
        await AltEnter();
        desk.Screen = new(0, 0, 3840, 2100);
        await AltEnter();
        Check(desk.Screen.HasPoint(desk.Rect.GetCenter()), "a window whose screen is gone opens on the one there is");
        await Reset(Mode.Fullscreen); // the full screen Alt+Enter takes from here on
    }

    /// Godot's own controls: setup's pages, the Settings panel, a list and a text field.
    async Task Controls()
    {
        await Reset();
        int pressed = 0, chosen = 0, submitted = 0;
        var button = new Button { Text = "OK" };
        button.Pressed += () => pressed++;
        var list = new OptionButton();
        list.AddItem("one"); list.AddItem("two");
        list.ItemSelected += _ => chosen++;
        var line = new LineEdit { Text = "C:\\Games" };
        line.TextSubmitted += _ => submitted++;
        var box = new VBoxContainer();
        foreach (var control in new Control[] { button, list, line }) box.AddChild(control);
        GetTree().Root.AddChild(box);
        await Frames();

        button.GrabFocus();
        Send(Key.Enter, true); await Frames(); Send(Key.Enter, false); await Frames();
        Check(pressed == 1, "Enter presses a button");
        await AltEnter(); await AltEnter(Key.KpEnter);
        Check(pressed == 1 && desk.Changes == 2, "Alt+Enter doesn't, and switches");

        line.GrabFocus(); line.Edit();
        await Frames();
        await AltEnter();
        Check(line.Text == "C:\\Games" && submitted == 0 && desk.Changes == 3, "in a text field it switches, and types and enters nothing");

        list.GrabFocus();
        list.ShowPopup();
        await Frames();
        var popup = list.GetPopup();
        popup.SetFocusedItem(1);
        Check(popup.Visible, "a list is open");
        await AltEnter();
        Check(popup.Visible && chosen == 0 && desk.Changes == 4, "it switches over an open list and chooses nothing there");
        popup.Hide();
        box.QueueFree();
        await Frames();

        SettingsOverlay.InstallShortcut(GetTree().Root);
        SettingsOverlay.Open("Play");
        await Frames(4);
        game.Clear();
        var before = File.Exists(GameSettingsFile) ? File.ReadAllText(GameSettingsFile) : null;
        Check(GetTree().Paused, "the Settings panel is open");
        var owner = GetTree().Root.GuiGetFocusOwner();
        await AltEnter(); await AltEnter();
        Check(desk.Changes == 6 && SettingsOverlay.IsOpen && GetTree().Paused, "with the Settings panel open it switches, and the panel stays");
        Check(GetTree().Root.GuiGetFocusOwner() == owner && (File.Exists(GameSettingsFile) ? File.ReadAllText(GameSettingsFile) : null) == before, "and no row of it changes");
        SettingsOverlay.Close();
        await Frames();
        Check(!GetTree().Paused && !game.Enter && !game.Keys.anyKey, "the game goes on with no key down");
    }
    static string GameSettingsFile => Path.Combine(U.Application.UserRoot, "settings.json");

    /// The player gave left Alt to a game control.
    async Task Assigned()
    {
        input = (InputController)Activator.CreateInstance(typeof(InputController), nonPublic: true);
        input.KeyboardInitialize();
        typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Any).SetValue(null, input);
        await Reset();
        input.KeyboradInputType = InputController.eKeyboradInputType.Game;
        await AltEnter();
        Check(desk.Changes == 1, "in play, with REROLL's own keys, either Alt switches");
        input.SetKeyboardMap((int)KeyMap.L1, U.KeyCode.LeftAlt);
        await Reset();
        Send(Key.Alt, true, Left); await Frames();
        Check((input.GetKeyboardInput() & 1u << (int)KeyMap.L1) != 0, "left Alt is a game control");
        Send(Key.Enter, true); await Frames();
        Check(desk.Changes == 0 && game.Enter && (input.GetKeyboardInput() & 1u << (int)KeyMap.L1) != 0, "in play it stays one with Enter, which is OK");
        await Reset();
        await AltEnter(side: Right);
        Check(desk.Changes == 1 && !game.Enter, "the right one still switches");
        input.KeyboradInputType = InputController.eKeyboradInputType.Default;
        await Reset();
        await AltEnter();
        Check(desk.Changes == 1 && !game.Enter, "in menus, which don't read the player's keys, so does the left one");
        input.DefaultKeyboardMap();
    }

    /// Ctrl+, opens Settings, but not where Ctrl and comma are both game controls, as in play with comma assigned.
    async Task Comma()
    {
        bool rolls = false;
        // Controls() has installed the shortcut.
        async Task<bool> Opens(KeyLocation side = Left)
        {
            await Reset();
            Send(Key.Ctrl, true, side); await Frames();
            Send(Key.Comma, true); await Frames();
            bool open = SettingsOverlay.IsOpen;
            rolls = (input.GetKeyboardInput() & 1u << (int)KeyMap.StickRightDown) != 0;
            Send(Key.Comma, false); Send(Key.Ctrl, false, side); await Frames();
            if (open) SettingsOverlay.Close();
            await Frames();
            return open;
        }
        input.DefaultKeyboardMap();
        input.KeyboradInputType = InputController.eKeyboradInputType.Game;
        Check(input.GetKeyboardMap(KeyMap.R3) == U.KeyCode.LeftControl, "REROLL's right stick click is left Ctrl");
        Check(await Opens(), "in play, with REROLL's own keys, Ctrl+, opens Settings");
        input.SetKeyboardMap((int)KeyMap.StickRightDown, U.KeyCode.Comma);
        Check(!await Opens(), "in play, with comma a control too, it doesn't");
        Check(rolls, "and both keys are the game's");
        Check(await Opens(Right), "with the right Ctrl, which is no control, it does");
        SettingsOverlay.Open("Play"); await Frames();
        Send(Key.Ctrl, true, Left); Send(Key.Comma, true); await Frames();
        Check(!SettingsOverlay.IsOpen, "it closes the open panel all the same");
        Send(Key.Comma, false); Send(Key.Ctrl, false, Left); SettingsOverlay.Close(); await Frames();
        // AltGr with a comma that is a control: the comma says Ctrl, which is Windows' own (NativeInputBackend.IsAltGrsControl).
        bool chefs = !GameSettings.Original;
        async Task<bool> AltGrOpens(bool together)
        {
            await Reset();
            Send(Key.Ctrl, true, Left); Send(Key.Alt, true, Right);
            if (!together) await Frames();
            Send(Key.Comma, true); await Frames();
            bool open = SettingsOverlay.IsOpen;
            rolls = (input.GetKeyboardInput() & 1u << (int)KeyMap.StickRightDown) != 0;
            Send(Key.Comma, false); Send(Key.Ctrl, false, Left); Send(Key.Alt, false, Right); await Frames();
            if (open) SettingsOverlay.Close();
            await Frames();
            return open;
        }
        foreach (string preset in new[] { "chef", "original" })
        {
            GameSettings.Set("preset", preset);
            foreach (bool assigned in new[] { true, false })
                foreach (bool together in new[] { false, true })
                {
                    input.DefaultKeyboardMap();
                    input.SetKeyboardMap((int)KeyMap.StickRightDown, U.KeyCode.Comma);
                    if (assigned) input.SetKeyboardMap((int)KeyMap.StickLeftUp, U.KeyCode.RightAlt);
                    Check(!await AltGrOpens(together) && rolls, $"{preset}, comma {(assigned ? "and AltGr are controls" : "is a control and AltGr none")}, pressed {(together ? "in one frame" : "one after the other")}: they are the game's");
                }
        }
        GameSettings.Set("preset", chefs ? "chef" : "original");
        // A French keyboard, where the comma is kept as "M", and M as "Comma" (KeyChoices.Kept).
        var layout = typeof(InputController).GetField("keyboardLayout", Any);
        var before = layout.GetValue(input);
        layout.SetValue(input, InputController.eKeyboardLayout.AZERTY);
        input.DefaultKeyboardMap();
        input.SetKeyboardMap((int)KeyMap.StickRightDown, U.KeyCode.M);
        Check(await Opens() && !rolls, "French, with M a control: the comma is none, and it opens Settings");
        input.DefaultKeyboardMap();
        input.SetKeyboardMap((int)KeyMap.StickRightDown, U.KeyCode.Comma);
        Check(!await Opens() && rolls, "French, with the comma a control: it doesn't, and both keys are the game's");
        layout.SetValue(input, before);
        input.KeyboradInputType = InputController.eKeyboradInputType.Default;
        Check(await Opens(), "in menus and on the pause screen, which don't read the player's keys, it opens Settings");
        input.DefaultKeyboardMap();
        await Reset();
    }

    /// REROLL's keyboard setup, waiting for the key for a control.
    async Task KeySetup()
    {
        var holder = new U.GameObject("keyboard setup");
        holder.SetActive(false);
        var page = holder.AddComponent<SubSceneKeyboardConfig>();
        foreach (var (name, value) in new (string, object)[] { ("window", Array.Empty<U.GameObject>()), ("pross", 1) }) typeof(SubSceneKeyboardConfig).GetField(name, Any).SetValue(page, value);
        try { holder.SetActive(true); } catch (Exception) { } // its texts and cursor are not here
        Check(OptionsPage.WaitsForKey(), "the keyboard setup waits for a key");
        await Reset();
        await AltEnter();
        Check(desk.Changes == 1 && !game.Alt && !game.Enter && !game.Any, "Alt+Enter switches and gives the control no key");
        foreach (var side in new[] { Left, Right })
        {
            await Reset();
            Send(Key.Alt, true, side); await Frames();
            Send(Key.Alt, true, side, echo: true); await Frames();
            Check(!game.Alt, $"{side} Alt waits while it may become Alt+Enter");
            Send(Key.Alt, false, side); await Frames();
            Check(game.Alt && game.Any && !game.Keys.anyKey, $"{side} Alt alone can still be chosen");
        }
        U.Object.DestroyImmediate(holder);
        Check(!OptionsPage.WaitsForKey(), "the keyboard setup is closed");
    }

    /// The window loses focus while it changes.
    async Task Focus()
    {
        void Tell(int what) => GetTree().Root.PropagateNotification(what);
        void Lost() { Tell((int)NotificationApplicationFocusOut); Tell((int)NotificationWMWindowFocusOut); GetTree().Root.EmitSignal(Window.SignalName.FocusExited); held.Clear(); }
        async Task Seconds(double time) => await ToSignal(GetTree().CreateTimer(time, processAlways: true), SceneTreeTimer.SignalName.Timeout);

        await Reset();
        desk.Changed = () => { Lost(); Tell((int)NotificationApplicationFocusIn); };
        Send(Key.Alt, true, Left); await Frames(); Send(Key.Enter, true); await Frames();
        Check(desk.Full && !GetTree().Paused, "focus lost and back: the game goes on");
        Send(Key.Enter, true, echo: true); await Frames();
        Check(!game.Enter && desk.Changes == 1, "the Enter still held then does nothing");
        Send(Key.Enter, false); await Frames();

        await Reset();
        desk.Changed = Lost;
        await AltEnter();
        await Seconds(1.2);
        Check(desk.Full && !GetTree().Paused, "focus lost, and nothing says it is back: the game goes on all the same");

        desk.Changed = null;
        await Reset();
        desk.Changed = () => { Lost(); desk.Front = false; };
        await AltEnter();
        await Seconds(1.2);
        Check(GetTree().Paused, "a player who really went to another app finds the game stopped");
        desk.Front = true;
        Tell((int)NotificationApplicationFocusIn);
        await Frames();
        Check(!GetTree().Paused, "and going on after");
        desk.Changed = null;
        await Reset();
        // The Enter and Alt came up in the other window: the next ones are new.
        Send(Key.Alt, true, Right); Send(Key.Enter, true); await Frames(); Lost();
        Tell((int)NotificationApplicationFocusIn); await Frames();
        game.Clear();
        Send(Key.Enter, true); await Frames();
        Check(desk.Changes == 1 && game.Enter, "an Enter that came up elsewhere doesn't take the next one with it");
        Send(Key.Enter, false); await Frames();
    }

    /// Screens of other shapes, as the game measures them.
    public class Shape : System.Reflection.DispatchProxy
    {
        public static int Width, Height;
        protected override object Invoke(MethodInfo method, object[] args) =>
            method.Name == "get_ScreenWidth" ? Width : method.Name == "get_ScreenHeight" ? Height
            : method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
    }

    /// REROLL fits the Home Planet's camera to a 4:3 or 16:10 full screen, as the planet opens and after each
    /// change on its Display Settings page.
    async Task Planet()
    {
        var root = new U.GameObject("GO_starsMover"); root.SetActive(false);
        var mover = root.AddComponent<StartsMover>();
        var eye = new U.GameObject("eye"); eye.SetActive(false);
        mover._cameraMain = eye.AddComponent<U.Camera>();
        // The title draws its own Earth, which gives way to the planets' at the same place and size.
        var opening = new U.GameObject("title"); opening.SetActive(false);
        var title = opening.AddComponent<Title3Manager>();
        var own = new U.GameObject("title's eye"); own.SetActive(false);
        var titleView = own.AddComponent<U.Camera>();
        typeof(Title3Manager).GetField("_camera", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(title, titleView);
        var host = U.RenderHost.Current;
        U.RenderHost.Current = DispatchProxy.Create<U.IRenderHost, Shape>();
        try
        {
            foreach (var (name, width, height, view) in new[] { ("4:3", 1600, 1200, 40f), ("16:10", 1920, 1200, 36f), ("16:9", 1920, 1080, 30f) })
            {
                (Shape.Width, Shape.Height) = (1280, 720);
                await Reset();
                mover._cameraMain.fieldOfView = titleView.fieldOfView = 30f;
                // Its size reaches the game a little after the switch.
                desk.Changed = () => GetTree().CreateTimer(0.1, processAlways: true).Timeout += () => (Shape.Width, Shape.Height) = (width, height);
                await AltEnter();
                await ToSignal(GetTree().CreateTimer(0.5, processAlways: true), SceneTreeTimer.SignalName.Timeout);
                desk.Changed = null;
                Check(desk.Full && mover._cameraMain.fieldOfView == view, $"the planet's camera fits a {name} full screen ({mover._cameraMain.fieldOfView})");
                Check(titleView.fieldOfView == view, $"and the title's ({titleView.fieldOfView})");
                // And back. REROLL left it at the full screen's angle until the planets were loaded again.
                foreach (var original in new[] { true, false })
                {
                    GameSettings.Set("preset", original ? "original" : "chef");
                    mover._cameraMain.fieldOfView = titleView.fieldOfView = view;
                    if (!desk.Full) await AltEnter();
                    desk.Changed = () => GetTree().CreateTimer(0.1, processAlways: true).Timeout += () => (Shape.Width, Shape.Height) = (1280, 720);
                    await AltEnter();
                    await ToSignal(GetTree().CreateTimer(0.5, processAlways: true), SceneTreeTimer.SignalName.Timeout);
                    desk.Changed = null;
                    float back = original ? view : 30;
                    Check(!desk.Full && mover._cameraMain.fieldOfView == back, $"back in a window from {name}, {(original ? "Original REROLL" : "Chef's choice")}: {mover._cameraMain.fieldOfView} of {back} degrees");
                    Check(titleView.fieldOfView == back, $"and the title's Earth is as large as the planets' ({titleView.fieldOfView} of {back} degrees)");
                }
            }
            // The full-screen game goes to a display of another shape: Win+Shift+Arrow, or a laptop's lid closed.
            foreach (var original in new[] { true, false })
                foreach (var full in new[] { true, false })
                {
                    GameSettings.Set("preset", original ? "original" : "chef");
                    (Shape.Width, Shape.Height) = (1920, 1200);
                    await Reset(full ? Mode.Fullscreen : Mode.Windowed);
                    mover._cameraMain.fieldOfView = titleView.fieldOfView = 36;
                    (Shape.Width, Shape.Height) = (1920, 1080);
                    GetTree().Root.EmitSignal(Window.SignalName.SizeChanged);
                    await ToSignal(GetTree().CreateTimer(0.5, processAlways: true), SceneTreeTimer.SignalName.Timeout);
                    float fits = full && !original ? 30 : 36; // REROLL only ever widens the view
                    Check(mover._cameraMain.fieldOfView == fits, $"{(original ? "Original REROLL" : "Chef's choice")}: a {(full ? "full screen moved to a 16:9 display" : "window that changes size")} {(fits == 30 ? "fits the planet's camera again" : "leaves the planet's camera")} ({mover._cameraMain.fieldOfView} of {fits} degrees)");
                }
            // To a 16:10 display and back.
            foreach (var original in new[] { true, false })
            {
                GameSettings.Set("preset", original ? "original" : "chef");
                (Shape.Width, Shape.Height) = (1920, 1080);
                await Reset(Mode.Fullscreen);
                mover._cameraMain.fieldOfView = titleView.fieldOfView = 30;
                foreach (int height in new[] { 1200, 1080 })
                {
                    (Shape.Width, Shape.Height) = (1920, height);
                    GetTree().Root.EmitSignal(Window.SignalName.SizeChanged);
                    await ToSignal(GetTree().CreateTimer(0.5, processAlways: true), SceneTreeTimer.SignalName.Timeout);
                    float fits = height == 1200 && !original ? 36 : 30;
                    Check(mover._cameraMain.fieldOfView == fits, $"{(original ? "Original REROLL" : "Chef's choice")}: a full screen moved {(height == 1200 ? "to a 16:10 display" : "back to a 16:9 one")} has the planets' camera at {mover._cameraMain.fieldOfView} of {fits} degrees");
                }
            }
            await MacPlanet(mover._cameraMain);
        }
        finally { U.RenderHost.Current = host; U.Object.DestroyImmediate(root); U.Object.DestroyImmediate(eye); U.Object.DestroyImmediate(opening); U.Object.DestroyImmediate(own); }
        await Reset();
    }

    /// Control-Command-F and View > Enter Full Screen on a Mac, told as MacFullScreen's timer is, four times a second.
    /// The window says full screen at once and has its new size later.
    async Task MacPlanet(U.Camera planets)
    {
        var pc = setting;
        (WindowService.MacFullScreen, WindowService.FullScreenApplied) = (true, false);
        setting = MacFullScreenContract.Settings();
        var follow = new Timer { WaitTime = 0.25, Autostart = true, ProcessMode = ProcessModeEnum.Always };
        follow.Timeout += () => MacFullScreen.Follow(WindowService.FullScreen);
        AddChild(follow);
        try
        {
            foreach (var (original, settings) in new[] { (true, false), (false, false), (false, true) })
                foreach (var (name, width, height, view) in new[] { ("4:3", 1600, 1200, 40f), ("16:10", 1920, 1200, 36f), ("16:9", 1920, 1080, 30f) })
                {
                    GameSettings.Set("preset", original ? "original" : "chef");
                    (Shape.Width, Shape.Height) = (1280, 720);
                    await Reset();
                    planets.fieldOfView = 30;
                    desk.Changed = () => GetTree().CreateTimer(0.6, processAlways: true).Timeout += () => (Shape.Width, Shape.Height) = (width, height);
                    // The Window Type row: WindowService switches the window, and the row already says so.
                    if (settings) { MacFullScreenContract.Status(setting)[1] = 0; WindowService.SetFullscreen(U.FullScreenMode.ExclusiveFullScreen); }
                    else MacFullScreen.Toggle();
                    desk.Changed = null;
                    await ToSignal(GetTree().CreateTimer(1.2, processAlways: true), SceneTreeTimer.SignalName.Timeout);
                    Check(desk.Full && setting.IsFullScreen && planets.fieldOfView == view, $"Mac, {(original ? "Original REROLL" : "Chef's choice")}{(settings ? ", from Display Settings" : "")}: the planet's camera fits a {name} full screen that comes late ({planets.fieldOfView} of {view} degrees)");
                }
        }
        finally
        {
            follow.Free();
            desk.Changed = null;
            await Reset();
            (WindowService.MacFullScreen, WindowService.FullScreenApplied) = (false, false);
            setting = pc;
            MacFullScreenContract.Settings();
        }
    }

    /// A film or a load: the whole press arrives in one frame, after a long one.
    async Task Busy()
    {
        await Reset();
        Send(Key.Alt, true, Left); Send(Key.Enter, true); Send(Key.Enter, false); Send(Key.Alt, false, Left);
        System.Threading.Thread.Sleep(300);
        Check(desk.Changes == 0, "a load that holds the frame isn't interrupted");
        await Frames();
        Check(desk.Full && desk.Changes == 1 && !game.Enter && !game.Keys.anyKey, "it switches after it, once");
        Check(setting.IsFullScreenWindow && SavedType() == 2, "and is saved");
    }
}
#endif
