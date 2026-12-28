// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Quest 3D screen: the opaque on-screen perspective camera (the game world)
/// is rendered once per eye. Everything else (HUD, overlays, movies) is drawn
/// once and shared by both eyes. The eyes converge on Player 1's katamari, so
/// it sits at the screen's depth and the world recedes behind it. Off unless a
/// stereo presentation (Quest, or the opt-in `--stereo-preview`) enables it.
public static class StereoEyes
{
    /// Canvas visibility layers for items only one eye's frame shows.
    public const uint LeftLayer = 1u << 18, RightLayer = 1u << 19;
    /// The headset draws the world itself (ImmersiveView): the screen's world cameras are skipped.
    public static bool Immersive;
    public static bool Enabled, Trace = System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--trace-stereo") >= 0;
    /// Disparity of a point at infinity, as a fraction of the image width.
    /// On the Quest screen (3.2 m wide) 2% is about one interpupillary distance,
    /// the most a virtual screen can show without the eyes diverging.
    public const float InfinityDisparity = .02f;

    /// The game's world camera this frame (Godot pose, layers, environment),
    /// for presentations that draw the world themselves (ImmersiveView).
    public static Transform3D MainPose { get; private set; }
    public static float MainFar { get; private set; }
    public static uint MainCullMask { get; private set; }
    public static Godot.Environment MainEnvironment { get; private set; }
    public static ulong MainFrame { get; private set; }
    public static bool MainValid => MainFrame + 2 >= Engine.GetProcessFrames();
    internal static void Remember(Camera3D camera)
    {
        MainPose = camera.GlobalTransform; MainCullMask = camera.CullMask; MainFar = camera.Far;
        MainEnvironment = camera.Environment; MainFrame = Engine.GetProcessFrames();
    }

    /// Distance along the camera's view to the convergence point, if there is one.
    internal static bool Focus(U.Camera camera, out float distance)
    {
        distance = 0;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null || global.player == null || global.player.Length == 0) return false;
        var player = global.player[0];
        var ball = player ? player.katamari : null;
        if (!ball) return false;
        distance = U.Vector3.Dot(ball.transform.position - camera.transform.position, camera.transform.forward);
        return distance > camera.nearClipPlane * 2 && distance < camera.farClipPlane;
    }

    /// Offset `left` to the left eye and `right` to the right eye of the pose
    /// `left` already holds: parallel axes with shifted (off-axis) frustums.
    internal static void Apply(Camera3D left, Camera3D right, float verticalFov, float aspect, float convergence)
    {
        float tanHalf = MathF.Tan(Mathf.DegToRad(verticalFov) * .5f);
        float separation = InfinityDisparity * 2 * convergence * tanHalf * aspect;
        var pose = left.GlobalTransform;
        var axis = pose.Basis.X.Normalized() * (separation * .5f);
        float near = left.Near, shift = separation * .5f * near / convergence, height = 2 * near * tanHalf;
        if (Trace && Engine.GetProcessFrames() % 120 == 0)
            GD.Print($"[stereo] C={convergence} fov={verticalFov} aspect={aspect} near={near} sep={separation} shift={shift} height={height} pose={pose.Origin}");
        right.Environment = left.Environment; right.CullMask = left.CullMask;
        right.Near = left.Near; right.Far = left.Far;
        foreach (var (camera, side) in new[] { (left, -1f), (right, 1f) })
        {
            camera.GlobalTransform = new Transform3D(pose.Basis, pose.Origin + axis * side);
            camera.Projection = Camera3D.ProjectionType.Frustum;
            camera.Size = height;
            camera.FrustumOffset = new Vector2(-side * shift, 0);
        }
    }
}
