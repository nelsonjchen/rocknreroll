using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Tests;

/// UI rectangles, the grid layout and tiled pictures, against recorded results (Tests/Baseline.cs) and their rules.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_rects_contract.tscn
public partial class KitRectsContract : Node
{
    /// Above 65,000 vertices no recorded values count, only the port's own rules: the tile keeps its proportions and the
    /// picture keeps the limit. (The code the results were recorded with did neither; it is gone.)
    const bool OwnRuleAboveLimit = true;
    const int VertexLimit = 65000;

    readonly Baseline baseline = new("kit_rects");
    readonly Random random = new(20261225);
    static int messages;

    sealed class CountsDimensions : U.EventSystems.UIBehaviour
    {
        protected override void OnRectTransformDimensionsChange() => messages++;
    }

    float Between(float low, float high) => low + (high - low) * (float)random.NextDouble();
    U.Vector2 Two(float low, float high) => new(Between(low, high), Between(low, high));

    static U.RectTransform Rect(string name, U.Transform parent = null)
    {
        var made = new U.GameObject(name, true);
        if (parent != null) made.transform.SetParent(parent, false);
        return (U.RectTransform)made.transform;
    }

    public override void _Ready()
    {
        try
        {
            Rectangles();
            Grids();
            var canvas = new NativeCanvas();
            AddChild(canvas);
            canvas.Draw += () =>
            {
                int code = 1;
                try { Tiles(canvas); code = baseline.Finish(); }
                catch (Exception e) { GD.PrintErr("kit_rects: FAIL " + e); }
                GetTree().Quit(code);
            };
        }
        catch (Exception e) { GD.PrintErr("kit_rects: FAIL " + e); GetTree().Quit(1); }
    }

