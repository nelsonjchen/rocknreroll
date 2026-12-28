// SPDX-License-Identifier: MIT
using System;

namespace KatamariReroll.Host.Render;

/// Render-submit trims (default on; `--no-render-trim`, debug/test, turns them
/// all off for A/B):
/// - camera-image blits nobody reads are not rendered (TargetSkip: MainScreen,
///   GameManager's TV copy, which MAS1's TV never samples);
/// - the camera flush sets Godot node properties only when they change and
///   hides only the views it does not submit, instead of hiding every view and
///   showing it again each frame (NativeRenderHost).
static class RenderTrim
{
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-render-trim") < 0;
}
