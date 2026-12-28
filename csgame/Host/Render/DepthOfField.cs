// SPDX-License-Identifier: MIT
using DefineEnum;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// The PS2 game's depth of field, which REROLL dropped (its GlobalManager
// always disables the profile's depthOfField). The PS2 kept the katamari and
// everything in front of it sharp and softened the scene behind it, more the
// further away it was. Godot's far blur on the game
// camera does the same: no near blur, a box blur ramping from just behind the
// katamari. The focus follows the camera-katamari distance, so it scales from
// the 1 cm start to the 1 km end. REROLL's own Quality menu row (statusNo[6],
// "Depth of Field", on by default) is the player's switch.
//
// Three ideas come from The0x539/KatamariMods (GraphicalEnhancements), no
// code: focus relative to the camera-katamari distance, the first-person
// freeze and the VS/ending exclusions.
//
// Off in VR. Forward+ and Mobile only: Compatibility (the
// Quest and other GLES devices) has no depth of field, so it stays off there.
sealed class DepthOfField : System.IDisposable
{
    // Blur starts this far from the camera, in camera-katamari distances,
    // and reaches full strength over the following transition.
    internal const float FocusStart = 1.15f, FocusTransition = 2.5f;
    // Full blur strength for a 720-line frame (about a 2 px radius, matching
    // the PS2's 2-3 px blur at 448 lines); scaled with the frame height so
    // the blur covers the same share of the picture at any resolution.
    internal const float AmountAt720 = 0.035f;
    internal static readonly bool Supported = RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility";
    /// Debug/test override (`--depth-of-field on|off`); null follows the menu.
    internal static bool? Override;
    /// Player 1's game camera viewport, for the opt-in frame-time probe.
    internal static SubViewport GameViewport { get; private set; }
    /// Last applied focus distance (-1 when off), for the probe's log.
    internal static float DebugFocus { get; private set; } = -1;
    /// On/off switches of the game camera's blur, for the probe's log.
    internal static int DebugSwitches { get; private set; }

    static bool configured;
    CameraAttributesPractical attributes;
    /// The last focus distance outside a look with the Prince's eyes, the one that look kept, and when it was last on.
    float focus = -1, kept = -1, lookedAt;
    /// After a look the camera eases back out in about a third of a second. By LookHold it is there; by LookEnd
    /// the focus follows it again whatever it does.
    const float LookHold = .5f, LookEnd = 1.5f;

    /// Returns whether depth of field applies this frame; the caller then
    /// renders the camera's viewport opaque (Godot skips DoF in transparent
    /// viewports, and the game camera clears its render texture to alpha 0).
    internal bool Update(U.Camera camera, Camera3D target, SubViewport viewport, int pixelHeight)
    {
        float distance = Supported ? FocusDistance(camera, viewport) : -1;
        if (ReferenceEquals(GameViewport, viewport))
        {
            if ((distance > 0) != (DebugFocus > 0)) DebugSwitches++;
            DebugFocus = distance;
        }
        if (distance <= 0)
        {
            if (attributes != null && attributes.DofBlurFarEnabled) attributes.DofBlurFarEnabled = false;
            return false;
        }
        if (!configured)
        {
            // A separable box blur is the closest to the PS2's soft,
            // shapeless blur (no bokeh discs). Low (half resolution) is
            // smooth at this strength and costs about 1 ms at 1440 lines;
            // Medium costs about 3.4 ms for no visible gain.
            RenderingServer.CameraAttributesSetDofBlurBokehShape(RenderingServer.DofBokehShape.Box);
            RenderingServer.CameraAttributesSetDofBlurQuality(RenderingServer.DofBlurQuality.Low, false);
            configured = true;
        }
        if (attributes == null)
        {
            attributes = new CameraAttributesPractical { DofBlurNearEnabled = false };
            target.Attributes = attributes;
        }
        attributes.DofBlurFarEnabled = true;
        attributes.DofBlurFarDistance = distance * FocusStart;
        attributes.DofBlurFarTransition = distance * FocusTransition;
        attributes.DofBlurAmount = AmountAt720 * pixelHeight / 720f;
        return true;
    }

    // Camera-katamari distance for player 1's game camera in single-player
    // play, or -1 where depth of field does not apply.
    float FocusDistance(U.Camera camera, SubViewport viewport)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null || global.camGame == null || !ReferenceEquals(global.camGame[0], camera)) return -1;
        GameViewport = viewport;
        // Not in VR or the immersive shoulder-button views.
        if (StereoEyes.Enabled || StereoEyes.Immersive) return -1;
        if (global.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS || global.u8GameMode == GI_GMODE.GI_GMODE_ENDING) return -1;
        var player = global.player?[0];
        var ball = player ? player.katamari : null;
        if (!ball) return -1;
        // Followed also while the player has the effect off: he can switch it on in the pause of a look.
        float distance = Follow(global, U.Vector3.Distance(camera.transform.position, ball.transform.position));
        return distance > 1e-4f && (Override ?? QualitySetting.Instance.IsDOF) ? distance : -1;
    }

    // Looking through the Prince's eyes puts the camera at the katamari; keep the focus from before the look, until
    // the camera is back out. The camera takes its first step in the same tick as the look begins, so the distance
    // of that tick is already too short.
    float Follow(GlobalWork global, float distance)
    {
        if (global.oujiViewMode[0] == 2)
        {
            if (focus > 0) kept = focus;
            else if (kept <= 0) kept = distance;
            focus = -1;
            lookedAt = U.Time.time;
            return kept;
        }
        float since = U.Time.time - lookedAt; // time stands still in a pause
        if (kept > 0 && since < LookEnd)
            distance = System.Math.Max(distance, U.Mathf.Lerp(kept, distance, (since - LookHold) / (LookEnd - LookHold)));
        else kept = -1;
        return focus = distance;
    }

    public void Dispose()
    {
        attributes?.Dispose();
        attributes = null;
    }
}
