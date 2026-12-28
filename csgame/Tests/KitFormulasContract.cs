using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Short formulas for numbers, vectors, rectangles and boxes, against recorded results (Tests/Baseline.cs) and their rules.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_formulas_contract.tscn
public partial class KitFormulasContract : Node
{
    readonly Baseline baseline = new("kit_formulas");
    readonly Random random = new(20261225);

    float Between(float low, float high) => low + (high - low) * (float)random.NextDouble();
    U.Vector3 Three(float size) => new(Between(-size, size), Between(-size, size), Between(-size, size));
    static float[] List(U.Vector3 v) => new[] { v.x, v.y, v.z };

    public override void _Ready()
    {
        int code = 1;
        try { Numbers(); Vectors(); Boxes(); Hashes(); code = baseline.Finish(); }
        catch (Exception e) { GD.PrintErr("kit_formulas: FAIL " + e); }
        GetTree().Quit(code);
    }

    void Numbers()
    {
        float[] angles = { 0, 5, 90, 179, 180, 181, 270, 359.5f, 360, 725, -10, -180, -190, -1000 };
        foreach (float a in angles)
            foreach (float b in angles)
            {
                float turn = U.Mathf.DeltaAngle(a, b);
                baseline.Near($"turn {a} to {b}", "1e-6", turn);
                baseline.Check(turn > -180.001f && turn <= 180.001f, $"turn {a} to {b} is the short way");
                foreach (float t in new[] { -1, 0, .25f, 1, 3 }) baseline.Near($"part {t} of the turn {a} to {b}", "1e-6", U.Mathf.LerpAngle(a, b, t));
            }
        foreach (float length in new[] { 1, 2.5f, 360 })
            foreach (float at in new[] { 0, .25f, 1, 2.4999f, 2.5f, 3, 7.5f, 359, 360, 361, 1234.5f, -.25f, -1, -2.5f, -361 })
            {
                float wrapped = U.Mathf.Repeat(at, length), swung = U.Mathf.PingPong(at, length);
                baseline.Near($"wrapped {at} in {length}", "1e-6", wrapped); baseline.Near($"swung {at} in {length}", "1e-6", swung);
                baseline.Check(wrapped >= 0 && wrapped <= length && swung >= 0 && swung <= length, $"{at} stays within {length}");
            }
        foreach (float a in new[] { 0, 1, -4, 1000.5f })
            foreach (float b in new[] { 0, 1, 7, -4, 1000.5f })
                foreach (float step in new[] { 0, .5f, 3, 5000, -2 }) baseline.Near($"from {a} towards {b} by {step}", "1e-6", U.Mathf.MoveTowards(a, b, step));
        foreach (float size in new[] { 1e-30f, 1e-3f, 1, 100, -100, 1e6f })
            foreach (float apart in new[] { 0, 2e-7f, 5e-7f, 2e-6f, 1e-5f, .1f })
                baseline.Exact($"{size} nearly equals itself and {apart} parts", U.Mathf.Approximately(size, size * (1 + apart)) + " " + U.Mathf.Approximately(size * (1 + apart), size));
        foreach (float small in new[] { 0f, 3e-45f, 1e-43f, 1e-38f, 1e-7f, -3e-45f, -1e-38f, -1e-7f }) baseline.Exact($"0 nearly equals {small}", U.Mathf.Approximately(0, small).ToString());
    }

