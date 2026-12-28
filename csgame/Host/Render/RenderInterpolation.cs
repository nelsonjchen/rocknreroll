// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

/// Draws the 30 Hz simulation's poses blended between its last two ticks.
/// REROLL ticks the simulation once per 1/30 s and it is frame-based, so a
/// faster tick would speed the game up. Instead GameManager reports which
/// transforms each tick wrote (katamari, shadow, prince, game camera, props);
/// the render host draws them, and their descendants rigidly, at
/// lerp/slerp(previous, current, deltaFrame * 30). The recovered scene graph
/// keeps the raw tick values, so gameplay, collision and culling are unchanged.
/// Display lags the newest tick by up to one tick (33 ms).
/// `--no-render-interpolation` restores the original stepped drawing.
public static class RenderInterpolation
{
    struct Pose
    {
        public U.Transform Transform;
        public U.Vector3 Position0, Position1, Scale0, Scale1;
        public U.Quaternion Rotation0, Rotation1;
        public U.Matrix4x4 Correction;
        public U.Quaternion RotationCorrection;
        public int Version;
        public float Step;
        public bool Fresh, Touched, Snap, Identity, PublishedIdentity;
        // On a katamari: at the newest tick, at the one before, and the place in the ball's frame at both.
        public bool Stuck, WasStuck;
        // A katamari, its Prince or its camera: they start suddenly, so how far they go in a tick says nothing.
        public bool Player;
        // The Prince's katamari, and whether a jump view held him above it: at the newest tick, and at the one before.
        public U.Transform Home;
        public bool Raised, WasRaised;
        public int Ball;
        public U.Vector3 Local0, Local1;
        // Not a tick's: put on this katamari every frame, and drawn where that is drawn.
        public U.Transform Follows;
        // Not a tick's: drawn where this one is drawn.
        public U.Transform Copies;
        // Turned by the ticks on the thing that it is a part of: Local0 to Local1 and Turn0 to Turn1 in its parent's frame.
        public bool Part, Rested;
        public U.Quaternion Turn0, Turn1;
        // The frame it was last placed in.
        public int Placed;
        public readonly bool Carried => Part || !ReferenceEquals(Copies, null);
    }

    /// A katamari. What is stuck to it turns with it: blended straight between two ticks, each thing would cut the
    /// corner of its arc and dip toward the centre (10 % at 60 degrees a tick), so it is blended in the ball's frame.
    struct Ball
    {
        public U.Transform Transform;
        public float Diameter, Step;
        public U.Vector3 Centre0, Centre1, DrawnCentre;
        public U.Quaternion Inverse0, Inverse1, DrawnRotation;
        /// It jumped, or was moved outside a tick: drawn at the tick's own pose, and so is what is stuck to it.
        public bool Raw;
    }

    // The Settings switch applies the next time the game starts; the flag still forces it off.
    public static readonly bool Enabled = Array.IndexOf(OS.GetCmdlineUserArgs(), "--no-render-interpolation") < 0 && Platform.GameSettings.SmoothMotion;
    static Pose[] poses = new Pose[256];
    static int count;
    static readonly Ball[] balls = new Ball[2];
    static int ballCount;
    static float alpha = 1f;
    static bool snapAll;
    static int frame;
    /// Debug counters: snaps caused by a write outside a tick, and by jumps.
    public static int OutOfTickSnaps, JumpSnaps;
    /// Debug: runs after each frame's corrections, before cameras are placed.
    public static Action DebugPresented;

    public static float Alpha => alpha;
    public static int ActiveCount => count;

    /// A tick wrote a katamari's transform; its diameter in metres.
    public static void TrackBall(U.Transform transform, float diameter = 0)
    {
        TrackPlayer(transform);
        if (!Enabled || ReferenceEquals(transform, null)) return;
        for (int i = 0; i < ballCount; i++) if (ReferenceEquals(balls[i].Transform, transform)) { balls[i].Diameter = diameter; return; }
        if (ballCount < balls.Length)
            balls[ballCount++] = new Ball { Transform = transform, Diameter = diameter, Centre1 = transform.position, Inverse1 = U.Quaternion.Inverse(transform.rotation) };
    }

