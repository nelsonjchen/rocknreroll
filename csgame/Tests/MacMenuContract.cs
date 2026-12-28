using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using KatamariReroll.Setup;

namespace KatamariReroll.Tests;

/// The Mac's menu bar as macOS has it, read back from AppKit, and its keys. Needs a window (its menu
/// bar is never opened, and it never goes full screen).
public partial class MacMenuContract : Node
{
    int checks, settingsKeys, fullScreenKeys, about;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }
    SignalAwaiter Frame() => ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    public override async void _Ready()
    {
        int code = 0;
        var showAbout = MacMenu.ShowAbout;
        try
        {
            Pure();
            if (OperatingSystem.IsMacOS() && DisplayServer.GetName() != "headless")
            {
                WindowService.AllowFullscreen = false;
                MacMenu.ShowAbout = () => about++;
                MacMenu.Install(this);
                await Frame(); await Frame();
                int before = Items(Main()).Count;
                Dump();
                Check(!Items(Main()).SelectMany(m => Items(m.Submenu)).Any(i => i.Keys is "," or "f"), "setup: the menu bar has nothing of the game's");
                MacMenu.AddGameItems("french");
                MacMenu.AddGameItems("english");
                Bar(before);
                await Keys();
                // What Godot sends for the About item (SceneTree passes it to every node).
                GetTree().Root.PropagateNotification((int)NotificationWMAbout);
                Check(about == 1, "About opens the panel once");
                Check(Responds("orderFrontStandardAboutPanel:"), "macOS has the standard About panel");
            }
            else GD.Print("  no menu bar here: only the words and keys were checked");
            GD.Print($"mac-menu-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("mac-menu-contract: FAIL " + e); code = 1; }
        MacMenu.ShowAbout = showAbout;
        GetTree().Quit(code);
    }

    void Pure()
    {
        foreach (var language in new[] { "japanese", "english", "french", "german", "italian", "spanish" })
        {
            var words = MacMenu.In(language);
            Check(new[] { words.Settings, words.View, words.Enter, words.Exit }.Distinct().Count(w => w.Length > 0) == 4 && (language == "english") == (words.View == "View"), $"{language}: {words.Settings} {words.View} {words.Enter} {words.Exit}");
        }
        var french = MacMenu.GodotItems("french");
        Check(MacMenu.Translate("Quit Rock and Reroll", french) == "Quitter Rock and Reroll" && MacMenu.Translate("Hide Others", french) == "Masquer les autres" && MacMenu.Translate("Rock and Reroll for Katamari Damacy", french) == null && MacMenu.Translate("", french) == null, "Godot's items are renamed, the window's own is not");
        foreach (var language in new[] { "japanese", "english", "french", "german", "italian", "spanish" })
            Check(MacMenu.GodotItems(language).Where((w, i) => w.Length == 0 || w.Contains("{0}") != (i is 0 or 3 or 5)).Count() == 0 && MacMenu.GodotItems(language).Length == 11, $"{language}: {string.Join(" | ", MacMenu.GodotItems(language))}");
        static bool Is(bool mac, bool command, bool control, bool echo = false)
        {
            using var e = new InputEventKey { Keycode = Key.Comma, Pressed = true, MetaPressed = command, CtrlPressed = control, Echo = echo };
            return SettingsOverlay.IsShortcut(e, mac);
        }
        Check(Is(true, true, false) && !Is(true, false, true) && !Is(true, false, false) && !Is(true, true, false, echo: true), "Mac: Command-comma opens Settings, once per press; Control is a game key");
        Check(Is(false, true, false) && Is(false, false, true) && !Is(false, false, false), "PC: Ctrl+comma, as before");
    }

    static void Dump()
    {
        foreach (var menu in Items(Main())) { GD.Print($"[menu] {menu}"); foreach (var item in Items(menu.Submenu)) GD.Print($"[menu]    {item}"); }
    }

    void Bar(int before)
    {
        Dump();
        var bar = Items(Main());
        int place = bar.FindIndex(m => m.Title == "Présentation");
        Check(bar.Count == before + 1 && place > 0, "one new menu, View");
        var app = Items(bar[0].Submenu).Where(i => !i.Hidden).ToList();
        int settings = app.FindIndex(i => i.Title == "Réglages…");
        Check(settings == 2 && app[1].Separator && app[3].Separator && app[settings] is { Keys: ",", Enabled: true } && app[settings].Modifiers == Command, "Settings… is under About, between lines, with Command-comma");
        Check(app.Count(i => i.Title == "Réglages…") == 1, "once, though asked twice");
        var titles = bar.Concat(bar.SelectMany(m => Items(m.Submenu))).Select(i => i.Title).ToList();
        Check(!titles.Any(t => MacMenu.Translate(t, MacMenu.GodotItems("german")) is { } german && t is not "Services" and not "Zoom"), "nothing of Godot's is left in English");
        Check(app[0].Title.StartsWith("À propos de ") && app[^1].Title.StartsWith("Quitter ") && app[^1].Keys == "q" && app.Any(i => i.Title == "Masquer les autres") && bar[^1].Title == "Aide" && MenuTitle(bar[^1].Submenu) == "Aide", "all in the game's language, with their keys");
        var view = Items(bar[place].Submenu);
        Check(view[0] is { Title: "Activer le mode plein écran", Keys: "f", Enabled: false } && view[0].Modifiers == (Command | Control), "Enter Full Screen has Control-Command-F, and is grey while the window can't");
        Check(bar.SelectMany(m => Items(m.Submenu)).Count(i => i.Keys == "f") == 1, "macOS has not added an item of its own");
        WindowService.AllowFullscreen = true;
        Send(Get(bar[place].Submenu, "delegate"), "menuNeedsUpdate:", bar[place].Submenu);
        Check(Items(bar[place].Submenu)[0].Enabled, "opening the menu looks at the window again");
        WindowService.AllowFullscreen = false;
        Send(Get(bar[place].Submenu, "delegate"), "menuNeedsUpdate:", bar[place].Submenu);
        Check(!Items(bar[place].Submenu)[0].Enabled, "and again");
    }

    async System.Threading.Tasks.Task Keys()
    {
        var window = GetWindow();
        window.WindowInput += e => { if (SettingsOverlay.IsShortcut(e, true)) settingsKeys++; if (MacFullScreen.IsShortcut(e)) fullScreenKeys++; };
        nint native = (nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        nint Press(string characters, ushort code, long modifiers, bool repeat = false) => Event(characters, code, modifiers, repeat, (nint)Send(native, "windowNumber"));

        // This window never has the keyboard, so the menu finds no window to hand the keys to: what is
        // checked is that it takes them and does nothing itself, and that the window then acts once.
        Check(Send(Main(), "performKeyEquivalent:", Press(",", 43, Command)) != 0, "the menu takes Command-comma");
        await Frame(); await Frame();
        Check(!SettingsOverlay.IsOpen && settingsKeys == 0, "and leaves it to the window");
        Send(native, "sendEvent:", Press(",", 43, Command));
        for (int i = 0; i < 3; i++) Send(native, "sendEvent:", Press(",", 43, Command, repeat: true));
        await Frame(); await Frame();
        Check(settingsKeys == 1, $"the window acts once, however long it is held ({settingsKeys})");
        // Contracts make their own key events; these are macOS's, so they show Godot fills in what the game reads.
        var input = new NativeInputBackend();
        var labels = new List<Key>();
        window.WindowInput += e => { if (e is InputEventKey key) { labels.Add(key.KeyLabel); input.HandleEvent(e, 720); } };
        foreach (var (typed, code) in new[] { ("w", (ushort)13), (",", (ushort)43), ("=", (ushort)24) }) Send(native, "sendEvent:", Press(typed, code, 0));
        await Frame(); await Frame();
        Check(labels.Count == 3 && !labels.Contains(Key.None) && labels.All(l => input.GetKey(NativeInputBackend.MapKey(l, KeyLocation.Unspecified))), $"macOS's own events reach the game by their labels ({string.Join(" ", labels)})");
        Check(Send(Main(), "performKeyEquivalent:", Press("f", 3, Command | Control)) != 0 && !WindowService.FullScreen, "a grey Enter Full Screen takes its keys and does nothing");
        Send(native, "sendEvent:", Press("f", 3, Command | Control));
        await Frame(); await Frame();
        Check(fullScreenKeys == 1, "the window gets them once from the menu bar's other route (Caps Lock)");
    }

    // ---- AppKit ----

    const long Control = 1 << 18, Command = 1 << 20;
    record Item(string Title, string Keys, long Modifiers, bool Enabled, bool Hidden, bool Separator, nint Submenu);

    static nint Main() => Get(Send(objc_getClass("NSApplication"), "sharedApplication"), "mainMenu");
    static bool Responds(string selector) => Send(Send(objc_getClass("NSApplication"), "sharedApplication"), "respondsToSelector:", sel_registerName(selector)) != 0;
    static string Text(nint text) => text == 0 ? "" : Marshal.PtrToStringUTF8(Send(text, "UTF8String"));
    static string MenuTitle(nint menu) => Text(Get(menu, "title"));
    static nint Get(nint target, string name) => Send(target, name);
    static bool Is(nint target, string name) => (byte)Send(target, name) != 0;
    static List<Item> Items(nint menu)
    {
        var items = new List<Item>();
        if (menu == 0) return items;
        for (long i = 0, n = Send(menu, "numberOfItems"); i < n; i++)
        {
            nint item = Send(menu, "itemAtIndex:", (nint)i);
            items.Add(new(Text(Get(item, "title")), Text(Get(item, "keyEquivalent")), Send(item, "keyEquivalentModifierMask"), Is(item, "isEnabled"), Is(item, "isHidden"), Is(item, "isSeparatorItem"), Get(item, "submenu")));
        }
        return items;
    }

    static nint Event(string characters, ushort code, long modifiers, bool repeat, nint window)
    {
        nint text = StringFrom(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), characters);
        return KeyEvent(objc_getClass("NSEvent"), sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            10, 0, 0, modifiers, 0, window, 0, text, text, (byte)(repeat ? 1 : 0), code);
    }

    static nint Send(nint target, string selector) => Send0(target, sel_registerName(selector));
    static nint Send(nint target, string selector, nint argument) => Send1(target, sel_registerName(selector), argument);

    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern nint objc_getClass(string name);
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send0(nint target, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send1(nint target, nint selector, nint argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint StringFrom(nint target, nint selector, string text);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint KeyEvent(nint target, nint selector, nint type, double x, double y, long modifiers, double time, nint window, nint context, nint characters, nint plain, byte repeat, ushort code);
}
