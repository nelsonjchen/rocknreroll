using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using KatamariReroll.Setup;
using Mode = Godot.DisplayServer.WindowMode;

namespace KatamariReroll.Tests;

/// The player's window: when it stops the game, its shape, and its place on the screen. Headless, with a
/// stand-in for the window and the game itself (Host/UnityHost) behind it. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/window_contract.tscn
/// - A game that starts behind another app waits for the player, and always goes on when they come.
/// - A minimized window stops the game, also on a Mac, where the app stays the one in front.
/// - The display may go to sleep while the game is stopped behind another app or in the Dock, and only then.
/// - The display may also sleep once an import that went on in the back has ended.
/// - A controller used in the app in front doesn't work the Settings panel behind it.
/// - A window tiled to half the screen keeps 4:3 inside that half.
/// - A resolution as tall as the desktop leaves the title bar on the screen.
public partial class WindowContract : Node
{
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    sealed class Desk : WindowService.GameWindow
    {
        public Mode Now = Mode.Windowed;
        public Rect2I Rect = new(100, 100, 1280, 720), Screen = new(0, 0, 3840, 2100);
        public bool Front = true, Docked;
        public (Vector2I, Vector2I) Edges;
        public override bool Present => true;
        public override bool Focused => Front;
        public override bool Minimized => Docked;
        public override Rect2I Usable => Screen;
        public override (Vector2I TopLeft, Vector2I Total) Borders => Edges;
        public override bool OnScreen(Rect2I frame) => Screen.HasPoint(frame.GetCenter());
        public override void ShowBorder() { }
        public string Awake = "";
        public override void KeepAwake(bool on) => Awake += on ? "on " : "off ";
        public override Rect2I Frame { get => Rect; set => Rect = value; }
        public override Mode Mode { get => Now; set => Now = value; }
    }
    readonly Desk desk = new();

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Seconds(double time) => await ToSignal(GetTree().CreateTimer(time, processAlways: true), SceneTreeTimer.SignalName.Timeout);

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","sound":true}""");
            Shape();
            if (OperatingSystem.IsMacOS()) Dock();
            WindowService.Desktop = desk;
            TitleBar();
            await Stops();
            if (failures == 0) GD.Print($"window-contract: PASS {checks}");
            else { GD.PrintErr($"window-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("window-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// As Godot sends them to every node.
    void Tell(long what) => GetTree().Root.PropagateNotification((int)what);
    void App(bool front) => Tell(front ? NotificationApplicationFocusIn : NotificationApplicationFocusOut);
    void Focus(bool front) { desk.Front = front; Tell(front ? NotificationWMWindowFocusIn : NotificationWMWindowFocusOut); }

    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern nint objc_getClass(string name);
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC)] static extern nint class_getInstanceMethod(nint type, nint selector);
    [DllImport(ObjC)] static extern nint method_getTypeEncoding(nint method);
    [DllImport(ObjC)] static extern nint objc_allocateClassPair(nint parent, string name, nint extra);
    [DllImport(ObjC)] static extern void objc_registerClassPair(nint type);
    [DllImport(ObjC)] static extern byte class_addMethod(nint type, nint selector, nint code, string encoding);
    [DllImport(ObjC)] static extern nint class_createInstance(nint type, nint extra);
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })] static byte Yes(nint self, nint selector) => 1;
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })] static byte No(nint self, nint selector) => 0;

    /// The question a Mac's own window is asked, sent for real through AppKit's runtime. It opens no window: two
    /// objects of our own answer it, and NSWindow's method must have the shape they have.
    unsafe void Dock()
    {
        nint selector = sel_registerName("isMiniaturized"), method = class_getInstanceMethod(objc_getClass("NSWindow"), selector);
        var encoding = method == 0 ? "none" : Marshal.PtrToStringUTF8(method_getTypeEncoding(method));
        Check(encoding is "B16@0:8" or "c16@0:8", $"NSWindow has isMiniaturized: no arguments, one byte back ({encoding})");
        bool Answer(string name, nint code)
        {
            nint type = objc_allocateClassPair(objc_getClass("NSObject"), name, 0);
            class_addMethod(type, selector, code, encoding);
            objc_registerClassPair(type);
            return WindowService.Miniaturized(class_createInstance(type, 0));
        }
        delegate* unmanaged[Cdecl]<nint, nint, byte> yes = &Yes, no = &No;
        Check(Answer("ContractDocked", (nint)yes) && !Answer("ContractOpen", (nint)no), "the call brings back yes and no");
        Check(!WindowService.Miniaturized(0), "and no for a window that is gone");
    }

    /// A Mac: the click that brings the game back from behind another app is no click in the game (it skipped a film).
    async Task FirstClick()
    {
        if (OperatingSystem.IsMacOS()) Check(TakesFirstClick(), "Godot's view is given the click that brings its window to the front");
        bool Press(bool down)
        {
            using (var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down }) Input.ParseInputEvent(click);
            Input.FlushBufferedEvents();
            return UnityEngine.Input.GetMouseButtonDown(0);
        }
        var (mac, down) = (NativeInputBackend.Mac, BackgroundPause.MouseDown);
        try
        {
            NativeInputBackend.Mac = true;
            await Frames(2);
            App(false); App(true);
            Check(!Press(true), "the click that brings the game to the front does nothing in it");
            await Frames(2);
            Check(!UnityEngine.Input.GetMouseButton(0), "nor while it is held");
            Press(false); await Frames(2);
            Check(Press(true), "the next click counts");
            Press(false); await Frames(2);
            // The button is down as the app is told, and the click comes a little later.
            BackgroundPause.MouseDown = () => true;
            App(false); App(true);
            await Frames(3);
            Check(!Press(true), "also when it arrives some frames later");
            Press(false); await Frames(2);
            Check(Press(true), "and the next one counts");
            Press(false); await Frames(2);
            App(false); App(true);
            await Seconds(.7);
            Check(Press(true), "back by its title bar: a later click counts");
            Press(false); await Frames(2);
            BackgroundPause.MouseDown = () => false;
            App(false); App(true);
            await Frames(3);
            Check(Press(true), "back by Command-Tab: the first click counts");
            Press(false); await Frames(2);
            NativeInputBackend.Mac = false;
            App(false); App(true);
            Check(Press(true), "PC: as before");
            Press(false); await Frames(2);
        }
        finally { (NativeInputBackend.Mac, BackgroundPause.MouseDown) = (mac, down); }
    }

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern byte AsksFirstClick(nint view, nint selector, nint click);
    static bool TakesFirstClick()
    {
        nint type = objc_getClass("GodotContentView"), selector = sel_registerName("acceptsFirstMouse:");
        if (type == 0 || class_getInstanceMethod(type, selector) == 0) return false;
        return AsksFirstClick(class_createInstance(type, 0), selector, 0) != 0;
    }

    async Task Stops()
    {
        var tree = GetTree();
        // The player went to another app while the launcher or setup was up.
        desk.Front = false;
        AddChild(new UnityHost());
        await Frames(3);
        Check(tree.Paused, "a game that starts behind another app is stopped");
        App(true); // the app is told first, the window has its focus a moment later
        Focus(true);
        await Frames(2);
        Check(!tree.Paused, "and goes on when the player comes");

        BackgroundPause.Started(tree);
        await Frames(2);
        Check(!tree.Paused, "a game that starts in front never stops");
        desk.Front = false;
        BackgroundPause.Started(tree);
        await Frames(2);
        Focus(true);
        Check(!tree.Paused, "focus that comes a little late is enough, with no word of the app");
        desk.Front = false;
        BackgroundPause.Started(tree);
        await Frames(2);
        desk.Front = true;
        await Seconds(1.3);
        Check(!tree.Paused, "and so is focus that nothing told of");
        UnityEngine.Application.runInBackground = true;
        desk.Front = false;
        BackgroundPause.Started(tree);
        await Frames(2);
        Check(!tree.Paused, "a test run starts behind other apps");
        UnityEngine.Application.runInBackground = false;
        Focus(true);

        // A Mac: the window goes to the Dock, and the app stays in front.
        desk.Docked = true;
        Focus(false);
        Check(tree.Paused, "a minimized window stops the game");
        App(false);
        App(true);
        Check(tree.Paused, "coming back to the app with its window still in the Dock doesn't start it");
        SettingsOverlay.Open();
        SettingsOverlay.Close();
        Check(tree.Paused, "nor does Settings, opened from the menu bar and closed");
        desk.Docked = false;
        Focus(true);
        Check(!tree.Paused, "the window out of the Dock does");
        // macOS may give the window its focus back just before it counts as out of the Dock.
        desk.Docked = true;
        Focus(false);
        Focus(true);
        desk.Docked = false;
        await Seconds(1.3);
        Check(!tree.Paused, "also when it gets its focus first");

        Focus(false);
        Check(!tree.Paused, "a window that only loses focus, to the About panel, goes on");
        Focus(true);
        App(false);
        Check(tree.Paused, "another app in front stops it, as before");
        App(true);
        Check(!tree.Paused, "and it goes on after");
        await FirstClick();
        await Display();
        await Pad();
    }

    /// Godot keeps the display on from the start, so only a change is told.
    async Task Display()
    {
        var tree = GetTree();
        string Told() { var told = desk.Awake.Trim(); desk.Awake = ""; return told; }
        Told();
        App(false);
        App(false);
        Check(Told() == "off", "behind another app the display may go to sleep, told once");
        SettingsOverlay.Open();
        SettingsOverlay.Close();
        Check(tree.Paused && Told() == "", "also once Settings, opened there, has closed");
        App(true);
        App(true);
        Check(Told() == "on", "and it stays on again when the player is back, told once");
        desk.Docked = true;
        Focus(false);
        Check(Told() == "off", "a window in the Dock lets it sleep too");
        desk.Docked = false;
        Focus(true);
        Check(Told() == "on", "and out of the Dock keeps it on");
        SettingsOverlay.Open();
        await Frames(2);
        SettingsOverlay.Close();
        Focus(false);
        Focus(true);
        Check(Told() == "", "Settings in front, and the About panel, leave it on: nobody touches the keys with a pad in hand");
        // "Run setup again", with the panel closed or open, goes on in the back.
        SettingsOverlay.Open();
        var setup = typeof(SettingsOverlay).GetField("screen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        void Import(bool on) => typeof(SetupScreen).GetField("buildRunning", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(setup, on);
        Import(true);
        App(false);
        Check(tree.Paused && Told() == "", "an import that goes on in the back keeps it on");
        App(true);
        Import(false);
        SettingsOverlay.Close();
        Check(!tree.Paused && Told() == "", "and it is on when the player is back");
        UnityEngine.Application.runInBackground = true;
        App(false);
        BackgroundPause.Started(tree);
        await Frames(2);
        App(true);
        UnityEngine.Application.runInBackground = false;
        Check(Told() == "", "a game that goes on behind other apps keeps it on");
        desk.Front = false;
        BackgroundPause.Started(tree);
        await Frames(2);
        Check(Told() == "off", "a game that starts behind another app lets it sleep");
        Focus(true);
        Check(Told() == "on", "until the player comes");

        // The build itself ends, while the player is away or not. Without a REROLL folder its steps are simulated;
        // with a folder that isn't one it fails.
        await Seconds(1.3); // the window is asked again for a while after its focus came
        foreach (bool fails in new[] { false, true })
            foreach (bool closed in new[] { false, true })
            {
                string which = $"a build that {(fails ? "fails" : "succeeds")}, Settings {(closed ? "closed" : "open")}";
                await Build(fails, closed, away: true);
                Check(tree.Paused && Told() == "off", $"{which}: the display may sleep once it has ended behind another app");
                App(true);
                Check(tree.Paused == !closed && Told() == "on", "    and stays on when the player is back");
                SettingsOverlay.Close();
                await Build(fails, closed, away: false);
                Check(tree.Paused == !closed && Told() == "", "    nothing is told when it ends in front");
                SettingsOverlay.Close();
            }

        async Task Build(bool fails, bool closed, bool away)
        {
            SettingsOverlay.Open();
            await Frames(2);
            var screen = typeof(SettingsOverlay).GetField("screen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            void Set(string name, object to) => typeof(SetupScreen).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(screen, to);
            Set("rerollDir", fails ? Path.Combine(OS.GetUserDataDir(), "no-reroll") : null);
            Set("buildError", null);
            Set("usBuildError", null);
            typeof(SetupScreen).GetMethod("StartBuild", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(screen, null);
            if (!SettingsOverlay.Building) throw new Exception("no build runs");
            if (closed) SettingsOverlay.Close();
            if (away) App(false);
            if (Told() != "") throw new Exception("the running build let the display sleep");
            for (int wait = 0; SettingsOverlay.Building; wait++) { if (wait > 120) throw new Exception("the build does not end"); await Seconds(0.25); }
            await Frames(3);
        }
    }

    /// The Settings panel, and a controller that is played in the app in front of it.
    async Task Pad()
    {
        void Send(JoyButton button)
        {
            foreach (bool down in new[] { true, false }) { Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = button, Pressed = down }); Input.FlushBufferedEvents(); }
        }
        SettingsOverlay.Open(); // a build that failed behind the closed panel is shown first
        SettingsOverlay.Close();
        SettingsOverlay.Open();
        await Frames(4);
        CheckButton Switch() => ((Node)typeof(SettingsOverlay).GetField("layer", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null)).FindChildren("*", nameof(CheckButton), true, false).OfType<CheckButton>().First(b => !b.Disabled && b.IsVisibleInTree());
        string file = Path.Combine(OS.GetUserDataDir(), "reroll", "settings.json");
        foreach (bool front in new[] { true, false })
        {
            string where = front ? "in front" : "behind another app";
            Switch().GrabFocus();
            await Frames(2);
            App(front);
            GetTree().Notification((int)(front ? NotificationApplicationFocusIn : NotificationApplicationFocusOut));
            string saved = File.ReadAllText(file);
            bool on = Switch().ButtonPressed;
            Send(JoyButton.A);
            await Frames(2);
            Check((Switch().ButtonPressed != on) == front && (File.ReadAllText(file) != saved) == front, $"{where}: A {(front ? "flips" : "doesn't flip")} the switch in Settings");
            var focus = GetTree().Root.GuiGetFocusOwner();
            Send(JoyButton.DpadDown);
            await Frames(2);
            Check((GetTree().Root.GuiGetFocusOwner() != focus) == front, $"{where}: the d-pad {(front ? "moves" : "doesn't move")} in it");
            var page = Switch();
            Send(JoyButton.RightShoulder);
            await Frames(3);
            Check((!GodotObject.IsInstanceValid(page) || !page.IsVisibleInTree()) == front, $"{where}: R1 {(front ? "changes" : "doesn't change")} the tab");
            Send(JoyButton.LeftShoulder);
            await Frames(3);
        }
        Send(JoyButton.B);
        await Frames(2);
        Check(SettingsOverlay.IsOpen, "behind another app: B doesn't close it");
        App(true);
        GetTree().Notification((int)NotificationApplicationFocusIn);
        Send(JoyButton.B);
        await Frames(2);
        Check(!SettingsOverlay.IsOpen && !GetTree().Paused, "in front: B closes it");

        // The game also takes a window in the Dock as away, and one that has its focus as back (BackgroundPause).
        SettingsOverlay.Open();
        await Frames(4);
        async Task Flips(bool right, string when)
        {
            Switch().GrabFocus();
            await Frames(2);
            bool on = Switch().ButtonPressed;
            Send(JoyButton.A);
            await Frames(2);
            Check((Switch().ButtonPressed != on) == right, $"{when}: A {(right ? "flips" : "doesn't flip")} the switch in Settings");
        }
        App(false);
        Focus(true);
        await Flips(true, "back, with only the window told");
        App(false);
        BackgroundPause.Recheck(GetTree());
        await Flips(true, "back without a word, as after a change of the window on Windows");
        desk.Docked = true;
        Focus(false);
        await Flips(false, "in the Dock, its app in front");
        App(false);
        App(true);
        await Flips(false, "back in the app, its window still in the Dock");
        desk.Docked = false;
        Focus(true);
        await Flips(true, "out of the Dock");
        SettingsOverlay.Close();
    }

    void Shape()
    {
        foreach (var (name, screen, tile) in new[]
        {
            ("the right half of a 1080p PC", new Rect2I(0, 0, 1920, 1040), new Rect2I(960, 31, 960, 1009)),
            ("the left half of a 1080p PC", new Rect2I(0, 0, 1920, 1040), new Rect2I(0, 31, 960, 1009)),
            ("the right half of a MacBook", new Rect2I(0, 74, 3024, 1890), new Rect2I(1512, 130, 1512, 1834)),
            ("the left half of a second screen", new Rect2I(-2560, 200, 2560, 1392), new Rect2I(-2560, 231, 1280, 1361)),
            ("a third of a 1440p PC", new Rect2I(0, 0, 2560, 1392), new Rect2I(1706, 31, 854, 1361)),
        })
        {
            var held = new Rect2I(tile.Position, WideScreen.Held(tile.Size));
            float aspect = (float)held.Size.X / held.Size.Y;
            Check(tile.Encloses(held) && screen.Encloses(held) && Mathf.Abs(aspect - 4 / 3f) < .004f, $"{name}: {tile.Size} becomes {held.Size}, inside it");
            Check(WideScreen.Held(held.Size) == held.Size, "and stays so");
        }
        foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(960, 720), new Vector2I(960, 509), new Vector2I(2560, 720), new Vector2I(3440, 1440) })
            Check(WideScreen.Held(size) == size, $"{size} is the player's own");
        Check(WideScreen.Held(new(3000, 500)) == new Vector2I(1778, 500), "wider than 32:9: made narrower, as before");
    }

    void TitleBar()
    {
        bool mac = WindowService.MacFullScreen;
        WindowService.MacFullScreen = false;
        desk.Edges = (new(8, 31), new(16, 39)); // Windows 11 at 100%
        foreach (var (name, screen, size) in new[]
        {
            ("1920x1080 on a 1080p PC", new Rect2I(0, 0, 1920, 1040), new Vector2I(1920, 1080)),
            ("1280x720 on a 1366x768 laptop", new Rect2I(0, 0, 1366, 728), new Vector2I(1280, 720)),
            ("2560x1440 on a second screen", new Rect2I(1920, -200, 2560, 1392), new Vector2I(2560, 1440)),
            ("1920x1080 under a taskbar at the top", new Rect2I(0, 48, 1920, 1032), new Vector2I(1920, 1080)),
        })
        {
            (desk.Screen, WindowService.windowedSize) = (screen, default);
            WindowService.SetResolution(size.X, size.Y, UnityEngine.FullScreenMode.Windowed);
            var whole = new Rect2I(desk.Rect.Position - desk.Edges.Item1, desk.Rect.Size + desk.Edges.Item2);
            Check(screen.Encloses(whole), $"{name}: the title bar is on the screen ({desk.Rect})");
            Check(Mathf.Abs((float)desk.Rect.Size.X / desk.Rect.Size.Y - 16 / 9f) < .005f, "and the picture is 16:9");
        }
        (desk.Screen, WindowService.windowedSize) = (new(0, 0, 3840, 2100), default);
        WindowService.SetResolution(1280, 720, UnityEngine.FullScreenMode.Windowed);
        Check(desk.Rect.Size == new Vector2I(1280, 720), "a size with room around it is exact");
        // A Mac's window is placed as before.
        WindowService.MacFullScreen = true;
        desk.Edges = default;
        (desk.Screen, WindowService.windowedSize) = (new(0, 74, 3024, 1890), default);
        WindowService.SetResolution(1280, 720, UnityEngine.FullScreenMode.Windowed);
        Check(desk.Rect.GetCenter() == desk.Screen.GetCenter(), "Mac: in the middle of the screen, as before");
        WindowService.MacFullScreen = mac;
        desk.Screen = new(0, 0, 3840, 2100);
        WindowService.windowedSize = default;
    }
}
