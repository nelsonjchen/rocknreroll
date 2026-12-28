using System.Runtime.InteropServices;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// Headless check that C# reaches the Rust simulation through the original
/// DLL name. Run: Godot --headless --path csgame res://Tests/sim_smoke.tscn
public partial class SimSmokeTest : Node
{
    delegate int MotionEndDelegate(int playerNo);

    [DllImport(SimulationLibrary.OriginalName)]
    static extern uint GetCallbackAbiVersion();

    [DllImport(SimulationLibrary.OriginalName)]
    static extern int TakesCallbackMotionEnd(MotionEndDelegate callback, int playerNo);

    [DllImport(SimulationLibrary.OriginalName)]
    static extern float GetKatamariRadius(int player);

    static readonly MotionEndDelegate motionEnd = _ => 0;

    public override void _Ready()
    {
        SimulationLibrary.Install();
        var abi = GetCallbackAbiVersion();
        TakesCallbackMotionEnd(motionEnd, 0);
        var radius = GetKatamariRadius(0);
        GD.Print($"sim-smoke library={SimulationLibrary.ResolvedPath} abi={abi} radius={radius}");
        GetTree().Quit(abi == 1 ? 0 : 1);
    }
}