    void Rectangles()
    {
        for (int i = 0; i < 48; i++)
        {
            // 0: no parent; 1: a rectangle inside a rectangle; 2: a parent without a rectangle; 3: a parent of size zero
            int home = i % 4;
            U.Transform parent = home switch { 1 or 3 => Rect("parent"), 2 => new U.GameObject("plain").transform, _ => null };
            if (parent is U.RectTransform outer)
            {
                outer.pivot = Two(0, 1);
                outer.sizeDelta = home == 3 ? U.Vector2.zero : Two(20, 900);
            }
            U.Vector2 anchorA = Two(0, 1), anchorB = Two(0, 1);
            U.Vector2 min = U.Vector2.Min(anchorA, anchorB), max = i % 3 == 0 ? min : U.Vector2.Max(anchorA, anchorB);
            U.Vector2 pivot = i % 5 == 0 ? new U.Vector2(i % 2, 1) : Two(-.2f, 1.2f), position = Two(-300, 300), size = Two(-40, 400);

            void Case(string name, Action<U.RectTransform> change, Action<U.RectTransform, U.Rect, U.Vector2> rule)
            {
                var rect = Rect("rect", parent);
                rect.gameObject.AddComponent<CountsDimensions>();
                rect.anchorMin = min; rect.anchorMax = max; rect.pivot = pivot; rect.anchoredPosition = position; rect.sizeDelta = size;
                var inner = Rect("child", rect);
                inner.anchorMin = U.Vector2.zero; inner.anchorMax = U.Vector2.one;
                inner.gameObject.AddComponent<CountsDimensions>();
                rect.localPosition = new U.Vector3(rect.localPosition.x, rect.localPosition.y, 7);
                var before = rect.rect;
                U.Vector2 place = rect.anchoredPosition; // the last bit can move with the depth
                U.Vector2 lower = rect.offsetMin, upper = rect.offsetMax;
                messages = 0;
                change(rect);
                string key = $"rect {i} {name}";
                baseline.AtMost(key + " messages", messages);
                baseline.Check(messages > 0, key + " tells its components");
                baseline.Near(key, "1e-4", rect.anchorMin.x, rect.anchorMin.y, rect.anchorMax.x, rect.anchorMax.y, rect.pivot.x, rect.pivot.y,
                    rect.anchoredPosition.x, rect.anchoredPosition.y, rect.sizeDelta.x, rect.sizeDelta.y,
                    rect.localPosition.x, rect.localPosition.y, rect.localPosition.z, rect.rect.x, rect.rect.y, rect.rect.width, rect.rect.height);
                baseline.Check(rect.pivot == pivot && rect.localPosition.z == 7, key + " keeps the pivot and the depth");
                rule(rect, before, place);
                U.Object.DestroyImmediate(rect.gameObject);

                void Same(U.Vector2 a, U.Vector2 b, string what) => baseline.Check(Baseline.Close(a.x, b.x, 1e-4f) && Baseline.Close(a.y, b.y, 1e-4f), $"{key} keeps {what}");
                if (name == "lower corner") Same(rect.offsetMax, upper, "the upper corner");
                if (name == "upper corner") Same(rect.offsetMin, lower, "the lower corner");
            }

            var corner = Two(-200, 200);
            Case("lower corner", r => r.offsetMin = corner, (r, _, place) =>
                baseline.Check(Baseline.Close(r.offsetMin.x, corner.x, 1e-4f) && Baseline.Close(r.offsetMin.y, corner.y, 1e-4f) && r.anchorMin == min && r.anchorMax == max, $"rect {i}: the lower corner reads back"));
            Case("upper corner", r => r.offsetMax = corner, (r, _, place) =>
                baseline.Check(Baseline.Close(r.offsetMax.x, corner.x, 1e-4f) && Baseline.Close(r.offsetMax.y, corner.y, 1e-4f) && r.anchorMin == min && r.anchorMax == max, $"rect {i}: the upper corner reads back"));
            float length = Between(0, 500), inset = Between(-50, 120);
            foreach (var axis in new[] { U.RectTransform.Axis.Horizontal, U.RectTransform.Axis.Vertical })
                Case("size " + axis, r => r.SetSizeWithCurrentAnchors(axis, length), (r, before, place) =>
                {
                    int a = (int)axis;
                    baseline.Check(Baseline.Close(r.rect.size[a], length, 1e-4f) && r.anchoredPosition == place && r.anchorMin == min && r.anchorMax == max, $"rect {i}: size along {axis}");
                    baseline.Check(Baseline.Close(r.rect.size[1 - a], before.size[1 - a], 1e-4f), $"rect {i}: size along {axis} keeps the other one");
                });
            foreach (var edge in new[] { U.RectTransform.Edge.Left, U.RectTransform.Edge.Right, U.RectTransform.Edge.Top, U.RectTransform.Edge.Bottom })
                Case("inset " + edge, r => r.SetInsetAndSizeFromParentEdge(edge, inset, length), (r, _, place) =>
                {
                    int a = edge is U.RectTransform.Edge.Top or U.RectTransform.Edge.Bottom ? 1 : 0;
                    bool far = edge is U.RectTransform.Edge.Top or U.RectTransform.Edge.Right;
                    baseline.Check(r.anchorMin[a] == (far ? 1 : 0) && r.anchorMax[a] == (far ? 1 : 0) && Baseline.Close(r.rect.size[a], length, 1e-4f), $"rect {i}: {edge} anchors and size");
                    baseline.Check(Baseline.Close(far ? -r.offsetMax[a] : r.offsetMin[a], inset, 1e-3f), $"rect {i}: {edge} inset");
                    baseline.Check(r.anchorMin[1 - a] == min[1 - a] && r.anchorMax[1 - a] == max[1 - a] && r.anchoredPosition[1 - a] == place[1 - a] && r.sizeDelta[1 - a] == size[1 - a], $"rect {i}: {edge} keeps the other axis");
                });
        }
    }

