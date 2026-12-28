using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The fields that REROLL's data fills and that a clone copies, for every type, against the recorded ones (Tests/Baseline.cs).
/// The same results must come from both builds: REROLL's code compiled in, and loaded from Recovered.dll (RecoveredMode=alc).
/// Types of the engine's own namespaces are written out; REROLL's are kept as hashes, with their text in KATAMARI_BASELINE_OUT.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_fields_contract.tscn
public partial class KitFieldsContract : Node
{
    public override void _Ready()
    {
        var baseline = new Baseline("kit_fields");
        int code = 1;
        try
        {
            var types = new List<Type>(typeof(U.Object).Assembly.GetTypes());
#if RECOVERED_ALC
            types.AddRange(KatamariReroll.Host.RecoveredAssembly.EnsureLoaded().GetTypes());
#endif
            int engine = 0, game = 0, fields = 0, gameFields = 0;
            foreach (var type in types.OrderBy(Name, StringComparer.Ordinal))
            {
                if (type.IsInterface || type.IsEnum || type.IsAbstract && type.IsSealed || typeof(Delegate).IsAssignableFrom(type) || Generated(type)) continue;
                string home = Outermost(type).Namespace ?? "";
                if (Ours(home) || typeof(GodotObject).IsAssignableFrom(type) || typeof(GodotObject).IsAssignableFrom(Outermost(type))) continue;
                var layout = U.SerializedLayout.For(type).fields.Select(field => $"{Name(field.DeclaringType)}.{field.Name}: {Name(field.FieldType)}").ToArray();
                string text = layout.Length == 0 ? "no fields" : string.Join(", ", layout);
                // UnityEngine.PostProcessing came with REROLL.
                bool ofEngine = (home.StartsWith("UnityEngine", StringComparison.Ordinal) || home == "TMPro") && home != "UnityEngine.PostProcessing";
                if (ofEngine) { baseline.Exact(Name(type), text); engine++; fields += layout.Length; }
                else { baseline.Exact("game type " + Baseline.Hash(Name(type)), $"{layout.Length} fields {Baseline.Hash(text)}"); game++; gameFields += layout.Length; }
                baseline.Detail($"{(ofEngine ? "engine" : "game " + Baseline.Hash(Name(type)))} {Name(type)}: {text}");
            }
            baseline.Exact("count", $"{engine} engine types with {fields} fields, {game} game types with {gameFields} fields");
            code = baseline.Finish();
        }
        catch (Exception e) { GD.PrintErr("kit_fields: FAIL " + e); }
        GetTree().Quit(code);
    }

    static Type Outermost(Type type) { while (type.DeclaringType != null) type = type.DeclaringType; return type; }
    static bool Generated(Type type) { for (; type != null; type = type.DeclaringType) if (type.Name.Contains('<') || type.IsDefined(typeof(CompilerGeneratedAttribute), false)) return true; return false; }

    /// The port's own namespaces, and what the compiler and Godot put beside them.
    static bool Ours(string home) => new[] { "KatamariReroll", "Gangway", "Godot", "GodotPlugins", "System", "Microsoft", "Rewired" }.Any(name => home == name || home.StartsWith(name + ".", StringComparison.Ordinal));

    /// A type's name without its assembly, which is not the same one in the two builds.
    static string Name(Type type)
    {
        if (type.IsArray) return Name(type.GetElementType()) + "[]";
        if (type.IsGenericParameter) return type.Name;
        string plain = (type.DeclaringType != null ? Name(type.DeclaringType.IsGenericType ? type.DeclaringType.GetGenericTypeDefinition() : type.DeclaringType) + "+" : type.Namespace is { Length: > 0 } home ? home + "." : "") + type.Name;
        return type.IsGenericType ? $"{plain}<{string.Join(',', type.GetGenericArguments().Select(Name))}>" : plain;
    }
}
