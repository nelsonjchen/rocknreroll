using System;
using System.Runtime.CompilerServices;

namespace KatamariReroll.Host;

/// Saves, settings and the importers use reflection-based System.Text.Json.
/// Exported apps switch it off, and Godot's .NET host doesn't apply the
/// runtimeconfig switch (JsonSerializerIsReflectionEnabledByDefault in the
/// csproj), so set it before anything serializes.
static class JsonReflection
{
    [ModuleInitializer]
    internal static void Enable() => AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", true);
}