    /// A tick wrote what goes with a katamari: its Prince, its camera, its shadow. A dash, a jump view or a Quick Turn
    /// takes them from rest to full speed in one tick, and they are drawn on the way. Whoever really moves them
    /// elsewhere says so with SnapAll. `home`, for the Prince: his katamari; `raised`: he is in a jump view above it.
    public static void TrackPlayer(U.Transform transform, U.Transform home = null, bool raised = false)
    {
        Track(transform);
        if (!Enabled || ReferenceEquals(transform, null)) return;
        ref var pose = ref poses[transform.interpolationSlot];
        pose.Player = true; pose.Home = home; pose.Raised = raised;
    }

    /// The Prince is back at his katamari from high above it: when the end of the mission stops a jump view, he
    /// does not come down, he is there. By his height over the ground it stands on, more than half of it lost straight down
    /// in one tick: he stands so far beside a large one that he may be no nearer to its middle than he was. Without a jump
    /// view he drops as far while the katamari comes off something sticking out of it, and that is drawn on the way.
    static bool Returns(in Pose pose, U.Vector3 position)
    {
        if (ReferenceEquals(pose.Home, null) || !pose.WasRaised || pose.Raised) return false;
        for (int i = 0; i < ballCount; i++)
            if (ReferenceEquals(balls[i].Transform, pose.Home))
            {
                float height = pose.Position1.y - balls[i].Centre0.y + balls[i].Diameter / 2;
                var way = position - balls[i].Centre1 - (pose.Position1 - balls[i].Centre0);
                return -2 * way.y > height && position.y <= balls[i].Centre1.y && 4 * new U.Vector2(way.x, way.z).magnitude < -way.y;
            }
        return false;
    }

    /// A tick wrote this transform from simulation state; `stuck`: to a katamari.
    public static void Track(U.Transform transform, bool stuck = false)
    {
        if (!Enabled || ReferenceEquals(transform, null)) return;
        if (transform.interpolationSlot >= 0)
        {
            ref var known = ref poses[transform.interpolationSlot];
            known.Touched = true; known.Stuck = stuck;
            return;
        }
        if (count == poses.Length) Array.Resize(ref poses, count * 2);
        transform.interpolationSlot = count;
        // A newly tracked root already draws its raw pose. Only a branch
        // that inherited an existing correction needs to publish identity.
        bool alreadyRaw = true;
        for (var parent = transform.parentInternal; !ReferenceEquals(parent, null); parent = parent.parentInternal)
        {
            if (parent.interpolationSlot < 0) continue;
            alreadyRaw = poses[parent.interpolationSlot].PublishedIdentity;
            break;
        }
        poses[count++] = new Pose
        {
            Transform = transform,
            Stuck = stuck,
            Ball = -1,
            Fresh = true,
            Touched = true,
            Identity = true,
            PublishedIdentity = alreadyRaw,
        };
    }

    /// A tick is about to move a thing that stood still, and that was on show there (rolled up, bumped away, hopping
    /// off): its first step is drawn too. One that was out of sight has an old place; it is only tracked. `stuck`: it was
    /// on a katamari that stood still, and turns with it from the first step on.
    public static void Starts(U.Transform transform, bool stuck = false)
    {
        if (!Enabled) return;
        bool moves = transform.interpolationSlot >= 0;
        Track(transform);
        ref var pose = ref poses[transform.interpolationSlot];
        if (!moves)
        {
            pose.Fresh = false; pose.WasStuck = stuck;
            pose.Position1 = transform.position; pose.Rotation1 = transform.rotation; pose.Scale1 = transform.lossyScale;
        }
        // It has no last step to tell a jump by. What a katamari moves goes no further than it is from its centre.
        // One that walked had a small one: beside a katamari it may be knocked away as fast.
        float near = float.PositiveInfinity;
        for (int i = 0; i < ballCount; i++)
        {
            float far = (pose.Position1 - balls[i].Centre1).magnitude;
            if (!moves || far < balls[i].Diameter) near = Math.Min(near, far);
        }
        if (!moves) pose.Step = ballCount > 0 ? near / 4 : 0;
        else if (near < float.PositiveInfinity) pose.Step = Math.Max(pose.Step, near / 4);
    }

