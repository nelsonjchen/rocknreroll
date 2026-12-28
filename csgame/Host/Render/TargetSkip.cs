// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Render targets nobody looks at this frame are not rendered. REROLL's cameras
/// keep drawing into some render textures every frame although nothing shows
/// them most of the time (the HUD's collected-prop and result-prop previews).
/// A target is skipped for a frame when:
/// - only canvases ever read it (no material, particle, sprite, line, blit or
///   script read: RenderTexture.hostOtherUse), and no canvas drew it this frame
///   (hostCanvasFrame), decided after every canvas has drawn (FramePreDraw);
/// - every camera that rendered into it this frame clears it fully (colour or
///   skybox) and has no image effect that keeps history, so its next render
///   is the same as if every frame had been rendered.
/// A camera-image blit (`Graphics.Blit(null, dest)` in a camera callback, such
/// as GameManager.OnPostRender's TV copy into MainScreen) counts as a producer
/// that clears fully: the copy replaces the whole target from the camera's
/// latest image, so it keeps no history either. In MAS1 the TV samples the game
/// camera's own target, so MainScreen is written every frame and never read.
/// The frame a canvas draws it again, its cameras render as usual, so what is
/// shown is unchanged. `--no-target-skip` (debug/test) renders every target;
/// `--verify-target-skip` renders them all too and logs what would be skipped.
static class TargetSkip
{
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-target-skip") < 0;
    public static readonly bool Verify = Array.IndexOf(LaunchArgs.Get(), "--verify-target-skip") >= 0;
    /// Targets skipped since the last profile report (frames x targets).
    public static int Skipped;

    /// The frame the canvases last drew in. Godot draws them after every node's process callback; before that, everything
    /// looks unseen, and a new target that is then not rendered shows the graphics card's old memory.
    internal static ulong CanvasesDrawn = ulong.MaxValue;
    /// A canvas drew this texture this frame; `page`: the render texture that canvas is itself drawn into, if any.
    public static void Shown(U.Texture texture, U.RenderTexture page = null)
    {
        if (page != null && texture is U.RenderTexture shown && !ReferenceEquals(shown, page)) (U.RenderHost.Current as NativeRenderHost)?.RenderBeforePages(shown);
        if (texture is U.RenderTexture target) { target.hostCanvasFrame = Engine.GetProcessFrames(); if (target.hostBlitSkipped) LateReader(target); }
    }
    /// Something other than a canvas reads this texture: never skip it.
    public static void Sampled(U.Texture texture)
    {
        if (texture is U.RenderTexture target) { target.hostOtherUse = true; if (target.hostBlitSkipped) LateReader(target); }
    }
    /// A reader turned up for a blit target whose last copy was skipped. While
    /// the copies continue this frame's copy renders (the rule below); if they
    /// had stopped, the reader would see an older image. Not seen in REROLL's
    /// scenes; logged so a run that hits it is noticed.
    static void LateReader(U.RenderTexture target)
    {
        target.hostBlitSkipped = false;
        if (target.hostBlitFrame + 1 < Engine.GetProcessFrames()) GD.PushWarning($"[target-skip] {target.name} read after its last blit was skipped (frame {target.hostBlitFrame})");
    }

