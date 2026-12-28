// Corrects GodotSharp.dll so that the engine never gets an address in the managed heap
// that a collection can make stale (docs/godotsharp-pin.md):
//   godotsharp-pin IN OUT       a build listed in known.txt; anything else is an error
//   godotsharp-pin --learn IN   checks an unknown build and prints its known.txt line
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

static class Program
{
    const string Interop = "Godot.NativeInterop.";
    // The engine values that live inside a managed object, and the class that holds each.
    static readonly (string Value, string Holder)[] held =
    [
        ("godot_array", "Godot.Collections.Array"), ("godot_dictionary", "Godot.Collections.Dictionary"),
        ("godot_node_path", "Godot.NodePath"), ("godot_string_name", "Godot.StringName"), ("godot_variant", "Godot.Variant/Disposer"),
    ];

    static int Main(string[] args)
    {
        try
        {
            if (args is ["--learn", var unknown])
            {
                var before = File.ReadAllBytes(unknown);
                Console.WriteLine($"NAME {Hash(before)} {Hash(Correct(before, unknown))}");
                return 0;
            }
            if (args is not [var input, var output]) throw new Exception("usage: godotsharp-pin IN OUT | --learn IN");
            var original = File.ReadAllBytes(input);
            var line = Known().FirstOrDefault(known => known[1] == Hash(original))
                ?? throw new Exception($"{input} (SHA-256 {Hash(original)}) is not a GodotSharp.dll this tool knows");
            var corrected = Correct(original, input);
            if (Hash(corrected) != line[2]) throw new Exception($"{line[0]} came out as {Hash(corrected)}, not as known.txt says");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            File.WriteAllBytes(output, corrected);
            return 0;
        }
        catch (Exception error)
        {
            // MSBuild shows this form as a build error.
            Console.Error.WriteLine($"godotsharp-pin : error GDPIN1: {error.Message}. After a Godot update, follow docs/godotsharp-pin.md.");
            return 1;
        }
    }

    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    static IEnumerable<string[]> Known()
    {
        using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("known.txt"));
        return reader.ReadToEnd().Split('\n').Where(line => line.Length > 0 && line[0] != '#').Select(line => line.Split(' ')).ToArray();
    }

    static byte[] Correct(byte[] original, string path)
    {
        // The editor's copy has a .pdb beside it, which gives C# backtraces their line numbers.
        var symbols = Path.ChangeExtension(path, ".pdb");
        var reading = new ReaderParameters { InMemory = true };
        if (File.Exists(symbols)) { reading.ReadSymbols = true; reading.SymbolReaderProvider = new PortablePdbReaderProvider(); reading.SymbolStream = new MemoryStream(File.ReadAllBytes(symbols)); }
        using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(original), reading);
        var module = assembly.MainModule;

        CheckHolders(module);
        foreach (var (value, _) in held)
        {
            KeepReference(module.GetType(Interop + value + "/movable") ?? throw new Exception($"{value} has no movable form"), value);
            Pin(module.GetType(Interop + "NativeFuncs"), value);
        }
        CopyClassName(module);

        var result = new MemoryStream();
        assembly.Write(result, new WriterParameters
        {
            DeterministicMvid = true, // the same bytes every time
            WriteSymbols = reading.ReadSymbols,
            SymbolWriterProvider = reading.ReadSymbols ? new Embedded() : null,
        });
        return result.ToArray();
    }

    // Symbols go inside the assembly: a .pdb beside it would put its folder's name into the bytes.
    sealed class Embedded : ISymbolWriterProvider
    {
        static readonly EmbeddedPortablePdbWriterProvider provider = new();
        public ISymbolWriter GetSymbolWriter(ModuleDefinition module, string file) => provider.GetSymbolWriter(module, "GodotSharp.pdb");
        public ISymbolWriter GetSymbolWriter(ModuleDefinition module, Stream stream) => throw new NotSupportedException();
    }

    // Another class with an engine value inside would need the same care.
    static void CheckHolders(ModuleDefinition module)
    {
        var found = module.GetAllTypes().Where(type => !type.IsValueType)
            .SelectMany(type => type.Fields.Where(field => !field.IsStatic && field.FieldType.IsValueType && field.FieldType.FullName.StartsWith(Interop + "godot_"))
                .Select(field => $"{field.FieldType.FullName} in {type.FullName}")).Order().ToArray();
        var expected = held.Select(pair => $"{Interop}{pair.Value}/movable in {pair.Holder}").Order().ToArray();
        if (!found.SequenceEqual(expected)) throw new Exception("Engine values are held in other classes: " + string.Join(", ", found.Except(expected).Concat(expected.Except(found))));
    }

    // DangerousSelfRef turned its reference into a bare address and back, and a collection
    // in between is not seen. It returns the reference itself, as Unsafe.As does.
    static void KeepReference(TypeDefinition movable, string value)
    {
        var body = Method(movable, "get_DangerousSelfRef").Body;
        Expect(body, value, OpCodes.Ldarg_0, OpCodes.Call, OpCodes.Call, OpCodes.Ret);
        body.Instructions.RemoveAt(1); body.Instructions.RemoveAt(1);
    }

    // The free call takes the address of a pinned reference, as `fixed` does.
    static void Pin(TypeDefinition functions, string value)
    {
        var method = Method(functions, $"godotsharp_{value["godot_".Length..]}_destroy");
        var body = method.Body;
        Expect(body, value, OpCodes.Ldarg_0, OpCodes.Call, OpCodes.Stloc_0, OpCodes.Ldsflda, OpCodes.Ldfld, OpCodes.Stloc_1, OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Calli, OpCodes.Ret);
        var parameter = method.Parameters.Single().ParameterType;
        if (parameter is not ByReferenceType { ElementType: var element } || element.FullName != Interop + value
            || body.Variables[0].VariableType is not PointerType || ((MethodReference)body.Instructions[1].Operand).Name != "AsPointer")
            throw new Exception($"{method.Name} is not as expected");
        body.Variables[0].VariableType = new PinnedType(parameter);
        body.Instructions.RemoveAt(1);
        body.GetILProcessor().InsertAfter(body.Instructions.Single(step => step.OpCode == OpCodes.Ldloc_0), Instruction.Create(OpCodes.Conv_U));
    }

    // A script's property list gave the engine addresses inside its class names' StringName
    // objects, taken before more objects are made. It gives addresses of copies on the stack.
    static void CopyClassName(ModuleDefinition module)
    {
        var address = module.GetAllTypes().Where(type => type.FullName != Interop + "CustomUnsafe").SelectMany(type => type.Methods).Where(method => method.HasBody)
            .SelectMany(method => method.Body.Instructions.Where(step => step.OpCode == OpCodes.Call && ((MethodReference)step.Operand).Name == "GetUnsafeAddress").Select(step => (method, step))).ToArray();
        if (address.Length == 0) throw new Exception("ScriptManagerBridge.GetPropertyInfoListForType, the expected place where an engine value's address is taken, was not found");
        if (address.Length != 1 || address[0].method.FullName.Split('(')[0] != "System.Void Godot.Bridge.ScriptManagerBridge::GetPropertyInfoListForType")
            throw new Exception("Addresses of engine values are taken in other places: " + string.Join(", ", address.Select(found => found.method.FullName)));
        var (list, take) = address[0];
        var body = list.Body; var il = body.GetILProcessor();
        var self = take.Previous; var field = self.Previous;
        var element = body.Instructions.Single(step => step.OpCode == OpCodes.Callvirt && ((MethodReference)step.Operand).Name == "get_Item");
        if (field.OpCode != OpCodes.Ldflda || self.OpCode != OpCodes.Call || element.Next.OpCode != OpCodes.Stloc_S && element.Next.OpCode != OpCodes.Stloc)
            throw new Exception(list.Name + " is not as expected");
        var movable = ((FieldReference)field.Operand).FieldType;
        var copy = new VariableDefinition(((MethodReference)take.Operand).ReturnType); // godot_string_name*
        var name = new VariableDefinition(movable);
        body.Variables.Add(copy); body.Variables.Add(name);
        body.SimplifyMacros();

        // Each turn of the loop: godot_string_name* copy = stackalloc godot_string_name[1];
        var start = element.Next;
        foreach (var step in new[] { Instruction.Create(OpCodes.Sizeof, movable), Instruction.Create(OpCodes.Conv_U), Instruction.Create(OpCodes.Localloc), Instruction.Create(OpCodes.Stloc, copy) })
        { il.InsertAfter(start, step); start = step; }
        // *copy = className.NativeValue; property.ClassName = copy;
        field.OpCode = OpCodes.Ldfld;
        il.Replace(self, Instruction.Create(OpCodes.Stloc, name));
        foreach (var step in new[] { Instruction.Create(OpCodes.Ldloc, copy), Instruction.Create(OpCodes.Ldloc, name), Instruction.Create(OpCodes.Stobj, movable) })
            il.InsertBefore(take, step);
        il.Replace(take, Instruction.Create(OpCodes.Ldloc, copy));
        body.OptimizeMacros();
    }

    static MethodDefinition Method(TypeDefinition type, string name) =>
        type?.Methods.SingleOrDefault(method => method.Name == name) ?? throw new Exception($"{type?.Name} has no {name}");

    static void Expect(MethodBody body, string value, params OpCode[] codes)
    {
        if (!body.Instructions.Select(step => step.OpCode).SequenceEqual(codes)) throw new Exception($"{body.Method.Name} for {value} is not as expected");
    }
}
