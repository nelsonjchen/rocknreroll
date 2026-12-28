using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in `--ps2-house-camera`: puts back the PS2's tight-camera floor in the
/// house's area B, which REROLL dropped.
///
/// The PS2 house B collision (USA SLUS_210.08 level model) tags two patches:
///  - the floor under the kotatsu, attribute 23;
///  - a raised surface at about x -3.6..-1.6, y 1.1..1.5, attribute 24.
/// The simulation gives both the tight camera: eye height halved, distance
/// x0.75. REROLL's area B collision (`HIT_s_1_B`) is plain attribute 0
/// there. REROLL keeps the same two patches elsewhere: the kotatsu floor as
/// 24 in area A (`s1a_hit_cyan`), and the raised patch as 24 in area C
/// (`s1c_hit_cyan`).
///
/// So in area B, a stage hit with attribute 0 on one of those REROLL patch
/// shapes is reported to the simulation as 24, as REROLL does in A and C:
/// both as CollisionHelper.DoHit's return value (Ps2Contact) and from
/// GetHitAttribute.
/// Attribute 24 only selects the camera, so physics is unchanged. The
/// kotatsu's see-through fade is separate (`--ps2-see-through`).
public static class Ps2HouseCamera
{
    public static bool Enabled;
    const int SpecialCamera = 24;
    // Hits within this height of a patch triangle count as on it.
    const float Tolerance = 0.03f;

    static U.GameObject[] preparedStage;
    static U.GameObject areaB;
    static readonly List<U.Vector3[]> triangles = new();
    static U.Bounds bounds;
    static bool hasPatches;
    /// Hits reported as 24 so far (probe logging).
    public static int Reported;

    /// From the simulation's GetHitAttribute callback (recovered patch).
    public static void Adjust(int hitIndex, ref int hitAttribute)
    {
        if (!Enabled || hitAttribute != 0) return;
        float x = 0, y = 0, z = 0;
        CollisionHelper.GetImpactPoint(hitIndex, ref x, ref y, ref z);
        hitAttribute = Override(new U.Vector3(x, y, z), hitAttribute);
    }

    /// The attribute the simulation should see for a world hit at `point`
    /// (from Ps2Contact.AfterHit, which sees CollisionHelper.DoHit's result).
    public static int Override(U.Vector3 point, int attribute)
    {
        if (!Enabled || attribute != 0) return attribute;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global?.objStage == null) return attribute;
        if (!ReferenceEquals(global.objStage, preparedStage)) Prepare(global.objStage);
        if (!hasPatches || !areaB || !areaB.activeInHierarchy || !bounds.Contains(point)) return attribute;
        foreach (var triangle in triangles)
            if (OnTriangle(point, triangle)) { Reported++; return SpecialCamera; }
        return attribute;
    }

    /// The point's xz inside the triangle and its height within Tolerance of
    /// the triangle's plane there.
    static bool OnTriangle(U.Vector3 p, U.Vector3[] t)
    {
        float d = (t[1].z - t[2].z) * (t[0].x - t[2].x) + (t[2].x - t[1].x) * (t[0].z - t[2].z);
        if (U.Mathf.Abs(d) < 1e-8f) return false;
        float a = ((t[1].z - t[2].z) * (p.x - t[2].x) + (t[2].x - t[1].x) * (p.z - t[2].z)) / d;
        float b = ((t[2].z - t[0].z) * (p.x - t[2].x) + (t[0].x - t[2].x) * (p.z - t[2].z)) / d;
        float c = 1 - a - b;
        if (a < -1e-4f || b < -1e-4f || c < -1e-4f) return false;
        return U.Mathf.Abs(a * t[0].y + b * t[1].y + c * t[2].y - p.y) <= Tolerance;
    }

    static void Prepare(U.GameObject[] stage)
    {
        preparedStage = stage; areaB = null; triangles.Clear(); hasPatches = false;
        foreach (var root in stage)
        {
            if (!root) continue;
            if (root.name == "HIT_s_1_B") areaB = root;
            if (root.name is not ("HIT_s_1_A" or "HIT_s_1_C")) continue;
            foreach (var collider in root.GetComponentsInChildren<U.MeshCollider>(true))
            {
                if (collider.gameObject.name != (root.name == "HIT_s_1_A" ? "s1a_hit_cyan_0_255_255" : "s1c_hit_cyan_0_255_255")) continue;
                var mesh = collider.sharedMesh;
                if (mesh == null) continue;
                var matrix = collider.transform.localToWorldMatrix;
                var vertices = mesh.vertices; var indices = mesh.triangles;
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    var t = new[] { matrix.MultiplyPoint3x4(vertices[indices[i]]), matrix.MultiplyPoint3x4(vertices[indices[i + 1]]), matrix.MultiplyPoint3x4(vertices[indices[i + 2]]) };
                    // Area C's cyan covers much of that room; only its raised
                    // patch at the left (x < -1.5, y > 0.9) is the PS2 area-B one.
                    if (root.name == "HIT_s_1_C" && !(t[0].x < -1.5f && t[1].x < -1.5f && t[2].x < -1.5f && t[0].y > 0.9f && t[1].y > 0.9f && t[2].y > 0.9f)) continue;
                    if (!hasPatches) { bounds = new U.Bounds(t[0], U.Vector3.zero); hasPatches = true; }
                    foreach (var v in t) bounds.Encapsulate(v);
                    triangles.Add(t);
                }
            }
        }
        if (hasPatches) bounds.Expand(2 * Tolerance);
        GD.Print($"[ps2-house-camera] area B root {(areaB ? "found" : "missing")}, {triangles.Count} patch triangles, bounds {(hasPatches ? $"{bounds.min}..{bounds.max}" : "none")}");
    }
}
