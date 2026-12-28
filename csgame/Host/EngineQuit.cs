using System;
using System.Threading;
using Godot;

namespace KatamariReroll.Host;

/// The game is closing: what .NET has already collected must be let go of while the engine is still there.
///
/// At its end Godot disposes every C# wrapper that is still alive. One that was collected, and waits for .NET's
/// finalizer thread, it no longer sees. After a scene closes that can be thousands (cameras' textures and
/// environments, meshes). The thread goes on with them while the engine shuts down, and asks the engine's C#
/// language, which is gone, for the wrapper of an object: the game crashed as it closed.
internal static class EngineQuit
{
    /// How long closing may wait for the finalizers (a collection itself is never cut short). It mostly takes under
    /// 0.1 s; 0 does not wait at all, which shows the crash.
    internal static int LimitMs = 2000;
    static bool installed;

    /// Every scene has left the tree when the root has, and the engine is still whole. Not TreeExiting: others end
    /// their work there (TutorialKeyboard's drawings), and what that drops would come too late.
    internal static void Install(Window root)
    {
        // Not on Mono, where nothing here asks for a collection (ManagedGc). Asked here and not there: the launcher
        // comes before the game's own code, which ManagedGc names.
        if (installed || OperatingSystem.IsAndroid()) return;
        installed = true;
        root.TreeExited += static () => LetGo();
    }

    /// False when the finalizers took longer than the limit: then the old, small risk is back, but the game closes.
    internal static bool LetGo()
    {
        if (LimitMs <= 0) return false;
        // Not on this thread: a finalizer that hangs must not keep the game open.
        var wait = new Thread(static () =>
        {
            // What was dropped just now too: a collection a moment later would hand it over when it is too late.
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }) { IsBackground = true, Name = "closing" };
        wait.Start();
        if (wait.Join(LimitMs)) return true;
        GD.Print($"[quit] .NET still had engine objects to let go of after {LimitMs} ms");
        return false;
    }
}
