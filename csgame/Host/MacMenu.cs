using System;
using System.Runtime.InteropServices;
using Godot;
using KatamariReroll.Platform;

namespace KatamariReroll.Host;

/// The Mac's menu bar. Godot gives every app About, Services, Hide, Quit and a Window menu; the game
/// adds Settings… (Command-comma) where Apple puts it, under About, and View → Enter Full Screen
/// (Control-Command-F), in the game's language and Apple's own words (AppKit's MenuCommands).
///
/// Neither has a key callback: Godot then hands an item's keys on to the window, so the window's own
/// handlers (SettingsOverlay, MacFullScreen) stay the one place the keys act, once per press, also
/// when Caps Lock keeps the menu from taking them. A click acts here.
///
/// Godot's own items are always in English; with the game's they get the game's language too.
///
/// Setup has neither item: there is no game to set and its window has one size. Its menu bar still
/// gets a working About, which Godot leaves to the app.
public partial class MacMenu : Node
{
    internal readonly record struct Words(string Settings, string View, string Enter, string Exit);

    internal static Words In(string language) => language switch
    {
        "japanese" => new("設定…", "表示", "フルスクリーンにする", "フルスクリーンを解除"),
        "french" => new("Réglages…", "Présentation", "Activer le mode plein écran", "Quitter le mode plein écran"),
        "german" => new("Einstellungen …", "Darstellung", "Vollbildmodus", "Vollbildmodus aus"),
        "italian" => new("Impostazioni…", "Vista", "Attiva modalità a tutto schermo", "Disattiva modalità a tutto schermo"),
        "spanish" => new("Ajustes…", "Visualización", "Usar pantalla completa", "Salir de pantalla completa"),
        _ => new("Settings…", "View", "Enter Full Screen", "Exit Full Screen"),
    };

    // Godot's items; {0} is the app's name. "Hide Others" comes before "Hide {0}", which would match it.
    static readonly string[] English = { "About {0}", "Services", "Hide Others", "Hide {0}", "Show all", "Quit {0}", "Window", "Minimize", "Zoom", "Bring All to Front", "Help" };

    /// Apple's words for them, in the same order.
    internal static string[] GodotItems(string language) => language switch
    {
        "japanese" => new[] { "{0}について", "サービス", "ほかを非表示", "{0}を非表示", "すべてを表示", "{0}を終了", "ウインドウ", "しまう", "拡大/縮小", "すべてを手前に移動", "ヘルプ" },
        "french" => new[] { "À propos de {0}", "Services", "Masquer les autres", "Masquer {0}", "Tout afficher", "Quitter {0}", "Fenêtre", "Minimiser", "Réduire/agrandir", "Tout ramener au premier plan", "Aide" },
        "german" => new[] { "Über „{0}“", "Dienste", "Andere ausblenden", "„{0}“ ausblenden", "Alle einblenden", "„{0}“ beenden", "Fenster", "Minimieren", "Zoomen", "Alle nach vorne bringen", "Hilfe" },
        "italian" => new[] { "Informazioni su {0}", "Servizi", "Nascondi altre", "Nascondi {0}", "Mostra tutte", "Esci da {0}", "Finestra", "Contrai", "Ridimensiona", "Porta tutto in primo piano", "Aiuto" },
        "spanish" => new[] { "Acerca de {0}", "Servicios", "Ocultar otras apps", "Ocultar {0}", "Mostrar todo", "Salir de {0}", "Ventana", "Minimizar", "Zoom", "Traer todo al frente", "Ayuda" },
        _ => new[] { "About {0}", "Services", "Hide Others", "Hide {0}", "Show All", "Quit {0}", "Window", "Minimize", "Zoom", "Bring All to Front", "Help" },
    };

    /// A menu title in the language of `items`, or null if it is none of Godot's.
    internal static string Translate(string title, string[] items)
    {
        for (int i = 0; i < English.Length; i++)
        {
            int name = English[i].IndexOf("{0}", StringComparison.Ordinal);
            if (name < 0 ? title == English[i] : title.StartsWith(English[i][..name], StringComparison.Ordinal)) return items[i].Replace("{0}", name < 0 ? "" : title[name..]);
        }
        return null;
    }

