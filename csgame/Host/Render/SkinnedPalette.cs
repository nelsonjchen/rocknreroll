// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using U = UnityEngine;
using RS = Godot.RenderingServer;

namespace KatamariReroll.Host.Render;

// Split meshes (body, face, hands, atlas passes) often use the same bones,
// bind poses and renderer space. One skeleton can drive all those instances.
// The binding is snapshotted; changing an array in place must separate users.
sealed class SkinnedPalette
{
    static readonly Dictionary<int, List<SkinnedPalette>> bindings = new();
    static readonly ConditionalWeakTable<U.SkinnedMeshRenderer, SkinnedPalette> prepared = new();
    int bindingHash;
    readonly U.Transform[] bones;
    readonly U.Matrix4x4[] bindposes;
    readonly List<U.SkinnedMeshRenderer> users = new();
    readonly int[] versions;
    readonly bool[] liveBones;
    readonly Transform3D[] poses;
    U.Matrix4x4 publishedSpace;
    bool published, stagedPose;

    internal Rid Skeleton { get; private set; }
    internal int UserCount => users.Count;
    internal ReadOnlySpan<Transform3D> PublishedPoses => poses;

    SkinnedPalette(int boneCount, int bindPoseCount)
    {
        bones = new U.Transform[boneCount];
        bindposes = new U.Matrix4x4[bindPoseCount];
        versions = new int[boneCount];
        liveBones = new bool[boneCount];
        poses = new Transform3D[boneCount];
    }

    // The detached scene can reserve storage. Binding, palette sharing and
    // the first pose still use the live bones and mesh after callbacks ran.
    internal static void Prepare(U.SkinnedMeshRenderer skin)
    {
        int count = skin.bones.Length;
        if (count == 0 || skin.sharedMesh is not { } mesh) return;
        prepared.Add(skin, new SkinnedPalette(count, Math.Min(count, mesh.bindposes.Length)));
    }

    void Bind(int hash, U.Transform[] bones, U.Matrix4x4[] bindposes)
    {
        bindingHash = hash;
        Array.Copy(bones, this.bones, this.bones.Length);
        Array.Copy(bindposes, this.bindposes, this.bindposes.Length);
        Skeleton = RS.SkeletonCreate();
        RS.SkeletonAllocateData(Skeleton, this.bones.Length);
    }

    /// Unity skins and draws nothing when every bone is missing (one live bone is
    /// enough). The Collection's cousins ship a second model in that state. Read in
    /// Unity 2018.1.9f2 itself; not compared with a REROLL picture.
    internal static bool Boneless(U.Renderer renderer, U.Mesh mesh)
    {
        if (renderer is not U.SkinnedMeshRenderer { bones: { Length: > 0 } bones } || mesh.bindposes.Length == 0) return false;
        foreach (var bone in bones) if (bone != null) return false;
        return true;
    }

    static int BindingHash(U.Transform[] bones, U.Matrix4x4[] bindposes)
    {
        var hash = new HashCode();
        hash.Add(bones.Length);
        foreach (var bone in bones) hash.Add(ReferenceEquals(bone, null) ? 0 : bone.GetInstanceID());
        int count = Math.Min(bones.Length, bindposes.Length);
        hash.Add(count);
        // Equality below checks every element. Sampling the bind-pose hash
        // keeps the common per-renderer lookup cheap without assuming immutability.
        if (count > 0)
        {
            hash.Add(bindposes[0]);
            hash.Add(bindposes[count / 2]);
            hash.Add(bindposes[count - 1]);
        }
        return hash.ToHashCode();
    }

    bool Matches(U.Transform[] nextBones, U.Matrix4x4[] nextBindposes)
    {
        if (bones.Length != nextBones.Length || bindposes.Length != Math.Min(nextBones.Length, nextBindposes.Length)) return false;
        for (int i = 0; i < bones.Length; i++) if (!ReferenceEquals(bones[i], nextBones[i])) return false;
        for (int i = 0; i < bindposes.Length; i++) if (bindposes[i] != nextBindposes[i]) return false;
        return true;
    }

