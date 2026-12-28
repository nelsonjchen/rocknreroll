using System;
using System.Collections.Generic;
using UnityEngine;

namespace KatamariReroll.Host;

public static class PropMaterialLookup
{
    public static bool TryFind(Dictionary<string, Material> materials, string scope, string name, out Material material) =>
        TryFind(materials, scope, default, name, trimKey: false, out material);

    public static bool TryFindBase(Dictionary<string, Material> materials, string scope, string name, out Material material)
    {
        // Keep the retail normalization order. In particular, when the
        // scope is empty the trim also removes leading spaces in the name.
        var stem = name.AsSpan(0, name.Length);
        if (name.StartsWith("Simple")) stem = stem[6..];
        else if (name.StartsWith("Transparent")) stem = stem[11..];
        else if (name.StartsWith("Get")) stem = stem[3..];
        else if (name.StartsWith("Hole")) stem = stem[4..];
        int scopeSuffix = scope.AsSpan().IndexOf('(');
        if (scopeSuffix >= 0)
            return materials.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(scope.AsSpan(0, scopeSuffix).Trim(' '), out material);
        int suffix = stem.IndexOf('(');
        if (suffix >= 0) stem = stem[..suffix];
        return TryFind(materials, scope, default, stem, trimKey: true, out material);
    }

    public static bool TryFindVariant(Dictionary<string, Material> materials, string scope, string variant,
        string name, bool trimName, out Material material)
    {
        var stem = name.AsSpan(0, name.Length);
        int suffix = stem.IndexOf('(');
        if (suffix >= 0) stem = stem[..suffix];
        if (trimName) stem = stem.Trim(' ');
        return TryFind(materials, scope, variant, stem, trimKey: !trimName, out material);
    }

    static bool TryFind(Dictionary<string, Material> materials, ReadOnlySpan<char> scope, ReadOnlySpan<char> variant,
        ReadOnlySpan<char> name, bool trimKey, out Material material)
    {
        var lookup = materials.GetAlternateLookup<ReadOnlySpan<char>>();
        if (scope.IsEmpty && variant.IsEmpty)
            return lookup.TryGetValue(trimKey ? name.Trim(' ') : name, out material);

        int length = scope.Length + variant.Length + name.Length;
        Span<char> buffer = length <= 256 ? stackalloc char[length] : new char[length];
        scope.CopyTo(buffer);
        variant.CopyTo(buffer[scope.Length..]);
        name.CopyTo(buffer[(scope.Length + variant.Length)..]);
        ReadOnlySpan<char> key = buffer;
        return lookup.TryGetValue(trimKey ? key.Trim(' ') : key, out material);
    }

    public static bool TryReadCategory(string name, out short category)
    {
        var value = name.AsSpan(0, name.Length);
        Span<Range> parts = stackalloc Range[4];
        int count = value.Split(parts, '_');
        category = count < 2 ? (short)0 : (short)int.Parse(value[parts[..count][2]]);
        return count >= 2;
    }
}
