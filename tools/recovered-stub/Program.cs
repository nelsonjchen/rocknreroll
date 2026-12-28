// recovered-stub: cut the metadata-only Recovered.dll down to the names the
// split host uses, so public builds can compile the host without REROLL.
//
//   recovered-stub --host <split KatamariReroll.dll> --reference <metadata-only Recovered.dll>
//       --sources <host source folder> --search <dir> [--search <dir> ...]
//       --out <Recovered.dll> --listing <Recovered.api.txt>
//
// Kept: every Recovered type and member the host's IL names, and what C#
// needs to bind those names the same way: declaring and base types, all
// interfaces, enum values, constants, struct fields, delegate members, and
// the virtual members of Recovered bases and interfaces the host derives
// from. `nameof(Type.Member)` leaves no IL, so the host's sources are
// scanned for it. Custom attributes are kept only when they come from the .NET
// libraries (Flags, params, extension, ref safety, InternalsVisibleTo...).
// No code is kept: method bodies are dropped.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

var options = new Dictionary<string, List<string>>();
for (int i = 0; i < args.Length; i += 2)
{
    if (!args[i].StartsWith("--") || i + 1 >= args.Length) { Console.Error.WriteLine($"bad argument {args[i]}"); return 2; }
    var key = args[i][2..];
    if (!options.TryGetValue(key, out var list)) options[key] = list = new List<string>();
    list.Add(args[i + 1]);
}
string One(string key) => options.TryGetValue(key, out var v) ? v.Last() : throw new ArgumentException($"--{key} is required");

var resolver = new StubResolver();
foreach (var dir in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(dir);
resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(One("reference"))));
resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(One("host"))));
foreach (var dir in options.GetValueOrDefault("search") ?? new()) resolver.AddSearchDirectory(dir);
var read = new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate };

var recovered = ModuleDefinition.ReadModule(One("reference"), read);
resolver.Register(recovered.Assembly); // resolve into the module being pruned
var host = ModuleDefinition.ReadModule(One("host"), read);
if (recovered.Assembly.Name.Name != "Recovered") throw new InvalidDataException("--reference is not Recovered.dll");

var keptTypes = new HashSet<TypeDefinition>();
var keptMembers = new HashSet<IMemberDefinition>();
var queue = new Queue<object>();

bool Ours(TypeDefinition type) => type != null && type.Module == recovered;

TypeDefinition Resolve(TypeReference type)
{
    while (type is TypeSpecification spec) type = spec.ElementType;
    if (type == null || type.IsGenericParameter) return null;
    try { return type.Resolve(); } catch (AssemblyResolutionException) { return null; }
}

void KeepTypeRef(TypeReference type)
{
    if (type == null) return;
    if (type is GenericInstanceType generic) foreach (var a in generic.GenericArguments) KeepTypeRef(a);
    if (type is IModifierType modified) { KeepTypeRef(modified.ModifierType); KeepTypeRef(modified.ElementType); return; }
    if (type is FunctionPointerType pointer)
    {
        KeepTypeRef(pointer.ReturnType);
        foreach (var p in pointer.Parameters) KeepTypeRef(p.ParameterType);
        return;
    }
    if (type is TypeSpecification spec) { KeepTypeRef(spec.ElementType); return; }
    var definition = Resolve(type);
    if (Ours(definition)) KeepType(definition);
}

void KeepType(TypeDefinition type)
{
    if (type == null || !Ours(type) || !keptTypes.Add(type)) return;
    queue.Enqueue(type);
}

void KeepMember(IMemberDefinition member)
{
    if (member == null || !Ours(member.DeclaringType) || !keptMembers.Add(member)) return;
    KeepType(member.DeclaringType);
    queue.Enqueue(member);
}