    /// A thing that a script puts at `ball` every drawn frame, in the tick's place, and turns by itself (the round mark
    /// on a katamari under water): it is moved as far as the drawn ball is from the tick's.
    public static void Follow(U.Transform transform, U.Transform ball)
    {
        if (!Enabled) return;
        Track(transform);
        poses[transform.interpolationSlot].Follows = ball;
    }

    /// A second one of `original`, which a script puts in the same place (the Prince in the other player's half, the
    /// pause's cameras): from now on it is drawn where the original is drawn.
    public static void Copy(U.Transform copy, U.Transform original)
    {
        if (!Enabled) return;
        Track(copy);
        poses[copy.interpolationSlot].Copies = original;
    }

    /// A tick puts a part of a thing (a wheel, a windmill's sails) in its place in the frame of its parent: it is drawn
    /// between its last two places there, and carried by its parent as that is drawn.
    public static void PlacePart(U.Transform part, U.Vector3 position, U.Quaternion rotation)
    {
        var (before, turn) = (part.localPosition, part.localRotation);
        part.localPosition = position;
        part.localRotation = rotation;
        if (!Enabled) return;
        if (part.interpolationSlot < 0)
        {
            // Most parts stand still most of the time.
            if (before.Equals(part.localPosition) && turn.Equals(part.localRotation)) return;
            // No part turns 30 degrees in its first tick: its thing was out of sight, where parts are left as they
            // were, or has just changed its model. Drawn as it is; the next tick's turn is blended.
            if (Math.Abs(U.Quaternion.Dot(turn, part.localRotation)) < .966f) return;
            Track(part);
            ref var pose = ref poses[part.interpolationSlot];
            pose.Part = true; pose.Fresh = false;
            pose.Local1 = before; pose.Turn1 = turn;
        }
    }

    /// Draw the next tick's poses without blending: something was put elsewhere (the next area, a katamari that the King
    /// puts back, the first tick).
    public static void SnapAll() => snapAll = true;

    /// Fraction of a tick elapsed since the newest tick (GameManager's deltaFrame * 30).
    public static void SetAlpha(float value) => alpha = Math.Clamp(value, 0f, 1f);

    /// After a tick has published its transforms: the newest poses become current.
    /// Ticks ended so far (readers that blend their own tick values).
    public static int Ticks { get; private set; }

    public static void EndTick()
    {
        if (!Enabled) return;
        Ticks++;
        for (int i = 0; i < ballCount; i++)
        {
            ref var ball = ref balls[i];
            if (ball.Transform.destroyed) { ballCount = 0; break; } // the mission is over: the next one's are tracked anew
            ball.Centre0 = ball.Centre1; ball.Inverse0 = ball.Inverse1;
            ball.Centre1 = ball.Transform.position; ball.Inverse1 = U.Quaternion.Inverse(ball.Transform.rotation);
            // In case nobody said that it was put elsewhere. A dash starts with half its diameter in a tick.
            float step = (ball.Centre1 - ball.Centre0).magnitude;
            if (step > Math.Max(.25f, 2f * ball.Diameter) && step > 4f * ball.Step) { snapAll = true; JumpSnaps++; }
            ball.Step = step;
        }
        for (int i = count - 1; i >= 0; i--)
        {
            ref var pose = ref poses[i];
            var transform = pose.Transform;
            if (transform.destroyed) { Remove(i); continue; }
            if (!ReferenceEquals(pose.Follows, null) || !ReferenceEquals(pose.Copies, null)) continue;
            if (pose.Part)
            {
                pose.Local0 = pose.Local1; pose.Turn0 = pose.Turn1;
                pose.Local1 = transform.localPosition; pose.Turn1 = transform.localRotation;
                if (snapAll) { pose.Local0 = pose.Local1; pose.Turn0 = pose.Turn1; }
                // At rest, and drawn so: its parent carries it again, as it does everything untracked.
                if (pose.Rested && pose.Local0.Equals(pose.Local1) && pose.Turn0.Equals(pose.Turn1)) { Remove(i); continue; }
                pose.Rested = pose.Local0.Equals(pose.Local1) && pose.Turn0.Equals(pose.Turn1);
                continue;
            }
            var position = transform.position;
            var rotation = transform.rotation;
            var scale = transform.lossyScale;
            bool stays = false;
            bool rides = pose.Stuck && pose.WasStuck && !pose.Fresh && Ride(ref pose, position, out stays);
            if (!rides) pose.Ball = -1;
            pose.WasStuck = pose.Stuck;
            if (pose.Fresh || pose.Snap || snapAll)
            {
                pose.Position0 = position; pose.Rotation0 = rotation; pose.Scale0 = scale;
                pose.Step = 0f;
            }
            else
            {
                // An idle transform that the tick left alone needs no blending.
                if (!pose.Touched && pose.Position1 == position && pose.Rotation1 == rotation && pose.Scale1 == scale
                    && pose.Position0 == position && pose.Rotation0 == rotation && pose.Scale0 == scale && pose.PublishedIdentity)
                {
                    Remove(i);
                    continue;
                }
                pose.Position0 = pose.Position1; pose.Rotation0 = pose.Rotation1; pose.Scale0 = pose.Scale1;
                // A loose thing's step far beyond its last one is a teleport,
                // not motion: show it as the sim does. A player's things and
                // what stays stuck to a katamari start as suddenly as it does;
                // only the Prince's way back to it is one.
                float step = (position - pose.Position1).magnitude;
                if ((pose.Player ? Returns(pose, position) : !stays) && step > 0.25f && step > 4f * pose.Step)
                {
                    pose.Position0 = position; pose.Rotation0 = rotation; pose.Scale0 = scale;
                    JumpSnaps++;
                }
                pose.Step = step;
            }
            pose.Position1 = position; pose.Rotation1 = rotation; pose.Scale1 = scale;
            pose.Version = transform.version;
            pose.WasRaised = pose.Raised;
            pose.Fresh = pose.Touched = pose.Snap = false;
        }
        snapAll = false;
    }

