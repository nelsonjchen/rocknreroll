using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in checks for renderer-owned property copies used by fading and animation.
public partial class RendererPropertyBlockContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool value, string message)
            {
                checks++;
                if (!value) throw new Exception(message);
            }
            var first = new U.GameObject("first property block").AddComponent<U.MeshRenderer>();
            var second = new U.GameObject("second property block").AddComponent<U.SkinnedMeshRenderer>();
            var source = new U.MaterialPropertyBlock();
            var readback = new U.MaterialPropertyBlock();
            source.SetFloat("_AlphaRatio", .25f);
            source.SetVector("_MainTex_ST", new U.Vector4(1, 2, 3, 4));
            first.SetPropertyBlock(source);
            second.SetPropertyBlock(source);
            source.SetFloat("_AlphaRatio", .75f);
            first.GetPropertyBlock(readback);
            Check(readback.GetFloat("_AlphaRatio") == .25f, "Publication copies caller values");
            readback.Clear();
            first.GetPropertyBlock(readback);
            Check(readback.GetVector("_MainTex_ST").Equals(new U.Vector4(1, 2, 3, 4)), "Readback owns its copy");
            first.SetPropertyBlock(source);
            first.GetPropertyBlock(readback);
            Check(readback.GetFloat("_AlphaRatio") == .75f, "Repeated publication replaces values");
            second.GetPropertyBlock(readback);
            Check(readback.GetFloat("_AlphaRatio") == .25f, "Renderer copies remain independent");
            source.Clear();
            source.SetColor("_Color", U.Color.green);
            first.SetPropertyBlock(source);
            first.GetPropertyBlock(readback);
            Check(readback.GetFloat("_AlphaRatio") == 0 && readback.GetColor("_Color").Equals(U.Color.green), "Replacement removes stale keys");
            first.SetPropertyBlock(first.propertyBlock);
            first.GetPropertyBlock(readback);
            Check(readback.GetColor("_Color").Equals(U.Color.green), "Internal self-source retains values");
            first.SetPropertyBlock(null);
            first.GetPropertyBlock(readback);
            Check(first.propertyBlock == null && readback.isEmpty, "Null removes overrides and clears readback");
            first.SetPropertyBlock(source);
            first.SetPropertyBlock(new U.MaterialPropertyBlock());
            Check(first.propertyBlock == null, "Empty block removes overrides");
            // Source boxes and dictionary capacity are warm before measuring.
            source.SetFloat("_AlphaRatio", .5f);
            for (int i = 0; i < 512; i++) first.SetPropertyBlock(source);
            int version = first.version;
            long begin = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4096; i++) first.SetPropertyBlock(source);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - begin;
            Check(allocated == 0, "Warm repeated publication allocated " + allocated + " bytes");
            Check(first.version == unchecked(version + 4096), "Every publication increments renderer version");
            first.GetPropertyBlock(readback);
            Check(readback.GetFloat("_AlphaRatio") == .5f && readback.GetColor("_Color").Equals(U.Color.green), "Warm copies retain mixed values");
            U.Object.DestroyImmediate(first.gameObject);
            U.Object.DestroyImmediate(second.gameObject);
            GD.Print($"RENDERER_PROPERTY_BLOCK_CONTRACT_PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