void KeepMemberRef(MemberReference reference)
{
    switch (reference)
    {
        case MethodReference method:
            KeepTypeRef(method.DeclaringType);
            if (method is GenericInstanceMethod gim) foreach (var a in gim.GenericArguments) KeepTypeRef(a);
            MethodDefinition md = null;
            try { md = method.Resolve(); } catch (AssemblyResolutionException) { }
            KeepMember(md);
            break;
        case FieldReference field:
            KeepTypeRef(field.DeclaringType);
            FieldDefinition fd = null;
            try { fd = field.Resolve(); } catch (AssemblyResolutionException) { }
            KeepMember(fd);
            break;
        case TypeReference type:
            KeepTypeRef(type);
            break;
    }
}

bool LibraryAttribute(CustomAttribute attribute)
{
    var scope = attribute.AttributeType.Scope;
    var name = scope switch { AssemblyNameReference a => a.Name, ModuleDefinition m => m.Assembly.Name.Name, _ => "" };
    return name == "System.Runtime" || name == "netstandard" || name == "mscorlib" || name.StartsWith("System.");
}

void KeepAttributes(ICustomAttributeProvider provider)
{
    if (!provider.HasCustomAttributes) return;
    foreach (var attribute in provider.CustomAttributes.Where(LibraryAttribute))
    {
        KeepTypeRef(attribute.AttributeType);
        foreach (var argument in attribute.ConstructorArguments) KeepTypeRef(argument.Type);
    }
}

void KeepGenericParameters(IGenericParameterProvider provider)
{
    foreach (var parameter in provider.GenericParameters)
        foreach (var constraint in parameter.Constraints) KeepTypeRef(constraint.ConstraintType);
}

// --- Seeds: every Recovered name in the host's IL ---------------------------

foreach (var type in host.GetTypeReferences()) KeepTypeRef(type);
foreach (var member in host.GetMemberReferences()) KeepMemberRef(member);
foreach (var type in host.GetTypes())
{
    // Host types that derive from or implement Recovered types must still
    // compile their overrides and implementations.
    for (var b = Resolve(type.BaseType); b != null; b = Resolve(b.BaseType))
        if (Ours(b))
            foreach (var m in b.Methods.Where(m => m.IsVirtual)) KeepMember(m);
    foreach (var i in type.Interfaces)
        if (Resolve(i.InterfaceType) is { } it && Ours(it))
            foreach (var m in it.Methods) KeepMember(m);
    // Generic instantiations and member signatures inside the host's own
    // method bodies are covered by the references above.
    foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var instruction in method.Body.Instructions)
            if (instruction.Operand is MemberReference operand && operand is not IMemberDefinition) KeepMemberRef(operand);
}

// nameof(Type.Member) in the host's sources: keep every member of that name
// on the Recovered types named Type.
var byName = recovered.GetTypes().GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.ToList());
var nameofPattern = new System.Text.RegularExpressions.Regex(@"nameof\(([A-Za-z_][A-Za-z0-9_.]*)\.([A-Za-z_][A-Za-z0-9_]*)\)");
foreach (var file in Directory.EnumerateFiles(One("sources"), "*.cs", SearchOption.AllDirectories))
{
    if (file.Contains($"{Path.DirectorySeparatorChar}.godot{Path.DirectorySeparatorChar}")) continue;
    foreach (System.Text.RegularExpressions.Match match in nameofPattern.Matches(File.ReadAllText(file)))
    {
        var typeName = match.Groups[1].Value.Split('.').Last();
        var member = match.Groups[2].Value;
        if (!byName.TryGetValue(typeName, out var types)) continue;
        foreach (var type in types)
        {
            foreach (var m in type.Methods.Where(m => m.Name == member)) KeepMember(m);
            foreach (var f in type.Fields.Where(f => f.Name == member)) KeepMember(f);
            foreach (var p in type.Properties.Where(p => p.Name == member)) KeepMember(p);
            foreach (var e in type.Events.Where(e => e.Name == member)) KeepMember(e);
            foreach (var n in type.NestedTypes.Where(n => n.Name == member)) KeepType(n);
        }
    }
}