    void Vectors()
    {
        U.Vector3 x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
        void Case(string name, U.Vector3 a, U.Vector3 b, float limit)
        {
            baseline.Near($"limited {name}", "1e-6", List(U.Vector3.ClampMagnitude(a, limit)).Concat(List(U.Vector2.ClampMagnitude(a, limit))).ToArray());
            baseline.Near($"projected {name}", "1e-6", List(U.Vector3.Project(a, b)).Concat(List(U.Vector3.ProjectOnPlane(a, b))).ToArray());
            baseline.Near($"reflected {name}", "1e-6", List(U.Vector3.Reflect(a, b.normalized)));
            float about = U.Vector3.SignedAngle(a, b, y), flat = U.Vector2.SignedAngle(a, b);
            baseline.Near($"signed angle {name}", "1e-6", about, flat);
        }
        U.Vector3[] plain = { x, y, z, -x, -y, new(3, 4, 0), new(1, 1, 1), U.Vector3.zero };
        for (int i = 0; i < plain.Length; i++) for (int j = 0; j < plain.Length; j++) Case($"plain {i} {j}", plain[i], plain[j], 2);
        Case("at the limit", new(3, 4, 0), x, 5); Case("limit 0", new(3, 4, 0), x, 0); Case("a very short normal", new(3, 4, 5), new(1e-18f, 0, 0), 1); Case("a vanishing normal", new(3, 4, 5), new(1e-30f, 0, 0), 1);
        for (int i = 0; i < 60; i++) { float size = i % 2 == 0 ? 1 : 300; Case("random " + i, Three(size), Three(size), Between(0, 1.5f) * size); }
    }

    void Boxes()
    {
        for (int i = 0; i < 30; i++)
        {
            U.Rect made = new(Between(-50, 50), Between(-50, 50), Between(-20, 90), Between(-20, 90));
            float to = Between(-80, 80);
            void Side(string name, Action<U.Rect[]> set)
            {
                var one = new[] { made }; set(one);
                baseline.Near($"rect {i} {name}", "1e-5", one[0].x, one[0].y, one[0].width, one[0].height);
            }
            Side("left", r => r[0].xMin = to); Side("bottom", r => r[0].yMin = to); Side("corner", r => r[0].min = new U.Vector2(to, -to));
            U.Bounds box = new(Three(40), new U.Vector3(Between(0, 30), Between(0, 30), Between(0, 30)));
            float[] Box(U.Bounds b) => List(b.center).Concat(List(b.extents)).ToArray();
            var set = box; U.Vector3 low = Three(20), high = low + new U.Vector3(Between(0, 9), Between(0, 9), Between(0, 9)); set.SetMinMax(low, high); baseline.Near($"box {i} from corners", "1e-5", Box(set));
            var point = box; U.Vector3 outside = Three(90); point.Encapsulate(outside); baseline.Near($"box {i} with a point", "1e-5", Box(point));
            var inside = box; inside.Encapsulate(box.center); baseline.Near($"box {i} with its centre", "1e-5", Box(inside));
            var both = box; both.Encapsulate(new U.Bounds(Three(60), new U.Vector3(4, 9, 1))); baseline.Near($"box {i} with a box", "1e-5", Box(both));
        }
    }

    // No recorded values: which number comes out does not matter, only that equal things agree and different ones rarely do.
    void Hashes()
    {
        void Kind<T>(string name, Func<int, int, int, T> make)
        {
            var seen = new HashSet<int>();
            for (int a = 0; a < 10; a++) for (int b = 0; b < 10; b++) for (int c = 0; c < 10; c++)
            {
                int code = make(a, b, c).GetHashCode();
                if (code != make(a, b, c).GetHashCode()) baseline.Check(false, $"equal {name}s have equal hashes");
                seen.Add(code);
            }
            baseline.Check(seen.Count > 90, $"{name}: {seen.Count} hashes of 1000 values");
        }
        Kind("Vector3", (a, b, c) => new U.Vector3(a, b, c)); Kind("Vector2", (a, b, c) => new U.Vector2(a + 10 * c, b)); Kind("Vector4", (a, b, c) => new U.Vector4(a, b, c, 1));
        Kind("Vector2Int", (a, b, c) => new U.Vector2Int(a + 10 * c, b)); Kind("Vector3Int", (a, b, c) => new U.Vector3Int(a, b, c));
        Kind("Rect", (a, b, c) => new U.Rect(a, b, c, 1)); Kind("Bounds", (a, b, c) => new U.Bounds(new U.Vector3(a, b, c), U.Vector3.one));
    }
}
