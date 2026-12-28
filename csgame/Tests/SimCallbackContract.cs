using System.Linq;
using System.Reflection;
using Godot;

namespace KatamariReroll.Tests;

/// The simulation keeps the function pointers REROLL registers, and .NET frees a delegate's pointer with the
/// delegate (Unity's Mono never did). REROLL passes plain methods, so nothing in its code holds the delegates:
/// the C# compiler does, in one static field per method (C# 11 and later). This checks that it did, for every
/// callback, in whichever build runs it. Without those fields the game would crash after a garbage collection.
public partial class SimCallbackContract : Node
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public override void _Ready()
    {
        var type = typeof(SimulationNativeMethods);
        var registered = type.GetMethods(All).Where(m => m.Name.StartsWith("TakesCallback")).Select(m => m.Name["Takes".Length..]).ToArray();
        var kept = type.GetNestedTypes(All).SelectMany(t => t.GetFields(All)).Where(f => typeof(System.Delegate).IsAssignableFrom(f.FieldType))
            .Select(f => f.Name[(f.Name.LastIndexOf("__") + 2)..]).ToHashSet();
        var lost = registered.Where(name => type.GetMethod(name, All) != null && !kept.Contains(name)).ToArray();
        bool pass = registered.Length >= 18 && kept.Count >= 18 && lost.Length == 0;
        GD.Print($"[sim-callback] {(pass ? "PASS" : "FAIL")} {registered.Length} registrations, {kept.Count} delegates kept, lost: {string.Join(", ", lost)}");
        GetTree().Quit(pass ? 0 : 1);
    }
}
