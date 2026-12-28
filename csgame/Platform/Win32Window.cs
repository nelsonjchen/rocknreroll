using System;
using System.Text;
using Godot;

namespace KatamariReroll.Platform;

/// Managed stand-ins for the user32 calls Reroll's PC build made for its
/// window (title, work area, borderless toggle, placement) and keyboard
/// layout, implemented over Godot's DisplayServer. Placement and borderless
/// changes honour WindowService.AllowFullscreen so test runs stay windowed.
public static class Win32Window
{
    const int GwlStyle = -16;
    const long WsMinimize = 0x20000000;
    const int WsPopup = 1;
    static readonly IntPtr window = new(1);

    static bool Headless => DisplayServer.GetName() == "headless";

    public static IntPtr GetForegroundWindow() => window;
    public static IntPtr FindWindow(string lpszClass, string lpszTitle) => window;
    public static int IsWindowVisible(IntPtr hWnd) => 1;
    public static int IsWindowEnabled(IntPtr hWnd) => 1;
    public static bool EnableWindow(IntPtr hWnd, bool bEnable) => true;

    /// REROLL titles its window "Katamari Damacy Reroll"; the port shows its
    /// own name (project.godot's application name) instead.
    public static void SetWindowText(IntPtr hwnd, string text)
    {
        if (!Headless) DisplayServer.WindowSetTitle((string)ProjectSettings.GetSetting("application/config/name", text));
    }

    /// The screen the window is on. Contracts stand in for it.
    internal static Func<Vector2I> ScreenSize = () => Headless ? new Vector2I(1920, 1080) : DisplayServer.ScreenGetSize();

    // SM_CXSCREEN 0, SM_CYSCREEN 1; frame metrics are zero on macOS windows.
    public static int GetSystemMetrics(int nIndex)
    {
        var size = ScreenSize();
        return nIndex switch { 0 => size.X, 1 => size.Y, _ => 0 };
    }

    /// SPI_GETWORKAREA.
    public static bool WorkArea(out int left, out int top, out int right, out int bottom)
    {
        var area = Headless ? new Rect2I(0, 0, 1920, 1080) : DisplayServer.ScreenGetUsableRect();
        left = area.Position.X;
        top = area.Position.Y;
        right = area.End.X;
        bottom = area.End.Y;
        return true;
    }

    public static long GetWindowLong(IntPtr hwnd, int nIndex) =>
        nIndex == GwlStyle && !Headless && DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized ? WsMinimize : 0;

    public static IntPtr SetWindowLong(IntPtr hwnd, int nIndex, int dwNewLong)
    {
        if (nIndex == GwlStyle && !Headless && WindowService.AllowFullscreen)
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, dwNewLong == WsPopup);
        return IntPtr.Zero;
    }

    public static bool SetWindowPos(IntPtr hWnd, int hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags)
    {
        if (Headless || !WindowService.AllowFullscreen) return true;
        DisplayServer.WindowSetPosition(new Vector2I(x, y));
        DisplayServer.WindowSetSize(new Vector2I(cx, cy));
        return true;
    }

    /// Layouts are told apart by their keys: Canadian French is a French layout without AZERTY's
    /// order, Swiss French has QWERTZ's and Belgian Dutch has AZERTY's. Anything else plays as QWERTY.
    internal static string LayoutByKeys(Func<Key, Key> typed) => typed(Key.Q) == Key.A ? "fr" : typed(Key.Y) == Key.Z ? "de" : "en";

    /// Linux and Android go by the language.
    internal static string LayoutOn(bool mac, bool windows, Func<Key, Key> typed, Func<string> language) => mac || windows ? LayoutByKeys(typed) : language();

    /// What it was taken from until December 2026: "fr" for every French one.
    internal static string LayoutByLanguage() => Headless ? "en" : DisplayServer.KeyboardGetLayoutLanguage(DisplayServer.KeyboardGetCurrentLayout());

    /// A contract's keyboard: "fr" for AZERTY, "de" for QWERTZ, "en".
    internal static string Pretended;

    /// Windows keyboard layout id (KLID) for the OS layout's language.
    public static bool GetKeyboardLayoutName(StringBuilder pwszKLID)
    {
        var language = Pretended ?? (Headless ? "en" : LayoutOn(OperatingSystem.IsMacOS(), OperatingSystem.IsWindows(), DisplayServer.KeyboardGetKeycodeFromPhysical, LayoutByLanguage));
        pwszKLID.Clear().Append(language switch
        {
            "de" => "00000407",
            "fr" => "0000040c",
            "ja" => "00000411",
            "it" => "00000410",
            "es" => "0000040a",
            _ => "00000409",
        });
        return true;
    }
}
