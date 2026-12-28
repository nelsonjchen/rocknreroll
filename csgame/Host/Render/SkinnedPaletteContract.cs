// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Opt-in: split meshes must match the original independent skinning calculation
// through live animation, renderer-space changes and binding/lifetime mutations.
public partial class SkinnedPaletteContract : Node
{
    int checks;
    void Check(bool condition, string message)
    { checks++; if (!condition) throw new InvalidOperationException(message); }

    void MatchesOriginal(SkinnedPalette palette, U.SkinnedMeshRenderer skin)
    {
        var bindposes = skin.sharedMesh.bindposes;
        for (int i = 0; i < skin.bones.Length; i++)
        {
            var bone = skin.bones[i];
            var expected = bone == null || i >= bindposes.Length ? Transform3D.Identity
                : MeshBridge.Transform(skin.transform.worldToLocalMatrix * bone.localToWorldMatrix * bindposes[i]);
            Check(palette.PublishedPoses[i].IsEqualApprox(expected), $"Bone {i} differs from independent renderer skinning");
            if (DisplayServer.GetName() != "headless")
                Check(RenderingServer.SkeletonBoneGetTransform(palette.Skeleton, i).IsEqualApprox(expected), $"Native skeleton bone {i} differs from original skinning");
        }
    }

    // Unity draws no skinned mesh whose bones are all missing (the Collection
    // cousins' second, still copy); one live bone is enough to draw it.
    void MissingBones(U.Transform model, U.Transform hip)
    {
        var skin = new U.GameObject("copy").AddComponent<U.SkinnedMeshRenderer>(); skin.transform.SetParent(model, false);
        skin.sharedMesh = new U.Mesh
        {
            vertices = new[] { U.Vector3.zero, U.Vector3.up, U.Vector3.right }, triangles = new[] { 0, 1, 2 },
            bindposes = new[] { U.Matrix4x4.identity, U.Matrix4x4.identity }
        };
        var draw = new RendererBridge(skin, GetViewport().FindWorld3D().Scenario);
        try
        {
            void Drawn(bool expected, string message, params U.Transform[] bones)
            { skin.bones = bones; draw.Flush(1); Check(draw.Visible == expected, message); }
            Drawn(true, "A skinned mesh with its bones is drawn", hip, hip);
            Drawn(true, "One live bone is enough", null, hip);
            Drawn(false, "A skinned mesh with no live bone is not drawn", null, null);
            Drawn(true, "It is drawn again once a bone is back", hip, null);
        }
        finally { draw.Dispose(); }
    }