    /// Profile counters (--profile-frames): calls, bones recomputed and set,
    /// and the time spent finding the palette and publishing it.
    internal static long ProfileCalls, ProfileComputed, ProfileSet, ProfileFindTicks, ProfilePublishTicks;
    internal static SkinnedPalette Acquire(U.SkinnedMeshRenderer skin, U.Mesh mesh, SkinnedPalette previous,
        bool stage = false)
    {
        long profileStart = U.FrameProfile.Enabled ? U.FrameProfile.Now : 0;
        var bones = skin.bones;
        if (bones.Length == 0) { previous?.Release(skin); return null; }
        var bindposes = mesh.bindposes;
        var space = skin.transform.worldToLocalMatrix;
        int hash = BindingHash(bones, bindposes);
        SkinnedPalette selected = null;
        if (bindings.TryGetValue(hash, out var candidates))
            foreach (var candidate in candidates)
            {
                // Compare current transforms, not last frame's key. Whole-model
                // motion retains sharing; an independently moved part separates
                // before this frame is submitted. No approximate-space merging.
                if (candidate.Matches(bones, bindposes) && candidate.users[0].transform.worldToLocalMatrix == space)
                { selected = candidate; break; }
            }
        if (selected == null || !ReferenceEquals(selected, previous))
        {
            SkinnedPalette reservation = null;
            if (previous == null && prepared.TryGetValue(skin, out reservation)) prepared.Remove(skin);
            previous?.Release(skin);
            if (selected == null)
            {
                long mark = U.FrameProfile.MountMark;
                int bindPoseCount = Math.Min(bones.Length, bindposes.Length);
                selected = reservation != null && reservation.bones.Length == bones.Length &&
                    reservation.bindposes.Length == bindPoseCount
                    ? reservation : new SkinnedPalette(bones.Length, bindPoseCount);
                selected.Bind(hash, bones, bindposes);
                if (!bindings.TryGetValue(hash, out candidates)) bindings[hash] = candidates = new();
                candidates.Add(selected);
                if (mark != 0)
                {
                    U.FrameProfile.MountSection("skin.create", mark);
                    U.FrameProfile.MountCount("skin.creates");
                    U.FrameProfile.MountCount($"palette[{skin.gameObject.name}:{mesh.name}]", bones.Length);
                }
            }
            selected.users.Add(skin);
        }
        long profileMid = profileStart != 0 ? U.FrameProfile.Now : 0;
        // An existing live palette keeps its normal publication rules.
        // A hidden palette can upload the authoring pose during preparation.
        if (!stage || !selected.published || selected.stagedPose) selected.Publish(space, stage);
        if (profileStart != 0)
        {
            ProfileCalls++; ProfileFindTicks += profileMid - profileStart; ProfilePublishTicks += U.FrameProfile.Now - profileMid;
            if (U.FrameProfile.MountTraceActive)
            {
                U.FrameProfile.MountSection("skin.publish", profileMid);
                U.FrameProfile.MountCount("skin.calls");
            }
        }
        return selected;
    }

    void Publish(U.Matrix4x4 space, bool stage)
    {
        // A bone's pose reads only the renderer space, that bone's transform and
        // its bind pose (fixed here). With the space unchanged, bones whose
        // transform version and liveness are unchanged keep their pose; only the
        // others are computed again (RenderTrim; all of them otherwise).
        bool spaceChanged = !published || space != publishedSpace;
        bool changed = spaceChanged;
        for (int i = 0; i < bones.Length && !changed; i++)
            if ((bones[i] != null) != liveBones[i] || bones[i] != null && bones[i].version != versions[i]) changed = true;
        bool requireExact = stagedPose;
        stagedPose = stage;
        if (!changed) return;
        bool all = spaceChanged || !RenderTrim.Enabled;
        for (int i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            if (!all && (bone != null) == liveBones[i] && (bone == null || bone.version == versions[i])) continue;
            ProfileComputed++;
            var pose = i >= bindposes.Length || bone == null ? Transform3D.Identity
                : RenderTrim.Enabled ? CheckedPose(space, bone.localToWorldMatrix, bindposes[i])
                : MeshBridge.Transform(space * bone.localToWorldMatrix * bindposes[i]);
            // Keep the existing per-bone publication tolerance. Sharing changes
            // ownership and repeated work, not skinning math or animation cadence.
            // A real first sample publishes the exact live pose. The
            // tolerance applies only after a live sample has been presented.
            if (!published || (requireExact ? poses[i] != pose : !poses[i].IsEqualApprox(pose)))
            {
                poses[i] = pose; ProfileSet++;
                RS.SkeletonBoneSetTransform(Skeleton, i, pose);
            }
            liveBones[i] = bone != null;
            versions[i] = bone == null ? 0 : bone.version;
        }
        publishedSpace = space;
        published = true;
    }