    /// Finds the ball that a thing stuck at both ticks is on: the one whose frame it stays in best. The simulation
    /// doesn't say whose it is in 2-player games. False: it moved on the ball, or from one to the other, or turned a
    /// tick before its ball (some dashes start so). The limit is half its distance from the nearest ball, for every
    /// ball: half the distance from a far one would let that one carry it.
    /// `stays`: it is still about as far from one ball's centre, so whatever its step, it is on that ball.
    static bool Ride(ref Pose pose, U.Vector3 position, out bool stays)
    {
        stays = false;
        float least = float.PositiveInfinity, nearest = float.PositiveInfinity;
        for (int i = 0; i < ballCount; i++)
        {
            ref var ball = ref balls[i];
            var before = ball.Inverse0 * (pose.Position1 - ball.Centre0);
            var now = ball.Inverse1 * (position - ball.Centre1);
            nearest = Math.Min(nearest, now.sqrMagnitude);
            float reach = now.magnitude;
            stays |= Math.Abs(reach - before.magnitude) < .5f * reach;
            float moved = (now - before).sqrMagnitude;
            if (moved >= least) continue;
            least = moved; pose.Ball = i; pose.Local0 = before; pose.Local1 = now;
        }
        return ballCount > 0 && least <= .25f * nearest;
    }

    /// Where the balls are drawn this frame, from their two ticks.
    static void PlaceBalls()
    {
        for (int i = 0; i < ballCount; i++)
        {
            ref var ball = ref balls[i];
            int slot = ball.Transform.destroyed ? -1 : ball.Transform.interpolationSlot;
            // The last: EndTick took the step for a jump, not for motion.
            ball.Raw = slot < 0 || poses[slot].Fresh || ball.Transform.version != poses[slot].Version || poses[slot].Position0 != ball.Centre0;
            if (ball.Raw) continue;
            ball.DrawnCentre = U.Vector3.LerpUnclamped(poses[slot].Position0, poses[slot].Position1, alpha);
            ball.DrawnRotation = U.Quaternion.Slerp(poses[slot].Rotation0, poses[slot].Rotation1, alpha);
        }
    }

    static void Remove(int index)
    {
        poses[index].Transform.interpolationSlot = -1;
        count--;
        if (index != count)
        {
            poses[index] = poses[count];
            poses[index].Transform.interpolationSlot = index;
        }
        poses[count] = default;
    }

    public static void Reset()
    {
        for (int i = 0; i < count; i++) poses[i].Transform.interpolationSlot = -1;
        Array.Clear(poses, 0, count);
        count = 0;
        Array.Clear(balls); ballCount = 0;
        alpha = 1f;
        snapAll = false;
    }

