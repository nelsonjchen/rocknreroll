using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// Headless in-game-path check for prop registration: replays a recorded
/// original-DLL mission start (r58a_alarm3b: M_08, area 1) through C#
/// P/Invoke the way the game host does, including the host's mission byte
/// count hook, and expects the recorded control index. The fixtures alone
/// never exercised this host path (2026-11-05: every in-game registration
/// was rejected because the length was missing).
/// Run: Godot --headless --audio-driver Dummy --path csgame res://Tests/mission_registration.tscn
public partial class MissionRegistrationTest : Node
{
    [DllImport(SimulationLibrary.OriginalName)]
    static extern void MonoInitStart(IntPtr monoData, int mission, int area, int stage, int kadaiFlag, int clearFlag, int endFlag);

    [DllImport(SimulationLibrary.OriginalName)]
    static extern void Init(int player, float overrideDiameter, int mission);

    [DllImport(SimulationLibrary.OriginalName)]
    static extern int MonoInitAddProp(float x, float y, float z, float axisX, float axisY, float axisZ, float angle, float scaleX, float scaleY, float scaleZ,
        ushort name, ushort placeKind, short randomGroup, short move, short hitArea, ushort link, ushort act, ushort nameId, short leaveArea, ushort versus,
        short comment, short commentGroup, short twins, ushort shakenOff);

    [DllImport(SimulationLibrary.OriginalName)]
    static extern void MonoInitEnd();

    public override void _Ready()
    {
        SimulationLibrary.Install();
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT_ROOT")
            ?? Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "local", "imported", "reroll");
        var bytes = File.ReadAllBytes(Path.Combine(import, "mission_data", "M_08.mono"));
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        int index;
        try
        {
            // KATAMARI_TEST_SKIP_MISSION_LENGTH=1 reproduces the 2026-11-05 failure.
            if (System.Environment.GetEnvironmentVariable("KATAMARI_TEST_SKIP_MISSION_LENGTH") != "1")
                SimulationLibrary.ProvideMissionByteCount(bytes.Length);
            MonoInitStart(pinned.AddrOfPinnedObject(), 8, 1, 1, 0, 0, 0);
            Init(0, 250f, 8);
            index = MonoInitAddProp(-71.4384536743164f, 2.0032546520233154f, -1.0986049175262451f, 0f, 1f, 0f, 0f, 1f, 1f, 1f,
                289, 0, -1, 32, -1, 0, 0, 0, -1, 0, -1, -1, -1, 0);
            MonoInitEnd();
        }
        finally { pinned.Free(); }
        // The original DLL returned control index 0 for this placement.
        GD.Print($"mission-registration library={SimulationLibrary.ResolvedPath} bytes={bytes.Length} index={index} expected=0");
        GetTree().Quit(index == 0 ? 0 : 1);
    }
}