    /// MeshBridge.Transform(space * world * bind) without the bottom rows, which
    /// the transform never reads: the same products and sums, in the same order
    /// as Matrix4x4's operator *, for the twelve entries it keeps.
    static Transform3D Pose(in U.Matrix4x4 a, in U.Matrix4x4 w, in U.Matrix4x4 b)
    {
        // (space * world), rows 0-2.
        float s00 = a.m00 * w.m00 + a.m01 * w.m10 + a.m02 * w.m20 + a.m03 * w.m30;
        float s01 = a.m00 * w.m01 + a.m01 * w.m11 + a.m02 * w.m21 + a.m03 * w.m31;
        float s02 = a.m00 * w.m02 + a.m01 * w.m12 + a.m02 * w.m22 + a.m03 * w.m32;
        float s03 = a.m00 * w.m03 + a.m01 * w.m13 + a.m02 * w.m23 + a.m03 * w.m33;
        float s10 = a.m10 * w.m00 + a.m11 * w.m10 + a.m12 * w.m20 + a.m13 * w.m30;
        float s11 = a.m10 * w.m01 + a.m11 * w.m11 + a.m12 * w.m21 + a.m13 * w.m31;
        float s12 = a.m10 * w.m02 + a.m11 * w.m12 + a.m12 * w.m22 + a.m13 * w.m32;
        float s13 = a.m10 * w.m03 + a.m11 * w.m13 + a.m12 * w.m23 + a.m13 * w.m33;
        float s20 = a.m20 * w.m00 + a.m21 * w.m10 + a.m22 * w.m20 + a.m23 * w.m30;
        float s21 = a.m20 * w.m01 + a.m21 * w.m11 + a.m22 * w.m21 + a.m23 * w.m31;
        float s22 = a.m20 * w.m02 + a.m21 * w.m12 + a.m22 * w.m22 + a.m23 * w.m32;
        float s23 = a.m20 * w.m03 + a.m21 * w.m13 + a.m22 * w.m23 + a.m23 * w.m33;
        // (space * world) * bind, rows 0-2.
        float r00 = s00 * b.m00 + s01 * b.m10 + s02 * b.m20 + s03 * b.m30;
        float r01 = s00 * b.m01 + s01 * b.m11 + s02 * b.m21 + s03 * b.m31;
        float r02 = s00 * b.m02 + s01 * b.m12 + s02 * b.m22 + s03 * b.m32;
        float r03 = s00 * b.m03 + s01 * b.m13 + s02 * b.m23 + s03 * b.m33;
        float r10 = s10 * b.m00 + s11 * b.m10 + s12 * b.m20 + s13 * b.m30;
        float r11 = s10 * b.m01 + s11 * b.m11 + s12 * b.m21 + s13 * b.m31;
        float r12 = s10 * b.m02 + s11 * b.m12 + s12 * b.m22 + s13 * b.m32;
        float r13 = s10 * b.m03 + s11 * b.m13 + s12 * b.m23 + s13 * b.m33;
        float r20 = s20 * b.m00 + s21 * b.m10 + s22 * b.m20 + s23 * b.m30;
        float r21 = s20 * b.m01 + s21 * b.m11 + s22 * b.m21 + s23 * b.m31;
        float r22 = s20 * b.m02 + s21 * b.m12 + s22 * b.m22 + s23 * b.m32;
        float r23 = s20 * b.m03 + s21 * b.m13 + s22 * b.m23 + s23 * b.m33;
        return new Transform3D(new Basis(new Vector3(r00, r10, -r20), new Vector3(r01, r11, -r21), new Vector3(-r02, -r12, r22)), new Vector3(r03, r13, -r23));
    }
    static Transform3D CheckedPose(in U.Matrix4x4 a, in U.Matrix4x4 w, in U.Matrix4x4 b)
    {
        var pose = Pose(a, w, b);
        if (VerifyPose)
        {
            var full = MeshBridge.Transform(a * w * b);
            PoseChecks++;
            if (!Same(full.Basis.X, pose.Basis.X) || !Same(full.Basis.Y, pose.Basis.Y) || !Same(full.Basis.Z, pose.Basis.Z) || !Same(full.Origin, pose.Origin))
                if (PoseMismatches++ < 10) GD.PrintErr($"[skin-pose] mismatch {full} vs {pose}");
        }
        return pose;
    }
    static bool Same(Vector3 x, Vector3 y) => BitConverter.SingleToInt32Bits(x.X) == BitConverter.SingleToInt32Bits(y.X)
        && BitConverter.SingleToInt32Bits(x.Y) == BitConverter.SingleToInt32Bits(y.Y) && BitConverter.SingleToInt32Bits(x.Z) == BitConverter.SingleToInt32Bits(y.Z);
    /// Debug check (--verify-skin-pose): the short form equals the full one bit for bit.
    internal static readonly bool VerifyPose = Array.IndexOf(LaunchArgs.Get(), "--verify-skin-pose") >= 0;
    internal static long PoseMismatches, PoseChecks;

    internal void Release(U.SkinnedMeshRenderer skin)
    {
        var orphan = RemoveUser(skin);
        if (orphan.IsValid) RS.FreeRid(orphan);
    }

    internal Rid RemoveUser(U.SkinnedMeshRenderer skin)
    {
        users.Remove(skin);
        if (users.Count != 0) return default;
        var candidates = bindings[bindingHash];
        candidates.Remove(this);
        if (candidates.Count == 0) bindings.Remove(bindingHash);
        var orphan = Skeleton;
        Skeleton = default;
        return orphan;
    }
}
