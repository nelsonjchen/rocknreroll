using System;
using System.Runtime.CompilerServices;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

// Opt-in coverage for the allocation-free two-name pinhole query overload.
public partial class LayerMaskContract : Node
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Pair(string first, string second) => U.LayerMask.GetMask(first, second);
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Reference(string first, string second) => U.LayerMask.GetMask(new[] { first, second });

    public override void _Ready()
    {
        var saved = new string[32];
        for (int i = 0; i < saved.Length; i++) saved[i] = U.LayerMask.LayerToName(i);
        int checks = 0;
        void Check(bool passed, string label)
        {
            checks++;
            if (!passed) throw new InvalidOperationException(label);
        }
        try
        {
            var names = new string[32];
            for (int i = 0; i < names.Length; i++) names[i] = "Layer" + i;
            U.LayerMask.SetLayerNames(names);
            for (int a = 0; a < 32; a++)
            for (int b = 0; b < 32; b++)
                Check(Pair(names[a], names[b]) == ((1 << a) | (1 << b)), "layer pair bits");
            foreach (var a in new[] { "Layer0", "Layer31", "", "unknown", null })
            foreach (var b in new[] { "Layer0", "Layer31", "", "unknown", null })
                Check(Pair(a, b) == Reference(a, b), "unknown/empty/null equivalence");
            (names[0], names[31]) = (names[31], names[0]);
            U.LayerMask.SetLayerNames(names);
            Check(Pair("Layer0", "unknown") == int.MinValue, "live renamed table");
            Check(Pair("Layer31", "unknown") == 1, "live renamed low bit");
            U.LayerMask.SetLayerNames(new[] { "Only" });
            Check(Pair("Only", "Layer0") == 1, "short replacement table");
            Check(U.LayerMask.GetMask(Array.Empty<string>()) == 0, "zero-name params");
            Check(U.LayerMask.GetMask("Only", "missing", "Only") == 1, "multi-name params");
            U.LayerMask.SetLayerNames(saved);
            // Warm both compiled call sites before checking steady allocation.
            int checksum = 0;
            for (int i = 0; i < 10000; i++) checksum ^= Pair("Default", "UI") ^ Reference("Default", "UI");
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) checksum ^= Pair("Default", "UI");
            long pairBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) checksum ^= Reference("Default", "UI");
            long referenceBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(checksum == 0, "call checksum");
            Check(pairBytes == 0, "two-name call allocates");
            Check(referenceBytes == 400000, "params reference allocation");
            GD.Print($"LAYER_MASK_CONTRACT PASS checks={checks} pairBytes={pairBytes} referenceBytes={referenceBytes}");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
        finally { U.LayerMask.SetLayerNames(saved); }
    }
}
