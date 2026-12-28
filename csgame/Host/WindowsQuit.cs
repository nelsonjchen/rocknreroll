using System;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// Sign out, restart and shut down on Windows. They don't ask a window to close, as the game's X and Alt+F4 do: they
/// tell every window that the session ends (WM_ENDSESSION), which Godot's doesn't pass on, and end the process once
/// all have answered. The game saves before it answers, as when its window closes (SaveFlow.Closing).
/// An empty window of its own hears it, never shown: the game's window and its messages stay Godot's alone.
/// Windows gives it about five seconds. A save cut off then leaves the old one or the new one whole (SafeSave).
/// Tested on Windows by its messages alone, which an exported app answered within 0.12 s, saved. A real sign-out was not tried.
static class WindowsQuit
{
    const uint EndSession = 0x16; // WM_ENDSESSION; its first value says whether the session does end
    const int Procedure = -4; // GWLP_WNDPROC
    const uint Popup = 0x80000000; // WS_POPUP, and not WS_VISIBLE
    static nint window, own;

    /// On the main thread: Godot fetches the messages of all its windows, so this one's too.
    internal static unsafe void Install()
    {
        if (window != 0 || !OperatingSystem.IsWindows() || DisplayServer.GetName() != "Windows") return;
        try
        {
            window = CreateWindowExW(0, "STATIC", null, Popup, 0, 0, 0, 0, 0, 0, 0, 0);
            if (window == 0) return;
            own = GetWindowLongPtrW(window, Procedure);
            SetWindowLongPtrW(window, Procedure, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&Message);
        }
        catch (Exception e) { GD.PushWarning($"[quit] Signing out won't save an open screen. {e.Message}"); }
    }

    internal static void Remove()
    {
        if (window == 0) return;
        SetWindowLongPtrW(window, Procedure, own);
        DestroyWindow(window);
        window = 0;
    }

    [UnmanagedCallersOnly]
    static nint Message(nint target, uint message, nint first, nint second)
    {
        try { Heard(message, first); }
        catch (Exception) { } // none may leave here
        return CallWindowProcW(own, target, message, first, second);
    }

    internal static void Heard(uint message, nint first)
    {
        if (message == EndSession && first != 0) SaveFlow.Closing();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint CreateWindowExW(uint extended, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint value);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll")] static extern nint CallWindowProcW(nint procedure, nint window, uint message, nint first, nint second);
}