    public override void _Ready()
    {
        SkinnedPalette a = null, b = null;
        U.SkinnedMeshRenderer first = null, second = null;
        try
        {
            U.SceneManagement.SceneManager.CreateScene("skin-palette-contract");
            var model = new U.GameObject("character").transform;
            model.localPosition = new U.Vector3(23, -4, 9);
            var hip = new U.GameObject("hip").transform; hip.SetParent(model, false);
            hip.localPosition = new U.Vector3(0, .7f, 0);
            var hand = new U.GameObject("hand").transform; hand.SetParent(hip, false);
            hand.localPosition = new U.Vector3(.4f, .3f, 0);
            first = new U.GameObject("body").AddComponent<U.SkinnedMeshRenderer>(); first.transform.SetParent(model, false);
            second = new U.GameObject("hands").AddComponent<U.SkinnedMeshRenderer>(); second.transform.SetParent(model, false);
            first.bones = new[] { hip, hand }; second.bones = new[] { hip, hand };
            var bind = new[] { hip.worldToLocalMatrix * first.transform.localToWorldMatrix, hand.worldToLocalMatrix * first.transform.localToWorldMatrix };
            first.sharedMesh = new U.Mesh { bindposes = (U.Matrix4x4[])bind.Clone() };
            second.sharedMesh = new U.Mesh { bindposes = (U.Matrix4x4[])bind.Clone() };
            void Refresh()
            {
                a = SkinnedPalette.Acquire(first, first.sharedMesh, a);
                b = SkinnedPalette.Acquire(second, second.sharedMesh, b);
                if (a != null) MatchesOriginal(a, first);
                if (b != null) MatchesOriginal(b, second);
            }
            Refresh(); Check(ReferenceEquals(a, b), "Distinct meshes/arrays with identical bindings share a skeleton");
            var shared = a;
            for (int frame = 0; frame < 20; frame++)
            {
                model.localPosition = new U.Vector3(23 + frame * .1f, -4, 9);
                model.localRotation = U.Quaternion.Euler(10, frame * 3, 7);
                model.localScale = new U.Vector3(-2, 3, .5f);
                hand.localRotation = U.Quaternion.Euler(frame * 11, 17, 2);
                hand.localPosition = new U.Vector3(.4f, .3f + frame * .01f, 0);
                Refresh(); Check(ReferenceEquals(a, shared) && ReferenceEquals(a, b), "Animation and whole-character motion retain sharing");
            }
            second.transform.localPosition = new U.Vector3(.2f, 0, 0); Refresh();
            Check(!ReferenceEquals(a, b), "Independent mesh transform separates palettes before drawing");
            var separate = b;
            second.transform.localPosition = U.Vector3.zero; Refresh();
            Check(ReferenceEquals(a, b) && separate.UserCount == 0, "Returning mesh rejoins; its unused skeleton is released");

            second.sharedMesh.bindposes[1] = U.Matrix4x4.Translate(new U.Vector3(.1f, 0, 0)) * bind[1]; Refresh();
            Check(!ReferenceEquals(a, b), "In-place bindpose mutation separates a user");
            second.sharedMesh.bindposes[1] = bind[1]; Refresh(); Check(ReferenceEquals(a, b), "Restored bindpose rejoins");
            second.bones[1] = hip; Refresh(); Check(!ReferenceEquals(a, b), "In-place bone reference mutation separates a user");
            second.bones = new[] { hip, hand }; Refresh(); Check(ReferenceEquals(a, b), "Replaced bone array with equivalent contents rejoins");
            second.sharedMesh = new U.Mesh { bindposes = new[] { bind[0] } }; Refresh();
            Check(!ReferenceEquals(a, b) && b.PublishedPoses[1] == Transform3D.Identity, "Missing bindpose retains original identity fallback");
            second.sharedMesh.bindposes = (U.Matrix4x4[])bind.Clone(); Refresh();

            var other = new U.GameObject("other-model").transform;
            other.localPosition = new U.Vector3(10, 2, 1); second.transform.SetParent(other, false); Refresh();
            Check(!ReferenceEquals(a, b), "Reparented renderer receives independent skinning");
            second.transform.SetParent(model, false); Refresh();
            first.enabled = false; a.Release(first); a = null;
            hand.localRotation = U.Quaternion.Euler(71, 5, 9);
            b = SkinnedPalette.Acquire(second, second.sharedMesh, b); MatchesOriginal(b, second);
            Check(b.UserCount == 1, "Removing the first user preserves remaining animated mesh");
            first.enabled = true; Refresh(); Check(ReferenceEquals(a, b), "Re-enabled first user can rejoin");

            U.Object.DestroyImmediate(hand.gameObject); Refresh();
            Check(a.PublishedPoses[1] == Transform3D.Identity, "Destroyed bone invalidates the retained pose");
            model.localScale = U.Vector3.zero; Refresh(); Check(ReferenceEquals(a, b), "Singular renderer space preserves original shared zero-matrix skinning");
            model.localScale = U.Vector3.one; Refresh();
            for (int i = 0; i < 10; i++) Refresh();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                a = SkinnedPalette.Acquire(first, first.sharedMesh, a);
                b = SkinnedPalette.Acquire(second, second.sharedMesh, b);
            }
            Check(GC.GetAllocatedBytesForCurrentThread() == before, "Unchanged split-mesh publication allocates nothing");
            second.bones = Array.Empty<U.Transform>(); b = SkinnedPalette.Acquire(second, second.sharedMesh, b);
            Check(b == null && a.UserCount == 1, "Zero bones detach only that user's skeleton");
            var last = a; a.Release(first); a = null;
            Check(last.UserCount == 0, "Last user releases the native skeleton");
            MissingBones(model, hip);
            GD.Print($"SKINNED_PALETTE_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally { a?.Release(first); b?.Release(second); }
    }
}
