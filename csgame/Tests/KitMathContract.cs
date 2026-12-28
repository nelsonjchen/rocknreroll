using System;
using System.Linq;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Vectors, angles, planes and the inverse of a matrix, against recorded results (Tests/Baseline.cs) and their rules.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_math_contract.tscn
public partial class KitMathContract : Node
{
    readonly Baseline baseline = new("kit_math");
    readonly Random random = new(20261225);

    float Between(float low, float high) => low + (high - low) * (float)random.NextDouble();
    U.Vector2 Two(float size) => new(Between(-size, size), Between(-size, size));
    U.Vector3 Three(float size) => new(Between(-size, size), Between(-size, size), Between(-size, size));
    static float[] List(U.Vector2 v) => new[] { v.x, v.y };
    static float[] List(U.Vector3 v) => new[] { v.x, v.y, v.z };

    public override void _Ready()
    {
        int code = 1;
        try { Steps(); Angles(); Scalars(); Planes(); Inverses(); code = baseline.Finish(); }
        catch (Exception e) { GD.PrintErr("kit_math: FAIL " + e); }
        GetTree().Quit(code);
    }

    void Steps()
    {
        const float tolerance = 1e-5f;
        void Case(string name, U.Vector3 from, U.Vector3 to, float step)
        {
            var now = U.Vector3.MoveTowards(from, to, step);
            baseline.Near("step3 " + name, "1e-6", List(now));
            float gap = (to - from).magnitude;
            bool arrives = from.x == to.x && from.y == to.y && from.z == to.z || step >= 0 && step > gap * 1.0001f;
            if (arrives) baseline.Check(now.x == to.x && now.y == to.y && now.z == to.z, $"step3 {name} arrives exactly");
            else if (gap > 1e-3f && Math.Abs(step) < gap * .9999f || step < 0 && gap > 1e-3f)
                baseline.Check(Math.Abs((now - from).magnitude - Math.Abs(step)) < tolerance * Math.Max(1, from.magnitude + Math.Abs(step)), $"step3 {name} covers its length");
            baseline.Check(!float.IsNaN(now.x + now.y + now.z), $"step3 {name} is a number");

            U.Vector2 from2 = new(from.x, from.y), to2 = new(to.x, to.y);
            var flat = U.Vector2.MoveTowards(from2, to2, step);
            baseline.Near("step2 " + name, "1e-6", List(flat));
            float gap2 = (to2 - from2).magnitude;
            if (from2.x == to2.x && from2.y == to2.y || step >= 0 && step > gap2 * 1.0001f)
                baseline.Check(flat.x == to2.x && flat.y == to2.y, $"step2 {name} arrives exactly");
            baseline.Check(!float.IsNaN(flat.x + flat.y), $"step2 {name} is a number");
        }
        U.Vector3 a = new(1, 2, 3), b = new(4, 6, 3);
        foreach (float step in new[] { 0, 1, 4.9999f, 5, 5.0001f, 100, -1, -7.5f }) Case($"known by {step}", a, b, step);
        foreach (float step in new[] { 0, 1f, -1f }) Case($"equal points by {step}", a, a, step);
        foreach (float step in new[] { 0, 1e-9f, 1e-3f, -1e-3f }) Case($"tiny gap by {step}", U.Vector3.zero, new U.Vector3(1e-7f, -2e-7f, 3e-7f), step);
        Case("a gap whose square is zero", U.Vector3.zero, new U.Vector3(1e-30f, 0, 0), 0);
        for (int i = 0; i < 60; i++) { float size = i % 3 == 0 ? 1 : i % 3 == 1 ? 40 : 2000; Case("random " + i, Three(size), Three(size), Between(-.3f, 1.5f) * size); }
    }

