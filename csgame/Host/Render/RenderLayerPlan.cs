// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Native masks have 32 bits, including the 12 hidden by Godot's editor.
// Assign bits to camera audiences, rather than spending a bit on every Unity
// layer plus every canvas plane. Objects may belong to several audiences.
// A camera plane belongs only to its owner, even for identical source masks.
internal sealed class RenderLayerPlan
{
    readonly uint[] world = new uint[32];
    readonly Dictionary<U.Camera, uint> cameras = new();
    readonly HashSet<U.Camera> canvasCameras = new();
    readonly record struct Audience(U.Camera Owner, int SharedLayers);
    readonly List<(U.Camera Camera, int Layers, Audience Audience)> requests = new();
    Dictionary<Audience, uint> activeAudiences = new(), nextAudiences = new();

    internal void Build(List<U.Camera> activeCameras, List<U.Canvas> passes)
    {
        Array.Clear(world); cameras.Clear(); canvasCameras.Clear(); requests.Clear(); nextAudiences.Clear();
        foreach (var pass in passes)
        {
            var root = pass.rootCanvas;
            if (root.renderMode == U.RenderMode.ScreenSpaceCamera && root.worldCamera)
                canvasCameras.Add(root.worldCamera);
        }
        uint used = 0;
        foreach (var camera in activeCameras)
        {
            if (!camera || !camera.isActiveAndEnabled || camera.rect.width <= 0 || camera.rect.height <= 0) continue;
            // A camera with its own full-screen pass (canvas plane, ambient occlusion) needs a bit only it draws.
            bool plane = canvasCameras.Contains(camera) || AmbientOcclusion.Wanted(camera);
            int layers = camera.cullingMask;
            if (layers == 0 && !plane) continue;
            var audience = plane ? new Audience(camera, 0) : new Audience(null, layers);
            requests.Add((camera, layers, audience));
            if (activeAudiences.TryGetValue(audience, out uint bit) && nextAudiences.TryAdd(audience, bit))
                used |= bit;
        }

        // Reserve the surviving audiences first. A preview camera that joins
        // the frame can take a spare bit without changing other draws' masks.
        foreach (var (camera, layers, audience) in requests)
        {
            if (!nextAudiences.TryGetValue(audience, out uint bit))
            {
                if (used == uint.MaxValue)
                    throw new InvalidOperationException("More than 32 distinct active camera audiences; partitioned worlds required");
                bit = ~used & unchecked(used + 1);
                used |= bit;
                nextAudiences.Add(audience, bit);
            }
            cameras[camera] = bit;
            for (int layer = 0; layer < 32; layer++)
                if (((uint)layers & (1u << layer)) != 0) world[layer] |= bit;
        }
        (activeAudiences, nextAudiences) = (nextAudiences, activeAudiences);
    }

    internal uint Layer(int unityLayer) => world[unityLayer];
    internal uint Camera(U.Camera camera) => cameras.TryGetValue(camera, out var bit) ? bit : 0;
}
