// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public sealed partial class NativeAnimator
{
    // Clip attributes pack the component into the high nibble of a CRC32.
    // Runtime shader property IDs have a separate process-local namespace.
    static readonly uint textureTransformHash = unchecked((uint)U.Animator.StringToHash("_MainTex_ST")) & 0x0fffffff;
    static readonly int textureTransformId = U.Shader.PropertyToID("_MainTex_ST");

    static bool TryTextureTransform(U.Renderer renderer, out U.Vector4 value)
    {
        value = default;
        if (renderer == null) return false;
        if (renderer.propertyBlock?.properties.TryGetValue(textureTransformId, out var property) == true && property is U.Vector4 vector)
        { value = vector; return true; }
        var material = renderer.sharedMaterial;
        if (material == null) return false;
        var scale = material.mainTextureScale;
        var offset = material.mainTextureOffset;
        value = new U.Vector4(scale.x, scale.y, offset.x, offset.y);
        return true;
    }

    static float TextureValue(U.Vector4 value, int component) => component switch
    { 0 => value.x, 1 => value.y, 2 => value.z, _ => value.w };

    // Material color curves (e.g. the star chart's star_right clip on _TintColor):
    // components 4..7 are r,g,b,a of the property whose name hashes to the low bits.
    // Weak: every material an animation ever coloured stayed, with its textures.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<U.Material, Dictionary<uint, int>> colorProperties = new();

    static bool ColorProperty(U.Renderer renderer, uint hash, out int id)
    {
        id = 0;
        var material = renderer?.sharedMaterial;
        if (material == null) return false;
        if (!colorProperties.TryGetValue(material, out var known)) colorProperties.Add(material, known = new());
        if (known.TryGetValue(hash, out id)) return id != 0;
        foreach (var pair in material.properties)
            if (pair.Value is U.Color && (unchecked((uint)U.Animator.StringToHash(U.Shader.NameOf(pair.Key))) & 0x0fffffff) == hash) { id = pair.Key; break; }
        known[hash] = id;
        return id != 0;
    }

    sealed partial class Curves
    {
        readonly Dictionary<U.Renderer, U.Vector4> textureSamples = new();
        readonly U.MaterialPropertyBlock textureBlock = new();
        readonly Dictionary<(U.Renderer, int), U.Color> colorSamples = new();

        static bool ColorComponent(Binding binding, out int channel)
        {
            uint attribute = unchecked((uint)binding.Attribute);
            channel = (int)(attribute >> 28) - 4;
            return binding.Type is 23 or 137 && binding.CustomType == 22 && !binding.PPtr && channel is >= 0 and < 4;
        }

        bool QueueColor(U.Transform transform, Binding binding, float value, float weight)
        {
            if (!ColorComponent(binding, out int channel)) return false;
            var renderer = transform.GetComponent<U.Renderer>();
            if (weight <= 0 || !ColorProperty(renderer, unchecked((uint)binding.Attribute) & 0x0fffffff, out int id)) return true;
            if (!colorSamples.TryGetValue((renderer, id), out var color))
                color = renderer.propertyBlock?.properties.TryGetValue(id, out var live) == true && live is U.Color blockColor ? blockColor
                    : renderer.sharedMaterial.properties.TryGetValue(id, out var shared) && shared is U.Color materialColor ? materialColor : default;
            color[channel] = U.Mathf.Lerp(color[channel], value, weight);
            colorSamples[(renderer, id)] = color;
            return true;
        }

        static bool TextureComponent(Binding binding, out int component)
        {
            uint attribute = unchecked((uint)binding.Attribute);
            component = (int)(attribute >> 28);
            return binding.Type is 23 or 137 && binding.CustomType == 22 && !binding.PPtr &&
                component < 4 && (attribute & 0x0fffffff) == textureTransformHash;
        }

        void QueueTexture(U.Transform transform, Binding binding, float value, float weight)
        {
            if (weight <= 0 || !TextureComponent(binding, out int component)) return;
            var renderer = transform.GetComponent<U.Renderer>();
            if (renderer == null) return;
            if (!textureSamples.TryGetValue(renderer, out var vector) && !TryTextureTransform(renderer, out vector)) return;
            float blended = U.Mathf.Lerp(TextureValue(vector, component), value, weight);
            switch (component)
            {
                case 0: vector.x = blended; break;
                case 1: vector.y = blended; break;
                case 2: vector.z = blended; break;
                case 3: vector.w = blended; break;
            }
            textureSamples[renderer] = vector;
        }

        void FlushTextures()
        {
            try
            {
                foreach (var pair in colorSamples)
                {
                    var renderer = pair.Key.Item1;
                    if (renderer == null) continue;
                    renderer.GetPropertyBlock(textureBlock);
                    textureBlock.SetColor(pair.Key.Item2, pair.Value);
                    renderer.SetPropertyBlock(textureBlock);
                    textureBlock.Clear();
                }
                foreach (var pair in textureSamples)
                {
                    if (pair.Key == null) continue;
                    // Sampled components merge once per renderer with the live
                    // block, retaining alpha and unrelated script overrides.
                    pair.Key.GetPropertyBlock(textureBlock);
                    textureBlock.SetVector(textureTransformId, pair.Value);
                    pair.Key.SetPropertyBlock(textureBlock);
                }
            }
            finally
            {
                textureSamples.Clear();
                colorSamples.Clear();
                textureBlock.Clear();
            }
        }
    }
}
