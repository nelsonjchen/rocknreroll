using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;

namespace KatamariReroll.Tests;

/// LoadContext.Release, which lets go of a left mission's assets: one still in
/// use is the same object when asked for again, and an unused one is dropped.
/// Headless.
public partial class AssetReleaseContract : Node
{
    public override void _Ready()
    {
        int failures = 0;
        void Check(bool passed, string what)
        {
            if (passed) return;
            failures++;
            GD.PrintErr($"[asset-release] {what}");
        }

        var file = new SerializedFileData("BuildPlayer-m_01_A.sharedAssets", "", JsonDocument.Parse("""{"externals":[],"objects":[]}"""));
        var context = new LoadContext(file, false);
        var used = new UnityEngine.Mesh();
        context.Objects[1] = used;
        AddUnused(context);

        // Twice: a mission can be left again before anything asks for the asset.
        context.Release();
        context.Release();
        Collect();
        Check(context.Objects.Count == 0, "released assets are still held");
        Check(context.Living().Select(pair => pair.Key).SequenceEqual(new long[] { 1 }), "the assets still alive are not exactly the used one");
        Check(!context.TryGet(2, out _), "an unused asset outlived its release");
        Check(context.TryGet(1, out var again) && ReferenceEquals(again, used), "a used asset came back as another object");
        Check(context.Objects.ContainsKey(1) && context.Living().Count() == 1, "an asset asked for again is not held, or is listed twice");

        GD.Print($"[asset-release] {failures} failed");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AddUnused(LoadContext context) => context.Objects[2] = new UnityEngine.Mesh();

    static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