    void Angles()
    {
        void Case(string name, U.Vector3 a, U.Vector3 b)
        {
            float solid = U.Vector3.Angle(a, b), flat = U.Vector2.Angle(new U.Vector2(a.x, a.y), new U.Vector2(b.x, b.y));
            baseline.Near("angle " + name, "1e-6", solid, flat);
            baseline.Check(solid is >= 0 and <= 180 && flat is >= 0 and <= 180, $"angle {name} lies in 0..180");
        }
        U.Vector3[] axes = { new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(-1, 0, 0), new(1, 1, 0), new(-3, -3, 0) };
        for (int i = 0; i < axes.Length; i++) for (int j = 0; j < axes.Length; j++) Case($"axes {i} {j}", axes[i], axes[j]);
        Case("nothing", U.Vector3.zero, axes[0]); Case("nothing twice", U.Vector3.zero, U.Vector3.zero);
        foreach (float size in new[] { 1e-10f, 3e-8f, 3.1e-8f, 4e-8f, 1e-6f, 1e-3f, 1e6f }) Case($"both sides {size}", new U.Vector3(size, 0, 0), new U.Vector3(0, size, 0));
        for (int i = 0; i < 40; i++)
        {
            var a = Three(20);
            Case("random " + i, a, Three(20)); Case("parallel " + i, a, a * Between(.01f, 90)); Case("opposite " + i, a, a * Between(-90, -.01f));
        }
    }

    void Scalars()
    {
        foreach (float t in new[] { -2, -.001f, 0, .001f, .25f, .5f, .75f, .999f, 1, 1.001f, 7 })
            baseline.Near($"smoothstep {t}", "1e-6", U.Mathf.SmoothStep(0, 1, t), U.Mathf.SmoothStep(-3, 8, t), U.Mathf.SmoothStep(5, -5, t), U.Mathf.SmoothStep(2, 2, t));
        foreach (float current in new[] { 0f, 10, 170, 180, 350, 359.5f, 725, -10, -190 })
            foreach (float target in new[] { 0f, 5, 90, 180, 190, 350, 360, -170, 1090 })
                foreach (float step in new[] { 0, 3, 45, 179.99f, 180, 400, -5 })
                {
                    float now = U.Mathf.MoveTowardsAngle(current, target, step);
                    baseline.Near($"turn {current} to {target} by {step}", "1e-6", now);
                    float left = Math.Abs(U.Mathf.DeltaAngle(current, target));
                    if (step > left + .001f) baseline.Check(now == target, $"turn {current} to {target} by {step} arrives at the target as given");
                }
    }

    void Planes()
    {
        void Case(string name, U.Plane plane, U.Vector3 origin, U.Vector3 direction)
        {
            var ray = new U.Ray(origin, direction);
            bool hit = plane.Raycast(ray, out float enter);
            baseline.Exact($"ray {name} hits", hit.ToString());
            baseline.Near($"ray {name} at", "1e-6", enter);
            baseline.Check(hit == enter > 0, $"ray {name} hits only in front");
        }
        var floor = new U.Plane(new U.Vector3(0, 1, 0), new U.Vector3(0, 2, 0));
        Case("from above", floor, new(3, 10, 4), new(0, -1, 0)); Case("away", floor, new(3, 10, 4), new(0, 1, 0)); Case("from below", floor, new(3, -10, 4), new(1, 1, 0));
        Case("along", floor, new(3, 10, 4), new(1, 0, 0)); Case("on it, along", floor, new(3, 2, 4), new(0, 0, 1)); Case("on it, down", floor, new(3, 2, 4), new(0, -1, 0));
        foreach (float slope in new[] { 1e-3f, 1e-5f, 1e-6f, 1e-7f, 1e-20f, 1e-37f, 1e-38f, 1e-44f, -1e-5f, -1e-20f, -1e-44f }) Case($"nearly along, {slope}", floor, new(0, 1, 0), new(1, slope, 0));
        for (int i = 0; i < 60; i++) Case("random " + i, i % 2 == 0 ? new U.Plane(Three(1), Three(50)) : new U.Plane(Three(1), Between(-50, 50)), Three(80), Three(1));
    }