    static MacMenu instance;
    static bool Here => OperatingSystem.IsMacOS() && NativeMenu.HasFeature(NativeMenu.Feature.GlobalMenu);
    Rid view;
    Words words;

    /// From setup and from the game, whichever is first: the menu bar outlives both scenes.
    public static void Install(Node host)
    {
        if (instance != null || !Here) return;
        MacQuit.Install();
        instance = new MacMenu { Name = "MacMenu", ProcessMode = ProcessModeEnum.Always };
        host.GetTree().Root.CallDeferred(Node.MethodName.AddChild, instance);
    }

    /// The game is starting: its two items.
    public static void AddGameItems(string language)
    {
        if (instance == null || instance.view.IsValid) return;
        instance.words = In(language);
        var app = NativeMenu.GetSystemMenu(NativeMenu.SystemMenus.ApplicationMenuId);
        Add(app, instance.words.Settings, Setup.SettingsOverlay.Toggle, Key.Comma | (Key)KeyModifierMask.MaskMeta);
        NativeMenu.AddSeparator(app);
        instance.view = NativeMenu.CreateMenu();
        Add(instance.view, instance.words.Enter, MacFullScreen.Toggle, Key.F | (Key)(KeyModifierMask.MaskMeta | KeyModifierMask.MaskCtrl));
        NativeMenu.SetPopupOpenCallback(instance.view, Callable.From(instance.Refresh));
        NativeMenu.AddSubmenuItem(NativeMenu.GetSystemMenu(NativeMenu.SystemMenus.MainMenuId), instance.words.View, instance.view);
        instance.Refresh();
        nint main = Send(Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication")), sel_registerName("mainMenu"));
        var items = GodotItems(language);
        Rename(main, items);
        for (nint i = 0; i < Send(main, sel_registerName("numberOfItems")); i++)
            Rename(Send(Send(main, sel_registerName("itemAtIndex:"), i), sel_registerName("submenu")), items);
    }

    // NativeMenu only reaches items added through it.
    static void Rename(nint menu, string[] items)
    {
        for (nint i = 0; i < Send(menu, sel_registerName("numberOfItems")); i++)
        {
            nint item = Send(menu, sel_registerName("itemAtIndex:"), i);
            if (Translate(Marshal.PtrToStringUTF8(Send(Send(item, sel_registerName("title")), sel_registerName("UTF8String"))), items) is not { } title) continue;
            nint text = Send(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), title);
            Send(item, sel_registerName("setTitle:"), text);
            Send(Send(item, sel_registerName("submenu")), sel_registerName("setTitle:"), text); // the menu bar shows this one
        }
    }

    // Deferred: macOS calls while it still tracks the menu.
    static void Add(Rid menu, string text, Action act, Key keys) =>
        NativeMenu.AddItem(menu, text, Callable.From<Variant>(_ => Callable.From(act).CallDeferred()), default, default, keys);

    /// As the menu opens: the window may have changed by the green button.
    void Refresh()
    {
        NativeMenu.SetItemText(view, 0, WindowService.FullScreen ? words.Exit : words.Enter);
        NativeMenu.SetItemDisabled(view, 0, !WindowService.AllowFullscreen);
    }

    public override void _ExitTree()
    {
        if (view.IsValid) NativeMenu.FreeMenu(view);
        if (instance == this) instance = null;
    }

    /// Contracts replace it: it opens a panel.
    internal static Action ShowAbout = StandardAbout;

    public override void _Notification(int what)
    {
        if (what == NotificationWMAbout) ShowAbout();
    }

    /// macOS's own About panel: the app's icon, name, version and copyright line from its Info.plist.
    static void StandardAbout() => Send(Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication")), sel_registerName("orderFrontStandardAboutPanel:"), 0);

    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern nint objc_getClass(string name);
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send(nint target, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send(nint target, nint selector, nint argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send(nint target, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);
}