// --- Closure ----------------------------------------------------------------

while (queue.Count > 0)
{
    switch (queue.Dequeue())
    {
        case TypeDefinition type:
            if (type.DeclaringType != null) KeepType(type.DeclaringType);
            KeepTypeRef(type.BaseType);
            foreach (var i in type.Interfaces) KeepTypeRef(i.InterfaceType);
            KeepGenericParameters(type);
            KeepAttributes(type);
            bool isDelegate = type.BaseType?.FullName == "System.MulticastDelegate";
            foreach (var field in type.Fields)
                if (type.IsEnum || field.HasConstant && !field.IsPrivate || type.IsValueType && !field.IsStatic)
                    KeepMember(field);
            if (isDelegate) foreach (var method in type.Methods) KeepMember(method);
            // An interface's members are all needed by anything implementing it.
            if (type.IsInterface && type.Methods.Any(keptMembers.Contains))
                foreach (var method in type.Methods) KeepMember(method);
            break;
        case FieldDefinition field:
            KeepTypeRef(field.FieldType);
            KeepAttributes(field);
            break;
        case MethodDefinition method:
            KeepTypeRef(method.ReturnType);
            KeepAttributes(method);
            KeepAttributes(method.MethodReturnType);
            KeepGenericParameters(method);
            foreach (var p in method.Parameters) { KeepTypeRef(p.ParameterType); KeepAttributes(p); }
            foreach (var o in method.Overrides) KeepMemberRef(o);
            // An accessor keeps its property or event and all its accessors.
            foreach (var property in method.DeclaringType.Properties)
                if (property.GetMethod == method || property.SetMethod == method) KeepMember(property);
            foreach (var e in method.DeclaringType.Events)
                if (e.AddMethod == method || e.RemoveMethod == method || e.InvokeMethod == method) KeepMember(e);
            break;
        case PropertyDefinition property:
            KeepTypeRef(property.PropertyType);
            KeepAttributes(property);
            if (property.GetMethod != null) KeepMember(property.GetMethod);
            if (property.SetMethod != null) KeepMember(property.SetMethod);
            break;
        case EventDefinition e:
            KeepTypeRef(e.EventType);
            KeepAttributes(e);
            if (e.AddMethod != null) KeepMember(e.AddMethod);
            if (e.RemoveMethod != null) KeepMember(e.RemoveMethod);
            break;
    }
}
KeepAttributes(recovered.Assembly);
KeepAttributes(recovered);

// --- Prune ------------------------------------------------------------------

int typesBefore = recovered.GetTypes().Count(), membersBefore = 0, membersAfter = 0;
void Prune(Mono.Collections.Generic.Collection<TypeDefinition> types)
{
    for (int i = types.Count - 1; i >= 0; i--)
    {
        var type = types[i];
        if (type.Name == "<Module>") continue;
        if (!keptTypes.Contains(type)) { types.RemoveAt(i); continue; }
        Prune(type.NestedTypes);
        membersBefore += type.Methods.Count + type.Fields.Count + type.Properties.Count + type.Events.Count;
        RemoveUnkept(type.Methods);
        RemoveUnkept(type.Fields);
        RemoveUnkept(type.Properties);
        RemoveUnkept(type.Events);
        membersAfter += type.Methods.Count + type.Fields.Count + type.Properties.Count + type.Events.Count;
        StripAttributes(type);
        foreach (var m in type.Methods)
        {
            StripAttributes(m);
            StripAttributes(m.MethodReturnType);
            foreach (var p in m.Parameters) StripAttributes(p);
            foreach (var g in m.GenericParameters) StripAttributes(g);
            // Overrides that name removed members would not resolve.
            for (int o = m.Overrides.Count - 1; o >= 0; o--)
                if (m.Overrides[o].Resolve() is { } target && Ours(target.DeclaringType) && !keptMembers.Contains(target))
                    m.Overrides.RemoveAt(o);
            if (m.HasBody)
            {
                // No code: every body is `throw null`.
                var body = new MethodBody(m);
                var il = body.GetILProcessor();
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Throw);
                m.Body = body;
            }
        }
        foreach (var f in type.Fields) StripAttributes(f);
        foreach (var p in type.Properties) StripAttributes(p);
        foreach (var e in type.Events) StripAttributes(e);
        foreach (var g in type.GenericParameters) StripAttributes(g);
        // Interfaces whose implementation was cut stay declared: C# only
        // needs the conversion, and this assembly never runs.
    }
}
void RemoveUnkept<T>(Mono.Collections.Generic.Collection<T> members) where T : IMemberDefinition
{
    for (int i = members.Count - 1; i >= 0; i--)
        if (!keptMembers.Contains(members[i])) members.RemoveAt(i);
}
void StripAttributes(ICustomAttributeProvider provider)
{
    if (!provider.HasCustomAttributes) return;
    for (int i = provider.CustomAttributes.Count - 1; i >= 0; i--)
        if (!LibraryAttribute(provider.CustomAttributes[i])) provider.CustomAttributes.RemoveAt(i);
}
Prune(recovered.Types);
StripAttributes(recovered.Assembly);
StripAttributes(recovered);
recovered.Resources.Clear();

