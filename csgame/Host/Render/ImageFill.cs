// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// Filled-image geometry in normalized, bottom-left-origin sprite space.
/// Cutting the unit square keeps the fill independent of RectTransform aspect ratio.
static class ImageFill
{
    public static Vector2[][] Radial(UI.Image.FillMethod method, float amount, int origin, bool clockwise)
    {
        amount = Math.Clamp(amount, 0, 1);
        if (amount <= 0) return Array.Empty<Vector2[]>();
        origin = ((origin % 4) + 4) % 4;
        // Unity splits 180/360 fills into two/four local quads before cutting.
        // A single angular sweep in the whole rectangle gives wrong quarter areas.
        if (method != UI.Image.FillMethod.Radial90)
        {
            var sectors = new List<(Vector2 Min, Vector2 Size, int Corner)>();
            if (method == UI.Image.FillMethod.Radial180)
            {
                sectors.AddRange(origin switch
                {
                    0 => new[] { (new Vector2(0, 0), new Vector2(.5f, 1), 3), (new Vector2(.5f, 0), new Vector2(.5f, 1), 0) },
                    1 => new[] { (new Vector2(0, .5f), new Vector2(1, .5f), 0), (new Vector2(0, 0), new Vector2(1, .5f), 1) },
                    2 => new[] { (new Vector2(.5f, 0), new Vector2(.5f, 1), 1), (new Vector2(0, 0), new Vector2(.5f, 1), 2) },
                    _ => new[] { (new Vector2(0, 0), new Vector2(1, .5f), 2), (new Vector2(0, .5f), new Vector2(1, .5f), 3) }
                });
            }
            else
            {
                var quadrants = new[] { (new Vector2(0, 0), new Vector2(.5f, .5f), 2), (new Vector2(0, .5f), new Vector2(.5f, .5f), 3), (new Vector2(.5f, .5f), new Vector2(.5f, .5f), 0), (new Vector2(.5f, 0), new Vector2(.5f, .5f), 1) };
                for (int i = 0; i < 4; i++) sectors.Add(quadrants[(i + (4 - origin) % 4) % 4]);
            }
            if (!clockwise) sectors.Reverse();
            var result = new List<Vector2[]>();
            for (int i = 0; i < sectors.Count; i++)
            {
                var sector = sectors[i];
                foreach (var triangle in Radial(UI.Image.FillMethod.Radial90, amount * sectors.Count - i, sector.Corner, clockwise))
                    result.Add(triangle.Select(p => sector.Min + p * sector.Size).ToArray());
            }
            return result.ToArray();
        }
        Vector2 pivot = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) }[origin];
        float start = new[] { 90f, 0f, 270f, 180f }[origin], span = 90;
        if (!clockwise) start -= span;
        float direction = clockwise ? -1 : 1;
        float sweep = span * amount;
        float Distance(float angle) => ((direction * (angle - start)) % 360 + 360) % 360;
        var boundaries = new List<(float Angle, Vector2 Point)>();
        Vector2 Intersect(float angle)
        {
            var radians = angle * MathF.PI / 180;
            var ray = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
            float tx = ray.X > 1e-6f ? (1 - pivot.X) / ray.X : ray.X < -1e-6f ? -pivot.X / ray.X : float.PositiveInfinity;
            float ty = ray.Y > 1e-6f ? (1 - pivot.Y) / ray.Y : ray.Y < -1e-6f ? -pivot.Y / ray.Y : float.PositiveInfinity;
            return pivot + ray * Math.Min(tx, ty);
        }
        boundaries.Add((0, Intersect(start)));
        foreach (var corner in new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down })
        {
            var delta = corner - pivot;
            if (delta.LengthSquared() < 1e-8f) continue;
            float distance = Distance(MathF.Atan2(delta.Y, delta.X) * 180 / MathF.PI);
            if (distance > 1e-4f && distance < sweep - 1e-4f) boundaries.Add((distance, corner));
        }
        boundaries.Add((sweep, Intersect(start + direction * sweep)));
        var ordered = boundaries.OrderBy(p => p.Angle).Select(p => p.Point).ToArray();
        var triangles = new List<Vector2[]>();
        for (int i = 1; i < ordered.Length; i++)
            if (Math.Abs((ordered[i - 1] - pivot).Cross(ordered[i] - pivot)) > 1e-7f)
                triangles.Add(new[] { pivot, ordered[i - 1], ordered[i] });
        return triangles.ToArray();
    }
}