    /// Computes corrections before the transform sync, which also publishes
    /// queued transforms with their final pose. Visit the remaining descendants
    /// here so an interpolation-only frame still updates every moving draw.
    internal static void Present(Dictionary<U.Transform, List<RendererBridge>> transformDraws)
    {
        PlaceBalls();
        frame++;
        bool carried = false;
        for (int i = count - 1; i >= 0; i--)
        {
            ref var pose = ref poses[i];
            var transform = pose.Transform;
            if (transform.destroyed) { Remove(i); continue; }
            if (pose.Carried) { carried = true; continue; }
            if (!ReferenceEquals(pose.Follows, null))
            {
                pose.Identity = true;
                for (int b = 0; b < ballCount; b++)
                {
                    if (!ReferenceEquals(balls[b].Transform, pose.Follows) || balls[b].Raw || alpha >= 1f) continue;
                    pose.Identity = false;
                    pose.RotationCorrection = U.Quaternion.identity;
                    pose.Correction = U.Matrix4x4.Translate(balls[b].DrawnCentre - balls[b].Centre1);
                }
            }
            else if (pose.Fresh || transform.version != pose.Version)
            {
                // Written outside a tick (or not ticked yet): draw it as it is.
                if (!pose.Fresh) { pose.Snap = true; OutOfTickSnaps++; }
                pose.Identity = true;
            }
            else
            {
                var current = pose.Scale1;
                bool rides = pose.Ball >= 0 && pose.Ball < ballCount;
                pose.Identity = alpha >= 1f || rides && balls[pose.Ball].Raw || Math.Abs(current.x) < 1e-6f || Math.Abs(current.y) < 1e-6f || Math.Abs(current.z) < 1e-6f
                    || (pose.Position0 == pose.Position1 && pose.Rotation0 == pose.Rotation1 && pose.Scale0 == pose.Scale1);
                if (!pose.Identity)
                {
                    var position = rides
                        ? balls[pose.Ball].DrawnCentre + balls[pose.Ball].DrawnRotation * U.Vector3.LerpUnclamped(pose.Local0, pose.Local1, alpha)
                        : U.Vector3.LerpUnclamped(pose.Position0, pose.Position1, alpha);
                    var rotation = U.Quaternion.Slerp(pose.Rotation0, pose.Rotation1, alpha);
                    var scale = U.Vector3.LerpUnclamped(pose.Scale0, pose.Scale1, alpha);
                    // Drawn = TRS(blend) * TRS(current)^-1 * raw world, for the root and its subtree.
                    var inverseRotation = U.Quaternion.Inverse(pose.Rotation1);
                    pose.RotationCorrection = rotation * inverseRotation;
                    pose.Correction = U.Matrix4x4.TRS(position, rotation, scale)
                        * U.Matrix4x4.Scale(new U.Vector3(1f / current.x, 1f / current.y, 1f / current.z))
                        * U.Matrix4x4.TRS(inverseRotation * -pose.Position1, inverseRotation, U.Vector3.one);
                }
            }
            if (pose.Identity && pose.PublishedIdentity) continue;
            Publish(transform, ref pose, transformDraws);
            pose.PublishedIdentity = pose.Identity;
        }
        if (!carried) return;
        for (int i = count - 1; i >= 0; i--)
        {
            ref var pose = ref poses[i];
            if (!pose.Carried) continue;
            Place(ref pose);
            if (pose.Identity && pose.PublishedIdentity) continue;
            Publish(pose.Transform, ref pose, transformDraws);
            pose.PublishedIdentity = pose.Identity;
        }
    }