    void Grids()
    {
        void Case(string name, int count, U.Vector2 size, Action<UI.GridLayoutGroup> set, UI.ContentSizeFitter.FitMode fit = UI.ContentSizeFitter.FitMode.Unconstrained)
        {
            var root = Rect("grid");
            root.sizeDelta = size;
            var grid = root.gameObject.AddComponent<UI.GridLayoutGroup>();
            grid.padding = new U.RectOffset(4, 6, 5, 8); grid.cellSize = new U.Vector2(17, 11); grid.spacing = new U.Vector2(3, 2);
            set(grid);
            if (fit != UI.ContentSizeFitter.FitMode.Unconstrained)
            {
                var fitter = root.gameObject.AddComponent<UI.ContentSizeFitter>();
                fitter.horizontalFit = fitter.verticalFit = fit;
            }
            var cells = Enumerable.Range(0, count).Select(i => { var cell = Rect("cell " + i, root); cell.pivot = new U.Vector2(i % 3 * .5f, i % 2); return cell; }).ToArray();
            NativeLayout.Rebuild(root);
            baseline.Near($"grid {name}", "1e-4", cells.SelectMany(c => new[] { c.localPosition.x + c.rect.xMin, c.localPosition.y + c.rect.yMin }).Prepend(root.rect.height).Prepend(root.rect.width).ToArray());
            baseline.Check(cells.All(c => c.rect.size == grid.cellSize && c.anchorMin == U.Vector2.up && c.anchorMax == U.Vector2.up), $"grid {name}: every cell has the cell's size and the parent's top left as anchor");
            U.Object.DestroyImmediate(root.gameObject);
        }
        U.Vector2 area = new(97, 71);
        var constraints = new[] { (UI.GridLayoutGroup.Constraint.Flexible, 1), (UI.GridLayoutGroup.Constraint.FixedColumnCount, 1), (UI.GridLayoutGroup.Constraint.FixedColumnCount, 3), (UI.GridLayoutGroup.Constraint.FixedRowCount, 1), (UI.GridLayoutGroup.Constraint.FixedRowCount, 2) };
        foreach (int count in new[] { 0, 1, 5, 6, 7 })
            foreach (var (constraint, number) in constraints)
                foreach (var axis in Enum.GetValues<UI.GridLayoutGroup.Axis>())
                    foreach (var corner in Enum.GetValues<UI.GridLayoutGroup.Corner>())
                        for (int alignment = 0; alignment < 9; alignment++)
                        {
                            if (count == 0 && (corner != 0 || alignment > 0)) continue;
                            Case($"{count} {constraint} {number} {axis} {corner} {(U.TextAnchor)alignment}", count, area, g =>
                            { g.constraint = constraint; g.constraintCount = number; g.startAxis = axis; g.startCorner = corner; g.childAlignment = (U.TextAnchor)alignment; });
                        }
        foreach (int count in new[] { 0, 1, 2, 4, 5, 7, 9, 10 })
            foreach (var (constraint, number) in constraints)
                foreach (var fit in new[] { UI.ContentSizeFitter.FitMode.MinSize, UI.ContentSizeFitter.FitMode.PreferredSize })
                    Case($"{fit} of {count}, {constraint} {number}", count, area, g => { g.constraint = constraint; g.constraintCount = number; }, fit);
        // Widths about one cell more or less: 10 of padding, n cells of 17, gaps of 3.
        foreach (int cells in new[] { 1, 2, 4 })
            foreach (float extra in new[] { -.01f, -.002f, -.0009f, 0, .0009f, .01f })
                foreach (var axis in Enum.GetValues<UI.GridLayoutGroup.Axis>())
                    Case($"{cells} cells and {extra}, {axis}", 7, new U.Vector2(10 + cells * 20 - 3 + extra, 13 + cells * 13 - 2 + extra), g => g.startAxis = axis);
        Case("smaller than a cell", 5, new U.Vector2(9, 7), _ => { });
        Case("no size", 5, U.Vector2.zero, g => g.childAlignment = U.TextAnchor.MiddleCenter);
        Case("cells without a size", 5, area, g => { g.cellSize = U.Vector2.zero; g.spacing = U.Vector2.zero; });
        Case("cells without a size, columns", 5, area, g => { g.cellSize = U.Vector2.zero; g.spacing = U.Vector2.zero; g.startAxis = UI.GridLayoutGroup.Axis.Vertical; });
        Case("overlapping cells", 7, area, g => g.spacing = new U.Vector2(-4, -3));
        // The collection's own grid.
        Case("collection", 60, new U.Vector2(921, 795), g => { g.padding = new U.RectOffset(20, 0, 20, 0); g.cellSize = new U.Vector2(145, 145); g.spacing = new U.Vector2(38, 55); });
        for (int i = 0; i < 60; i++)
            Case("random " + i, random.Next(1, 24), Two(5, 400), g =>
            {
                g.padding = new U.RectOffset(random.Next(20), random.Next(20), random.Next(20), random.Next(20));
                g.cellSize = Two(1, 60); g.spacing = Two(-1, 20);
                g.constraint = (UI.GridLayoutGroup.Constraint)random.Next(3); g.constraintCount = random.Next(1, 8);
                g.startAxis = (UI.GridLayoutGroup.Axis)random.Next(2); g.startCorner = (UI.GridLayoutGroup.Corner)random.Next(4); g.childAlignment = (U.TextAnchor)random.Next(9);
            });
    }

