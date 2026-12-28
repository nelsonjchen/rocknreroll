#if !RECOVERED_ALC // drives REROLL's own QualitySetting, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using DefineEnum;
using Godot;
using KatamariReroll.Platform;
using Mode = UnityEngine.FullScreenMode;

namespace KatamariReroll.Tests;

/// Window and full screen as a Mac player meets them, and unchanged on Windows and Linux. Headless:
/// it checks the decisions, never a real window.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/mac_full_screen_contract.tscn
public partial class MacFullScreenContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override void _Ready()
    {
        bool mac = WindowService.MacFullScreen;
        var oldRoot = UnityEngine.Application.UserRoot;
        var scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-mac-full-screen-" + Guid.NewGuid().ToString("N"));
        UnityEngine.Application.UserRoot = scratch;
        int code = 0;
        try
        {
            Modes();
            Row();
            Follow();
            Resolution();
            KeptWindow();
            Shortcut();
            GD.Print($"mac-full-screen-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("mac-full-screen-contract: FAIL " + e); code = 1; }
        finally
        {
            WindowService.FullScreenApplied = false;
            WindowService.windowedSize = default;
            WindowService.MacFullScreen = mac;
            UnityEngine.Application.UserRoot = oldRoot;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
        GetTree().Quit(code);
    }

    void Modes()
    {
        WindowService.MacFullScreen = true;
        foreach (var asked in new[] { Mode.ExclusiveFullScreen, Mode.FullScreenWindow })
        {
            var enter = WindowService.Plan(Mode.Windowed, asked);
            Check(WindowService.GodotMode(enter.Mode) == DisplayServer.WindowMode.Fullscreen, $"Mac: {asked} is the native full screen");
            Check(!enter.AtResolution, $"Mac: {asked} never renders at a chosen resolution and scales it up");
            Check(enter.SizeFirst && !enter.SizeAfter, $"Mac: {asked} from a window sizes the window first, for when it comes back");
            Check(!WindowService.Plan(Mode.FullScreenWindow, asked).SizeFirst, $"Mac: {asked} again leaves the window alone");
        }
        var leave = WindowService.Plan(Mode.FullScreenWindow, Mode.Windowed);
        Check(leave.Mode == Mode.Windowed && !leave.SizeFirst && !leave.SizeAfter, "Mac: leaving full screen leaves the frame to macOS");
        Check(WindowService.Plan(Mode.Windowed, Mode.Windowed).SizeAfter, "Mac: a window still takes the chosen size");
        Check(WindowService.SizeScale(2) == 2, "Mac: a resolution is in points, two pixels each on a Retina screen");

        WindowService.MacFullScreen = false;
        var exclusive = WindowService.Plan(Mode.Windowed, Mode.ExclusiveFullScreen);
        Check(WindowService.GodotMode(exclusive.Mode) == DisplayServer.WindowMode.ExclusiveFullscreen && exclusive.AtResolution && !exclusive.SizeFirst, "PC: exclusive full screen at the chosen resolution, as before");
        var borderless = WindowService.Plan(Mode.Windowed, Mode.FullScreenWindow);
        Check(WindowService.GodotMode(borderless.Mode) == DisplayServer.WindowMode.Fullscreen && !borderless.AtResolution && !borderless.SizeFirst, "PC: borderless full screen, as before");
        Check(WindowService.Plan(Mode.ExclusiveFullScreen, Mode.Windowed).SizeAfter, "PC: leaving full screen sizes the window, as before");
        foreach (float scaling in new[] { 1, 1.25f, 1.5f, 2 }) Check(WindowService.SizeScale(scaling) == 1, $"PC: a resolution is in the screen's own pixels at {scaling:P0} scaling");
    }

    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly string[] FullScreen = { "フルスクリーン", "Full Screen", "Plein écran", "Vollbild", "Schermo intero", "Pantalla completa" };

    /// REROLL's own QualitySetting over a stand-in text table whose texts are their ids and language.
    internal static QualitySetting Settings(int language = 1)
    {
        var text = (Entity_king_text)RuntimeHelpers.GetUninitializedObject(typeof(Entity_king_text));
        var index = new Dictionary<string, Entity_king_text.Param>();
        for (int id = 200; id < 250; id++)
        {
            var words = new List<string>();
            for (int l = 0; l < 6; l++) words.Add($"UI_SYS_{id}/{l}");
            index[$"UI_SYS_{id}"] = new Entity_king_text.Param { TEXT_ID = $"UI_SYS_{id}", TEXT_DATA = words };
        }
        typeof(Entity_king_text).GetField("indexlist", Any).SetValue(text, index);
        var work = (GlobalWork)RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
        work.localKingText = text;
        work.language = (LANGUAGE)language;
        var single = typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Any);
        single.SetValue(null, work);
        try { return (QualitySetting)Activator.CreateInstance(typeof(QualitySetting), nonPublic: true); }
        finally { single.SetValue(null, null); }
    }

    internal static int[] Status(QualitySetting setting) => (int[])typeof(QualitySetting).GetField("statusNo", Any).GetValue(setting);
    static int Choices(QualitySetting setting, int row) => ((List<List<string>>)typeof(QualitySetting).GetField("itemName", Any).GetValue(setting))[row].Count;

    /// Saves `mode` as a PC (or an older Mac build) would, then loads it with this platform's settings.
    static QualitySetting Loaded(int mode)
    {
        bool mac = WindowService.MacFullScreen;
        WindowService.MacFullScreen = false;
        var writer = Settings();
        Status(writer)[1] = mode;
        writer.Save();
        WindowService.MacFullScreen = mac;
        var reader = Settings();
        reader.Load();
        return reader;
    }

    void Row()
    {
        WindowService.MacFullScreen = true;
        for (int language = 0; language < 6; language++)
        {
            var setting = Settings(language);
            Check(Choices(setting, 1) == 2, $"Mac: two window types, language {language}");
            Status(setting)[1] = 0;
            Check(setting.GetItemName(1) == $"UI_SYS_239/{language}", $"Mac: full screen has REROLL's own word ({FullScreen[language]})");
            setting.ChangeIndex(1, 1);
            Check(setting.GetItemName(1) == $"UI_SYS_240/{language}" && setting.IsWindowScreen, $"Mac: the other is REROLL's window, language {language}");
            setting.ChangeIndex(1, 1);
            Check(setting.IsFullScreen, "Mac: the row wraps back to full screen");
        }
        Check(Loaded(0).IsFullScreen, "Mac: a saved exclusive full screen is full screen");
        Check(Loaded(2).IsFullScreen, "Mac: a saved borderless full screen is full screen, not a window");
        Check(Loaded(1).IsWindowScreen, "Mac: a saved window is a window");
        Check(!KatamariReroll.Host.MacFullScreen.ThreeModes, "Mac: the page takes one step from the window, not two");

        WindowService.MacFullScreen = false;
        Check(Choices(Settings(), 1) == 3 && KatamariReroll.Host.MacFullScreen.ThreeModes, "PC: three window types");
        Check(Loaded(0).IsFullScreen && Loaded(1).IsWindowScreen && Loaded(2).IsFullScreenWindow, "PC: each saved window type loads as itself");
    }

    static QualitySetting Reloaded() { var setting = Settings(); setting.Load(); return setting; }

    void Follow()
    {
        WindowService.MacFullScreen = true;
        WindowService.FullScreenApplied = false;
        var setting = Settings();
        setting.Save();
        var others = (int[])Status(setting).Clone();
        KatamariReroll.Host.MacFullScreen.Follow(false);
        Check(setting.IsWindowScreen, "Mac: a window that stays a window changes nothing");

        KatamariReroll.Host.MacFullScreen.Follow(true);
        Check(setting.IsFullScreen, "Mac: the green button's full screen becomes the setting");
        setting.ChangeIndex(2, 1);
        Check(setting.IsFullScreen, "Mac: changing V Sync then applies full screen, not a window");
        setting.ChangeIndex(2, 1);
        for (int row = 0; row < others.Length; row++)
            if (row != 1) Check(Status(setting)[row] == others[row], $"Mac: setting {row} is left alone");
        Check(Reloaded().IsFullScreen, "Mac: the next launch is in full screen too");

        // Settings() above bound a newer object; the game only ever has one.
        setting = Reloaded();
        WindowService.FullScreenApplied = true;
        KatamariReroll.Host.MacFullScreen.Follow(false);
        Check(setting.IsWindowScreen && Reloaded().IsWindowScreen, "Mac: leaving full screen the same way is followed and saved");
    }

    void Resolution()
    {
        WindowService.MacFullScreen = true;
        WindowService.FullScreenApplied = false;
        var setting = Settings();
        var size = setting.GetItemName(0);
        Check(size.Contains('x'), $"Mac: a window has a resolution ({size})");
        setting.ChangeIndex(1, 1);
        Check(setting.IsFullScreen && setting.GetItemName(0) == "-", "Mac: full screen shows no resolution");
        setting.ChangeIndex(0, 1);
        setting.ChangeIndex(1, 1);
        Check(setting.GetItemName(0) == size, "Mac: the window's resolution is unchanged on the way back");
        setting.ChangeIndex(0, -1);
        Check(setting.GetItemName(0) != size, "Mac: and can be changed again");

        var chosen = new UnityEngine.Vector2(3840, 2160);
        Check(MobileRenderLayout.BaseSize(true, () => chosen).x == 1280 && MobileRenderLayout.BaseSize(false, () => chosen).x == 3840, "Mac: only a window's game image is drawn for the resolution");

        WindowService.MacFullScreen = false;
        Check(MobileRenderLayout.BaseSize(true, () => chosen).x == 3840, "PC: full screen's game image is drawn for the resolution");
        setting = Settings();
        Status(setting)[1] = 0;
        size = setting.GetItemName(0);
        setting.ChangeIndex(0, 1);
        Check(size.Contains('x') && setting.GetItemName(0) != size, "PC: Full Screen keeps its resolution row");
        // Full-Screen Window always has the screen's own pixels (Plan: not AtResolution), but for 4K with wide screens off.
        var (wide, screen) = (KatamariReroll.Host.MacFullScreen.Wide, Win32Window.ScreenSize);
        try
        {
            foreach (var (fill, width, height, counts) in new[] { (true, 1920, 1080, false), (true, 3840, 2160, false), (false, 1920, 1080, false), (false, 2560, 1440, false), (false, 3440, 1440, false), (false, 3840, 2160, true) })
            {
                KatamariReroll.Host.MacFullScreen.Wide = fill;
                Win32Window.ScreenSize = () => new Vector2I(width, height);
                var label = $"PC, {width}x{height}, wide screens {(fill ? "on" : "off")}: Full-Screen Window";
                // What the game's image is drawn at there, with each size the row could have (MobileRenderLayout).
                float Drawn(int w, int h) => w * DisplayDensity.CapFor(Math.Min((float)width / w, (float)height / h), w * h, 0);
                if (!fill) Check((Math.Abs(Drawn(1280, 720) - Drawn(1920, 1080)) > 1) == counts, $"{label} is {(counts ? "" : "not ")}drawn for the resolution ({Drawn(1280, 720):0}, {Drawn(1920, 1080):0})");
                Status(setting)[1] = 1;
                size = setting.GetItemName(0);
                Status(setting)[1] = 2;
                Check(setting.GetItemName(0) == (counts ? size : "-"), $"{label} shows {(counts ? "the" : "no")} resolution ({setting.GetItemName(0)})");
                setting.ChangeIndex(0, 1);
                Status(setting)[1] = 1;
                Check(setting.GetItemName(0) == size != counts, $"{label} {(counts ? "changes" : "leaves")} the row");
            }
        }
        finally { (KatamariReroll.Host.MacFullScreen.Wide, Win32Window.ScreenSize) = (wide, screen); }
    }

    /// The player dragged or maximized the window, then changed a row that isn't its size.
    void KeptWindow()
    {
        foreach (var mac in new[] { true, false })
        {
            WindowService.MacFullScreen = mac;
            var name = mac ? "Mac" : "PC";
            var setting = Settings();
            Vector2I Asked() => new((int)setting.Resolution.x, (int)setting.Resolution.y);
            bool Kept(Mode now) => WindowService.KeepsWindow(now, setting.IsWindowScreen ? Mode.Windowed : Mode.FullScreenWindow, Asked());
            WindowService.windowedSize = default;
            Check(!Kept(Mode.Windowed), $"{name}: the first window takes the saved resolution");
            WindowService.windowedSize = Asked();
            foreach (int row in new[] { 2, 4, 5, 6, 7 })
            {
                setting.ChangeIndex(row, 1);
                Check(Kept(Mode.Windowed) && Kept(Mode.MaximizedWindow), $"{name}: changing row {row} leaves the player's window alone");
            }
            Check(!Kept(Mode.FullScreenWindow), $"{name}: leaving full screen still makes a window");
            setting.ChangeIndex(0, 1);
            Check(!Kept(Mode.Windowed), $"{name}: another resolution still sizes the window");
            setting.ChangeIndex(0, -1);
            setting.ChangeIndex(1, 1);
            Check(!Kept(Mode.Windowed), $"{name}: full screen is still entered");
        }
    }

    void Shortcut()
    {
        static bool Is(Key key, bool ctrl, bool command, bool pressed = true, bool echo = false, bool shift = false, Key label = Key.None) =>
            KatamariReroll.Host.MacFullScreen.IsShortcut(new InputEventKey { Keycode = key, KeyLabel = label, CtrlPressed = ctrl, MetaPressed = command, Pressed = pressed, Echo = echo, ShiftPressed = shift });
        Check(Is(Key.F, true, true), "Mac: Control-Command-F changes full screen");
        Check(!Is(Key.F, true, true, echo: true) && !Is(Key.F, true, true, pressed: false), "Mac: once per press");
        Check(!Is(Key.F, false, false) && !Is(Key.F, true, false) && !Is(Key.F, false, true) && !Is(Key.F, true, true, shift: true) && !Is(Key.G, true, true), "Mac: no other keys do");
        // With Control held Godot has the key's US place in Keycode; the label is what the key types.
        Check(Is(Key.Y, true, true, label: Key.F) && Is(Key.E, true, true, label: Key.F), "Mac: on Dvorak and Colemak it is the key that types F");
        Check(Is(Key.F, true, true, label: Key.U) && Is(Key.F, true, true, label: (Key)'А') && Is(Key.F, true, true, label: Key.F), "Mac: and as before on Dvorak - QWERTY Command, Russian and US");
        Check(!Is(Key.G, true, true, label: Key.G) && !Is(Key.Y, true, false, label: Key.F), "Mac: still no other keys");

        // Godot 4.8 has the same keys, and Alt-Enter, built in, and acts on them after the port's own
        // handler whether or not that took the press: on, one press would switch twice.
        Check(!ProjectSettings.GetSetting("display/window/size/enable_toggle_fullscreen_shortcut", true).AsBool(), "Godot's own full-screen keys are off");
        // Godot 4.8's defaults for new projects only; the port was tuned with the old ones.
        foreach (var (name, old) in new (string, Variant)[] { ("gui/common/auto_focus_strategy", 0), ("input_devices/joypads/ignore_joypad_on_unfocused_application", false), ("rendering/lights_and_shadows/multi_bounce_occlusion/enabled", false) })
            Check(ProjectSettings.HasSetting(name) && ProjectSettings.GetSetting(name).ToString() == old.ToString(), $"{name} is as before Godot 4.8: {ProjectSettings.GetSetting(name)}");
    }
}
#endif