    /// One frame's render-target producers, filled while the host flushes cameras.
    public sealed class Frame
    {
        readonly Dictionary<U.RenderTexture, List<SubViewport>> producers = new();
        readonly HashSet<U.RenderTexture> unsafeTargets = new();
        readonly List<U.RenderTexture> used = new();
        readonly Dictionary<U.RenderTexture, SubViewport> outputs = new();
        public void Begin()
        {
            foreach (var list in producers.Values) list.Clear();
            unsafeTargets.Clear(); used.Clear();
        }
        /// `viewport` renders `camera` into `target` this frame (`twin`: its right eye, if any).
        public void Add(U.RenderTexture target, SubViewport output, U.Camera camera, SubViewport viewport, SubViewport twin, bool keepsHistory)
        {
            if (!producers.TryGetValue(target, out var list))
            {
                // Two targets have a script as their first reader, too late for that
                // read to keep them rendering. ShotAfter reads CameraKatamari's several
                // frames after Setup; photo mode's shooter camera runs for one frame and
                // is read in the next (its RawImage is never active).
                if (ReferenceEquals(target, global::CameraKatamari.GetTexture()) || camera.GetComponentInParent<global::CameraShooter>()) Sampled(target);
                producers[target] = list = new List<SubViewport>();
            }
            if (list.Count == 0) used.Add(target);
            outputs[target] = output;
            list.Add(viewport);
            if (twin != null) list.Add(twin);
            if (keepsHistory || camera.clearFlags is not (U.CameraClearFlags.Color or U.CameraClearFlags.Skybox)) unsafeTargets.Add(target);
        }
        /// `viewport` copies a camera's image into `target` at the next render
        /// (Blit(null, target) in OnPostRender, after this frame's render).
        /// Kept apart from the camera producers, which Begin clears first.
        readonly Dictionary<U.RenderTexture, SubViewport> blits = new();
        public void AddBlit(U.RenderTexture target, SubViewport viewport)
        {
            // Only a running stream of copies is skipped (copied in the frame
            // before too): a one-off copy (the clear screen's freeze frame) is
            // read later, after its source has moved on.
            ulong frame = Engine.GetProcessFrames();
            if (target.hostBlitFrame + 1 == frame) blits[target] = viewport;
            target.hostBlitFrame = frame; target.hostBlitSkipped = false;
        }
        void ApplyBlits(ulong frame)
        {
            foreach (var (target, viewport) in blits)
            {
                // A target that cameras also draw into follows the camera rule alone.
                if (used.Contains(target) || target.hostOtherUse || target.hostCanvasFrame == frame) continue;
                if (Verify)
                {
                    if (frame % 600 == 0) GD.Print($"[target-skip] would skip blit {target.name} frame {frame}");
                    continue;
                }
                if (!Enabled || !RenderTrim.Enabled || !GodotObject.IsInstanceValid(viewport)) continue;
                Skipped++;
                if (U.FrameProfile.Enabled && skippedBlits.Add(target)) GD.Print($"[target-skip] skipping blit {target.name} from frame {frame}");
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                target.hostBlitSkipped = true;
            }
            if (U.FrameProfile.Enabled)
                foreach (var target in skippedBlits)
                    if (!blits.ContainsKey(target) || target.hostOtherUse || target.hostCanvasFrame == frame) { skippedBlits.Remove(target); GD.Print($"[target-skip] blit {target.name} no longer skipped at frame {frame}"); break; }
            blits.Clear();
        }
        readonly HashSet<U.RenderTexture> skippedBlits = new();
        bool WillSkip(U.RenderTexture target, ulong frame) => Enabled && !Verify && used.Contains(target) && !target.hostOtherUse
            && target.hostCanvasFrame != frame && !unsafeTargets.Contains(target);
        /// After every canvas has drawn: stop the unseen targets from rendering.
        readonly HashSet<U.RenderTexture> skippedLast = new(), skippedNow = new();
        public void Apply()
        {
            ulong frame = Engine.GetProcessFrames();
            // Drawn before the canvases (a test, a tool): too early to say what they show.
            if (CanvasesDrawn != frame) { blits.Clear(); return; }
            if (U.FrameProfile.Enabled)
            {
                // Profile runs log each target as it starts and stops being skipped.
                foreach (var target in skippedLast)
                    if (!WillSkip(target, frame)) { skippedNow.Add(target); GD.Print($"[target-skip] rendering {target.name} again at frame {frame}"); }
                foreach (var target in skippedNow) skippedLast.Remove(target);
                skippedNow.Clear();
            }
            ApplyBlits(frame);
            foreach (var target in used)
            {
                if (Verify && frame % 600 == 0)
                    GD.Print($"[target-skip] {target.name}: otherUse={target.hostOtherUse} shownThisFrame={target.hostCanvasFrame == frame} keepsOrPartialClear={unsafeTargets.Contains(target)}");
                if (target.hostOtherUse || target.hostCanvasFrame == frame || unsafeTargets.Contains(target)) continue;
                if (Verify)
                {
                    if (frame % 600 == 0) GD.Print($"[target-skip] would skip {target.name} frame {frame}");
                    continue;
                }
                if (!Enabled) continue;
                Skipped++;
                if (U.FrameProfile.Enabled && skippedLast.Add(target)) GD.Print($"[target-skip] skipping {target.name} from frame {frame}");
                if (outputs.TryGetValue(target, out var output) && GodotObject.IsInstanceValid(output)) output.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                foreach (var viewport in producers[target])
                    if (GodotObject.IsInstanceValid(viewport)) viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
        }
    }
}