    void Tiles(NativeCanvas canvas)
    {
        var draw = typeof(NativeCanvas).GetMethod("DrawTiledImage", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new Exception("no DrawTiledImage");
        // What the canvas draws into: one graphic's own item, which PrepareClip makes for a real one.
        var item = typeof(NativeCanvas).GetField("currentItem", BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new Exception("no currentItem");
        item.SetValue(canvas, Activator.CreateInstance(item.FieldType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { canvas.GetCanvasItem() }, null));
        var owner = new U.GameObject("tiles", true);
        var unit = owner.AddComponent<U.Canvas>();
        var image = Rect("picture", owner.transform).gameObject.AddComponent<UI.Image>();
        var texture = ImageTexture.CreateFromImage(Image.CreateEmpty(64, 64, false, Image.Format.Rgba8));
        var view = canvas.GetViewportRect().Size;
        baseline.Check(view.X > 1 && view.Y > 1, "the view has a size");

        // Every tile is submitted when the whole picture lies in the view, so the points it asks for are all of them.
        void Case(string name, float width, float height, float tile, float border = 0, float perUnit = 100, bool fill = true, float tileHeight = 0)
        {
            if (tileHeight == 0) tileHeight = tile;
            var sprite = U.Sprite.Create(new U.Texture2D(64, 64), new U.Rect(0, 0, tile + 2 * border, tileHeight + 2 * border), new U.Vector2(.5f, .5f), perUnit, 0, U.SpriteMeshType.FullRect, new U.Vector4(border, border, border, border));
            var points = new List<Vector2>();
            var area = new U.Rect(-width / 2, -height / 3, width, height);
            image.fillCenter = fill;
            Func<float, float, Vector2> point = (x, y) =>
            {
                points.Add(new Vector2(x, y));
                return new Vector2((x - area.xMin) / Math.Max(1e-6f, width) * view.X, (y - area.yMin) / Math.Max(1e-6f, height) * view.Y);
            };
            draw.Invoke(canvas, new object[] { image, sprite, unit, area, new U.Rect(0, 0, 1, 1), texture, Colors.White, point });
            var tiles = new List<(Vector2 Low, Vector2 High)>();
            for (int i = 0; i + 3 < points.Count; i += 4) // corners in turn; the picture's own four come in another order
                if (points[i].X == points[i + 3].X && points[i + 1].X == points[i + 2].X && points[i].Y == points[i + 1].Y && points[i + 2].Y == points[i + 3].Y && points[i].X != points[i + 1].X)
                    tiles.Add((points[i], points[i + 2]));
            float units = 100 / Math.Max(1, perUnit), edge = border * units;
            double across = Math.Ceiling(Math.Max(0, width - 2 * edge) / (tile * units)), down = Math.Ceiling(Math.Max(0, height - 2 * edge) / (tileHeight * units));
            double wanted = 4 * (border > 0 ? (across + 2) * (down + 2) : across * down);
            bool above = fill && wanted > VertexLimit;
            string key = $"tiles {name}";
            float[] shape = new float[] { tiles.Count };
            if (tiles.Count > 0)
            {
                var centre = tiles.OrderByDescending(t => (t.High - t.Low).X * (t.High - t.Low).Y).First();
                Vector2 low = tiles.Aggregate(tiles[0].Low, (a, t) => new(Math.Min(a.X, t.Low.X), Math.Min(a.Y, t.Low.Y))), high = tiles.Aggregate(tiles[0].High, (a, t) => new(Math.Max(a.X, t.High.X), Math.Max(a.Y, t.High.Y)));
                double covered = tiles.Sum(t => (double)(t.High.X - t.Low.X) * (t.High.Y - t.Low.Y));
                shape = new[] { tiles.Count, centre.High.X - centre.Low.X, centre.High.Y - centre.Low.Y, low.X, low.Y, high.X, high.Y, (float)covered };
                if (fill) baseline.Check(Math.Abs(covered - (double)width * height) < 1e-3 * width * height + 1e-3, $"{key} covers its area: {covered} of {width * (double)height}");
                if (above && OwnRuleAboveLimit)
                {
                    baseline.Check(tiles.Count * 4 <= VertexLimit, $"{key} stays within the limit: {tiles.Count * 4}");
                    float wide = shape[1] / (tile * units), tall = shape[2] / (tileHeight * units);
                    baseline.Check(wide >= width - 2 * edge - 1e-3f || tall >= height - 2 * edge - 1e-3f || Math.Abs(wide - tall) < 1e-3f * wide, $"{key} keeps the proportions: {wide} and {tall}");
                }
            }
            if (above) baseline.Report(key, shape); else baseline.Near(key, "1e-5", shape);
            baseline.Check(shape.All(float.IsFinite), $"{key} divides by nothing");
        }
        // 16,250 tiles are the limit without a border; with one, two more on each axis count.
        Case("exactly at the limit, square", 1300, 1250, 10); Case("one column above", 1310, 1250, 10);
        Case("exactly at the limit, a line", 16250, 1, 1); Case("one tile above, a line", 16251, 1, 1);
        Case("exactly at the limit, with a border", 1232, 1282, 10, 1); Case("just under, with a border", 1262, 1232, 10, 1); Case("just above, with a border", 1292, 1262, 10, 1);
        Case("a line under it, with a border", 5414 + 2, 3, 1, 1); Case("a line above it, with a border", 5416 + 2, 3, 1, 1);
        // The line from a collected prop's picture to its name, the longest one that REROLL draws.
        Case("the longest line of the play screen", 16059, 1, 1);
        Case("a standing line above", 1, 30000, 1); Case("a large area above", 4000, 3000, 7); Case("a large area above, tiles of two sides", 4000, 3000, 4, tileHeight: 11);
        Case("tiles of two sides", 333, 222, 16, tileHeight: 9); Case("whole tiles", 320, 160, 32); Case("parts of tiles", 325, 171, 32);
        Case("one tile, cut", 10, 9, 32); Case("a border", 200, 120, 20, 6); Case("a border without a centre", 200, 120, 20, 6, fill: false);
        Case("a border larger than the area", 8, 9, 20, 6); Case("no centre above the limit", 5000, 5000, 5, 2, fill: false);
        Case("two units to a pixel", 300, 200, 16, perUnit: 50); Case("a third of a unit", 300, 200, 16, 3, perUnit: 300);
        Case("no width", 0, 100, 10); Case("no height", 100, 0, 10); Case("no size", 0, 0, 10); Case("no size, with a border", 0, 0, 10, 2);
        for (int i = 0; i < 30; i++) Case("random " + i, Between(1, 900), Between(1, 700), random.Next(4, 40), i % 2 * random.Next(1, 9), random.Next(1, 4) * 50, tileHeight: random.Next(4, 40));
    }
}
