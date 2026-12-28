// SPDX-License-Identifier: MIT
using System;
using DefineEnum;
using Godot;

namespace KatamariReroll.Host.Render;

/// Quest: REROLL's two shoulder-button views shown immersively instead of on the 3D
/// screen. Look Around (view mode 2, the Prince's first-person view) and the
/// jump overview (camera mode GAMECAM_MODE_JUMP, only while its camera holds
/// at the top, GC_JUMPSTAT_STAY) put the viewer's eyes at the game camera, at
/// true scale (one game unit is one metre), with the headset's own stereo.
/// The view's heading is the game camera's heading when the view opened; the
/// head alone looks around (the stick still turns REROLL's look camera, which
/// this presentation ignores), and the game camera's pitch and roll are not
/// applied, so the horizon stays level. Position follows the game camera
/// (aiming the look camera turns the Prince and moves his eye a little; a
/// frozen eye would see his own head come into view).
/// Entering and leaving fade through black, and the HUD is not shown.
/// The stick leaves: in Look Around a push past `ExitPush` asks the host to
/// press REROLL's Back (B, the button its prompt shows; `BackRequested`), once
/// per push, after `ExitGuardSeconds` and only from a centred stick. The jump
/// overview needs nothing: REROLL already ends it on any stick input while
/// the camera holds at the top. Presentation only: the game logic is unchanged
/// and reads the same input, and the original buttons still work.
public static class ImmersiveView
{
    const float FadeSeconds = .1f, ExitPush = .6f, Centred = .3f, ExitGuardSeconds = .3f;
    static bool shown, stickHeld;
    static double shownFor;
    /// This frame, the host should press REROLL's Back for Player 1.
    public static bool BackRequested { get; private set; }
    static float black;
    static Basis heading;
    static Vector3 headAtEntry;

    /// The game state shows one of the two views; `look`: it is Look Around.
    static bool Wanted(out bool look)
    {
        look = false;
        if (!StereoEyes.MainValid) return false;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null || global.player == null || global.player.Length == 0 || global.oujiViewMode == null) return false;
        var player = global.player[0];
        if (!player || player.oujiState == null) return false;
        if (global.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_1P || global.u8Pause != 0
            || global.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY) return false;
        if (global.oujiViewMode[0] == 2) return look = true;
        return player.GetCameraMode() == Player.eCameraMode.GAMECAM_MODE_JUMP
            && player.GetCameraState() == Player.eCameraState.GC_JUMPSTAT_STAY;
    }

    /// Advance one frame. `head`: the tracked head pose in tracking space.
    /// Returns whether the immersive view is shown, with the tracking origin's
    /// pose and the fade (0 clear, 1 black).
    public static bool Update(double delta, Transform3D head, out Transform3D origin, out float fade)
    {
        bool wanted = Wanted(out bool look);
        BackRequested = false;
        float step = (float)delta / FadeSeconds;
        if (wanted != shown)
        {
            black = Math.Min(1, black + step);
            if (black >= 1)
            {
                shown = wanted;
                GD.Print($"[immersive] {(shown ? "on" : "off")}");
                if (shown)
                {
                    // Heading only: the game camera's forward on the ground plane
                    // (its up vector when it looks straight down), less the
                    // head's own heading, so the view opens facing the game's.
                    var game = StereoEyes.MainPose.Basis;
                    float gameYaw = Yaw(-game.Z, game.Y), headYaw = Yaw(-head.Basis.Z, head.Basis.Y);
                    heading = new Basis(Vector3.Up, gameYaw - headYaw);
                    headAtEntry = head.Origin;
                    shownFor = 0; stickHeld = true;
                }
            }
        }
        else black = Math.Max(0, black - step);
        if (shown && wanted && look) StickExit(delta);
        fade = black;
        origin = shown ? new Transform3D(heading, StereoEyes.MainPose.Origin - heading * headAtEntry) : Transform3D.Identity;
        return shown;
    }

    static void StickExit(double delta)
    {
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        var pad = input != null ? input.Pad() : null;
        if (pad == null) return;
        var left = pad.GetAxis(MyGame.InputStatus.StickMap.StickLeft);
        var right = pad.GetAxis(MyGame.InputStatus.StickMap.StickRight);
        float push = Math.Max(left.magnitude, right.magnitude);
        shownFor += delta;
        // A push already under way as the view opened must come back first.
        if (push < Centred) stickHeld = false;
        else if (!stickHeld && shownFor >= ExitGuardSeconds && push > ExitPush)
        {
            stickHeld = true; BackRequested = true;
            GD.Print("[immersive] stick: Back");
        }
    }

    static float Yaw(Vector3 forward, Vector3 up)
    {
        if (forward.X * forward.X + forward.Z * forward.Z < .01f) forward = up;
        return Mathf.Atan2(-forward.X, -forward.Z);
    }
}
