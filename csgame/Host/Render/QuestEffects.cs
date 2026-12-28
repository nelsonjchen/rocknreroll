// SPDX-License-Identifier: MIT
using Godot;

namespace KatamariReroll.Host.Render;

/// The Quest 2 trades presentation extras for frame time: the game is drawn
/// twice (one view per eye), on a phone GPU. On the Quest the camera MSAA and
/// the PS2-style per-pixel ground shadow are off (REROLL's own shadow quad is
/// drawn instead). The size-up blur trail stays: it is part of the game's feel. Ambient occlusion and depth of field
/// already skip the Compatibility renderer and VR. `--full-effects` (test,
/// via user://launch-args) keeps them all, for A/B timing; `--quest-effects` (test)
/// applies the Quest's reductions elsewhere, for profiling on the desktop.
static class QuestEffects
{
    public static readonly bool Reduced = (OS.HasFeature("quest") || System.Array.IndexOf(LaunchArgs.Get(), "--quest-effects") >= 0)
        && System.Array.IndexOf(LaunchArgs.Get(), "--full-effects") < 0;
}
