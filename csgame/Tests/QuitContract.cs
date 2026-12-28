using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// Closing the game lets go of what .NET has collected before the engine shuts down (Host/EngineQuit.cs), and a
/// finalizer that hangs doesn't keep the game open. It does not
/// close the real game itself.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/quit_contract.tscn
public partial class QuitContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    sealed class Slow(int ms) { ~Slow() => Thread.Sleep(ms); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Drop(int count, int ms) { for (int i = 0; i < count; i++) { new Slow(ms); new RefCounted(); } }

    static double Objects() => Performance.GetMonitor(Performance.Monitor.ObjectCount);

    public override void _Ready()
    {
        int limit = EngineQuit.LimitMs;
        try
        {
            GC.Collect(); GC.WaitForPendingFinalizers();
            double before = Objects();
            Drop(100, 2);
            GC.Collect(2, GCCollectionMode.Forced, blocking: false);
            Check(Objects() > before, "Collected objects wait for the finalizer thread");
            Check(EngineQuit.LetGo(), "Closing waits for them");
            Check(Objects() <= before, "and none is left for later");

            Drop(1, 1500);
            EngineQuit.LimitMs = 200;
            var watch = Stopwatch.StartNew();
            Check(!EngineQuit.LetGo(), "It says so when a finalizer hangs");
            Check(watch.ElapsedMilliseconds < 1000, $"and the game closes all the same ({watch.ElapsedMilliseconds} ms)");
            GC.WaitForPendingFinalizers();
            EngineQuit.LimitMs = limit;

            // Setup is open before the game's own scene, and can be closed without it.
            var launcher = new Setup.Launcher();
            AddChild(launcher);
            launcher.Free(); // before it goes on to the game
            // What the root's own handlers end with is let go of too, also of one that came later (TutorialKeyboard).
            GC.Collect(); GC.WaitForPendingFinalizers();
            before = Objects();
            Action late = static () => { Drop(100, 2); GC.Collect(2, GCCollectionMode.Forced, blocking: false); };
            GetTree().Root.TreeExiting += late;
            GetTree().Root.EmitSignal(Node.SignalName.TreeExiting);
            GetTree().Root.TreeExiting -= late;
            GetTree().Root.EmitSignal(Node.SignalName.TreeExited);
            Check(Objects() <= before, $"The app's first scene sees to it, after all else that waits for the end ({before} objects, then {Objects()})");
            Drop(100, 2); // for this process to close with: its log names no "Leaked unsafe reference"
            GC.Collect(2, GCCollectionMode.Forced, blocking: false);
            GD.Print($"QuitContract PASS {checks} checks");
            GetTree().Quit(0);
        }
        catch (Exception error) { GD.PrintErr("QuitContract FAIL " + error); GetTree().Quit(1); }
        finally { EngineQuit.LimitMs = limit; }
    }
}