    void Inverses()
    {
        static float[] Cells(U.Matrix4x4 m) => Enumerable.Range(0, 16).Select(i => m[i % 4, i / 4]).ToArray();
        void Case(string name, U.Matrix4x4 matrix, bool steady = true)
        {
            var inverse = matrix.inverse;
            float[] cells = Cells(inverse), unit = Cells(matrix * inverse);
            // Nearly singular ones magnify the last bit of every product, so only their size is looked at.
            if (steady) baseline.Near("inverse " + name, "1e-4", cells); else baseline.Report("inverse " + name, cells);
            if (!steady) return;
            float size = Cells(matrix).Max(Math.Abs) * cells.Max(Math.Abs);
            for (int i = 0; i < 16; i++) baseline.Check(Math.Abs(unit[i] - (i % 5 == 0 ? 1 : 0)) < 1e-5f * Math.Max(1, size), $"inverse {name} times the matrix is the identity at {i}: {unit[i]}");
        }
        void Singular(string name, U.Matrix4x4 matrix) => baseline.Near("singular " + name, "0", Cells(matrix.inverse));
        U.Quaternion Turn() => U.Quaternion.Euler(Between(-180, 180), Between(-180, 180), Between(-180, 180));
        U.Matrix4x4 Rows(params float[] cells) { var m = new U.Matrix4x4(); for (int i = 0; i < 16; i++) m[i / 4, i % 4] = cells[i]; return m; }

        Case("identity", U.Matrix4x4.identity);
        for (int i = 0; i < 20; i++) Case("rigid " + i, U.Matrix4x4.TRS(Three(i % 2 == 0 ? 5 : 900), Turn(), U.Vector3.one));
        for (int i = 0; i < 20; i++) Case("scaled " + i, U.Matrix4x4.TRS(Three(30), Turn(), new U.Vector3(Between(.2f, 6), Between(.2f, 6), i % 3 == 0 ? -Between(.2f, 6) : Between(.2f, 6))));
        for (int i = 0; i < 20; i++) Case("sheared " + i, U.Matrix4x4.TRS(Three(4), Turn(), new U.Vector3(1, 3, .5f)) * U.Matrix4x4.TRS(Three(4), Turn(), new U.Vector3(2, .4f, 1)));
        foreach (float angle in new[] { 20f, 45, 60, 100 }) Case($"perspective {angle}", U.Matrix4x4.Perspective(angle, 16f / 9, .3f, 100));
        Case("orthographic", U.Matrix4x4.Ortho(-8, 8, -4.5f, 4.5f, .1f, 50));
        for (int i = 0; i < 10; i++) Case("camera " + i, U.Matrix4x4.Perspective(Between(20, 90), Between(.7f, 2.4f), .3f, 200) * U.Matrix4x4.TRS(Three(20), Turn(), U.Vector3.one));
        // Every cell in use, so each cofactor of the last row and column counts.
        Case("whole numbers", Rows(2, 1, 0, 3, -1, 4, 2, 0, 5, 0, 1, -2, 1, 3, -1, 2));
        for (int i = 0; i < 20; i++) { var m = Rows(Enumerable.Range(0, 16).Select(_ => Between(-1, 1)).ToArray()); for (int k = 0; k < 4; k++) m[k, k] += 4; Case("full " + i, m); }
        for (int i = 0; i < 6; i++) Case("nearly flat " + i, U.Matrix4x4.TRS(Three(4), Turn(), new U.Vector3(1, 1, (float)Math.Pow(10, -3 - 2 * i))), steady: false);
        Case("tiny", U.Matrix4x4.TRS(Three(1), Turn(), U.Vector3.one * 1e-5f), steady: false);

        Singular("zero", U.Matrix4x4.zero);
        Singular("flat", U.Matrix4x4.Scale(new U.Vector3(1, 0, 1)));
        Singular("equal rows", Rows(1, 2, 3, 4, 1, 2, 3, 4, 0, 1, 0, 2, 5, 0, 1, 0));
        Singular("equal columns", Rows(1, 1, 0, 2, 3, 3, 1, 0, 2, 2, 4, 1, 0, 0, 1, 1));
        Singular("no last row", Rows(1, 0, 0, 5, 0, 1, 0, 6, 0, 0, 1, 7, 0, 0, 0, 0));
    }
}
