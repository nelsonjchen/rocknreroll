using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Import;

namespace KatamariReroll.Tests;

/// First-time setup fits an 8 GB computer: REROLL's six largest missions, which
/// the Unity stage converts first and together, stay under LimitMb. Needs
/// KATAMARI_DATA (REROLL's katamari_Data) and a scratch KATAMARI_CONTRACT_DIR.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/import_memory_contract.tscn
/// It quits as soon as the limit is passed, so a regression can't fill the
/// computer's memory (without a limit, one import passed 13 GB).
public partial class ImportMemoryContract : Node
{
    const long LimitMb = 3400;
    static readonly string[] Largest = { "bundle/m_10_abcde", "bundle/m_24_abcde", "bundle/m_09_abc", "bundle/m_08_abcd", "bundle/m_23_abcd", "bundle/m_07_ab" };

    public override void _Ready()
    {
        var data = System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("KATAMARI_DATA is required");
        var root = System.Environment.GetEnvironmentVariable("KATAMARI_CONTRACT_DIR") ?? throw new Exception("KATAMARI_CONTRACT_DIR is required");
        var output = Path.Combine(root, "import-memory");
        long peak = 0;
        var work = Task.Run(() => new UnityDump(data, output, ClassLayouts.Embedded()) { WritePayloads = false, Log = _ => { } }.Run(Largest));
        while (!work.Wait(20))
        {
            peak = Math.Max(peak, System.Environment.WorkingSet >> 20);
            if (peak <= LimitMb) continue;
            Console.WriteLine($"  FAIL converting the largest missions needs more than {LimitMb} MB");
            Console.Out.Flush();
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }
        bool converted = work.Result == 0;
        Directory.Delete(output, true);
        GD.Print($"{(converted ? "  ok" : "  FAIL")} the largest missions converted, {peak} MB at most (limit {LimitMb})");
        bool named = GameImport.Reason(new OutOfMemoryException()).Contains("memory", StringComparison.Ordinal)
            && GameImport.Reason(new OutOfMemoryException()).Contains("try again", StringComparison.Ordinal);
        GD.Print($"{(named ? "  ok" : "  FAIL")} running out of memory says what to do");
        GetTree().Quit(converted && named ? 0 : 1);
    }
}