    /// Works out where a copy or a part is drawn this frame, after everything that the ticks move.
    static void Place(ref Pose pose)
    {
        if (pose.Placed == frame) return;
        pose.Placed = frame;
        var transform = pose.Transform;
        if (!ReferenceEquals(pose.Copies, null))
        {
            pose.Identity = true;
            if (!pose.Copies.destroyed)
            {
                PlaceCarrier(pose.Copies);
                Drawn(pose.Copies, out var position, out var rotation);
                var from = transform.position; var inverse = U.Quaternion.Inverse(transform.rotation);
                pose.Identity = position == from && rotation == transform.rotation;
                pose.RotationCorrection = rotation * inverse;
                pose.Correction = U.Matrix4x4.TRS(position, rotation, U.Vector3.one) * U.Matrix4x4.TRS(inverse * -from, inverse, U.Vector3.one);
            }
        }
        else
        {
            var parent = transform.parentInternal;
            int carrier = ReferenceEquals(parent, null) ? -1 : PlaceCarrier(parent);
            pose.Identity = carrier < 0 || poses[carrier].Identity;
            if (!pose.Identity) { pose.Correction = poses[carrier].Correction; pose.RotationCorrection = poses[carrier].RotationCorrection; }
            // Moved by something other than a tick, or at rest: only carried.
            if (alpha >= 1f || pose.Rested || !pose.Local1.Equals(transform.localPosition) || !pose.Turn1.Equals(transform.localRotation)) return;
            var turn = U.Quaternion.Slerp(pose.Turn0, pose.Turn1, alpha) * U.Quaternion.Inverse(pose.Turn1);
            var moved = U.Matrix4x4.TRS(U.Vector3.LerpUnclamped(pose.Local0, pose.Local1, alpha) - turn * pose.Local1, turn, U.Vector3.one);
            if (!ReferenceEquals(parent, null))
            {
                var world = parent.localToWorldMatrix;
                var scale = parent.lossyScale;
                if (Math.Abs(scale.x) < 1e-6f || Math.Abs(scale.y) < 1e-6f || Math.Abs(scale.z) < 1e-6f) return;
                moved = world * moved * parent.worldToLocalMatrix;
                turn = parent.rotation * turn * U.Quaternion.Inverse(parent.rotation);
            }
            pose.Correction = pose.Identity ? moved : pose.Correction * moved;
            pose.RotationCorrection = pose.Identity ? turn : pose.RotationCorrection * turn;
            pose.Identity = false;
        }
    }

    /// Places what carries `transform`: itself or its nearest tracked ancestor, as Drawn reads it. Its slot, or -1.
    static int PlaceCarrier(U.Transform transform)
    {
        for (var node = transform; !ReferenceEquals(node, null); node = node.parentInternal)
        {
            if (node.interpolationSlot < 0) continue;
            ref var pose = ref poses[node.interpolationSlot];
            if (pose.Carried) Place(ref pose);
            return node.interpolationSlot;
        }
        return -1;
    }

    static void Publish(U.Transform transform, ref Pose pose, Dictionary<U.Transform, List<RendererBridge>> transformDraws)
    {
        if (!transform.queuedForSync && transformDraws.TryGetValue(transform, out var attached))
        {
            var world = transform.localToWorldMatrix;
            var drawn = MeshBridge.Transform(pose.Identity ? world : pose.Correction * world);
            foreach (var draw in attached) RS.InstanceSetTransform(draw.Instance, drawn);
        }
        var children = transform.children;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            // A tracked descendant blends its own world pose.
            if (child.interpolationSlot < 0) Publish(child, ref pose, transformDraws);
        }
    }

    /// The drawn world matrix of a transform: its raw tick matrix carried by
    /// the nearest tracked ancestor's correction (as Publish draws its meshes).
    public static U.Matrix4x4 DrawnMatrix(U.Transform transform)
    {
        var world = transform.localToWorldMatrix;
        if (count == 0) return world;
        for (var node = transform; !ReferenceEquals(node, null); node = node.parentInternal)
        {
            if (node.interpolationSlot < 0) continue;
            ref var pose = ref poses[node.interpolationSlot];
            return pose.Identity ? world : pose.Correction * world;
        }
        return world;
    }

    internal static Transform3D DrawnTransform(U.Transform transform) => MeshBridge.Transform(DrawnMatrix(transform));

    /// The drawn world pose of a transform (cameras and debug readers).
    public static void Drawn(U.Transform transform, out U.Vector3 position, out U.Quaternion rotation)
    {
        position = transform.position;
        rotation = transform.rotation;
        for (var node = transform; !ReferenceEquals(node, null); node = node.parentInternal)
        {
            if (node.interpolationSlot < 0) continue;
            ref var pose = ref poses[node.interpolationSlot];
            if (pose.Identity) return;
            position = pose.Correction.MultiplyPoint3x4(position);
            rotation = pose.RotationCorrection * rotation;
            return;
        }
    }
}
