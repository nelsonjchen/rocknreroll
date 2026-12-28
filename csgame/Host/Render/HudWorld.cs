// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// HUD and preview cameras draw from their own scenario. Every 3D camera that
/// shared the level's scenario culled the whole level each frame although its
/// layers hold only the HUD Prince, the item previews or UI (Godot filters
/// layers after the frustum query). A camera moves to this world when none of
/// its layers is drawn by a camera that stays in the level's world (the world
/// camera, rendering the main game texture, and any camera sharing a layer with
/// one that stays); the renderers on its layers move with it. Scenes without a
/// main game texture keep everything in the level's world. `--no-hud-world`
/// (debug/test) keeps one world; `--verify-hud-world` logs any renderer whose
/// scenario does not match its layer's cameras.
sealed class HudWorld
{
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-hud-world") < 0;
    public static readonly bool Verify = Array.IndexOf(LaunchArgs.Get(), "--verify-hud-world") >= 0;
    public readonly World3D World = new();
    readonly Rid scenario;
    int hudLayers;
    /// Bumped whenever the HUD layers change: every draw is routed again.
    public int Version { get; private set; }
    public HudWorld() { scenario = World.Scenario; }

    public void Route(List<U.Camera> cameras, U.RenderTexture worldTarget)
    {
        int layers = 0;
        if (Enabled && worldTarget != null)
        {
            int main = 0;
            foreach (var camera in cameras)
                if (camera && camera.isActiveAndEnabled && camera.targetTexture == worldTarget) main |= camera.cullingMask;
            if (main != 0)
            {
                // Grow the level's layers until no remaining camera shares one with them.
                while (true)
                {
                    int grown = main, hud = 0;
                    foreach (var camera in cameras)
                    {
                        if (!camera || !camera.isActiveAndEnabled || camera.targetTexture == worldTarget) continue;
                        int mask = camera.cullingMask;
                        if (mask == 0) continue;
                        if ((mask & main) == 0) hud |= mask; else grown |= mask;
                    }
                    if (grown == main) { layers = hud & ~main; break; }
                    main = grown;
                }
            }
        }
        if (layers != hudLayers)
        {
            hudLayers = layers; Version++;
            if (U.FrameProfile.Enabled || Verify)
            {
                var names = new List<string>();
                for (int i = 0; i < 32; i++) if ((layers & (1 << i)) != 0) names.Add(U.LayerMask.LayerToName(i));
                GD.Print($"[hud-world] HUD layers now: {string.Join(",", names)} (frame {Engine.GetProcessFrames()})");
            }
        }
    }

    /// The camera draws only HUD layers: it renders this world.
    public bool Owns(U.Camera camera, U.RenderTexture worldTarget) =>
        hudLayers != 0 && camera.targetTexture != worldTarget && camera.cullingMask != 0 && (camera.cullingMask & ~hudLayers) == 0;
    public Rid For(int layer, Rid level) => (hudLayers & (1 << (layer & 31))) != 0 ? scenario : level;
}