var output = Path.GetFullPath(One("out"));
Directory.CreateDirectory(Path.GetDirectoryName(output));
recovered.Write(output + ".tmp", new WriterParameters { DeterministicMvid = true });
File.Move(output + ".tmp", output, true);

// --- Listing: the stub's whole surface, for review --------------------------

var lines = new List<string>
{
    "# Names-only Recovered reference (tools/recovered-stub). Generated; do not edit.",
    $"# {keptTypes.Count} of {typesBefore} types, {membersAfter} of {membersBefore} members of kept types.",
};
foreach (var type in recovered.GetTypes().Where(t => t.Name != "<Module>").OrderBy(t => t.FullName, StringComparer.Ordinal))
{
    var bases = new List<string>();
    if (type.BaseType != null) bases.Add(type.BaseType.FullName);
    bases.AddRange(type.Interfaces.Select(i => i.InterfaceType.FullName));
    lines.Add($"{Kind(type)} {type.FullName}{(bases.Count > 0 ? " : " + string.Join(", ", bases) : "")}");
    foreach (var f in type.Fields.OrderBy(f => f.Name, StringComparer.Ordinal))
        lines.Add($"  field {f.FieldType.FullName} {f.Name}{(f.HasConstant ? " = " + Constant(f.Constant) : "")}");
    foreach (var p in type.Properties.OrderBy(p => p.FullName, StringComparer.Ordinal))
        lines.Add($"  property {p.FullName}");
    foreach (var e in type.Events.OrderBy(e => e.FullName, StringComparer.Ordinal))
        lines.Add($"  event {e.FullName}");
    foreach (var m in type.Methods.Where(m => !m.IsGetter && !m.IsSetter && !m.IsAddOn && !m.IsRemoveOn).OrderBy(m => m.FullName, StringComparer.Ordinal))
        lines.Add($"  method {m.FullName}");
}
File.WriteAllText(One("listing"), string.Join("\n", lines) + "\n");
Console.WriteLine($"wrote {output}: {keptTypes.Count} of {typesBefore} types, {membersAfter} of {membersBefore} members");
return 0;

static string Kind(TypeDefinition t) => t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct"
    : t.BaseType?.FullName == "System.MulticastDelegate" ? "delegate" : "class";
static string Constant(object value) => value switch
{
    null => "null",
    string s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"",
    float f => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
    double d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
    bool b => b ? "true" : "false",
    _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
};

sealed class StubResolver : DefaultAssemblyResolver
{
    public void Register(AssemblyDefinition assembly) => RegisterAssembly(assembly);
}
