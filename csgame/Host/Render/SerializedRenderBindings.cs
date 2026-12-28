// SPDX-License-Identifier: MIT
using System;
using System.Text.Json;
using U = UnityEngine;

namespace KatamariReroll.Data;

// Render-specific extension of the loader, kept with the rendering code. Exact
// object identity recovers provenance from existing contexts; PPtr ids alone do
// not identify a serialized file. This setup-time search never scans retail data.
public sealed partial class UnityLoader
{
    void BindParticleReferences(U.ParticleSystem system,LoadContext context)
    {
        if(system.source is not JsonElement source || !source.TryGetProperty("SubModule",out var module)
            || !module.TryGetProperty("enabled",out var enabled) || !enabled.GetBoolean()
            || !module.TryGetProperty("subEmitters",out var entries))return;
        system.m_SubEmitters=new U.ParticleSystem.SubEmitterBinding[entries.GetArrayLength()];
        int i=0;
        foreach(var entry in entries.EnumerateArray())
            system.m_SubEmitters[i++]=new U.ParticleSystem.SubEmitterBinding {
                emitter=Resolve(context,entry.GetProperty("emitter")) as U.ParticleSystem,
                type=entry.GetProperty("type").GetInt32(),properties=entry.GetProperty("properties").GetInt32()};
    }
    internal float RenderFontLineRatio(U.Font font)
    {
        foreach (var context in assetContexts.Values)
            foreach (var pair in context.Living())
                if (ReferenceEquals(pair.Value, font) && context.File.Objects.TryGetValue(pair.Key, out var record))
                {
                    var data = SerializedFileData.Data(record);
                    if (data.TryGetProperty("m_LineSpacing", out var spacing) && data.TryGetProperty("m_FontSize", out var size) && size.GetSingle() > 0)
                        return spacing.GetSingle() / size.GetSingle();
                    return 0;
                }
        return 0;
    }
    internal Func<JsonElement, U.Object> RenderReferenceResolver(U.Object asset)
    {
        LoadContext owner = null;
        foreach (var context in assetContexts.Values)
        {
            foreach (var pair in context.Living())
                if (ReferenceEquals(pair.Value, asset)) { owner = context; break; }
            if (owner != null) break;
        }
        // Resolve may populate the dictionaries: do it only after enumeration ends.
        return owner == null ? null : reference => Resolve(owner, reference);
    }
}
